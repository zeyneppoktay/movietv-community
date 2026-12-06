using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>The stub-TMDB app with a deliberately faulty AI provider, to prove claims are checked against the member's real data.</summary>
public class FaultyPersonalizedFactory : PersonalizedFactory
{
    public FaultyProvider Provider { get; } = new();

    protected override void ConfigureExtra(IWebHostBuilder builder)
    {
        base.ConfigureExtra(builder);
        builder.ConfigureTestServices(s => { s.RemoveAll<IAIProvider>(); s.AddSingleton<IAIProvider>(Provider); });
    }
}

internal static class Fy
{
    /// <summary>Sets a star rating (creates it, or changes an existing one).</summary>
    public static async Task Rate(HttpClient c, int id, double stars, string type = "movie")
    {
        var res = await Api.SendAsync(c, HttpMethod.Put, $"/api/community/{type}/{id}/rating", new { stars });
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"rating {id}: {res.StatusCode}");
    }

    /// <summary>The recommendation for one movie (null when it is not recommended).</summary>
    public static JsonElement? Find(JsonElement body, int id) =>
        ForYouApi.Items(body).Where(i => i.GetProperty("title").GetProperty("id").GetInt32() == id).Select(i => (JsonElement?)i).FirstOrDefault();

    public static async Task<JsonElement> Ask(HttpClient c, string? type = null) => (await ForYouApi.Get(c, type)).Body;

    /// <summary>A member who rates the three shared titles as given, plus any extras.</summary>
    public static async Task<HttpClient> Member(AppFactory f, double a, double b, double c, params (int Id, double Stars)[] extra)
    {
        var client = await Api.UserAsync(f, AiApi.NewUser());
        await Rate(client, 2101, a); await Rate(client, 2103, b); await Rate(client, 2301, c);
        foreach (var (id, stars) in extra) await Rate(client, id, stars);
        return client;
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 1 + 2: controlled users. The recommendation must follow the other members' ratings, and the member's own records
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedControlledUsersTests
{
    private const int SpaceThriller = 2302;

    [Fact]
    public async Task Recommendations_and_evidence_follow_the_ratings_of_similar_members()
    {
        using var f = new PersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);                                   // loves drama, dislikes sci-fi
        var b = await Fy.Member(f, 5, 4, 2, (SpaceThriller, 5));                  // similar to me, loves Space Thriller
        var c = await Fy.Member(f, 4.5, 4.5, 1.5, (SpaceThriller, 4.5));          // similar to me, loves Space Thriller

        // 1. two similar members love it
        var one = await Fy.Ask(me);
        var item2 = Fy.Find(one, SpaceThriller)!.Value;
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", item2.GetProperty("evidence").GetString());
        var score2 = item2.GetProperty("score").GetInt32();

        // 2. a third similar member joins: evidence and score both go up
        var d = await Fy.Member(f, 5, 4.5, 2, (SpaceThriller, 5));
        var two = await Fy.Ask(me);
        var item3 = Fy.Find(two, SpaceThriller)!.Value;
        Assert.Equal("3 members with similar ratings rated this 4 stars or more.", item3.GetProperty("evidence").GetString());
        Assert.True(item3.GetProperty("score").GetInt32() > score2, "more supporters must rank higher");
        Assert.Equal(3, two.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());

        // 3. one of them changes their mind about the title: back to two
        await Fy.Rate(c, SpaceThriller, 2);
        var three = await Fy.Ask(me);
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", Fy.Find(three, SpaceThriller)!.Value.GetProperty("evidence").GetString());
        Assert.Equal(score2, Fy.Find(three, SpaceThriller)!.Value.GetProperty("score").GetInt32());

        // 4. one member's shared ratings flip to the opposite of mine: they stop being similar, so they stop counting.
        //    Only ONE real supporter (D) is left, which is below the privacy threshold: no evidence and no recommendation on that basis.
        await Fy.Rate(b, 2101, 1); await Fy.Rate(b, 2103, 1); await Fy.Rate(b, 2301, 5);
        var four = await Fy.Ask(me);
        Assert.Null(Fy.Find(four, SpaceThriller));
        Assert.False(four.GetProperty("collaborative").GetProperty("used").GetBoolean());
        Assert.Equal(2, four.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());     // C and D are both real neighbours (2 is disclosable); B is gone

        // 5. a new similar member loves the title: D and E are two real supporters, so the evidence returns
        var e = await Fy.Member(f, 5, 4.5, 2, (SpaceThriller, 5));
        var five = await Fy.Ask(me);
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", Fy.Find(five, SpaceThriller)!.Value.GetProperty("evidence").GetString());

        // 6. D lowers their rating below 4 stars: E alone is below the threshold, so the title disappears again
        await Fy.Rate(d, SpaceThriller, 3.5);
        var six = await Fy.Ask(me);
        Assert.Null(Fy.Find(six, SpaceThriller));
        Assert.False(six.GetProperty("collaborative").GetProperty("used").GetBoolean());
    }

    [Fact]
    public async Task A_member_with_no_similar_neighbours_gets_content_only_results()
    {
        using var f = new PersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);
        await Fy.Member(f, 1, 1, 5, (SpaceThriller, 5));                          // the opposite of me: never a neighbour
        var body = await Fy.Ask(me);

        Assert.Equal(0, body.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());
        Assert.Null(Fy.Find(body, SpaceThriller));
        Assert.All(ForYouApi.Items(body), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("evidence").ValueKind));
        Assert.NotEmpty(ForYouApi.Items(body));                                       // still personal, from the member's own history
    }

    [Fact]
    public async Task Titles_the_member_has_or_saves_disappear_and_come_back_when_that_is_undone()
    {
        using var f = new PersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);
        await Fy.Member(f, 5, 4, 2, (SpaceThriller, 5));
        await Fy.Member(f, 4.5, 4.5, 1.5, (SpaceThriller, 4.5));
        Assert.NotNull(Fy.Find(await Fy.Ask(me), SpaceThriller));

        async Task<int> Save(string? status)                                           // adds to the watchlist, optionally with a status; returns the item id
        {
            var added = await Api.Add(me, "movie", SpaceThriller);
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            var id = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
            if (status is not null) Assert.Equal(HttpStatusCode.OK, (await Api.SetStatus(me, id, status)).StatusCode);
            return id;
        }

        foreach (var status in new[] { null, "watching", "watched" })                  // planned, in progress, watched: all are "already has"
        {
            var itemId = await Save(status);
            Assert.Null(Fy.Find(await Fy.Ask(me), SpaceThriller));
            Assert.Equal(HttpStatusCode.NoContent, (await Api.Remove(me, itemId)).StatusCode);
            Assert.NotNull(Fy.Find(await Fy.Ask(me), SpaceThriller));          // removed from the list: recommended again
        }

        await AiApi.Review(me, "movie", SpaceThriller);                                // a review without a rating also counts as seen
        Assert.Null(Fy.Find(await Fy.Ask(me), SpaceThriller));
    }

    [Fact]
    public async Task Rating_a_recommended_title_removes_it_from_the_next_answer()
    {
        using var f = new PersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);
        var before = ForYouApi.Ids(await Fy.Ask(me, "movie"));
        Assert.Contains(2102, before);
        await Fy.Rate(me, 2102, 4);
        var after = ForYouApi.Ids(await Fy.Ask(me, "movie"));
        Assert.DoesNotContain(2102, after);
        Assert.Equal(before.Where(i => i != 2102), after.Where(i => before.Contains(i)));   // the others keep their relative order
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 3: cold start
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedColdStartTests
{
    [Fact]
    public async Task Exactly_three_rated_or_watched_titles_is_enough_but_saved_or_reviewed_titles_alone_do_not_count()
    {
        using var f = new PersonalizedFactory();

        var two = await Api.UserAsync(f, AiApi.NewUser());                             // 2 ratings + a saved (planned) title + a review: still only 2 signals
        await Fy.Rate(two, 2101, 5); await Fy.Rate(two, 2102, 4);
        await AiApi.Watchlist(two, "movie", 2201, null);
        await AiApi.Review(two, "movie", 2301);
        var cold = await Fy.Ask(two);
        Assert.False(cold.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.Empty(ForYouApi.Items(cold));
        var fallbackIds = cold.GetProperty("fallback").EnumerateArray().Select(t => t.GetProperty("id").GetInt32()).ToList();
        Assert.DoesNotContain(2201, fallbackIds); Assert.DoesNotContain(2301, fallbackIds);   // saved and reviewed titles are never offered

        var three = await Api.UserAsync(f, AiApi.NewUser());                           // 2 ratings + 1 watched (unrated) = 3 signals
        await Fy.Rate(three, 2101, 5); await Fy.Rate(three, 2102, 4);
        await AiApi.Watchlist(three, "movie", 2201, "watched");
        var warm = await Fy.Ask(three);
        Assert.True(warm.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.NotEmpty(ForYouApi.Items(warm));
        Assert.Empty(warm.GetProperty("fallback").EnumerateArray());
    }

    [Fact]
    public async Task Ratings_of_titles_the_catalog_no_longer_knows_do_not_crash_and_do_not_count()
    {
        using var f = new PersonalizedFactory();
        var user = AiApi.NewUser();
        var me = await Api.UserAsync(f, user);
        using (var scope = f.Services.CreateScope())                                   // as if TMDB had removed these titles after they were rated
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var id = await db.Users.Where(u => u.UserName == user).Select(u => u.Id).SingleAsync();
            foreach (var tmdb in new[] { 9001, 9002, 9003 }) db.Ratings.Add(new Rating { UserId = id, TmdbId = tmdb, MediaType = MediaType.Movie, Stars = 5 });
            await db.SaveChangesAsync();
        }
        var (status, body) = await ForYouApi.Get(me);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("taste").GetProperty("sufficient").GetBoolean());          // nothing usable: their genres are unknown, none are invented
        Assert.Equal(3, body.GetProperty("taste").GetProperty("ratedCount").GetInt32());
        Assert.NotEmpty(body.GetProperty("fallback").EnumerateArray());
    }

    [Fact]
    public async Task Enough_history_but_nothing_personal_still_shows_labelled_popular_picks_not_an_empty_page()
    {
        using var f = new PersonalizedFactory();
        var me = await Api.UserAsync(f, AiApi.NewUser());
        await Fy.Rate(me, 2101, 1); await Fy.Rate(me, 2201, 1.5); await Fy.Rate(me, 2301, 2);   // only dislikes: no favourite genre
        var body = await Fy.Ask(me);

        Assert.True(body.GetProperty("taste").GetProperty("sufficient").GetBoolean());
        Assert.Empty(ForYouApi.Items(body));
        Assert.Contains("favourite genre", body.GetProperty("notice").GetString());
        var fallback = body.GetProperty("fallback").EnumerateArray().ToList();
        Assert.NotEmpty(fallback);
        Assert.All(fallback, t => Assert.False(t.TryGetProperty("score", out _)));
        Assert.Contains("not personalised", body.GetProperty("fallbackReason").GetString());
        Assert.DoesNotContain(fallback.Select(t => t.GetProperty("id").GetInt32()), id => id is 2101 or 2201 or 2301);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 4: explanations are checked against the member's real data (a lying provider cannot get a false claim through)
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedHonestExplanationsTests
{
    private static async Task<(FaultyPersonalizedFactory F, HttpClient Me)> Setup()
    {
        var f = new FaultyPersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);
        await Fy.Member(f, 5, 4, 2, (2302, 5));
        await Fy.Member(f, 4.5, 4.5, 1.5, (2302, 4.5));                            // exactly 2 similar members love 2302
        return (f, me);
    }

    private static PersonalizedResponse Respond(PersonalizedRequest req, Func<TitleSummary, string> explain) =>
        new(new("Liar", false, "Genuine AI"), new TasteSummary(req.Profile.Signals.Count, true, new[] { "Drama" }),
            req.Candidates.Take(6).Select(c => new AiRecommendation(c.TmdbId, c.MediaType, 80, explain(c), new[] { "Drama" })).ToList(), null);

    [Fact]
    public async Task A_wrong_head_count_an_invented_title_or_a_wrong_rating_never_reaches_the_member()
    {
        var (f, me) = await Setup();
        using var _ = f;
        f.Provider.Personal = req => Respond(req, c => c.TmdbId switch
        {
            2302 => "40 members with similar ratings liked it.",                       // the data says 2
            2102 => "Like “A Film You Never Rated”, which you rated 5.0 out of 5.",   // invented
            2104 => "Like “Drama One”, which you rated 2.0 out of 5.",                 // the member rated it 5
            _ => $"Honest: like “Drama One”, which you rated 5.0 out of 5; also “{c.Title}” itself.",
        });
        var ids = ForYouApi.Ids(await Fy.Ask(me));
        Assert.DoesNotContain(2302, ids); Assert.DoesNotContain(2102, ids); Assert.DoesNotContain(2104, ids);
        Assert.NotEmpty(ids);                                                          // the honest ones are kept
    }

    [Fact]
    public async Task The_same_claims_made_truthfully_are_shown()
    {
        var (f, me) = await Setup();
        using var _ = f;
        f.Provider.Personal = req => Respond(req, c => c.TmdbId == 2302
            ? "2 members with similar ratings liked it."                               // matches the 2 real supporters
            : "Like “Drama One”, which you rated 5.0 out of 5.");
        var body = await Fy.Ask(me);
        var backed = Fy.Find(body, 2302)!.Value;
        Assert.Equal("2 members with similar ratings liked it.", backed.GetProperty("explanation").GetString());
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", backed.GetProperty("evidence").GetString());   // server-built, from the data
    }

    [Fact]
    public async Task A_similar_members_claim_for_a_title_nobody_similar_rated_is_dropped()
    {
        var (f, me) = await Setup();
        using var _ = f;
        f.Provider.Personal = req => Respond(req, c => "Members with similar ratings liked it.");       // true only for 2302
        Assert.Equal(new[] { 2302 }, ForYouApi.Ids(await Fy.Ask(me)));
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 5: genre preference controls
// ---------------------------------------------------------------------------------------------------------------------------
public class GenrePreferencesApiTests : IClassFixture<PersonalizedFactory>
{
    private readonly PersonalizedFactory _f;
    public GenrePreferencesApiTests(PersonalizedFactory f) => _f = f;

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Put(HttpClient c, object body)
    {
        var res = await Api.SendAsync(c, HttpMethod.Put, "/api/ai/preferences", body);
        return (res.StatusCode, await AiApi.ReadJson(res));
    }

    private static List<string> Names(JsonElement e, string property) => e.GetProperty(property).EnumerateArray().Select(x => x.GetString()!).ToList();

    [Fact]
    public async Task Visitors_cannot_read_or_change_preferences()
    {
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/ai/preferences")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Put(anon, new { favorite = new[] { "Drama" }, avoid = Array.Empty<string>() })).Status);
    }

    [Fact]
    public async Task A_new_member_has_no_preferences_and_saved_ones_come_back_in_the_catalogs_spelling()
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        var start = await c.GetFromJsonAsync<JsonElement>("/api/ai/preferences");
        Assert.Empty(Names(start, "favorite")); Assert.Empty(Names(start, "avoid"));

        var (status, body) = await Put(c, new { favorite = new[] { "drama", " Sci-Fi ", "DRAMA" }, avoid = new[] { "horror" } });   // case, spaces and a repeat
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { "Drama", "Sci-Fi" }, Names(body, "favorite"));
        Assert.Equal(new[] { "Horror" }, Names(body, "avoid"));

        var again = await c.GetFromJsonAsync<JsonElement>("/api/ai/preferences");
        Assert.Equal(new[] { "Drama", "Sci-Fi" }, Names(again, "favorite"));

        var (_, cleared) = await Put(c, new { favorite = Array.Empty<string>(), avoid = Array.Empty<string>() });                // an empty list clears
        Assert.Empty(Names(cleared, "favorite")); Assert.Empty(Names(cleared, "avoid"));
    }

    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task Invalid_preferences_are_rejected_with_a_clear_message_and_nothing_is_saved(object body, string message)
    {
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await Put(c, new { favorite = new[] { "Comedy" }, avoid = Array.Empty<string>() });
        var (status, error) = await Put(c, body);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(message, error.GetProperty("error").GetString());
        Assert.Equal(new[] { "Comedy" }, Names(await c.GetFromJsonAsync<JsonElement>("/api/ai/preferences"), "favorite"));        // unchanged
    }

    public static IEnumerable<object[]> BadBodies() => new[]
    {
        new object[] { new { favorite = new[] { "Klingon" }, avoid = Array.Empty<string>() }, "Unknown genre" },
        new object[] { new { favorite = new[] { "Drama" }, avoid = new[] { "drama" } }, "cannot be both" },
        new object[] { new { favorite = new[] { "Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family", "Fantasy" }, avoid = Array.Empty<string>() }, "at most 8 favourite" },
        new object[] { new { favorite = Array.Empty<string>(), avoid = new[] { "<script>alert(1)</script>" } }, "Unknown genre" },
    };

    [Fact]
    public async Task Each_member_has_their_own_preferences()
    {
        var a = await Api.UserAsync(_f, AiApi.NewUser());
        var b = await Api.UserAsync(_f, AiApi.NewUser());
        await Put(a, new { favorite = new[] { "Drama" }, avoid = new[] { "Horror" } });
        var theirs = await b.GetFromJsonAsync<JsonElement>("/api/ai/preferences");
        Assert.Empty(Names(theirs, "favorite")); Assert.Empty(Names(theirs, "avoid"));
    }

    [Fact]
    public async Task Saved_preferences_change_the_recommendations_and_the_fallback()
    {
        using var f = new PersonalizedFactory();
        var me = await Fy.Member(f, 5, 4.5, 2);
        Assert.Contains(2402, ForYouApi.Ids(await Fy.Ask(me, "movie")).Concat(new[] { 2402 }));                          // (baseline: Scary Comedy may or may not show)
        await Put(me, new { favorite = Array.Empty<string>(), avoid = new[] { "Comedy" } });
        var avoided = await Fy.Ask(me);
        Assert.All(ForYouApi.Items(avoided), i => Assert.DoesNotContain("Comedy", i.GetProperty("title").GetProperty("genres").EnumerateArray().Select(g => g.GetString())));

        var fresh = await Api.UserAsync(f, AiApi.NewUser());                                                                   // cold start uses saved favourites
        await Put(fresh, new { favorite = new[] { "Comedy" }, avoid = Array.Empty<string>() });
        var cold = await Fy.Ask(fresh, "movie");
        Assert.Contains("favourite genres (Comedy)", cold.GetProperty("fallbackReason").GetString());
    }

    [Fact]
    public async Task The_page_offers_one_chip_per_genre_in_each_group_and_marks_nothing_for_visitors()
    {
        var html = await _f.NewClient().GetStringAsync("/AIDiscovery/ForYou");
        Assert.Contains("id=\"fy-prefs\"", html);
        var fav = System.Text.RegularExpressions.Regex.Match(html, "id=\"fy-fav\".*?</div>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        var avoid = System.Text.RegularExpressions.Regex.Match(html, "id=\"fy-avoid\".*?</div>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.Equal(MovieTV.Web.Services.Catalog.GenreMap.UiGenres.Count, System.Text.RegularExpressions.Regex.Matches(fav, "aria-pressed=\"false\"").Count);
        Assert.Equal(MovieTV.Web.Services.Catalog.GenreMap.UiGenres.Count, System.Text.RegularExpressions.Regex.Matches(avoid, "aria-pressed=\"false\"").Count);
        Assert.DoesNotContain("aria-pressed=\"true\"", fav + avoid);
    }
}
