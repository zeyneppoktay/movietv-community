using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI.Routing;

public sealed record EffectiveProviderSettings(
    string Id, bool Enabled, int Priority, IReadOnlyList<string> Models, int TimeoutSeconds, int? DailyRequestLimit, int? DailyTokenLimit,
    bool HasKey, string? BaseUrl, bool JsonMode, bool OverriddenByAdmin)
{
    public int? RequestsPerMinute { get; init; }
    public int? MonthlyRequestLimit { get; init; }
    public int? MonthlyTokenLimit { get; init; }
    /// <summary>"configured", "built-in" (a documented limit or a local safety cap) or null when no limit is known.</summary>
    public string? LimitSource { get; init; }
}

/// <summary>Limits applied when configuration names none. Documented free-tier figures, except Cloudflare's daily token figure, which is a
/// local safety cap chosen to stay inside the free Neuron allocation. Null means unknown; it is never guessed.</summary>
public sealed record ProviderLimits(int? RequestsPerMinute = null, int? RequestsPerDay = null, int? TokensPerDay = null);

/// <summary>Default endpoints and models for the providers that have an adapter. A model list is never invented for OpenRouter: an admin must name an explicit ':free' id.</summary>
public static class ProviderDefaults
{
    public static string? BaseUrl(string id, string? accountId) => id switch
    {
        "gemini-free" => "https://generativelanguage.googleapis.com/v1beta/openai",
        "groq" => "https://api.groq.com/openai/v1",
        "cloudflare" => string.IsNullOrWhiteSpace(accountId) ? null : $"https://api.cloudflare.com/client/v4/accounts/{Uri.EscapeDataString(accountId)}/ai/v1",
        "openrouter-free" => "https://openrouter.ai/api/v1",
        "ollama-local" => "http://127.0.0.1:11434",
        "lmstudio-local" => "http://127.0.0.1:1234/v1",
        "llamacpp-local" => "http://127.0.0.1:9931/v1",
        "ovh-anonymous" => "https://oai.endpoints.kepler.ai.cloud.ovh.net/v1",
        _ => null,
    };

    public static IReadOnlyList<string> Models(string id) => id switch
    {
        "gemini-free" => new[] { "gemini-3.5-flash-lite" },
        "groq" => new[] { "openai/gpt-oss-20b" },
        "cloudflare" => new[] { "@cf/openai/gpt-oss-20b" },
        "ollama-local" => new[] { "granite3.3:2b" },
        "ovh-anonymous" => new[] { "Mistral-Small-3.2-24B-Instruct-2506" },
        _ => Array.Empty<string>(),
    };

    public static ProviderLimits Limits(string id) => id switch
    {
        "groq" => new(30, 1000, 200_000),
        "openrouter-free" => new(20, 50),
        "cloudflare" => new(300, null, 300_000),
        "ovh-anonymous" => new(2),
        _ => new(),
    };

    /// <summary>Largest prompt in characters. Groq's free plan allows 8K tokens a minute; local servers often run a small context.</summary>
    public static int MaxPromptChars(string id) => id switch { "groq" => 18_000, "lmstudio-local" or "llamacpp-local" => 9_000, _ => 60_000 };
}

/// <summary>
/// The settings the router actually uses: configuration plus administrator overrides (enabled, priority, model ids) stored in the
/// database. An administrator can switch a provider off or reorder it, but cannot enable a blocked or unapproved provider or change any
/// privacy eligibility. Every change is validated and recorded as an audit event with the acting user's id.
/// </summary>
public sealed class AiProviderSettingsStore
{
    private readonly AiProvidersOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly AiProviderRegistry _registry;
    private readonly ProviderHealthMonitor _health;
    private readonly AiUsageLogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Dictionary<string, EffectiveProviderSettings>? _cache;
    private DateTime _loadedUtc;

    public AiProviderSettingsStore(IOptions<AiProvidersOptions> options, IServiceScopeFactory scopes, AiProviderRegistry registry, ProviderHealthMonitor health, AiUsageLogger log)
    {
        _options = options.Value; _scopes = scopes; _registry = registry; _health = health; _log = log;
    }

