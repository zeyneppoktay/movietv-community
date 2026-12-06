using MovieTV.Web.Options;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The required order, checked with the REAL provider catalog and simulated clients: Groq, then the other free cloud providers, then Ollama,
/// then the demo AI; member data to Ollama only. Nothing here uses the network.
/// </summary>
public class AiPriorityTests
{
    private static readonly string[] Clouds = { "groq", "gemini-free", "cloudflare", "openrouter-free", "ovh-anonymous" };

    private sealed record World(AiRouter Router, Dictionary<string, FakeLlm> Fakes, List<string> Called, AiUsageLogger Log, ProviderHealthMonitor Health, AiProviderRegistry Registry);

    private static World Create(Action<AiProvidersOptions>? tweak = null, params string[] failing)
    {
        var time = new TestTime();
        var options = new AiProvidersOptions();
        var registry = new AiProviderRegistry();                       // the reviewed catalog itself
        var called = new List<string>();
        var fakes = new Dictionary<string, FakeLlm>();
        foreach (var id in Clouds.Append("ollama-local"))
        {
            var fake = new FakeLlm(id);
            fake.Handler = (r, _) =>
            {
                lock (called) called.Add(id);
                if (failing.Contains(id)) throw new LlmFailureException(LlmFailureKind.Unavailable, "fake", 503);
                return Task.FromResult(FakeLlm.Reply("{\"ok\":true}")(r));
            };
            fakes[id] = fake; registry.Connect(fake);
            Assert.True(registry.TryGetDescriptor(id, out var d));
            var model = d.FreeModels?[0] ?? (id == "openrouter-free" ? "vendor/model:free" : "m1");
            options.Providers[id] = new ProviderSettingsOptions { Enabled = true, Priority = 100, Models = new List<string> { model } };
        }
        tweak?.Invoke(options);
        var quota = new QuotaTracker(time);
        var health = new ProviderHealthMonitor(options.Circuit, time);
        var log = new AiUsageLogger();
        var scopes = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        var factory = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(scopes);
        var settings = new AiProviderSettingsStore(Microsoft.Extensions.Options.Options.Create(options), factory, registry, health, log);
        var router = new AiRouter(registry, settings, quota, health, new PublicCatalogCache(options.Cache, time), log, Microsoft.Extensions.Options.Options.Create(options), time);
        return new World(router, fakes, called, log, health, registry);
    }

