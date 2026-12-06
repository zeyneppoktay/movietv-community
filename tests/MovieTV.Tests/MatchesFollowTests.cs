using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;
using static MovieTV.Tests.MatchingKit;

namespace MovieTV.Tests;

/// <summary>The Follow control in the Matches list: the server reports who can be followed and who already is; matching itself is unchanged.</summary>
public class MatchesFollowTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public MatchesFollowTests(AppFactory f) { _f = f; _ = f.Services; }

    private static JsonElement ItemFor(JsonElement list, string userName) =>
        list.GetProperty("matches").EnumerateArray().Single(m => m.GetProperty("userName").GetString() == userName);

    [Fact]
    public async Task Every_real_match_says_whether_it_can_be_followed_and_whether_the_viewer_follows_it_and_follow_toggles_it_in_place()
    {
        var (viewer, _) = await Viewer(_f, "mf1_v", true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await AddMember(_f, "mf1_a", true, true, false, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));

        var before = ItemFor(await List(viewer), "mf1_a");
        Assert.True(before.GetProperty("canFollow").GetBoolean());
        Assert.False(before.GetProperty("viewerFollows").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(viewer, HttpMethod.Post, "/api/follow/mf1_a")).StatusCode);
        var following = ItemFor(await List(viewer), "mf1_a");
        Assert.True(following.GetProperty("viewerFollows").GetBoolean());
        Assert.Equal(before.GetProperty("percent").GetInt32(), following.GetProperty("percent").GetInt32());        // following changes nothing about the match
        Assert.Equal(before.GetProperty("sharedCount").GetInt32(), following.GetProperty("sharedCount").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(viewer, HttpMethod.Delete, "/api/follow/mf1_a")).StatusCode);
        Assert.False(ItemFor(await List(viewer), "mf1_a").GetProperty("viewerFollows").GetBoolean());
    }

    [Fact]
    public async Task Follow_state_is_the_viewers_own_and_nobody_elses()
    {
        var (viewer, _) = await Viewer(_f, "mf2_v", true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        var (other, _) = await Viewer(_f, "mf2_o", true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await AddMember(_f, "mf2_a", true, true, false, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await Api.SendAsync(other, HttpMethod.Post, "/api/follow/mf2_a");                                              // somebody else follows mf2_a
        Assert.False(ItemFor(await List(viewer), "mf2_a").GetProperty("viewerFollows").GetBoolean());
        Assert.True(ItemFor(await List(other), "mf2_a").GetProperty("viewerFollows").GetBoolean());
    }

    [Fact]
    public async Task The_demo_group_never_carries_a_follow_control()
    {
        var (viewer, _) = await Viewer(_f, "mf3_v", true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await AddMember(_f, "mf3_demo", true, true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        var d = await List(viewer);
        var demo = d.GetProperty("demo").GetProperty("matches").EnumerateArray().Single(m => m.GetProperty("userName").GetString() == "mf3_demo");
        Assert.False(demo.GetProperty("canFollow").GetBoolean());
        Assert.False(demo.GetProperty("viewerFollows").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SendAsync(viewer, HttpMethod.Post, "/api/follow/mf3_demo")).StatusCode);   // and the follow API agrees
    }

    [Fact]
    public async Task A_private_or_blocked_member_is_not_in_the_list_so_it_offers_no_follow()
    {
        var (viewer, vId) = await Viewer(_f, "mf4_v", true, true, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await AddMember(_f, "mf4_private", false, true, false, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        var blocked = await AddMember(_f, "mf4_blocked", true, true, false, Movie(Inception, 5), Movie(Interstellar, 4), Movie(Parasite, 3));
        await Block(_f, vId, blocked);
        Assert.Empty(Names((await List(viewer)).GetProperty("matches")));
    }

    [Fact]
    public async Task The_script_puts_an_accessible_follow_button_beside_the_name_and_never_injects_markup()
    {
        var js = await _f.NewClient().GetStringAsync("/js/matches.js");
        Assert.Contains("+ Follow", js);
        Assert.Contains("/api/follow/", js);
        Assert.Contains("aria-pressed", js);
        Assert.Contains("aria-label", js);
        var code = Regex.Replace(Regex.Replace(js, @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
        Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(", code);
        var head = js.IndexOf("head.appendChild(a);", StringComparison.Ordinal);
        Assert.True(head > 0 && js.IndexOf("followButton(m)", head, StringComparison.Ordinal) - head < 120, "the follow button is added right after the name link");
    }
}
