using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

// Shared helpers for the multi-provider router tests. Every provider here is a FAKE: nothing calls the network, a real provider or a
// real database, and no real member data exists. A fake "cloud" provider is described exactly like a real one, so the real rules apply.

internal sealed class TestTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class FakeLlm : ILlmClient, IInstalledModelSource
{
    /// <summary>What this fake server reports as installed; null means it cannot be asked (the default, so existing tests are unaffected).</summary>
    public IReadOnlyList<string>? Installed { get; set; }
    public Task<IReadOnlyList<string>?> InstalledModelsAsync(CancellationToken ct) => Task.FromResult(Installed);

    public FakeLlm(string id, int maxPromptChars = 60_000) { ProviderId = id; MaxPromptChars = maxPromptChars; }

    public string ProviderId { get; }
    public int MaxPromptChars { get; }
    public int Calls;
    public readonly List<LlmRequest> Requests = new();
    public Func<LlmRequest, CancellationToken, Task<LlmCompletion>> Handler { get; set; } = (r, _) => Task.FromResult(Reply("{\"ok\":true}")(r));

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        lock (Requests) { Calls++; Requests.Add(request); }
        return Handler(request, ct);
    }

    public static Func<LlmRequest, LlmCompletion> Reply(string text, int inTok = 10, int outTok = 5, LlmQuotaReport? quota = null, string? upstream = null, double? billed = null) =>
        r => new LlmCompletion(text, new LlmUsage(inTok, outTok, false), r.Model, upstream, quota, billed);

    public FakeLlm Returns(string text, int inTok = 10, int outTok = 5, LlmQuotaReport? quota = null, string? upstream = null, double? billed = null)
    {
        var f = Reply(text, inTok, outTok, quota, upstream, billed);
        Handler = (r, _) => Task.FromResult(f(r));
        return this;
    }

    public FakeLlm Throws(LlmFailureKind kind, TimeSpan? retryAfter = null, int? status = null)
    {
        Handler = (_, _) => throw new LlmFailureException(kind, "fake " + kind, status, retryAfter);
        return this;
    }
}

internal sealed record Spec(string Id, FakeLlm Client, AiPool Pool = AiPool.Primary, bool Public = true, bool Member = false, int Priority = 100,
    string[]? Models = null, string? Group = null, bool Aggregator = false, bool Enabled = true, int? DailyRequests = null);

internal sealed class RouterRig
{
    public required AiRouter Router { get; init; }
    public required AiProviderRegistry Registry { get; init; }
    public required QuotaTracker Quota { get; init; }
    public required ProviderHealthMonitor Health { get; init; }
    public required PublicCatalogCache Cache { get; init; }
    public required AiUsageLogger Log { get; init; }
    public required TestTime Time { get; init; }
    public required AiProvidersOptions Options { get; init; }
    public required AiProviderSettingsStore Settings { get; init; }

    public static readonly DateOnly Today = new(2026, 11, 28);

    public static RouterRig Create(Action<AiProvidersOptions>? tweak, params Spec[] specs)
    {
        var time = new TestTime();
        var options = new AiProvidersOptions();
        var descriptors = new List<ProviderDescriptor>();
        foreach (var s in specs)
        {
            var cls = s.Pool == AiPool.Local ? ProviderClass.LocalInference : s.Pool == AiPool.Experimental ? ProviderClass.ExperimentalDev : ProviderClass.PrimaryFree;
            var privacy = s.Pool == AiPool.Local
                ? new ProviderPrivacyPolicy(TrainingUse.No, RetentionKind.None, null, true, true, true, HumanAccess.None, "https://docs.example/local", Today, IsLocal: true)
                : s.Member ? new ProviderPrivacyPolicy(TrainingUse.No, RetentionKind.None, null, true, true, true, HumanAccess.None, "https://docs.example/privacy", Today)
                : ProviderPrivacyPolicy.Unknown;
            descriptors.Add(new ProviderDescriptor(s.Id, s.Id, cls, s.Pool, "test", s.Public, s.Member, privacy, "https://docs.example", Today, CapacityGroup: s.Group, Aggregator: s.Aggregator, HasAdapter: true));
            options.Providers[s.Id] = new ProviderSettingsOptions { Enabled = s.Enabled, Priority = s.Priority, Models = (s.Models ?? new[] { "m1" }).ToList(), DailyRequestLimit = s.DailyRequests };
        }
        tweak?.Invoke(options);

        var registry = new AiProviderRegistry(descriptors);
        foreach (var s in specs) registry.Connect(s.Client);
        var quota = new QuotaTracker(time);
        var health = new ProviderHealthMonitor(options.Circuit, time);
        var cache = new PublicCatalogCache(options.Cache, time);
        var log = new AiUsageLogger();
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();   // no database: settings come from configuration
        var settings = new AiProviderSettingsStore(Microsoft.Extensions.Options.Options.Create(options), scopes, registry, health, log);
        var router = new AiRouter(registry, settings, quota, health, cache, log, Microsoft.Extensions.Options.Options.Create(options), time);
        return new RouterRig { Router = router, Registry = registry, Quota = quota, Health = health, Cache = cache, Log = log, Time = time, Options = options, Settings = settings };
    }

    public static RouterRig Create(params Spec[] specs) => Create(null, specs);

    public static RouteRequest Request(AiDataClass dataClass, AiCapability cap = AiCapability.MoodDiscover, string user = "hello") =>
        new(cap, dataClass, _ => new[] { new LlmMessage("system", "s"), new LlmMessage("user", user) }, text => text.StartsWith('{'));

    /// <summary>Everything the router has queued for the database so far.</summary>
    public (List<AiUsageRecord> Usage, List<AiProviderEvent> Events) Drain()
    {
        var usage = new List<AiUsageRecord>(); var events = new List<AiProviderEvent>();
        while (Log.Reader.TryRead(out var item))
        {
            if (item is AiUsageRecord u) usage.Add(u); else if (item is AiProviderEvent e) events.Add(e);
        }
        return (usage, events);
    }
}