    private static RouteRequest Public(string text = "p") => RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, text);
    private static RouteRequest Member(string text = "m") => RouterRig.Request(AiDataClass.MemberDerived, AiCapability.Chat, text);

    [Fact]
    public async Task Groq_is_first_at_equal_priority_and_even_when_another_provider_has_a_better_number()
    {
        var equal = Create();
        Assert.Equal("groq", (await equal.Router.RouteAsync(Public())).ProviderId);
        var outranked = Create(o => { o.Providers["groq"].Priority = 900; o.Providers["cloudflare"].Priority = 1; });
        Assert.Equal("groq", (await outranked.Router.RouteAsync(Public())).ProviderId);
        Assert.Equal(new[] { "groq" }, outranked.Called);
        var plan = await outranked.Router.PlanAsync(AiDataClass.PublicCatalog);
        Assert.Equal("groq", plan.Steps[0].ProviderId); Assert.Equal("next", plan.Steps[0].State);
    }

    [Fact]
    public async Task The_other_free_cloud_providers_follow_their_configured_order_then_Ollama()
    {
        var w = Create(o =>
        {
            o.Providers["ovh-anonymous"].Priority = 10; o.Providers["openrouter-free"].Priority = 20;
            o.Providers["gemini-free"].Priority = 30; o.Providers["cloudflare"].Priority = 40;
        }, Clouds);
        var r = await w.Router.RouteAsync(Public());
        Assert.Equal(new[] { "groq", "ovh-anonymous", "openrouter-free", "gemini-free", "cloudflare", "ollama-local" }, w.Called);   // five failures, no cutoff
        Assert.Equal("ollama-local", r.ProviderId);
    }

    [Fact]
    public async Task A_provider_that_cannot_be_used_is_skipped_with_a_recorded_reason()
    {
        var w = Create(o => o.Providers["gemini-free"].Enabled = false, "groq");
        w.Health.BlockPaidUsage("cloudflare");
        var r = await w.Router.RouteAsync(Public());
        Assert.True(r.Handled);
        Assert.Contains(r.Skipped, s => s.ProviderId == "gemini-free" && s.Reason == "disabled");
        Assert.Contains(r.Skipped, s => s.ProviderId == "cloudflare" && s.Reason.Contains("charge"));
        Assert.DoesNotContain("cloudflare", w.Called);
        var events = new List<MovieTV.Web.Data.Entities.AiProviderEvent>();
        while (w.Log.Reader.TryRead(out var item)) if (item is MovieTV.Web.Data.Entities.AiProviderEvent e) events.Add(e);
        Assert.Contains(events, e => e.Kind == "provider_skipped" && e.ProviderId == "cloudflare");
    }

    [Fact]
    public async Task An_unexpected_error_in_one_adapter_does_not_end_the_rotation()
    {
        var w = Create(o => o.Providers["gemini-free"].Priority = 1);
        w.Fakes["groq"].Handler = (_, _) => throw new InvalidOperationException("broken adapter");
        Assert.Equal("gemini-free", (await w.Router.RouteAsync(Public())).ProviderId);
    }

    [Fact]
    public async Task The_demo_AI_is_the_last_step_for_a_public_request_only_after_everyone_failed()
    {
        var w = Create(null, Clouds.Append("ollama-local").ToArray());
        var answer = await new RoutedAIProvider(w.Router).CompareAsync(new MovieTV.Web.Models.AI.ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }));
        Assert.True(answer.Provider.IsMock);
        Assert.Equal(6, w.Called.Count); Assert.Equal("groq", w.Called[0]); Assert.Equal("ollama-local", w.Called[^1]);
    }

    [Fact]
    public async Task Member_data_goes_to_Ollama_and_nowhere_else_whether_it_works_or_not()
    {
        var up = Create();
        Assert.Equal("ollama-local", (await up.Router.RouteAsync(Member())).ProviderId);
        Assert.Equal(new[] { "ollama-local" }, up.Called);

        var down = Create(null, "ollama-local");
        await Assert.ThrowsAsync<MovieTV.Web.Services.AI.AiProviderUnavailableException>(() => new RoutedAIProvider(down.Router).InterpretMoodAsync("something private"));
        Assert.Equal(new[] { "ollama-local" }, down.Called);

        var off = Create(o => o.Providers["ollama-local"].Enabled = false);
        Assert.False((await off.Router.RouteAsync(Member())).Handled);
        Assert.Empty(off.Called);
        Assert.False((await off.Router.PlanAsync(AiDataClass.MemberDerived)).DemoFallbackEnabled);
    }

    [Fact]
    public async Task A_local_answer_is_not_cached_over_a_cloud_provider_that_may_recover()
    {
        var w = Create(null, Clouds);
        Assert.Equal("ollama-local", (await w.Router.RouteAsync(Public("same"))).ProviderId);
        w.Fakes["groq"].Returns("{\"ok\":true}"); w.Health.Reset("groq");
        var again = await w.Router.RouteAsync(Public("same"));
        Assert.False(again.FromCache); Assert.Equal("groq", again.ProviderId);
    }

    [Fact]
    public async Task Paid_and_trial_providers_are_never_selected_and_neither_is_a_model_off_the_free_list()
    {
        var w = Create(o => o.Providers["groq"].Models = new List<string> { "a-paid-model" });
        var paid = ProviderCatalog.All.Where(d => d.Class is ProviderClass.PaidOnly or ProviderClass.TrialOnly).ToList();
        Assert.NotEmpty(paid);
        Assert.All(paid, d => Assert.Equal(AiPool.None, d.Pool));
        var plan = await w.Router.PlanAsync(AiDataClass.PublicCatalog);
        Assert.DoesNotContain(plan.Steps, s => paid.Any(d => d.Id == s.ProviderId));
        Assert.Equal("skipped", plan.Steps.Single(s => s.ProviderId == "groq").State);
        await w.Router.RouteAsync(Public());
        Assert.DoesNotContain("groq", w.Called);
    }
}
