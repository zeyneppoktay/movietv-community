using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.Matching;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// What the similar-members search found. It holds aggregates only: no member id, name or individual rating, and the counts obey the
/// privacy threshold (<see cref="AiLimits.MinRealSupporters"/>): when fewer than that many REAL members resemble the member, those real
/// members are not counted at all, so a count can never reveal that exactly one particular real person exists.
/// </summary>
/// <param name="NeighborCount">How many members' rating patterns resemble the member's (real and sample, or only sample below the threshold).</param>
/// <param name="SampleNeighborCount">How many of them are fictional demo members (flagged IsSample).</param>
public record CollaborativeResult(int NeighborCount, int SampleNeighborCount, IReadOnlyList<CollaborativeHint> Hints)
{
    public static CollaborativeResult None { get; } = new(0, 0, Array.Empty<CollaborativeHint>());
}

/// <summary>
/// Collaborative filtering over the community's star ratings: finds members whose ratings resemble the current member's and
/// returns the titles those members loved that the current member has not seen. Read-only; the caller supplies the user id from the
/// authentication cookie and gets back only anonymous aggregates.
/// </summary>
public interface ICollaborativeFilter
{
    /// <param name="exclude">Titles the member has already seen or saved: never returned as hints.</param>
    Task<CollaborativeResult> FindAsync(string userId, IReadOnlySet<(int TmdbId, MediaType MediaType)> exclude, CancellationToken ct = default);
}

/// <summary>
/// User-based collaborative filtering, built for sparse data:
/// <list type="bullet">
/// <item><b>Similarity</b> between two members is the cosine of their ratings centred on 3 stars (the neutral point), over the titles
/// both rated, multiplied by <c>n / (n + 2)</c> where n is the number of shared titles. Two members who agree on 2 titles are
/// therefore trusted much less than two who agree on 8. Ratings of exactly 3 stars carry no direction, so a pair with no
/// non-neutral overlap has no similarity.</item>
/// <item>A member is a <b>neighbour</b> with at least <see cref="MinOverlap"/> shared titles and a similarity of at least
/// <see cref="MinSimilarity"/>; the <see cref="MaxNeighbors"/> most similar are kept (ties by id, so the result is stable).</item>
/// <item>A <b>hint</b> is a title the member has not seen that neighbours rated <see cref="LikedStars"/> or more, with the number of such
/// neighbours and their average similarity. <b>Privacy:</b> it exists only if at least <see cref="AiLimits.MinRealSupporters"/> distinct
/// REAL members support it. With fewer, only fictional sample members are counted (and labelled as such); with none of those either,
/// there is no hint and the title is explained from the member's own preferences.</item>
/// </list>
/// With too little data (fewer than <see cref="MinOverlap"/> rated titles, or nobody similar) the result is empty and the caller falls
/// back to content-based ranking. Nothing here calls TMDB: hints are ids, which the caller must resolve through the catalog.
/// </summary>
public sealed class CollaborativeFilter : ICollaborativeFilter
{
    public const int MinOverlap = 2;
    public const double MinSimilarity = 0.25;
    public const int MaxNeighbors = 20;
    public const int MaxHints = 30;
    public const double LikedStars = 4.0;
    private const int MaxOwnRatings = 200;

    private readonly AppDbContext _db;

    public CollaborativeFilter(AppDbContext db) => _db = db;

    public async Task<CollaborativeResult> FindAsync(string userId, IReadOnlySet<(int TmdbId, MediaType MediaType)> exclude, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(userId)) return CollaborativeResult.None;

        var mine = await _db.Ratings.AsNoTracking().Where(r => r.UserId == userId)
            .OrderByDescending(r => r.UpdatedUtc).ThenBy(r => r.TmdbId).Take(MaxOwnRatings)
            .Select(r => new { r.TmdbId, r.MediaType, r.Stars }).ToListAsync(ct);
        if (mine.Count < MinOverlap) return CollaborativeResult.None;
        var myStars = mine.ToDictionary(r => (r.TmdbId, r.MediaType), r => r.Stars);
        var myIds = myStars.Keys.Select(k => k.TmdbId).Distinct().ToList();

        // Only ratings on titles the member also rated can create similarity, so only those rows are read.
        var shared = await _db.Ratings.AsNoTracking().Where(r => r.UserId != userId && myIds.Contains(r.TmdbId))
            .Select(r => new { r.UserId, r.TmdbId, r.MediaType, r.Stars, r.User.IsSample }).ToListAsync(ct);

        var neighbors = new List<(string UserId, double Similarity, bool IsSample)>();
        foreach (var group in shared.GroupBy(r => r.UserId))
        {
            var pairs = new List<(double Mine, double Theirs)>();
            foreach (var r in group)
            {
                if (!myStars.TryGetValue((r.TmdbId, r.MediaType), out var a)) continue;   // same id, other media type: not the same title
                pairs.Add((a, r.Stars));
            }
            var taste = TasteSimilarity.Compute(pairs);   // the one shared formula (also used by member matching)
            if (taste.SharedCount < MinOverlap || taste.Shrunk is not { } similarity) continue;
            if (similarity >= MinSimilarity) neighbors.Add((group.Key, similarity, group.First().IsSample));
        }
        if (neighbors.Count == 0) return CollaborativeResult.None;

        var top = neighbors.OrderByDescending(n => n.Similarity).ThenBy(n => n.UserId, StringComparer.Ordinal).Take(MaxNeighbors).ToList();
        var similarityOf = top.ToDictionary(n => n.UserId, n => n.Similarity);
        var sampleOf = top.ToDictionary(n => n.UserId, n => n.IsSample);
        var neighborIds = similarityOf.Keys.ToList();

        var liked = await _db.Ratings.AsNoTracking().Where(r => neighborIds.Contains(r.UserId) && r.Stars >= LikedStars)
            .Select(r => new { r.UserId, r.TmdbId, r.MediaType }).ToListAsync(ct);

        var hints = liked
            .Where(r => !myStars.ContainsKey((r.TmdbId, r.MediaType)) && !exclude.Contains((r.TmdbId, r.MediaType)))
            .GroupBy(r => (r.TmdbId, r.MediaType))
            .Select(g =>
            {
                var supporters = g.Select(r => r.UserId).Distinct().ToList();            // distinct members, however many ratings
                var real = supporters.Where(u => !sampleOf[u]).ToList();
                var sample = supporters.Where(u => sampleOf[u]).ToList();
                // Privacy threshold: real members are used only in a group of at least MinRealSupporters. Below it, only fictional
                // sample members may back the title; if there are none, no hint exists at all.
                var used = real.Count >= AiLimits.MinRealSupporters ? supporters : sample;
                if (used.Count == 0) return null;
                var avg = used.Average(u => similarityOf[u]);
                return new CollaborativeHint(g.Key.TmdbId, g.Key.MediaType, used.Count, Math.Clamp(avg, 0.01, 1.0), used.Count(u => sampleOf[u]));
            })
            .Where(h => h is not null).Select(h => h!)
            .OrderByDescending(h => h.Supporters * h.Similarity).ThenBy(h => h.TmdbId).ThenBy(h => h.MediaType)
            .Take(MaxHints).ToList();

        // Reported counts follow the same rule: below the threshold the real neighbours are not counted (or revealed) at all.
        var realNeighbors = top.Count(n => !n.IsSample);
        var sampleNeighbors = top.Count(n => n.IsSample);
        return realNeighbors >= AiLimits.MinRealSupporters
            ? new CollaborativeResult(top.Count, sampleNeighbors, hints)
            : new CollaborativeResult(sampleNeighbors, sampleNeighbors, hints);
    }
}
