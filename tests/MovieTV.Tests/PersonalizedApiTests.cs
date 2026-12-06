using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>
/// A tiny stand-in for TMDB with a known catalog of films and series (genres, votes), so personalised ranking can be asserted exactly.
/// Films: 2101-2104 Drama (2103 +Crime, 2104 +Romance), 2201-2202 Comedy, 2301 Sci-Fi, 2302 Sci-Fi+Thriller, 2401 Horror, 2402 Horror+Comedy.
/// Series: 2501 Drama, 2502 Comedy, 2503 Sci-Fi &amp; Fantasy.
/// </summary>
public class PersonalizedFactory : TmdbConfiguredFactory
{
    private sealed record T(int Id, bool Tv, string Name, double Vote, int Votes, int[] Genres);

    private static readonly T[] Catalog =
    {
        new(2101, false, "Drama One", 8.1, 5000, new[] { 18 }), new(2102, false, "Drama Two", 7.2, 3000, new[] { 18 }),
        new(2103, false, "Drama Crime", 7.9, 4000, new[] { 18, 80 }), new(2104, false, "Drama Romance", 6.8, 3000, new[] { 18, 10749 }),
        new(2201, false, "Funny One", 7.0, 3000, new[] { 35 }), new(2202, false, "Funny Two", 6.5, 3000, new[] { 35, 10751 }),
        new(2301, false, "Space One", 8.3, 6000, new[] { 878 }), new(2302, false, "Space Thriller", 7.5, 3000, new[] { 878, 53 }),
        new(2401, false, "Scary One", 6.6, 3000, new[] { 27 }), new(2402, false, "Scary Comedy", 6.0, 3000, new[] { 27, 35 }),
        new(2501, true, "Show Drama", 8.0, 3000, new[] { 18 }), new(2502, true, "Show Comedy", 7.4, 3000, new[] { 35 }),
        new(2503, true, "Show Scifi", 7.8, 3000, new[] { 10765 }),
        new(2601, false, "Bare Film", 0, 0, Array.Empty<int>()),     // missing data on purpose: no genres, poster, year or votes
    };

    /// <summary>The stub catalog's name for a title id (the names that appear in explanations).</summary>
    public static string? NameOf(int id) => Catalog.FirstOrDefault(t => t.Id == id)?.Name;

    private static readonly Dictionary<int, string> GenreNames = new()
    {
        [18] = "Drama", [35] = "Comedy", [80] = "Crime", [10749] = "Romance", [878] = "Science Fiction", [53] = "Thriller", [27] = "Horror",
        [10751] = "Family", [10765] = "Sci-Fi & Fantasy",
    };

    public PersonalizedFactory() : base(Respond) { }

    private static string Row(T t) =>
        $$"""{ "id": {{t.Id}}, "{{(t.Tv ? "name" : "title")}}": "{{t.Name}}", "{{(t.Tv ? "first_air_date" : "release_date")}}": "{{(t.Genres.Length == 0 ? "" : "2001-01-01")}}", "poster_path": {{(t.Genres.Length == 0 ? "null" : $"\"/p{t.Id}.jpg\"")}}, "overview": "About {{t.Name}}.", "vote_average": {{t.Vote.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "vote_count": {{t.Votes}}, "genre_ids": [{{string.Join(",", t.Genres)}}] }""";

