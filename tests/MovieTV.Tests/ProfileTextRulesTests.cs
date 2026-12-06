using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

/// <summary>Phase A regression tests for reviewer finding L-5: control / invisible characters and look-alike names in display names and bios.</summary>
public class ProfileTextRulesTests
{
    [Theory]
    [InlineData("Elif Doğan")]
    [InlineData("Ayşe Çelik")]
    [InlineData("Ayşe Yılmaz-Öztürk")]
    [InlineData("José Álvarez")]
    [InlineData("Mary-Jane O'Neil")]
    [InlineData("李小龍")]
    [InlineData("Sam 👩‍💻")]               // emoji with a zero-width JOINER stays allowed
    [InlineData("Adminah Kaya")]            // only WHOLE words are reserved: a name merely starting with "admin" is fine
    [InlineData("Samples Okafor")]
    [InlineData("Sample Okafor")]           // "sample" inside an ordinary name is not an imitation of the label
    [InlineData("Test pp_sample_viewer")]   // the name the existing test helper registers for a username containing "sample"
    public void Real_names_are_accepted(string name) => Assert.Null(ProfileTextRules.CheckDisplayName(name));

    [Theory]
    [InlineData("Sample / Fictional")]
    [InlineData("sample")]
    [InlineData("SAMPLE")]
    [InlineData("Fictional Demo")]
    [InlineData("Totally Fictional")]
    [InlineData("F i c t i o n a l")]
    [InlineData("Sample Member")]
    [InlineData("Sample Demo Account")]
    [InlineData("Admin")]
    [InlineData("ADMIN")]
    [InlineData("A d m i n")]
    [InlineData("A.d.m.i.n")]
    [InlineData("Administrator Bob")]
    [InlineData("Site Moderator")]
    [InlineData("Official Support")]
    [InlineData("System")]
    public void Look_alike_display_names_are_rejected(string name) =>
        Assert.Equal(ProfileTextRules.Imitation, ProfileTextRules.CheckDisplayName(name));

    [Theory]
    [InlineData("Name‮evil")]    // right-to-left override
    [InlineData("Name⁧x⁩")]  // isolates
    [InlineData("Zero​Width")]    // zero-width space
    [InlineData("﻿Leading")]      // BOM
    [InlineData("Line\nBreak")]        // control characters are not allowed in a single-line name
    [InlineData("Bell\u0007")]
    [InlineData("Tab\tName")]
    public void Display_names_with_control_or_invisible_characters_are_rejected(string name) =>
        Assert.Contains("control characters or invisible direction characters", ProfileTextRules.CheckDisplayName(name));

    [Fact]
    public void A_bio_may_have_line_breaks_and_tabs_but_no_other_control_or_invisible_characters()
    {
        Assert.Null(ProfileTextRules.CheckBio("First line\nSecond line\r\n\tIndented, with Ünïcode and 🎬"));
        Assert.Null(ProfileTextRules.CheckBio(""));
        Assert.NotNull(ProfileTextRules.CheckBio("evil‮bio"));
        Assert.NotNull(ProfileTextRules.CheckBio("nul\u0000byte"));
        Assert.NotNull(ProfileTextRules.CheckBio("zero​width"));
        Assert.Null(ProfileTextRules.CheckBio("I like admin panels and sample sizes."));   // the look-alike rule is for display names only
    }
}

/// <summary>The same rules reach the member through both entry points: the settings API and registration.</summary>
public class ProfileTextRulesHttpTests : IClassFixture<ProductionDiFactory>
{
    private readonly ProductionDiFactory _f;
    public ProfileTextRulesHttpTests(ProductionDiFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);
    private static object Body(string name, string bio) => new { displayName = name, bio, favoriteGenres = Array.Empty<string>(), isProfilePublic = false, showInSimilarity = false };

    [Theory]
    [InlineData("Sample / Fictional", "displayName")]
    [InlineData("Admin", "displayName")]
    [InlineData("Evil‮Name", "displayName")]
    public async Task Settings_reject_look_alike_and_invisible_display_names_and_save_nothing(string badName, string field)
    {
        var user = "l5_" + Guid.NewGuid().ToString("N")[..8];
        var c = await Api.UserAsync(_f, user);
        string Before() { using var db = NewDb(); return db.Users.Where(u => u.UserName == user).Select(u => u.DisplayName + "|" + u.Bio).Single(); }
        var before = Before();

        var res = await Api.SendAsync(c, HttpMethod.Put, "/api/profile/settings", Body(badName, "ok bio"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.True(errors.TryGetProperty(field, out _));
        Assert.Equal(before, Before());
    }

    [Fact]
    public async Task Settings_reject_an_invisible_direction_character_in_the_bio_but_accept_a_multi_line_bio_and_a_turkish_name()
    {
        var user = "l5_" + Guid.NewGuid().ToString("N")[..8];
        var c = await Api.UserAsync(_f, user);

        var bad = await Api.SendAsync(c, HttpMethod.Put, "/api/profile/settings", Body("Ayşe Yılmaz", "hello‮evil"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("bio", out _));

        var ok = await Api.SendAsync(c, HttpMethod.Put, "/api/profile/settings", Body("Ayşe Yılmaz", "Line one\nLine two"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var db = NewDb();
        var saved = await db.Users.Where(u => u.UserName == user).Select(u => new { u.DisplayName, u.Bio }).SingleAsync();
        Assert.Equal("Ayşe Yılmaz", saved.DisplayName);
        Assert.Equal("Line one\nLine two", saved.Bio);
    }

    [Theory]
    [InlineData("Site Admin")]
    [InlineData("Sample / Fictional")]
    [InlineData("Name​hidden")]
    public async Task Registration_cannot_bypass_the_rules_and_creates_no_account(string badName)
    {
        var user = "l5r_" + Guid.NewGuid().ToString("N")[..8];
        var c = _f.NewClient();
        var fields = HttpHelpers.RegisterFields(user);
        fields["Name"] = badName;
        var res = await c.PostFormAsync("/Account/Register", "/Account/Register", fields);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                  // the form is shown again, not a redirect into the app
        using var db = NewDb();
        Assert.False(await db.Users.AnyAsync(u => u.UserName == user), "an account was created with a rejected display name");
    }

    [Fact]
    public async Task Registration_still_accepts_a_normal_name()
    {
        var user = "l5r_" + Guid.NewGuid().ToString("N")[..8];
        var fields = HttpHelpers.RegisterFields(user);
        fields["Name"] = "Ayşe Çelik";
        var res = await _f.NewClient().PostFormAsync("/Account/Register", "/Account/Register", fields);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        using var db = NewDb();
        Assert.Equal("Ayşe Çelik", await db.Users.Where(u => u.UserName == user).Select(u => u.DisplayName).SingleAsync());
    }
}
