using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

/// <summary>
/// Phase 1 integration (Step C). These tests use the app's REAL dependency-injection registrations (Program.cs) with no test overrides,
/// so the real FollowService and PublicProfileService run together against the migrated SQLite database.
/// </summary>
public class ProductionDiFactory : AppFactory
{
    /// <summary>Every service descriptor of the running host, captured after Program.cs registered them.</summary>
    public IReadOnlyList<ServiceDescriptor> Descriptors { get; private set; } = Array.Empty<ServiceDescriptor>();

    protected override void ConfigureExtra(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(s => Descriptors = s.ToList());
}

public class Phase1IntegrationTests : IClassFixture<ProductionDiFactory>
{
    private readonly ProductionDiFactory _f;
    public Phase1IntegrationTests(ProductionDiFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    private async Task<HttpClient> MemberAsync(string name, bool isPublic)
    {
        var c = await Api.UserAsync(_f, name);
        using var db = NewDb();
        (await db.Users.SingleAsync(u => u.UserName == name)).IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
        return c;
    }

    private async Task SetPublicAsync(string name, bool isPublic)
    {
        using var db = NewDb();
        (await db.Users.SingleAsync(u => u.UserName == name)).IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    private async Task<string> IdOf(string name)
    {
        using var db = NewDb();
        return await db.Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync();
    }

    private async Task<int> Rows(string follower, string followee)
    {
        var (a, b) = (await IdOf(follower), await IdOf(followee));
        using var db = NewDb();
        return await db.Follows.CountAsync(f => f.FollowerId == a && f.FolloweeId == b);
    }

    private static Task<HttpResponseMessage> Follow(HttpClient c, string t) => Api.SendAsync(c, HttpMethod.Post, "/api/follow/" + t);
    private static Task<HttpResponseMessage> Unfollow(HttpClient c, string t) => Api.SendAsync(c, HttpMethod.Delete, "/api/follow/" + t);

    // ------------------------------------------------------------------ production DI (no stubs)
    [Fact]
    public void Production_DI_registers_the_real_social_services_and_no_stub()
    {
        _ = _f.Services;   // start the host so Program.cs has registered everything
        Assert.NotEmpty(_f.Descriptors);

        // No registration anywhere in the app's own assembly may be a "Stub" placeholder.
        var stubs = _f.Descriptors
            .Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType())
            .Where(t => t is not null && t.Assembly == typeof(Program).Assembly && t.Name.Contains("Stub", StringComparison.OrdinalIgnoreCase))
            .Select(t => t!.FullName).ToList();
        Assert.True(stubs.Count == 0, "Stub services still registered: " + string.Join(", ", stubs));

        Assert.Equal(typeof(FollowService), _f.Descriptors.Single(d => d.ServiceType == typeof(IFollowService)).ImplementationType);
        Assert.Equal(typeof(PublicProfileService), _f.Descriptors.Single(d => d.ServiceType == typeof(IPublicProfileService)).ImplementationType);

        using var scope = _f.Services.CreateScope();
        Assert.IsType<FollowService>(scope.ServiceProvider.GetRequiredService<IFollowService>());
        Assert.IsType<PublicProfileService>(scope.ServiceProvider.GetRequiredService<IPublicProfileService>());
    }

    [Fact]
    public void No_stub_type_remains_in_the_web_assembly()
    {
        var stubTypes = typeof(Program).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("MovieTV.Web.Services") == true && t.Name.EndsWith("ServiceStub", StringComparison.Ordinal))
            .Select(t => t.FullName).ToList();
        Assert.Empty(stubTypes);
    }

