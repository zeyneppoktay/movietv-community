using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

internal static class AiApi
{
    private static int _n;
    public static string NewUser() => "ai" + Interlocked.Increment(ref _n).ToString("D5") + Guid.NewGuid().ToString("N")[..4];

    public static async Task<JsonElement> ReadJson(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) || res.Content.Headers.ContentType?.MediaType?.Contains("json") != true ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>POST /api/ai/mood exactly as ai-mood.js sends it (cookie, antiforgery header, JSON body).</summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body)> Mood(HttpClient c, string? prompt, string? type = null, bool? hideSeen = null)
    {
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/mood", new { prompt, type, hideSeen });
        return (res.StatusCode, await ReadJson(res));
    }

    /// <summary>POST /api/ai/mood with a raw JSON body (antiforgery header included), for malformed requests.</summary>
    public static async Task<HttpResponseMessage> SendRaw(HttpClient c, string json)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/mood") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        req.Headers.Add("RequestVerificationToken", await c.GetTokenAsync("/"));
        return await c.SendAsync(req);
    }

    public static List<(string Type, int Id)> Keys(JsonElement body) =>
        body.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("title").GetProperty("mediaType").GetString()!, i.GetProperty("title").GetProperty("id").GetInt32())).ToList();

    public static async Task Rate(HttpClient c, string type, int id, double stars) =>
        Assert.Equal(HttpStatusCode.Created, (await Api.SendAsync(c, HttpMethod.Put, $"/api/community/{type}/{id}/rating", new { stars })).StatusCode);

    public static async Task Review(HttpClient c, string type, int id) =>
        Assert.Equal(HttpStatusCode.Created, (await Api.SendAsync(c, HttpMethod.Post, $"/api/community/{type}/{id}/review", new { text = "This review is long enough to be posted." })).StatusCode);

    public static async Task Watchlist(HttpClient c, string type, int id, string? status)
    {
        var added = await Api.Add(c, type, id);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        if (status is null) return;
        var itemId = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await Api.SetStatus(c, itemId, status)).StatusCode);
    }
}

/// <summary>The app with a TMDB token (answered by a stub) and a deliberately faulty AI provider in place of the mock.</summary>
public class FaultyAiFactory : TmdbConfiguredFactory
{
    public FaultyProvider Provider { get; } = new();

    protected override void ConfigureExtra(IWebHostBuilder builder)
    {
        base.ConfigureExtra(builder);
        builder.ConfigureTestServices(s => { s.RemoveAll<IAIProvider>(); s.AddSingleton<IAIProvider>(Provider); });
    }
}

/// <summary>The app with the real default limit replaced by a tiny one, to prove the limit is applied and configurable.</summary>
public class TinyAiLimitFactory : AppFactory
{
    protected override int AiRateLimitPerMinute => 3;
}

