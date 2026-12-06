using Microsoft.Extensions.Logging.Abstractions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The one <see cref="IAIService"/>: a shared safety layer around whichever <see cref="IAIProvider"/> is configured. It owns the
/// rules, so no provider can skip them.
/// <list type="number">
/// <item><b>Before the provider:</b> a cancelled token stops the call; an invalid or missing request raises
/// <see cref="AiRequestException"/> and the provider is never called.</item>
/// <item><b>After the provider:</b> recommendations that are not well-formed, do not point at a candidate that was sent (unknown id
/// or wrong media type), are repeated, break the request's type filter or name a title the member already has are removed.
/// Valid ones keep the provider's order. Counts are capped at what was asked for.</item>
/// <item>Facts the request already determines (how many history entries count, whether the history is sufficient) are taken from the
/// request, not from the provider. Comparison facts (columns, rows, shared genres) are built on the server from the catalog records
/// by <see cref="ComparisonFactsBuilder"/>; from a provider only the summary text is used.</item>
/// <item>A response that cannot be repaired raises <see cref="AiInvalidResponseException"/>.</item>
/// <item>Every response carries the provider's true identity, whatever the provider put in it.</item>
/// </list>
/// Provider failures (<see cref="AiProviderUnavailableException"/>, cancellation) pass through unchanged.
/// </summary>
public sealed class GuardedAIService : IAIService
{
    private readonly IAIProvider _inner;
    private readonly AiProviderInfo _info;
    private readonly ILogger _log;

