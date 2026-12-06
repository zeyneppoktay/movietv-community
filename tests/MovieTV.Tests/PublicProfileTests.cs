using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Social;
using MovieTV.Web.Services.Social;
using Microsoft.AspNetCore.Identity;

namespace MovieTV.Tests;

/// <summary>
/// The app with profile-dev's real <see cref="PublicProfileService"/> registered (Program.cs still registers throwing stubs on this branch)
/// and an in-test <see cref="FakeFollowService"/> standing in for follow-dev's service, which lives on another branch.
/// </summary>
public class PublicProfileFactory : AppFactory
{
    protected override void ConfigureExtra(IWebHostBuilder builder) =>
        builder.ConfigureTestServices(s =>
        {
            s.AddScoped<IPublicProfileService, PublicProfileService>();
            s.AddScoped<IFollowService, FakeFollowService>();
        });
}

/// <summary>Read-only stand-in: applies the same visibility rule as the contract (private members omitted unless they are the viewer).</summary>
public sealed class FakeFollowService : IFollowService
{
    private readonly AppDbContext _db;
    public FakeFollowService(AppDbContext db) => _db = db;

    public Task<FollowResult> FollowAsync(string viewerId, string targetUserName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<FollowResult> UnfollowAsync(string viewerId, string targetUserName, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<MemberPage?> GetFollowersAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default) => List(viewerId, userName, page, pageSize, true, ct);
    public Task<MemberPage?> GetFollowingAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default) => List(viewerId, userName, page, pageSize, false, ct);

    private async Task<MemberPage?> List(string? viewerId, string userName, int page, int pageSize, bool followers, CancellationToken ct)
    {
        var v = viewerId ?? "";
        var n = userName.ToUpperInvariant();
        var target = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedUserName == n && (u.IsSample || u.IsProfilePublic || u.Id == v), ct);
        if (target is null) return null;
        var q = followers
            ? _db.Follows.AsNoTracking().Where(f => f.FolloweeId == target.Id).Select(f => f.Follower)
            : _db.Follows.AsNoTracking().Where(f => f.FollowerId == target.Id).Select(f => f.Followee);
        q = q.Where(u => u.IsSample || u.IsProfilePublic || u.Id == v);
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(u => u.UserName).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(u => new MemberSummary(u.UserName!, u.DisplayName, u.Bio, u.IsSample)).ToListAsync(ct);
        return new MemberPage(items, page, pageSize, total);
    }
}

internal static class ProfileTestKit
{
    public static AppDbContext NewDb(AppFactory f) => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(f.ConnectionString).Options);

    public static async Task<string> IdOf(AppFactory f, string userName)
    {
        using var scope = f.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync(userName))!.Id;
    }

    public static async Task SetPublic(AppFactory f, string userName, bool isPublic, string? bio = null, string? displayName = null)
    {
        using var db = NewDb(f);
        var u = await db.Users.SingleAsync(x => x.UserName == userName);
        u.IsProfilePublic = isPublic;
        if (bio is not null) u.Bio = bio;
        if (displayName is not null) u.DisplayName = displayName;
        await db.SaveChangesAsync();
    }

    public static async Task Follow(AppFactory f, string follower, string followee)
    {
        var a = await IdOf(f, follower); var b = await IdOf(f, followee);
        using var db = NewDb(f);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await db.SaveChangesAsync();
    }

    /// <summary>A body with the per-request antiforgery meta token removed, so two 404 pages can be compared byte for byte.</summary>
    public static string Stable(string html) => Regex.Replace(html, "<meta name=\"request-verification-token\"[^>]*>", "");
}

