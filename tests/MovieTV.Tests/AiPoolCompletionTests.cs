using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Providers;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The completed provider pool: the added providers, free-only rules, known limits, the paid-usage safeguard, the connection test and
/// the optional demo fallback. SIMULATED providers only (fakes and stubbed HTTP): nothing here contacts a real service.
/// </summary>
public class AiPoolCompletionTests
{
    private static ProviderDescriptor D(string id) => ProviderCatalog.All.Single(d => d.Id == id);
    private static readonly RouteRequest Public = RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare);
    private static RouteRequest Fresh(string user) => RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, user);

    private const string Good = "{\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2}}";

    private static ServiceProvider Build(Dictionary<string, string?> data)
    {
        var services = new ServiceCollection();
        services.AddAiServices(new ConfigurationBuilder().AddInMemoryCollection(data).Build());
        return services.BuildServiceProvider();
    }

    // ---- registration and configuration -----------------------------------------------------------------------------
    [Fact]
    public void The_added_providers_are_registered_free_and_public_only()
    {
        foreach (var id in new[] { "ovh-anonymous", "lmstudio-local", "llamacpp-local" })
        {
            var d = D(id);
            Assert.True(d.HasAdapter); Assert.True(d.Keyless); Assert.True(d.ApprovedPublic); Assert.False(d.ApprovedMemberDerived);
            Assert.Null(ProviderCatalog.Validate(d));
        }
        Assert.Equal(AiPool.Primary, D("ovh-anonymous").Pool);
        Assert.Equal(AiPool.Local, D("lmstudio-local").Pool); Assert.Equal(AiPool.Local, D("llamacpp-local").Pool);
        foreach (var id in new[] { "cerebras", "mistral", "huggingface" }) Assert.Equal(AiPool.None, D(id).Pool);   // trial or paid: never selectable
    }

    [Fact]
    public void Nothing_new_is_connected_without_an_explicit_configuration_entry()
    {
        using var none = Build(new() { ["AI:Provider"] = "Router" });
        var r = none.GetRequiredService<AiProviderRegistry>();
        foreach (var d in r.Descriptors) Assert.False(r.IsConnected(d.Id), d.Id);

        using var some = Build(new()
        {
            ["AI:Provider"] = "Router",
            ["AiProviders:Providers:ovh-anonymous:Enabled"] = "true",
            ["AiProviders:Providers:lmstudio-local:Enabled"] = "true",
        });
        var c = some.GetRequiredService<AiProviderRegistry>();
        Assert.True(c.IsConnected("ovh-anonymous")); Assert.True(c.IsConnected("lmstudio-local")); Assert.False(c.IsConnected("llamacpp-local"));
        Assert.True(c.TryGetClient("lmstudio-local", out var local)); Assert.IsType<LocalOpenAiClient>(local);
    }

    // ---- free-only and paid blocking --------------------------------------------------------------------------------
    [Theory]
    [InlineData("gemini-free", "gemini-4-argon")]
    [InlineData("groq", "llama-3.3-70b-versatile")]
    [InlineData("cloudflare", "@cf/zai-org/glm-5.3")]
    [InlineData("ovh-anonymous", "whisper-large-v3")]
    [InlineData("lmstudio-local", "something:cloud")]
    public void A_model_outside_the_documented_free_list_is_rejected(string provider, string model) =>
        Assert.NotNull(AiProvidersOptions.ValidateProvider(provider, 10, 10, new[] { model }, null));

    [Fact]
    public void Default_models_are_on_the_free_list_and_local_endpoints_must_be_loopback()
    {
        foreach (var d in ProviderCatalog.All.Where(d => d.FreeModels is not null))
            Assert.All(ProviderDefaults.Models(d.Id), m => Assert.Contains(m, d.FreeModels!));
        foreach (var id in new[] { "lmstudio-local", "llamacpp-local" })
        {
            Assert.Null(AiProvidersOptions.ValidateProvider(id, 10, 10, new[] { "my-model" }, ProviderDefaults.BaseUrl(id, null)));
            Assert.NotNull(AiProvidersOptions.ValidateProvider(id, 10, 10, Array.Empty<string>(), "https://elsewhere.example.com/v1"));
        }
        Assert.NotNull(AiProvidersOptions.ValidateProvider("ovh-anonymous", 10, 10, Array.Empty<string>(), "https://elsewhere.example.com/v1"));
    }

    [Fact]
    public async Task A_provider_that_reports_a_charge_is_switched_off_and_not_called_again()
    {
        var paid = new FakeLlm("a").Returns("{\"ok\":true}", billed: 0.002); var free = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", paid, Priority: 1), new Spec("b", free, Priority: 2));
        Assert.Equal("a", (await rig.Router.RouteAsync(Public)).ProviderId);
        Assert.Equal("b", (await rig.Router.RouteAsync(Fresh("second"))).ProviderId);
        Assert.Equal(1, paid.Calls);
        Assert.Equal("paid_blocked", rig.Health.Snapshot("a").Status);
        Assert.Contains(rig.Drain().Events, e => e.Kind == "paid_usage_blocked" && e.ProviderId == "a");
    }

    [Fact]
    public async Task A_reported_cost_of_zero_does_not_block_a_provider()
    {
        var a = new FakeLlm("a").Returns("{\"ok\":true}", billed: 0);
        var rig = RouterRig.Create(new Spec("a", a));
        await rig.Router.RouteAsync(Public); await rig.Router.RouteAsync(Fresh("second"));
        Assert.Equal(2, a.Calls);
    }

    // ---- limits -----------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Known_free_limits_apply_by_default_and_configuration_overrides_them()
    {
        var options = new AiProvidersOptions();
        var registry = new AiProviderRegistry();   // the real catalog; no database, so settings come from configuration alone
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var store = new AiProviderSettingsStore(Microsoft.Extensions.Options.Options.Create(options), scopes, registry, new ProviderHealthMonitor(), new AiUsageLogger());
        var s = await store.GetAsync();
        Assert.Equal((30, 1000, 200_000, "built-in"), (s["groq"].RequestsPerMinute, s["groq"].DailyRequestLimit, s["groq"].DailyTokenLimit, s["groq"].LimitSource));
        Assert.Equal(2, s["ovh-anonymous"].RequestsPerMinute); Assert.Equal(50, s["openrouter-free"].DailyRequestLimit);
        Assert.Null(s["gemini-free"].DailyRequestLimit); Assert.Null(s["gemini-free"].LimitSource);          // unpublished stays unknown

        options.Providers["groq"] = new ProviderSettingsOptions { DailyRequestLimit = 5 }; store.Invalidate();
        var changed = (await store.GetAsync())["groq"];
        Assert.Equal((5, "configured"), (changed.DailyRequestLimit, changed.LimitSource));
    }

    [Fact]
    public async Task The_per_minute_limit_sends_the_next_request_elsewhere_until_the_minute_has_passed()
    {
        var a = new FakeLlm("a"); var b = new FakeLlm("b");
        var rig = RouterRig.Create(o => o.Providers["a"].RequestsPerMinute = 2, new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        for (var i = 0; i < 3; i++) await rig.Router.RouteAsync(Fresh("q" + i));
        Assert.Equal((2, 1), (a.Calls, b.Calls));
        rig.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal("a", (await rig.Router.RouteAsync(Fresh("later"))).ProviderId);
    }

    [Fact]
    public async Task Failed_calls_use_up_the_daily_allowance_too()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.MalformedOutput); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1, DailyRequests: 1), new Spec("b", b, Priority: 2));
        await rig.Router.RouteAsync(Public); await rig.Router.RouteAsync(Fresh("second"));
        Assert.Equal((1, 2), (a.Calls, b.Calls));
    }

    [Fact]
    public void A_reported_token_window_of_zero_expires_but_zero_requests_lasts_the_day()
    {
        var time = new TestTime(); var q = new QuotaTracker(time);
        q.RecordSuccess("p", "m", new LlmUsage(1, 1, false), new LlmQuotaReport(10, 0, null));
        q.RecordSuccess("r", "m", new LlmUsage(1, 1, false), new LlmQuotaReport(0, 10, null));
        Assert.True(q.IsLimited("p", "m", null, null));
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(q.IsLimited("p", "m", null, null)); Assert.True(q.IsLimited("r", "m", null, null));
    }

    [Fact]
    public void Usage_restored_after_a_restart_counts_against_the_limits()
    {
        var q = new QuotaTracker(new TestTime());
        q.Seed("p", "m", attempts: 3, successes: 2, inputTokens: 500, outputTokens: 100);
        Assert.True(q.IsLimited("p", "m", 3, null)); Assert.True(q.IsLimited("p", "m", null, 600));
        Assert.Equal(2, q.Snapshot("p", "m", null, null).RequestsToday);
    }

    // ---- failures over HTTP (stubbed) -------------------------------------------------------------------------------
    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, LlmFailureKind.RateLimited)]
    [InlineData(HttpStatusCode.Unauthorized, LlmFailureKind.AuthFailed)]
    [InlineData(HttpStatusCode.PaymentRequired, LlmFailureKind.AuthFailed)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, LlmFailureKind.RequestTooLarge)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LlmFailureKind.Unavailable)]
    [InlineData(HttpStatusCode.Redirect, LlmFailureKind.InvalidRequest)]
    public async Task Http_statuses_map_to_failure_kinds(HttpStatusCode status, LlmFailureKind expected)
    {
        var h = new AiStubHandler { OnSend = (_, _) => Task.FromResult(new HttpResponseMessage(status)) };
        var c = new OpenAiCompatibleClient("ovh-anonymous", new HttpClient(h), "https://x.example.test/v1", null);
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Request("m"), default));
        Assert.Equal(expected, ex.Kind);
    }

    [Fact]
    public async Task A_request_too_large_for_one_provider_moves_to_the_next_and_does_not_count_against_its_health()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.RequestTooLarge, status: 413); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("b", r.ProviderId); Assert.Equal("request_too_large", r.Attempts[0].Outcome);
        Assert.Equal(0, rig.Health.Snapshot("a").ConsecutiveFailures);
    }

    private static LlmRequest Request(string model) => new(model, new[] { new LlmMessage("user", "x") }, 50, true, TimeSpan.FromSeconds(5));

    // ---- local OpenAI-compatible servers ----------------------------------------------------------------------------
    [Fact]
    public async Task A_local_server_lists_its_models_is_called_without_credentials_and_refuses_cloud_models()
    {
        var h = new AiStubHandler
        {
            OnSend = (req, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, req.Method == HttpMethod.Get ? "{\"data\":[{\"id\":\"local-model\"}]}" : Good)),
        };
        var c = new LocalOpenAiClient("lmstudio-local", new HttpClient(h), "http://127.0.0.1:1234/v1");
        Assert.Equal(new[] { "local-model" }, await c.InstalledModelsAsync(default));
        Assert.Equal("{\"ok\":true}", (await c.CompleteAsync(Request("local-model"), default)).Text);
        Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", h.Last!.RequestUri!.ToString());
        Assert.Null(h.Last.Headers.Authorization);

        var calls = h.Calls;
        await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Request("x:cloud"), default));
        Assert.Equal(calls, h.Calls);                                                                // refused before anything is sent
        Assert.Throws<ArgumentException>(() => new LocalOpenAiClient("lmstudio-local", new HttpClient(h), "http://192.168.1.2:1234/v1"));
    }

    // ---- connection test --------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_connection_test_sends_one_fixed_prompt_and_records_it()
    {
        var a = new FakeLlm("a");
        var rig = RouterRig.Create(new Spec("a", a));
        var r = await rig.Router.ProbeAsync("a");
        Assert.True(r.Ok); Assert.Equal(1, a.Calls);
        Assert.Contains("\"ok\"", a.Requests[0].Messages[1].Content);
        var row = Assert.Single(rig.Drain().Usage);
        Assert.Equal(("AdminTest", "PublicCatalog", "success"), (row.Capability, row.DataClass, row.Outcome));
    }

    [Fact]
    public async Task A_connection_test_sends_nothing_when_the_provider_is_unknown_disabled_or_out_of_allowance()
    {
        var off = new FakeLlm("off"); var spent = new FakeLlm("spent");
        var rig = RouterRig.Create(new Spec("off", off, Enabled: false), new Spec("spent", spent, DailyRequests: 1));
        Assert.Equal("not_sent", (await rig.Router.ProbeAsync("nobody")).Outcome);
        Assert.Equal("not_sent", (await rig.Router.ProbeAsync("off")).Outcome);
        Assert.True((await rig.Router.ProbeAsync("spent")).Ok);
        Assert.Equal("not_sent", (await rig.Router.ProbeAsync("spent")).Outcome);
        Assert.Equal((0, 1), (off.Calls, spent.Calls));
    }

    [Fact]
    public async Task A_failed_connection_test_applies_the_same_consequences_as_a_real_failure()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.AuthFailed, status: 401);
        var rig = RouterRig.Create(new Spec("a", a));
        var r = await rig.Router.ProbeAsync("a");
        Assert.False(r.Ok); Assert.Equal("auth_failed", r.Outcome); Assert.True(rig.Health.Snapshot("a").AuthDisabled);
        Assert.False((await rig.Router.RouteAsync(Public)).Handled);
        Assert.Equal(1, a.Calls);
    }

    // ---- demo fallback ----------------------------------------------------------------------------------------------
    private static MovieTV.Web.Models.AI.ComparisonRequest PublicCompare() => new(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") });

    [Fact]
    public async Task With_the_demo_fallback_switched_off_no_provider_means_a_clear_controlled_error()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.Unavailable);
        var rig = RouterRig.Create(o => o.DemoFallbackEnabled = false, new Spec("a", a));
        var ex = await Assert.ThrowsAsync<AiProviderUnavailableException>(() => new RoutedAIProvider(rig.Router).CompareAsync(PublicCompare()));
        Assert.Contains("No AI provider is available", ex.Message);
        Assert.DoesNotContain(rig.Drain().Usage, u => u.Gateway == "mock");
    }

    [Fact]
    public async Task By_default_the_labelled_demo_AI_still_answers_when_no_provider_can()
    {
        var rig = RouterRig.Create();
        await new RoutedAIProvider(rig.Router).CompareAsync(PublicCompare());
        Assert.Contains(rig.Drain().Usage, u => u.Gateway == "mock" && u.Outcome == "mock_fallback");
    }
}
