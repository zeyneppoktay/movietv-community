using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Options;

/// <summary>
/// Settings of the multi-provider router (section "AiProviders"; a separate section from "AI", which stays provider-name only).
/// Keys come from user-secrets or environment variables and are never in a committed file. Everything here is adjustable; the
/// privacy eligibility of a provider is NOT here (it lives in <see cref="ProviderCatalog"/>, reviewed code).
/// </summary>
public sealed class AiProvidersOptions
{
    public const string SectionName = "AiProviders";

    /// <summary>Privacy evidence older than this stops counting (fail closed) until it is re-verified.</summary>
    public int PrivacyEvidenceMaxAgeDays { get; set; } = 90;

    /// <summary>Usage rows and events older than this are deleted.</summary>
    public int UsageRetentionDays { get; set; } = 90;

    /// <summary>Whether the labelled rule-based demo AI may answer when no live provider can. Unset: yes in Development and Testing,
    /// no anywhere else (production), where the request gets a clear "AI unavailable" error instead.</summary>
    public bool? DemoFallbackEnabled { get; set; }

    public CacheOptions Cache { get; set; } = new();
    public CircuitOptions Circuit { get; set; } = new();

    /// <summary>
    /// Output token caps per capability. Initial defaults (adjustable): mood intent 200 (a small JSON object), mood discover 800 and
    /// personalized 800 (up to 20 results with a one-sentence reason each), compare 600, chat 400 (a short reply plus up to 5 suggestions).
    /// A reply cut off by its cap is treated as malformed output and goes to the next provider; it is never silently truncated.
    /// </summary>
    public Dictionary<string, int> OutputTokenCaps { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(AiCapability.MoodInterpret)] = 200,
        [nameof(AiCapability.MoodDiscover)] = 800,
        [nameof(AiCapability.Personalized)] = 800,
        [nameof(AiCapability.Compare)] = 600,
        [nameof(AiCapability.Chat)] = 400,
    };

    public Dictionary<string, ProviderSettingsOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int TokenCap(AiCapability capability, string? model = null)
    {
        if (model is not null && Providers.Values.SelectMany(p => p.ModelTokenCaps).FirstOrDefault(kv => kv.Key == model).Value is > 0 and var m) return m;
        return OutputTokenCaps.TryGetValue(capability.ToString(), out var c) ? c : 400;
    }

    /// <summary>Returns null when valid, otherwise the first problem (used at startup and by the admin API).</summary>
    public string? Validate()
    {
        if (PrivacyEvidenceMaxAgeDays is < 1 or > 365) return "AiProviders:PrivacyEvidenceMaxAgeDays must be 1 to 365.";
        if (UsageRetentionDays is < 1 or > 3650) return "AiProviders:UsageRetentionDays must be 1 to 3650.";
        if (Cache.TtlMinutes is < 1 or > 1440) return "AiProviders:Cache:TtlMinutes must be 1 to 1440.";
        if (Cache.MaxEntries is < 1 or > 10000) return "AiProviders:Cache:MaxEntries must be 1 to 10000.";
        if (Circuit.FailureThreshold is < 1 or > 20) return "AiProviders:Circuit:FailureThreshold must be 1 to 20.";
        if (Circuit.OpenSeconds is < 5 or > 3600) return "AiProviders:Circuit:OpenSeconds must be 5 to 3600.";
        foreach (var (name, cap) in OutputTokenCaps)
        {
            if (!Enum.TryParse<AiCapability>(name, true, out _)) return $"AiProviders:OutputTokenCaps has an unknown capability '{name}'.";
            if (cap is < 50 or > 4000) return $"AiProviders:OutputTokenCaps:{name} must be 50 to 4000.";
        }
        foreach (var (id, s) in Providers)
        {
            var problem = ValidateProvider(id, s.Priority, s.TimeoutSeconds, s.Models, s.BaseUrl);
            if (problem is not null) return problem;
            if (s.RequestsPerMinute is < 1 or > 100_000) return $"{id}: requests per minute must be 1 to 100000.";
            if (s.MonthlyRequestLimit is < 1 || s.MonthlyTokenLimit is < 1) return $"{id}: monthly limits must be positive.";
        }
        return null;
    }

    /// <summary>The rules for one provider's editable settings. Shared with the admin API so both enforce the same limits.</summary>
    public static string? ValidateProvider(string id, int priority, int timeoutSeconds, IReadOnlyList<string> models, string? baseUrl)
    {
        if (!new AiProviderRegistry().TryGetDescriptor(id, out var d)) return $"Unknown provider '{id}'.";
        var local = d.Class == ProviderClass.LocalInference;
        if (priority is < 1 or > 1000) return $"{id}: priority must be 1 to 1000.";
        if (timeoutSeconds is < 1 or > 120) return $"{id}: timeout must be 1 to 120 seconds.";
        if (models.Count > 12) return $"{id}: at most 12 model ids.";
        foreach (var m in models)
        {
            if (string.IsNullOrWhiteSpace(m) || m.Length > 120 || m.Any(char.IsControl) || m.Contains(' ')) return $"{id}: '{m}' is not a valid model id.";
            if (id == "openrouter-free" && !m.EndsWith(":free", StringComparison.Ordinal)) return "openrouter-free: only ':free' model ids are allowed (a plain id could be billed).";
            if (local && !LocalModelChoice.IsLocalName(m)) return $"{id}: cloud models are not local and are rejected.";
            if (d.FreeModels is { } free && !free.Contains(m, StringComparer.Ordinal))
                return $"{id}: '{m}' is not on the documented free-model list ({string.Join(", ", free)}).";
        }
        if (baseUrl is not null)
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && !(u.IsLoopback && u.Scheme == Uri.UriSchemeHttp)))
                return $"{id}: base URL must be https (or http on loopback).";
            if (local && !u.IsLoopback) return $"{id}: the base URL must be loopback so prompts stay on this machine.";
            if (id == "ovh-anonymous" && !u.IsLoopback && !u.Host.EndsWith(".ovh.net", StringComparison.OrdinalIgnoreCase)) return "ovh-anonymous: the base URL must be an ovh.net endpoint.";
        }
        return null;
    }
}

