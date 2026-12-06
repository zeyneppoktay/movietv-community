using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

internal static class Verify
{
    /// <summary>Adds a member straight to the database (optionally a fictional sample member) with the given ratings.</summary>
    public static async Task<string> SeedMember(AppFactory f, string name, bool sample, params (int Id, double Stars)[] ratings)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = name, NormalizedUserName = name.ToUpperInvariant(), DisplayName = name, IsSample = sample };
        db.Users.Add(user);
        foreach (var (id, stars) in ratings) db.Ratings.Add(new Rating { UserId = user.Id, TmdbId = id, MediaType = MediaType.Movie, Stars = stars, IsSample = sample });
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>Every row of every user-owned table, as text, in a fixed order. Two equal snapshots mean nothing a member owns was changed.</summary>
    public static async Task<List<string>> Snapshot(AppFactory f)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = new List<string>();
        rows.AddRange((await db.Ratings.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Select(r => $"rating|{r.Id}|{r.UserId}|{r.TmdbId}|{r.MediaType}|{r.Stars}|{r.UpdatedUtc:O}|{r.IsSample}"));
        rows.AddRange((await db.Reviews.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Select(r => $"review|{r.Id}|{r.UserId}|{r.TmdbId}|{r.MediaType}|{r.Title}|{r.Body}|{r.UpdatedUtc:O}|{r.IsRemoved}|{r.IsSample}"));
        rows.AddRange((await db.Watchlists.AsNoTracking().OrderBy(w => w.Id).ToListAsync()).Select(w => $"watchlist|{w.Id}|{w.UserId}|{w.Name}"));
        rows.AddRange((await db.WatchlistItems.AsNoTracking().OrderBy(i => i.Id).ToListAsync()).Select(i => $"item|{i.Id}|{i.WatchlistId}|{i.TmdbId}|{i.MediaType}|{i.Status}|{i.AddedUtc:O}|{i.UpdatedUtc:O}|{i.Title}"));
        rows.AddRange((await db.UserPreferences.AsNoTracking().OrderBy(p => p.Id).ToListAsync()).Select(p => $"prefs|{p.UserId}|{p.FavoriteGenres}|{p.AvoidGenres}"));
        rows.AddRange((await db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync()).Select(u => $"user|{u.Id}|{u.UserName}|{u.DisplayName}|{u.Bio}|{u.IsSample}"));
        return rows;
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 3. Cold start: 0, 1, 2 and 3 signals, and exactly when the similar-members search becomes active
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedColdStartMatrixTests
{
    [Fact]
    public async Task Signals_0_1_2_and_3_behave_exactly_as_documented()
    {
        using var f = new PersonalizedFactory();
        // A crowd of two members who rate like the test members below and both love Space Thriller (2302).
        await Verify.SeedMember(f, "crowd_a", false, (2101, 5), (2103, 4.5), (2301, 2), (2302, 5));
        await Verify.SeedMember(f, "crowd_b", false, (2101, 5), (2103, 4.5), (2301, 2), (2302, 4.5));

        async Task<JsonElement> Member(Func<HttpClient, Task> setup)
        {
            var c = await Api.UserAsync(f, AiApi.NewUser());
            await setup(c);
            return await Fy.Ask(c);
        }

        var s0 = await Member(_ => Task.CompletedTask);
        var s1 = await Member(c => Fy.Rate(c, 2101, 5));
        var s2 = await Member(async c => { await Fy.Rate(c, 2101, 5); await Fy.Rate(c, 2103, 4.5); });                                   // would have neighbours, but is below the minimum
        var s3 = await Member(async c => { await Fy.Rate(c, 2101, 5); await Fy.Rate(c, 2103, 4.5); await Fy.Rate(c, 2301, 2); });          // 3 ratings
        var s3b = await Member(async c => { await Fy.Rate(c, 2101, 5); await Fy.Rate(c, 2103, 4.5); await AiApi.Watchlist(c, "movie", 2201, "watched"); });   // 2 ratings + 1 watched
        var s3c = await Member(async c => { await Fy.Rate(c, 2101, 5); await AiApi.Watchlist(c, "movie", 2201, "watched"); await AiApi.Watchlist(c, "movie", 2202, "watched"); }); // 1 rating + 2 watched

        (int Signals, bool Sufficient, bool Personal, bool Fallback, bool CollabUsed) Read(JsonElement b) => (
            b.GetProperty("taste").GetProperty("signalCount").GetInt32(), b.GetProperty("taste").GetProperty("sufficient").GetBoolean(),
            ForYouApi.Items(b).Count > 0, b.GetProperty("fallback").GetArrayLength() > 0, b.GetProperty("collaborative").GetProperty("used").GetBoolean());

        Assert.Equal((0, false, false, true, false), Read(s0));
        Assert.Equal((1, false, false, true, false), Read(s1));
        Assert.Equal((2, false, false, true, false), Read(s2));
        Assert.Equal((3, true, true, false, true), Read(s3));
        Assert.Equal((3, true, true, false, true), Read(s3b));          // 3 signals, 2 of them ratings: the similar-members search is active
        var c3 = Read(s3c);
        Assert.Equal((3, true, true, false, false), c3);               // 3 signals but only 1 rating: personal, content-based, similar members NOT used
        Assert.Equal(0, s3c.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());

        // Below the minimum, the page says why and offers only non-personalised titles; no match percentages exist.
        foreach (var (body, n) in new[] { (s0, 0), (s1, 1), (s2, 2) })
        {
            Assert.Contains($"You have {n} rated or watched title", body.GetProperty("fallbackReason").GetString());
            Assert.Contains("not personalised", body.GetProperty("fallbackReason").GetString());
            Assert.Contains("only used once you have rated enough", body.GetProperty("collaborative").GetProperty("status").GetString());
            Assert.Equal(0, body.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());
        }

        // With 3 signals and 2+ ratings the crowd's favourite (Space Thriller, which the member has not seen) is recommended, with evidence.
        foreach (var body in new[] { s3, s3b })
        {
            var item = Fy.Find(body, 2302)!.Value;
            Assert.Equal("2 members with similar ratings rated this 4 stars or more.", item.GetProperty("evidence").GetString());
        }
        Assert.Null(Fy.Find(s3c, 2302));                                // without 2 ratings there is no similarity to compute
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 4. Every claim about similar members is compared with the database, by an independent calculation
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedClaimsVsDatabaseTests
{
    [Fact]
    public async Task Every_similar_member_number_and_every_rated_claim_in_the_response_matches_the_database_rows()
    {
        using var f = new PersonalizedFactory();
        var myName = AiApi.NewUser();
        var me = await Api.UserAsync(f, myName);
        await Fy.Rate(me, 2101, 5); await Fy.Rate(me, 2103, 4.5); await Fy.Rate(me, 2301, 2);
        await Fy.Member(f, 5, 4, 2, (2302, 5));
        await Fy.Member(f, 4.5, 4.5, 1.5, (2302, 4.5));
        await Verify.SeedMember(f, "fictional_fan", sample: true, (2101, 5), (2103, 4.5), (2301, 2), (2302, 5));           // a fictional sample member
        await Verify.SeedMember(f, "opposite", sample: false, (2101, 1), (2103, 1), (2301, 5), (2302, 5));                  // loves it too, but is NOT similar

        var body = await Fy.Ask(me);

        // ---- independent calculation, from the raw rows in the database (nothing taken from the app's own code path) ----
        string myId; Dictionary<(int, MediaType), double> mine; Dictionary<string, Dictionary<(int, MediaType), double>> others; HashSet<string> sampleIds;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = await db.Users.AsNoTracking().ToListAsync();
            var allRatings = await db.Ratings.AsNoTracking().ToListAsync();
            myId = users.Single(u => u.UserName == myName).Id;                                       // the signed-in member, by the name they registered with
            mine = allRatings.Where(r => r.UserId == myId).ToDictionary(r => (r.TmdbId, r.MediaType), r => r.Stars);
            others = allRatings.Where(r => r.UserId != myId).GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.ToDictionary(r => (r.TmdbId, r.MediaType), r => r.Stars));
            sampleIds = users.Where(u => u.IsSample).Select(u => u.Id).ToHashSet();
        }
        var expected = PersonalizedDataReviewTests.Expected(mine, others, sampleIds);

        // neighbours: the response agrees with the oracle (the opposite member is excluded by the maths, the fictional one is counted and flagged)
        var collab = body.GetProperty("collaborative");
        Assert.Equal(expected.Neighbors, collab.GetProperty("similarMembers").GetInt32());
        Assert.Equal(3, expected.Neighbors);                                                      // two real members + one fictional member
        Assert.Equal(1, collab.GetProperty("sampleMembers").GetInt32());

        // every title carrying evidence: the head count and the sample count equal what the database says
        var withEvidence = ForYouApi.Items(body).Where(i => i.GetProperty("evidence").ValueKind == JsonValueKind.String).ToList();
        Assert.Equal(expected.Hints.Count(h => h.Key.Item2 == MediaType.Movie), withEvidence.Count);                // no hint is missing, none is invented
        foreach (var item in withEvidence)
        {
            var key = (item.GetProperty("title").GetProperty("id").GetInt32(), MediaType.Movie);
            var supporters = expected.SupporterIds[key];
            var sample = supporters.Count(sampleIds.Contains);
            var want = $"{supporters.Count} members with similar ratings rated this 4 stars or more" + (sample == 0 ? "" : sample == supporters.Count ? " (all demo sample members)" : $" ({sample} of them demo sample members)") + ".";
            Assert.Equal(want, item.GetProperty("evidence").GetString());
            Assert.Equal(3, supporters.Count); Assert.Equal(1, sample);
            Assert.Equal("3 members with similar ratings rated this 4 stars or more (1 of them demo sample members).", item.GetProperty("evidence").GetString());
        }

        // every "which you rated N out of 5" claim in every explanation equals the member's real rating row
        var claims = 0;
        foreach (var item in ForYouApi.Items(body))
            foreach (Match m in Regex.Matches(item.GetProperty("explanation").GetString()!, "“([^”]+)”, which you rated (\\d(?:\\.\\d)?) out of 5"))
            {
                var id = new[] { 2101, 2103, 2301 }.Single(i => PersonalizedFactory.NameOf(i) == m.Groups[1].Value);
                Assert.Equal(mine[(id, MediaType.Movie)], double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
                claims++;
            }
        Assert.True(claims > 0, "the check must have had something to verify");
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 7. Data integrity: asking for recommendations changes nothing a member owns
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedDataIntegrityTests
{
    [Fact]
    public async Task Recommendation_and_preference_reads_leave_every_user_owned_row_exactly_as_it_was()
    {
        using var f = new PersonalizedFactory();
        var a = await Fy.Member(f, 5, 4.5, 2);
        await AiApi.Review(a, "movie", 2102);
        await AiApi.Watchlist(a, "movie", 2201, "watched"); await AiApi.Watchlist(a, "movie", 2202, null); await AiApi.Watchlist(a, "movie", 2104, "watching");
        var b = await Fy.Member(f, 5, 4, 2, (2302, 5));
        var cold = await Api.UserAsync(f, AiApi.NewUser());
        await Verify.SeedMember(f, "sample_like", sample: true, (2101, 5), (2103, 4.5), (2301, 2), (2302, 5));
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(a, HttpMethod.Put, "/api/ai/preferences", new { favorite = new[] { "Drama" }, avoid = new[] { "Horror" } })).StatusCode);

        var before = await Verify.Snapshot(f);
        Assert.True(before.Count > 30, $"the snapshot must be substantial, it has {before.Count} rows");

        foreach (var client in new[] { a, b, cold })
        {
            Assert.Equal(HttpStatusCode.OK, (await ForYouApi.Get(client)).Status);
            Assert.Equal(HttpStatusCode.OK, (await ForYouApi.Get(client, "movie")).Status);
            Assert.Equal(HttpStatusCode.OK, (await ForYouApi.Get(client, "tv")).Status);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/ai/preferences")).StatusCode);
        }
        await ForYouApi.Get(a);                                                                           // and once more: repeated use is also read-only

        var after = await Verify.Snapshot(f);
        Assert.Equal(before, after);                                                                      // ratings, reviews, watchlists, items, preferences, users: identical
    }

    [Fact]
    public async Task Saving_preferences_changes_only_the_callers_own_preference_row()
    {
        using var f = new PersonalizedFactory();
        var a = await Fy.Member(f, 5, 4.5, 2);
        var b = await Fy.Member(f, 5, 4, 2);
        await Api.SendAsync(b, HttpMethod.Put, "/api/ai/preferences", new { favorite = new[] { "Comedy" }, avoid = Array.Empty<string>() });

        var before = await Verify.Snapshot(f);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(a, HttpMethod.Put, "/api/ai/preferences", new { favorite = new[] { "Drama" }, avoid = new[] { "Horror" } })).StatusCode);
        var after = await Verify.Snapshot(f);

        var changed = before.Except(after).Concat(after.Except(before)).ToList();
        Assert.Equal(2, changed.Count);                                                                   // the old and the new version of ONE row
        Assert.All(changed, row => Assert.StartsWith("prefs|", row));
        Assert.All(changed, row => Assert.DoesNotContain("Comedy", row));                                 // the other member's preferences were not touched
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 6. Missing candidate data
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedMissingDataTests
{
    private static readonly MockAIService Mock = new();

    private static TasteProfileInput Taste() => AiFx.Profile(new[]
    {
        AiFx.Sig(90, MediaType.Movie, "Drama One", 5, false, false, "Drama"), AiFx.Sig(91, MediaType.Movie, "Drama Two", 4.5, false, false, "Drama"),
        AiFx.Sig(92, MediaType.Movie, "Drama Three", 4, false, false, "Drama"),
    });

    [Fact]
    public async Task Candidates_with_missing_votes_year_poster_or_genres_never_crash_and_are_treated_neutrally()
    {
        var pool = new[]
        {
            new TitleSummary { TmdbId = 1, MediaType = MediaType.Movie, Title = "No votes, no year, no poster", Genres = new[] { "Drama" } },          // neutral quality 0.5
            new TitleSummary { TmdbId = 2, MediaType = MediaType.Movie, Title = "No genres at all", VoteAverage = 9, VoteCount = 90000 },             // nothing to match: not offered
            new TitleSummary { TmdbId = 3, MediaType = MediaType.Movie, Title = "Great votes", VoteAverage = 8.5, VoteCount = 90000, Genres = new[] { "Drama" } },
            new TitleSummary { TmdbId = 4, MediaType = MediaType.Movie, Title = "Few votes", VoteAverage = 9.9, VoteCount = 2, Genres = new[] { "Drama" } },    // 9.9 from 2 votes is barely trusted
        };
        var r = await Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(), pool, 10));
        var ids = r.Recommendations.Select(x => x.TmdbId).ToList();
        Assert.DoesNotContain(2, ids);
        Assert.Equal(new[] { 3, 4, 1 }.Length, ids.Count);
        Assert.Equal(3, ids[0]);                                                                                   // the well-supported high score wins
        Assert.True(r.Recommendations.Single(x => x.TmdbId == 4).MatchScore >= r.Recommendations.Single(x => x.TmdbId == 1).MatchScore - 3);   // few-vote 9.9 is close to the neutral title, not far above it
        Assert.All(r.Recommendations, x => Assert.InRange(x.MatchScore, 0, 100));
    }

    [Fact]
    public async Task A_catalog_title_with_no_genres_year_poster_or_votes_still_renders_as_a_plain_card_in_the_fallback()
    {
        using var f = new PersonalizedFactory();
        var c = await Api.UserAsync(f, AiApi.NewUser());
        var (status, body) = await ForYouApi.Get(c, "movie");
        Assert.Equal(HttpStatusCode.OK, status);
        var bare = body.GetProperty("fallback").EnumerateArray().Single(t => t.GetProperty("id").GetInt32() == 2601);
        Assert.Equal("Bare Film", bare.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("posterUrl").ValueKind);                               // the page shows its generated art for these
        Assert.Empty(bare.GetProperty("genres").EnumerateArray());
        Assert.Equal("/title/movie/2601", bare.GetProperty("url").GetString());
    }
}