    // ------------------------------------------------------------------ M2: both real services together
    [Fact]
    public async Task Follow_profile_counts_and_list_pages_agree_through_the_real_services()
    {
        var alice = await MemberAsync("sc_alice", true);
        var carol = await MemberAsync("sc_carol", false);   // private follower
        var dave = await MemberAsync("sc_dave", true);
        await MemberAsync("sc_bob", true);

        Assert.Equal(HttpStatusCode.OK, (await Follow(alice, "sc_bob")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Follow(dave, "sc_bob")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Follow(carol, "sc_bob")).StatusCode);   // private members may follow; they are just not shown
        Assert.Equal(1, await Rows("sc_carol", "sc_bob"));                              // persisted in the database

        var anon = _f.CreateClient(new() { AllowAutoRedirect = false });

        // JSON list, profile page count and HTML list page all agree for an anonymous visitor: 2 (alice, dave), never carol.
        var json = await anon.GetFromJsonAsync<JsonElement>("/api/follow/sc_bob/followers");
        Assert.Equal(2, json.GetProperty("total").GetInt32());
        var names = json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userName").GetString()).ToList();
        Assert.Contains("sc_alice", names); Assert.Contains("sc_dave", names); Assert.DoesNotContain("sc_carol", names);

        var profileHtml = await anon.GetStringAsync("/u/sc_bob");
        Assert.Equal("2", Regex.Match(profileHtml, "id=\"pp-followers-count\">(\\d+)<").Groups[1].Value);
        var listHtml = await anon.GetStringAsync("/u/sc_bob/followers");
        Assert.Contains("/u/sc_alice", listHtml); Assert.Contains("/u/sc_dave", listHtml); Assert.DoesNotContain("sc_carol", listHtml);

        // Carol sees herself in the same list, so her view has 3 and her own page count agrees.
        var carolJson = await carol.GetFromJsonAsync<JsonElement>("/api/follow/sc_bob/followers");
        Assert.Equal(3, carolJson.GetProperty("total").GetInt32());
        var carolProfile = await carol.GetStringAsync("/u/sc_bob");
        Assert.Equal("3", Regex.Match(carolProfile, "id=\"pp-followers-count\">(\\d+)<").Groups[1].Value);

        // Alice's "following" list shows bob; alice's profile reflects that she follows him and the button state.
        var aliceFollowing = await anon.GetFromJsonAsync<JsonElement>("/api/follow/sc_alice/following");
        Assert.Equal("sc_bob", aliceFollowing.GetProperty("items")[0].GetProperty("userName").GetString());
        Assert.Contains("data-following=\"1\"", await alice.GetStringAsync("/u/sc_bob"));

        // Bob turns private: everything about him disappears at once for others, with the same 404 as an unknown member.
        await SetPublicAsync("sc_bob", false);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/u/sc_bob")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/u/sc_bob/followers")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/api/follow/sc_bob/followers")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/u/sc_nobody_here")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(dave, "sc_bob")).StatusCode);   // no new follow (and dave already has one)
        // ...and alice's following list no longer shows him.
        var after = await anon.GetFromJsonAsync<JsonElement>("/api/follow/sc_alice/following");
        Assert.Equal(0, after.GetProperty("total").GetInt32());
    }

    // ------------------------------------------------------------------ M1: unfollow after the target went private
    [Fact]
    public async Task A_member_can_unfollow_someone_who_has_since_gone_private()
    {
        var alice = await MemberAsync("m1_alice", true);
        var carol = await MemberAsync("m1_carol", true);   // never follows bob
        await MemberAsync("m1_bob", true);
        await Follow(alice, "m1_bob");
        Assert.Equal(1, await Rows("m1_alice", "m1_bob"));

        await SetPublicAsync("m1_bob", false);

        // Following a private member is still impossible, for anyone.
        Assert.Equal(HttpStatusCode.NotFound, (await Follow(carol, "m1_bob")).StatusCode);
        Assert.Equal(0, await Rows("m1_carol", "m1_bob"));

        // Someone who never followed gets the same 404 as for an unknown member (no existence leak).
        var strangerBody = await (await Unfollow(carol, "m1_bob")).Content.ReadAsStringAsync();
        var unknown = await Unfollow(carol, "m1_does_not_exist");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), strangerBody);

        // The real follower can remove their own follow: Ok, changed, and the real follower count is withheld (0).
        var res = await Unfollow(alice, "m1_bob");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("isFollowing").GetBoolean());
        Assert.True(json.GetProperty("changed").GetBoolean());
        Assert.Equal(0, json.GetProperty("followerCount").GetInt32());
        Assert.Equal(0, await Rows("m1_alice", "m1_bob"));

        // Repeating is safe and, now that there is nothing to remove, looks exactly like an unknown member.
        Assert.Equal(HttpStatusCode.NotFound, (await Unfollow(alice, "m1_bob")).StatusCode);

        // If bob later goes public again, the follow does not quietly come back.
        await SetPublicAsync("m1_bob", true);
        var bobPage = await alice.GetStringAsync("/u/m1_bob");
        Assert.Contains("data-following=\"0\"", bobPage);
    }

    [Fact]
    public async Task A_legacy_follow_of_a_sample_member_can_be_removed_but_never_created()
    {
        var alice = await MemberAsync("m1s_alice", true);
        string sampleId;
        using (var db = NewDb())
        {
            var s = new ApplicationUser
            {
                UserName = "m1s_sample", NormalizedUserName = "M1S_SAMPLE", Email = "m1s@example.invalid", NormalizedEmail = "M1S@EXAMPLE.INVALID",
                DisplayName = "Sample Person", IsSample = true, SecurityStamp = Guid.NewGuid().ToString(),
            };
            db.Users.Add(s);
            await db.SaveChangesAsync();
            sampleId = s.Id;
            db.Follows.Add(new Follow { FollowerId = await IdOf("m1s_alice"), FolloweeId = s.Id });   // pre-existing row (not creatable through the API)
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await Follow(alice, "m1s_sample")).StatusCode);   // creating is still refused
        var res = await Unfollow(alice, "m1s_sample");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var check = NewDb();
        Assert.Equal(0, await check.Follows.CountAsync(f => f.FolloweeId == sampleId));
    }

    // ------------------------------------------------------------------ L1: huge page numbers
    [Fact]
    public async Task A_huge_page_number_returns_an_empty_page_not_an_error()
    {
        await MemberAsync("l1_bob", true);
        var anon = _f.CreateClient(new() { AllowAutoRedirect = false });

        var api = await anon.GetAsync("/api/follow/l1_bob/followers?page=2147483647&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        var json = await api.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, json.GetProperty("items").GetArrayLength());
        Assert.Equal(10_000, json.GetProperty("page").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/u/l1_bob/followers?page=2147483647")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/api/follow/l1_bob/following?page=-5&pageSize=2147483647")).StatusCode);
    }

    // ------------------------------------------------------------------ L2: favourites vs avoided genres
    [Fact]
    public async Task A_favourite_genre_that_is_also_avoided_is_rejected_and_the_AI_page_keeps_working()
    {
        var c = await MemberAsync("l2_alice", true);
        var id = await IdOf("l2_alice");
        using (var db = NewDb())
        {
            var p = await db.UserPreferences.FirstOrDefaultAsync(x => x.UserId == id);
            if (p is null) db.UserPreferences.Add(p = new UserPreferences { UserId = id });
            p.AvoidGenres = "Horror, War";
            await db.SaveChangesAsync();
        }

        object Body(params string[] genres) => new { displayName = "L2 Alice", bio = "", favoriteGenres = genres, isProfilePublic = true, showInSimilarity = false };

        var bad = await Api.SendAsync(c, HttpMethod.Put, "/api/profile/settings", Body("Comedy", "horror"));   // case-insensitive clash
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var err = (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.True(err.TryGetProperty("favoriteGenres", out var msg));
        Assert.Contains("Horror", msg.GetString());

        using (var db = NewDb())   // nothing was saved, and the avoided list is untouched
        {
            var p = await db.UserPreferences.SingleAsync(x => x.UserId == id);
            Assert.Equal("Horror, War", p.AvoidGenres);
            Assert.True(string.IsNullOrEmpty(p.FavoriteGenres));
        }

        var ok = await Api.SendAsync(c, HttpMethod.Put, "/api/profile/settings", Body("Comedy", "Drama"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // The AI preferences page's own save still works with what settings stored (this is what used to break).
        using var scope = _f.Services.CreateScope();
        var genres = scope.ServiceProvider.GetRequiredService<IGenrePreferences>();
        var current = await genres.GetAsync(id);
        Assert.Equal(new[] { "Comedy", "Drama" }, current.Favorite.OrderBy(x => x));
        Assert.Equal(new[] { "Horror", "War" }, current.Avoid.OrderBy(x => x));
        await genres.SaveAsync(id, current.Favorite, current.Avoid);   // must not throw
    }

    // ------------------------------------------------------------------ L7: the form without JavaScript
    [Fact]
    public async Task The_settings_form_never_submits_as_a_GET_and_warns_when_scripts_are_off()
    {
        var c = await MemberAsync("l7_alice", true);
        var html = await c.GetStringAsync("/Profile/Settings");
        var form = Regex.Match(html, "<form[^>]*id=\"settings-form\"[^>]*>", RegexOptions.Singleline).Value;
        Assert.Contains("method=\"post\"", form, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<noscript>", html);
    }
}
