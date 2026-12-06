using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// Content-based taste maths, shared by the server (to choose which catalog genres to fetch candidates for) and by the rule-based
/// provider (to rank them), so both always agree. Pure, deterministic, no I/O.
/// <para>
/// Genre affinity: a rating above 3 stars pulls a genre up and below 3 pushes it down (rating - 3); a watched title without a rating
/// counts +0.5 and a saved or in-progress one +0.25; a written review adds +0.25 to a positive signal; a favourite genre is a plain +1.
/// TMDB's paired TV genres ("Sci-Fi &amp; Fantasy") count as both parts.
/// </para>
/// </summary>
public sealed class TasteAffinity
{
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, double> _weights;

    private TasteAffinity(Dictionary<string, double> weights, TasteProfileInput profile)
    {
        _weights = weights; Profile = profile;
        MaxAffinity = weights.Values.Where(v => v > 0).OrderByDescending(v => v).Take(3).Sum();
    }

    public TasteProfileInput Profile { get; }

    /// <summary>The three strongest positive genre weights added together: the yardstick a title's affinity is compared with.</summary>
    public double MaxAffinity { get; }

    public static TasteAffinity From(TasteProfileInput profile)
    {
        var weights = new Dictionary<string, double>(Ci);
        void Add(string genre, double w) => weights[genre] = weights.GetValueOrDefault(genre) + w;
        foreach (var s in profile.Signals)
        {
            var w = s.Stars is { } stars ? stars - 3.0 : s.Watched ? 0.5 : 0.25;
            if (s.HasReview && w > 0) w += 0.25;
            foreach (var g in s.Genres.SelectMany(AiGenres.Parts).Distinct(Ci)) Add(g, w);
        }
        foreach (var g in profile.FavoriteGenres.Where(g => !string.IsNullOrWhiteSpace(g))) Add(g.Trim(), 1.0);
        return new TasteAffinity(weights, profile);
    }

    public double Weight(string genre) => _weights.GetValueOrDefault(genre);

    /// <summary>Genres the member leans towards, strongest first (ties by name), at most <paramref name="count"/>.</summary>
    public IReadOnlyList<string> TopGenres(int count) =>
        _weights.Where(w => w.Value > 0).OrderByDescending(w => w.Value).ThenBy(w => w.Key, StringComparer.Ordinal).Take(count).Select(w => w.Key).ToList();

    public IEnumerable<string> PartsOf(TitleSummary t) => t.Genres.SelectMany(AiGenres.Parts).Distinct(Ci);

    /// <summary>True when the title has a genre the member asked to avoid.</summary>
    public bool IsAvoided(TitleSummary t)
    {
        var parts = PartsOf(t).ToList();
        return Profile.AvoidGenres.Any(a => !string.IsNullOrWhiteSpace(a) && parts.Contains(a.Trim(), Ci));
    }

    /// <summary>Sum of the member's weights over the title's genres (negative when it leans on genres they rated low).</summary>
    public double AffinityOf(TitleSummary t) => PartsOf(t).Sum(Weight);

    /// <summary>
    /// The member's own title that this one most resembles: among titles they rated 4 stars or more (or watched, unrated), the one
    /// with the largest genre overlap (Jaccard). Returns the overlap 0-1, weighted by how much they liked it, and the title it came from.
    /// Only real overlap counts, so the result can be used as a truthful "because you liked ..." anchor.
    /// </summary>
    public (double Similarity, TasteSignal? Anchor) NearestLiked(TitleSummary t)
    {
        var mine = PartsOf(t).ToHashSet(Ci);
        double best = 0; TasteSignal? anchor = null;
        foreach (var s in Profile.Signals)
        {
            var liking = s.Stars is { } st ? (st >= 4 ? (st - 3) / 2.0 : 0) : s.Watched ? 0.5 : 0;   // 4 stars = 0.5, 5 stars = 1
            if (liking <= 0) continue;
            var theirs = s.Genres.SelectMany(AiGenres.Parts).ToHashSet(Ci);
            var shared = mine.Intersect(theirs, Ci).Count();
            if (shared == 0) continue;
            var jaccard = shared / (double)(mine.Count + theirs.Count - shared);
            var value = jaccard * liking;
            if (value > best || (value == best && anchor is not null && s.TmdbId < anchor.TmdbId)) { best = value; anchor = s; }
        }
        return (best, anchor);
    }

    /// <summary>Quality prior from the TMDB score, trusted more when many people voted (a 9.0 from 3 votes counts as nearly neutral).</summary>
    public static double Quality(TitleSummary t)
    {
        var score = t.VoteAverage is { } v ? Math.Clamp(v / 10.0, 0, 1) : 0.5;
        var confidence = t.VoteCount is { } n and > 0 ? Math.Min(1.0, Math.Log10(n + 1) / 3.5) : 0.0;
        return confidence * score + (1 - confidence) * 0.5;
    }
}
