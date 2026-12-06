using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Options;
using System.Net.Http;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI.Routing;

/// <param name="Build">Builds the prompt for a client, trimmed to that client's size limit (int.MaxValue asks for the untrimmed prompt).</param>
/// <param name="IsUsable">True when the reply parses into what the capability needs. A reply that does not is a failed attempt, not an answer.</param>
public sealed record RouteRequest(AiCapability Capability, AiDataClass DataClass, Func<int, IReadOnlyList<LlmMessage>> Build, Func<string, bool> IsUsable, bool JsonOutput = true)
{
    /// <summary>A different prompt for providers that are not on this machine, when they must be told less. Null: the same prompt.</summary>
    public Func<int, IReadOnlyList<LlmMessage>>? CloudBuild { get; init; }
}

/// <summary>The outcome of an administrator's connection test. <c>Outcome</c> is "not_sent" when nothing was transmitted.</summary>
public sealed record ProbeResult(bool Ok, string Outcome, string Message, string? Model, int LatencyMs, int InputTokens, int OutputTokens);

public sealed record LastAnswer(string ProviderId, string Model, DateTimeOffset At);

/// <param name="State">"next" (will be tried first), "standby" or "skipped" (with <c>Reason</c>).</param>
public sealed record PlanStep(string ProviderId, string Name, string Pool, int Priority, string? Model, string State, string? Reason, bool Connected, bool Enabled);

public sealed record RoutingPlan(string DataClass, bool Online, bool DemoFallbackEnabled, IReadOnlyList<PlanStep> Steps, LastAnswer? LastAnswered);

public sealed record RouteAttempt(string ProviderId, string Model, string Outcome, string? ErrorCode);

/// <summary>A provider that was passed over for this request without being called, and why.</summary>
public sealed record RouteSkip(string ProviderId, string Reason);

/// <param name="StopReason">Why no provider answered: no_eligible_provider, all_failed, invalid_request (every attempt was rejected) or
/// invalid_input (there was nothing valid to send). Null when handled.</param>
public sealed record RouteResult(bool Handled, Guid RequestId, string? ProviderId, string? Model, string? Text, AiProviderInfo? Info, bool FromCache,
    IReadOnlyList<RouteAttempt> Attempts, string? StopReason)
{
    /// <summary>Every provider that was not called for this request, in routing order, with the reason.</summary>
    public IReadOnlyList<RouteSkip> Skipped { get; init; } = Array.Empty<RouteSkip>();
}

/// <summary>
/// Chooses a provider for each request and calls it, with fallback.
/// <list type="number">
/// <item>The request class is already decided. Only providers that pass <see cref="ProviderEligibility"/> for THAT class are candidates. On top of
/// that gate a fixed rule applies: member-derived data is processed by <see cref="MemberDataProvider"/> on this machine and by nothing else.
/// No setting or provider approval changes this. One narrower class, <see cref="AiDataClass.MoodText"/> (text typed into Mood Discovery plus
/// public title details), goes to <see cref="FirstProvider"/>, then <see cref="MemberDataProvider"/>, and to no other provider.</item>
/// <item>Public requests: <see cref="FirstProvider"/> first, then the other free cloud providers in the administrator's priority order, then
/// local inference. Candidates are connected, enabled, healthy, not rate-limited and have a model.</item>
/// <item>Every candidate is tried once, in order, until one answers; there is no cap that would leave an eligible provider untried. A failure,
/// including a provider rejecting the request or the model, moves on. An authentication failure disables the provider. Providers sharing one
/// capacity group are not retried after that group failed. Input with nothing valid in it is sent to nobody.</item>
/// <item>Once a provider has answered nothing else is called. If none answers a public request, the caller may use the labelled Mock; a
/// member-derived request fails instead.</item>
/// </list>
/// Every attempt leaves one usage row (counts and codes only, never the prompt).
/// </summary>
public sealed class AiRouter
{
    /// <summary>Always the first provider for public requests, whatever the priority numbers say.</summary>
    public const string FirstProvider = "groq";
    /// <summary>The only provider that ever receives member-derived data: Ollama, on this machine (loopback only, cloud models refused).</summary>
    public const string MemberDataProvider = "ollama-local";
    /// <summary>Extra output room on Groq's reasoning models, whose hidden reasoning counts against the output cap of a mood request.</summary>
    public const int ReasoningHeadroom = 1024;
    private readonly ConcurrentDictionary<string, string> _skipNotes = new(StringComparer.OrdinalIgnoreCase);

