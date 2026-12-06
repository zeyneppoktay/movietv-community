using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The whole application with the router on and two cloud providers configured against a STUBBED HTTP layer (no network): the admin
/// connection test, secret handling, authorization and what the dashboard reports afterwards.
/// </summary>
public class AiPoolWorkflowTests : IClassFixture<AiPoolWorkflowTests.PoolFactory>
{
    private const string FakeKey = "test-only-key-8842";

    public sealed class PoolFactory : AppFactory
    {
        internal AiStubHandler Wire { get; } = new()
        {
            OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK,
                "{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":9,\"completion_tokens\":4}}")),
        };

        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseSetting("AI:Provider", "Router");
            builder.UseSetting("AiProviders:Providers:ovh-anonymous:Enabled", "true");
            builder.UseSetting("AiProviders:Providers:ovh-anonymous:ApiKey", FakeKey);   // must be ignored: a keyed call would be billed
            builder.UseSetting("AiProviders:Providers:groq:Enabled", "false");
            builder.UseSetting("AiProviders:Providers:groq:ApiKey", FakeKey);
            builder.ConfigureServices(s => s.AddHttpClient("ai-llm").ConfigurePrimaryHttpMessageHandler(() => Wire));
        }
    }

    private readonly PoolFactory _f;
    public AiPoolWorkflowTests(PoolFactory f) => _f = f;

    [Fact]
    public async Task Only_an_administrator_can_run_a_connection_test()
    {
        var before = _f.Wire.Calls;
        var visitor = await Api.SendAsync(_f.NewClient(), HttpMethod.Post, "/api/admin/ai/providers/ovh-anonymous/test", new { });
        Assert.Contains(visitor.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest });
        var member = await Api.UserAsync(_f, "pool_member1");
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/ai/providers/ovh-anonymous/test", new { })).StatusCode);
        Assert.Equal(before, _f.Wire.Calls);
    }

    [Fact]
    public async Task The_dashboard_tests_a_provider_without_credentials_where_none_belong_and_never_shows_a_key()
    {
        var admin = await Community.AdminAsync(_f);

        var disabled = await (await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/groq/test", new { })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not_sent", disabled.GetProperty("outcome").GetString());

        var run = await (await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/ovh-anonymous/test", new { })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(run.GetProperty("ok").GetBoolean());
        Assert.EndsWith(".ovh.net", _f.Wire.Last!.RequestUri!.Host);
        Assert.Null(_f.Wire.Last.Headers.Authorization);                       // the configured key was not sent

        var providersText = await admin.GetStringAsync("/api/admin/ai/providers");
        var usageText = await admin.GetStringAsync("/api/admin/ai/usage?days=1");
        var eventsText = await admin.GetStringAsync("/api/admin/ai/events?take=20");
        foreach (var text in new[] { providersText, usageText, eventsText }) Assert.DoesNotContain(FakeKey, text);

        var list = JsonDocument.Parse(providersText).RootElement.EnumerateArray().ToDictionary(p => p.GetProperty("id").GetString()!);
        var ovh = list["ovh-anonymous"];
        Assert.False(ovh.GetProperty("keyRequired").GetBoolean()); Assert.Equal(2, ovh.GetProperty("requestsPerMinute").GetInt32());
        Assert.Equal("free", ovh.GetProperty("costStatus").GetString()); Assert.Equal("healthy", ovh.GetProperty("health").GetString());
        Assert.NotEqual(JsonValueKind.Null, ovh.GetProperty("lastSuccess").ValueKind);
        Assert.True(list["groq"].GetProperty("keyRequired").GetBoolean()); Assert.True(list["groq"].GetProperty("keyConfigured").GetBoolean());

        var totals = JsonDocument.Parse(usageText).RootElement.GetProperty("totals");
        Assert.True(totals.GetProperty("freeAttempts").GetInt64() >= 1); Assert.Equal(0, totals.GetProperty("paidAttempts").GetInt64());
        Assert.Contains("admin_test", eventsText);
    }

    [Fact]
    public async Task The_rotation_order_and_quota_reset_are_for_administrators_only_and_validated()
    {
        var member = await Api.UserAsync(_f, "pool_member2");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/admin/ai/routing")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/ai/order", new { ids = new[] { "groq" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/ai/providers/groq/reset-quota", new { })).StatusCode);

        var admin = await Community.AdminAsync(_f);
        async Task<HttpStatusCode> Post(string url, object body) => (await Api.SendAsync(admin, HttpMethod.Post, url, body)).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/api/admin/ai/order", new { ids = new[] { "groq", "groq" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/api/admin/ai/order", new { ids = new[] { "nobody" } }));
        Assert.Equal(HttpStatusCode.OK, await Post("/api/admin/ai/order", new { ids = new[] { "openrouter-free", "ovh-anonymous" } }));
        Assert.Equal(HttpStatusCode.OK, await Post("/api/admin/ai/providers/ovh-anonymous/reset-quota", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/api/admin/ai/providers/nobody/reset-quota", new { }));

        var plans = await admin.GetFromJsonAsync<JsonElement>("/api/admin/ai/routing");
        var steps = plans[0].GetProperty("steps").EnumerateArray().ToList();
        var ids = steps.Select(x => x.GetProperty("providerId").GetString()).ToList();
        Assert.True(ids.IndexOf("openrouter-free") < ids.IndexOf("ovh-anonymous"));
        Assert.Equal("disabled", steps.Single(x => x.GetProperty("providerId").GetString() == "groq").GetProperty("reason").GetString());
        var forMembers = plans[1].GetProperty("steps").EnumerateArray().Single(x => x.GetProperty("providerId").GetString() == "ovh-anonymous");
        Assert.Equal("skipped", forMembers.GetProperty("state").GetString());               // never for member data
    }

    [Fact]
    public async Task A_paid_model_cannot_be_chosen_from_the_dashboard()
    {
        var admin = await Community.AdminAsync(_f);
        var res = await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/ai/providers/groq", new { models = new[] { "some/paid-model" } });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("free-model list", await res.Content.ReadAsStringAsync());
    }
}
