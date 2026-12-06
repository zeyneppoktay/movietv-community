using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The follow UI contract: the JSON response drives the button text, aria-pressed, the count and the message (the JS files only mirror it),
/// the server-rendered initial state matches the database, and the two scripts stay safe (textContent, shared API helper, no innerHTML).
/// A real browser run is NOT part of these tests; they check the server contract and the script source.
/// </summary>
public class FollowUiTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public FollowUiTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private static string WebFile(string rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "MovieTV.Web"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "MovieTV.Web", "wwwroot", rel));
    }

    [Fact]
    public async Task Follow_then_unfollow_responses_carry_exactly_what_the_button_needs()
    {
        var a = await _k.MemberAsync("ui_a", true);
        await _k.MemberAsync("ui_t", true);
        var f1 = await (await MembersKit.Follow(a, "ui_t")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(f1.GetProperty("isFollowing").GetBoolean());
        Assert.True(f1.GetProperty("changed").GetBoolean());
        Assert.Equal(1, f1.GetProperty("followerCount").GetInt32());
        var u1 = await (await MembersKit.Unfollow(a, "ui_t")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(u1.GetProperty("isFollowing").GetBoolean());
        Assert.True(u1.GetProperty("changed").GetBoolean());
        Assert.Equal(0, u1.GetProperty("followerCount").GetInt32());
        Assert.Equal(new[] { "changed", "followerCount", "isFollowing" }, f1.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Repeating_a_follow_is_idempotent_and_reports_changed_false_with_the_same_count()
    {
        var a = await _k.MemberAsync("ui_dup_a", true);
        await _k.MemberAsync("ui_dup_t", true);
        await MembersKit.Follow(a, "ui_dup_t");
        var again = await (await MembersKit.Follow(a, "ui_dup_t")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(again.GetProperty("isFollowing").GetBoolean());
        Assert.False(again.GetProperty("changed").GetBoolean());
        Assert.Equal(1, again.GetProperty("followerCount").GetInt32());
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("ui_dup_a"), await _k.IdOf("ui_dup_t")));
        var unf = await (await MembersKit.Unfollow(a, "ui_dup_t")).Content.ReadFromJsonAsync<JsonElement>();
        var unf2 = await (await MembersKit.Unfollow(a, "ui_dup_t")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(unf.GetProperty("changed").GetBoolean());
        Assert.False(unf2.GetProperty("changed").GetBoolean());
    }

    [Fact]
    public async Task Concurrent_follows_from_one_member_leave_a_single_row_and_never_fail()
    {
        var a = await _k.MemberAsync("ui_race_a", true);
        await _k.MemberAsync("ui_race_t", true);
        var tokens = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => MembersKit.Follow(a, "ui_race_t")));
        Assert.All(tokens, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("ui_race_a"), await _k.IdOf("ui_race_t")));
    }

    [Fact]
    public async Task The_profile_page_renders_the_button_state_that_matches_the_database()
    {
        var a = await _k.MemberAsync("ui_pp_a", true);
        await _k.MemberAsync("ui_pp_t", true);
        var before = await a.GetStringAsync("/u/ui_pp_t");
        Assert.Contains("data-following=\"0\"", before);
        Assert.Matches("id=\"follow-btn\"[^>]*aria-pressed=\"false\">Follow</button>", before);
        await MembersKit.Follow(a, "ui_pp_t");
        var after = await a.GetStringAsync("/u/ui_pp_t");
        Assert.Contains("data-following=\"1\"", after);
        Assert.Matches("id=\"follow-btn\"[^>]*aria-pressed=\"true\">Unfollow</button>", after);
        Assert.Matches("id=\"pp-followers-count\">1<", after);
    }

    [Fact]
    public async Task The_profile_page_shows_no_follow_button_on_your_own_profile_and_Sign_in_for_anonymous()
    {
        var a = await _k.MemberAsync("ui_own", true);
        Assert.DoesNotContain("id=\"follow-btn\"", await a.GetStringAsync("/u/ui_own"));
        var anon = await _f.NewClient().GetStringAsync("/u/ui_own");
        Assert.Contains("id=\"signin-to-follow\"", anon);
        Assert.DoesNotContain("id=\"follow-btn\"", anon);
    }

    [Fact]
    public async Task The_directory_and_the_profile_page_agree_on_state_and_count_after_a_follow()
    {
        var a = await _k.MemberAsync("ui_ag_a", true);
        await _k.MemberAsync("ui_ag_t", true);
        await MembersKit.Follow(a, "ui_ag_t");
        var dir = await a.GetStringAsync("/Members?q=ui_ag_t");
        Assert.Contains("aria-pressed=\"true\">Unfollow</button>", dir);
        Assert.Matches("<b class=\"mem-count\">1</b> <span class=\"mem-count-label\">follower</span>", dir);
        Assert.Matches("id=\"pp-followers-count\">1<", await a.GetStringAsync("/u/ui_ag_t"));
    }

    [Fact]
    public async Task Following_from_the_directory_button_path_updates_the_lists_immediately()
    {
        var a = await _k.MemberAsync("ui_ls_a", true);
        await _k.MemberAsync("ui_ls_t", true);
        await MembersKit.Follow(a, "ui_ls_t");
        Assert.Equal(new[] { "ui_ls_a" }, MembersKit.Names((await MembersKit.Json(a, "/api/follow/ui_ls_t/followers")).GetProperty("items")));
        Assert.Equal(new[] { "ui_ls_t" }, MembersKit.Names((await MembersKit.Json(a, "/api/follow/ui_ls_a/following")).GetProperty("items")));
        await MembersKit.Unfollow(a, "ui_ls_t");
        Assert.Equal(0, (await MembersKit.Json(a, "/api/follow/ui_ls_t/followers")).GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("js/members.js")]
    [InlineData("js/public-profile.js")]
    public void Both_scripts_use_the_shared_api_helper_and_never_innerHTML(string file)
    {
        var js = WebFile(file);
        Assert.Contains("MTC.api(", js);
        Assert.Contains("/api/follow/", js);
        Assert.Contains("textContent", js);
        Assert.DoesNotMatch(@"\.(inner|outer)HTML", js);   // the file comments may name it
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.DoesNotContain("document.write", js);
        Assert.DoesNotContain("eval(", js);
        Assert.Contains("encodeURIComponent(", js);
        Assert.Contains("aria-pressed", js);
    }

    [Theory]
    [InlineData("js/members.js")]
    [InlineData("js/public-profile.js")]
    public void Both_scripts_map_every_failure_status_to_a_message_and_choose_the_method_from_the_current_state(string file)
    {
        var js = WebFile(file);
        foreach (var code in new[] { "401", "404", "429" }) Assert.Contains("case " + code, js);
        Assert.Matches(new Regex("method:\\s*following\\s*\\?\\s*\"DELETE\"\\s*:\\s*\"POST\""), js);
    }

    [Fact]
    public void The_profile_script_disables_the_button_while_a_request_is_running()
    {
        var js = WebFile("js/public-profile.js");
        Assert.Contains("btn.disabled = true", js);
        Assert.Contains("busy", js);
    }

    [Fact]
    public async Task Every_element_the_directory_script_looks_for_exists_in_the_rendered_page()
    {
        await _k.MemberAsync("ui_hooks_t", true);
        var js = WebFile("js/members.js");
        var html = await (await Api.UserAsync(_f, "ui_hooks")).GetStringAsync("/Members?q=ui_hooks_t");
        foreach (var id in new[] { "mem-list", "mem-msg" }) { Assert.Contains("\"" + id + "\"", js); Assert.Contains("id=\"" + id + "\"", html); }
        foreach (var cls in new[] { "mem-follow", "mem-card", "mem-count", "mem-count-label" }) { Assert.Contains(cls, js); Assert.Contains("class=\"" + (cls == "mem-card" ? "pp-member mem-card" : cls), html.Replace("btn btn-primary mem-follow", "mem-follow")); }
    }
}
