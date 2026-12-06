namespace MovieTV.Web.Data.Entities;

// Multi-provider AI router (admin-only governance data). None of these tables holds a prompt, a response, a user id, a key or any
// personal data: usage is counted per ATTEMPT and linked only by a random request id that cannot be traced to a member.

/// <summary>Administrator overrides for one provider (enabled, priority, model ids). Null means "use the configured value". Never a key.</summary>
public class AiProviderSetting
{
    public int Id { get; set; }
    public string ProviderId { get; set; } = string.Empty;
    public bool? Enabled { get; set; }
    public int? Priority { get; set; }
    /// <summary>Comma-separated model ids, or null for the configured ones.</summary>
    public string? Models { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}

/// <summary>An official list price (reference price, NOT an incurred cost) with its source and the date it was verified.</summary>
public class AiModelPrice
{
    public int Id { get; set; }
    public string ProviderId { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public double InputUsdPer1M { get; set; }
    public double OutputUsdPer1M { get; set; }
    public DateTime EffectiveFromUtc { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public DateTime VerifiedUtc { get; set; }
}

/// <summary>One provider attempt. A request that falls back leaves several rows with the same <see cref="RequestId"/>.</summary>
public class AiUsageRecord
{
    public long Id { get; set; }
    public Guid RequestId { get; set; }
    public int Attempt { get; set; } = 1;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Who we called (a provider id, or "mock" when the demo AI answered).</summary>
    public string Gateway { get; set; } = string.Empty;
    /// <summary>The host that actually served an aggregator's request, when the response says so.</summary>
    public string? UpstreamHost { get; set; }
    public string Model { get; set; } = string.Empty;
    public string? CapacityGroup { get; set; }
    /// <summary>independent, shared or unknown. Aggregators routing to hosts we also use directly are shared, never extra capacity.</summary>
    public string Independence { get; set; } = "unknown";

    public string Capability { get; set; } = string.Empty;
    public string DataClass { get; set; } = string.Empty;
    /// <summary>success, cached, rate_limited, unavailable, timeout, auth_failed, invalid_request, unsupported_model, malformed_output, skipped.</summary>
    public string Outcome { get; set; } = string.Empty;
    public int? HttpStatus { get; set; }

    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    /// <summary>True when the token counts are a local estimate rather than the provider's own figures.</summary>
    public bool TokensEstimated { get; set; }
    public int LatencyMs { get; set; }
    public bool ServedFromCache { get; set; }

    public string? SelectionReason { get; set; }
    public string? FallbackReason { get; set; }
    public string? ErrorCode { get; set; }
    /// <summary>reported, estimated or unknown, with the value, e.g. "reported:remaining=118".</summary>
    public string? QuotaState { get; set; }
    /// <summary>Cost the provider itself reported. Null when it reports none (never inferred from a price list).</summary>
    public double? BilledUsd { get; set; }
}

/// <summary>Rate-limit, auth-failure, circuit, quota, budget and admin-change events. <see cref="Detail"/> is short and never holds a prompt or key.</summary>
public class AiProviderEvent
{
    public long Id { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = string.Empty;
    public string? ProviderId { get; set; }
    public string? Model { get; set; }
    public string? Detail { get; set; }
    public string? ActorUserId { get; set; }
}
