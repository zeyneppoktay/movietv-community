using System.Net;
using System.Text.Json;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>Member directory (service + JSON API): who is listed, search, paging, privacy at read time, real-only follower counts.</summary>
public class MemberDirectoryTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public MemberDirectoryTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private static Task<JsonElement> Dir(HttpClient c, string query) => MembersKit.Json(c, "/api/members" + query);
    private static IEnumerable<string> Real(JsonElement d) => MembersKit.Names(d.GetProperty("members").GetProperty("items"));

    [Fact]
    public async Task Public_real_members_are_listed_and_private_ones_are_not()
    {
        await _k.MemberAsync("dir_pub", true);
        await _k.MemberAsync("dir_priv", false);
        var d = await Dir(_f.NewClient(), "?q=dir_");
        Assert.Equal(new[] { "dir_pub" }, Real(d));
        Assert.Equal(1, d.GetProperty("members").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task The_signed_in_member_never_sees_themselves_whether_public_or_private()
    {
        var pub = await _k.MemberAsync("self_pub", true);
        var priv = await _k.MemberAsync("self_priv", false);
        await _k.MemberAsync("self_other", true);
        var forPub = Real(await Dir(pub, "?q=self_")).ToList();
        Assert.DoesNotContain("self_pub", forPub);
        Assert.Contains("self_other", forPub);
        var forPriv = Real(await Dir(priv, "?q=self_")).ToList();
        Assert.DoesNotContain("self_priv", forPriv);
        Assert.Contains("self_pub", forPriv);
    }

    [Fact]
    public async Task A_private_member_never_appears_to_other_signed_in_members_either()
    {
        var a = await _k.MemberAsync("vis_a", true);
        await _k.MemberAsync("vis_hidden", false);
        Assert.DoesNotContain("vis_hidden", Real(await Dir(a, "?q=vis_")));
    }

    [Fact]
    public async Task Visibility_is_read_at_request_time_so_going_private_removes_the_member_on_the_next_load()
    {
        await _k.MemberAsync("flip_m", true);
        var c = _f.NewClient();
        Assert.Contains("flip_m", Real(await Dir(c, "?q=flip_m")));
        await _k.SetPublicAsync("flip_m", false);
        Assert.DoesNotContain("flip_m", Real(await Dir(c, "?q=flip_m")));
        await _k.SetPublicAsync("flip_m", true);
        Assert.Contains("flip_m", Real(await Dir(c, "?q=flip_m")));
    }

    [Fact]
    public async Task Sample_members_never_enter_the_real_list_and_come_back_in_the_separate_demo_list()
    {
        await _k.AddUserAsync("smpdir_fic", isPublic: false, isSample: true, displayName: "Fictional Fiona");
        await _k.MemberAsync("smpdir_real", true);
        var d = await Dir(_f.NewClient(), "?q=smpdir_");
        Assert.Equal(new[] { "smpdir_real" }, Real(d));
        var demo = d.GetProperty("demo");
        Assert.Equal(new[] { "smpdir_fic" }, MembersKit.Names(demo));
        Assert.True(demo[0].GetProperty("isSample").GetBoolean());
    }

    [Fact]
    public async Task Anonymous_visitors_may_browse_and_get_no_follow_state()
    {
        await _k.MemberAsync("anon_pub", true);
        var res = await _f.NewClient().GetAsync("/api/members?q=anon_pub");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var item = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("members").GetProperty("items")[0];
        Assert.False(item.GetProperty("isFollowing").GetBoolean());
    }

    [Fact]
    public async Task Search_matches_username_case_insensitively_and_ignores_surrounding_spaces()
    {
        await _k.MemberAsync("srch_zelda", true);   // user names are stored lower-case at registration
        await _k.MemberAsync("srch_other", true);
        foreach (var query in new[] { "srch_zel", "SRCH_ZELDA", "  srch_zel  " })
        {
            var names = Real(await Dir(_f.NewClient(), "?q=" + Uri.EscapeDataString(query))).ToList();
            Assert.Contains("srch_zelda", names);
            Assert.DoesNotContain("srch_other", names);
        }
    }

    [Fact]
    public async Task Search_matches_the_display_name_even_when_the_username_differs()
    {
        await _k.AddUserAsync("dn_plain1", true, false, displayName: "Quentin Marvelous");
        Assert.Equal(new[] { "dn_plain1" }, Real(await Dir(_f.NewClient(), "?q=marvel")));
    }

    [Fact]
    public async Task Like_wildcards_in_the_query_are_literal_and_do_not_match_everything()
    {
        await _k.MemberAsync("wild_one", true);
        await _k.MemberAsync("wild_two", true);
        // An unescaped "_" would match "wild" and an unescaped "%" would match anything.
        foreach (var q in new[] { "%", "\\", "100%", "w_ld", "wi%d" })
        {
            var names = Real(await Dir(_f.NewClient(), "?q=" + Uri.EscapeDataString(q))).ToList();
            Assert.DoesNotContain("wild_one", names);
            Assert.DoesNotContain("wild_two", names);
        }
        Assert.Contains("wild_one", Real(await Dir(_f.NewClient(), "?q=" + Uri.EscapeDataString("wild_o"))));   // a literal underscore still matches
    }

    [Fact]
    public async Task Overlong_and_control_character_queries_are_handled_without_error()
    {
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/members?q=" + new string('a', 5000))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/members?q=%00%07abc%0A")).StatusCode);
        var d = await Dir(c, "?q=" + new string('a', 5000));
        Assert.Equal(50, d.GetProperty("members").GetProperty("query").GetString()!.Length);
    }

    [Fact]
    public async Task Paging_clamps_page_and_page_size_and_pages_beyond_the_data_are_empty()
    {
        for (var i = 0; i < 7; i++) await _k.MemberAsync($"pgd_{i:00}", true);
        var c = _f.NewClient();
        var p1 = await Dir(c, "?q=pgd_&pageSize=3&page=1");
        var p3 = await Dir(c, "?q=pgd_&pageSize=3&page=3");
        Assert.Equal(7, p1.GetProperty("members").GetProperty("total").GetInt32());
        Assert.Equal(3, p1.GetProperty("members").GetProperty("items").GetArrayLength());
        Assert.Equal(1, p3.GetProperty("members").GetProperty("items").GetArrayLength());
        var all = Real(p1).Concat(Real(await Dir(c, "?q=pgd_&pageSize=3&page=2"))).Concat(Real(p3)).ToList();
        Assert.Equal(7, all.Distinct().Count());   // pages do not overlap
        Assert.Equal(all.OrderBy(n => n, StringComparer.Ordinal), all);   // stable order
        var neg = await Dir(c, "?q=pgd_&page=-5&pageSize=-1");
        Assert.Equal(1, neg.GetProperty("members").GetProperty("page").GetInt32());
        Assert.Equal(12, neg.GetProperty("members").GetProperty("pageSize").GetInt32());
        Assert.Equal(50, (await Dir(c, "?q=pgd_&pageSize=100000")).GetProperty("members").GetProperty("pageSize").GetInt32());
        var far = await Dir(c, "?q=pgd_&page=2147483647");
        Assert.Equal(10000, far.GetProperty("members").GetProperty("page").GetInt32());
        Assert.Equal(0, far.GetProperty("members").GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/members?page=abc")).StatusCode);
    }

    [Fact]
    public async Task Items_expose_only_the_agreed_fields_and_no_ids_or_emails()
    {
        await _k.MemberAsync("shape_dir", true);
        var raw = await _f.NewClient().GetStringAsync("/api/members?q=shape_dir");
        var root = JsonDocument.Parse(raw).RootElement;
        static string[] Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "demo", "members" }, Keys(root));
        Assert.Equal(new[] { "items", "page", "pageSize", "query", "total" }, Keys(root.GetProperty("members")));
        Assert.Equal(new[] { "bio", "displayName", "followerCount", "isFollowing", "isSample", "userName" }, Keys(root.GetProperty("members").GetProperty("items")[0]));
        Assert.DoesNotContain("@example.com", raw);
        Assert.DoesNotContain(await _k.IdOf("shape_dir"), raw);
    }

    [Fact]
    public async Task Follower_count_is_real_only_and_respects_what_the_viewer_may_see()
    {
        await _k.MemberAsync("fc_target", true);
        var tId = await _k.IdOf("fc_target");
        await _k.AddFollowAsync(await _k.AddUserAsync("fc_pub", true, false), tId);
        await _k.AddFollowAsync(await _k.AddUserAsync("fc_priv", false, false), tId);        // private follower: hidden from others
        await _k.AddFollowAsync(await _k.AddUserAsync("fc_sample", false, true), tId);       // sample follower: never counted
        var anon = await Dir(_f.NewClient(), "?q=fc_target");
        Assert.Equal(1, anon.GetProperty("members").GetProperty("items")[0].GetProperty("followerCount").GetInt32());
    }

    [Fact]
    public async Task A_private_follower_sees_their_own_follow_counted_for_themselves_only()
    {
        var me = await _k.MemberAsync("own_priv", false);
        await _k.MemberAsync("own_target", true);
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Follow(me, "own_target")).StatusCode);
        var mine = (await Dir(me, "?q=own_target")).GetProperty("members").GetProperty("items")[0];
        Assert.Equal(1, mine.GetProperty("followerCount").GetInt32());
        Assert.True(mine.GetProperty("isFollowing").GetBoolean());
        var others = (await Dir(_f.NewClient(), "?q=own_target")).GetProperty("members").GetProperty("items")[0];
        Assert.Equal(0, others.GetProperty("followerCount").GetInt32());
    }

    [Fact]
    public async Task IsFollowing_reflects_only_the_viewers_own_follows()
    {
        var a = await _k.MemberAsync("isf_a", true);
        var b = await _k.MemberAsync("isf_b", true);
        await _k.MemberAsync("isf_t", true);
        await MembersKit.Follow(a, "isf_t");
        Assert.True((await Dir(a, "?q=isf_t")).GetProperty("members").GetProperty("items")[0].GetProperty("isFollowing").GetBoolean());
        Assert.False((await Dir(b, "?q=isf_t")).GetProperty("members").GetProperty("items")[0].GetProperty("isFollowing").GetBoolean());
        await MembersKit.Unfollow(a, "isf_t");
        Assert.False((await Dir(a, "?q=isf_t")).GetProperty("members").GetProperty("items")[0].GetProperty("isFollowing").GetBoolean());
    }

    [Fact]
    public async Task The_directory_api_is_never_cached()
    {
        var res = await _f.NewClient().GetAsync("/api/members");
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
    }

    [Fact]
    public async Task Demo_list_is_filtered_by_the_same_search_and_capped()
    {
        for (var i = 0; i < 3; i++) await _k.AddUserAsync($"dcap_{i}", false, true);
        var d = await Dir(_f.NewClient(), "?q=dcap_1");
        Assert.Equal(new[] { "dcap_1" }, MembersKit.Names(d.GetProperty("demo")));
        Assert.True((await Dir(_f.NewClient(), "")).GetProperty("demo").GetArrayLength() <= 30);
    }
}