    public async Task<IReadOnlyDictionary<string, EffectiveProviderSettings>> GetAsync(CancellationToken ct = default)
    {
        var cached = _cache;
        if (cached is not null && DateTime.UtcNow - _loadedUtc < TimeSpan.FromSeconds(30)) return cached;
        await _gate.WaitAsync(ct);
        try
        {
            Dictionary<string, AiProviderSetting> overrides;
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
                overrides = await db.AiProviderSettings.AsNoTracking().ToDictionaryAsync(s => s.ProviderId, StringComparer.OrdinalIgnoreCase, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                overrides = new(StringComparer.OrdinalIgnoreCase);   // a database problem must not take the router down: use the configured values
            }
            _cache = Build(overrides); _loadedUtc = DateTime.UtcNow;
            return _cache;
        }
        finally { _gate.Release(); }
    }

    private Dictionary<string, EffectiveProviderSettings> Build(Dictionary<string, AiProviderSetting> overrides)
    {
        var result = new Dictionary<string, EffectiveProviderSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in _registry.Descriptors)
        {
            _options.Providers.TryGetValue(d.Id, out var c);
            c ??= new ProviderSettingsOptions();
            overrides.TryGetValue(d.Id, out var o);
            var configured = c.Models.Count > 0 ? c.Models : ProviderDefaults.Models(d.Id).ToList();
            var models = o?.Models is { Length: > 0 } csv ? csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : configured;
            var keyOrLocal = c.HasKey || d.Privacy.IsLocal;
            var limits = ProviderDefaults.Limits(d.Id);
            var source = c.RequestsPerMinute.HasValue || c.DailyRequestLimit.HasValue || c.DailyTokenLimit.HasValue || c.MonthlyRequestLimit.HasValue || c.MonthlyTokenLimit.HasValue ? "configured"
                : limits != new ProviderLimits() ? "built-in" : null;
            result[d.Id] = new EffectiveProviderSettings(d.Id, o?.Enabled ?? c.Enabled, o?.Priority ?? c.Priority, models, c.TimeoutSeconds,
                c.DailyRequestLimit ?? limits.RequestsPerDay, c.DailyTokenLimit ?? limits.TokensPerDay, keyOrLocal,
                c.BaseUrl ?? ProviderDefaults.BaseUrl(d.Id, c.AccountId), c.JsonMode, o is not null)
            {
                RequestsPerMinute = c.RequestsPerMinute ?? limits.RequestsPerMinute, LimitSource = source,
                MonthlyRequestLimit = c.MonthlyRequestLimit, MonthlyTokenLimit = c.MonthlyTokenLimit,
            };
        }
        return result;
    }

    public void Invalidate() => _cache = null;

    /// <summary>Applies an administrator change. Returns an error message (shown to the administrator) or null on success.</summary>
    public async Task<string?> SetAsync(string providerId, bool? enabled, int? priority, IReadOnlyList<string>? models, string? actorUserId, CancellationToken ct = default)
    {
        if (!_registry.TryGetDescriptor(providerId, out var d)) return $"Unknown provider '{providerId}'.";
        var current = (await GetAsync(ct))[d.Id];

        if (enabled == true)
        {
            if (d.BlockedReason is not null) return $"{d.DisplayName} is blocked: {d.BlockedReason}";
            if (d.Pool == AiPool.None) return $"{d.DisplayName} is not in any provider pool and cannot be enabled.";
            if (!d.ApprovedPublic && !d.ApprovedMemberDerived) return $"{d.DisplayName} is not approved for any request class, so enabling it would have no effect.";
        }
        var problem = AiProvidersOptions.ValidateProvider(d.Id, priority ?? current.Priority, current.TimeoutSeconds, models ?? current.Models, current.BaseUrl);
        if (problem is not null) return problem;

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
        var row = await db.AiProviderSettings.FirstOrDefaultAsync(s => s.ProviderId == d.Id, ct);
        if (row is null) { row = new AiProviderSetting { ProviderId = d.Id }; db.AiProviderSettings.Add(row); }
        if (enabled is not null) row.Enabled = enabled;
        if (priority is not null) row.Priority = priority;
        if (models is not null) row.Models = string.Join(',', models);
        row.UpdatedUtc = DateTime.UtcNow; row.UpdatedBy = actorUserId;
        await db.SaveChangesAsync(ct);

        if (enabled == true) _health.Reset(d.Id);
        _log.LogEvent("admin_change", d.Id, null, $"enabled={enabled?.ToString() ?? "-"} priority={priority?.ToString() ?? "-"} models={(models is null ? "-" : models.Count.ToString())}", actorUserId);
        Invalidate();
        return null;
    }
}
