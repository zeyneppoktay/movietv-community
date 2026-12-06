using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

public class AuthTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AuthTests(AppFactory f) => _f = f;

    [Fact]
    public async Task Login_and_register_pages_render_with_the_project2_layout()
    {
        var c = _f.NewClient();
        var login = await c.GetStringAsync("/Account/Login");
        var reg = await c.GetStringAsync("/Account/Register");
        Assert.Contains("auth-card", login);
        Assert.Contains("id=\"login-form\"", login);
        Assert.Contains("id=\"register-form\"", reg);
        Assert.Contains("TMDB", login); // attribution notice in the footer
    }

    [Fact]
    public async Task Register_creates_a_hashed_account_and_signs_in()
    {
        var c = _f.NewClient();
        var res = await c.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("newuser1"));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), v => v.StartsWith(".AspNetCore.Identity.Application"));

        using var scope = _f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var u = await users.FindByNameAsync("newuser1");
        Assert.NotNull(u);
        Assert.NotEqual("Passw0rdOK", u!.PasswordHash);          // stored as a hash only
        Assert.True(await users.IsInRoleAsync(u, "User"));
    }

    [Fact]
    public async Task Register_rejects_duplicate_username_and_weak_password()
    {
        var c = _f.NewClient();
        await c.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("dupeuser"));

        var c2 = _f.NewClient();
        var dupe = await c2.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("dupeuser"));
        Assert.Equal(HttpStatusCode.OK, dupe.StatusCode);
        Assert.Contains("already taken", await dupe.Content.ReadAsStringAsync());

        var weak = await c2.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("weakpw1", "short"));
        Assert.Equal(HttpStatusCode.OK, weak.StatusCode);
        Assert.Contains("at least 8", await weak.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_succeeds_with_correct_password_and_fails_generically_otherwise()
    {
        await _f.NewClient().PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("loginuser"));

        var good = await _f.NewClient().PostFormAsync("/Account/Login", "/Account/Login",
            new() { ["Username"] = "loginuser", ["Password"] = "Passw0rdOK" });
        Assert.Equal(HttpStatusCode.Redirect, good.StatusCode);

        var bad = await _f.NewClient().PostFormAsync("/Account/Login", "/Account/Login",
            new() { ["Username"] = "loginuser", ["Password"] = "wrong-pass-1" });
        var unknown = await _f.NewClient().PostFormAsync("/Account/Login", "/Account/Login",
            new() { ["Username"] = "nobody_here", ["Password"] = "wrong-pass-1" });
        var b1 = await bad.Content.ReadAsStringAsync();
        var b2 = await unknown.Content.ReadAsStringAsync();
        Assert.Contains("Incorrect username or password", b1);
        Assert.Contains("Incorrect username or password", b2);   // same message: no user enumeration
    }

    [Fact]
    public async Task Post_without_antiforgery_token_is_rejected()
    {
        var res = await _f.NewClient().PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["Username"] = "x", ["Password"] = "y" }));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Logout_requires_post_and_clears_the_session()
    {
        var c = _f.NewClient();
        await c.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("logoutuser"));
        Assert.Contains("logoutuser", await c.GetStringAsync("/")); // user menu visible
        var res = await c.PostFormAsync("/Account/Logout", "/", new());
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.DoesNotContain("user-menu", await c.GetStringAsync("/"));
    }

    [Fact]
    public async Task Username_availability_endpoint_returns_json()
    {
        var c = _f.NewClient();
        await c.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("takenname"));
        var taken = await c.GetStringAsync("/Account/UsernameAvailable?u=takenname");
        var free = await c.GetStringAsync("/Account/UsernameAvailable?u=freename99");
        Assert.Contains("\"available\":false", taken);
        Assert.Contains("\"available\":true", free);
    }
}

public class DemoModeTests
{
    [Fact]
    public async Task Demo_shortcuts_work_when_demo_mode_is_enabled()
    {
        using var f = new AppFactory();
        var c = f.NewClient();
        Assert.Contains("Continue as Demo User", await c.GetStringAsync("/Account/Login"));

        var user = await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = "user" });
        Assert.Equal(HttpStatusCode.Redirect, user.StatusCode);

        var admin = f.NewClient();
        var res = await admin.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "reel_admin", ["Password"] = "test-admin-1234" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var a = await users.FindByNameAsync("reel_admin");
        Assert.True(await users.IsInRoleAsync(a!, "Admin"));
    }

    [Fact]
    public async Task Demo_shortcuts_and_accounts_do_not_exist_when_demo_mode_is_off()
    {
        using var f = new DemoOffAppFactory();
        var c = f.NewClient();
        Assert.DoesNotContain("Continue as Demo", await c.GetStringAsync("/Account/Login"));

        var res = await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = "admin" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);

        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByNameAsync("reel_admin"));
        Assert.Null(await users.FindByNameAsync("mia_reels"));
    }
}
