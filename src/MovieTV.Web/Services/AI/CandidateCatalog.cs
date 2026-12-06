using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The only source of candidate titles and factual title data for AI Discovery. It sits on <see cref="ICatalogService"/>, so it
/// reuses the existing TMDB client, its response cache (and stale-cache fallback on outages) and its labelled sample mode, and adds
/// no TMDB access of its own.
/// <para>
/// Nothing in here accepts a title or an id from an AI: an AI only ever sees what this returns and may only point back at it
/// (see <see cref="AiGrounding"/>). Results are real catalog records, unique per (TMDB id, media type), in a deterministic order,
/// and capped. Failure behaviour: invalid input raises <see cref="AiRequestException"/>; when TMDB is down and nothing is cached,
/// <see cref="TmdbUnavailableException"/> propagates (as it does for Browse) and no partial or invented data is returned; with no
/// token configured the catalog's sample data is returned and clearly marked (<see cref="CandidateSet.IsSample"/>).
/// </para>
/// </summary>
public interface ICandidateCatalog
{
    /// <summary>Candidates for a free-text title search, in the catalog's relevance order. <paramref name="type"/> null means films and TV.</summary>
    Task<CandidateSet> SearchAsync(string? query, MediaType? type, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default);

    /// <summary>
    /// Candidates for interpreted filters (for example from a mood request): popular titles of the wanted genres, titles that fit
    /// more of the wanted genres first, titles with an avoided genre removed.
    /// </summary>
    Task<CandidateSet> ByGenresAsync(IReadOnlyList<string>? genres, IReadOnlyList<string>? avoidGenres, MediaType? type,
        int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default);

    /// <summary>
    /// TMDB's most popular titles (optionally of one media type) without the avoided genres: the non-personalised fallback for
    /// members who have not rated enough titles yet.
    /// </summary>
    Task<CandidateSet> PopularAsync(MediaType? type, IReadOnlyList<string>? avoidGenres, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default);

    /// <summary>
    /// A comparison request whose titles are full catalog records, in the requested order. The facts that will be shown in a
    /// comparison come from these records, never from an AI (see <see cref="ComparisonFactsBuilder"/>).
    /// </summary>
    Task<ComparisonRequest> BuildComparisonRequestAsync(IReadOnlyList<CandidateRef>? titles, CancellationToken ct = default);
}

public sealed class CandidateCatalog : ICandidateCatalog
{
    private readonly ICatalogService _catalog;

    public CandidateCatalog(ICatalogService catalog) => _catalog = catalog;

    // ------------------------------------------------------------------ search
    public async Task<CandidateSet> SearchAsync(string? query, MediaType? type, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var text = query?.Trim() ?? string.Empty;
        if (text.Length == 0) throw new AiRequestException("Enter a title to search for.");
        CheckLimit(limit);

        var found = await CollectAsync(page => Query(text, type, null, page), type, limit, ct);
        return new CandidateSet(found.Items, found.Source, found.Notice ?? (found.Items.Count == 0 ? "No titles in the catalog matched this search." : null));
    }

    // ------------------------------------------------------------------ genres (mood intents)
    public async Task<CandidateSet> ByGenresAsync(IReadOnlyList<string>? genres, IReadOnlyList<string>? avoidGenres, MediaType? type,
        int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CheckLimit(limit);
        var avoid = Canonical(avoidGenres);
        var wanted = Canonical(genres).Where(g => !avoid.Contains(g)).Take(AiLimits.MaxIntentGenres).ToList();
        if (wanted.Count == 0) throw new AiRequestException("Choose at least one genre to look for.");

        // One catalog query per wanted genre (TMDB filters one genre at a time here), then a deterministic merge: first seen wins.
        var merged = new List<TitleSummary>();
        var seen = new HashSet<(int, MediaType)>();
        var source = CatalogSource.Tmdb;
        string? notice = null;
        foreach (var genre in wanted)
        {
            var found = await CollectAsync(page => Query(null, type, genre, page), type, limit, ct);
            source = found.Source;
            notice ??= found.Notice;
            foreach (var t in found.Items)
                if (seen.Add((t.TmdbId, t.MediaType))) merged.Add(t);
        }

        // Titles fitting more of the wanted genres come first; ties keep the order in which the catalog returned them.
        var ranked = merged
            .Where(t => !avoid.Any(a => AiGenres.Has(t, a)))
            .Select((t, index) => (Title: t, Index: index, Hits: wanted.Count(g => AiGenres.Has(t, g))))
            .OrderByDescending(x => x.Hits).ThenBy(x => x.Index)
            .Take(limit).Select(x => x.Title).ToList();
        return new CandidateSet(ranked, source, notice ?? (ranked.Count == 0 ? "No titles in the catalog matched these genres." : null));
    }

