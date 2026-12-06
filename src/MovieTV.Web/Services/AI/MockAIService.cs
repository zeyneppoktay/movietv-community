using System.Globalization;
using System.Text.RegularExpressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// DEMO / MOCK provider for development and automated tests. It is NOT a language model and makes no network calls.
/// Everything it returns is computed by fixed rules from the candidates it is given: the same input always yields the same output
/// (no randomness, no clock), and it only builds references to the candidates it was handed.
/// <para>
/// <b>Quality limitation (by design):</b> it does not understand moods or sentences. <see cref="MockMoodRules"/> matches a few
/// keywords (for example "hopeful", "funny", "sci-fi") to genre names, and candidates are ranked by how many of those genres they
/// have plus their TMDB score. Prompts that use none of those words are not understood at all, and titles in the same genre
/// score almost the same. Real mood understanding needs a real language model behind the same <see cref="IAIProvider"/> contract.
/// </para>
/// <para>
/// <b>Personalized recommendations</b> are also rule-based arithmetic, not a model: genre affinity from the member's ratings
/// (<see cref="TasteAffinity"/>), closeness to their own favourite titles, a TMDB quality prior and, when the server supplies them,
/// anonymous similar-members hints. The explanation text is assembled from those facts only.
/// </para>
/// <para>
/// It is a plain <see cref="IAIProvider"/>: it generates demo responses and nothing more. Request validation, candidate grounding
/// and the provider label are enforced for every provider by <see cref="GuardedAIService"/>, which wraps this class, so the mock is
/// not the security boundary and assumes its requests were already validated.
/// </para>
/// </summary>
public sealed class MockAIService : IAIProvider
{
    public static readonly AiProviderInfo Info = new(AiOptions.MockProvider, true, "Demo AI (rule-based mock, no language model)");