    private static HttpResponseMessage Respond(HttpRequestMessage r)
    {
        var path = r.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query);
        var tv = path.Contains("/tv");
        if (path.EndsWith("discover/movie") || path.EndsWith("discover/tv"))
        {
            var rows = Catalog.Where(t => t.Tv == tv && (query["with_genres"] is not { } g || t.Genres.Contains(int.Parse(g)))).Select(Row).ToList();
            return TmdbStubs.Json($$"""{ "page": 1, "total_pages": 1, "total_results": {{rows.Count}}, "results": [ {{string.Join(",", rows)}} ] }""");
        }
        var m = Regex.Match(path, @"/(movie|tv)/(\d+)$");
        if (m.Success && Catalog.FirstOrDefault(t => t.Id == int.Parse(m.Groups[2].Value) && t.Tv == (m.Groups[1].Value == "tv")) is { } title)
        {
            var genres = string.Join(",", title.Genres.Select(id => $$"""{ "id": {{id}}, "name": "{{GenreNames[id]}}" }"""));
            var year = title.Tv ? "first_air_date" : "release_date";
            return TmdbStubs.Json($$"""{ "id": {{title.Id}}, "{{(title.Tv ? "name" : "title")}}": "{{title.Name}}", "{{year}}": "2001-01-01", "overview": "About {{title.Name}}.", "poster_path": "/p{{title.Id}}.jpg", "vote_average": {{title.Vote.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "vote_count": {{title.Votes}}, "runtime": 100, "genres": [ {{genres}} ], "credits": { "cast": [], "crew": [] } }""");
        }
        return TmdbStubs.Json("""{ "success": false, "status_code": 34 }""", HttpStatusCode.NotFound);
    }
}

internal static class ForYouApi
{
    public static async Task<(HttpStatusCode Status, JsonElement Body)> Get(HttpClient c, string? type = null)
    {
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/personalized", new { type });
        return (res.StatusCode, await AiApi.ReadJson(res));
    }

    public static List<JsonElement> Items(JsonElement body) => body.GetProperty("items").EnumerateArray().ToList();
    public static List<int> Ids(JsonElement body) => Items(body).Select(i => i.GetProperty("title").GetProperty("id").GetInt32()).ToList();

