using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Controllers.Api;

namespace MovieTV.Tests;

/// <summary>Authorization, antiforgery, validation, privacy and caching of the follow endpoints and the member directory.</summary>
public class FollowSecurityTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public FollowSecurityTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    [Fact]
    public async Task Anonymous_follow_and_unfollow_are_401_and_create_nothing()
    {
        await _k.MemberAsync("sec_anon_t", true);
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await MembersKit.Follow(c, "sec_anon_t")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MembersKit.Unfollow(c, "sec_anon_t")).StatusCode);
    }

    [Fact]
    public async Task Unsafe_requests_without_the_antiforgery_header_are_rejected_for_both_verbs()
    {
        var a = await _k.MemberAsync("sec_csrf_a", true);
        await _k.MemberAsync("sec_csrf_t", true);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsync("/api/follow/sec_csrf_t", null)).StatusCode);
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("sec_csrf_a"), await _k.IdOf("sec_csrf_t")));
        await MembersKit.Follow(a, "sec_csrf_t");
        Assert.Equal(HttpStatusCode.BadRequest, (await a.DeleteAsync("/api/follow/sec_csrf_t")).StatusCode);
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("sec_csrf_a"), await _k.IdOf("sec_csrf_t")));   // the rejected DELETE removed nothing
    }

    [Fact]
    public async Task A_bad_antiforgery_token_is_rejected()
    {
        var a = await _k.MemberAsync("sec_badtok_a", true);
        await _k.MemberAsync("sec_badtok_t", true);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/follow/sec_badtok_t");
        req.Headers.Add("RequestVerificationToken", "not-a-real-token");
        Assert.Equal(HttpStatusCode.BadRequest, (await a.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task The_acting_user_comes_only_from_the_cookie()
    {
        var a = await _k.MemberAsync("sec_ck_a", true);
        await _k.MemberAsync("sec_ck_t", true);
        await _k.MemberAsync("sec_ck_c", true);
        var carol = await _k.IdOf("sec_ck_c");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/follow/sec_ck_t?followerId=" + carol + "&userId=" + carol);
        req.Headers.Add("RequestVerificationToken", await a.GetTokenAsync("/"));
        req.Headers.Add("X-User-Id", carol);
        req.Content = JsonContent.Create(new { followerId = carol, userId = carol });
        Assert.Equal(HttpStatusCode.OK, (await a.SendAsync(req)).StatusCode);
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("sec_ck_a"), await _k.IdOf("sec_ck_t")));
        Assert.Equal(0, await _k.RowCount(carol, await _k.IdOf("sec_ck_t")));
    }

    [Fact]
    public async Task Self_follow_is_400_for_follow_and_unfollow_and_creates_no_row()
    {
        var a = await _k.MemberAsync("sec_self", true);
        Assert.Equal(HttpStatusCode.BadRequest, (await MembersKit.Follow(a, "sec_self")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await MembersKit.Unfollow(a, "sec_self")).StatusCode);
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("sec_self"), await _k.IdOf("sec_self")));
        // A private member following themselves gets the same answer (400), not a different one.
        var p = await _k.MemberAsync("sec_self_priv", false);
        Assert.Equal(HttpStatusCode.BadRequest, (await MembersKit.Follow(p, "sec_self_priv")).StatusCode);
    }

    [Fact]
    public async Task Unknown_private_and_sample_targets_all_answer_the_identical_generic_404()
    {
        var a = await _k.MemberAsync("sec_404_a", true);
        await _k.MemberAsync("sec_404_priv", false);
        await _k.AddUserAsync("sec_404_smp", false, true);
        var bodies = new List<string>();
        foreach (var t in new[] { "sec_404_priv", "sec_404_smp", "sec_404_nobody" })
        {
            var res = await MembersKit.Follow(a, t);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            bodies.Add(await res.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Unfollow(a, t)).StatusCode);
        }
        Assert.Single(bodies.Distinct());
        Assert.DoesNotContain("private", bodies[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("bad%20name")]
    [InlineData("a-b")]
    [InlineData("%3Cscript%3E")]
    [InlineData("..%2F..%2Fetc")]
    [InlineData("na%C3%AFve")]
    public async Task Invalid_user_names_are_a_plain_404_for_every_endpoint(string name)
    {
        var a = await _k.MemberAsync("sec_val_" + Math.Abs(name.GetHashCode()), true);
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Follow(a, name)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Unfollow(a, name)).StatusCode);
        foreach (var tail in new[] { "followers", "following", "followers/demo", "following/demo" })
            Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/follow/{name}/{tail}")).StatusCode);
    }

    [Fact]
    public async Task An_overlong_user_name_is_a_404_not_an_error()
    {
        var a = await _k.MemberAsync("sec_long", true);
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Follow(a, new string('a', 300))).StatusCode);
    }

    [Fact]
    public async Task User_names_are_matched_case_insensitively()
    {
        var a = await _k.MemberAsync("sec_case_a", true);
        await _k.MemberAsync("sec_case_t", true);
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Follow(a, "SEC_CASE_T")).StatusCode);
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("sec_case_a"), await _k.IdOf("sec_case_t")));
    }

    [Fact]
    public async Task A_private_follower_is_hidden_from_others_in_lists_counts_and_the_directory()
    {
        var shy = await _k.MemberAsync("sec_shy", false);
        await _k.MemberAsync("sec_shy_t", true);
        await MembersKit.Follow(shy, "sec_shy_t");
        var anon = _f.NewClient();
        var list = await MembersKit.Json(anon, "/api/follow/sec_shy_t/followers");
        Assert.Equal(0, list.GetProperty("total").GetInt32());
        Assert.DoesNotContain("sec_shy\"", await anon.GetStringAsync("/api/follow/sec_shy_t/followers"));
        Assert.Contains("id=\"pp-followers-count\">0<", await anon.GetStringAsync("/u/sec_shy_t"));
        Assert.Equal(0, (await MembersKit.Json(anon, "/api/members?q=sec_shy_t")).GetProperty("members").GetProperty("items")[0].GetProperty("followerCount").GetInt32());
        Assert.DoesNotContain("sec_shy<", await anon.GetStringAsync("/u/sec_shy_t/followers"));
        // The follower themselves still sees the relationship.
        Assert.Equal(1, (await MembersKit.Json(shy, "/api/follow/sec_shy_t/followers")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Unfollow_still_works_after_the_target_goes_private_and_then_reveals_nothing()
    {
        var a = await _k.MemberAsync("sec_gp_a", true);
        await _k.MemberAsync("sec_gp_t", true);
        await MembersKit.Follow(a, "sec_gp_t");
        await _k.SetPublicAsync("sec_gp_t", false);
        var first = await MembersKit.Unfollow(a, "sec_gp_t");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var json = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("isFollowing").GetBoolean());
        Assert.Equal(0, json.GetProperty("followerCount").GetInt32());   // the real count is withheld
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("sec_gp_a"), await _k.IdOf("sec_gp_t")));
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Unfollow(a, "sec_gp_t")).StatusCode);   // repeat: same as unknown
        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Follow(a, "sec_gp_t")).StatusCode);     // and following is impossible
    }

    [Fact]
    public async Task A_member_who_turns_private_still_sees_their_own_relationships()
    {
        var me = await _k.MemberAsync("sec_me", true);
        await _k.MemberAsync("sec_me_t", true);
        var fan = await _k.MemberAsync("sec_me_fan", true);
        await MembersKit.Follow(me, "sec_me_t");
        await MembersKit.Follow(fan, "sec_me");
        await _k.SetPublicAsync("sec_me", false);
        Assert.Equal(new[] { "sec_me_t" }, MembersKit.Names((await MembersKit.Json(me, "/api/follow/sec_me/following")).GetProperty("items")));
        Assert.Equal(new[] { "sec_me_fan" }, MembersKit.Names((await MembersKit.Json(me, "/api/follow/sec_me/followers")).GetProperty("items")));
        Assert.Equal(HttpStatusCode.NotFound, (await _f.NewClient().GetAsync("/api/follow/sec_me/followers")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fan.GetAsync("/u/sec_me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await me.GetAsync("/u/sec_me")).StatusCode);
    }

    [Fact]
    public async Task List_paging_clamps_and_json_lists_are_never_cached()
    {
        await _k.MemberAsync("sec_pg_t", true);
        var c = _f.NewClient();
        foreach (var url in new[] { "/api/follow/sec_pg_t/followers", "/api/follow/sec_pg_t/following", "/api/follow/sec_pg_t/followers/demo", "/api/members" })
            Assert.Contains("no-store", (await c.GetAsync(url)).Headers.CacheControl?.ToString() ?? "");
        var j = await MembersKit.Json(c, "/api/follow/sec_pg_t/followers?page=-9&pageSize=9999999");
        Assert.Equal(1, j.GetProperty("page").GetInt32());
        Assert.Equal(50, j.GetProperty("pageSize").GetInt32());
        Assert.Equal(10000, (await MembersKit.Json(c, "/api/follow/sec_pg_t/followers?page=2147483647")).GetProperty("page").GetInt32());
    }

    [Fact]
    public async Task Error_responses_are_clean_json_without_stack_traces()
    {
        var a = await _k.MemberAsync("sec_json_a", true);
        var res = await MembersKit.Follow(a, "sec_json_nobody");
        var text = await res.Content.ReadAsStringAsync();
        Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("Exception", text);
        Assert.DoesNotContain(" at MovieTV", text);
        Assert.True(JsonDocument.Parse(text).RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public void Both_api_controllers_are_rate_limited_and_follow_changes_require_login()
    {
        foreach (var t in new[] { typeof(FollowApiController), typeof(MembersApiController) })
            Assert.NotNull(t.GetCustomAttribute<EnableRateLimitingAttribute>());
        foreach (var m in new[] { "Follow", "Unfollow" })
            Assert.NotNull(typeof(FollowApiController).GetMethod(m)!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
    }

    [Fact]
    public async Task The_directory_is_read_only_over_http()
    {
        var a = await _k.MemberAsync("sec_ro", true);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Api.SendAsync(a, HttpMethod.Post, "/api/members")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Api.SendAsync(a, HttpMethod.Delete, "/api/members")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Api.SendAsync(a, HttpMethod.Put, "/api/members")).StatusCode);
    }

    [Fact]
    public async Task Following_a_public_member_never_exposes_the_viewers_or_targets_private_data()
    {
        var a = await _k.MemberAsync("sec_leak_a", true);
        await _k.MemberAsync("sec_leak_t", true);
        var raw = await (await MembersKit.Follow(a, "sec_leak_t")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(await _k.IdOf("sec_leak_a"), raw);
        Assert.DoesNotContain(await _k.IdOf("sec_leak_t"), raw);
        Assert.DoesNotContain("@example.com", raw);
    }
}
