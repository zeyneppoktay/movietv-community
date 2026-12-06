using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Matching;
using Activity = MovieTV.Web.Services.Matching.MoodMemberRecommender.Activity;

namespace MovieTV.Tests;

/// <summary>The score behind AI Member Recommendations: pure rules, no database.</summary>
public class MoodMemberScoreTests
{
    private static Activity A(double? stars, params string[] genres) => new(genres, stars, null);
    private static readonly string[] None = Array.Empty<string>();

    [Fact]
    public void A_member_who_loves_the_mood_scores_above_the_threshold_and_one_who_does_not_stays_below()
    {
        var fan = MoodMemberRecommender.Score(new[] { "Comedy" }, None, new[] { A(5, "Comedy"), A(4.5, "Comedy", "Family"), A(5, "Comedy") }, new[] { "Comedy" });
        var other = MoodMemberRecommender.Score(new[] { "Comedy" }, None, new[] { A(2, "Comedy"), A(2.5, "Comedy"), A(5, "Horror") }, None);
        Assert.True(fan >= MoodMemberRecommender.MinPercent, $"fan {fan}");
        Assert.True(other < MoodMemberRecommender.MinPercent, $"other {other}");
    }

    [Fact]
    public void Too_little_data_gives_no_score_at_all()
    {
        Assert.Null(MoodMemberRecommender.Score(new[] { "Comedy" }, None, new[] { A(5, "Comedy"), A(5, "Comedy") }, new[] { "Comedy" }));            // two titles
        Assert.Null(MoodMemberRecommender.Score(new[] { "Comedy" }, None, new[] { A(5, "Comedy"), A(5, "Horror"), A(5, "Horror") }, new[] { "Comedy" }));   // one in the mood
        Assert.Null(MoodMemberRecommender.Score(new[] { "Comedy" }, None, new[] { A(null, "Comedy"), A(null, "Comedy"), A(null, "Comedy") }, None));    // no rating
        Assert.Null(MoodMemberRecommender.Score(None, None, new[] { A(5, "Comedy"), A(5, "Comedy"), A(5, "Comedy") }, None));                           // no mood genre
    }

    [Fact]
    public void Liking_a_genre_the_viewer_wants_to_avoid_lowers_the_score()
    {
        var activity = new[] { A(5, "Comedy"), A(5, "Comedy"), A(5, "Comedy", "Horror") };
        Assert.True(MoodMemberRecommender.Score(new[] { "Comedy" }, new[] { "Horror" }, activity, None) < MoodMemberRecommender.Score(new[] { "Comedy" }, None, activity, None));
    }
}

