using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>The follow-then-feed workflow: the feed is always computed from who the viewer follows right now, existing activity included.</summary>
public class FeedFollowFlowTests : IClassFixture<AppFactory>
{
    private readonly FeedKit _k;
    private readonly AppFactory _f;
    public FeedFollowFlowTests(AppFactory f) { _f = f; _k = new FeedKit(f); }

    [Fact]
    public async Task Following_someone_brings_in_their_existing_activity_unfollowing_removes_it_and_nothing_is_listed_twice()
    {
        var (viewer, v) = await _k.ViewerAsync("ff1_v");
        var author = await _k.UserAsync("ff1_a"); var stranger = await _k.UserAsync("ff1_s"); var third = await _k.UserAsync("ff1_t");
        var now = DateTime.UtcNow;
        var rating = await _k.RateAsync(author, 700, 4.5, now.AddDays(-8));                          // made well BEFORE the follow
        var review = await _k.ReviewAsync(author, 701, "Some film", "A review written before anyone followed.", now.AddDays(-5));
        await _k.FollowAsync(author, third, now.AddDays(-2));                                          // the author followed someone
        await _k.RateAsync(stranger, 702, 5, now.AddDays(-1));                                         // an unrelated member's activity

        var empty = await FeedKit.FeedAsync(viewer);                                                   // follows nobody yet
        Assert.Empty(FeedKit.Keys(empty));
        Assert.Equal(0, empty.GetProperty("followingCount").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(viewer, "ff1_a")).StatusCode);
        var after = await FeedKit.FeedAsync(viewer);                                                   // no refresh of anything but the feed itself
        var keys = FeedKit.Keys(after);
        Assert.Equal(3, keys.Count);
        Assert.Equal(keys.Count, keys.Distinct().Count());                                             // no duplicate entries
        Assert.Contains($"rating:{rating}", keys);
        Assert.Contains($"review:{review}", keys);
        Assert.Contains(keys, k => k.StartsWith("follow:"));
        Assert.DoesNotContain("ff1_s", after.GetProperty("items").GetRawText());                       // the unrelated member is nowhere in the list

        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Unfollow(viewer, "ff1_a")).StatusCode);
        var gone = await FeedKit.FeedAsync(viewer);
        Assert.Empty(FeedKit.Keys(gone));
        Assert.Equal(0, gone.GetProperty("followingCount").GetInt32());
    }

    [Fact]
    public async Task A_followed_member_who_is_quiet_gives_an_empty_but_followed_state_and_a_second_follow_adds_nothing_twice()
    {
        var (viewer, _) = await _k.ViewerAsync("ff2_v");
        var quiet = await _k.UserAsync("ff2_q"); var busy = await _k.UserAsync("ff2_b");
        await _k.RateAsync(busy, 710, 4, DateTime.UtcNow.AddDays(-1));
        await FeedKit.Follow(viewer, "ff2_q");
        var quietFeed = await FeedKit.FeedAsync(viewer);
        Assert.Empty(FeedKit.Keys(quietFeed));
        Assert.Equal(1, quietFeed.GetProperty("followingCount").GetInt32());                           // "nothing new" rather than "follow someone"

        await FeedKit.Follow(viewer, "ff2_b"); await FeedKit.Follow(viewer, "ff2_b");                  // following twice is the same as once
        var keys = FeedKit.Keys(await FeedKit.FeedAsync(viewer));
        Assert.Single(keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public async Task Activity_older_than_the_window_is_not_shown_even_when_the_member_is_followed()
    {
        var (viewer, _) = await _k.ViewerAsync("ff3_v");
        var author = await _k.UserAsync("ff3_a");
        await _k.RateAsync(author, 720, 4, DateTime.UtcNow.AddDays(-30));                              // outside the ten-day window
        await FeedKit.Follow(viewer, "ff3_a");
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(viewer)));
    }

    [Fact]
    public async Task The_feed_script_refreshes_itself_when_follows_change_and_never_writes_markup()
    {
        var js = await _f.NewClient().GetStringAsync("/js/feed.js");
        Assert.Contains("BroadcastChannel(\"mtc-follow\")", js);                                       // another page or tab followed someone
        Assert.Contains("mtc-follow-changed", js);                                                     // the storage signal fallback
        Assert.Contains("pageshow", js);                                                               // coming back from the back/forward cache
        Assert.Contains("visibilitychange", js);                                                       // the tab becomes visible again
        Assert.Contains("seen.has(a.key)", js);                                                        // duplicates are skipped
        Assert.Contains("reload()", js);
        var code = Regex.Replace(Regex.Replace(js, @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
        Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(", code);
    }
}
