using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>
/// A TMDB stand-in with a small, controlled catalog for comparison tests. Films: 3101 "Alpha Film" and 3102 "Beta Film" (rich data, same
/// director, shared company and cast member), 3103 "Gamma Film" (almost no data, no votes), 3104 "Delta Film" (only 60 votes, no revenue).
/// Series: 3201 "Show One" and 3202 "Show Two" (rich data, same network and creator), 3203 "Show Three" (zero seasons, no votes).
/// <see cref="Down"/> switches the whole service to an outage.
/// </summary>
public class CompareFactory : TmdbConfiguredFactory
{
    public sealed class Switch { public volatile bool Down; }
    public Switch State { get; }

    public CompareFactory() : this(new Switch()) { }
    private CompareFactory(Switch s) : base(r => s.Down ? TmdbStubs.Json("""{ "status_message": "outage" }""", HttpStatusCode.InternalServerError) : Respond(r)) => State = s;

    private sealed record Spec(int Id, bool Tv, string Name, string Date, string Overview, int Runtime, int Seasons, int Episodes, double Vote, int Votes,
        (int Id, string Name)[] Genres, string[] Companies, string[] Networks, string[] Creators, string[] Directors, string[] Cast, long Budget, long Revenue);

    private static readonly (int, string) Drama = (18, "Drama"), SciFi = (878, "Science Fiction"), Adventure = (12, "Adventure"), Comedy = (35, "Comedy");
    private static readonly string[] None = Array.Empty<string>();

    private static readonly Spec[] Catalog =
    {
        new(3101, false, "Alpha Film", "2010-05-01", "A dream heist.", 148, 0, 0, 8.4, 5000, new[] { Drama, SciFi }, new[] { "Legendary Pictures", "Syncopy" }, None, None, new[] { "Dana Director" }, new[] { "Ana Actor", "Ben Actor", "Cy Actor" }, 160_000_000, 830_000_000),
        new(3102, false, "Beta Film", "2014-11-05", "A voyage through space.", 169, 0, 0, 8.6, 7000, new[] { Drama, Adventure }, new[] { "Legendary Pictures", "Paramount Pictures" }, None, None, new[] { "Dana Director" }, new[] { "Ana Actor", "Dee Actor" }, 165_000_000, 700_000_000),
        new(3103, false, "Gamma Film", "", "", 0, 0, 0, 0, 0, new[] { Drama }, None, None, None, None, None, 0, 0),
        new(3104, false, "Delta Film", "1999-06-01", "A small comedy.", 118, 0, 0, 7.0, 60, new[] { Comedy }, new[] { "Tiny Studio" }, None, None, new[] { "Eli Director" }, new[] { "Fay Actor" }, 20_000_000, 0),
        new(3201, true, "Show One", "2015-09-01", "A family drama.", 45, 5, 62, 8.0, 3000, new[] { Drama }, new[] { "Studio X" }, new[] { "Network A" }, new[] { "Cora Creator" }, None, new[] { "Gus Actor", "Hal Actor" }, 0, 0),
        new(3202, true, "Show Two", "2019-03-01", "A crime drama.", 55, 2, 16, 7.5, 900, new[] { Drama }, new[] { "Studio Y" }, new[] { "Network A", "Network B" }, new[] { "Cora Creator" }, None, new[] { "Gus Actor", "Ivy Actor" }, 0, 0),
        new(3203, true, "Show Three", "", "", 0, 0, 0, 0, 0, None2(), None, None, None, None, None, 0, 0),
    };
    private static (int, string)[] None2() => Array.Empty<(int, string)>();

    private static object Named(string n) => new { name = n };

