namespace MovieTV.Web.Services.AI.Routing;

/// <param name="State">"reported" (the provider told us what remains), "estimated" (a configured limit minus our own count) or "unknown".</param>
public sealed record QuotaSnapshot(
    string State, int RequestsToday, long InputTokensToday, long OutputTokensToday, long EstimatedTokensToday,
    int? ReportedRemainingRequests, int? ReportedRemainingTokens, int? EstimatedRemainingRequests, int? EstimatedRemainingTokens,
    DateTimeOffset? RateLimitedUntil, int RateLimitEventsToday)
{
    public QuotaExhaustion? Exhausted { get; init; }
    public int RequestsThisMonth { get; init; }
    public long TokensThisMonth { get; init; }
}

/// <summary>
/// Per provider and model: what we have used today (UTC), what the provider REPORTED it has left (response headers), and when a
/// rate limit is expected to lift. Reported and estimated figures are kept separate and labelled; an unknown limit stays unknown.
/// All updates take a per-entry lock, so concurrent requests cannot lose a count.
/// </summary>
public sealed class QuotaTracker
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public DateOnly Day;
        public int Requests, Attempts;
        public readonly Queue<DateTimeOffset> Recent = new();   // attempts of the last minute
        public long InputTokens, OutputTokens, EstimatedTokens;
        public int RateLimitEvents;
        public int Month, MonthAttempts;
        public long MonthTokens;
        public QuotaExhaustion? Exhausted;
        public int? ReportedRemainingRequests, ReportedRemainingTokens;
        public DateTimeOffset? ReportedAt, RateLimitedUntil;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time;

    /// <summary>Wait applied after a 429 that carried no Retry-After.</summary>
    public static readonly TimeSpan DefaultRateLimitWait = TimeSpan.FromSeconds(60);

    public QuotaTracker(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    private static string Key(string provider, string model) => provider + "|" + model;
    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    private Entry Roll(string provider, string model)
    {
        var e = _entries.GetOrAdd(Key(provider, model), _ => new Entry { Day = Today });
        lock (e.Gate)
        {
            var month = Today.Year * 100 + Today.Month;
            if (e.Month != month) { e.Month = month; e.MonthAttempts = 0; e.MonthTokens = 0; }
            if (e.Day != Today)   // a new UTC day: daily counters and any reported daily figure start again
            {
                e.Day = Today; e.Requests = e.Attempts = 0; e.InputTokens = e.OutputTokens = e.EstimatedTokens = 0; e.RateLimitEvents = 0;
                e.ReportedRemainingRequests = e.ReportedRemainingTokens = null;
            }
        }
        return e;
    }

    public void RecordSuccess(string provider, string model, LlmUsage usage, LlmQuotaReport? reported)
    {
        var e = Roll(provider, model);
        lock (e.Gate)
        {
            e.Requests++;
            e.InputTokens += usage.InputTokens; e.OutputTokens += usage.OutputTokens;
            e.MonthTokens += usage.InputTokens + usage.OutputTokens;
            if (usage.Estimated) e.EstimatedTokens += usage.InputTokens + usage.OutputTokens;
            if (reported is not null)
            {
                e.ReportedRemainingRequests = reported.RemainingRequests ?? e.ReportedRemainingRequests;
                e.ReportedRemainingTokens = reported.RemainingTokens ?? e.ReportedRemainingTokens;
                e.ReportedAt = _time.GetUtcNow();
            }
            e.RateLimitedUntil = null;
        }
    }

    public void RecordRateLimit(string provider, string model, TimeSpan? retryAfter)
    {
        var e = Roll(provider, model);
        lock (e.Gate)
        {
            e.RateLimitEvents++;
            e.RateLimitedUntil = _time.GetUtcNow() + (retryAfter is { } r && r > TimeSpan.Zero ? r : DefaultRateLimitWait);
        }
    }

    /// <summary>True while a 429's wait has not passed, an allowance is exhausted, or a known limit is used up.</summary>
    public bool IsLimited(string provider, string model, int? dailyRequestLimit, int? dailyTokenLimit, int? requestsPerMinute = null,
        int? monthlyRequestLimit = null, int? monthlyTokenLimit = null) =>
        LimitReason(provider, model, dailyRequestLimit, dailyTokenLimit, requestsPerMinute, monthlyRequestLimit, monthlyTokenLimit) is not null;

    /// <summary>Why the provider must not be called now, in words for the administrator; null when it may be.</summary>
    public string? LimitReason(string provider, string model, int? dailyRequestLimit, int? dailyTokenLimit, int? requestsPerMinute = null,
        int? monthlyRequestLimit = null, int? monthlyTokenLimit = null)
    {
        var e = Roll(provider, model);
        lock (e.Gate) return Reason(e, dailyRequestLimit, dailyTokenLimit, requestsPerMinute, monthlyRequestLimit, monthlyTokenLimit);
    }

    /// <summary>Atomically checks the limits and counts one attempt (failed calls use up free allowances too). False: do not call.</summary>
    public bool TryStartAttempt(string provider, string model, int? dailyRequestLimit, int? dailyTokenLimit, int? requestsPerMinute,
        int? monthlyRequestLimit = null, int? monthlyTokenLimit = null)
    {
        var e = Roll(provider, model);
        lock (e.Gate)
        {
            if (Reason(e, dailyRequestLimit, dailyTokenLimit, requestsPerMinute, monthlyRequestLimit, monthlyTokenLimit) is not null) return false;
            e.Attempts++; e.MonthAttempts++; e.Recent.Enqueue(_time.GetUtcNow());
            return true;
        }
    }

    public void MarkExhausted(string provider, string model, QuotaExhaustion exhaustion)
    {
        var e = Roll(provider, model);
        lock (e.Gate) { e.Exhausted = exhaustion; e.RateLimitEvents++; }
    }

    /// <summary>An administrator cleared this site's own record for a provider. The provider's real allowance is of course unchanged.</summary>
    public void Reset(string provider)
    {
        foreach (var key in _entries.Keys.Where(k => k.StartsWith(provider + "|", StringComparison.OrdinalIgnoreCase)).ToList())
            _entries.TryRemove(key, out _);
    }

    /// <summary>Restores today's counts from stored usage rows, so a restart does not forget what was already used.</summary>
    public void Seed(string provider, string model, int attempts, int successes, long inputTokens, long outputTokens)
    {
        var e = Roll(provider, model);
        lock (e.Gate)
        {
            e.Attempts += attempts; e.Requests += successes; e.InputTokens += inputTokens; e.OutputTokens += outputTokens;
        }
    }

    public void SeedMonth(string provider, string model, int attempts, long tokens)
    {
        var e = Roll(provider, model);
        lock (e.Gate) { e.MonthAttempts += attempts; e.MonthTokens += tokens; }
    }

    private string? Reason(Entry e, int? dailyRequestLimit, int? dailyTokenLimit, int? requestsPerMinute, int? monthlyRequestLimit, int? monthlyTokenLimit)
    {
        var now = _time.GetUtcNow();
        while (e.Recent.Count > 0 && now - e.Recent.Peek() >= TimeSpan.FromMinutes(1)) e.Recent.Dequeue();
        if (e.Exhausted is { } x)
        {
            if (x.ResetAt is { } at && now >= at) e.Exhausted = null;
            else return $"{x.Kind.ToString().ToLowerInvariant()} quota exhausted; " + (x.ResetAt is { } r ? $"resets {r.UtcDateTime:yyyy-MM-dd HH:mm} UTC" : "reset time unknown, waiting for an administrator reset");
        }
        if (e.RateLimitedUntil is { } until && now < until) return $"rate limited until {until.UtcDateTime:HH:mm:ss} UTC";
        if (e.ReportedRemainingRequests == 0) return "the provider reported no requests left";
        // A reported token figure is usually a per-minute window, so it stops counting once that window has passed.
        if (e.ReportedRemainingTokens == 0 && e.ReportedAt is { } seen && now - seen < DefaultRateLimitWait) return "the provider reported no tokens left in the current window";
        if (requestsPerMinute is { } pm && e.Recent.Count >= pm) return $"requests-per-minute limit ({pm}) reached";
        if (dailyRequestLimit is { } rl && Math.Max(e.Requests, e.Attempts) >= rl) return $"daily request limit ({rl}) used up (counted by this site, UTC day)";
        if (dailyTokenLimit is { } tl && e.InputTokens + e.OutputTokens >= tl) return $"daily token limit ({tl}) used up (counted by this site, UTC day)";
        if (monthlyRequestLimit is { } mr && e.MonthAttempts >= mr) return $"monthly request limit ({mr}) used up (counted by this site)";
        if (monthlyTokenLimit is { } mt && e.MonthTokens >= mt) return $"monthly token limit ({mt}) used up (counted by this site)";
        return null;
    }

    public QuotaSnapshot Snapshot(string provider, string model, int? dailyRequestLimit, int? dailyTokenLimit)
    {
        var e = Roll(provider, model);
        lock (e.Gate)
        {
            int? estReq = dailyRequestLimit is { } rl ? Math.Max(0, rl - Math.Max(e.Requests, e.Attempts)) : null;
            int? estTok = dailyTokenLimit is { } tl ? (int)Math.Max(0, Math.Min(int.MaxValue, tl - (e.InputTokens + e.OutputTokens))) : null;
            var state = e.ReportedRemainingRequests.HasValue || e.ReportedRemainingTokens.HasValue ? "reported"
                : estReq.HasValue || estTok.HasValue ? "estimated" : "unknown";
            return new QuotaSnapshot(state, e.Requests, e.InputTokens, e.OutputTokens, e.EstimatedTokens,
                e.ReportedRemainingRequests, e.ReportedRemainingTokens, estReq, estTok,
                e.RateLimitedUntil is { } u && u > _time.GetUtcNow() ? u : null, e.RateLimitEvents)
            {
                Exhausted = e.Exhausted is { } x && (x.ResetAt is null || x.ResetAt > _time.GetUtcNow()) ? x : null,
                RequestsThisMonth = e.MonthAttempts, TokensThisMonth = e.MonthTokens,
            };
        }
    }

    public string StateLabel(string provider, string model, int? dailyRequestLimit, int? dailyTokenLimit)
    {
        var s = Snapshot(provider, model, dailyRequestLimit, dailyTokenLimit);
        return s.State switch
        {
            "reported" => $"reported:remaining_requests={s.ReportedRemainingRequests?.ToString() ?? "n/a"},remaining_tokens={s.ReportedRemainingTokens?.ToString() ?? "n/a"}",
            "estimated" => $"estimated:remaining_requests={s.EstimatedRemainingRequests?.ToString() ?? "n/a"}",
            _ => "unknown",
        };
    }
}