    // ------------------------------------------------------------------ popular (fallback)
    public async Task<CandidateSet> PopularAsync(MediaType? type, IReadOnlyList<string>? avoidGenres, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CheckLimit(limit);
        var avoid = Canonical(avoidGenres);
        var found = await CollectAsync(page => Query(null, type, null, page), type, limit * 2, ct);   // TMDB's own popularity order
        var items = found.Items.Where(t => !avoid.Any(a => AiGenres.Has(t, a))).Take(limit).ToList();
        return new CandidateSet(items, found.Source, found.Notice ?? (items.Count == 0 ? "No popular titles are available right now." : null));
    }

    // ------------------------------------------------------------------ comparison
    public async Task<ComparisonRequest> BuildComparisonRequestAsync(IReadOnlyList<CandidateRef>? titles, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (titles is null || titles.Count < AiLimits.MinCompareTitles || titles.Count > AiLimits.MaxCompareTitles)
            throw new AiRequestException($"Compare from {AiLimits.MinCompareTitles} to {AiLimits.MaxCompareTitles} titles.");

        var seen = new HashSet<(int, MediaType)>();
        foreach (var r in titles)
        {
            if (r is null || r.TmdbId <= 0 || !Enum.IsDefined(r.MediaType)) throw new AiRequestException("Every title needs a TMDB id and a type.");
            if (!seen.Add((r.TmdbId, r.MediaType))) throw new AiRequestException("Each title can be compared only once.");
        }
        // Films are compared with films and series with series: runtime, seasons, networks and budget mean different things across the two.
        if (titles.Select(r => r.MediaType).Distinct().Count() > 1) throw new AiRequestException("Compare films with films, or TV series with TV series.");

        var details = new List<TitleDetails>();
        foreach (var r in titles)     // in the requested order, one at a time: deterministic, and every lookup goes through the catalog cache
        {
            ct.ThrowIfCancellationRequested();
            var d = await _catalog.GetDetailsAsync(r.MediaType, r.TmdbId, ct);
            // A record that is missing, or that is not the one asked for, is "not found": the catalog has no such title.
            if (d is null || d.TmdbId != r.TmdbId || d.MediaType != r.MediaType)
                throw new AiRequestException($"The {r.MediaType.Noun()} with TMDB id {r.TmdbId} was not found in the catalog.");
            details.Add(d);
        }
        return new ComparisonRequest(details);
    }

    // ------------------------------------------------------------------ helpers
    private sealed record Collected(List<TitleSummary> Items, string Source, string? Notice);

    /// <summary>Reads catalog pages until <paramref name="limit"/> usable, distinct titles are found or the results run out.</summary>
    private async Task<Collected> CollectAsync(Func<int, BrowseQuery> query, MediaType? type, int limit, CancellationToken ct)
    {
        var items = new List<TitleSummary>();
        var seen = new HashSet<(int, MediaType)>();
        var source = CatalogSource.Tmdb;
        string? notice = null;

        for (var page = 1; page <= AiLimits.MaxCandidatePages && items.Count < limit; page++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await _catalog.BrowseAsync(query(page), ct);   // TmdbUnavailableException propagates
            if (result is null) break;
            source = result.Source;
            notice ??= result.Notice;

            var rows = result.Result?.Items;
            foreach (var t in rows ?? Array.Empty<TitleSummary>())
            {
                if (!IsUsable(t, type) || !seen.Add((t.TmdbId, t.MediaType))) continue;   // invalid, wrong type or already seen
                items.Add(t);
                if (items.Count == limit) break;
            }
            if (rows is null || rows.Count == 0 || page >= result.Result!.TotalPages) break;
        }
        return new Collected(items, source, notice);
    }

    /// <summary>A usable candidate is a real record: a positive TMDB id, a title and a defined media type (and the type that was asked for).</summary>
    private static bool IsUsable(TitleSummary? t, MediaType? type) =>
        t is not null && t.TmdbId > 0 && !string.IsNullOrWhiteSpace(t.Title) && Enum.IsDefined(t.MediaType) && (type is null || t.MediaType == type);

    private static BrowseQuery Query(string? text, MediaType? type, string? genre, int page)
    {
        if (!BrowseQuery.TryCreate(text, type?.ToSlug(), genre, null, null, text is null ? "popular" : "relevance", page, out var query, out var error))
            throw new AiRequestException(error ?? "That search is not valid.");
        return query;
    }

    private static void CheckLimit(int limit)
    {
        if (limit is < 1 or > AiLimits.MaxCandidates)
            throw new AiRequestException($"The number of candidate titles must be from 1 to {AiLimits.MaxCandidates}.");
    }

    /// <summary>Genre names in the catalog's spelling, without repeats. An unknown genre is an invalid request, not silently ignored.</summary>
    private static List<string> Canonical(IReadOnlyList<string>? names)
    {
        var result = new List<string>();
        foreach (var n in names ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(n)) continue;
            var g = GenreMap.UiGenres.FirstOrDefault(x => x.Equals(n.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new AiRequestException($"Unknown genre “{n.Trim()}”.");
            if (!result.Contains(g)) result.Add(g);
        }
        return result;
    }
}