public class PublicProfileTests : IClassFixture<PublicProfileFactory>
{
    private readonly PublicProfileFactory _f;
    public PublicProfileTests(PublicProfileFactory f) => _f = f;

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task A_public_profile_is_visible_to_an_anonymous_visitor_with_name_bio_and_genres()
    {
        var owner = await Api.UserAsync(_f, "pp_pub");
        var put = await Api.SendAsync(owner, HttpMethod.Put, "/api/profile/settings",
            new { displayName = "Pat Public", bio = "Loves slow cinema.", favoriteGenres = new[] { "Drama", "sci-fi" }, isProfilePublic = true, showInSimilarity = false });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var res = await _f.NewClient().GetAsync("/u/pp_pub");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("Pat Public", html);
        Assert.Contains("Loves slow cinema.", html);
        Assert.Contains("Drama", html);
        Assert.Contains("Sci-Fi", html);                                    // stored with the canonical spelling
        Assert.Contains("id=\"signin-to-follow\"", html);                   // anonymous: sign-in link, no follow button
        Assert.DoesNotContain("id=\"follow-btn\"", html);
        Assert.DoesNotContain("pp-sample-tag", html);
    }

    [Fact]
    public async Task A_private_profile_returns_exactly_the_same_404_as_a_user_that_does_not_exist()
    {
        await Api.UserAsync(_f, "pp_private");                              // new members are private by default
        var anon = _f.NewClient();
        foreach (var suffix in new[] { "", "/followers", "/following" })
        {
            var priv = await anon.GetAsync("/u/pp_private" + suffix);
            var none = await anon.GetAsync("/u/pp_does_not_exist" + suffix);
            Assert.Equal(HttpStatusCode.NotFound, priv.StatusCode);
            Assert.Equal(none.StatusCode, priv.StatusCode);
            Assert.Equal(ProfileTestKit.Stable(await none.Content.ReadAsStringAsync()).Replace("pp_does_not_exist", "X"),
                         ProfileTestKit.Stable(await priv.Content.ReadAsStringAsync()).Replace("pp_private", "X"));
        }
        var other = await Api.UserAsync(_f, "pp_private_viewer");             // a signed-in stranger gets the same answer
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/u/pp_private")).StatusCode);
    }

    [Fact]
    public async Task A_member_can_see_their_own_private_profile()
    {
        var me = await Api.UserAsync(_f, "pp_self");
        var res = await me.GetAsync("/u/pp_self");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("This is you", html);
        Assert.DoesNotContain("id=\"follow-btn\"", html);                   // no follow button on your own profile
        Assert.DoesNotContain("id=\"signin-to-follow\"", html);
        Assert.Contains("Edit profile and privacy", html);
        Assert.Equal(HttpStatusCode.OK, (await me.GetAsync("/u/pp_self/followers")).StatusCode);
    }

