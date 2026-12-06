using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The admin-only AI Cost Optimization dashboard and its API: authorization is enforced on the server (not by hiding a link), changes are
/// validated and audited, blocked providers cannot be enabled, and nothing returned contains a key.
/// </summary>
public class AiAdminApiTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiAdminApiTests(AppFactory f) => _f = f;

    private static readonly string[] Gets =
    {
        "/api/admin/ai/providers", "/api/admin/ai/usage?days=7", "/api/admin/ai/events?take=10", "/api/admin/ai/prices", "/api/admin/ai/settings",
    };

    private static async Task<JsonElement> Json(HttpClient c, string url) => await c.GetFromJsonAsync<JsonElement>(url);

    // ---- authorization ----------------------------------------------------------------------------------------------
    [Fact]
    public async Task Visitors_get_401_and_ordinary_members_get_403_on_every_admin_ai_endpoint_even_by_typing_the_url()
    {
        var visitor = _f.NewClient(); var member = await Api.UserAsync(_f, "aiadm_member1");
        foreach (var url in Gets)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(url)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/ai/providers/groq", new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/ai/cache/clear", new { })).StatusCode);
    }

    [Fact]
    public async Task The_admin_page_redirects_visitors_to_sign_in_refuses_members_and_opens_for_an_administrator()
    {
        var visitor = _f.NewClient(); var member = await Api.UserAsync(_f, "aiadm_member2"); var admin = await Community.AdminAsync(_f);

        var anon = await visitor.GetAsync("/Admin/AiCostOptimization");
        Assert.Equal(HttpStatusCode.Redirect, anon.StatusCode); Assert.Contains("/Account/Login", anon.Headers.Location!.ToString());

        var denied = await member.GetAsync("/Admin/AiCostOptimization");
        Assert.True(denied.StatusCode == HttpStatusCode.Forbidden || (denied.StatusCode == HttpStatusCode.Redirect && denied.Headers.Location!.ToString().Contains("AccessDenied")));
        Assert.DoesNotContain("AI Cost Optimization", denied.StatusCode == HttpStatusCode.Forbidden ? await denied.Content.ReadAsStringAsync() : "");

        var ok = await admin.GetAsync("/Admin/AiCostOptimization");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var html = await ok.Content.ReadAsStringAsync();
        Assert.Contains("AI Cost Optimization", html); Assert.Contains("admin-ai.js", html); Assert.Contains("admin-ai.css", html);
        Assert.Contains("Reference cost", html);                                          // the reference-versus-billed explanation is on the page
    }

    // ---- what the administrator sees --------------------------------------------------------------------------------
    [Fact]
    public async Task The_provider_inventory_lists_every_researched_provider_with_class_pool_and_separate_eligibility()
    {
        var admin = await Community.AdminAsync(_f);
        var list = (await Json(admin, "/api/admin/ai/providers")).EnumerateArray().ToDictionary(p => p.GetProperty("id").GetString()!);
        Assert.True(list.Count >= 19);

        foreach (var id in new[] { "zai", "nvidia", "sambanova", "cerebras" })
        {
            var p = list[id];
            Assert.NotEqual(JsonValueKind.Null, p.GetProperty("blockedReason").ValueKind);
            Assert.False(p.GetProperty("canEnable").GetBoolean()); Assert.False(p.GetProperty("integrated").GetBoolean());
            Assert.Equal("not eligible", p.GetProperty("publicEligibility").GetString()); Assert.Equal("not eligible", p.GetProperty("memberEligibility").GetString());
        }
        Assert.Equal("eligible", list["ollama-local"].GetProperty("memberEligibility").GetString());
        Assert.Equal("eligible", list["ollama-local"].GetProperty("publicEligibility").GetString());
        Assert.Equal("eligible", list["cloudflare"].GetProperty("publicEligibility").GetString());
        Assert.Equal("not eligible", list["cloudflare"].GetProperty("memberEligibility").GetString());
        Assert.Equal("not eligible", list["gemini-free"].GetProperty("memberEligibility").GetString());
        Assert.Equal("PaidOnly", list["together"].GetProperty("class").GetString()); Assert.Equal("None", list["together"].GetProperty("pool").GetString());
        Assert.True(list["openrouter-free"].GetProperty("aggregator").GetBoolean());
        // with no keys configured nothing is claimed to be operational
        Assert.All(list.Values, p => { Assert.False(p.GetProperty("integrated").GetBoolean()); Assert.Equal("not_integrated", p.GetProperty("health").GetString()); });
    }

    [Fact]
    public async Task No_admin_response_ever_contains_a_key_a_secret_or_a_prompt()
    {
        var admin = await Community.AdminAsync(_f);
        foreach (var url in Gets)
        {
            var text = (await (await admin.GetAsync(url)).Content.ReadAsStringAsync()).ToLowerInvariant();
            Assert.DoesNotContain("apikey", text); Assert.DoesNotContain("api_key", text); Assert.DoesNotContain("bearer", text);
            Assert.DoesNotContain("secret", text); Assert.DoesNotContain("password", text);
        }
    }

    // ---- changes: validated, authorized, audited --------------------------------------------------------------------
    [Theory]
    [InlineData("zai")] [InlineData("nvidia")] [InlineData("sambanova")] [InlineData("cerebras")] [InlineData("together")] [InlineData("github-models")]
    public async Task Blocked_paid_and_retired_providers_cannot_be_enabled(string id)
    {
        var admin = await Community.AdminAsync(_f);
        var res = await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/" + id, new { enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.False((await Json(admin, "/api/admin/ai/providers")).EnumerateArray().Single(p => p.GetProperty("id").GetString() == id).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task A_provider_that_is_approved_for_nothing_cannot_be_enabled_and_invalid_values_are_rejected()
    {
        var admin = await Community.AdminAsync(_f);
        async Task<HttpStatusCode> Post(string id, object body) => (await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/" + id, body)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Post("cohere", new { enabled = true }));                         // experimental and not approved for any request class
        Assert.Equal(HttpStatusCode.BadRequest, await Post("nobody", new { enabled = true }));                         // unknown provider
        Assert.Equal(HttpStatusCode.BadRequest, await Post("groq", new { priority = 0 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("groq", new { priority = 1001 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("groq", new { }));                                          // nothing to change
        Assert.Equal(HttpStatusCode.BadRequest, await Post("groq", new { models = new[] { "bad model id" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("openrouter-free", new { models = new[] { "meta-llama/llama-3.2-3b-instruct" } }));   // a plain id could be billed
        Assert.Equal(HttpStatusCode.BadRequest, await Post("ollama-local", new { models = new[] { "llama3.2:cloud" } }));                       // cloud models are not local
        Assert.Equal(HttpStatusCode.OK, await Post("openrouter-free", new { models = new[] { "meta-llama/llama-3.2-3b-instruct:free" } }));
        Assert.Equal(HttpStatusCode.OK, await Post("ollama-local", new { models = new[] { "granite3.3:2b" } }));
    }

    [Fact]
    public async Task An_admin_change_is_applied_validated_and_recorded_as_an_audit_event_with_the_actor()
    {
        var admin = await Community.AdminAsync(_f);
        var res = await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/gemini-free", new { enabled = true, priority = 7, models = new[] { "gemini-3.5-flash-lite" } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var p = (await Json(admin, "/api/admin/ai/providers")).EnumerateArray().Single(x => x.GetProperty("id").GetString() == "gemini-free");
        Assert.True(p.GetProperty("enabled").GetBoolean()); Assert.Equal(7, p.GetProperty("priority").GetInt32()); Assert.True(p.GetProperty("overriddenByAdmin").GetBoolean());
        Assert.False(p.GetProperty("integrated").GetBoolean());                      // enabling a provider does not connect it: no key is configured

        var events = await Json(admin, "/api/admin/ai/events?take=20");
        Assert.Contains(events.EnumerateArray(), e => e.GetProperty("kind").GetString() == "admin_change" && e.GetProperty("provider").GetString() == "gemini-free" && e.GetProperty("byAdmin").GetBoolean());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MovieTV.Web.Data.AiDbContext>();
        var row = db.AiProviderSettings.Single(s => s.ProviderId == "gemini-free");
        Assert.Equal((true, 7), (row.Enabled, row.Priority)); Assert.False(string.IsNullOrEmpty(row.UpdatedBy));
        Assert.Contains(db.AiProviderEvents.Where(e => e.Kind == "admin_change").ToList(), e => !string.IsNullOrEmpty(e.ActorUserId));
    }

    [Fact]
    public async Task Query_limits_are_validated_and_the_cache_can_be_cleared_by_an_administrator()
    {
        var admin = await Community.AdminAsync(_f);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/ai/usage?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/ai/usage?days=366")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/ai/events?take=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/ai/events?take=201")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/cache/clear", new { })).StatusCode);
    }

    [Fact]
    public async Task Responses_are_never_cached_by_the_browser()
    {
        var admin = await Community.AdminAsync(_f);
        var res = await admin.GetAsync("/api/admin/ai/providers");
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
    }
}
