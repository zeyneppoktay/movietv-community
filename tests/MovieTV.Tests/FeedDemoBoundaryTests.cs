using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>
/// The demo/real boundary for the friends activity feed and likes, in BOTH directions. A signed-in sample actor is made by registering a
/// normal login and then marking the account IsSample (the same situation as a demo identity signed in through the demo button).
/// </summary>
public class FeedDemoBoundaryTests : IClassFixture<AppFactory>
{
    private readonly FeedKit _k;
    public FeedDemoBoundaryTests(AppFactory f) => _k = new FeedKit(f);

    private async Task MakeSampleAsync(string id)
    {
        using var db = _k.Db();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSample, true));
    }

    [Fact]
    public async Task A_sample_viewer_has_no_real_feed_even_with_a_stale_follow_row()
    {
        var (c, v) = await _k.ViewerAsync("fdb_v1");
        var a = await _k.UserAsync("fdb_a1");
        await _k.RateAsync(a, 300, 4);
        await _k.FollowAsync(v, a);                                                               // would put the rating in a real viewer's feed
        Assert.Single(FeedKit.Keys(await FeedKit.FeedAsync(c)));

        await MakeSampleAsync(v);                                                                 // now the viewer is a demo actor
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    [Fact]
    public async Task A_sample_actor_cannot_like_or_unlike_a_real_members_activity()
    {
        var (c, v) = await _k.ViewerAsync("fdb_v2");
        var a = await _k.UserAsync("fdb_a2");
        var key = $"rating:{await _k.RateAsync(a, 301, 5)}";
        await _k.FollowAsync(v, a);                                                               // a stale row, so only the guard stops the like
        await MakeSampleAsync(v);

        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Like(c, key)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Unlike(c, key)).StatusCode);
        Assert.Equal(0, await _k.LikeRowsAsync(key));
    }

    [Fact]
    public async Task A_real_member_cannot_like_a_sample_members_activity_the_other_direction()
    {
        var (c, v) = await _k.ViewerAsync("fdb_v3");
        var s = await _k.UserAsync("fdb_s3", isSample: true);
        var key = $"rating:{await _k.RateAsync(s, 302, 5, sample: true)}";
        await _k.FollowAsync(v, s);                                                               // a stale row the follow API would refuse today

        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Like(c, key)).StatusCode);
        Assert.Equal(0, await _k.LikeRowsAsync(key));
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));                                   // and it is not in the real feed either
    }

    [Fact]
    public async Task Sample_activity_and_sample_likes_never_reach_a_real_members_feed_or_counts()
    {
        var (c, v) = await _k.ViewerAsync("fdb_v4");
        var a = await _k.UserAsync("fdb_a4");
        var key = $"rating:{await _k.RateAsync(a, 303, 4)}";
        await _k.FollowAsync(v, a);
        var s = await _k.UserAsync("fdb_s4", isSample: true);
        using (var db = _k.Db())
        {
            db.FeedLikes.Add(new FeedLike { UserId = s, ActivityKey = key, CreatedUtc = DateTime.UtcNow });   // a like row written outside the API
            await db.SaveChangesAsync();
        }
        await _k.RateAsync(s, 304, 5, sample: true);

        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(new[] { key }, FeedKit.Keys(feed));                                          // only the real member's activity
        Assert.Equal(0, feed.GetProperty("items")[0].GetProperty("likeCount").GetInt32());        // the sample like is not counted
    }

    [Fact]
    public async Task A_real_member_still_likes_a_followed_real_members_activity_as_before()
    {
        var (c, v) = await _k.ViewerAsync("fdb_v5");
        var a = await _k.UserAsync("fdb_a5");
        var key = $"rating:{await _k.RateAsync(a, 305, 4)}";
        await _k.FollowAsync(v, a);
        var res = await FeedKit.Like(c, key);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(1, await _k.LikeRowsAsync(key));
    }
}
