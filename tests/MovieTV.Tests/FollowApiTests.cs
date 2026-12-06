using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Controllers.Api;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

/// <summary>
/// The app with the real FollowService registered in place of the Step A stub. (Program.cs is a shared file; the integration owner swaps the
/// DI line in Step C, after which this override becomes a harmless no-op.)
/// </summary>
public class FollowApiFactory : AppFactory
{
    protected override void ConfigureExtra(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(s =>
        {
            foreach (var d in s.Where(d => d.ServiceType == typeof(IFollowService)).ToList()) s.Remove(d);
            s.AddScoped<IFollowService, FollowService>();
        });
}

public class FollowApiTests : IClassFixture<FollowApiFactory>
{
    private readonly FollowApiFactory _f;
    public FollowApiTests(FollowApiFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    private static async Task<HttpClient> RegisterAsync(FollowApiFactory f, string name, bool isPublic)
    {
        var c = await Api.UserAsync(f, name);
        await SetPublicAsync(f, name, isPublic);
        return c;
    }

    private static async Task SetPublicAsync(FollowApiFactory f, string name, bool isPublic)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(f.ConnectionString).Options);
        var u = await db.Users.SingleAsync(x => x.UserName == name);
        u.IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    private async Task<string> IdOf(string name)
    {
        using var db = NewDb();
        return await db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync();
    }

    private async Task<string> AddDirectUserAsync(string name, bool isPublic, bool isSample)
    {
        using var db = NewDb();
        var u = new ApplicationUser
        {
            UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name + "@example.com", NormalizedEmail = (name + "@example.com").ToUpperInvariant(),
            DisplayName = "Display " + name, Bio = "Bio of " + name, IsProfilePublic = isPublic, IsSample = isSample, SecurityStamp = Guid.NewGuid().ToString(),
        };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u.Id;
    }

    private async Task AddFollowRowAsync(string followerId, string followeeId, DateTime? when = null)
    {
        using var db = NewDb();
        db.Follows.Add(new Follow { FollowerId = followerId, FolloweeId = followeeId, CreatedUtc = when ?? DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> FollowCall(HttpClient c, string target) => Api.SendAsync(c, HttpMethod.Post, "/api/follow/" + target);
    private static Task<HttpResponseMessage> UnfollowCall(HttpClient c, string target) => Api.SendAsync(c, HttpMethod.Delete, "/api/follow/" + target);

    private async Task<int> RowCount(string followerId, string followeeId)
    {
        using var db = NewDb();
        return await db.Follows.CountAsync(f => f.FollowerId == followerId && f.FolloweeId == followeeId);
    }

    // ------------------------------------------------------------------ follow / unfollow
    [Fact]
    public async Task Following_a_public_member_creates_the_row_and_returns_the_agreed_shape()
    {
        var a = await RegisterAsync(_f, "fa_alice", true);
        await RegisterAsync(_f, "fa_bob", true);
        var res = await FollowCall(a, "fa_bob");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("isFollowing").GetBoolean());
        Assert.True(json.GetProperty("changed").GetBoolean());
        Assert.Equal(1, json.GetProperty("followerCount").GetInt32());
        Assert.Equal(1, await RowCount(await IdOf("fa_alice"), await IdOf("fa_bob")));
    }

    [Fact]
    public async Task Duplicate_follow_is_idempotent_with_changed_false_and_a_single_row()
    {
        var a = await RegisterAsync(_f, "dup_alice", true);
        await RegisterAsync(_f, "dup_bob", true);
        await FollowCall(a, "dup_bob");
        var res = await FollowCall(a, "dup_bob");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("isFollowing").GetBoolean());
        Assert.False(json.GetProperty("changed").GetBoolean());
        Assert.Equal(1, json.GetProperty("followerCount").GetInt32());
        Assert.Equal(1, await RowCount(await IdOf("dup_alice"), await IdOf("dup_bob")));
    }

    [Fact]
    public async Task Unfollow_removes_the_row_and_a_second_unfollow_is_idempotent()
    {
        var a = await RegisterAsync(_f, "un_alice", true);
        await RegisterAsync(_f, "un_bob", true);
        await FollowCall(a, "un_bob");

        var first = await UnfollowCall(a, "un_bob");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var j1 = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(j1.GetProperty("isFollowing").GetBoolean());
        Assert.True(j1.GetProperty("changed").GetBoolean());
        Assert.Equal(0, j1.GetProperty("followerCount").GetInt32());
        Assert.Equal(0, await RowCount(await IdOf("un_alice"), await IdOf("un_bob")));

        var second = await UnfollowCall(a, "un_bob");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var j2 = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(j2.GetProperty("changed").GetBoolean());
    }

    [Fact]
    public async Task Self_follow_is_rejected_with_400_and_creates_nothing()
    {
        var a = await RegisterAsync(_f, "self_alice", false);   // even a private member cannot follow themselves
        var res = await FollowCall(a, "self_alice");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        using var db = NewDb();
        var id = await IdOf("self_alice");
        Assert.Equal(0, await db.Follows.CountAsync(f => f.FollowerId == id || f.FolloweeId == id));
    }

    [Fact]
    public async Task Follow_survives_a_new_sign_in_and_is_read_from_the_database()
    {
        var a = await RegisterAsync(_f, "per_alice", true);
        await RegisterAsync(_f, "per_bob", true);
        await FollowCall(a, "per_bob");

        // Fresh context, fresh sign-in on a new cookie jar.
        var fresh = _f.NewClient();
        var login = await fresh.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "per_alice", ["Password"] = "Passw0rdOK" });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var page = await fresh.GetFromJsonAsync<JsonElement>("/api/follow/per_alice/following");
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal("per_bob", page.GetProperty("items")[0].GetProperty("userName").GetString());
        Assert.Equal(1, await RowCount(await IdOf("per_alice"), await IdOf("per_bob")));

