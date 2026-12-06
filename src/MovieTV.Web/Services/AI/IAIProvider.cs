using MovieTV.Web.Models.AI;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The contract a concrete AI provider implements (the rule-based mock today, a real model adapter later).
/// <para>
/// A provider is <b>never</b> used directly by the application and deliberately does not implement <see cref="IAIService"/>.
/// It is registered only by <c>AddAiServices</c>, which wraps it in <see cref="GuardedAIService"/>. That wrapper validates every
/// request before the provider sees it and checks everything the provider returns, so the rules cannot be skipped by a new
/// provider that forgets them.
/// </para>
/// <para>
/// Grounding rule: a provider receives only <b>candidates</b> that the catalog layer has already fetched
/// (<c>TitleSummary</c> / <c>TitleDetails</c>). It ranks, scores and explains them and returns references (TMDB id + media type),
/// never titles, posters or ratings of its own. Providers may assume their request was already validated, honour the
/// cancellation token, and report a failure of a remote service with <see cref="AiProviderUnavailableException"/>.
/// </para>
/// </summary>
public interface IAIProvider
{
    /// <summary>Which provider this is. Fixed for the life of the instance; the guard stamps it on every response.</summary>
    AiProviderInfo Provider { get; }

    // ---- 1. Mood & Content Discovery ---------------------------------------------------------------------------------
    /// <summary>Step one: turn the free-text request into catalog filters, so the catalog layer can fetch real candidates.</summary>
    Task<MoodIntent> InterpretMoodAsync(string prompt, CancellationToken ct = default);

    /// <summary>Step two: rank and explain the candidates for the request. Returns only references to the supplied candidates.</summary>
    Task<MoodDiscoveryResponse> DiscoverByMoodAsync(MoodDiscoveryRequest request, CancellationToken ct = default);

    // ---- 2. Personalized Recommendations / Taste Profile Matching ----------------------------------------------------
    Task<PersonalizedResponse> RecommendForUserAsync(PersonalizedRequest request, CancellationToken ct = default);

    // ---- 3. Movie & TV Comparison -----------------------------------------------------------------------------------
    Task<ComparisonResponse> CompareAsync(ComparisonRequest request, CancellationToken ct = default);

    // ---- 4. AI Chat -------------------------------------------------------------------------------------------------
    Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default);
}
