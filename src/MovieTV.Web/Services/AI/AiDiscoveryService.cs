using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI.Routing;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// Runs the AI Discovery features end to end, always in the same grounded order:
/// the AI interprets the request, the catalog (<see cref="ICandidateCatalog"/>) supplies real TMDB candidates, the AI ranks and
/// explains only those candidates, and everything shown comes from the catalog records they point to. Controllers call this and
/// never talk to a provider or to TMDB themselves, so the validation and grounding in <see cref="GuardedAIService"/> cannot be bypassed.
/// </summary>
public interface IAiDiscoveryService
{
    /// <summary>Mood &amp; Content Discovery. Throws <see cref="AiRequestException"/> for an invalid request and
    /// <see cref="TmdbUnavailableException"/> when TMDB is down and nothing is cached.</summary>
    Task<MoodResultDto> DiscoverMoodAsync(string userId, string? prompt, MediaType? type, bool hideSeen, CancellationToken ct = default);

    /// <summary>
    /// Personalized Recommendations for the signed-in member: content-based ranking from their own ratings, watch history and
    /// genre preferences, plus collaborative evidence from members with similar ratings. A member with too little history gets a
    /// clearly labelled, non-personalised fallback instead. The user id must come from the authentication cookie.
    /// Throws <see cref="TmdbUnavailableException"/> when TMDB is down and the needed data is not cached.
    /// </summary>
    Task<PersonalizedResultDto> RecommendAsync(string userId, MediaType? type, CancellationToken ct = default);

    /// <summary>
    /// AI Chat: one turn of a conversation. Real catalog candidates are fetched for the message, the assistant answers using only
    /// those, and every suggested title is joined with its catalog record. Nothing is stored: the history comes from the browser.
    /// Throws <see cref="AiRequestException"/> for a blank or too long message, and
    /// <see cref="TmdbUnavailableException"/> when TMDB is down and the needed data is not cached.
    /// </summary>
    Task<ChatResultDto> ChatAsync(string? message, IReadOnlyList<ChatMessage>? history, CancellationToken ct = default);
}

public sealed class AiDiscoveryService : IAiDiscoveryService
{
    /// <summary>
    /// Mood Discovery: a small candidate pool and a short list. The ranking call has to read every candidate and then write a reason for
    /// every title it returns, and on a CPU-only local model that is most of the request's time (measured: 97 s of a 104 s request), so the
    /// pool is the default 15 titles and the list is 6. For you and Chat do NOT share these limits (see below).
    /// </summary>
    public const int MoodCandidateLimit = AiLimits.DefaultCandidateLimit;
    public const int MoodResultLimit = 6;

    /// <summary>Real catalog titles the AI may choose from, and how many it may recommend, for For you (and the candidate pool for Chat). Unchanged.</summary>
    public const int CandidateLimit = AiLimits.WideCandidateLimit;
    public const int ResultLimit = 12;

    private readonly IAIService _ai;
    private readonly ICandidateCatalog _candidates;
    private readonly ICatalogService _catalog;
    private readonly ISeenTitles _seen;
    private readonly TmdbImageUrls _images;
    private readonly ITasteProfileBuilder _profiles;
    private readonly ICollaborativeFilter _collaborative;

    public AiDiscoveryService(IAIService ai, ICandidateCatalog candidates, ICatalogService catalog, ISeenTitles seen, TmdbImageUrls images,
        ITasteProfileBuilder profiles, ICollaborativeFilter collaborative)
    {
        _ai = ai; _candidates = candidates; _catalog = catalog; _seen = seen; _images = images; _profiles = profiles; _collaborative = collaborative;
    }

    /// <summary>Titles shown in the non-personalised fallback, and collaborative titles resolved through the catalog per request.</summary>
    public const int FallbackLimit = 12;
    public const int MaxCollaborativeTitles = 15;

