using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The "My profile" page (/Profile). Regression guard for the 404 that the user-menu link used to lead to: the link existed but no
/// Profile controller did. The page is private: it only ever shows the signed-in member's own data.
/// </summary>
public class ProfileTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public ProfileTests(TmdbConfiguredFactory f) => _f = f;

    private static string Field(string html, string id) =>
        WebUtility.HtmlDecode(Regex.Match(html, $"id=\"{id}\"[^>]*>(.*?)</", RegexOptions.Singleline).Groups[1].Value).Trim();

    private static int Stat(string html, string stat) =>
        int.Parse(Regex.Match(html, $"data-stat=\"{stat}\"[^>]*><b>(\\d+)</b>", RegexOptions.Singleline).Groups[1].Value);

    private static async Task<string> ProfileOf(HttpClient c)
    {
        var res = await c.GetAsync("/Profile");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsStringAsync();
    }

    // ---- the link itself ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_My_profile_link_in_the_user_menu_leads_to_a_working_page_not_a_404()
    {
        var c = await Api.UserAsync(_f, "prof_link");
        var home = await c.GetStringAsync("/");
        var link = Regex.Match(home, "<a href=\"([^\"]+)\">My profile</a>");
        Assert.True(link.Success, "the signed-in menu must offer a My profile link");

        var res = await c.GetAsync(WebUtility.HtmlDecode(link.Groups[1].Value));      // follow the link exactly as a click would
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("id=\"profile-name\"", html);
        Assert.DoesNotContain("Page not found", html);
    }

    // ---- who can open it ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_is_sent_to_the_login_page_and_sees_no_profile()
    {
        var res = await _f.NewClient().GetAsync("/Profile");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var location = res.Headers.Location!.ToString();
        Assert.Contains("/Account/Login", location);
        Assert.Contains("ReturnUrl=%2FProfile", location);                   // and they come back to the profile after logging in
        Assert.DoesNotContain("profile-name", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_new_member_gets_a_profile_with_their_own_name_and_honest_empty_states()
    {
        var c = await Api.UserAsync(_f, "prof_new");
        var html = await ProfileOf(c);

        Assert.Equal("Test prof_new", Field(html, "profile-name"));
        Assert.Equal("@prof_new", Field(html, "profile-username"));
        Assert.Equal(0, Stat(html, "ratings")); Assert.Equal(0, Stat(html, "reviews")); Assert.Equal(0, Stat(html, "watchlist"));
        Assert.Contains("You have not rated any titles yet", html);
        Assert.Contains("You have not written any reviews yet", html);
        Assert.Contains("Your watchlist is empty", html);
        Assert.DoesNotContain(">Admin</span>", html);                           // an ordinary member has no admin badge
    }

    [Fact]
    public async Task The_demo_user_can_open_their_profile()
    {
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = "user" })).StatusCode);
        var html = await ProfileOf(c);
        Assert.Equal("Mia Alvarez", Field(html, "profile-name"));
        Assert.Equal("@mia_reels", Field(html, "profile-username"));
        Assert.DoesNotContain(">Admin</span>", html);
    }

    [Fact]
    public async Task The_demo_admin_can_open_their_profile_and_is_marked_as_admin()
    {
        var c = await Community.AdminAsync(_f);
        var html = await ProfileOf(c);
        Assert.Equal("Alex Moreno", Field(html, "profile-name"));
        Assert.Equal("@reel_admin", Field(html, "profile-username"));
        Assert.Contains(">Admin</span>", html);
    }

    // ---- what it shows -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_profile_shows_the_members_own_ratings_reviews_and_watchlist()
    {
        var c = await Api.UserAsync(_f, "prof_data");
        var rated = Community.NewTitle(); var reviewed = Community.NewTitle(); var saved = Community.NewTitle(); var watched = Community.NewTitle();
        Assert.Equal(HttpStatusCode.Created, (await Community.Rate(c, "movie", rated, 4.5)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Community.Rate(c, "tv", reviewed, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "tv", reviewed, "A slow burn that rewards patience, with a superb finale.")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Api.Add(c, "movie", saved)).StatusCode);
        var added = await Api.Add(c, "movie", watched);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var itemId = (await added.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await Api.SetStatus(c, itemId, "watched")).StatusCode);

        var html = await ProfileOf(c);

        Assert.Equal(2, Stat(html, "ratings"));
        Assert.Equal(1, Stat(html, "reviews"));
        Assert.Equal(2, Stat(html, "watchlist"));
        Assert.Contains("3.3", html);                                         // average of 4.5 and 2 = 3.25, shown to one decimal
        Assert.Contains($"href=\"/title/movie/{rated}\"", html);              // each title links to its own page
        Assert.Contains($"Stub Movie {rated}", html);                         // titles come from the catalog, never invented
        Assert.Contains($"Stub Show {reviewed}", html);
        Assert.Contains("A slow burn that rewards patience", html);           // the member's own review text
        Assert.Contains($"Stub Movie {saved}", html);                         // watchlist entries
        Assert.Contains("Planned", html); Assert.Contains("Watched", html);
        Assert.Matches(@"data-status=""watched""[^>]*><b>1</b>", html);
        Assert.Matches(@"data-status=""planned""[^>]*><b>1</b>", html);
    }

    [Fact]
    public async Task Text_the_member_wrote_is_html_encoded()
    {
        var c = await Api.UserAsync(_f, "prof_xss"); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "movie", t, "<script>alert('x')</script> but a genuinely long review text.")).StatusCode);
        var html = await ProfileOf(c);
        Assert.DoesNotContain("<script>alert('x')</script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    // ---- privacy -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_member_only_ever_sees_their_own_private_data()
    {
        var a = await Api.UserAsync(_f, "prof_alice"); var b = await Api.UserAsync(_f, "prof_bob");
        var ta = Community.NewTitle(); var tb = Community.NewTitle();
        await Community.Rate(a, "movie", ta, 5); await Community.Review(a, "movie", ta, "ALPHA-private opinion that only Alice wrote here.");
        await Community.Rate(b, "movie", tb, 1); await Community.Review(b, "movie", tb, "BETA-private opinion that only Bob wrote here.");
        await Api.Add(b, "movie", tb);

        var alice = await ProfileOf(a); var bob = await ProfileOf(b);

        Assert.Equal("@prof_alice", Field(alice, "profile-username"));
        Assert.Contains("ALPHA-private", alice); Assert.DoesNotContain("BETA-private", alice);
        Assert.DoesNotContain($"Stub Movie {tb}", alice);                     // Bob's rated/saved title is not on Alice's page
        Assert.Equal(1, Stat(alice, "ratings")); Assert.Equal(0, Stat(alice, "watchlist"));
        Assert.Equal("@prof_bob", Field(bob, "profile-username"));
        Assert.Contains("BETA-private", bob); Assert.DoesNotContain("ALPHA-private", bob);
        Assert.Equal(1, Stat(bob, "watchlist"));
    }

    [Fact]
    public async Task There_is_no_way_to_ask_for_another_members_profile()
    {
        var a = await Api.UserAsync(_f, "prof_me"); var b = await Api.UserAsync(_f, "prof_other");
        var t = Community.NewTitle();
        await Community.Review(b, "movie", t, "GAMMA-private opinion that only the other member wrote.");

        // No route takes a user name or id...
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/Profile/prof_other")).StatusCode);
        // ...and query-string attempts are simply ignored: the page is still the caller's own.
        var html = await (await a.GetAsync("/Profile?userName=prof_other&id=prof_other&userId=prof_other")).Content.ReadAsStringAsync();
        Assert.Equal("@prof_me", Field(html, "profile-username"));
        Assert.DoesNotContain("GAMMA-private", html);
    }

    [Fact]
    public async Task The_private_page_is_not_cacheable()
    {
        var c = await Api.UserAsync(_f, "prof_cache");
        var res = await c.GetAsync("/Profile");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoStore == true, "a private page must send Cache-Control: no-store");
    }

    [Fact]
    public async Task The_profile_still_loads_when_tmdb_is_down()
    {
        using var down = new TmdbOutageFactory();
        var c = await Api.UserAsync(down, "prof_out");
        var html = await ProfileOf(c);                                        // titles are only looked up for ratings, and fall back safely
        Assert.Equal("@prof_out", Field(html, "profile-username"));
    }
}