/// <summary>Member recommendations and the Feed's fictional demo activity through the running application (sample catalog, throwaway database).</summary>
public class MoodMembersAndShowcaseTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly FeedKit _k;
    public MoodMembersAndShowcaseTests(AppFactory f) { _f = f; _k = new FeedKit(f); }

    private async Task<string> FanAsync(string name, bool isPublic = true, bool optedIn = true, int titles = 3)
    {
        var id = await _k.UserAsync(name, isPublic);
        using (var db = _k.Db()) await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ShowInSimilarity, optedIn));
        foreach (var t in new[] { 150540, 496243 }.Take(Math.Min(titles, 2))) await _k.RateAsync(id, t, 5);      // Inside Out, Parasite: both Comedy
        if (titles > 2) await _k.RateAsync(id, 97546, 5, type: MediaType.Tv);                                      // Ted Lasso: Comedy
        using (var db = _k.Db()) { db.UserPreferences.Add(new UserPreferences { UserId = id, FavoriteGenres = "Comedy" }); await db.SaveChangesAsync(); }
        return id;
    }

    private static async Task<JsonElement> Ask(HttpClient c)
    {
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/mood/members", new { genres = new[] { "Comedy" }, avoidGenres = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<string> Names(JsonElement r) => r.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userName").GetString()!).ToList();

    [Fact]
    public async Task Only_eligible_members_at_eighty_percent_or_more_are_recommended()
    {
        var (viewer, viewerId) = await _k.ViewerAsync("mm_viewer");
        await FanAsync("mm_fan");
        await FanAsync("mm_private", isPublic: false);
        await FanAsync("mm_notopted", optedIn: false);
        await FanAsync("mm_thin", titles: 2);
        var blocker = await FanAsync("mm_blocker");
        await _k.BlockAsync(blocker, viewerId);
        var cool = await _k.UserAsync("mm_cool");
        using (var db = _k.Db()) await db.Users.Where(u => u.Id == cool).ExecuteUpdateAsync(s => s.SetProperty(u => u.ShowInSimilarity, true));
        foreach (var t in new[] { 150540, 496243, 27205 }) await _k.RateAsync(cool, t, 2);

        var r = await Ask(viewer);
        Assert.Equal(new[] { "mm_fan" }, Names(r));                                       // private, not opted in, thin, blocked, lukewarm, sample, demo: all out
        var item = r.GetProperty("items")[0];
        Assert.True(item.GetProperty("percent").GetInt32() >= 80);
        Assert.Equal("/u/mm_fan", item.GetProperty("profileUrl").GetString());
        Assert.True(item.GetProperty("canFollow").GetBoolean());
        Assert.Contains("Comedy", item.GetProperty("explanation").GetString());
        Assert.DoesNotContain("5", item.GetProperty("explanation").GetString());         // no star value of theirs
        Assert.True(r.GetProperty("insufficientCount").GetInt32() >= 1);
        Assert.Equal(80, r.GetProperty("minimumPercent").GetInt32());

        await _k.FollowAsync(viewerId, (await IdOf("mm_fan")));
        var followed = (await Ask(viewer)).GetProperty("items")[0];
        Assert.False(followed.GetProperty("canFollow").GetBoolean()); Assert.True(followed.GetProperty("viewerFollows").GetBoolean());
    }

    private async Task<string> IdOf(string name) { using var db = _k.Db(); return (await db.Users.SingleAsync(u => u.UserName == name)).Id; }

    [Fact]
    public async Task Visitors_cannot_ask_and_a_sample_identity_sees_no_real_member()
    {
        var visitor = await Api.SendAsync(_f.NewClient(), HttpMethod.Post, "/api/ai/mood/members", new { genres = new[] { "Comedy" } });
        Assert.NotEqual(HttpStatusCode.OK, visitor.StatusCode);
        var (c, id) = await _k.ViewerAsync("mm_sampleviewer");
        await FanAsync("mm_fan2");
        using (var db = _k.Db()) await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSample, true));
        Assert.Empty(Names(await Ask(c)));
    }

    [Fact]
    public async Task The_follow_based_match_percentage_is_unaffected_by_asking_for_mood_recommendations()
    {
        var (viewer, viewerId) = await _k.ViewerAsync("mm_matcher", isPublic: true);
        using (var db = _k.Db()) await db.Users.Where(u => u.Id == viewerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.ShowInSimilarity, true));
        await FanAsync("mm_matchfan");
        await _k.RateAsync(viewerId, 150540, 5); await _k.RateAsync(viewerId, 496243, 2); await _k.RateAsync(viewerId, 97546, 4, type: MediaType.Tv);
        var before = await viewer.GetStringAsync("/api/matches/mm_matchfan");
        await Ask(viewer);
        Assert.Equal(before, await viewer.GetStringAsync("/api/matches/mm_matchfan"));
    }

    // ---- feed demo activity -----------------------------------------------------------------------------------------
    [Fact]
    public async Task The_demo_activity_is_labelled_dated_apart_newest_first_and_kept_out_of_the_real_feed()
    {
        var (c, v) = await _k.ViewerAsync("sc_viewer");
        var friend = await _k.UserAsync("sc_friend");
        await _k.FollowAsync(v, friend);
        var real = $"rating:{await _k.RateAsync(friend, 27205, 4)}";

        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(new[] { real }, FeedKit.Keys(feed));                                  // real activity intact, nothing mixed in
        Assert.Equal(1, feed.GetProperty("total").GetInt32());
        var show = feed.GetProperty("showcase").EnumerateArray().ToList();
        Assert.Equal(7, show.Count);
        Assert.Equal(7, show.Select(s => s.GetProperty("key").GetString()).Distinct().Count());
        Assert.Equal(new[] { "comment", "rating", "review" }, show.Select(s => s.GetProperty("type").GetString()!).Distinct().OrderBy(x => x));
        var times = show.Select(s => s.GetProperty("whenUtc").GetDateTime()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times); Assert.Equal(7, times.Distinct().Count());
        Assert.All(show, s =>
        {
            Assert.Equal("Sample / Demo", s.GetProperty("label").GetString());
            Assert.EndsWith("(fictional)", s.GetProperty("actorName").GetString());
            Assert.Contains("Fictional demo content", s.GetProperty("disclaimer").GetString());
        });
        Assert.Equal(new[] { "balcony_bruno (fictional)", "credits_cass (fictional)", "intermission_ivy (fictional)" },
            show.Select(s => s.GetProperty("actorName").GetString()!).Distinct().OrderBy(x => x, StringComparer.Ordinal));
        var raw = show.Aggregate("", (all, s) => all + s.GetRawText());                       // no real public figure is named anywhere
        foreach (var name in new[] { "Putin", "Erdo", "Kim Jong", "Trump" }) Assert.DoesNotContain(name, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(FeedKit.Keys(feed).Where(k => k.StartsWith("showcase")));
        Assert.Equal(0, (await FeedKit.FeedAsync(c, 2)).GetProperty("showcase").GetArrayLength());
        var like = await Api.SendAsync(c, HttpMethod.Post, "/api/feed/likes/showcase:1", new { });
        Assert.Equal(HttpStatusCode.NotFound, like.StatusCode);

        using var db = _k.Db();                                                            // nothing was stored: no account, rating or review
        Assert.False(await db.Users.AnyAsync(u => u.UserName == "balcony_bruno" || u.UserName == "credits_cass" || u.UserName == "intermission_ivy"));
    }

    [Fact]
    public async Task Without_demo_mode_there_is_no_demo_activity()
    {
        using var f = new DemoOffAppFactory();
        var c = await Api.UserAsync(f, "sc_prod_viewer");
        Assert.Equal(0, (await FeedKit.FeedAsync(c)).GetProperty("showcase").GetArrayLength());
    }
}
