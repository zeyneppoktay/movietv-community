using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Security;

namespace MovieTV.Tests;

/// <summary>Security headers, the Host-header allowlist and the local-only rule for Development and Testing.</summary>
public class HttpHardeningTests
{
    private sealed class Hosted : AppFactory
    {
        public string Env { get; init; } = "Testing";
        public Dictionary<string, string> Settings { get; init; } = new();

        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Env);
            foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        }
    }

    private static Dictionary<string, string> Directives(HttpResponseMessage response) =>
        response.Headers.GetValues("Content-Security-Policy").Single().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToDictionary(d => d.Split(' ')[0], d => d[d.Split(' ')[0].Length..].Trim());

    [Theory]
    [InlineData("Testing", "/")]
    [InlineData("Testing", "/AIDiscovery")]
    [InlineData("Testing", "/css/base.css")]
    [InlineData("Testing", "/js/auth-messages.js")]
    [InlineData("Testing", "/api/titles/browse?type=movie")]
    [InlineData("Testing", "/api/watchlist")]               // 401
    [InlineData("Testing", "/no-such-page")]                // 404
    [InlineData("Production", "/")]
    public async Task Every_response_carries_the_security_headers(string env, string path)
    {
        using var f = new Hosted { Env = env };
        var r = await f.NewClient().GetAsync(path);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", r.Headers.GetValues("Referrer-Policy").Single());
        Assert.NotEmpty(Directives(r));
    }

    [Fact]
    public async Task The_content_security_policy_is_an_explicit_allowlist()
    {
        using var f = new Hosted();
        var d = Directives(await f.NewClient().GetAsync("/"));
        Assert.Equal("'self'", d["default-src"]);
        Assert.Equal("'self'", d["script-src"]);
        Assert.Equal("'self'", d["style-src"]);
        Assert.Equal("'unsafe-inline'", d["style-src-attr"]);
        Assert.Equal("'self' https://image.tmdb.org", d["img-src"]);
        Assert.Equal("'self'", d["connect-src"]);
        Assert.Equal("'self'", d["form-action"]);
        Assert.Equal("'self'", d["base-uri"]);
        Assert.Equal("'none'", d["object-src"]);
        Assert.Equal("'none'", d["frame-ancestors"]);
        Assert.All(d, kv => Assert.DoesNotContain("*", kv.Value));
        Assert.All(d, kv => Assert.DoesNotContain("unsafe-eval", kv.Value));
        Assert.Equal(new[] { "style-src-attr" }, d.Where(kv => kv.Value.Contains("unsafe-inline")).Select(kv => kv.Key));
    }

    [Fact]
    public void The_image_host_follows_the_configured_TMDB_image_address()
    {
        Assert.Contains("img-src 'self' https://images.example.org;", HttpHardening.ContentSecurityPolicy("https://images.example.org/t/p/"));
        Assert.Contains("img-src 'self';", HttpHardening.ContentSecurityPolicy("not a url"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Browse")]
    [InlineData("/Account/Login")]
    [InlineData("/Account/Register")]
    [InlineData("/AIDiscovery")]
    public async Task Pages_need_no_inline_script_style_block_or_event_handler(string path)
    {
        using var f = new Hosted();
        var html = await f.NewClient().GetStringAsync(path);
        Assert.DoesNotMatch(new Regex(@"<script(?![^>]*\ssrc=)[^>]*>", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"<style[\s>]", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"<[^>]+\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);
    }

    private static async Task<HttpResponseMessage> Get(HttpClient client, string? host, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if (host is not null) request.Headers.Host = host;
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost:5222")]
    [InlineData("127.0.0.1:5300")]
    [InlineData("[::1]:5222")]
    public async Task Local_host_names_are_accepted(string host)
    {
        using var f = new Hosted();
        Assert.Equal(HttpStatusCode.OK, (await Get(f.NewClient(), host)).StatusCode);
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("localhost.evil.example")]
    [InlineData("192.168.1.20:5222")]
    [InlineData("0.0.0.0:5222")]
    public async Task Other_host_names_are_rejected(string host)
    {
        using var f = new Hosted();
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(f.NewClient(), host)).StatusCode);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public async Task A_forwarded_host_header_is_not_trusted(string forwardedHeadersEnabled)
    {
        using var f = new Hosted { Settings = { ["ForwardedHeaders_Enabled"] = forwardedHeadersEnabled } };
        var client = f.NewClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "evil.example", ("X-Forwarded-Host", "localhost"))).StatusCode);
        var passedOn = await Get(client, "localhost", ("X-Forwarded-Host", "evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, passedOn.StatusCode);                       // the local environments refuse proxied requests
        Assert.DoesNotContain("evil.example", await passedOn.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_administrator_can_name_the_production_host()
    {
        using var f = new Hosted { Env = "Production", Settings = { ["AllowedHosts"] = "movies.example.org" } };
        var client = f.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "movies.example.org")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "localhost")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(client, "sub.movies.example.org")).StatusCode);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("*.example.org")]
    [InlineData("localhost;*")]
    [InlineData("0.0.0.0")]
    [InlineData("[::]")]
    [InlineData("")]
    public void A_catch_all_host_list_stops_the_application(string allowed)
    {
        using var f = new Hosted { Env = "Production", Settings = { ["AllowedHosts"] = allowed } };
        var error = Assert.ThrowsAny<Exception>(() => f.NewClient());
        Assert.Contains("AllowedHosts", error.ToString());
    }

    private static async Task<int> StatusFrom(Hosted f, string remote, string? forwardedFor = null)
    {
        var context = await f.Server.SendAsync(c =>
        {
            c.Request.Method = "GET";
            c.Request.Scheme = "http";
            c.Request.Host = new HostString("localhost");
            c.Request.Path = "/";
            c.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            if (forwardedFor is not null) c.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });
        return context.Response.StatusCode;
    }

    [Theory]
    [InlineData("127.0.0.1", 200)]
    [InlineData("::1", 200)]
    [InlineData("::ffff:127.0.0.1", 200)]
    [InlineData("192.168.1.20", 403)]
    [InlineData("203.0.113.7", 403)]
    [InlineData("fe80::1", 403)]
    public async Task The_local_environments_answer_only_this_computer(string remote, int expected)
    {
        foreach (var env in new[] { "Development", "Testing" })
        {
            using var f = new Hosted { Env = env };
            Assert.Equal(expected, await StatusFrom(f, remote));
        }
    }

    [Fact]
    public async Task A_forwarded_address_cannot_pretend_to_be_this_computer()
    {
        using var f = new Hosted { Settings = { ["ForwardedHeaders_Enabled"] = "true" } };
        Assert.Equal(403, await StatusFrom(f, "203.0.113.7", forwardedFor: "127.0.0.1"));
    }

    [Fact]
    public async Task Production_is_not_limited_to_local_callers()
    {
        using var f = new Hosted { Env = "Production" };
        Assert.Equal(200, await StatusFrom(f, "203.0.113.7"));
    }

    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();

    [Theory]
    [InlineData("urls", "http://localhost:5222")]
    [InlineData("urls", "https://localhost:7038;http://localhost:5222")]
    [InlineData("urls", "http://127.0.0.1:5300;http://[::1]:5300")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://localhost:5222")]
    public void Loopback_addresses_may_be_used_locally(string key, string value) => HttpHardening.EnsureLoopbackBinding(Config((key, value)));

    [Theory]
    [InlineData("urls", "http://0.0.0.0:5222")]
    [InlineData("urls", "http://+:5222")]
    [InlineData("urls", "http://*:5222")]
    [InlineData("urls", "http://[::]:5222")]
    [InlineData("urls", "http://192.168.1.20:5222")]
    [InlineData("urls", "http://my-laptop:5222")]
    [InlineData("urls", "http://localhost:5222;http://0.0.0.0:5223")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:5222")]
    [InlineData("http_ports", "8080")]
    public void Network_addresses_are_refused_locally(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => HttpHardening.EnsureLoopbackBinding(Config((key, value))));

    [Fact]
    public void Development_does_not_start_on_all_interfaces()
    {
        using var f = new Hosted { Env = "Development", Settings = { ["urls"] = "http://0.0.0.0:5222" } };
        var error = Assert.ThrowsAny<Exception>(() => f.NewClient());
        Assert.Contains("this computer only", error.ToString());
    }

    [Fact]
    public void The_committed_settings_keep_the_documented_workflow_local()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MovieTV.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root.FullName, "src", "MovieTV.Web");
        var settings = new ConfigurationBuilder().AddJsonFile(Path.Combine(web, "appsettings.json")).Build();
        Assert.Equal("localhost;127.0.0.1;[::1]", settings["AllowedHosts"]);
        var profiles = new ConfigurationBuilder().AddJsonFile(Path.Combine(web, "Properties", "launchSettings.json")).Build().GetSection("profiles").GetChildren().ToList();
        Assert.NotEmpty(profiles);
        foreach (var p in profiles) HttpHardening.EnsureLoopbackBinding(Config(("urls", p["applicationUrl"]!)));
    }
}