    public async Task<MoodResultDto> DiscoverMoodAsync(string userId, string? prompt, MediaType? type, bool hideSeen, CancellationToken ct = default)
    {
        // The typed mood text of this feature may be sent to Groq (the page says so). Nothing else about the member is.
        using var feature = AiFeatureScope.Begin(AiFeature.MoodDiscovery);

        // 1. The AI turns the request into catalog filters. The shared guard validates the prompt first (blank, too long).
        var intent = await _ai.InterpretMoodAsync(prompt ?? string.Empty, ct);
        var text = prompt!.Trim();

        // 2. Real candidates from the catalog. If nothing was understood there is nothing to search for, so the catalog is not called.
        var set = intent.IsEmpty
            ? new CandidateSet(Array.Empty<TitleSummary>(), _catalog.IsSampleMode ? CatalogSource.Sample : CatalogSource.Tmdb, null)
            : await _candidates.ByGenresAsync(intent.Genres, intent.AvoidGenres, type ?? intent.Type, MoodCandidateLimit, ct);

        // 3. Unseen titles only (optional): leave out what the member has already rated, reviewed or watched.
        var pool = set.Items;
        var hidden = 0;
        if (hideSeen && pool.Count > 0)
        {
            var seen = await _seen.GetAsync(userId, ct);
            pool = pool.Where(t => !seen.Contains((t.TmdbId, t.MediaType))).ToList();
            hidden = set.Items.Count - pool.Count;
        }

        // 4. The AI ranks and explains the candidates. The guard drops anything that is not one of them.
        var response = await _ai.DiscoverByMoodAsync(new MoodDiscoveryRequest(text, type, pool, MoodResultLimit) { PublicCandidates = set.Items }, ct);

        // 5. Join each recommendation with its catalog record: title, poster, year and rating come from TMDB, never from the AI.
        var results = AiGrounding.Attach(response.Recommendations, new CandidateSet(pool, set.Source, set.Notice))
            .Select(g => new AiResultDto(ToCard(g.Title), g.Recommendation.MatchScore, g.Recommendation.Explanation, g.Recommendation.MatchedSignals))
            .ToList();

        var notice = response.Notice;
        if (results.Count == 0 && hidden > 0)
            notice = $"No unseen titles fit this request: {hidden} candidate title{(hidden == 1 ? " was" : "s were")} hidden because you have already rated, reviewed or watched {(hidden == 1 ? "it" : "them")}. " +
                     "Switch off “Hide titles I have already seen” to see them.";

        var i = response.Interpretation;
        return new MoodResultDto(
            new AiProviderDto(response.Provider.Name, response.Provider.IsMock, response.Provider.Label),
            new MoodInterpretationDto(i.Moods, i.Direction, i.Genres, i.AvoidGenres, i.Type?.ToSlug()),
            results, notice, set.Notice, set.Source, set.IsSample, set.Items.Count, hidden);
    }

    // ------------------------------------------------------------------ chat
    /// <summary>Titles the assistant may suggest in one reply.</summary>
    public const int ChatSuggestionLimit = 5;

