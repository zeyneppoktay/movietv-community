using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Security;

namespace MovieTV.Tests;

/// <summary>Demo accounts, log-in and registration limits, and what the public endpoints reveal about accounts.</summary>
public class AuthProtectionTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class Hosted : AppFactory
    {
        public string Env { get; init; } = "Testing";
        public Dictionary<string, string> Settings { get; init; } = new();
        public Clock Clock { get; } = new();

        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Env);
            foreach (var (key, value) in Settings) builder.UseSetting(key, value);
            builder.ConfigureServices(s => s.AddSingleton(new AuthThrottle(Clock)));
        }
    }

    /// <summary>Small limits so each one can be reached; windows are the real defaults.</summary>
    private static Hosted Limited(params (string Key, int Value)[] limits)
    {
        var f = new Hosted();
        foreach (var (key, value) in limits) f.Settings["AuthLimits:" + key] = value.ToString();
        return f;
    }

    private static async Task<(HttpStatusCode Status, string Html, HttpResponseMessage Response)> Login(HttpClient c, string user, string password)
    {
        var r = await c.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = user, ["Password"] = password });
        return (r.StatusCode, await r.Content.ReadAsStringAsync(), r);
    }

    private static async Task<HttpResponseMessage> Register(AppFactory f, string user, string? email = null)
    {
        var fields = HttpHelpers.RegisterFields(user);
        if (email is not null) fields["Email"] = email;
        return await f.NewClient().PostFormAsync("/Account/Register", "/Account/Register", fields);
    }

    private static string FormError(string html) =>
        WebUtility.HtmlDecode(Regex.Replace(Regex.Match(html, "id=\"form-error\"[^>]*>(.*?)</div>\\s*<div class=\"field\"", RegexOptions.Singleline).Groups[1].Value, "<[^>]+>", " ")).Trim();

    // ---------------------------------------------------------------- demo administrator
    [Theory]
    [InlineData("Testing")]
    [InlineData("Production")]
    public async Task There_is_no_passwordless_administrator(string env)
    {
        using var f = new Hosted { Env = env };
        var c = f.NewClient();
        Assert.DoesNotContain("Continue as Demo Admin", await c.GetStringAsync("/Account/Login"));
        foreach (var role in new[] { "admin", "ADMIN" })
        {
            var r = await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = role });
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }
        Assert.NotEqual(HttpStatusCode.OK, (await c.GetAsync("/Admin")).StatusCode);
    }

    [Fact]
    public async Task The_demo_member_shortcut_refuses_an_account_that_was_made_administrator()
    {
        using var f = new Hosted();
        var c = f.NewClient();
        using (var scope = f.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.AddToRoleAsync((await users.FindByNameAsync("mia_reels"))!, Roles.Admin);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostFormAsync("/Account/DemoLogin", "/Account/Login", new() { ["role"] = "user" })).StatusCode);
    }

    private sealed class Shared : AppFactory
    {
        public string Env { get; init; } = "Testing";
        public string Db { get; init; } = "Data Source=" + Path.Combine(Path.GetTempPath(), $"movietv-test-{Guid.NewGuid():N}.db");
        public string Keys { get; init; } = Path.Combine(Path.GetTempPath(), $"movietv-xunit-keys-{Guid.NewGuid():N}");
        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Env);
            builder.UseSetting("ConnectionStrings:Default", Db);
            builder.ConfigureServices(s => s.AddDataProtection().SetApplicationName("shared-test").PersistKeysToFileSystem(new DirectoryInfo(Keys)));
        }
    }

    [Fact]
    public async Task A_database_and_cookie_from_development_give_no_access_in_production()
    {
        var path = Path.Combine(Path.GetTempPath(), $"movietv-copied-{Guid.NewGuid():N}.db");
        var keys = Path.Combine(Path.GetTempPath(), $"movietv-xunit-keys-{Guid.NewGuid():N}");
        try
        {
            using var local = new Shared { Env = "Testing", Db = "Data Source=" + path, Keys = keys };
            var signedIn = await local.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "reel_admin", ["Password"] = "test-admin-1234" });
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            var cookie = signedIn.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(".AspNetCore.Identity.Application")).Split(';')[0];

            async Task<HttpStatusCode> AdminWithCookie(AppFactory f)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, "/Admin");
                request.Headers.Add("Cookie", cookie);
                return (await f.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false }).SendAsync(request)).StatusCode;
            }
            Assert.Equal(HttpStatusCode.OK, await AdminWithCookie(local));                      // the cookie itself is good

            using var live = new Shared { Env = "Production", Db = "Data Source=" + path, Keys = keys };
            using (var scope = live.Services.CreateScope())
                Assert.NotNull(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("reel_admin"));
            Assert.Equal(HttpStatusCode.Redirect, await AdminWithCookie(live));                 // sent to log in
            foreach (var (user, password) in new[] { ("reel_admin", "test-admin-1234"), (" Reel_Admin ", "test-admin-1234"), ("mia_reels", "test-user-1234") })
            {
                var r = await Login(live.NewClient(), user, password);
                Assert.Equal(HttpStatusCode.OK, r.Status);
                Assert.Equal(AuthMessages.LoginFailed, FormError(r.Html));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(path); Directory.Delete(keys, true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("reel_admin")]
    [InlineData("Mia_Reels")]
    public async Task The_demo_names_cannot_be_registered_in_production(string name)
    {
        using var f = new Hosted { Env = "Production" };
        var fields = HttpHelpers.RegisterFields(name);
        fields["Name"] = "Ordinary Person";                       // the display-name rules are not what is tested here
        var r = await f.NewClient().PostFormAsync("/Account/Register", "/Account/Register", fields);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains(AuthMessages.UserTaken, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Contains("\"available\":false", await f.NewClient().GetStringAsync("/Account/UsernameAvailable?u=" + name.ToLowerInvariant()));
    }

    // ---------------------------------------------------------------- log-in limits
    [Theory]
    [InlineData("limit_real")]
    [InlineData("no_such_member")]
    public async Task Repeated_failures_are_throttled_the_same_way_for_real_and_unknown_names_and_recover(string name)
    {
        using var f = new Hosted();                                        // real default limits for log-in
        Assert.Equal(HttpStatusCode.Redirect, (await Register(f, "limit_real")).StatusCode);
        var c = f.NewClient();
        for (var i = 0; i < 5; i++)
        {
            var r = await Login(c, name, "wrong-pass-1");
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Equal(AuthMessages.LoginFailed, FormError(r.Html));
        }
        var blocked = await Login(c, name, "Passw0rdOK");                  // even the right password waits
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("300", blocked.Response.Headers.GetValues("Retry-After").Single());
        Assert.Equal("Too many attempts. Please wait about 5 minutes and try again.", FormError(blocked.Html));
        Assert.DoesNotContain("Passw0rdOK", blocked.Html);

        f.Clock.Advance(200);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(c, name, "wrong-pass-1")).Status);   // refused tries do not extend the wait
        f.Clock.Advance(101);
        var after = await Login(c, name, "Passw0rdOK");
        Assert.Equal(name == "limit_real" ? HttpStatusCode.Redirect : HttpStatusCode.OK, after.Status);
    }

    [Fact]
    public async Task Failures_never_lock_the_account_itself_and_a_success_clears_the_count()
    {
        using var f = new Hosted();
        await Register(f, "nolock_user");
        var c = f.NewClient();
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 4; i++) await Login(c, "nolock_user", "wrong-pass-1");
            Assert.Equal(HttpStatusCode.Redirect, (await Login(f.NewClient(), "nolock_user", "Passw0rdOK")).Status);
        }
        using var scope = f.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("nolock_user");
        Assert.Equal(0, user!.AccessFailedCount);
        Assert.Null(user.LockoutEnd);
    }

    private static async Task<int> PostLoginFrom(Hosted f, string address, string user, string password)
    {
        var client = f.NewClient();
        var page = await client.GetAsync("/Account/Login");
        var token = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var cookie = page.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        var body = await new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = user, ["Password"] = password, ["__RequestVerificationToken"] = token }).ReadAsByteArrayAsync();
        var context = await f.Server.SendAsync(x =>
        {
            x.Request.Method = "POST";
            x.Request.Scheme = "http";
            x.Request.Host = new HostString("localhost");
            x.Request.Path = "/Account/Login";
            x.Request.ContentType = "application/x-www-form-urlencoded";
            x.Request.ContentLength = body.Length;
            x.Request.Headers.Cookie = cookie;
            x.Request.Body = new MemoryStream(body);
            x.Connection.RemoteIpAddress = IPAddress.Parse(address);
        });
        return context.Response.StatusCode;
    }

    [Fact]
    public async Task One_address_cannot_lock_another_address_out_of_an_account()
    {
        using var f = new Hosted { Env = "Production" };
        await Register(f, "victim_user");
        for (var i = 0; i < 12; i++) await PostLoginFrom(f, "203.0.113.7", "victim_user", "wrong-pass-1");
        Assert.Equal(429, await PostLoginFrom(f, "203.0.113.7", "victim_user", "wrong-pass-1"));
        Assert.Equal(302, await PostLoginFrom(f, "198.51.100.4", "victim_user", "Passw0rdOK"));
    }

    [Fact]
    public async Task Guessing_from_many_addresses_is_slowed_temporarily()
    {
        using var f = new Hosted { Env = "Production", Settings = { ["AuthLimits:LoginFailuresPerAccount"] = "6" } };
        await Register(f, "spread_user");
        for (var i = 1; i <= 6; i++) Assert.Equal(200, await PostLoginFrom(f, $"203.0.113.{i}", "spread_user", "wrong-pass-1"));
        Assert.Equal(429, await PostLoginFrom(f, "203.0.113.50", "spread_user", "Passw0rdOK"));
        f.Clock.Advance(901);
        Assert.Equal(302, await PostLoginFrom(f, "203.0.113.50", "spread_user", "Passw0rdOK"));
    }

    [Fact]
    public async Task One_address_cannot_try_unlimited_usernames()
    {
        using var f = Limited(("LoginAttemptsPerAddress", 3));
        var c = f.NewClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Login(c, "spray" + i, "wrong-pass-1")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(c, "spray9", "wrong-pass-1")).Status);
        f.Clock.Advance(301);
        Assert.Equal(HttpStatusCode.OK, (await Login(c, "spray9", "wrong-pass-1")).Status);
    }

    // ---------------------------------------------------------------- registration limits
    [Fact]
    public async Task Registration_attempts_and_new_accounts_are_limited_and_recover()
    {
        using var f = Limited(("AccountsPerAddress", 2), ("RegisterAttemptsPerAddress", 6));
        Assert.Equal(HttpStatusCode.Redirect, (await Register(f, "reg_one")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Register(f, "reg_one")).StatusCode);                 // a refused registration costs no account permit
        Assert.Equal(HttpStatusCode.Redirect, (await Register(f, "reg_two")).StatusCode);
        var third = await Register(f, "reg_three");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var html = await third.Content.ReadAsStringAsync();
        Assert.Contains("Too many attempts. Please wait about", FormError(html));
        Assert.DoesNotContain("Passw0rdOK", html);
        await Register(f, "reg_four");
        await Register(f, "reg_five");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Register(f, "reg_six_")).StatusCode);   // attempts exhausted too
        f.Clock.Advance(3601);
        Assert.Equal(HttpStatusCode.Redirect, (await Register(f, "reg_three")).StatusCode);
    }

    [Fact]
    public async Task The_username_check_is_limited_and_recovers()
    {
        using var f = Limited(("UsernameChecksPerAddress", 3));
        var c = f.NewClient();
        for (var i = 0; i < 3; i++) Assert.Contains("\"available\":true", await c.GetStringAsync("/Account/UsernameAvailable?u=freename" + i));
        var r = await c.GetAsync("/Account/UsernameAvailable?u=mia_reels");
        Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
        Assert.DoesNotContain("available", await r.Content.ReadAsStringAsync());
        Assert.True(r.Headers.Contains("Retry-After"));
        f.Clock.Advance(61);
        Assert.Contains("\"available\":false", await c.GetStringAsync("/Account/UsernameAvailable?u=mia_reels"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, -1)]
    public void Settings_cannot_switch_a_limit_off(int permits, int seconds)
    {
        var limit = Limit.Of(permits, seconds);
        Assert.Equal(1, limit.Permits);
        Assert.Equal(TimeSpan.FromSeconds(1), limit.Window);
        Assert.Equal(TimeSpan.FromDays(1), Limit.Of(5, int.MaxValue).Window);
    }

    [Fact]
    public void IPv6_clients_are_grouped_by_their_network()
    {
        Assert.Equal(AuthThrottle.ClientKey(IPAddress.Parse("2001:db8:1:2::1")), AuthThrottle.ClientKey(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(AuthThrottle.ClientKey(IPAddress.Parse("2001:db8:1:2::1")), AuthThrottle.ClientKey(IPAddress.Parse("2001:db8:1:3::1")));
        Assert.Equal("203.0.113.7", AuthThrottle.ClientKey(IPAddress.Parse("::ffff:203.0.113.7")));
    }

    // ---------------------------------------------------------------- what responses reveal
    [Fact]
    public async Task Registration_does_not_say_that_an_email_address_has_an_account()
    {
        using var f = new Hosted();
        await Register(f, "mail_owner", "owner@example.com");
        var html = await (await Register(f, "mail_other", "OWNER@example.com")).Content.ReadAsStringAsync();
        Assert.Equal(AuthMessages.RegistrationRefused, FormError(html));
        var text = WebUtility.HtmlDecode(html);
        Assert.DoesNotContain("e-mail address already exists", text);
        Assert.DoesNotContain("is already taken", text);
    }

    [Fact]
    public async Task A_private_member_answers_exactly_like_a_member_who_does_not_exist()
    {
        using var f = new Hosted();
        await Register(f, "hidden_member");
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == "hidden_member");
            user.IsProfilePublic = false;
            await db.SaveChangesAsync();
        }
        var viewer = f.NewClient();
        await viewer.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields("curious_one"));
        var token = await viewer.GetTokenAsync("/");

        async Task<string> Answer(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            if (method != HttpMethod.Get) request.Headers.Add("RequestVerificationToken", token);
            var r = await viewer.SendAsync(request);
            var body = await r.Content.ReadAsStringAsync();
            body = Regex.Replace(body, "(__RequestVerificationToken\"[^>]*value=|request-verification-token\" content=)\"[^\"]*\"", "$1\"\"");
            return (int)r.StatusCode + "|" + r.Headers.Location + "|" + body.Replace("hidden_member", "NAME").Replace("absent_member", "NAME");
        }

        foreach (var (method, url) in new[]
        {
            (HttpMethod.Get, "/u/{0}"), (HttpMethod.Get, "/u/{0}/followers"), (HttpMethod.Get, "/u/{0}/following"),
            (HttpMethod.Get, "/api/follow/{0}/followers"), (HttpMethod.Get, "/api/follow/{0}/following"),
            (HttpMethod.Post, "/api/follow/{0}"), (HttpMethod.Delete, "/api/follow/{0}"),
            (HttpMethod.Post, "/api/blocks/{0}"), (HttpMethod.Get, "/Messages/New/{0}"), (HttpMethod.Get, "/api/matches/{0}"),
        })
            Assert.Equal(await Answer(method, string.Format(url, "absent_member")), await Answer(method, string.Format(url, "hidden_member")));

        var search = await f.NewClient().GetStringAsync("/api/members?q=hidden_member");
        Assert.DoesNotContain("\"userName\":\"hidden_member\"", search);                 // (the query itself is echoed back)
        Assert.DoesNotContain("@example.com", await f.NewClient().GetStringAsync("/api/members"));
    }

    // ---------------------------------------------------------------- development isolation
    [Theory]
    [InlineData("Forwarded", "for=203.0.113.7")]
    [InlineData("X-Forwarded-For", "203.0.113.7")]
    [InlineData("X-Forwarded-Host", "tunnel.example")]
    [InlineData("X-Forwarded-Proto", "https")]
    [InlineData("X-Real-IP", "203.0.113.7")]
    [InlineData("Via", "1.1 proxy")]
    [InlineData("CF-Connecting-IP", "203.0.113.7")]
    public async Task Requests_passed_on_by_a_proxy_or_tunnel_are_refused_locally_only(string header, string value)
    {
        foreach (var (env, expected) in new[] { ("Testing", HttpStatusCode.Forbidden), ("Development", HttpStatusCode.Forbidden), ("Production", HttpStatusCode.OK) })
        {
            using var f = new Hosted { Env = env };
            var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Host = "localhost";
            request.Headers.TryAddWithoutValidation(header, value);
            Assert.Equal(expected, (await f.NewClient().SendAsync(request)).StatusCode);
        }
    }

    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")]
    public void A_local_environment_cannot_be_given_a_public_host_name(string env)
    {
        using var f = new Hosted { Env = env, Settings = { ["AllowedHosts"] = "localhost;abc.tunnel.example" } };
        var error = Assert.ThrowsAny<Exception>(() => f.NewClient());
        Assert.Contains("this computer only", error.ToString());
    }
}