    private readonly AiProviderRegistry _registry;
    private readonly AiProviderSettingsStore _settings;
    private readonly QuotaTracker _quota;
    private readonly ProviderHealthMonitor _health;
    private readonly PublicCatalogCache _cache;
    private readonly AiUsageLogger _log;
    private readonly AiProvidersOptions _options;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, byte> _unsupported = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<string>? Installed)> _installed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _announced = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan InstalledTtl = TimeSpan.FromSeconds(30);
    private readonly IConnectivity? _connectivity;
    private readonly ConcurrentDictionary<AiDataClass, LastAnswer> _last = new();

    public AiRouter(AiProviderRegistry registry, AiProviderSettingsStore settings, QuotaTracker quota, ProviderHealthMonitor health,
        PublicCatalogCache cache, AiUsageLogger log, IOptions<AiProvidersOptions> options, TimeProvider? time = null, IConnectivity? connectivity = null)
    {
        _connectivity = connectivity;
        _registry = registry; _settings = settings; _quota = quota; _health = health; _cache = cache; _log = log;
        _options = options.Value; _time = time ?? TimeProvider.System;
    }

    private sealed record Candidate(ProviderDescriptor Descriptor, EffectiveProviderSettings Settings, string Model, ILlmClient Client);

    public async Task<RouteResult> RouteAsync(RouteRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var requestId = Guid.NewGuid();
        var attempts = new List<RouteAttempt>();
        if (!HasSomethingToSend(request)) return Stop(requestId, attempts, "invalid_input");   // invalid for every provider: sent to none
        var settings = await _settings.GetAsync(ct);
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

        // ---- public-catalog replies may be served from the short-lived cache; member-derived data never is ----
        string? cacheKey = null;
        if (request.DataClass == AiDataClass.PublicCatalog)
        {
            cacheKey = PublicCatalogCache.KeyFor(request.Capability, request.Build(int.MaxValue));
            if (_cache.TryGet(cacheKey, out var hit) && _registry.TryGetDescriptor(hit.ProviderId, out var cachedFrom))
            {
                _log.Log(Row(requestId, 1, cachedFrom, hit.Model, request, "cached", "cache_hit", null, 0, new LlmUsage(0, 0, false), null, hit.UpstreamHost, null, true, "unknown"));
                return new RouteResult(true, requestId, hit.ProviderId, hit.Model, hit.Text, InfoFor(cachedFrom, hit.Model), true, attempts, null);
            }
        }

        var localModels = await LocalModelsAsync(settings, ct);
        var candidates = new List<Candidate>();
        var skipped = new List<RouteSkip>();
        var cloudWanted = false;             // a cloud provider is set up to serve this request, whether or not it can right now
        foreach (var d in Ordered(request.DataClass, settings))
        {
            var s = settings[d.Id];
            var cloud = request.DataClass != AiDataClass.MemberDerived && d.Pool != AiPool.Local && s.Enabled && _registry.IsConnected(d.Id) &&
                ProviderEligibility.Evaluate(d, request.DataClass, today, _options.PrivacyEvidenceMaxAgeDays).Eligible;
            cloudWanted |= cloud;
            var (candidate, reason) = Evaluate(d, s, request.DataClass, today, localModels);
            if (candidate is not null) { candidates.Add(candidate); continue; }
            Skip(skipped, d.Id, reason ?? "not usable", announce: cloud);
        }

        var failedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previousFailure = null;

        // Each candidate is a different provider and is called at most once, so the loop always ends and nothing is sent twice.
        foreach (var c in candidates)
        {
            var local = c.Descriptor.Pool == AiPool.Local;
            if (!local && _connectivity is { IsOnline: false }) { Skip(skipped, c.Descriptor.Id, "no internet connection", true); continue; }
            if (c.Descriptor.CapacityGroup is { } g && failedGroups.Contains(g))   // same capacity already failed: do not retry it through another route
            { Skip(skipped, c.Descriptor.Id, "the same capacity already failed for this request", true); continue; }
            if (!_health.TryAcquire(c.Descriptor.Id)) { Skip(skipped, c.Descriptor.Id, "cooling down or switched off after a failure", !local); continue; }
            if (!_quota.TryStartAttempt(c.Descriptor.Id, c.Model, c.Settings.DailyRequestLimit, c.Settings.DailyTokenLimit, c.Settings.RequestsPerMinute,
                    c.Settings.MonthlyRequestLimit, c.Settings.MonthlyTokenLimit))
            {
                _health.Release(c.Descriptor.Id);   // a concurrent request used the last of the allowance
                Skip(skipped, c.Descriptor.Id, "rate-limited or its allowance is used up", !local);
                continue;
            }
            _skipNotes.TryRemove(c.Descriptor.Id, out _);

            var attemptNo = attempts.Count + 1;
            var selection = $"pool={c.Descriptor.Pool};priority={c.Settings.Priority}";
            var build = local ? request.Build : request.CloudBuild ?? request.Build;
            var cap = _options.TokenCap(request.Capability, c.Model);
            if (request.DataClass == AiDataClass.MoodText && c.Descriptor.Id == FirstProvider && c.Model.Contains("gpt-oss", StringComparison.Ordinal)) cap += ReasoningHeadroom;
            var llm = new LlmRequest(c.Model, build(c.Client.MaxPromptChars), cap,
                request.JsonOutput && c.Settings.JsonMode, TimeSpan.FromSeconds(c.Settings.TimeoutSeconds));
            var sw = Stopwatch.StartNew();
            try
            {
                AiProgress.Calling(c.Descriptor.Id);                              // this provider is the one working now
                LlmCompletion completion;
                try { completion = await c.Client.CompleteAsync(llm, ct); }
                catch (Exception ex) when (ex is not (LlmFailureException or OperationCanceledException))
                { throw new LlmFailureException(LlmFailureKind.Unavailable, "The provider call failed.", inner: ex); }   // one broken adapter must not end the rotation
                AiProgress.Idle();                                                // it answered: nothing is in progress
                sw.Stop();
                if (!CanUse(request, completion.Text)) throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply could not be used.");

                _health.RecordSuccess(c.Descriptor.Id);
                _quota.RecordSuccess(c.Descriptor.Id, c.Model, completion.Usage, completion.Quota);
                NoteReportedExhaustion(c.Descriptor.Id, c.Model, completion.Quota);
                if (!local) _connectivity?.ReportReachable();
                _last[request.DataClass] = new LastAnswer(c.Descriptor.Id, c.Model, _time.GetUtcNow());
                var quotaState = _quota.StateLabel(c.Descriptor.Id, c.Model, c.Settings.DailyRequestLimit, c.Settings.DailyTokenLimit);
                _log.Log(Row(requestId, attemptNo, c.Descriptor, c.Model, request, "success", selection, previousFailure, (int)sw.ElapsedMilliseconds,
                    completion.Usage, null, completion.UpstreamHost, completion.BilledUsd, false, quotaState));
                attempts.Add(new RouteAttempt(c.Descriptor.Id, c.Model, "success", null));
                // A local answer is not cached while a cloud provider is set up: it must not be served in place of a recovered cloud provider.
                if (cacheKey is not null && (!local || !cloudWanted)) _cache.Set(cacheKey, completion.Text, c.Descriptor.Id, c.Model, completion.UpstreamHost);
                await BlockIfBilledAsync(c.Descriptor, c.Model, completion, ct);
                return new RouteResult(true, requestId, c.Descriptor.Id, c.Model, completion.Text, InfoFor(c.Descriptor, c.Model), false, attempts, null) { Skipped = skipped };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _health.Release(c.Descriptor.Id);
                throw;
            }
            catch (LlmFailureException f)
            {
                AiProgress.Idle();                                                // it failed: stop naming it
                sw.Stop();
                var code = Code(f.Kind);
                ApplyFailure(c, f, failedGroups);
                _log.Log(Row(requestId, attemptNo, c.Descriptor, c.Model, request, code, selection, previousFailure, (int)sw.ElapsedMilliseconds,
                    new LlmUsage(0, 0, false), code, null, null, false, _quota.StateLabel(c.Descriptor.Id, c.Model, c.Settings.DailyRequestLimit, c.Settings.DailyTokenLimit), f.HttpStatus));
                attempts.Add(new RouteAttempt(c.Descriptor.Id, c.Model, code, code));
                previousFailure = code;                                          // whatever the failure, the next candidate gets its turn
            }
        }

        var why = attempts.Count == 0 ? "no_eligible_provider" : attempts.All(a => a.Outcome == "invalid_request") ? "invalid_request" : "all_failed";
        return Stop(requestId, attempts, why) with { Skipped = skipped };
    }

    /// <summary>A reply that cannot even be checked (its shape breaks the reader) is an unusable reply, so the next provider gets its turn.</summary>
    private static bool CanUse(RouteRequest request, string reply)
    {
        try { return request.IsUsable(reply); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    private static bool HasSomethingToSend(RouteRequest request) =>
        request.Build(int.MaxValue).Any(m => m.Role != "system" && !string.IsNullOrWhiteSpace(m.Content));

    /// <summary>Records why a provider was passed over. For a cloud provider that should have been usable an event is written when the reason changes.</summary>
    private void Skip(List<RouteSkip> skipped, string providerId, string reason, bool announce)
    {
        skipped.Add(new RouteSkip(providerId, reason));
        if (!announce || (_skipNotes.TryGetValue(providerId, out var last) && last == reason)) return;
        _skipNotes[providerId] = reason;
        _log.LogEvent("provider_skipped", providerId, null, reason);
    }

    /// <summary>What one failed call means for health, quota and model availability.</summary>
    private void ApplyFailure(Candidate c, LlmFailureException f, ISet<string> failedGroups)
    {
        var id = c.Descriptor.Id;
        var opened = _health.RecordFailure(id, f.Kind);
        switch (f.Kind)
        {
            case LlmFailureKind.RateLimited:
                if (f.Exhaustion is { } used) Exhaust(id, c.Model, used);
                else
                {
                    _quota.RecordRateLimit(id, c.Model, f.RetryAfter);
                    _log.LogEvent("rate_limited", id, c.Model, $"wait={(f.RetryAfter ?? QuotaTracker.DefaultRateLimitWait).TotalSeconds:0}s");
                }
                if (c.Descriptor.CapacityGroup is { } rg) failedGroups.Add(rg);
                break;
            case LlmFailureKind.Unavailable or LlmFailureKind.Timeout:
                if (c.Descriptor.Pool != AiPool.Local && f.InnerException is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError })
                    _connectivity?.ReportUnreachable(id);
                if (opened) _log.LogEvent("circuit_open", id, c.Model, $"after {_options.Circuit.FailureThreshold} failures; cool-down {_options.Circuit.OpenSeconds}s");
                if (c.Descriptor.CapacityGroup is { } ug) failedGroups.Add(ug);
                break;
            case LlmFailureKind.AuthFailed:
                _log.LogEvent("auth_failed", id, c.Model, "credentials rejected; provider disabled until an administrator re-enables it");
                break;
            case LlmFailureKind.UnsupportedModel:
                _unsupported[id + "|" + c.Model] = 0;
                _log.LogEvent("unsupported_model", id, c.Model, "model not available; skipped from now on");
                break;
        }
    }

    private void Exhaust(string providerId, string model, QuotaExhaustion x)
    {
        _quota.MarkExhausted(providerId, model, x);
        _log.LogEvent(QuotaSignals.ExhaustedEvent, providerId, model, QuotaSignals.Encode(x));
    }

    /// <summary>A successful reply can already say that nothing is left; with a stated reset that is remembered across restarts.</summary>
    private void NoteReportedExhaustion(string providerId, string model, LlmQuotaReport? q)
    {
        if (q is { RemainingRequests: 0, ResetAt: { } at }) Exhaust(providerId, model, new QuotaExhaustion(QuotaKind.Daily, at, "provider headers (0 requests left)"));
    }

    /// <summary>Clears this site's quota record for a provider (audited). The provider's own allowance is not changed by this.</summary>
    public string? ResetQuota(string providerId, string? actorUserId)
    {
        if (!_registry.TryGetDescriptor(providerId, out var d)) return $"Unknown provider '{providerId}'.";
        _quota.Reset(d.Id);
        foreach (var key in _unsupported.Keys.Where(k => k.StartsWith(d.Id + "|", StringComparison.OrdinalIgnoreCase)).ToList()) _unsupported.TryRemove(key, out _);
        _log.LogEvent(QuotaSignals.ResetEvent, d.Id, null, "local quota state reset by an administrator", actorUserId);
        return null;
    }

    /// <summary>Whether Groq is set up (connected and enabled) to receive Mood Discovery text, so the page can say so.</summary>
    public async Task<bool> MoodTextMayReachCloudAsync(CancellationToken ct = default) =>
        _registry.IsConnected(FirstProvider) && (await _settings.GetAsync(ct)).TryGetValue(FirstProvider, out var s) && s.Enabled;

    /// <summary>The rotation as it stands now, for one request class: every provider in order, which one is next and why others are skipped.</summary>
    public async Task<RoutingPlan> PlanAsync(AiDataClass dataClass, CancellationToken ct = default)
    {
        var settings = await _settings.GetAsync(ct);
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        var local = await LocalModelsAsync(settings, ct);
        var steps = new List<PlanStep>();
        var next = false;
        foreach (var d in Ordered(dataClass, settings))
        {
            var s = settings[d.Id];
            var (candidate, reason) = Evaluate(d, s, dataClass, today, local);
            var state = candidate is null ? "skipped" : next ? "standby" : "next";
            next |= candidate is not null;
            steps.Add(new PlanStep(d.Id, d.DisplayName, d.Pool.ToString(), s.Priority, candidate?.Model, state, reason, _registry.IsConnected(d.Id), s.Enabled));
        }
        _last.TryGetValue(dataClass, out var last);
        return new RoutingPlan(dataClass.ToString(), _connectivity?.IsOnline ?? true, DemoFallbackEnabled && dataClass != AiDataClass.MemberDerived, steps, last);
    }

    /// <summary>
    /// Public requests: <see cref="FirstProvider"/>, then the other primary and then experimental cloud providers by the administrator's
    /// priority (equal numbers keep the order of the reviewed catalog), then local inference with Ollama first on a tie. Member-derived
    /// requests list the one provider that may serve them first.
    /// </summary>
    private IEnumerable<ProviderDescriptor> Ordered(AiDataClass dataClass, IReadOnlyDictionary<string, EffectiveProviderSettings> settings)
    {
        int Rank(ProviderDescriptor d) => dataClass switch
        {
            AiDataClass.MemberDerived => d.Id == MemberDataProvider ? 0 : 1,
            AiDataClass.MoodText => d.Id == FirstProvider ? 0 : d.Id == MemberDataProvider ? 1 : 2,
            _ => d.Pool switch { AiPool.Primary => d.Id == FirstProvider ? 0 : 1, AiPool.Experimental => 2, _ => 3 },
        };
        static int CatalogPosition(string id)
        {
            for (var i = 0; i < ProviderCatalog.All.Count; i++) if (ProviderCatalog.All[i].Id == id) return i;
            return int.MaxValue;
        }
        return _registry.Descriptors.Where(d => d.Pool != AiPool.None && d.BlockedReason is null && settings.ContainsKey(d.Id))
            .OrderBy(Rank).ThenBy(d => settings[d.Id].Priority).ThenBy(d => d.Id == MemberDataProvider ? 0 : 1).ThenBy(d => CatalogPosition(d.Id)).ThenBy(d => d.Id, StringComparer.Ordinal);
    }

    private (Candidate? Candidate, string? Reason) Evaluate(ProviderDescriptor d, EffectiveProviderSettings s, AiDataClass dataClass, DateOnly today,
        IReadOnlyDictionary<string, IReadOnlyList<string>> localModels)
    {
        (Candidate?, string?) No(string why) => (null, why);
        if (!_registry.TryGetClient(d.Id, out var client)) return No("not configured");
        if (!s.Enabled) return No("disabled");
        var gate = ProviderEligibility.Evaluate(d, dataClass, today, _options.PrivacyEvidenceMaxAgeDays);   // the privacy gate
        if (!gate.Eligible) return No("not allowed for this kind of request: " + gate.Message);
        if (dataClass == AiDataClass.MemberDerived && (d.Id != MemberDataProvider || d.Pool != AiPool.Local))
            return No("not allowed for this kind of request: member data is processed only by Ollama on this machine");
        if (d.Pool != AiPool.Local && _connectivity is { IsOnline: false }) return No("no internet connection");
        var h = _health.Snapshot(d.Id);
        if (h.Status == "paid_blocked") return No("switched off after it reported a charge");
        if (h.AuthDisabled) return No("credentials were rejected");
        if (h.Circuit == CircuitState.Open) return No("cooling down after repeated failures");
        var usable = localModels.TryGetValue(d.Id, out var detected) ? detected : s.Models;
        var model = usable.FirstOrDefault(m => !_unsupported.ContainsKey(d.Id + "|" + m));
        if (model is null) return No("no usable model is configured or installed");
        if (d.FreeModels is { } free && !free.Contains(model, StringComparer.Ordinal)) return No("the model is not on the free list");   // free-only, whatever the settings say
        if (_quota.LimitReason(d.Id, model, s.DailyRequestLimit, s.DailyTokenLimit, s.RequestsPerMinute, s.MonthlyRequestLimit, s.MonthlyTokenLimit) is { } limit) return No(limit);
        return (new Candidate(d, s, model, client), null);
    }

    /// <summary>Paid-usage safeguard: everything here is meant to be free, so a provider that reports a charge is switched off.</summary>
    private async Task BlockIfBilledAsync(ProviderDescriptor d, string model, LlmCompletion completion, CancellationToken ct)
    {
        if (completion.BilledUsd is not > 0) return;
        _health.BlockPaidUsage(d.Id);
        _log.LogEvent("paid_usage_blocked", d.Id, model, "the provider reported a charge; disabled until an administrator re-enables it");
        try { await _settings.SetAsync(d.Id, false, null, null, null, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* the in-memory block above already applies */ }
    }

    /// <summary>
    /// An administrator's connection test: one small, fixed prompt (no member or catalog data) to one provider. The rules of routing
    /// apply: the provider must be connected, enabled, not switched off and inside its limits. It uses one request of the allowance.
    /// </summary>
    public async Task<ProbeResult> ProbeAsync(string providerId, CancellationToken ct = default)
    {
        static ProbeResult No(string why) => new(false, "not_sent", why, null, 0, 0, 0);
        if (!_registry.TryGetDescriptor(providerId, out var d)) return No("Unknown provider.");
        if (!_registry.TryGetClient(d.Id, out var client)) return No("This provider is not connected, so nothing was sent.");
        var settings = await _settings.GetAsync(ct);
        var s = settings[d.Id];
        if (!s.Enabled) return No("Enable the provider first; nothing was sent.");
        var local = await LocalModelsAsync(settings, ct);
        var model = (local.TryGetValue(d.Id, out var detected) ? detected : s.Models).FirstOrDefault(m => d.FreeModels is null || d.FreeModels.Contains(m, StringComparer.Ordinal));
        if (model is null) return No("No usable model is configured or installed; nothing was sent.");
        if (!ProviderEligibility.Evaluate(d, AiDataClass.PublicCatalog, DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime), _options.PrivacyEvidenceMaxAgeDays).Eligible)
            return No("This provider is not approved for any test request; nothing was sent.");
        if (!_health.TryAcquire(d.Id)) return No("The provider is cooling down or was switched off after a failure. Nothing was sent.");
        if (!_quota.TryStartAttempt(d.Id, model, s.DailyRequestLimit, s.DailyTokenLimit, s.RequestsPerMinute, s.MonthlyRequestLimit, s.MonthlyTokenLimit))
        {
            _health.Release(d.Id);
            return No("The provider is rate-limited or its known allowance is used up. Nothing was sent.");
        }

        var request = new RouteRequest(AiCapability.Chat, AiDataClass.PublicCatalog,
            _ => new[] { new LlmMessage("system", "Answer with exactly one JSON object and nothing else."), new LlmMessage("user", "Return this JSON object: {\"ok\": true}") },
            text => JsonReply.TryParse(text, out _));
        var candidate = new Candidate(d, s, model, client);
        var requestId = Guid.NewGuid();
        var sw = Stopwatch.StartNew();
        try
        {
            var done = await client.CompleteAsync(new LlmRequest(model, request.Build(client.MaxPromptChars), 400, s.JsonMode, TimeSpan.FromSeconds(s.TimeoutSeconds)), ct);
            sw.Stop();
            if (!request.IsUsable(done.Text)) throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply could not be used.");
            _health.RecordSuccess(d.Id);
            _quota.RecordSuccess(d.Id, model, done.Usage, done.Quota);
            NoteReportedExhaustion(d.Id, model, done.Quota);
            Record(Row(requestId, 1, d, model, request, "success", "admin_test", null, (int)sw.ElapsedMilliseconds, done.Usage, null, done.UpstreamHost, done.BilledUsd, false,
                _quota.StateLabel(d.Id, model, s.DailyRequestLimit, s.DailyTokenLimit)));
            await BlockIfBilledAsync(d, model, done, ct);
            return new ProbeResult(true, "success", "The provider answered.", model, (int)sw.ElapsedMilliseconds, done.Usage.InputTokens, done.Usage.OutputTokens);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { _health.Release(d.Id); throw; }
        catch (LlmFailureException f)
        {
            sw.Stop();
            ApplyFailure(candidate, f, new HashSet<string>());
            var code = Code(f.Kind);
            Record(Row(requestId, 1, d, model, request, code, "admin_test", null, (int)sw.ElapsedMilliseconds, new LlmUsage(0, 0, false), code, null, null, false, "unknown", f.HttpStatus));
            return new ProbeResult(false, code, f.Message, model, (int)sw.ElapsedMilliseconds, 0, 0);   // client messages carry no body, prompt or key
        }

        void Record(AiUsageRecord row) { row.Capability = "AdminTest"; _log.Log(row); }
    }

    public bool DemoFallbackEnabled => _options.DemoFallbackEnabled ?? true;

    /// <summary>Records that no provider answered while the demo AI is switched off.</summary>
    public void RecordNoProvider(RouteResult result, AiCapability capability) => _log.LogEvent("no_provider", null, null, $"{capability}: {result.StopReason}");

    /// <summary>Records that the demo AI answered because no real provider could. It is shown in the dashboard as a Mock answer, never as a real one.</summary>
    public void RecordMockAnswer(RouteResult result, AiCapability capability, AiDataClass dataClass)
    {
        _log.Log(new AiUsageRecord
        {
            RequestId = result.RequestId, Attempt = result.Attempts.Count + 1, Gateway = "mock", Model = "rule-based", Independence = "independent",
            Capability = capability.ToString(), DataClass = dataClass.ToString(), Outcome = "mock_fallback", SelectionReason = "no real provider answered",
            FallbackReason = result.StopReason, QuotaState = "unknown",
        });
    }

    /// <summary>
    /// For every enabled local provider that can list its installed models, the models to use: the configured one when installed, otherwise the
    /// best installed small model. A provider whose server cannot be asked keeps its configured models (the call then fails and is recorded).
    /// The installed list is cached for 30 seconds; a substitution or a missing model is announced once as an admin event.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> LocalModelsAsync(IReadOnlyDictionary<string, EffectiveProviderSettings> settings, CancellationToken ct)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in _registry.Descriptors)
        {
            if (!_registry.TryGetClient(d.Id, out var client) || client is not IInstalledModelSource source) continue;
            if (!settings.TryGetValue(d.Id, out var s) || !s.Enabled) continue;
            var now = _time.GetUtcNow();
            if (!_installed.TryGetValue(d.Id, out var cached) || now - cached.At > InstalledTtl)
            {
                cached = (now, await source.InstalledModelsAsync(ct));
                _installed[d.Id] = cached;
            }
            if (cached.Installed is null) continue;
            var use = LocalModelChoice.Resolve(s.Models, cached.Installed);
            result[d.Id] = use;
            var wanted = string.Join(',', s.Models);
            var key = d.Id + "|" + wanted + "|" + string.Join(',', use);
            if (_announced.TryAdd(key, 0) && !use.SequenceEqual(s.Models, StringComparer.OrdinalIgnoreCase))
            {
                if (use.Count == 0) _log.LogEvent("no_installed_model", d.Id, wanted, "no suitable model is installed; the local provider is skipped (nothing is downloaded)");
                else _log.LogEvent("model_substituted", d.Id, use[0], $"configured model {wanted} is not installed; using {use[0]}");
            }
        }
        return result;
    }

    private List<Candidate> Candidates(AiDataClass dataClass, IReadOnlyDictionary<string, EffectiveProviderSettings> settings, DateOnly today,
        IReadOnlyDictionary<string, IReadOnlyList<string>> localModels) =>
        Ordered(dataClass, settings).Select(d => Evaluate(d, settings[d.Id], dataClass, today, localModels).Candidate).OfType<Candidate>().ToList();

    private RouteResult Stop(Guid requestId, List<RouteAttempt> attempts, string reason) =>
        new(false, requestId, null, null, null, null, false, attempts, reason);

    /// <summary>The label shown on an answer: it says whether a cloud provider or a model on this machine produced it.</summary>
    private static AiProviderInfo InfoFor(ProviderDescriptor d, string model) =>
        new(d.Id, false, $"{(d.Pool == AiPool.Local ? "Local AI" : "Cloud AI")} · {d.DisplayName} · {model}");

    private static string Code(LlmFailureKind k) => k switch
    {
        LlmFailureKind.RateLimited => "rate_limited", LlmFailureKind.Unavailable => "unavailable", LlmFailureKind.Timeout => "timeout",
        LlmFailureKind.AuthFailed => "auth_failed", LlmFailureKind.InvalidRequest => "invalid_request", LlmFailureKind.UnsupportedModel => "unsupported_model",
        LlmFailureKind.RequestTooLarge => "request_too_large",
        _ => "malformed_output",
    };

    private static AiUsageRecord Row(Guid requestId, int attempt, ProviderDescriptor d, string model, RouteRequest r, string outcome, string selection,
        string? fallbackFrom, int latencyMs, LlmUsage usage, string? errorCode, string? upstream, double? billed, bool cached, string quotaState, int? http = null) => new()
    {
        RequestId = requestId, Attempt = attempt, Gateway = d.Id, UpstreamHost = upstream, Model = model, CapacityGroup = d.CapacityGroup,
        Independence = d.Aggregator ? "shared" : "independent", Capability = r.Capability.ToString(), DataClass = r.DataClass.ToString(),
        Outcome = outcome, HttpStatus = http, InputTokens = usage.InputTokens, OutputTokens = usage.OutputTokens, TokensEstimated = usage.Estimated,
        LatencyMs = latencyMs, ServedFromCache = cached, SelectionReason = selection, FallbackReason = fallbackFrom is null ? null : $"after:{fallbackFrom}",
        ErrorCode = errorCode, QuotaState = quotaState, BilledUsd = billed,
    };
}
