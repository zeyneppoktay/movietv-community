using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The guard that keeps AI output tied to the catalog. Whatever a provider returns, only references to titles the catalog layer
/// supplied survive. The mock applies it to its own output, and any real adapter must too.
/// </summary>
public static class AiGrounding
{
    public static bool IsGrounded(AiRecommendation recommendation, IEnumerable<TitleSummary> candidates) =>
        candidates.Any(c => c.TmdbId == recommendation.TmdbId && c.MediaType == recommendation.MediaType);

    /// <summary>
    /// Joins recommendations with the catalog records they point to. References that are not in the candidate set are dropped
    /// (as in <see cref="RestrictToCandidates"/>), so everything a screen shows for a recommendation comes from the catalog record.
    /// </summary>
    public static IReadOnlyList<GroundedRecommendation> Attach(IEnumerable<AiRecommendation> recommendations, CandidateSet candidates)
    {
        var byKey = new Dictionary<(int, Data.Entities.MediaType), TitleSummary>();
        foreach (var c in candidates.Items) byKey.TryAdd((c.TmdbId, c.MediaType), c);
        return RestrictToCandidates(recommendations, candidates.Items)
            .Select(r => new GroundedRecommendation(r, byKey[(r.TmdbId, r.MediaType)])).ToList();
    }

    /// <summary>Drops references to titles that are not candidates, and repeated references. Keeps the original order.</summary>
    public static IReadOnlyList<AiRecommendation> RestrictToCandidates(IEnumerable<AiRecommendation> recommendations, IEnumerable<TitleSummary> candidates)
    {
        var allowed = candidates.Select(c => (c.TmdbId, c.MediaType)).ToHashSet();
        var seen = new HashSet<(int, Data.Entities.MediaType)>();
        var kept = new List<AiRecommendation>();
        foreach (var r in recommendations)
            if (allowed.Contains((r.TmdbId, r.MediaType)) && seen.Add((r.TmdbId, r.MediaType)))
                kept.Add(r);
        return kept;
    }
}