    [Fact]
    public async Task Visibility_is_read_at_request_time_so_going_private_hides_the_profile_at_once()
    {
        var owner = await Api.UserAsync(_f, "pp_toggle");
        await ProfileTestKit.SetPublic(_f, "pp_toggle", true);
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/u/pp_toggle")).StatusCode);
        await ProfileTestKit.SetPublic(_f, "pp_toggle", false);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/u/pp_toggle")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/u/pp_toggle")).StatusCode);
    }

    [Fact]
    public async Task A_sample_profile_is_visible_labelled_fictional_and_has_no_follow_button()
    {
        var anon = _f.NewClient();
        var html = await (await anon.GetAsync("/u/nora_cinema")).Content.ReadAsStringAsync();
        Assert.Contains("Sample / Fictional", html);
        Assert.Contains("pp-sample-note", html);
        Assert.DoesNotContain("id=\"follow-btn\"", html);
        Assert.DoesNotContain("id=\"signin-to-follow\"", html);

        var viewer = await Api.UserAsync(_f, "pp_sample_viewer");
        var html2 = await (await viewer.GetAsync("/u/nora_cinema")).Content.ReadAsStringAsync();
        Assert.Contains("Sample / Fictional", html2);
        Assert.DoesNotContain("id=\"follow-btn\"", html2);
    }

    [Fact]
    public async Task A_signed_in_visitor_sees_a_follow_button_on_another_members_public_profile()
    {
        await Api.UserAsync(_f, "pp_target");
        await ProfileTestKit.SetPublic(_f, "pp_target", true);
        var viewer = await Api.UserAsync(_f, "pp_follower_view");
        var html = await (await viewer.GetAsync("/u/pp_target")).Content.ReadAsStringAsync();
        Assert.Contains("id=\"follow-btn\"", html);
        Assert.Contains("/js/public-profile.js", html);
        Assert.DoesNotContain("id=\"signin-to-follow\"", html);
    }

    [Fact]
    public async Task Follower_and_following_lists_and_counts_leave_out_private_members()
    {
        await Api.UserAsync(_f, "pp_hub"); await ProfileTestKit.SetPublic(_f, "pp_hub", true);
        await Api.UserAsync(_f, "pp_fan_pub"); await ProfileTestKit.SetPublic(_f, "pp_fan_pub", true);
        await Api.UserAsync(_f, "pp_fan_priv");                                // stays private
        await Api.UserAsync(_f, "pp_idol_priv");                               // stays private
        await Api.UserAsync(_f, "pp_idol_pub"); await ProfileTestKit.SetPublic(_f, "pp_idol_pub", true);
        await ProfileTestKit.Follow(_f, "pp_fan_pub", "pp_hub");
        await ProfileTestKit.Follow(_f, "pp_fan_priv", "pp_hub");
        await ProfileTestKit.Follow(_f, "pp_hub", "pp_idol_pub");
        await ProfileTestKit.Follow(_f, "pp_hub", "pp_idol_priv");

        var anon = _f.NewClient();
        var followers = await (await anon.GetAsync("/u/pp_hub/followers")).Content.ReadAsStringAsync();
        Assert.Contains("@pp_fan_pub", followers);
        Assert.DoesNotContain("pp_fan_priv", followers);
        var following = await (await anon.GetAsync("/u/pp_hub/following")).Content.ReadAsStringAsync();
        Assert.Contains("@pp_idol_pub", following);
        Assert.DoesNotContain("pp_idol_priv", following);

        var profile = await (await anon.GetAsync("/u/pp_hub")).Content.ReadAsStringAsync();
        Assert.Equal("1", Regex.Match(profile, "id=\"pp-followers-count\">(\\d+)<").Groups[1].Value);
        Assert.Equal("1", Regex.Match(profile, "id=\"pp-following-count\">(\\d+)<").Groups[1].Value);

        // The private follower sees themselves in the list and in the count.
        var priv = await Api.UserAsync(_f, "pp_fan_priv2");
        await ProfileTestKit.Follow(_f, "pp_fan_priv2", "pp_hub");
        var own = await (await priv.GetAsync("/u/pp_hub/followers")).Content.ReadAsStringAsync();
        Assert.Contains("@pp_fan_priv2", own);
        Assert.DoesNotContain("pp_fan_priv\"", own);
        var ownProfile = await (await priv.GetAsync("/u/pp_hub")).Content.ReadAsStringAsync();
        Assert.Equal("2", Regex.Match(ownProfile, "id=\"pp-followers-count\">(\\d+)<").Groups[1].Value);
    }

    [Fact]
    public async Task Soft_removed_reviews_are_not_shown_and_edits_show_on_the_next_request()
    {
        var owner = await Api.UserAsync(_f, "pp_reviewer");
        await ProfileTestKit.SetPublic(_f, "pp_reviewer", true);
        var uid = await ProfileTestKit.IdOf(_f, "pp_reviewer");
        int removedId, keptId;
        using (var db = ProfileTestKit.NewDb(_f))
        {
            var kept = new Review { UserId = uid, TmdbId = 2101, MediaType = MediaType.Movie, Title = "Kept Title", Body = "A thoughtful kept review body." };
            var removed = new Review { UserId = uid, TmdbId = 2102, MediaType = MediaType.Movie, Title = "Removed Title", Body = "REMOVED-BODY-MARKER", IsRemoved = true, RemovedReason = "spam" };
            db.Reviews.AddRange(kept, removed);
            await db.SaveChangesAsync();
            keptId = kept.Id; removedId = removed.Id;
        }
        var anon = _f.NewClient();
        var html = await (await anon.GetAsync("/u/pp_reviewer")).Content.ReadAsStringAsync();
        Assert.Contains("Kept Title", html);
        Assert.DoesNotContain("Removed Title", html);
        Assert.DoesNotContain("REMOVED-BODY-MARKER", html);

        using (var db = ProfileTestKit.NewDb(_f))                               // edit the kept review, moderate it, restore the other
        {
            (await db.Reviews.SingleAsync(r => r.Id == keptId)).Body = "EDITED-BODY-MARKER";
            await db.SaveChangesAsync();
        }
        Assert.Contains("EDITED-BODY-MARKER", await (await anon.GetAsync("/u/pp_reviewer")).Content.ReadAsStringAsync());
        using (var db = ProfileTestKit.NewDb(_f))
        {
            (await db.Reviews.SingleAsync(r => r.Id == keptId)).IsRemoved = true;
            await db.SaveChangesAsync();
        }
        var after = await (await anon.GetAsync("/u/pp_reviewer")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Kept Title", after);
        Assert.Contains("No reviews to show", after);
        Assert.NotEqual(0, removedId);
    }

    [Fact]
    public async Task Ratings_and_watchlist_are_not_shown_on_the_public_page()
    {
        await Api.UserAsync(_f, "pp_lists"); await ProfileTestKit.SetPublic(_f, "pp_lists", true);
        var html = await (await _f.NewClient().GetAsync("/u/pp_lists")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("My watchlist", html);
        Assert.DoesNotContain("Ratings given", html);
        Assert.DoesNotContain("My ratings", html);
    }

    [Fact]
    public async Task HTML_in_name_and_bio_is_encoded_in_the_page_output()
    {
        await Api.UserAsync(_f, "pp_xss");
        await ProfileTestKit.SetPublic(_f, "pp_xss", true, bio: "<img src=x onerror=alert(1)>", displayName: "<script>alert(1)</script>");
        var html = await (await _f.NewClient().GetAsync("/u/pp_xss")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html);

        var list = await Api.UserAsync(_f, "pp_xss_fan"); await ProfileTestKit.SetPublic(_f, "pp_xss_fan", true);
        await ProfileTestKit.Follow(_f, "pp_xss", "pp_xss_fan");
        var members = await (await _f.NewClient().GetAsync("/u/pp_xss_fan/followers")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>alert(1)</script>", members);
        Assert.DoesNotContain("<img src=x", members);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", members);
        Assert.NotNull(list);
    }

    [Fact]
    public async Task The_public_page_does_not_leak_the_email_or_the_user_id()
    {
        await Api.UserAsync(_f, "pp_leak"); await ProfileTestKit.SetPublic(_f, "pp_leak", true);
        var id = await ProfileTestKit.IdOf(_f, "pp_leak");
        var anon = _f.NewClient();
        foreach (var url in new[] { "/u/pp_leak", "/u/pp_leak/followers", "/u/pp_leak/following" })
        {
            var html = await (await anon.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.DoesNotContain("pp_leak@example.com", html);
            Assert.DoesNotContain(id, html);
            Assert.DoesNotContain("PP_LEAK@EXAMPLE.COM", html);
        }
    }

    [Fact]
    public async Task My_profile_links_to_the_settings_and_to_the_public_page()
    {
        var me = await Api.UserAsync(_f, "pp_links");
        var html = await (await me.GetAsync("/Profile")).Content.ReadAsStringAsync();
        Assert.Contains("id=\"profile-settings-link\"", html);
        Assert.Contains("/Profile/Settings", html);
        Assert.Contains("href=\"/u/pp_links\"", html);
    }

    [Fact]
    public async Task The_user_name_lookup_is_case_insensitive_and_pagination_input_is_clamped()
    {
        await Api.UserAsync(_f, "pp_case"); await ProfileTestKit.SetPublic(_f, "pp_case", true);
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/u/PP_CASE")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/u/pp_case/followers?page=-5")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/u/pp_case/following?page=999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/u/%20")).StatusCode);
    }
}