    private static string Details(Spec s) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = s.Id, [s.Tv ? "name" : "title"] = s.Name, [s.Tv ? "first_air_date" : "release_date"] = s.Date, ["overview"] = s.Overview,
        ["poster_path"] = $"/c{s.Id}.jpg", ["vote_average"] = s.Vote, ["vote_count"] = s.Votes, ["status"] = s.Tv ? "Returning Series" : "Released",
        ["runtime"] = s.Tv ? null : s.Runtime, ["episode_run_time"] = s.Tv && s.Runtime > 0 ? new[] { s.Runtime } : Array.Empty<int>(),
        ["number_of_seasons"] = s.Tv ? s.Seasons : null, ["number_of_episodes"] = s.Tv ? s.Episodes : null,
        ["budget"] = s.Budget, ["revenue"] = s.Revenue,
        ["genres"] = s.Genres.Select(g => new { id = g.Id, name = g.Name }), ["production_companies"] = s.Companies.Select(Named), ["networks"] = s.Networks.Select(Named),
        ["created_by"] = s.Creators.Select(Named),
        ["credits"] = new { cast = s.Cast.Select(c => new { name = c, character = "Role" }), crew = s.Directors.Select(d => new { job = "Director", name = d }) },
    });

    private static object Row(Spec s) => new Dictionary<string, object?>
    {
        ["id"] = s.Id, [s.Tv ? "name" : "title"] = s.Name, [s.Tv ? "first_air_date" : "release_date"] = s.Date, ["overview"] = s.Overview,
        ["poster_path"] = $"/c{s.Id}.jpg", ["vote_average"] = s.Vote, ["vote_count"] = s.Votes, ["genre_ids"] = s.Genres.Select(g => g.Id),
    };

    private static HttpResponseMessage Respond(HttpRequestMessage r)
    {
        var path = r.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query);
        var tv = path.Contains("/tv");
        if (path.EndsWith("search/movie") || path.EndsWith("search/tv") || path.EndsWith("discover/movie") || path.EndsWith("discover/tv"))
        {
            var q = query["query"];
            var rows = Catalog.Where(s => s.Tv == tv && (string.IsNullOrEmpty(q) || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).Select(Row).ToList();
            return TmdbStubs.Json(JsonSerializer.Serialize(new { page = 1, total_pages = 1, total_results = rows.Count, results = rows }));
        }
        var m = System.Text.RegularExpressions.Regex.Match(path, @"/(movie|tv)/(\d+)$");
        if (m.Success && Catalog.FirstOrDefault(s => s.Id == int.Parse(m.Groups[2].Value) && s.Tv == (m.Groups[1].Value == "tv")) is { } spec) return TmdbStubs.Json(Details(spec));
        return TmdbStubs.Json("""{ "success": false, "status_code": 34 }""", HttpStatusCode.NotFound);
    }

    public static string NameOf(int id) => Catalog.First(s => s.Id == id).Name;
}

/// <summary>The comparison endpoint, and what a person sees through it, with a provider that can be swapped for a faulty one.</summary>
public class CompareFaultyFactory : CompareFactory
{
    public FaultyProvider Provider { get; } = new();

    protected override void ConfigureExtra(IWebHostBuilder builder)
    {
        base.ConfigureExtra(builder);
        builder.ConfigureTestServices(s => { s.RemoveAll<IAIProvider>(); s.AddSingleton<IAIProvider>(Provider); });
    }
}

internal static class Cmp
{
    public static object T(int id, string type = "movie") => new { id, type };

    public static async Task<(HttpStatusCode Status, JsonElement Body)> Post(HttpClient c, object[] titles, string? question = null)
    {
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/compare", new { titles, question });
        return (res.StatusCode, await AiApi.ReadJson(res));
    }

    public static async Task<JsonElement> Ok(HttpClient c, object[] titles, string? question = null)
    {
        var (status, body) = await Post(c, titles, question);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    public static JsonElement Row(JsonElement body, string key) => body.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("key").GetString() == key);
    public static bool HasRow(JsonElement body, string key) => body.GetProperty("rows").EnumerateArray().Any(r => r.GetProperty("key").GetString() == key);
    public static string Values(JsonElement row) => string.Join(" | ", row.GetProperty("values").EnumerateArray().Select(v => v.GetString()));
    public static int? Leader(JsonElement row) => row.GetProperty("leader").ValueKind == JsonValueKind.Null ? null : row.GetProperty("leader").GetInt32();
    public static string[] Strings(JsonElement a) => a.EnumerateArray().Select(x => x.GetString()!).ToArray();
}