public sealed class CacheOptions
{
    /// <summary>Public-catalog responses only. Member-derived data is never cached.</summary>
    public bool Enabled { get; set; } = true;
    public int TtlMinutes { get; set; } = 10;
    public int MaxEntries { get; set; } = 500;
}

public sealed class CircuitOptions
{
    public int FailureThreshold { get; set; } = 3;
    public int OpenSeconds { get; set; } = 60;
}

/// <summary>Editable settings for one provider. <see cref="ApiKey"/> is bound from user-secrets or the environment and is never serialized, logged or displayed.</summary>
public sealed class ProviderSettingsOptions
{
    public bool Enabled { get; set; }
    public int Priority { get; set; } = 100;
    public int TimeoutSeconds { get; set; } = 20;
    public List<string> Models { get; set; } = new();
    public Dictionary<string, int> ModelTokenCaps { get; set; } = new();
    public string? BaseUrl { get; set; }

    /// <summary>Cloudflare only: the account id used in the endpoint path.</summary>
    public string? AccountId { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? ApiKey { get; set; }

    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Ask the provider for JSON mode. Providers that reject it can set this to false (the reply is still parsed and validated).</summary>
    public bool JsonMode { get; set; } = true;

    /// <summary>Documented free allowance, if the admin knows it, so the dashboard can show estimated remaining quota. Unknown stays null.</summary>
    public int? DailyRequestLimit { get; set; }
    public int? DailyTokenLimit { get; set; }
    public int? RequestsPerMinute { get; set; }
    public int? MonthlyRequestLimit { get; set; }
    public int? MonthlyTokenLimit { get; set; }
}
