using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>Profile settings: GET/PUT /api/profile/settings and the /Profile/Settings page.</summary>
public class ProfileSettingsTests : IClassFixture<PublicProfileFactory>
{
    private readonly PublicProfileFactory _f;
    public ProfileSettingsTests(PublicProfileFactory f) => _f = f;

    private const string Url = "/api/profile/settings";

    private static object Body(string? name = "Valid Name", string? bio = "", string[]? genres = null, bool pub = false, bool sim = false, string? userId = null) =>
        userId is null
            ? new { displayName = name, bio, favoriteGenres = genres ?? Array.Empty<string>(), isProfilePublic = pub, showInSimilarity = sim }
            : new { displayName = name, bio, favoriteGenres = genres ?? Array.Empty<string>(), isProfilePublic = pub, showInSimilarity = sim, userId, id = userId };

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Privacy_settings_default_to_off_for_a_new_member()
    {
        var c = await Api.UserAsync(_f, "ps_default");
        var res = await c.GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var j = await Json(res);
        Assert.False(j.GetProperty("isProfilePublic").GetBoolean());
        Assert.False(j.GetProperty("showInSimilarity").GetBoolean());
        Assert.Equal("Test ps_default", j.GetProperty("displayName").GetString());
        Assert.Equal(0, j.GetProperty("favoriteGenres").GetArrayLength());
    }

    [Fact]
    public async Task Saved_settings_persist_in_the_database()
    {
        var c = await Api.UserAsync(_f, "ps_persist");
        var res = await Api.SendAsync(c, HttpMethod.Put, Url, Body("  Padded Name  ", "  My bio  ", new[] { "drama", "Comedy", "Drama" }, pub: true, sim: true));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var j = await Json(res);
        Assert.Equal("Padded Name", j.GetProperty("displayName").GetString());

        using var db = ProfileTestKit.NewDb(_f);                              // a fresh context, so nothing comes from a cache
        var u = await db.Users.AsNoTracking().SingleAsync(x => x.UserName == "ps_persist");
        Assert.Equal("Padded Name", u.DisplayName);
        Assert.Equal("My bio", u.Bio);
        Assert.True(u.IsProfilePublic); Assert.True(u.ShowInSimilarity);
        var prefs = await db.UserPreferences.AsNoTracking().SingleAsync(p => p.UserId == u.Id);
        Assert.Equal("Drama,Comedy", prefs.FavoriteGenres);                     // canonical spelling, duplicates removed

        var again = await Json(await c.GetAsync(Url));
        Assert.True(again.GetProperty("isProfilePublic").GetBoolean());
        Assert.Equal(2, again.GetProperty("favoriteGenres").GetArrayLength());
    }

    [Fact]
    public async Task Saving_updates_the_display_name_in_the_header_cookie_claim()
    {
        var c = await Api.UserAsync(_f, "ps_header");
        await Api.SendAsync(c, HttpMethod.Put, Url, Body("Brand New Name"));
        var home = await c.GetStringAsync("/");
        Assert.Contains("Brand New Name", home);
    }

    public static IEnumerable<object[]> Invalid() => new[]
    {
        new object[] { "empty name", "", "", new string[0], false, false, "displayName" },
        new object[] { "blank name", "   ", "", new string[0], false, false, "displayName" },
        new object[] { "name too long", new string('n', 41), "", new string[0], false, false, "displayName" },
        new object[] { "bio too long", "Name", new string('b', 301), new string[0], false, false, "bio" },
        new object[] { "unknown genre", "Name", "", new[] { "Drama", "Bogus" }, false, false, "favoriteGenres" },
        new object[] { "too many genres", "Name", "", new[] { "Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family", "Fantasy" }, false, false, "favoriteGenres" },
        new object[] { "similarity without public", "Name", "", new string[0], false, true, "showInSimilarity" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Invalid_input_is_rejected_with_a_field_level_error_and_nothing_is_saved(string label, string name, string bio, string[] genres, bool pub, bool sim, string field)
    {
        var user = "ps_inv_" + Math.Abs(label.GetHashCode() % 100000);
        var c = await Api.UserAsync(_f, user);
        var res = await Api.SendAsync(c, HttpMethod.Put, Url, Body(name, bio, genres, pub, sim));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var j = await Json(res);
        Assert.True(j.GetProperty("errors").TryGetProperty(field, out var msg), label);
        Assert.False(string.IsNullOrWhiteSpace(msg.GetString()));
        Assert.False(string.IsNullOrWhiteSpace(j.GetProperty("error").GetString()));
        var raw = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", raw); Assert.DoesNotContain(" at MovieTV", raw);   // no stack traces

        using var db = ProfileTestKit.NewDb(_f);
        var u = await db.Users.AsNoTracking().SingleAsync(x => x.UserName == user);
        Assert.Equal("Test " + user, u.DisplayName);
        Assert.False(u.IsProfilePublic); Assert.False(u.ShowInSimilarity);
    }

    [Fact]
    public async Task Name_of_exactly_40_characters_and_bio_of_exactly_300_are_accepted()
    {
        var c = await Api.UserAsync(_f, "ps_limits");
        var res = await Api.SendAsync(c, HttpMethod.Put, Url, Body(new string('n', 40), new string('b', 300)));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Anonymous_requests_get_401_json_not_a_redirect()
    {
        var anon = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api.SendAsync(anon, HttpMethod.Put, Url, Body())).StatusCode);
        var page = await anon.GetAsync("/Profile/Settings");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);                 // the page itself sends visitors to the login
        Assert.Contains("/Account/Login", page.Headers.Location!.ToString());
    }