// ---------------------------------------------------------------------------------------------------------------------------
// Movie-to-movie and TV-to-TV comparisons, end to end
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonResultTests : IClassFixture<CompareFactory>
{
    private readonly CompareFactory _f;
    public ComparisonResultTests(CompareFactory f) => _f = f;
    private Task<HttpClient> Member() => Api.UserAsync(_f, AiApi.NewUser());

    [Fact]
    public async Task Two_films_are_compared_on_server_built_facts_with_relations_and_only_comparable_winners()
    {
        var body = await Cmp.Ok(await Member(), new[] { Cmp.T(3101), Cmp.T(3102) });

        Assert.Equal("movie", body.GetProperty("mediaType").GetString());
        Assert.Equal(new[] { "Alpha Film", "Beta Film" }, body.GetProperty("titles").EnumerateArray().Select(t => t.GetProperty("title").GetString()));
        Assert.True(body.GetProperty("provider").GetProperty("isMock").GetBoolean());
        Assert.Contains("Demo AI", body.GetProperty("provider").GetProperty("label").GetString());
        Assert.Equal("tmdb", body.GetProperty("source").GetString());

        Assert.Equal("2010-05-01 | 2014-11-05", Cmp.Values(Cmp.Row(body, "release")));
        Assert.Equal("148 min | 169 min", Cmp.Values(Cmp.Row(body, "length")));
        Assert.Equal("Drama, Sci-Fi | Drama, Adventure", Cmp.Values(Cmp.Row(body, "genres")));
        Assert.Equal("$160 million | $165 million", Cmp.Values(Cmp.Row(body, "budget")));
        Assert.Equal("$830 million | $700 million", Cmp.Values(Cmp.Row(body, "revenue")));
        Assert.Equal("Legendary Pictures, Syncopy | Legendary Pictures, Paramount Pictures", Cmp.Values(Cmp.Row(body, "production")));
        Assert.Equal("Directed by Dana Director | Directed by Dana Director", Cmp.Values(Cmp.Row(body, "credits")));

        var genres = Cmp.Row(body, "genres");
        Assert.Equal("overlap", genres.GetProperty("relation").GetString());
        Assert.Equal(new[] { "Drama" }, Cmp.Strings(genres.GetProperty("shared")));
        Assert.Equal(new[] { "Drama" }, Cmp.Strings(body.GetProperty("sharedGenres")));
        Assert.Equal(new[] { "Legendary Pictures" }, Cmp.Strings(Cmp.Row(body, "production").GetProperty("shared")));
        Assert.Equal(new[] { "Ana Actor" }, Cmp.Strings(Cmp.Row(body, "cast").GetProperty("shared")));
        Assert.Equal("same", Cmp.Row(body, "credits").GetProperty("relation").GetString());
        Assert.Equal("differs", Cmp.Row(body, "length").GetProperty("relation").GetString());

        // winners only where the metric is comparable: score (both well voted) and revenue (known for both); never length or budget
        var score = Cmp.Row(body, "tmdb_score");
        Assert.Equal("8.4/10 (5,000 votes) | 8.6/10 (7,000 votes)", Cmp.Values(score));
        Assert.Equal(1, Cmp.Leader(score)); Assert.Equal("Higher TMDB score", score.GetProperty("leaderLabel").GetString());
        Assert.Equal(0, Cmp.Leader(Cmp.Row(body, "revenue"))); Assert.Equal("Higher revenue", Cmp.Row(body, "revenue").GetProperty("leaderLabel").GetString());
        Assert.Null(Cmp.Leader(Cmp.Row(body, "length"))); Assert.Null(Cmp.Leader(Cmp.Row(body, "budget"))); Assert.Null(Cmp.Leader(Cmp.Row(body, "release")));

        // no community ratings yet: shown as such, never as zero
        var community = Cmp.Row(body, "community_rating");
        Assert.Equal("No ratings yet | No ratings yet", Cmp.Values(community));
        Assert.Equal("unavailable", community.GetProperty("relation").GetString());
        Assert.DoesNotContain("0/5", Cmp.Values(community));

        // the analysis is the demo's, built from those rows, and each insight cites rows that exist
        var analysis = body.GetProperty("analysis");
        Assert.Contains("Compared 2 films", analysis.GetProperty("summary").GetString());
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("answer").ValueKind);
        Assert.Equal(JsonValueKind.Null, analysis.GetProperty("notice").ValueKind);
        var insights = analysis.GetProperty("insights").EnumerateArray().ToList();
        Assert.InRange(insights.Count, 3, AiLimits.MaxCompareInsights);
        Assert.All(insights, i => Assert.All(i.GetProperty("basis").EnumerateArray(), b => Assert.True(Cmp.HasRow(body, b.GetProperty("key").GetString()!))));
        Assert.Contains(insights, i => i.GetProperty("text").GetString()!.StartsWith("Beta Film has the higher TMDB score"));
        Assert.DoesNotContain("overall", string.Join(" ", insights.Select(i => i.GetProperty("text").GetString())), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Three_films_are_compared_and_a_title_with_too_few_votes_blocks_the_score_winner()
    {
        var body = await Cmp.Ok(await Member(), new[] { Cmp.T(3101), Cmp.T(3102), Cmp.T(3104) });

        Assert.Equal(3, body.GetProperty("titles").GetArrayLength());
        Assert.All(body.GetProperty("rows").EnumerateArray(), r => Assert.Equal(3, r.GetProperty("values").GetArrayLength()));   // one value per title, always
        var score = Cmp.Row(body, "tmdb_score");
        Assert.Equal("8.4/10 (5,000 votes) | 8.6/10 (7,000 votes) | 7.0/10 (60 votes)", Cmp.Values(score));
        Assert.Null(Cmp.Leader(score));                                                                     // 60 votes: not a reliable comparison
        Assert.Contains("Too few TMDB votes", score.GetProperty("note").GetString());

        var revenue = Cmp.Row(body, "revenue");                                                             // unknown for Delta (TMDB says 0): not zero, not a winner
        Assert.Equal("$830 million | $700 million | Not available", Cmp.Values(revenue));
        Assert.Null(Cmp.Leader(revenue));
        Assert.Contains("Not available for “Delta Film”", revenue.GetProperty("note").GetString());
        Assert.Equal(new[] { true, true, false }, revenue.GetProperty("available").EnumerateArray().Select(a => a.GetBoolean()));
        Assert.Empty(Cmp.Strings(body.GetProperty("sharedGenres")));                                        // Comedy shares nothing with the other two
    }

    [Fact]
    public async Task Two_series_are_compared_with_series_facts_networks_and_creators()
    {
        var body = await Cmp.Ok(await Member(), new[] { Cmp.T(3201, "tv"), Cmp.T(3202, "tv") });

        Assert.Equal("tv", body.GetProperty("mediaType").GetString());
        Assert.Equal("5 seasons · 62 episodes | 2 seasons · 16 episodes", Cmp.Values(Cmp.Row(body, "length")));
        Assert.Equal("45 min | 55 min", Cmp.Values(Cmp.Row(body, "episode_length")));
        Assert.Equal("Network A | Network A, Network B", Cmp.Values(Cmp.Row(body, "networks")));
        Assert.Equal(new[] { "Network A" }, Cmp.Strings(Cmp.Row(body, "networks").GetProperty("shared")));
        Assert.Equal("Created by Cora Creator | Created by Cora Creator", Cmp.Values(Cmp.Row(body, "credits")));
        Assert.Equal("Returning Series | Returning Series", Cmp.Values(Cmp.Row(body, "status")));
        Assert.False(Cmp.HasRow(body, "budget")); Assert.False(Cmp.HasRow(body, "revenue"));                // films only
        var score = Cmp.Row(body, "tmdb_score");
        Assert.Equal(0, Cmp.Leader(score));                                                                 // 3,000 and 900 votes: comparable
        Assert.Contains("Show One has the higher TMDB score", body.GetProperty("analysis").GetProperty("insights").EnumerateArray().Select(i => i.GetProperty("text").GetString()).First(t => t!.Contains("TMDB")));
    }

    [Fact]
    public async Task Missing_zero_and_unrated_values_are_never_shown_as_zero()
    {
        var films = await Cmp.Ok(await Member(), new[] { Cmp.T(3101), Cmp.T(3103) });
        Assert.Equal("148 min | Not available", Cmp.Values(Cmp.Row(films, "length")));           // runtime 0 on TMDB
        Assert.Equal("8.4/10 (5,000 votes) | Not rated", Cmp.Values(Cmp.Row(films, "tmdb_score")));   // vote average 0 with 0 votes
        Assert.Equal("$160 million | Not available", Cmp.Values(Cmp.Row(films, "budget")));         // budget 0
        Assert.Equal("2010-05-01 | Not available", Cmp.Values(Cmp.Row(films, "release")));
        Assert.Equal("A dream heist. | Not available", Cmp.Values(Cmp.Row(films, "story")));
        Assert.Equal("partial", Cmp.Row(films, "length").GetProperty("relation").GetString());       // only one title has data: cannot be compared
        Assert.Null(Cmp.Leader(Cmp.Row(films, "tmdb_score")));
        Assert.Contains("Only “Alpha Film” has this information", Cmp.Row(films, "length").GetProperty("note").GetString());

        var shows = await Cmp.Ok(await Member(), new[] { Cmp.T(3201, "tv"), Cmp.T(3203, "tv") });
        Assert.Equal("5 seasons · 62 episodes | Not available", Cmp.Values(Cmp.Row(shows, "length")));  // 0 seasons is "unknown"
        Assert.Equal("8.0/10 (3,000 votes) | Not rated", Cmp.Values(Cmp.Row(shows, "tmdb_score")));
        foreach (var body in new[] { films, shows })
            foreach (var row in body.GetProperty("rows").EnumerateArray())
                Assert.DoesNotContain(row.GetProperty("values").EnumerateArray().Select(v => v.GetString()), v => v is "0" or "0 min" or "0 seasons" or "0.0/10" or "$0" or "0/5");
    }

    [Fact]
    public async Task Community_ratings_are_counted_from_the_database_kept_apart_from_tmdb_and_only_compared_with_enough_ratings()
    {
        using var f = new CompareFactory();
        var alpha = new[] { 5.0, 4.5, 4.0 }; var beta = new[] { 3.0, 3.5, 4.0 };
        foreach (var (a, b) in alpha.Zip(beta))
        {
            var m = await Api.UserAsync(f, AiApi.NewUser());
            await Fy.Rate(m, 3101, a); await Fy.Rate(m, 3102, b);
        }
        await Verify.SeedMember(f, "cmp_sample_fan", sample: true, (3101, 5));                       // a fictional member also rated Alpha

        var me = await Api.UserAsync(f, AiApi.NewUser());
        var body = await Cmp.Ok(me, new[] { Cmp.T(3101), Cmp.T(3102) });
        var row = Cmp.Row(body, "community_rating");

        // recomputed independently from the database rows
        double AvgOf(int id) { using var s = f.Services.CreateScope(); var r = s.ServiceProvider.GetRequiredService<AppDbContext>().Ratings.Where(x => x.TmdbId == id && !x.IsSample).Select(x => x.Stars).ToList(); return Math.Round(r.Average(), 1); }   // real members only
        string F(double v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"{F(AvgOf(3101))}/5 (3 ratings; 1 sample not counted) | {F(AvgOf(3102))}/5 (3 ratings)", Cmp.Values(row));
        Assert.Equal(0, Cmp.Leader(row)); Assert.Equal("Higher community rating", row.GetProperty("leaderLabel").GetString());
        Assert.NotEqual(Cmp.Values(Cmp.Row(body, "tmdb_score")), Cmp.Values(row));                    // two different scales, two different rows

        // a title with fewer than 3 ratings: shown with its count, but nobody is called higher
        var m2 = await Api.UserAsync(f, AiApi.NewUser());
        await Fy.Rate(m2, 3104, 5);
        var few = Cmp.Row(await Cmp.Ok(me, new[] { Cmp.T(3101), Cmp.T(3104) }), "community_rating");
        Assert.EndsWith("| 5.0/5 (1 rating)", Cmp.Values(few));
        Assert.Null(Cmp.Leader(few));
        Assert.Contains("Fewer than 3 community ratings", few.GetProperty("note").GetString());
    }

    [Fact]
    public async Task A_question_is_answered_from_the_facts_and_a_request_for_a_verdict_is_declined()
    {
        var me = await Member();
        var titles = new[] { Cmp.T(3101), Cmp.T(3102) };

        var length = (await Cmp.Ok(me, titles, "Which one is shorter?")).GetProperty("analysis");
        Assert.Equal("Which one is shorter?", length.GetProperty("question").GetString());
        Assert.Contains("Alpha Film: 148 min; Beta Film: 169 min", length.GetProperty("answer").GetString());

        var cast = (await Cmp.Ok(me, titles, "Do they share any actors?")).GetProperty("analysis").GetProperty("answer").GetString()!;
        Assert.Contains("Ana Actor", cast);

        var verdict = (await Cmp.Ok(me, titles, "Which is the best one overall?")).GetProperty("analysis").GetProperty("answer").GetString()!;
        Assert.Contains("I can't pick one title for you from this data", verdict);
        Assert.DoesNotContain("better", verdict, StringComparison.OrdinalIgnoreCase);

        var unknown = (await Cmp.Ok(me, titles, "xyzzy plugh")).GetProperty("analysis").GetProperty("answer").GetString()!;
        Assert.StartsWith("I can only answer from the facts in the table", unknown);

        var mood = (await Cmp.Ok(me, titles, "Which one is scarier?")).GetProperty("analysis").GetProperty("answer").GetString()!;
        Assert.Contains("can't compare plots, moods or themes", mood);

        Assert.Equal(JsonValueKind.Null, (await Cmp.Ok(me, titles, "   ")).GetProperty("analysis").GetProperty("answer").ValueKind);   // blank = no question
    }

    [Fact]
    public async Task Repeating_a_comparison_makes_no_new_tmdb_calls_and_a_cached_comparison_survives_an_outage()
    {
        using var f = new CompareFactory();
        var me = await Api.UserAsync(f, AiApi.NewUser());
        await Cmp.Ok(me, new[] { Cmp.T(3101), Cmp.T(3102) });
        var calls = f.Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("/movie/310"));
        Assert.Equal(2, calls);                                                                         // one details call per title, no more

        await Cmp.Ok(me, new[] { Cmp.T(3102), Cmp.T(3101) });                                           // the same titles in another order
        Assert.Equal(2, f.Handler.Requests.Count(r => r.RequestUri!.AbsolutePath.Contains("/movie/310")));

        f.State.Down = true;                                                                            // TMDB goes down
        var cached = await Cmp.Ok(me, new[] { Cmp.T(3101), Cmp.T(3102) });
        Assert.Equal("148 min | 169 min", Cmp.Values(Cmp.Row(cached, "length")));                      // served from the cache

        var (status, error) = await Cmp.Post(me, new[] { Cmp.T(3101), Cmp.T(3104) });                   // Delta was never fetched: nothing to show
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("temporarily unavailable", error.GetProperty("error").GetString());
        Assert.DoesNotContain("outage", error.GetRawText());
    }
}
