namespace MovieTV.Web.Services.AI.Routing;

public enum LlmFailureKind { RateLimited, Unavailable, Timeout, AuthFailed, InvalidRequest, UnsupportedModel, MalformedOutput, RequestTooLarge }

/// <summary>A provider call failed. The kind drives the router's decision; the message is already safe to log (no prompt, no key).</summary>
public sealed class LlmFailureException : Exception
{
    public LlmFailureKind Kind { get; }
    public int? HttpStatus { get; }
    public TimeSpan? RetryAfter { get; }
    /// <summary>Set when a rate-limit reply shows that an allowance is used up (not just a short wait).</summary>
    public QuotaExhaustion? Exhaustion { get; init; }

    public LlmFailureException(LlmFailureKind kind, string message, int? httpStatus = null, TimeSpan? retryAfter = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind; HttpStatus = httpStatus; RetryAfter = retryAfter;
    }
}

public sealed record LlmMessage(string Role, string Content);

/// <param name="JsonOutput">The caller needs a JSON object back (the client asks the provider for JSON mode when it can).</param>
public sealed record LlmRequest(string Model, IReadOnlyList<LlmMessage> Messages, int MaxOutputTokens, bool JsonOutput, TimeSpan Timeout);

/// <summary><see cref="Estimated"/> is true when the provider did not report token counts and the figure is a local estimate.</summary>
public sealed record LlmUsage(int InputTokens, int OutputTokens, bool Estimated);

/// <summary>Quota as REPORTED by the provider (response headers). Anything not reported stays null; it is never guessed.</summary>
public sealed record LlmQuotaReport(int? RemainingRequests, int? RemainingTokens, DateTimeOffset? ResetAt);

/// <param name="UpstreamHost">The host that actually served an aggregator's request, when the response says so; otherwise null.</param>
/// <param name="BilledUsd">Cost the provider itself reported for this call; null when the provider reports none.</param>
public sealed record LlmCompletion(string Text, LlmUsage Usage, string Model, string? UpstreamHost = null, LlmQuotaReport? Quota = null, double? BilledUsd = null);

/// <summary>
/// The adapter contract. One class per wire protocol, not per provider: a new OpenAI-compatible provider needs only a descriptor and
/// settings, and a new protocol needs one new class. The router never changes.
/// </summary>
public interface ILlmClient
{
    string ProviderId { get; }

    /// <summary>Largest prompt (in characters) this client should be given; the caller trims candidate lists to fit.</summary>
    int MaxPromptChars { get; }

    /// <exception cref="LlmFailureException">For every failure; no other exception type escapes except cancellation.</exception>
    Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken ct);

    /// <summary>A cheap probe that never sends a prompt (used for the local runtime). Cloud clients return true without a call.</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct);
}