    public GuardedAIService(IAIProvider inner, ILogger<GuardedAIService>? log = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var info = inner.Provider;
        if (info is null || string.IsNullOrWhiteSpace(info.Name) || string.IsNullOrWhiteSpace(info.Label))
            throw new ArgumentException("An AI provider must identify itself with a name and a label.", nameof(inner));
        _inner = inner;
        _info = info;
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    public AiProviderInfo Provider => _info;

    // ---- 1. mood ----------------------------------------------------------------------------------------------------
    public async Task<MoodIntent> InterpretMoodAsync(string prompt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Reject(AiRules.ValidatePrompt(prompt, AiLimits.MaxPromptLength, "Your request"));
        using var step = Step();
        return AiResponseGuard.CleanIntent(await _inner.InterpretMoodAsync(prompt, ct));
    }

    public async Task<MoodDiscoveryResponse> DiscoverByMoodAsync(MoodDiscoveryRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var req = Checked(request, r => r.Validate());
        using var attribution = AiAttributionScope.Begin();   // a routing provider reports who really answered; plain providers do not
        using var step = Step();
        var raw = await _inner.DiscoverByMoodAsync(req, ct);
        if (raw is null || raw.Recommendations is null) throw AiResponseGuard.Invalid("mood discovery");

        var intent = AiResponseGuard.CleanIntent(raw.Interpretation);
        var recs = AiResponseGuard.CleanRecommendations(raw.Recommendations, req.Candidates, req.Type, null, req.MaxResults);
        return new MoodDiscoveryResponse(attribution.Info ?? _info, intent, recs, NoticeAfterCleaning(raw.Notice, raw.Recommendations.Count, recs.Count, "mood discovery"));
    }

    // ---- 2. personalized ----------------------------------------------------------------------------------------------
    public async Task<PersonalizedResponse> RecommendForUserAsync(PersonalizedRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var req = Checked(request, r => r.Validate());
        using var attribution = AiAttributionScope.Begin();
        using var step = Step();
        var raw = await _inner.RecommendForUserAsync(req, ct);
        if (raw is null || raw.Taste is null || raw.Recommendations is null || raw.Taste.TopGenres is null) throw AiResponseGuard.Invalid("personalized");

        // How much history counts is a fact about the request. The provider cannot claim "enough data" when there is not.
        var signalCount = req.Profile.Signals.Count(s => s.Stars.HasValue || s.Watched);
        var sufficient = signalCount >= AiLimits.MinTasteSignals;
        var topGenres = raw.Taste.TopGenres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct().Take(5).ToList();

        var known = req.Profile.Signals.Select(s => (s.TmdbId, s.MediaType)).ToHashSet();   // never recommend what the member already has
        var recs = sufficient
            ? AiResponseGuard.CleanRecommendations(raw.Recommendations, req.Candidates, null, known, int.MaxValue)
            : Array.Empty<AiRecommendation>();
        // Claims the request does not support (similar members without a hint, a wrong head count, a title or rating the member never gave) are removed.
        recs = AiResponseGuard.RemoveUnsupportedClaims(recs, req).Take(req.MaxResults).ToList();
        var summary = new TasteSummary(signalCount, sufficient, sufficient ? topGenres : Array.Empty<string>());
        var notice = NoticeAfterCleaning(raw.Notice, raw.Recommendations.Count, recs.Count, "personalized");
        if (!sufficient && string.IsNullOrWhiteSpace(raw.Notice))
            notice = $"Rate or complete at least {AiLimits.MinTasteSignals} titles so recommendations can reflect your taste. You have {signalCount} so far.";
        return new PersonalizedResponse(attribution.Info ?? _info, summary, recs, notice);
    }

    // ---- 3. comparison ----------------------------------------------------------------------------------------------
    public async Task<ComparisonResponse> CompareAsync(ComparisonRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var req = Checked(request, r => r.Validate());
        using var attribution = AiAttributionScope.Begin();
        using var step = Step();
        var raw = await _inner.CompareAsync(req, ct);
        if (raw is null || string.IsNullOrWhiteSpace(raw.Summary)) throw AiResponseGuard.Invalid("comparison");

        // Comparison facts are never taken from a provider. The columns, rows and shared genres are rebuilt here from the catalog
        // records (and the community's ratings) in the request, so a provider can write text about them but cannot invent or overwrite
        // a genre, date, runtime or rating (anything it put in those fields is ignored). The compared titles are exactly the requested
        // ones, in order. The provider's text is then checked against those facts: see ComparisonGrounding.
        var facts = ComparisonFactsBuilder.Build(req.Titles, req.Community);
        var checkedText = ComparisonGrounding.Check(raw, req, facts);
        if (checkedText.Removed > 0)
            _log.LogWarning("AI provider {Provider} (comparison): {Removed} statement(s) were removed or replaced because the facts do not support them.", _info.Name, checkedText.Removed);
        return new ComparisonResponse(attribution.Info ?? _info, facts.Columns, facts.Rows, facts.SharedGenres, checkedText.Summary, checkedText.Insights, checkedText.Answer, checkedText.Notice);
    }

    // ---- 4. chat ----------------------------------------------------------------------------------------------------
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var req = Checked(request, r => r.Validate());
        using var attribution = AiAttributionScope.Begin();
        using var step = Step();
        var raw = await _inner.ChatAsync(req, ct);
        if (raw is null || raw.Suggestions is null || string.IsNullOrWhiteSpace(raw.Reply)) throw AiResponseGuard.Invalid("chat");

        var suggestions = AiResponseGuard.CleanRecommendations(raw.Suggestions, req.Candidates, null, null, req.MaxSuggestions);
        LogRemoved("chat", raw.Suggestions.Count, suggestions.Count);
        return new ChatResponse(attribution.Info ?? _info, raw.Reply.Trim(), suggestions);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    /// <summary>Follows one provider call for the waiting message: the demo provider is named at once, a router names whoever it calls.</summary>
    private ProgressStep Step()
    {
        if (_info.IsMock) AiProgress.CallingDemo(); else AiProgress.Idle();
        return new ProgressStep();
    }

    private readonly struct ProgressStep : IDisposable
    {
        public void Dispose() => AiProgress.Idle();
    }

    private static void Reject(string? error)
    {
        if (error is not null) throw new AiRequestException(error);
    }

    /// <summary>Rejects a missing or invalid request with a user-safe <see cref="AiRequestException"/>; otherwise returns it.</summary>
    private static T Checked<T>(T? request, Func<T, string?> validate) where T : class
    {
        if (request is null) throw new AiRequestException("The request is missing.");
        Reject(validate(request));
        return request;
    }

    /// <summary>If cleaning removed everything the provider offered and it gave no explanation, say so instead of showing an empty page.</summary>
    private string? NoticeAfterCleaning(string? providerNotice, int before, int after, string capability)
    {
        LogRemoved(capability, before, after);
        return after == 0 && before > 0 && string.IsNullOrWhiteSpace(providerNotice)
            ? "No valid recommendations could be produced for this request."
            : providerNotice;
    }

    private void LogRemoved(string capability, int before, int after)
    {
        // Counts only: never the prompt, the titles or the member's data.
        if (before > after)
            _log.LogWarning("AI provider {Provider} ({Capability}): {Removed} of {Total} recommendation(s) were removed by the guard.", _info.Name, capability, before - after, before);
    }
}