        // Fresh sign-in can also unfollow, and the DB reflects it.
        Assert.Equal(HttpStatusCode.OK, (await UnfollowCall(fresh, "per_bob")).StatusCode);
        Assert.Equal(0, await RowCount(await IdOf("per_alice"), await IdOf("per_bob")));
    }

    [Fact]
    public async Task Usernames_are_case_insensitive()
    {
        var a = await RegisterAsync(_f, "case_alice", true);
        await RegisterAsync(_f, "case_bob", true);
        var res = await FollowCall(a, "CASE_Bob");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(1, await RowCount(await IdOf("case_alice"), await IdOf("case_bob")));
        var list = await a.GetFromJsonAsync<JsonElement>("/api/follow/CASE_BOB/followers");
        Assert.Equal(1, list.GetProperty("total").GetInt32());
    }

    // ------------------------------------------------------------------ authentication, antiforgery, validation
    [Fact]
    public async Task Anonymous_follow_and_unfollow_are_401()
    {
        await RegisterAsync(_f, "anon_bob", true);
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await FollowCall(c, "anon_bob")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UnfollowCall(c, "anon_bob")).StatusCode);
    }

    [Fact]
    public async Task Requests_without_the_antiforgery_header_are_rejected_and_change_nothing()
    {
        var a = await RegisterAsync(_f, "csrf_alice", true);
        await RegisterAsync(_f, "csrf_bob", true);
        var res = await a.PostAsync("/api/follow/csrf_bob", null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, await RowCount(await IdOf("csrf_alice"), await IdOf("csrf_bob")));
    }

    [Fact]
    public async Task The_acting_user_comes_from_the_cookie_not_from_the_request()
    {
        var a = await RegisterAsync(_f, "ck_alice", true);
        await RegisterAsync(_f, "ck_bob", true);
        await RegisterAsync(_f, "ck_carol", true);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/follow/ck_bob?followerId=" + await IdOf("ck_carol") + "&viewerId=" + await IdOf("ck_carol"));
        req.Headers.Add("RequestVerificationToken", await a.GetTokenAsync("/"));
        req.Content = JsonContent.Create(new { followerId = await IdOf("ck_carol") });
        Assert.Equal(HttpStatusCode.OK, (await a.SendAsync(req)).StatusCode);
        Assert.Equal(1, await RowCount(await IdOf("ck_alice"), await IdOf("ck_bob")));
        Assert.Equal(0, await RowCount(await IdOf("ck_carol"), await IdOf("ck_bob")));
    }

    [Theory]
    [InlineData("bad%20name")]
    [InlineData("bad-name")]
    [InlineData("a%2Fb")]
    public async Task Invalid_user_names_are_a_generic_404(string name)
    {
        var a = await RegisterAsync(_f, "val_" + Math.Abs(name.GetHashCode()), true);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowCall(a, name)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/follow/{name}/followers")).StatusCode);
    }

    [Fact]
    public async Task Over_long_user_names_are_a_generic_404()
    {
        var a = await RegisterAsync(_f, "long_alice", true);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowCall(a, new string('x', 300))).StatusCode);
    }

    // ------------------------------------------------------------------ privacy
    [Fact]
    public async Task Unknown_private_and_sample_targets_are_indistinguishable_404s()
    {
        var a = await RegisterAsync(_f, "priv_alice", true);
        await RegisterAsync(_f, "priv_hidden", false);
        await AddDirectUserAsync("priv_sample", isPublic: true, isSample: true);

        var unknown = await FollowCall(a, "priv_nobody");
        var priv = await FollowCall(a, "priv_hidden");
        var sample = await FollowCall(a, "priv_sample");
        foreach (var r in new[] { unknown, priv, sample }) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var bodies = new[] { await unknown.Content.ReadAsStringAsync(), await priv.Content.ReadAsStringAsync(), await sample.Content.ReadAsStringAsync() };
        Assert.Single(bodies.Distinct());
        Assert.DoesNotContain("priv_hidden", bodies[0]);

        // Unfollow and the list endpoints answer the same way for unknown vs private.
        Assert.Equal(HttpStatusCode.NotFound, (await UnfollowCall(a, "priv_hidden")).StatusCode);
        var lu = await a.GetAsync("/api/follow/priv_nobody/followers");
        var lp = await a.GetAsync("/api/follow/priv_hidden/followers");
        Assert.Equal(HttpStatusCode.NotFound, lp.StatusCode);
        Assert.Equal(await lu.Content.ReadAsStringAsync(), await lp.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/api/follow/priv_hidden/following")).StatusCode);

        using var db = NewDb();
        var aid = await IdOf("priv_alice");
        Assert.Equal(0, await db.Follows.CountAsync(f => f.FollowerId == aid));
    }

    [Fact]
    public async Task Private_member_lists_are_404_for_anonymous_and_others_but_visible_to_the_owner()
    {
        var owner = await RegisterAsync(_f, "own_owner", false);
        var other = await RegisterAsync(_f, "own_other", true);
        Assert.Equal(HttpStatusCode.NotFound, (await _f.NewClient().GetAsync("/api/follow/own_owner/followers")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/follow/own_owner/following")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/follow/own_owner/followers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/follow/own_owner/following")).StatusCode);
    }

    [Fact]
    public async Task A_private_follower_is_hidden_from_lists_and_counts_but_visible_to_themselves()
    {
        var target = await RegisterAsync(_f, "hid_target", true);
        var pub = await RegisterAsync(_f, "hid_public", true);
        var priv = await RegisterAsync(_f, "hid_private", false);
        await FollowCall(pub, "hid_target");
        // A private member may follow a public one; the row exists, but nobody else can see it.
        var r = await FollowCall(priv, "hid_target");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(2, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("followerCount").GetInt32());   // the private follower sees themselves

        var seenByOther = await pub.GetFromJsonAsync<JsonElement>("/api/follow/hid_target/followers");
        Assert.Equal(1, seenByOther.GetProperty("total").GetInt32());
        Assert.Equal("hid_public", seenByOther.GetProperty("items")[0].GetProperty("userName").GetString());
        var anon = await _f.NewClient().GetFromJsonAsync<JsonElement>("/api/follow/hid_target/followers");
        Assert.Equal(1, anon.GetProperty("total").GetInt32());
        Assert.DoesNotContain("hid_private", anon.ToString());

        // Follow count returned to other viewers excludes the private follower.
        var extra = await RegisterAsync(_f, "hid_extra", true);
        Assert.Equal(2, (await (await FollowCall(extra, "hid_target")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("followerCount").GetInt32());

        var seenByOwner = await priv.GetFromJsonAsync<JsonElement>("/api/follow/hid_target/followers");
        Assert.Contains("hid_private", seenByOwner.ToString());   // own data visible
        var myFollowing = await priv.GetFromJsonAsync<JsonElement>("/api/follow/hid_private/following");
        Assert.Equal(1, myFollowing.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync("/api/follow/hid_target/followers")).StatusCode);
    }

    [Fact]
    public async Task A_member_who_turns_private_later_disappears_from_followers_following_and_counts_immediately()
    {
        var target = await RegisterAsync(_f, "later_target", true);
        var fan = await RegisterAsync(_f, "later_fan", true);
        await RegisterAsync(_f, "later_idol", true);
        await FollowCall(fan, "later_target");
        await FollowCall(target, "later_idol");
        var viewer = await RegisterAsync(_f, "later_viewer", true);

        Assert.Equal(1, (await viewer.GetFromJsonAsync<JsonElement>("/api/follow/later_target/followers")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await viewer.GetFromJsonAsync<JsonElement>("/api/follow/later_idol/followers")).GetProperty("total").GetInt32());

        await SetPublicAsync(_f, "later_fan", false);
        await SetPublicAsync(_f, "later_target", false);

        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync("/api/follow/later_target/followers")).StatusCode);   // target itself now 404
        Assert.Equal(0, (await viewer.GetFromJsonAsync<JsonElement>("/api/follow/later_idol/followers")).GetProperty("total").GetInt32());   // follower filtered
        // Rows stay in the DB.
        Assert.Equal(1, await RowCount(await IdOf("later_fan"), await IdOf("later_target")));
        Assert.Equal(1, await RowCount(await IdOf("later_target"), await IdOf("later_idol")));
        // Following a now-private member is a 404.
        Assert.Equal(HttpStatusCode.NotFound, (await FollowCall(viewer, "later_target")).StatusCode);
    }

    [Fact]
    public async Task Sample_members_are_never_follow_targets_but_appear_in_lists_when_they_follow()
    {
        var a = await RegisterAsync(_f, "smp_alice", true);
        var sampleId = await AddDirectUserAsync("smp_member", isPublic: false, isSample: true);   // sample is visible even if the flag is false
        Assert.Equal(HttpStatusCode.NotFound, (await FollowCall(a, "smp_member")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UnfollowCall(a, "smp_member")).StatusCode);
        Assert.Equal(0, await RowCount(await IdOf("smp_alice"), sampleId));

        await AddFollowRowAsync(sampleId, await IdOf("smp_alice"));
        // The real list and its total never include a sample follower ...
        var real = await _f.NewClient().GetFromJsonAsync<JsonElement>("/api/follow/smp_alice/followers");
        Assert.Equal(0, real.GetProperty("total").GetInt32());
        Assert.Empty(real.GetProperty("items").EnumerateArray());
        // ... it appears in the separate demo list, labelled as sample.
        var demo = await _f.NewClient().GetFromJsonAsync<JsonElement>("/api/follow/smp_alice/followers/demo");
        Assert.Equal(1, demo.GetProperty("total").GetInt32());
        var item = Assert.Single(demo.GetProperty("items").EnumerateArray());
        Assert.Equal("smp_member", item.GetProperty("userName").GetString());
        Assert.True(item.GetProperty("isSample").GetBoolean());
        // The sample member's own lists are readable.
        Assert.Equal(HttpStatusCode.OK, (await _f.NewClient().GetAsync("/api/follow/smp_member/following")).StatusCode);
    }

    // ------------------------------------------------------------------ lists: shape, paging, leakage
    [Fact]
    public async Task List_items_expose_only_the_four_summary_fields()
    {
        var a = await RegisterAsync(_f, "shape_alice", true);
        await RegisterAsync(_f, "shape_bob", true);
        await FollowCall(a, "shape_bob");
        var res = await a.GetAsync("/api/follow/shape_bob/followers");
        var raw = await res.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(raw).RootElement;
        var item = json.GetProperty("items")[0];
        Assert.Equal(new[] { "bio", "displayName", "isSample", "userName" }, item.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "items", "page", "pageSize", "total" }, json.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain("@example.com", raw);
        Assert.DoesNotContain(await IdOf("shape_alice"), raw);
        Assert.DoesNotContain("email", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pagination_clamps_page_and_page_size_and_orders_newest_first()
    {
        await AddDirectUserAsync("pg_target", true, false);
        var targetId = await IdOf("pg_target");
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 55; i++)
        {
            var id = await AddDirectUserAsync($"pg_f{i:00}", true, false);
            await AddFollowRowAsync(id, targetId, baseTime.AddMinutes(i));
        }
        var c = _f.NewClient();

        var def = await c.GetFromJsonAsync<JsonElement>("/api/follow/pg_target/followers");
        Assert.Equal(20, def.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, def.GetProperty("page").GetInt32());
        Assert.Equal(55, def.GetProperty("total").GetInt32());
        Assert.Equal("pg_f54", def.GetProperty("items")[0].GetProperty("userName").GetString());   // newest first

        var big = await c.GetFromJsonAsync<JsonElement>("/api/follow/pg_target/followers?pageSize=1000");
        Assert.Equal(50, big.GetProperty("pageSize").GetInt32());
        Assert.Equal(50, big.GetProperty("items").GetArrayLength());

        var zero = await c.GetFromJsonAsync<JsonElement>("/api/follow/pg_target/followers?page=0&pageSize=-5");
        Assert.Equal(1, zero.GetProperty("page").GetInt32());
        Assert.Equal(20, zero.GetProperty("pageSize").GetInt32());

        var p2 = await c.GetFromJsonAsync<JsonElement>("/api/follow/pg_target/followers?page=2&pageSize=50");
        Assert.Equal(5, p2.GetProperty("items").GetArrayLength());
        Assert.Equal("pg_f04", p2.GetProperty("items")[0].GetProperty("userName").GetString());

        var beyond = await c.GetFromJsonAsync<JsonElement>("/api/follow/pg_target/followers?page=99");
        Assert.Equal(0, beyond.GetProperty("items").GetArrayLength());
        Assert.Equal(55, beyond.GetProperty("total").GetInt32());
    }

    // ------------------------------------------------------------------ structure
    [Fact]
    public void The_controller_is_rate_limited_and_only_the_writes_require_authentication()
    {
        var t = typeof(FollowApiController);
        Assert.Equal("api", t.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
        Assert.NotNull(t.GetCustomAttribute<Microsoft.AspNetCore.Mvc.ApiControllerAttribute>());
        foreach (var name in new[] { "Follow", "Unfollow" })
            Assert.NotNull(t.GetMethod(name)!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>());
        foreach (var name in new[] { "Followers", "Following" })
            Assert.NotNull(t.GetMethod(name)!.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>());
    }
}