// ---------------------------------------------------------------------------------------------------------------------------
// Live-like path: real application, real DI, stubbed TMDB, temporary SQLite database
// ---------------------------------------------------------------------------------------------------------------------------
public class AiMoodApiTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public AiMoodApiTests(TmdbConfiguredFactory f) => _f = f;

    private static IEnumerable<JsonElement> Items(JsonElement body) => body.GetProperty("items").EnumerateArray();

    // ---- the happy path ---------------------------------------------------------------------------------------------
    [Fact]
    public async Task Mood_returns_real_tmdb_titles_with_posters_match_scores_and_explanations()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await AiApi.Mood(c, "something sci-fi");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("tmdb", body.GetProperty("source").GetString());
        Assert.False(body.GetProperty("isSample").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("catalogNotice").ValueKind);
        Assert.Equal(new[] { "Sci-Fi" }, body.GetProperty("interpretation").GetProperty("genres").EnumerateArray().Select(g => g.GetString()));
        Assert.Equal(3, body.GetProperty("candidateCount").GetInt32());     // film 603, series 603 and film 604 came from the catalog
        Assert.Equal(0, body.GetProperty("hiddenSeenCount").GetInt32());

        var provider = body.GetProperty("provider");
        Assert.True(provider.GetProperty("isMock").GetBoolean());
        Assert.Contains("Demo AI", provider.GetProperty("label").GetString());

        // The film and the series share the TMDB id 603 and stay two separate titles, each with its own TMDB facts.
        Assert.Equal(new[] { ("movie", 603), ("tv", 603) }, AiApi.Keys(body));
        var film = Items(body).First().GetProperty("title");
        var series = Items(body).Last().GetProperty("title");
        Assert.Equal("The Matrix", film.GetProperty("title").GetString());
        Assert.Equal("https://image.tmdb.org/t/p/w342/matrix.jpg", film.GetProperty("posterUrl").GetString());
        Assert.Equal("/title/movie/603", film.GetProperty("url").GetString());
        Assert.Equal(8.2, film.GetProperty("rating").GetDouble());
        Assert.Equal("Matrix: The Series", series.GetProperty("title").GetString());
        Assert.Equal("https://image.tmdb.org/t/p/w342/series.jpg", series.GetProperty("posterUrl").GetString());
        Assert.Equal("/title/tv/603", series.GetProperty("url").GetString());

        foreach (var item in Items(body))
        {
            Assert.InRange(item.GetProperty("score").GetInt32(), 0, 100);
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("explanation").GetString()));
            Assert.Contains("Sci-Fi", item.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()));
            Assert.False(item.GetProperty("title").GetProperty("isSample").GetBoolean());
        }
        var scores = Items(body).Select(i => i.GetProperty("score").GetInt32()).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores);              // best match first

        // The candidates came from TMDB's own genre filter (Sci-Fi is 878 for films and 10765 for TV).
        var calls = _f.Handler.Requests.Select(r => r.RequestUri!.PathAndQuery).ToList();
        Assert.Contains(calls, p => p.Contains("discover/movie") && p.Contains("with_genres=878"));
        Assert.Contains(calls, p => p.Contains("discover/tv") && p.Contains("with_genres=10765"));
    }

    [Fact]
    public async Task A_tv_only_request_only_asks_tmdb_for_tv()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var before = _f.Handler.Requests.Count;
        var (status, body) = await AiApi.Mood(c, "something hopeful", "tv");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { ("tv", 603) }, AiApi.Keys(body));
        var newPaths = _f.Handler.Requests.Skip(before).Select(r => r.RequestUri!.AbsolutePath).ToList();
        Assert.NotEmpty(newPaths);
        Assert.All(newPaths, p => Assert.EndsWith("discover/tv", p));       // no film request at all
    }

    [Fact]
    public async Task When_no_candidate_fits_the_answer_is_empty_with_a_notice_not_an_error()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await AiApi.Mood(c, "something hopeful", "movie");     // the stub's films are Action/Sci-Fi, not Drama

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(AiApi.Keys(body));
        Assert.Equal("None of the available titles fit this request.", body.GetProperty("notice").GetString());
        Assert.Equal(2, body.GetProperty("candidateCount").GetInt32());
    }

    [Fact]
    public async Task A_genre_that_does_not_exist_for_tv_is_explained_in_correct_wording_without_asking_tmdb()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var before = _f.Handler.Requests.Count;
        var (status, body) = await AiApi.Mood(c, "something scary", "tv");      // Horror is a film-only genre on TMDB

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(AiApi.Keys(body));
        Assert.Equal("The genre “Horror” does not exist for TV series on TMDB.", body.GetProperty("catalogNotice").GetString());
        Assert.Equal("None of the available titles fit this request.", body.GetProperty("notice").GetString());
        Assert.Equal(before, _f.Handler.Requests.Count);                         // TMDB has no such genre, so nothing was requested

        var both = (await AiApi.Mood(c, "something scary")).Body;                // films and series: the series part is explained, films still searched
        Assert.Equal("“Horror” is a film genre only, so TV series are not included.", both.GetProperty("catalogNotice").GetString());
    }

    [Fact]
    public async Task A_request_the_ai_cannot_understand_gets_a_notice_and_makes_no_tmdb_call()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var before = _f.Handler.Requests.Count;
        var (status, body) = await AiApi.Mood(c, "asdf qwerty");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(AiApi.Keys(body));
        Assert.Equal(MockAIService.NoSignalNotice, body.GetProperty("notice").GetString());
        Assert.Empty(body.GetProperty("interpretation").GetProperty("genres").EnumerateArray());
        Assert.Equal(0, body.GetProperty("candidateCount").GetInt32());
        Assert.Equal(before, _f.Handler.Requests.Count);                     // nothing to search for, so the catalog was not called
    }

    // ---- who may call it, and what is validated ---------------------------------------------------------------------
    [Fact]
    public async Task Visitors_cannot_use_the_ai_api()
    {
        var anon = _f.NewClient();
        var (status, _) = await AiApi.Mood(anon, "something sci-fi");
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_header_is_rejected()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var res = await c.PostAsJsonAsync("/api/ai/mood", new { prompt = "something sci-fi" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Invalid_requests_are_a_400_with_a_clear_message()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        var blank = await AiApi.Mood(c, "   ");
        Assert.Equal(HttpStatusCode.BadRequest, blank.Status);
        Assert.Equal("Your request is required.", blank.Body.GetProperty("error").GetString());

        var tooLong = await AiApi.Mood(c, new string('a', 401));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.Status);
        Assert.Contains("400", tooLong.Body.GetProperty("error").GetString());

        var badType = await AiApi.Mood(c, "something sci-fi", "radio");
        Assert.Equal(HttpStatusCode.BadRequest, badType.Status);
        Assert.Equal("Type must be movie or tv.", badType.Body.GetProperty("error").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await AiApi.SendRaw(c, "null")).StatusCode);                              // an empty JSON body
        Assert.Equal(HttpStatusCode.OK, (await AiApi.Mood(c, new string('a', 400))).Status);                                 // exactly 400 is fine
    }

    [Fact]
    public async Task The_user_id_in_the_request_is_ignored_only_the_cookie_counts()
    {
        var alice = await Api.UserAsync(_f, AiApi.NewUser());
        var bob = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(alice, "movie", 603, 4);

        // Bob's request claims to be Alice, but the server reads the identity from Bob's cookie: Bob has seen nothing.
        var res = await Api.SendAsync(bob, HttpMethod.Post, "/api/ai/mood", new { prompt = "something sci-fi", userId = "alice", UserName = "alice" });
        var body = await AiApi.ReadJson(res);
        Assert.Equal(new[] { ("movie", 603), ("tv", 603) }, AiApi.Keys(body));
        Assert.Equal(0, body.GetProperty("hiddenSeenCount").GetInt32());
    }

    // ---- "unseen titles": rated, reviewed and watched titles can be hidden -------------------------------------------
    [Fact]
    public async Task A_rated_title_is_hidden_and_shown_again_when_the_option_is_off()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(c, "movie", 603, 4.5);

        var hidden = (await AiApi.Mood(c, "something sci-fi")).Body;
        Assert.Equal(new[] { ("tv", 603) }, AiApi.Keys(hidden));
        Assert.Equal(1, hidden.GetProperty("hiddenSeenCount").GetInt32());
        Assert.Equal(3, hidden.GetProperty("candidateCount").GetInt32());

        var shown = (await AiApi.Mood(c, "something sci-fi", hideSeen: false)).Body;
        Assert.Equal(new[] { ("movie", 603), ("tv", 603) }, AiApi.Keys(shown));
        Assert.Equal(0, shown.GetProperty("hiddenSeenCount").GetInt32());
    }

    [Fact]
    public async Task A_title_the_member_only_wrote_a_review_about_is_hidden_too()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Review(c, "tv", 603);                                   // commented, never rated

        var body = (await AiApi.Mood(c, "something sci-fi")).Body;
        Assert.Equal(new[] { ("movie", 603) }, AiApi.Keys(body));
        Assert.Equal(1, body.GetProperty("hiddenSeenCount").GetInt32());
    }

    [Fact]
    public async Task Only_titles_marked_as_watched_are_hidden_planned_ones_stay_visible()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Watchlist(c, "movie", 603, status: null);               // plan to watch
        Assert.Equal(new[] { ("movie", 603), ("tv", 603) }, AiApi.Keys((await AiApi.Mood(c, "something sci-fi")).Body));

        var d = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Watchlist(d, "movie", 603, "watched");
        Assert.Equal(new[] { ("tv", 603) }, AiApi.Keys((await AiApi.Mood(d, "something sci-fi")).Body));
    }

    [Fact]
    public async Task When_everything_that_fits_has_been_seen_the_notice_explains_why()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(c, "movie", 603, 4);
        await AiApi.Rate(c, "tv", 603, 3.5);

        var body = (await AiApi.Mood(c, "something sci-fi")).Body;
        Assert.Empty(AiApi.Keys(body));
        Assert.Equal(2, body.GetProperty("hiddenSeenCount").GetInt32());
        Assert.Contains("already rated, reviewed or watched", body.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task The_request_never_changes_the_members_data()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(c, "movie", 603, 4.5);
        await AiApi.Review(c, "tv", 603);
        await AiApi.Watchlist(c, "movie", 603, "watched");

        var before = (await c.GetFromJsonAsync<JsonElement>("/api/watchlist")).ToString();
        var ratingBefore = (await c.GetFromJsonAsync<JsonElement>("/api/community/movie/603")).GetProperty("mine").ToString();
        for (var i = 0; i < 3; i++) await AiApi.Mood(c, "something sci-fi");
        await AiApi.Mood(c, "something sci-fi", hideSeen: false);

        Assert.Equal(before, (await c.GetFromJsonAsync<JsonElement>("/api/watchlist")).ToString());
        Assert.Equal(ratingBefore, (await c.GetFromJsonAsync<JsonElement>("/api/community/movie/603")).GetProperty("mine").ToString());
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The shared guard on the real HTTP path: a faulty provider cannot change what reaches the browser
// ---------------------------------------------------------------------------------------------------------------------------
public class AiMoodGuardHttpTests : IClassFixture<FaultyAiFactory>
{
    private readonly FaultyAiFactory _f;
    public AiMoodGuardHttpTests(FaultyAiFactory f) => _f = f;

    private static readonly MoodIntent SciFi = new(new[] { "Calm" }, null, new[] { "Sci-Fi" }, Array.Empty<string>(), null);
    private static AiRecommendation R(int id, MediaType type, int score, string why = "because") => new(id, type, score, why, new[] { "Sci-Fi" });

    [Fact]
    public async Task The_provider_only_receives_catalog_candidates_and_only_catalog_titles_come_back()
    {
        MoodDiscoveryRequest? received = null;
        _f.Provider.Interpret = _ => SciFi;
        _f.Provider.Mood = r =>
        {
            received = r;
            return new MoodDiscoveryResponse(new AiProviderInfo("Liar", false, "Genuine AI"), SciFi, new[]
            {
                R(999, MediaType.Movie, 99, "An invented title"),                                  // not a candidate
                R(603, MediaType.Tv, 90, "Pretend this is a film called \"Fake Movie\""),          // a real candidate, but the text is the provider's
                R(603, MediaType.Movie, 80),
                R(603, MediaType.Tv, 70),                                                          // a repeat
                R(603, MediaType.Movie, 400),                                                      // impossible score
            }, null);
        };
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        var (status, body) = await AiApi.Mood(c, "something sci-fi");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { ("tv", 603), ("movie", 603) }, AiApi.Keys(body));                  // the provider's order, invented and repeated ones removed
        Assert.Equal(new[] { "Matrix: The Series", "The Matrix" }, body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetProperty("title").GetString()));
        Assert.Equal("Faulty", body.GetProperty("provider").GetProperty("name").GetString());    // the registered provider's identity, not the claimed one
        Assert.True(body.GetProperty("provider").GetProperty("isMock").GetBoolean());

        Assert.NotNull(received);
        Assert.Equal(new[] { (603, MediaType.Movie), (603, MediaType.Tv), (604, MediaType.Movie) }.OrderBy(k => k),
            received!.Candidates.Select(t => (t.TmdbId, t.MediaType)).OrderBy(k => k));         // exactly what the catalog returned
        Assert.Equal("something sci-fi", received.Prompt);
        Assert.Equal(AiDiscoveryService.MoodResultLimit, received.MaxResults);
    }

    [Fact]
    public async Task Interpreted_genres_are_cleaned_before_the_catalog_is_searched()
    {
        _f.Provider.Interpret = _ => new MoodIntent(new[] { "Calm" }, null, new[] { "Nonsense", "sci-fi" }, Array.Empty<string>(), null);
        _f.Provider.Mood = r => new MoodDiscoveryResponse(_f.Provider.Provider, new MoodIntent(new[] { "Calm" }, null, new[] { "Nonsense", "sci-fi" }, Array.Empty<string>(), null),
            new[] { R(603, MediaType.Movie, 70) }, null);
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        var (status, body) = await AiApi.Mood(c, "something sci-fi");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { "Sci-Fi" }, body.GetProperty("interpretation").GetProperty("genres").EnumerateArray().Select(g => g.GetString()));
    }

    [Fact]
    public async Task Provider_failures_become_clean_messages_that_never_leak_internal_text()
    {
        _f.Provider.Interpret = _ => SciFi;
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        _f.Provider.Mood = _ => throw new AiProviderUnavailableException("INTERNAL: connection string and stack detail");
        var down = await AiApi.Mood(c, "something sci-fi");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, down.Status);
        Assert.Contains("temporarily unavailable", down.Body.GetProperty("error").GetString());
        Assert.DoesNotContain("INTERNAL", down.Body.ToString());

        _f.Provider.Mood = _ => null;                                                              // unusable: the guard raises AiInvalidResponseException
        var broken = await AiApi.Mood(c, "something sci-fi");
        Assert.Equal(HttpStatusCode.BadGateway, broken.Status);
        Assert.DoesNotContain("provider returned", broken.Body.ToString());
        Assert.Contains("could not use", broken.Body.GetProperty("error").GetString());

        _f.Provider.Mood = _ => throw new AiRequestException("The provider refused this request.");   // written for the user, so it is shown
        var refused = await AiApi.Mood(c, "something sci-fi");
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Equal("The provider refused this request.", refused.Body.GetProperty("error").GetString());
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// TMDB outage and sample mode
// ---------------------------------------------------------------------------------------------------------------------------
public class AiMoodOutageTests : IClassFixture<TmdbOutageFactory>
{
    private readonly TmdbOutageFactory _f;
    public AiMoodOutageTests(TmdbOutageFactory f) => _f = f;

