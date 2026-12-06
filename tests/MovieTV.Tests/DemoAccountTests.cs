using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>
/// The app as a developer runs it (Development environment, the REAL appsettings.Development.json, no extra demo settings),
/// against a throw-away SQLite file and a throw-away key ring. Proves the documented demo accounts really log in.
/// </summary>
public class DevelopmentAppFactory : WebApplicationFactory<Program>
{
    static DevelopmentAppFactory() => Environment.SetEnvironmentVariable("Tmdb__ReadAccessToken", null);   // never a developer's token

    private readonly string _env;
    private readonly string? _enableDemo;
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"movietv-demo-{Guid.NewGuid():N}.db");
    private readonly string _keys = Path.Combine(Path.GetTempPath(), $"movietv-xunit-keys-{Guid.NewGuid():N}");

    public DevelopmentAppFactory() : this("Development", null) { }
    public DevelopmentAppFactory(string environment, string? forceDemoEnabled) { _env = environment; _enableDemo = forceDemoEnabled; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_env);
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath}");
        builder.UseSetting("Tmdb:ReadAccessToken", "");
        // A developer's own User Secrets (which override appsettings in Development) must not change what this test proves: drop them.
        builder.ConfigureAppConfiguration((_, cfg) =>
        {
            foreach (var s in cfg.Sources.OfType<Microsoft.Extensions.Configuration.Json.JsonConfigurationSource>().Where(s => s.Path == "secrets.json").ToList())
                cfg.Sources.Remove(s);
        });
        if (_enableDemo is not null)
        {   // a misconfiguration: demo switched on (with passwords) outside Development
            builder.UseSetting("Demo:Enabled", _enableDemo);
            builder.UseSetting("Demo:UserPassword", "DemoUser2026");
            builder.UseSetting("Demo:AdminPassword", "DemoAdmin2026");
        }
        builder.ConfigureServices(s => s.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(_keys)));   // never the user's real key ring
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _dbPath, _dbPath + "-shm", _dbPath + "-wal" })
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        try { if (Directory.Exists(_keys)) Directory.Delete(_keys, true); } catch { /* best effort */ }
    }

    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
}

public class DemoAccountTests
{
    // These are the credentials the README documents (they come from appsettings.Development.json).
    private const string UserName = "mia_reels", UserPassword = "DemoUser2026";
    private const string AdminName = "reel_admin", AdminPassword = "DemoAdmin2026";

    [Fact]
    public async Task The_documented_demo_user_can_log_in_with_the_documented_password_in_development()
    {
        using var f = new DevelopmentAppFactory();
        var c = f.NewClient();
        var res = await c.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = UserName, ["Password"] = UserPassword });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);                                   // signed in, not shown the form again
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), v => v.StartsWith(".AspNetCore.Identity.Application"));

        var wrong = await f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = UserName, ["Password"] = "not-the-password1" });
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);                                       // a wrong password is still refused
    }

    [Fact]
    public async Task The_documented_demo_admin_can_log_in_and_is_an_admin_in_development()
    {
        using var f = new DevelopmentAppFactory();
        var res = await f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = AdminName, ["Password"] = AdminPassword });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsInRoleAsync((await users.FindByNameAsync(AdminName))!, Roles.Admin));
        Assert.False(await users.IsInRoleAsync((await users.FindByNameAsync(UserName))!, Roles.Admin));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Demo_accounts_and_shortcuts_are_never_created_outside_development_even_if_switched_on(string environment)
    {
        using var f = new DevelopmentAppFactory(environment, forceDemoEnabled: "true");
        var c = f.NewClient();
        Assert.DoesNotContain("Continue as Demo", await c.GetStringAsync("/Account/Login"));
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = "admin" })).StatusCode);

        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Null(await users.FindByNameAsync(UserName));
        Assert.Null(await users.FindByNameAsync(AdminName));
        var login = await f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = AdminName, ["Password"] = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);                                       // the documented password opens nothing there
    }

    [Fact]
    public async Task Seeding_again_never_overwrites_an_existing_demo_account_password()
    {
        using var f = new DevelopmentAppFactory();
        using (var scope = f.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var mia = (await users.FindByNameAsync(UserName))!;
            var token = await users.GeneratePasswordResetTokenAsync(mia);
            Assert.True((await users.ResetPasswordAsync(mia, token, "ChangedByMe99")).Succeeded);   // the developer changed the password
        }
        using (var scope = f.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();            // the app starts again and seeds again

        var changed = await f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = UserName, ["Password"] = "ChangedByMe99" });
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);                                   // their password still works
        var documented = await f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = UserName, ["Password"] = UserPassword });
        Assert.Equal(HttpStatusCode.OK, documented.StatusCode);                                      // and the documented one was not put back
    }

    [Fact]
    public async Task The_login_page_in_development_explains_that_the_administrator_has_no_shortcut()
    {
        using var f = new DevelopmentAppFactory();
        var html = await f.NewClient().GetStringAsync("/Account/Login");
        Assert.Contains("id=\"demo-login\"", html);                                       // the member shortcut is offered
        Assert.DoesNotContain("id=\"admin-login\"", html);                                // the administrator has none
        Assert.Contains("The administrator has no shortcut", html);
        Assert.Contains("reel_admin", html);                                               // and the page names the username to type
        Assert.Contains("the username, not an e-mail address", html);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task The_administrator_hint_is_not_shown_outside_development(string environment)
    {
        using var f = new DevelopmentAppFactory(environment, forceDemoEnabled: "true");
        var html = await f.NewClient().GetStringAsync("/Account/Login");
        Assert.DoesNotContain("The administrator has no shortcut", html);
        Assert.DoesNotContain("reel_admin", html);
    }
}