    public async Task<ChatResultDto> ChatAsync(string? message, IReadOnlyList<ChatMessage>? history, CancellationToken ct = default)
    {
        // 1. Reject a bad message before any catalog work. Earlier turns come from the browser: only the most recent ones are kept and
        //    a runaway text is clipped. The member's own message is never silently shortened: too long is an error.
        var turns = (history ?? Array.Empty<ChatMessage>()).Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Text))
            .TakeLast(AiLimits.MaxChatHistory)
            .Select(m => m with { Text = Clip(m.Text.Trim(), AiLimits.MaxChatMessageLength) })
            .ToList();
        var problem = new ChatRequest(message, turns, Array.Empty<TitleSummary>(), ChatSuggestionLimit).Validate();
        if (problem is not null) throw new AiRequestException(problem);
        var text = message!.Trim();
        using var feature = AiFeatureScope.Begin(AiFeature.Chat);   // chat stays on this machine

        // 2. The assistant reads the message into catalog filters (the interpreter accepts one prompt's worth of text).
        var intent = await _ai.InterpretMoodAsync(Clip(text, AiLimits.MaxPromptLength), ct);

        // 3. Real candidates from the catalog. Nothing understood means nothing to search for, so the catalog is not called.
        var set = intent.IsEmpty
            ? new CandidateSet(Array.Empty<TitleSummary>(), _catalog.IsSampleMode ? CatalogSource.Sample : CatalogSource.Tmdb, null)
            : await _candidates.ByGenresAsync(intent.Genres, intent.AvoidGenres, intent.Type, CandidateLimit, ct);

        // 4. The assistant answers. The shared guard drops any suggestion that is not a candidate and rejects a blank reply.
        var response = await _ai.ChatAsync(new ChatRequest(text, turns, set.Items, ChatSuggestionLimit), ct);

        // 5. Everything shown for a suggested title comes from its catalog record.
        var suggestions = AiGrounding.Attach(response.Suggestions, set)
            .Select(g => new AiResultDto(ToCard(g.Title), g.Recommendation.MatchScore, g.Recommendation.Explanation, g.Recommendation.MatchedSignals))
            .ToList();
        return new ChatResultDto(new AiProviderDto(response.Provider.Name, response.Provider.IsMock, response.Provider.Label),
            response.Reply, suggestions, set.Notice, set.Source, set.IsSample, set.Items.Count);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    // ------------------------------------------------------------------ personalized
    public async Task<PersonalizedResultDto> RecommendAsync(string userId, MediaType? type, CancellationToken ct = default)
    {
        var profile = await _profiles.BuildAsync(userId, ct);
        var input = profile.Input;
        var signalCount = input.Signals.Count(s => s.Stars.HasValue || s.Watched);
        var seen = await _seen.GetAsync(userId, ct);
        var exclude = new HashSet<(int, MediaType)>(seen);
        exclude.UnionWith(profile.Known);   // rated, reviewed, watched AND saved titles: the member already has them

        if (signalCount < AiLimits.MinTasteSignals) return await FallbackAsync(profile, signalCount, type, exclude, ct);

        // 1. What the member leans towards (the same maths the provider ranks with) decides which catalog genres to fetch.
        var taste = TasteAffinity.From(input);
        var topGenres = taste.TopGenres(AiLimits.MaxIntentGenres);

        // 2. Candidates, only from the catalog: popular titles of those genres, plus titles that similar members loved.
        var genreSet = topGenres.Count > 0
            ? await _candidates.ByGenresAsync(topGenres, input.AvoidGenres, type, CandidateLimit, ct)
            : new CandidateSet(Array.Empty<TitleSummary>(), _catalog.IsSampleMode ? CatalogSource.Sample : CatalogSource.Tmdb, null);
        var collaborative = await _collaborative.FindAsync(userId, exclude, ct);

        var merged = new List<TitleSummary>(genreSet.Items);
        var keys = merged.Select(t => (t.TmdbId, t.MediaType)).ToHashSet();
        foreach (var hint in collaborative.Hints.Where(h => type is null || h.MediaType == type).Take(MaxCollaborativeTitles))
        {
            if (keys.Contains((hint.TmdbId, hint.MediaType))) continue;
            TitleDetails? details;
            try { details = await _catalog.GetDetailsAsync(hint.MediaType, hint.TmdbId, ct); }
            catch (TmdbUnavailableException) { continue; }          // a hinted title that cannot be fetched is simply not offered
            // A title the catalog does not know (or knows under another id or type) is not a valid recommendation.
            if (details is null || details.TmdbId != hint.TmdbId || details.MediaType != hint.MediaType) continue;
            merged.Add(details); keys.Add((details.TmdbId, details.MediaType));
        }

        // 3. Unseen titles only, and none with an avoided genre.
        var pool = merged.Where(t => !exclude.Contains((t.TmdbId, t.MediaType)) && !taste.IsAvoided(t)).Take(AiLimits.MaxCandidates).ToList();
        var hidden = merged.Count(t => exclude.Contains((t.TmdbId, t.MediaType)));
        var poolKeys = pool.Select(t => (t.TmdbId, t.MediaType)).ToHashSet();
        var hints = collaborative.Hints.Where(h => poolKeys.Contains((h.TmdbId, h.MediaType))).ToList();

        // 4. The AI ranks and explains; the guard keeps only well-formed, grounded, new titles and unsupported similarity claims out.
        var response = await _ai.RecommendForUserAsync(new PersonalizedRequest(input, pool, ResultLimit, hints), ct);

        // 5. Join with the catalog records. Evidence about similar members comes from the server's hints, never from AI text.
        var hintOf = hints.ToDictionary(h => (h.TmdbId, h.MediaType));
        var set = new CandidateSet(pool, genreSet.Source, genreSet.Notice);
        var items = AiGrounding.Attach(response.Recommendations, set)
            .Select(g => new AiResultDto(ToCard(g.Title), g.Recommendation.MatchScore, g.Recommendation.Explanation, g.Recommendation.MatchedSignals,
                hintOf.TryGetValue((g.Title.TmdbId, g.Title.MediaType), out var h) ? Evidence(h) : null))
            .ToList();

        var usedHints = items.Count(i => i.Evidence is not null);
        // Counts are already privacy-safe (see CollaborativeResult). Fictional members are named as such.
        var who = collaborative.NeighborCount > 0 && collaborative.NeighborCount == collaborative.SampleNeighborCount
            ? (collaborative.NeighborCount == 1 ? "1 demo sample member" : $"{collaborative.NeighborCount} demo sample members")
            : Members(collaborative.NeighborCount);
        var status = collaborative.NeighborCount == 0
            ? "Not enough members with similar ratings were found yet, so these recommendations use your own history only."
            : usedHints == 0
                ? $"{who} with similar ratings found, but none of what they liked is new to you."
                : $"{who} with similar ratings found; their favourites you have not seen are mixed in.";

        // Nothing personal fits (every match was seen, disliked or removed): do not leave the page empty. Show popular titles, clearly labelled.
        IReadOnlyList<TitleCardDto> fallback = Array.Empty<TitleCardDto>();
        string? fallbackReason = null;
        if (items.Count == 0)
        {
            try
            {
                var picks = await PopularPicksAsync(input, type, exclude, ct);
                fallback = picks.Cards;
                if (fallback.Count > 0) fallbackReason = $"We could not find personal matches right now, so here are {picks.Description}. They are not personalised.";
            }
            catch (TmdbUnavailableException) { /* the empty state alone is shown */ }
        }

        return new PersonalizedResultDto(
            new AiProviderDto(response.Provider.Name, response.Provider.IsMock, response.Provider.Label),
            TasteOf(profile, response.Taste.SignalCount, response.Taste.Sufficient, response.Taste.TopGenres),
            new CollaborativeDto(usedHints > 0, collaborative.NeighborCount, collaborative.SampleNeighborCount, status),
            items, fallback, fallbackReason, response.Notice, genreSet.Notice, genreSet.Source, genreSet.IsSample, pool.Count, hidden);
    }

    /// <summary>Too little history: no scores and no personal claims. Popular titles (in the member's favourite genres when they set some) are offered, labelled as not personalised.</summary>
    private async Task<PersonalizedResultDto> FallbackAsync(TasteProfile profile, int signalCount, MediaType? type, ISet<(int, MediaType)> exclude, CancellationToken ct)
    {
        var input = profile.Input;
        // The provider (through the guard) still decides the wording of the notice and whether the history is enough.
        var response = await _ai.RecommendForUserAsync(new PersonalizedRequest(input, Array.Empty<TitleSummary>(), ResultLimit), ct);

        var picks = await PopularPicksAsync(input, type, exclude, ct);
        var reason = $"You have {signalCount} rated or watched title{(signalCount == 1 ? "" : "s")}; at least {AiLimits.MinTasteSignals} are needed for personal recommendations. " +
                     $"Until then, here are {picks.Description}. They are not personalised.";
        return new PersonalizedResultDto(
            new AiProviderDto(response.Provider.Name, response.Provider.IsMock, response.Provider.Label),
            TasteOf(profile, signalCount, false, Array.Empty<string>()),
            new CollaborativeDto(false, 0, 0, "Similar members are only used once you have rated enough titles."),
            Array.Empty<AiResultDto>(), picks.Cards, reason, response.Notice, picks.Set.Notice, picks.Set.Source, picks.Set.IsSample, picks.Set.Items.Count, picks.Hidden);
    }

    private sealed record Picks(IReadOnlyList<TitleCardDto> Cards, string Description, CandidateSet Set, int Hidden);

    /// <summary>Popular titles the member has not seen: in their favourite genres when they saved some (never an avoided one), otherwise TMDB's most popular.</summary>
    private async Task<Picks> PopularPicksAsync(TasteProfileInput input, MediaType? type, ISet<(int, MediaType)> exclude, CancellationToken ct)
    {
        var favourites = input.FavoriteGenres.Where(g => !input.AvoidGenres.Contains(g, StringComparer.OrdinalIgnoreCase)).Take(AiLimits.MaxIntentGenres).ToList();
        var set = favourites.Count > 0
            ? await _candidates.ByGenresAsync(favourites, input.AvoidGenres, type, FallbackLimit * 2, ct)
            : await _candidates.PopularAsync(type, input.AvoidGenres, FallbackLimit * 2, ct);
        var unseen = set.Items.Where(t => !exclude.Contains((t.TmdbId, t.MediaType))).ToList();
        var description = favourites.Count > 0 ? $"popular titles in your favourite genres ({string.Join(", ", favourites)})" : "popular titles on TMDB";
        return new Picks(unseen.Take(FallbackLimit).Select(ToCard).ToList(), description, set, set.Items.Count - unseen.Count);
    }

    private static TasteDto TasteOf(TasteProfile p, int signalCount, bool sufficient, IReadOnlyList<string> topGenres) =>
        new(signalCount, sufficient, p.RatedCount, p.WatchedCount, p.PlannedCount, p.ReviewedCount, topGenres, p.Input.FavoriteGenres, p.Input.AvoidGenres);

    private static string Members(int n) => n == 1 ? "1 member" : $"{n} members";

    /// <summary>The facts behind a similar-members reason, written by the server from the hint (counts only, no identities).</summary>
    private static string Evidence(CollaborativeHint h)
    {
        // Only fictional members support it: say so plainly. (The data layer guarantees a hint never carries exactly one REAL member,
        // and PersonalizedRequest rejects one that does, so a lone real member can never be described here.)
        if (h.SampleSupporters == h.Supporters)
            return $"{(h.Supporters == 1 ? "1 demo sample member" : $"{h.Supporters} demo sample members")} with similar ratings rated this 4 stars or more.";
        var text = $"{Members(h.Supporters)} with similar ratings rated this 4 stars or more";
        if (h.SampleSupporters > 0) text += $" ({h.SampleSupporters} of them demo sample members)";
        return text + ".";
    }

    /// <summary>The same card the Browse API returns, so every page shows a title the same way.</summary>
    private TitleCardDto ToCard(TitleSummary t) => AiCards.ToCard(t, _images);
}