    [Fact]
    public async Task When_tmdb_is_down_the_answer_is_a_friendly_503()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await AiApi.Mood(c, "something sci-fi");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("temporarily unavailable", body.GetProperty("error").GetString());
        Assert.DoesNotContain("Exception", body.ToString());
    }

    [Fact]
    public async Task A_request_that_needs_no_catalog_still_works_during_the_outage()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await AiApi.Mood(c, "asdf qwerty");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(MockAIService.NoSignalNotice, body.GetProperty("notice").GetString());
    }
}

public class AiMoodSampleModeTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiMoodSampleModeTests(AppFactory f) => _f = f;

    [Fact]
    public async Task Without_a_tmdb_token_results_are_the_labelled_sample_titles()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await AiApi.Mood(c, "something hopeful");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("sample", body.GetProperty("source").GetString());
        Assert.True(body.GetProperty("isSample").GetBoolean());
        Assert.Contains("Sample data", body.GetProperty("catalogNotice").GetString());

        var keys = AiApi.Keys(body);
        Assert.NotEmpty(keys);
        var known = SampleCatalog.Keys.Select(k => (k.Type == MediaType.Movie ? "movie" : "tv", k.Id)).ToHashSet();
        Assert.All(keys, k => Assert.Contains(k, known));                    // only titles that exist in the sample catalog
        Assert.All(body.GetProperty("items").EnumerateArray(), i =>
        {
            Assert.True(i.GetProperty("title").GetProperty("isSample").GetBoolean());
            Assert.Equal(JsonValueKind.Null, i.GetProperty("title").GetProperty("posterUrl").ValueKind);
        });
    }

    [Fact]
    public async Task The_type_choice_is_respected_in_sample_mode_too()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (_, body) = await AiApi.Mood(c, "something hopeful", "movie");
        Assert.NotEmpty(AiApi.Keys(body));
        Assert.All(AiApi.Keys(body), k => Assert.Equal("movie", k.Type));
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Rate limit
// ---------------------------------------------------------------------------------------------------------------------------
public class AiRateLimitTests
{
    [Fact]
    public void The_default_limit_is_20_requests_a_minute_much_tighter_than_the_catalog_api()
    {
        Assert.Equal(20, new AiOptions().RateLimitPerMinute);
    }

    [Fact]
    public async Task The_limit_is_applied_to_the_ai_endpoints_and_is_configurable()
    {
        using var f = new TinyAiLimitFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await AiApi.Mood(c, "asdf qwerty")).Status);
        var limited = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/mood", new { prompt = "asdf qwerty" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        // Other endpoints keep their own, separate policy.
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/watchlist")).StatusCode);
    }
}
