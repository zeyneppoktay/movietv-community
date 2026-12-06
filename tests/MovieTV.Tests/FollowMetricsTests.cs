using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>Real vs demo metrics: sample members never raise real counts or appear in real lists; they are listed separately.</summary>
public class FollowMetricsTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public FollowMetricsTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private static string Counts(string html, string id) =>
        System.Text.RegularExpressions.Regex.Match(html, "id=\"" + id + "\">(\\d+)<").Groups[1].Value;

    [Fact]
    public async Task A_sample_follower_does_not_raise_the_real_follower_count_anywhere()
    {
        await _k.MemberAsync("fm_real", true);
        var realId = await _k.IdOf("fm_real");
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_s1", false, true), realId);
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_r1", true, false), realId);
        var anon = _f.NewClient();
        var list = await MembersKit.Json(anon, "/api/follow/fm_real/followers");
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.Equal(new[] { "fm_r1" }, MembersKit.Names(list.GetProperty("items")));
        Assert.Equal("1", Counts(await anon.GetStringAsync("/u/fm_real"), "pp-followers-count"));
        var dir = await MembersKit.Json(anon, "/api/members?q=fm_real");
        Assert.Equal(1, dir.GetProperty("members").GetProperty("items")[0].GetProperty("followerCount").GetInt32());
    }

    [Fact]
    public async Task The_sample_follower_is_listed_in_the_separate_demo_group_with_its_own_total()
    {
        await _k.MemberAsync("fm_dg", true);
        var id = await _k.IdOf("fm_dg");
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_dgs1", false, true), id, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_dgs2", false, true), id, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var demo = await MembersKit.Json(_f.NewClient(), "/api/follow/fm_dg/followers/demo");
        Assert.Equal(2, demo.GetProperty("total").GetInt32());
        Assert.Equal(new[] { "fm_dgs2", "fm_dgs1" }, MembersKit.Names(demo.GetProperty("items")));   // newest first
        Assert.All(demo.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("isSample").GetBoolean()));
        var real = await MembersKit.Json(_f.NewClient(), "/api/follow/fm_dg/followers");
        Assert.Equal(0, real.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Following_lists_and_counts_are_real_only_with_sample_followees_in_the_demo_group()
    {
        await _k.MemberAsync("fm_fg", true);
        var id = await _k.IdOf("fm_fg");
        await _k.AddFollowAsync(id, await _k.AddUserAsync("fm_fgs", false, true));
        await _k.AddFollowAsync(id, await _k.AddUserAsync("fm_fgr", true, false));
        var c = _f.NewClient();
        var real = await MembersKit.Json(c, "/api/follow/fm_fg/following");
        Assert.Equal(new[] { "fm_fgr" }, MembersKit.Names(real.GetProperty("items")));
        Assert.Equal(1, real.GetProperty("total").GetInt32());
        Assert.Equal("1", Counts(await c.GetStringAsync("/u/fm_fg"), "pp-following-count"));
        var demo = await MembersKit.Json(c, "/api/follow/fm_fg/following/demo");
        Assert.Equal(new[] { "fm_fgs" }, MembersKit.Names(demo.GetProperty("items")));
    }

    [Fact]
    public async Task A_sample_actor_may_follow_a_real_member_but_the_follow_response_count_stays_real_only()
    {
        var alice = await _k.MemberAsync("fm_act_a", true);
        await _k.MemberAsync("fm_act_t", true);
        var t = await _k.IdOf("fm_act_t");
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_act_s", false, true), t);
        var res = await MembersKit.Follow(alice, "fm_act_t");
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, json.GetProperty("followerCount").GetInt32());   // alice only, not the sample follower
    }

    [Fact]
    public async Task Sample_members_can_still_never_be_follow_targets_and_unfollow_leaks_nothing()
    {
        var a = await _k.MemberAsync("fm_nt_a", true);
        await _k.AddUserAsync("fm_nt_s", false, true);
        var follow = await MembersKit.Follow(a, "fm_nt_s");
        var unfollow = await MembersKit.Unfollow(a, "fm_nt_s");
        var unknown = await MembersKit.Follow(a, "fm_nt_nobody");
        Assert.Equal(HttpStatusCode.NotFound, follow.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unfollow.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await follow.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_followers_page_shows_a_separate_Demo_group_and_the_real_total()
    {
        await _k.MemberAsync("fm_pg", true);
        var id = await _k.IdOf("fm_pg");
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_pgs", false, true, displayName: "Fictional Fox"), id);
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_pgr", true, false, displayName: "Real Rita"), id);
        var html = await _f.NewClient().GetStringAsync("/u/fm_pg/followers");
        var split = html.IndexOf("id=\"pp-demo\"", StringComparison.Ordinal);
        Assert.True(split > 0);
        var realPart = html[..split]; var demoPart = html[split..];
        Assert.Contains("Real Rita", realPart);
        Assert.DoesNotContain("Fictional Fox", realPart);
        Assert.Contains("1 real member", realPart);
        Assert.Contains("Fictional Fox", demoPart);
        Assert.Contains("Sample / Fictional", demoPart);
        Assert.Contains("not included in the counts", demoPart);
    }

    [Fact]
    public async Task The_demo_group_is_absent_when_there_are_no_sample_relations()
    {
        await _k.MemberAsync("fm_nodemo", true);
        Assert.DoesNotContain("pp-demo", await _f.NewClient().GetStringAsync("/u/fm_nodemo/followers"));
    }

    [Fact]
    public async Task Demo_endpoints_answer_the_same_generic_404_for_private_and_unknown_members()
    {
        await _k.MemberAsync("fm_pv", false);
        var c = _f.NewClient();
        var priv = await c.GetAsync("/api/follow/fm_pv/followers/demo");
        var unknown = await c.GetAsync("/api/follow/fm_nobody_here/followers/demo");
        Assert.Equal(HttpStatusCode.NotFound, priv.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await priv.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/follow/fm_pv/following/demo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/follow/bad%20name/followers/demo")).StatusCode);
    }

    [Fact]
    public async Task A_private_member_sees_their_own_demo_and_real_relationships_but_others_get_404()
    {
        var me = await _k.MemberAsync("fm_own", false);
        var id = await _k.IdOf("fm_own");
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_own_s", false, true), id);
        var mine = await MembersKit.Json(me, "/api/follow/fm_own/followers/demo");
        Assert.Equal(1, mine.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await _f.NewClient().GetAsync("/api/follow/fm_own/followers/demo")).StatusCode);
    }

    [Fact]
    public async Task Demo_endpoint_paging_is_clamped_and_never_cached()
    {
        await _k.MemberAsync("fm_pgc", true);
        var id = await _k.IdOf("fm_pgc");
        for (var i = 0; i < 3; i++) await _k.AddFollowAsync(await _k.AddUserAsync($"fm_pgc_s{i}", false, true), id);
        var c = _f.NewClient();
        var res = await c.GetAsync("/api/follow/fm_pgc/followers/demo?page=-4&pageSize=100000");
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
        var j = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, j.GetProperty("page").GetInt32());
        Assert.Equal(50, j.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, j.GetProperty("total").GetInt32());
        var far = await MembersKit.Json(c, "/api/follow/fm_pgc/followers/demo?page=2147483647");
        Assert.Equal(0, far.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Unfollow_response_count_is_real_only_too()
    {
        var a = await _k.MemberAsync("fm_un_a", true);
        await _k.MemberAsync("fm_un_t", true);
        await _k.AddFollowAsync(await _k.AddUserAsync("fm_un_s", false, true), await _k.IdOf("fm_un_t"));
        await MembersKit.Follow(a, "fm_un_t");
        var json = await (await MembersKit.Unfollow(a, "fm_un_t")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, json.GetProperty("followerCount").GetInt32());
        Assert.False(json.GetProperty("isFollowing").GetBoolean());
    }
}
