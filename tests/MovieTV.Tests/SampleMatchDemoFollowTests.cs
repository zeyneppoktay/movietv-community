using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;

namespace MovieTV.Tests;

/// <summary>The six labelled Sample members of the Matches demo: open profiles, followable by real members, and nothing else changes.</summary>
public class SampleMatchDemoFollowTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public SampleMatchDemoFollowTests(AppFactory f) => _f = f;

    private static readonly string[] Six = SampleMatchDemoData.Members.Select(m => m.UserName).ToArray();

    private async Task SeedAsync()
    {
        using var scope = _f.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<SampleMatchDemoSeeder>().SeedAsync();
    }

    private static MatchingKit.R[] Mine() => [MatchingKit.Tv(1396, 4), MatchingKit.Tv(2316, 4.5), MatchingKit.Tv(69740, 3.5), MatchingKit.Tv(4057, 4)];

    [Fact]
    public async Task All_six_profiles_open_with_their_sample_labels_bio_and_rated_titles()
    {
        await SeedAsync();
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smf_v"), true, true);
        foreach (var m in SampleMatchDemoData.Members)
        {
            var res = await c.GetAsync("/u/" + m.UserName);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var html = await res.Content.ReadAsStringAsync();
            Assert.Contains("Sample / Fictional", html);
            Assert.Contains("(Sample)", html);
            Assert.Contains("SAMPLE member for the Matches demo", html);
            Assert.Contains("id=\"pp-sample-ratings\"", html);                // rated titles, labelled sample
            Assert.Contains("id=\"follow-btn\"", html);
            Assert.DoesNotContain("pp-genres-empty", html);                  // no empty placeholder blocks
            Assert.DoesNotContain("pp-reviews-empty", html);
        }
    }

    [Fact]
    public async Task A_real_member_can_follow_and_unfollow_each_one_and_the_state_survives_a_reload()
    {
        await SeedAsync();
        var name = MatchingKit.Uniq("smf_f");
        var (c, id) = await MatchingKit.Viewer(_f, name, true, true);
        foreach (var user in Six)
        {
            var on = await FeedKit.Follow(c, user);
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
            Assert.True((await on.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isFollowing").GetBoolean());
            Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(c, user)).StatusCode);            // a second follow is harmless
            Assert.Contains("data-following=\"1\"", await c.GetStringAsync("/u/" + user));           // persisted: read fresh from the server
        }
        using (var db = MatchingKit.Db(_f)) Assert.Equal(6, await db.Follows.CountAsync(x => x.FollowerId == id));   // exactly one row each
        var mine = await c.GetStringAsync("/u/" + name);
        Assert.Contains("id=\"pp-following-count\">6<", mine);                                          // the six count in the member's own Following number
        var list = await c.GetStringAsync($"/u/{name}/following");
        Assert.Contains(">6 members<", list);
        foreach (var user in Six) Assert.Contains($"href=\"/u/{user}\"", list);                          // each one is a link in the main list
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(list, "Sample / Fictional").Count);  // each one labelled
        Assert.DoesNotContain("id=\"pp-demo\"", list);                                                  // not repeated in the separate demo group
        foreach (var user in Six)
        {
            var off = await FeedKit.Unfollow(c, user);
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);
            Assert.False((await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isFollowing").GetBoolean());
            Assert.Contains("data-following=\"0\"", await c.GetStringAsync("/u/" + user));
        }
        Assert.Contains("id=\"pp-following-count\">0<", await c.GetStringAsync("/u/" + name));                  // and the number goes back down
        using var db2 = MatchingKit.Db(_f); Assert.Equal(0, await db2.Follows.CountAsync(x => x.FollowerId == id));
    }

    [Fact]
    public async Task Matches_cards_for_the_six_carry_a_follow_control_that_reflects_the_saved_state()
    {
        await SeedAsync();
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smf_m"), true, true, Mine());
        var before = (await MatchingKit.List(c)).GetProperty("demo").GetProperty("matches").EnumerateArray().ToList();
        Assert.True(before.Count >= 3);
        Assert.All(before, m => { Assert.True(m.GetProperty("canFollow").GetBoolean()); Assert.False(m.GetProperty("viewerFollows").GetBoolean()); });
        var first = before[0].GetProperty("userName").GetString()!;
        await FeedKit.Follow(c, first);
        var after = (await MatchingKit.List(c)).GetProperty("demo").GetProperty("matches").EnumerateArray().ToList();
        Assert.True(after.Single(m => m.GetProperty("userName").GetString() == first).GetProperty("viewerFollows").GetBoolean());
        Assert.Equal(before.Count - 1, after.Count(m => !m.GetProperty("viewerFollows").GetBoolean()));
    }

    [Fact]
    public async Task Anonymous_visitors_cannot_follow_and_other_sample_members_stay_unfollowable()
    {
        await SeedAsync();
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await FeedKit.Follow(anon, Six[0])).StatusCode);
        Assert.Contains("id=\"signin-to-follow\"", await anon.GetStringAsync("/u/" + Six[0]));

        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smf_o"), true, true);
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Follow(c, SampleCommunityData.Members[0].UserName)).StatusCode);   // other sample members: still not followable

    }

    [Fact]
    public async Task Following_one_never_changes_real_member_matching_counts_or_the_real_feed()
    {
        await SeedAsync();
        var otherReal = MatchingKit.Uniq("smf_r");
        await MatchingKit.AddMember(_f, otherReal, true, true, false, Mine());
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smf_x"), true, true, Mine());
        var before = await MatchingKit.List(c);
        await FeedKit.Follow(c, Six[0]);
        var after = await MatchingKit.List(c);
        Assert.Equal(before.GetProperty("total").GetInt32(), after.GetProperty("total").GetInt32());
        Assert.Equal(MatchingKit.Names(before.GetProperty("matches")), MatchingKit.Names(after.GetProperty("matches")));
        Assert.All(MatchingKit.Names(after.GetProperty("matches")), n => Assert.DoesNotContain(n, Six));
        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(0, feed.GetProperty("total").GetInt32());
        Assert.Equal(0, feed.GetProperty("followingCount").GetInt32());
    }
}