    [Fact]
    public async Task A_put_without_the_antiforgery_header_is_rejected_and_changes_nothing()
    {
        var c = await Api.UserAsync(_f, "ps_csrf");
        var res = await c.PutAsJsonAsync(Url, Body("Hacked Name", "", null, true));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        using var db = ProfileTestKit.NewDb(_f);
        var u = await db.Users.AsNoTracking().SingleAsync(x => x.UserName == "ps_csrf");
        Assert.Equal("Test ps_csrf", u.DisplayName);
        Assert.False(u.IsProfilePublic);
    }

    [Fact]
    public async Task The_user_id_comes_from_the_cookie_and_a_body_naming_another_member_changes_nothing_for_them()
    {
        var victim = await Api.UserAsync(_f, "ps_victim");
        var attacker = await Api.UserAsync(_f, "ps_attacker");
        var victimId = await ProfileTestKit.IdOf(_f, "ps_victim");

        var res = await Api.SendAsync(attacker, HttpMethod.Put, Url, Body("Attacker Name", "owned", null, true, false, userId: victimId));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var db = ProfileTestKit.NewDb(_f);
        var v = await db.Users.AsNoTracking().SingleAsync(x => x.UserName == "ps_victim");
        var a = await db.Users.AsNoTracking().SingleAsync(x => x.UserName == "ps_attacker");
        Assert.Equal("Test ps_victim", v.DisplayName); Assert.Null(v.Bio); Assert.False(v.IsProfilePublic);
        Assert.Equal("Attacker Name", a.DisplayName); Assert.True(a.IsProfilePublic);
        Assert.Equal("Test ps_victim", (await Json(await victim.GetAsync(Url))).GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task The_json_never_contains_the_email_or_the_user_id()
    {
        var c = await Api.UserAsync(_f, "ps_noleak");
        var id = await ProfileTestKit.IdOf(_f, "ps_noleak");
        var get = await (await c.GetAsync(Url)).Content.ReadAsStringAsync();
        var put = await (await Api.SendAsync(c, HttpMethod.Put, Url, Body("Name"))).Content.ReadAsStringAsync();
        foreach (var raw in new[] { get, put })
        {
            Assert.DoesNotContain("ps_noleak@example.com", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(id, raw);
            Assert.DoesNotContain("role", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("lockout", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_malformed_body_gets_a_clean_400()
    {
        var c = await Api.UserAsync(_f, "ps_badjson");
        var token = await c.GetTokenAsync("/");
        var req = new HttpRequestMessage(HttpMethod.Put, Url) { Content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json") };
        req.Headers.Add("RequestVerificationToken", token);
        var res = await c.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.DoesNotContain(" at MovieTV", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_settings_page_shows_current_values_encoded_and_loads_its_script()
    {
        var c = await Api.UserAsync(_f, "ps_page");
        await Api.SendAsync(c, HttpMethod.Put, Url, Body("<b>Bold</b> \"q\"", "<script>x</script>", new[] { "Horror" }, pub: true));
        var res = await c.GetAsync("/Profile/Settings");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("id=\"settings-form\"", html);
        Assert.Contains("/js/profile-settings.js", html);
        Assert.DoesNotContain("<b>Bold</b>", html);
        Assert.DoesNotContain("<script>x</script>", html);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", html);
        Assert.Matches("value=\"Horror\"\\s+checked", html);
        Assert.Matches("id=\"s-public\"[^>]*checked", html);
        Assert.DoesNotMatch("id=\"s-similar\"[^>]*checked", html);
    }

    [Fact]
    public async Task Sample_members_have_no_settings()
    {
        // Sample accounts cannot sign in, so the only way in would be a direct call to the service: it must refuse.
        using var scope = _f.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<MovieTV.Web.Services.Social.IPublicProfileService>();
        string sampleId;
        using (var db = ProfileTestKit.NewDb(_f)) sampleId = (await db.Users.AsNoTracking().FirstAsync(u => u.IsSample)).Id;
        Assert.Null(await svc.GetSettingsAsync(sampleId));
        var r = await svc.UpdateSettingsAsync(sampleId, new MovieTV.Web.Models.Social.UpdateProfileSettingsRequest("X", null, null, true, false));
        Assert.False(r.Success);
    }
}
