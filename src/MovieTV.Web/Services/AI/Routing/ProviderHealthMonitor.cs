using System.Collections.Concurrent;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI.Routing;

public enum CircuitState { Closed, Open, HalfOpen }

public sealed record ProviderHealth(string Status, CircuitState Circuit, int ConsecutiveFailures, DateTimeOffset? LastSuccess, DateTimeOffset? LastFailure, string? LastError, bool AuthDisabled);

/// <summary>
/// Per-provider health and circuit breaker. Repeated outages or timeouts open the circuit for a cool-down; after it, exactly one trial
/// request is let through (half-open). A 401/403 disables the provider until an administrator re-enables it. A rate limit is NOT a
/// health failure (the quota tracker handles it), and a malformed reply or invalid request says nothing about availability.
/// </summary>
public sealed class ProviderHealthMonitor
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public int ConsecutiveFailures;
        public DateTimeOffset? OpenUntil, LastSuccess, LastFailure;
        public string? LastError;
        public bool AuthDisabled, TrialInFlight, PaidBlocked;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time;
    private readonly CircuitOptions _options;

    public ProviderHealthMonitor(CircuitOptions? options = null, TimeProvider? time = null)
    {
        _options = options ?? new CircuitOptions();
        _time = time ?? TimeProvider.System;
    }

    private Entry Get(string id) => _entries.GetOrAdd(id, _ => new Entry());

    /// <summary>Asks permission to call the provider. In the half-open state only one caller gets a yes until it reports back.</summary>
    public bool TryAcquire(string id)
    {
        var e = Get(id);
        lock (e.Gate)
        {
            if (e.AuthDisabled) return false;
            if (e.OpenUntil is not { } until) return true;
            if (_time.GetUtcNow() < until) return false;
            if (e.TrialInFlight) return false;
            e.TrialInFlight = true;
            return true;
        }
    }

    public void RecordSuccess(string id)
    {
        var e = Get(id);
        lock (e.Gate)
        {
            e.ConsecutiveFailures = 0; e.OpenUntil = null; e.TrialInFlight = false;
            e.LastSuccess = _time.GetUtcNow(); e.LastError = null;
        }
    }

    /// <returns>true when this failure opened the circuit (the caller records an event).</returns>
    public bool RecordFailure(string id, LlmFailureKind kind)
    {
        var e = Get(id);
        lock (e.Gate)
        {
            e.TrialInFlight = false;
            e.LastFailure = _time.GetUtcNow();
            e.LastError = kind.ToString();
            switch (kind)
            {
                case LlmFailureKind.AuthFailed:
                    e.AuthDisabled = true;
                    return false;
                case LlmFailureKind.Unavailable or LlmFailureKind.Timeout:
                    e.ConsecutiveFailures++;
                    var wasClosed = e.OpenUntil is null;
                    if (e.ConsecutiveFailures >= _options.FailureThreshold)
                    {
                        e.OpenUntil = _time.GetUtcNow().AddSeconds(_options.OpenSeconds);
                        return wasClosed || e.ConsecutiveFailures == _options.FailureThreshold;
                    }
                    return false;
                default:
                    return false;   // rate limit, invalid request, unsupported model, malformed output: not an availability signal
            }
        }
    }

    /// <summary>Gives back a half-open trial slot when a call ended without a verdict (for example the caller cancelled).</summary>
    public void Release(string id)
    {
        var e = Get(id);
        lock (e.Gate) e.TrialInFlight = false;
    }

    /// <summary>A free provider reported a charge: stop calling it until an administrator re-enables it.</summary>
    public void BlockPaidUsage(string id)
    {
        var e = Get(id);
        lock (e.Gate) { e.AuthDisabled = true; e.PaidBlocked = true; e.TrialInFlight = false; e.LastError = "PaidUsageDetected"; e.LastFailure = _time.GetUtcNow(); }
    }

    /// <summary>An administrator re-enabled the provider: forget an authentication failure and any open circuit.</summary>
    public void Reset(string id)
    {
        var e = Get(id);
        lock (e.Gate) { e.AuthDisabled = false; e.PaidBlocked = false; e.ConsecutiveFailures = 0; e.OpenUntil = null; e.TrialInFlight = false; }
    }

    public ProviderHealth Snapshot(string id)
    {
        var e = Get(id);
        lock (e.Gate)
        {
            var now = _time.GetUtcNow();
            var circuit = e.OpenUntil is null ? CircuitState.Closed : now < e.OpenUntil ? CircuitState.Open : CircuitState.HalfOpen;
            var status = e.PaidBlocked ? "paid_blocked"
                : e.AuthDisabled ? "auth_failed"
                : circuit == CircuitState.Open ? "unavailable"
                : circuit == CircuitState.HalfOpen ? "recovering"
                : e.LastSuccess is null && e.LastFailure is null ? "unknown"
                : e.ConsecutiveFailures > 0 ? "degraded" : "healthy";
            return new ProviderHealth(status, circuit, e.ConsecutiveFailures, e.LastSuccess, e.LastFailure, e.LastError, e.AuthDisabled);
        }
    }
}
