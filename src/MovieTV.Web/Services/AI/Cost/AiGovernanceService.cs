using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI.Cost;

public sealed record ProviderRow(
    string Id, string Name, string Class, string Pool, string FreeBasis, bool Integrated, bool KeyConfigured, bool Enabled, int Priority,
    IReadOnlyList<string> Models, string Health, string Circuit, DateTimeOffset? LastSuccess, string? LastError,
    string PublicEligibility, string PublicReason, string MemberEligibility, string MemberReason, string? BlockedReason,
    string? CapacityGroup, bool Aggregator, string QuotaState, QuotaSnapshot? Quota, int? DailyRequestLimit, int? DailyTokenLimit,
    string DocsUrl, string VerifiedOn, string? Notes, bool OverriddenByAdmin, bool CanEnable,
    long Attempts, long Successes, long Failures, long InputTokens, long OutputTokens,
    bool KeyRequired, IReadOnlyList<string> FreeModels, int? RequestsPerMinute, string? LimitSource, long RateLimited, long FallbackAnswers,
    DateTimeOffset? LastFailure, string CostStatus);

public sealed record UsageRow(string Gateway, string Model, long Attempts, long Successes, long Failures, long Cached, long InputTokens, long OutputTokens,
    long EstimatedAttempts, double? ReferenceCostUsd, string? PriceSource, double BilledUsd, long BilledAttempts, double AvgLatencyMs, string CostStatus);

public sealed record UsageReport(int WindowDays, object Totals, IReadOnlyList<UsageRow> ByProvider, IReadOnlyList<object> ByCapability, IReadOnlyList<object> Outcomes,
    IReadOnlyList<object> Fallbacks, CacheStats Cache);

/// <summary>
/// Read-side of the admin "AI Cost Optimization" dashboard. Three kinds of figures are kept apart on purpose:
/// <b>measured usage</b> (attempts and tokens, provider-reported or flagged as estimated), <b>reference cost</b> (tokens times an official LIST
/// price, not money the application incurred) and <b>billed cost</b> (only what a provider itself reported). Nothing here contains a prompt,
/// a response, a user id or a key.
/// </summary>
public sealed class AiGovernanceService
{
    private readonly AiDbContext _db;
    private readonly AiProviderRegistry _registry;
    private readonly AiProviderSettingsStore _settings;
    private readonly QuotaTracker _quota;
    private readonly ProviderHealthMonitor _health;
    private readonly PublicCatalogCache _cache;
    private readonly AiUsageLogger _log;
    private readonly AiProvidersOptions _options;
    private readonly AiRouter? _router;

    public AiGovernanceService(AiDbContext db, AiProviderRegistry registry, AiProviderSettingsStore settings, QuotaTracker quota,
        ProviderHealthMonitor health, PublicCatalogCache cache, AiUsageLogger log, IOptions<AiProvidersOptions> options, AiRouter? router = null)
    {
        _db = db; _registry = registry; _settings = settings; _quota = quota; _health = health; _cache = cache; _log = log; _options = options.Value; _router = router;
    }