    public static async Task SetPreferences(AppFactory f, string userName, string? favourite, string? avoid)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.Users.Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync();
        var prefs = await db.UserPreferences.SingleOrDefaultAsync(p => p.UserId == id);
        if (prefs is null) db.UserPreferences.Add(prefs = new UserPreferences { UserId = id });
        prefs.FavoriteGenres = favourite ?? ""; prefs.AvoidGenres = avoid ?? "";
        await db.SaveChangesAsync();
    }

    /// <summary>The usual taste used by several tests: loves drama, likes crime drama, dislikes sci-fi, watched one comedy and saved another.</summary>
    public static async Task DramaFan(HttpClient c)
    {
        await AiApi.Rate(c, "movie", 2101, 5);
        await AiApi.Rate(c, "movie", 2103, 4.5);
        await AiApi.Rate(c, "movie", 2301, 2);
        await AiApi.Watchlist(c, "movie", 2201, "watched");
        await AiApi.Watchlist(c, "movie", 2202, null);          // saved, not watched
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Who may call it, new users, sparse data and the non-personalised fallback
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedFallbackApiTests : IClassFixture<PersonalizedFactory>
{
    private readonly PersonalizedFactory _f;
    public PersonalizedFallbackApiTests(PersonalizedFactory f) => _f = f;

    [Fact]
    public async Task Visitors_cannot_use_the_personalized_api()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await ForYouApi.Get(_f.NewClient())).Status);
    }

    [Fact]
    public async Task A_bad_type_is_rejected_with_a_clear_message()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await ForYouApi.Get(c, "documentary");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Type must be movie or tv.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_new_member_gets_a_labelled_non_personalised_fallback_without_scores()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await ForYouApi.Get(c);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.Equal(0, body.GetProperty("taste").GetProperty("ratedCount").GetInt32());
        Assert.Empty(ForYouApi.Items(body));                                        // no personal recommendations and no percentages
        var fallback = body.GetProperty("fallback").EnumerateArray().ToList();
        Assert.NotEmpty(fallback);
        Assert.All(fallback, f => Assert.False(f.TryGetProperty("score", out _)));  // a plain title card: no match score
        Assert.Contains("not personalised", body.GetProperty("fallbackReason").GetString());
        Assert.Contains("You have 0 rated or watched titles", body.GetProperty("fallbackReason").GetString());
        Assert.False(body.GetProperty("collaborative").GetProperty("used").GetBoolean());
        Assert.True(body.GetProperty("provider").GetProperty("isMock").GetBoolean());
        Assert.Contains("Demo AI", body.GetProperty("provider").GetProperty("label").GetString());
    }

    [Fact]
    public async Task Too_little_history_is_still_the_fallback_and_never_suggests_what_the_member_already_has()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(c, "movie", 2101, 5);
        await AiApi.Rate(c, "movie", 2102, 4);                                       // two ratings: one short of the minimum
        var (_, body) = await ForYouApi.Get(c);

        Assert.False(body.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.Equal(2, body.GetProperty("taste").GetProperty("signalCount").GetInt32());
        Assert.Empty(ForYouApi.Items(body));
        var ids = body.GetProperty("fallback").EnumerateArray().Select(t => t.GetProperty("id").GetInt32()).ToList();
        Assert.DoesNotContain(2101, ids); Assert.DoesNotContain(2102, ids);
        Assert.Contains("You have 2 rated or watched titles", body.GetProperty("fallbackReason").GetString());
    }

    [Fact]
    public async Task The_fallback_uses_the_members_saved_favourite_genres_and_respects_avoided_ones()
    {
        var user = AiApi.NewUser();
        var c = await Api.UserAsync(_f, user);
        await ForYouApi.SetPreferences(_f, user, "Comedy, Klingon", "Horror");        // an unknown genre name is ignored, not guessed at
        var (_, body) = await ForYouApi.Get(c, "movie");

        Assert.Equal(new[] { "Comedy" }, body.GetProperty("taste").GetProperty("favoriteGenres").EnumerateArray().Select(g => g.GetString()));
        var fallback = body.GetProperty("fallback").EnumerateArray().ToList();
        Assert.NotEmpty(fallback);
        Assert.All(fallback, f => Assert.Contains("Comedy", f.GetProperty("genres").EnumerateArray().Select(g => g.GetString())));
        Assert.All(fallback, f => Assert.DoesNotContain("Horror", f.GetProperty("genres").EnumerateArray().Select(g => g.GetString())));
        Assert.Contains("favourite genres (Comedy)", body.GetProperty("fallbackReason").GetString());
    }

    [Fact]
    public async Task The_request_cannot_name_another_member_and_each_member_sees_only_their_own_history()
    {
        var a = await Api.UserAsync(_f, AiApi.NewUser());
        var b = await Api.UserAsync(_f, AiApi.NewUser());
        await AiApi.Rate(a, "movie", 2101, 5);
        await AiApi.Rate(b, "movie", 2201, 4); await AiApi.Rate(b, "movie", 2202, 4);

        // A forged "userId" in the body is ignored: the identity comes from the cookie only.
        var forged = await Api.SendAsync(a, HttpMethod.Post, "/api/ai/personalized", new { type = "", userId = "someone-else" });
        var aBody = await AiApi.ReadJson(forged);
        var (_, bBody) = await ForYouApi.Get(b);

        Assert.Equal(1, aBody.GetProperty("taste").GetProperty("ratedCount").GetInt32());
        Assert.Equal(2, bBody.GetProperty("taste").GetProperty("ratedCount").GetInt32());
        Assert.DoesNotContain("someone-else", aBody.GetRawText());
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// A member with enough history: content-based ranking, exclusions, explanations (each test has its own database)
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedContentApiTests
{
    [Fact]
    public async Task A_member_with_history_gets_ranked_grounded_recommendations_with_truthful_explanations()
    {
        using var f = new PersonalizedFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());
        await ForYouApi.DramaFan(c);
        var (status, body) = await ForYouApi.Get(c);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.Equal(new[] { "Drama", "Crime", "Comedy" }, body.GetProperty("taste").GetProperty("topGenres").EnumerateArray().Select(g => g.GetString()));
        Assert.Equal(3, body.GetProperty("taste").GetProperty("ratedCount").GetInt32());
        Assert.Equal(1, body.GetProperty("taste").GetProperty("watchedCount").GetInt32());
        Assert.Equal(1, body.GetProperty("taste").GetProperty("plannedCount").GetInt32());
        Assert.Empty(body.GetProperty("fallback").EnumerateArray());

        var items = ForYouApi.Items(body);
        Assert.NotEmpty(items);

        // Data integrity: real catalog records, no repeats, none that the member already rated, watched or saved.
        var keys = items.Select(i => (i.GetProperty("title").GetProperty("mediaType").GetString()!, i.GetProperty("title").GetProperty("id").GetInt32())).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        var ids = ForYouApi.Ids(body);
        Assert.All(new[] { 2101, 2103, 2301, 2201, 2202 }, had => Assert.DoesNotContain(had, ids));
        Assert.All(items, i => Assert.StartsWith("https://image.tmdb.org/t/p/w342/p", i.GetProperty("title").GetProperty("posterUrl").GetString()));

        // Ranking: ordered best first, clearly spread out, led by the drama closest to what they loved.
        var scores = items.Select(i => i.GetProperty("score").GetInt32()).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores);
        Assert.True(scores.Distinct().Count() >= 3, "scores: " + string.Join(",", scores));
        Assert.True(scores.Max() - scores.Min() >= 10, "scores: " + string.Join(",", scores));
        Assert.Equal(new[] { 2501, 2102 }, ids.Take(2));                               // the two pure dramas lead; equal taste fit, so the better TMDB score (8.0 vs 7.2) goes first
        Assert.True(ids.IndexOf(2102) < ids.IndexOf(2104));                           // a pure drama outranks a drama/romance
        Assert.True(ids.IndexOf(2104) < ids.IndexOf(2402));                           // drama taste outranks a horror comedy

        // Explanations name only titles the member really rated or watched, and never claim similar members here.
        var mine = new[] { "Drama One", "Drama Crime", "Space One", "Funny One" };
        foreach (var i in items)
        {
            var why = i.GetProperty("explanation").GetString()!;
            foreach (Match m in Regex.Matches(why, "“([^”]+)”")) Assert.Contains(m.Groups[1].Value, mine);
            Assert.DoesNotContain("similar", why, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(JsonValueKind.Null, i.GetProperty("evidence").ValueKind);
        }
        Assert.Contains("“Drama One”, which you rated 5.0 out of 5", items[0].GetProperty("explanation").GetString());
        Assert.False(body.GetProperty("collaborative").GetProperty("used").GetBoolean());
        Assert.Contains("Not enough members with similar ratings", body.GetProperty("collaborative").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Reviewed_only_watched_and_saved_titles_are_all_left_out()
    {
        using var f = new PersonalizedFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());
        await ForYouApi.DramaFan(c);
        await AiApi.Review(c, "movie", 2102);                                          // reviewed but never rated: still "seen"
        await AiApi.Watchlist(c, "movie", 2104, "watching");                           // in progress: already on their list

        var (_, body) = await ForYouApi.Get(c, "movie");
        var ids = ForYouApi.Ids(body);
        Assert.DoesNotContain(2102, ids); Assert.DoesNotContain(2104, ids);
        Assert.True(body.GetProperty("hiddenSeenCount").GetInt32() >= 2);
    }

    [Fact]
    public async Task The_type_filter_returns_only_that_media_type()
    {
        using var f = new PersonalizedFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());
        await ForYouApi.DramaFan(c);

        var (_, movies) = await ForYouApi.Get(c, "movie");
        Assert.NotEmpty(ForYouApi.Items(movies));
        Assert.All(ForYouApi.Items(movies), i => Assert.Equal("movie", i.GetProperty("title").GetProperty("mediaType").GetString()));

        var (_, series) = await ForYouApi.Get(c, "tv");
        Assert.NotEmpty(ForYouApi.Items(series));
        Assert.All(ForYouApi.Items(series), i => Assert.Equal("tv", i.GetProperty("title").GetProperty("mediaType").GetString()));
    }

    [Fact]
    public async Task An_avoided_genre_never_appears()
    {
        using var f = new PersonalizedFactory();
        var user = AiApi.NewUser();
        var c = await Api.UserAsync(f, user);
        await ForYouApi.DramaFan(c);
        await ForYouApi.SetPreferences(f, user, null, "Comedy");
        var (_, body) = await ForYouApi.Get(c);

        Assert.NotEmpty(ForYouApi.Items(body));
        Assert.All(ForYouApi.Items(body), i => Assert.DoesNotContain("Comedy", i.GetProperty("title").GetProperty("genres").EnumerateArray().Select(g => g.GetString())));
        Assert.Equal(new[] { "Comedy" }, body.GetProperty("taste").GetProperty("avoidGenres").EnumerateArray().Select(g => g.GetString()));
    }

    [Fact]
    public async Task A_favourite_genre_the_member_saved_counts_in_their_taste()
    {
        using var f = new PersonalizedFactory();
        var user = AiApi.NewUser();
        var c = await Api.UserAsync(f, user);
        await ForYouApi.DramaFan(c);
        await ForYouApi.SetPreferences(f, user, "Horror", null);
        var (_, body) = await ForYouApi.Get(c, "movie");
        Assert.Contains(2402, ForYouApi.Ids(body));                                    // horror comedy now has a reason to be shown
    }

    [Fact]
    public async Task The_same_request_gives_the_same_answer()
    {
        using var f = new PersonalizedFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());
        await ForYouApi.DramaFan(c);
        var one = (await ForYouApi.Get(c)).Body.GetRawText();
        var two = (await ForYouApi.Get(c)).Body.GetRawText();
        Assert.Equal(one, two);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Collaborative filtering end to end (its own database: ratings from other members shape the result)
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedCollaborativeApiTests
{
    [Fact]
    public async Task Titles_loved_by_similar_members_are_recommended_with_server_built_evidence_and_no_identities()
    {
        using var f = new PersonalizedFactory();
        var (nameB, nameC, nameD) = (AiApi.NewUser(), AiApi.NewUser(), AiApi.NewUser());
        var me = await Api.UserAsync(f, AiApi.NewUser());
        var b = await Api.UserAsync(f, nameB); var c = await Api.UserAsync(f, nameC); var d = await Api.UserAsync(f, nameD);

        foreach (var (client, stars) in new[] { (me, new[] { 5.0, 4.5, 2.0 }), (b, new[] { 5.0, 4.0, 2.0 }), (c, new[] { 4.5, 4.5, 1.5 }), (d, new[] { 1.0, 1.0, 5.0 }) })
        {
            await AiApi.Rate(client, "movie", 2101, stars[0]); await AiApi.Rate(client, "movie", 2103, stars[1]); await AiApi.Rate(client, "movie", 2301, stars[2]);
        }
        await AiApi.Rate(b, "movie", 2302, 5); await AiApi.Rate(c, "movie", 2302, 4.5);      // similar members loved Space Thriller (a genre I rated low)
        await AiApi.Rate(d, "movie", 2401, 5);                                                 // the opposite member loved Scary One

        var (status, body) = await ForYouApi.Get(me);
        Assert.Equal(HttpStatusCode.OK, status);
        var items = ForYouApi.Items(body);
        var ids = ForYouApi.Ids(body);

        var backed = items.Single(i => i.GetProperty("title").GetProperty("id").GetInt32() == 2302);
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", backed.GetProperty("evidence").GetString());
        Assert.Contains("Members with similar ratings liked it", backed.GetProperty("explanation").GetString());
        Assert.Contains("Similar members", backed.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()));
        Assert.DoesNotContain(2401, ids);                                                      // a dissimilar member's favourite gives no evidence
        Assert.All(items.Where(i => i.GetProperty("title").GetProperty("id").GetInt32() != 2302), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("evidence").ValueKind));

        var collab = body.GetProperty("collaborative");
        Assert.True(collab.GetProperty("used").GetBoolean());
        Assert.Equal(2, collab.GetProperty("similarMembers").GetInt32());                      // B and C, not the opposite member D
        Assert.Equal(0, collab.GetProperty("sampleMembers").GetInt32());

        // Privacy: nothing identifies the other members.
        var raw = body.GetRawText();
        Assert.DoesNotContain(nameB, raw); Assert.DoesNotContain(nameC, raw); Assert.DoesNotContain(nameD, raw);
        Assert.DoesNotContain("userId", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_hinted_title_the_catalog_does_not_know_is_not_recommended()
    {
        using var f = new PersonalizedFactory();
        var me = await Api.UserAsync(f, AiApi.NewUser());
        var other = await Api.UserAsync(f, AiApi.NewUser());
        foreach (var client in new[] { me, other }) { await AiApi.Rate(client, "movie", 2101, 5); await AiApi.Rate(client, "movie", 2103, 4.5); await AiApi.Rate(client, "movie", 2301, 2); }

        using (var scope = f.Services.CreateScope())   // a rating on an id that the catalog has no record of (as if the title had been removed from TMDB)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var otherId = await db.Users.Where(u => u.Ratings.Any(r => r.TmdbId == 2101)).Select(u => u.Id).ToListAsync();
            Assert.Equal(2, otherId.Count);                                                                // two real members: enough for a hint to exist
            foreach (var uid in otherId) db.Ratings.Add(new Rating { UserId = uid, TmdbId = 2999, MediaType = MediaType.Movie, Stars = 5 });
            await db.SaveChangesAsync();
        }

        var (status, body) = await ForYouApi.Get(me);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain(2999, ForYouApi.Ids(body));
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Failure behaviour and the page
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedOutageApiTests : IClassFixture<TmdbOutageFactory>
{
    private readonly TmdbOutageFactory _f;
    public PersonalizedOutageApiTests(TmdbOutageFactory f) => _f = f;

    [Fact]
    public async Task When_tmdb_is_down_the_member_gets_a_clean_503_and_no_made_up_data()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var (status, body) = await ForYouApi.Get(c);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("temporarily unavailable", body.GetProperty("error").GetString());
        Assert.DoesNotContain("Exception", body.GetRawText());
        Assert.False(body.TryGetProperty("items", out _));
    }
}

public class PersonalizedPageTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public PersonalizedPageTests(AppFactory f) => _f = f;

    [Fact]
    public async Task The_for_you_page_is_public_labels_the_demo_provider_and_asks_visitors_to_log_in()
    {
        var res = await _f.NewClient().GetAsync("/AIDiscovery/ForYou");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("Demo AI", html);
        Assert.Contains("fixed rules, not a language model", html);
        Assert.Contains("You will be asked to log in first", html);
        Assert.Contains("ai-foryou.js", html);
        var nav = Regex.Match(html, "<nav class=\"subnav ai-nav\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery/ForYou\")(?=[^>]*aria-current=\"page\")[^>]*>For you</a>", nav);   // the tab is current on its own page
        Assert.Matches("<a(?=[^>]*href=\"/AIDiscovery\")(?![^>]*aria-current)[^>]*>Mood</a>", nav);
    }

    [Fact]
    public async Task Members_do_not_see_the_log_in_hint()
    {
        var member = await Api.UserAsync(_f, AiApi.NewUser());
        Assert.DoesNotContain("You will be asked to log in first", await member.GetStringAsync("/AIDiscovery/ForYou"));
    }
}
