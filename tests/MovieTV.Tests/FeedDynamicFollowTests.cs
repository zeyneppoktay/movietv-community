using System.Net;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The Feed follows the Follow graph dynamically: it is computed on every load from who the viewer follows right now (nothing is copied into a
/// feed table), so a follow brings activity in, an unfollow takes it out, new activity shows up on the next load, blocks and privacy still apply,
/// and nothing is listed twice.
/// </summary>
public class FeedDynamicFollowTests : IClassFixture<AppFactory>
{
    private readonly FeedKit _k;
    public FeedDynamicFollowTests(AppFactory f) => _k = new FeedKit(f);

    [Fact]
    public async Task New_activity_after_the_follow_appears_on_the_next_load_without_any_other_setup()
    {
        var (viewer, _) = await _k.ViewerAsync("dyn2_v");
        var author = await _k.UserAsync("dyn2_a");
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(viewer, "dyn2_a")).StatusCode);
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(viewer)));                                   // followed, but nothing yet

        var rating = await _k.RateAsync(author, 8010, 5);                                              // made AFTER the follow
        var review = await _k.ReviewAsync(author, 8011, "A film", "A review written after the follow.");
        var keys = FeedKit.Keys(await FeedKit.FeedAsync(viewer));                                      // the very next load
        Assert.Contains($"rating:{rating}", keys);
        Assert.Contains($"review:{review}", keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());                                             // no duplicate entries
    }

    [Fact]
    public async Task Unfollowing_removes_the_activity_and_following_again_restores_it_because_the_feed_is_computed_live()
    {
        var (viewer, _) = await _k.ViewerAsync("dyn3_v");
        var author = await _k.UserAsync("dyn3_a");
        var rating = await _k.RateAsync(author, 8020, 4);
        await FeedKit.Follow(viewer, "dyn3_a");
        Assert.Contains($"rating:{rating}", FeedKit.Keys(await FeedKit.FeedAsync(viewer)));

        await FeedKit.Unfollow(viewer, "dyn3_a");
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(viewer)));

        await FeedKit.Follow(viewer, "dyn3_a");
        Assert.Contains($"rating:{rating}", FeedKit.Keys(await FeedKit.FeedAsync(viewer)));
    }

    [Fact]
    public async Task A_block_in_either_direction_and_a_private_profile_hide_a_followed_member_immediately()
    {
        var (viewer, vId) = await _k.ViewerAsync("dyn4_v");
        var blocked = await _k.UserAsync("dyn4_blocked");
        var blocker = await _k.UserAsync("dyn4_blocker");
        var priv = await _k.UserAsync("dyn4_priv");
        var r1 = await _k.RateAsync(blocked, 8030, 3); var r2 = await _k.RateAsync(blocker, 8031, 3); var r3 = await _k.RateAsync(priv, 8032, 3);
        await FeedKit.Follow(viewer, "dyn4_blocked"); await FeedKit.Follow(viewer, "dyn4_blocker"); await FeedKit.Follow(viewer, "dyn4_priv");
        Assert.Equal(new[] { $"rating:{r1}", $"rating:{r2}", $"rating:{r3}" }.OrderBy(x => x), FeedKit.Keys(await FeedKit.FeedAsync(viewer)).OrderBy(x => x));

        await _k.BlockAsync(vId, blocked);                                                              // the viewer blocks one member
        await _k.BlockAsync(blocker, vId);                                                              // another member blocks the viewer
        await _k.SetPublicAsync(priv, false);                                                           // and one member turns private
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(viewer)));                                    // the follow rows stay, nothing leaks
    }

    [Fact]
    public async Task Following_the_same_member_twice_lists_nothing_twice_and_no_feed_is_stored_anywhere()
    {
        var (viewer, _) = await _k.ViewerAsync("dyn6_v");
        var author = await _k.UserAsync("dyn6_a");
        var rating = await _k.RateAsync(author, 8040, 4);
        await FeedKit.Follow(viewer, "dyn6_a"); await FeedKit.Follow(viewer, "dyn6_a");                // a repeated follow is idempotent

        var keys = FeedKit.Keys(await FeedKit.FeedAsync(viewer));
        Assert.Equal(new[] { $"rating:{rating}" }, keys);

        using var db = _k.Db();                                                                         // the only feed-related stored rows are likes
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table' AND name LIKE '%Feed%'").ToListAsync();
        Assert.Equal(new[] { "FeedLikes" }, tables);
    }
}
