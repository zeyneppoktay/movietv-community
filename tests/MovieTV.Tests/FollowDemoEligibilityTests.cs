using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// Demo (sample) accounts, such as the demo user and the demo administrator, never follow anyone: the server refuses, says so, and the pages
/// show no Follow control to them. Ordinary registered members are unaffected. A signed-in demo account is made here by registering a
/// normal login and then marking the account IsSample, which is the same situation as a demo identity signed in through the demo button.
/// </summary>
public class FollowDemoEligibilityTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public FollowDemoEligibilityTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private async Task MakeSampleAsync(string name)
    {
        using var db = _k.NewDb();
        await db.Users.Where(u => u.UserName == name).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSample, true));
    }

    [Fact]
    public async Task The_eligibility_endpoint_is_true_for_a_member_false_for_a_demo_account_and_401_for_a_visitor_and_never_cached()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.NewClient().GetAsync("/api/follow/eligibility")).StatusCode);
        var member = await _k.MemberAsync("fe1_member", true);
        var demo = await _k.MemberAsync("fe1_demo", true); await MakeSampleAsync("fe1_demo");

        var ok = await member.GetAsync("/api/follow/eligibility");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("no-store", ok.Headers.CacheControl?.ToString() ?? "");
        Assert.True((await MembersKit.Json(member, "/api/follow/eligibility")).GetProperty("canFollow").GetBoolean());
        Assert.False((await MembersKit.Json(demo, "/api/follow/eligibility")).GetProperty("canFollow").GetBoolean());
    }

    [Fact]
    public async Task A_demo_account_gets_an_explicit_403_for_follow_and_unfollow_and_nothing_changes_for_anyone()
    {
        var demo = await _k.MemberAsync("fe2_demo", true); await MakeSampleAsync("fe2_demo");
        await _k.MemberAsync("fe2_real", true);
        await _k.AddUserAsync("fe2_fixture", isPublic: true, isSample: true);

        foreach (var target in new[] { "fe2_real", "fe2_fixture", "nobody_at_all_fe2" })
        {
            var follow = await MembersKit.Follow(demo, target);
            Assert.Equal(HttpStatusCode.Forbidden, follow.StatusCode);                                  // the same answer whoever the target is: nothing is revealed
            Assert.Contains("Demo accounts can't follow members.", await follow.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Forbidden, (await MembersKit.Unfollow(demo, target)).StatusCode);
        }
        using var db = _k.NewDb();
        Assert.Equal(0, await db.Follows.CountAsync(x => x.Follower.UserName == "fe2_demo" || x.Followee.UserName == "fe2_demo"));
    }

    [Fact]
    public async Task An_ordinary_member_still_follows_and_unfollows_and_a_real_member_still_cannot_follow_a_demo_account()
    {
        var a = await _k.MemberAsync("fe3_a", true); await _k.MemberAsync("fe3_b", true);
        await _k.AddUserAsync("fe3_demo", isPublic: true, isSample: true);
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Follow(a, "fe3_b")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Unfollow(a, "fe3_b")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Follow(a, "fe3_demo")).StatusCode);   // a demo account as the TARGET is still the generic 404
    }

    [Fact]
    public async Task The_members_page_shows_follow_buttons_to_a_member_but_none_to_a_demo_account_and_says_why()
    {
        var member = await _k.MemberAsync("fe4_member", true);
        var demo = await _k.MemberAsync("fe4_demo", true); await MakeSampleAsync("fe4_demo");
        await _k.MemberAsync("fe4_listed", true);

        var forMember = await member.GetStringAsync("/Members?q=fe4_listed");
        Assert.Contains("mem-follow", forMember);
        Assert.DoesNotContain("Demo accounts can't follow members.", forMember);

        var forDemo = await demo.GetStringAsync("/Members?q=fe4_listed");
        Assert.Contains("fe4_listed", forDemo);                                                         // the directory itself is still visible
        Assert.DoesNotContain("class=\"btn btn-primary mem-follow\"", forDemo);                        // ... but there is no Follow button
        Assert.Contains("Demo accounts can't follow members.", forDemo);
    }

    [Fact]
    public async Task The_profile_script_asks_the_server_and_removes_the_button_for_a_demo_account()
    {
        var js = await _f.NewClient().GetStringAsync("/js/public-profile.js");
        Assert.Contains("/api/follow/eligibility", js);
        Assert.Contains("canFollow === false", js);
        Assert.Contains("btn.remove()", js);
        var code = Regex.Replace(Regex.Replace(js, @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
        Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(|\bconfirm\(|\balert\(|\bprompt\(", code);
    }

    [Fact]
    public async Task A_demo_accounts_own_profile_and_the_demo_group_never_offer_follow_to_anyone()
    {
        var viewer = await _k.MemberAsync("fe6_viewer", true);
        await _k.AddUserAsync("fe6_fixture", isPublic: true, isSample: true);
        var profile = await viewer.GetStringAsync("/u/fe6_fixture");
        Assert.DoesNotContain("id=\"follow-btn\"", profile);                                            // a demo account as the target: no Follow button
        var members = await viewer.GetStringAsync("/Members");
        Assert.DoesNotMatch("<li class=\"pp-member mem-card\"[^>]*data-username=\"fe6_fixture\"", members);   // not in the followable list either
    }
}