    public const string NoSignalNotice =
        "I couldn't tell what you're in the mood for. Try naming a mood or a genre, for example \"funny\", \"something hopeful\" or \"a tense sci-fi series\".";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex Greeting = new(@"^\s*(?:hi|hello|hey|help|what can you do)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public AiProviderInfo Provider => Info;

    // ---- 1. mood ----------------------------------------------------------------------------------------------------
    public Task<MoodIntent> InterpretMoodAsync(string prompt, CancellationToken ct = default) =>
        Run(ct, () => MockMoodRules.Interpret(prompt.Trim()));

    public Task<MoodDiscoveryResponse> DiscoverByMoodAsync(MoodDiscoveryRequest request, CancellationToken ct = default) => Run(ct, () =>
    {
        var intent = MockMoodRules.Interpret(request.Prompt!.Trim());
        var recs = RankByIntent(intent, request.Type ?? intent.Type, request.Candidates, request.MaxResults);
        var notice = intent.IsEmpty ? NoSignalNotice : recs.Count == 0 ? "None of the available titles fit this request." : null;
        return new MoodDiscoveryResponse(Info, intent, recs, notice);
    });

    // ---- 2. personalized ----------------------------------------------------------------------------------------------
    public Task<PersonalizedResponse> RecommendForUserAsync(PersonalizedRequest request, CancellationToken ct = default) =>
        Run(ct, () => Personalize(request));

    private static PersonalizedResponse Personalize(PersonalizedRequest request)
    {
        var profile = request.Profile;
        var signalCount = profile.Signals.Count(s => s.Stars.HasValue || s.Watched);
        if (signalCount < AiLimits.MinTasteSignals)
            return new PersonalizedResponse(Info, new TasteSummary(signalCount, false, Array.Empty<string>()), Array.Empty<AiRecommendation>(),
                $"Rate or complete at least {AiLimits.MinTasteSignals} titles so recommendations can reflect your taste. You have {signalCount} so far.");

        var taste = TasteAffinity.From(profile);
        var topGenres = taste.TopGenres(3);
        var summary = new TasteSummary(signalCount, true, topGenres);
        var hints = (request.Collaborative ?? Array.Empty<CollaborativeHint>()).ToDictionary(h => (h.TmdbId, h.MediaType));
        if (taste.MaxAffinity <= 0 && hints.Count == 0)
            return new PersonalizedResponse(Info, summary, Array.Empty<AiRecommendation>(), "Your ratings don't point to a favourite genre yet. Rate a few titles you loved.");

        var known = profile.Signals.Select(s => (s.TmdbId, s.MediaType)).ToHashSet();   // never recommend what the member already rated, watched or saved
        var scored = new List<(TitleSummary Title, int Score, List<string> Liked, TasteSignal? Anchor, CollaborativeHint? Hint)>();
        foreach (var t in request.Candidates)
        {
            if (known.Contains((t.TmdbId, t.MediaType)) || taste.IsAvoided(t)) continue;
            hints.TryGetValue((t.TmdbId, t.MediaType), out var hint);
            var affinity = taste.AffinityOf(t);
            if (affinity <= 0 && hint is null) continue;            // genre taste or similar members must give a real reason

            // Content score: how much of the member's genre taste the title covers, how close it is to one of their own favourites,
            // and a (vote-count weighted) quality prior. Each part varies per title, so scores spread out instead of clustering.
            var fit = taste.MaxAffinity > 0 ? Math.Clamp(affinity / taste.MaxAffinity, 0, 1) : 0;
            var (nearest, anchor) = taste.NearestLiked(t);
            var content = 0.50 * fit + 0.30 * Math.Clamp(nearest, 0, 1) + 0.20 * TasteAffinity.Quality(t);

            // Collaborative boost: more supporters and more similar supporters lift the score, never above 1, and never lower it.
            var strength = hint is null ? 0 : Math.Clamp(hint.Similarity, 0, 1) * hint.Supporters / (hint.Supporters + 1.5);
            var final = content + (1 - content) * 0.5 * strength;

            var liked = taste.PartsOf(t).Where(g => taste.Weight(g) > 0).OrderByDescending(taste.Weight).ThenBy(g => g, StringComparer.Ordinal).Take(2).ToList();
            scored.Add((t, AiRules.ClampScore(final * 100), liked, nearest > 0 ? anchor : null, hint));
        }

        var recs = scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Title.VoteAverage ?? 0).ThenBy(x => x.Title.TmdbId).ThenBy(x => x.Title.MediaType)
            .Take(request.MaxResults)
            .Select(x => new AiRecommendation(x.Title.TmdbId, x.Title.MediaType, x.Score, ExplainTaste(x.Liked, x.Anchor, x.Hint, profile.FavoriteGenres),
                x.Hint is null ? x.Liked : x.Liked.Append(x.Hint.Supporters == x.Hint.SampleSupporters ? AiSignals.SimilarSampleMembers : AiSignals.SimilarMembers).ToList()))
            .ToList();
        return new PersonalizedResponse(Info, summary, recs, recs.Count == 0 ? "None of the available titles match your taste yet." : null);
    }

    /// <summary>Every clause is a fact from the request: a genre the member leans to, a title they rated, or a similar-members hint that was supplied.</summary>
    private static string ExplainTaste(IReadOnlyList<string> liked, TasteSignal? anchor, CollaborativeHint? hint, IReadOnlyList<string> favourites)
    {
        var parts = new List<string>();
        if (liked.Count > 0)
        {
            var text = $"Matches your taste for {string.Join(" and ", liked)}";
            if (liked.Any(g => favourites.Contains(g, Ci))) text += " (a favourite genre of yours)";
            if (anchor is not null)
                text += anchor.Stars is { } s
                    ? $", like “{anchor.Title}”, which you rated {s.ToString("0.0", Inv)} out of 5"
                    : $", like “{anchor.Title}”, which you watched";
            parts.Add(text + ".");
        }
        if (hint is not null) parts.Add(hint.Supporters == hint.SampleSupporters ? "Demo sample members with similar ratings liked it." : "Members with similar ratings liked it.");   // the numbers are shown separately, built by the server
        return string.Join(" ", parts);
    }