    public async Task<IReadOnlyList<ProviderRow>> ProvidersAsync(CancellationToken ct)
    {
        await _log.FlushAsync(TimeSpan.FromSeconds(2), ct);
        var settings = await _settings.GetAsync(ct);
        var inUse = _router is null ? null : await _router.LocalModelsAsync(settings, ct);   // models the router will actually use (detected on the local server)
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var since = DateTime.UtcNow.AddDays(-7);
        var perGateway = (await _db.AiUsageRecords.AsNoTracking().Where(r => r.CreatedUtc >= since)
            .Select(r => new { r.Gateway, r.Outcome, r.InputTokens, r.OutputTokens, r.Attempt, r.BilledUsd }).ToListAsync(ct))
            .GroupBy(r => r.Gateway).ToDictionary(g => g.Key, g => g.ToList());

        // The health monitor forgets on restart; the stored rows do not.
        var lastOk = (await _db.AiUsageRecords.AsNoTracking().Where(r => r.Outcome == "success").GroupBy(r => r.Gateway)
            .Select(g => new { g.Key, At = g.Max(r => r.CreatedUtc) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => new DateTimeOffset(DateTime.SpecifyKind(x.At, DateTimeKind.Utc)));

        var lastBad = (await _db.AiUsageRecords.AsNoTracking().Where(r => r.Gateway != "mock" && r.Outcome != "success" && r.Outcome != "cached").GroupBy(r => r.Gateway)
            .Select(g => new { g.Key, At = g.Max(r => r.CreatedUtc) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => new DateTimeOffset(DateTime.SpecifyKind(x.At, DateTimeKind.Utc)));

        var rows = new List<ProviderRow>();
        foreach (var d in _registry.Descriptors)
        {
            var s = settings[d.Id];
            var shown = inUse is not null && inUse.TryGetValue(d.Id, out var detected) ? detected : s.Models;
            var model = shown.FirstOrDefault() ?? "-";
            var pub = ProviderEligibility.Evaluate(d, AiDataClass.PublicCatalog, today, _options.PrivacyEvidenceMaxAgeDays);
            var mem = ProviderEligibility.Evaluate(d, AiDataClass.MemberDerived, today, _options.PrivacyEvidenceMaxAgeDays);
            var h = _health.Snapshot(d.Id);
            var integrated = _registry.IsConnected(d.Id);
            QuotaSnapshot? q = integrated ? _quota.Snapshot(d.Id, model, s.DailyRequestLimit, s.DailyTokenLimit) : null;
            DateTimeOffset? succeeded = h.LastSuccess ?? (lastOk.TryGetValue(d.Id, out var at) ? at : null);
            DateTimeOffset? failed = h.LastFailure ?? (lastBad.TryGetValue(d.Id, out var badAt) ? badAt : null);
            perGateway.TryGetValue(d.Id, out var u);
            u ??= new();
            rows.Add(new ProviderRow(d.Id, d.DisplayName, d.Class.ToString(), d.Pool.ToString(), d.FreeBasis, integrated, s.HasKey, s.Enabled, s.Priority, shown,
                integrated ? h.Status : "not_integrated", h.Circuit.ToString(), succeeded, h.LastError,
                pub.Eligible ? "eligible" : "not eligible", pub.Message, mem.Eligible ? "eligible" : "not eligible", mem.Message, d.BlockedReason,
                d.CapacityGroup, d.Aggregator, q?.State ?? "unknown", q, s.DailyRequestLimit, s.DailyTokenLimit, d.DocsUrl, d.VerifiedOn.ToString("yyyy-MM-dd"), d.Notes,
                s.OverriddenByAdmin, d.BlockedReason is null && d.Pool != AiPool.None && (d.ApprovedPublic || d.ApprovedMemberDerived),
                u.Count, u.Count(x => x.Outcome is "success" or "cached"), u.Count(x => x.Outcome is not ("success" or "cached")),
                u.Sum(x => (long)x.InputTokens), u.Sum(x => (long)x.OutputTokens),
                !d.Keyless && !d.Privacy.IsLocal, d.FreeModels ?? Array.Empty<string>(), s.RequestsPerMinute, s.LimitSource,
                u.Count(x => x.Outcome == "rate_limited"), u.Count(x => x.Outcome == "success" && x.Attempt > 1), failed,
                CostStatus(d.Id, u.Count(x => x.Outcome == "success"), u.Count(x => x.BilledUsd != null), u.Sum(x => x.BilledUsd ?? 0))));
        }
        return rows;
    }

    public async Task<UsageReport> UsageAsync(int days, CancellationToken ct)
    {
        days = Math.Clamp(days, 1, Math.Max(1, _options.UsageRetentionDays));
        await _log.FlushAsync(TimeSpan.FromSeconds(2), ct);
        var since = DateTime.UtcNow.AddDays(-days);
        var rows = await _db.AiUsageRecords.AsNoTracking().Where(r => r.CreatedUtc >= since).OrderByDescending(r => r.Id).Take(200_000)
            .Select(r => new { r.RequestId, r.Attempt, r.CreatedUtc, r.Gateway, r.Model, r.Capability, r.DataClass, r.Outcome, r.InputTokens, r.OutputTokens,
                r.TokensEstimated, r.ServedFromCache, r.BilledUsd, r.LatencyMs, r.FallbackReason, r.SelectionReason, r.ErrorCode }).ToListAsync(ct);

        var overrides = (await _db.AiModelPrices.AsNoTracking().ToListAsync(ct))
            .Select(p => new ReferencePrice(p.ProviderId, p.Model, p.InputUsdPer1M, p.OutputUsdPer1M, DateOnly.FromDateTime(p.EffectiveFromUtc), p.SourceUrl, DateOnly.FromDateTime(p.VerifiedUtc))).ToList();

        var byProvider = new List<UsageRow>();
        foreach (var g in rows.Where(r => r.Gateway != "mock").GroupBy(r => (r.Gateway, r.Model)))
        {
            double? reference = null; string? source = null;
            foreach (var day in g.GroupBy(r => DateOnly.FromDateTime(r.CreatedUtc)))
            {
                var price = ReferencePriceBook.Find(g.Key.Gateway, g.Key.Model, day.Key, overrides);
                if (price is null) { reference = null; source = null; break; }
                reference = (reference ?? 0) + ReferencePriceBook.Cost(price, day.Sum(r => (long)r.InputTokens), day.Sum(r => (long)r.OutputTokens));
                source = price.SourceUrl;
            }
            byProvider.Add(new UsageRow(g.Key.Gateway, g.Key.Model, g.Count(), g.Count(r => r.Outcome is "success" or "cached"), g.Count(r => r.Outcome is not ("success" or "cached")),
                g.Count(r => r.ServedFromCache), g.Sum(r => (long)r.InputTokens), g.Sum(r => (long)r.OutputTokens), g.Count(r => r.TokensEstimated && r.Outcome == "success"),
                reference, source, g.Sum(r => r.BilledUsd ?? 0), g.Count(r => r.BilledUsd != null), g.Where(r => r.Outcome == "success").Select(r => (double)r.LatencyMs).DefaultIfEmpty(0).Average(),
                CostStatus(g.Key.Gateway, g.Count(r => r.Outcome == "success"), g.Count(r => r.BilledUsd != null), g.Sum(r => r.BilledUsd ?? 0))));
        }
        byProvider = byProvider.OrderByDescending(r => r.Attempts).ToList();

        var requests = rows.Select(r => r.RequestId).Distinct().Count();
        var mockAnswers = rows.Count(r => r.Outcome == "mock_fallback");
        var totals = new
        {
            requests, attempts = rows.Count(r => r.Gateway != "mock"), successes = rows.Count(r => r.Outcome == "success"), cached = rows.Count(r => r.ServedFromCache),
            failures = rows.Count(r => r.Gateway != "mock" && r.Outcome is not ("success" or "cached")), mockAnswers,
            inputTokens = rows.Sum(r => (long)r.InputTokens), outputTokens = rows.Sum(r => (long)r.OutputTokens),
            estimatedTokenAttempts = rows.Count(r => r.TokensEstimated && r.Outcome == "success"),
            referenceCostUsd = byProvider.Where(p => p.ReferenceCostUsd.HasValue).Sum(p => p.ReferenceCostUsd!.Value),
            unpricedAttempts = byProvider.Where(p => !p.ReferenceCostUsd.HasValue).Sum(p => p.Attempts),
            billedCostUsd = byProvider.Sum(p => p.BilledUsd), billedReportedAttempts = byProvider.Sum(p => p.BilledAttempts),
            freeAttempts = byProvider.Where(p => p.CostStatus == CostFree).Sum(p => p.Attempts),
            paidAttempts = byProvider.Where(p => p.CostStatus == CostPaid).Sum(p => p.Attempts),
            unknownCostAttempts = byProvider.Where(p => p.CostStatus == CostUnknown).Sum(p => p.Attempts),
            rateLimited = rows.Count(r => r.Outcome == "rate_limited"), fallbackAnswers = rows.Count(r => r.Outcome == "success" && r.Attempt > 1),
        };

        var byCapability = rows.GroupBy(r => (r.Capability, r.DataClass)).OrderByDescending(g => g.Count()).Select(g => (object)new
        {
            capability = g.Key.Capability, dataClass = g.Key.DataClass, attempts = g.Count(), mock = g.Count(r => r.Outcome == "mock_fallback"),
            tokens = g.Sum(r => (long)r.InputTokens + r.OutputTokens),
        }).ToList();

        var outcomes = rows.GroupBy(r => r.Outcome).OrderByDescending(g => g.Count()).Select(g => (object)new { outcome = g.Key, count = g.Count() }).ToList();

        var fallbacks = rows.Where(r => r.FallbackReason != null || r.Outcome == "mock_fallback" || r.Attempt > 1).OrderByDescending(r => r.CreatedUtc).Take(25)
            .Select(r => (object)new { at = r.CreatedUtc, gateway = r.Gateway, model = r.Model, attempt = r.Attempt, outcome = r.Outcome, reason = r.FallbackReason, capability = r.Capability, dataClass = r.DataClass }).ToList();

        return new UsageReport(days, totals, byProvider, byCapability, outcomes, fallbacks, _cache.Stats());
    }

    public const string CostFree = "free", CostPaid = "paid", CostUnknown = "unknown";

    /// <summary>
    /// "paid" when the provider reported a charge; "free" when no charge is possible (local, or anonymous access without an account) or
    /// every successful call reported $0; otherwise "unknown": a free tier is expected, but this site cannot see the account's billing.
    /// </summary>
    private string CostStatus(string providerId, int successes, int reported, double billedUsd)
    {
        if (billedUsd > 0) return CostPaid;
        if (_registry.TryGetDescriptor(providerId, out var d) && (d.Keyless || d.Privacy.IsLocal)) return CostFree;
        return successes > 0 && reported >= successes ? CostFree : CostUnknown;
    }

    public async Task<IReadOnlyList<object>> EventsAsync(int take, CancellationToken ct)
    {
        await _log.FlushAsync(TimeSpan.FromSeconds(2), ct);
        take = Math.Clamp(take, 1, 200);
        return (await _db.AiProviderEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(take).ToListAsync(ct))
            .Select(e => (object)new { at = e.CreatedUtc, kind = e.Kind, provider = e.ProviderId, model = e.Model, detail = e.Detail, byAdmin = e.ActorUserId != null }).ToList();
    }

    public IReadOnlyList<object> Prices() => ReferencePriceBook.Defaults.Select(p => (object)new
    {
        provider = p.ProviderId, model = p.Model, inputUsdPer1M = p.InputUsdPer1M, outputUsdPer1M = p.OutputUsdPer1M,
        effectiveFrom = p.EffectiveFrom.ToString("yyyy-MM-dd"), source = p.SourceUrl, verified = p.VerifiedOn.ToString("yyyy-MM-dd"),
    }).ToList();

    public object Settings() => new
    {
        freeOnly = true, demoFallbackEnabled = _options.DemoFallbackEnabled ?? true, usageRetentionDays = _options.UsageRetentionDays, privacyEvidenceMaxAgeDays = _options.PrivacyEvidenceMaxAgeDays,
        cache = _cache.Stats(), tokenCaps = _options.OutputTokenCaps, circuit = new { _options.Circuit.FailureThreshold, _options.Circuit.OpenSeconds },
    };
}