    // ---- 3. comparison ----------------------------------------------------------------------------------------------
    public Task<ComparisonResponse> CompareAsync(ComparisonRequest request, CancellationToken ct = default) =>
        Run(ct, () => MockComparison.Build(request));

    // ---- 4. chat ----------------------------------------------------------------------------------------------------
    public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default) => Run(ct, () =>
    {
        var req = request;
        var message = req.Message!.Trim();

        if (Greeting.IsMatch(message))
            return new ChatResponse(Info,
                "I can suggest titles from the catalog for a mood or a genre. Try \"something funny\" or \"a tense sci-fi series\".", Array.Empty<AiRecommendation>());

        var intent = MockMoodRules.Interpret(message);
        var suggestions = RankByIntent(intent, intent.Type, req.Candidates, req.MaxSuggestions);
        if (suggestions.Count == 0)
            return new ChatResponse(Info,
                intent.IsEmpty ? NoSignalNotice : "None of the titles available right now fit that. Try a different mood or genre.", Array.Empty<AiRecommendation>());

        var byKey = req.Candidates.ToDictionary(c => (c.TmdbId, c.MediaType));
        var names = suggestions.Select(s => byKey[(s.TmdbId, s.MediaType)]).Select(t => t.Year is { } y ? $"{t.Title} ({y})" : t.Title);
        var reply = $"{(suggestions.Count == 1 ? "Here is 1 title" : $"Here are {suggestions.Count} titles")} from the catalog that fit: {string.Join(", ", names)}.";
        return new ChatResponse(Info, reply, suggestions);
    });

    // ---- shared helpers ---------------------------------------------------------------------------------------------
    private static bool HasGenre(TitleSummary t, string wanted) => AiGenres.Has(t, wanted);

    private static IReadOnlyList<AiRecommendation> RankByIntent(MoodIntent intent, MediaType? type, IReadOnlyList<TitleSummary> candidates, int max)
    {
        if (intent.IsEmpty) return Array.Empty<AiRecommendation>();

        var scored = new List<(TitleSummary Title, int Score, List<string> Matched)>();
        foreach (var t in candidates)
        {
            if (type is { } wanted && t.MediaType != wanted) continue;
            if (intent.AvoidGenres.Any(a => HasGenre(t, a))) continue;
            var matched = intent.Genres.Where(g => HasGenre(t, g)).ToList();
            if (matched.Count == 0) continue;                       // only titles that actually fit are returned
            var fit = matched.Count / (double)intent.Genres.Count;
            var quality = t.VoteAverage is { } v ? Math.Clamp(v / 10.0, 0, 1) : 0.5;
            scored.Add((t, AiRules.ClampScore((0.8 * fit + 0.2 * quality) * 100), matched));
        }

        // Fixed tie-breaks (score, then TMDB score, then id, then type) keep the order identical on every run.
        return scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Title.VoteAverage ?? 0).ThenBy(x => x.Title.TmdbId).ThenBy(x => x.Title.MediaType)
            .Take(max)
            .Select(x => new AiRecommendation(x.Title.TmdbId, x.Title.MediaType, x.Score, ExplainMood(intent, x.Matched), x.Matched))
            .ToList();
    }

    private static string ExplainMood(MoodIntent intent, IReadOnlyList<string> matched)
    {
        var mood = intent.Moods.Count > 0 ? $" ({string.Join(", ", intent.Moods)})" : "";
        var direction = intent.Direction is { } d ? $" with a {d.ToLowerInvariant()} direction" : "";
        return $"Fits your request{mood}{direction}: it shares the genre{(matched.Count == 1 ? "" : "s")} {string.Join(", ", matched)}.";
    }

    /// <summary>Runs synchronous work as a completed task: cancellation and failures surface through the task, like a real async provider.</summary>
    private static Task<T> Run<T>(CancellationToken ct, Func<T> work)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        try { return Task.FromResult(work()); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }
}
