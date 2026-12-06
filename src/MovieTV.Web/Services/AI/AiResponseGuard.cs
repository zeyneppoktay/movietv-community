using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The provider-independent output rules applied by <see cref="GuardedAIService"/>. Individual bad items are removed;
/// a structurally broken response throws <see cref="AiInvalidResponseException"/>.
/// </summary>
internal static class AiResponseGuard
{
    public static AiInvalidResponseException Invalid(string what) =>
        new($"The AI provider returned an invalid {what} response.");

    /// <summary>A recommendation the contract allows: a real id and type, a score from 0 to 100, an explanation, a signals list.</summary>
    public static bool IsWellFormed([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] AiRecommendation? r) =>
        r is not null
        && r.TmdbId > 0
        && Enum.IsDefined(r.MediaType)
        && r.MatchScore is >= 0 and <= 100
        && !string.IsNullOrWhiteSpace(r.Explanation)
        && r.MatchedSignals is not null;

    /// <summary>
    /// Keeps only well-formed recommendations that point at a supplied candidate, in the provider's original order, without repeats
    /// (the first occurrence wins), optionally restricted to one media type and excluding titles the caller does not want
    /// (for example ones the member already has). Stops at <paramref name="max"/>.
    /// </summary>
    public static IReadOnlyList<AiRecommendation> CleanRecommendations(
        IEnumerable<AiRecommendation?> raw, IEnumerable<TitleSummary> candidates, MediaType? onlyType, ISet<(int, MediaType)>? exclude, int max)
    {
        var plausible = raw.Where(r => IsWellFormed(r)
                                       && (onlyType is null || r!.MediaType == onlyType)
                                       && (exclude is null || !exclude.Contains((r!.TmdbId, r.MediaType))))
            .Select(r => r!);
        return AiGrounding.RestrictToCandidates(plausible, candidates).Take(max).ToList();
    }

    private const System.Text.RegularExpressions.RegexOptions Opts = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);
    private static readonly System.Text.RegularExpressions.Regex SimilarityClaim = new(
        @"similar\s+(?:members?|users?|viewers?|people|ratings)|(?:members?|users?|viewers?|people)\s+(?:with|who)\s+similar", Opts, Limit);
    /// <summary>A stated head count: "2 members", "3 similar users", "5 other people".</summary>
    private static readonly System.Text.RegularExpressions.Regex CountClaim = new(
        @"(\d+)\s+(?:(?:other|similar|demo|sample)\s+)*(?:members?|users?|viewers?|people)", Opts, Limit);
    private static readonly System.Text.RegularExpressions.Regex QuotedTitle = new(@"[“""]([^”""]{1,200})[”""]", Opts, Limit);
    private static readonly System.Text.RegularExpressions.Regex RatedClaim = new(
        @"[“""]([^”""]{1,200})[”""],?\s+which\s+you\s+rated\s+(\d(?:\.\d)?)\s+out\s+of\s+5", Opts, Limit);

    /// <summary>
    /// Personalized explanations may state only what the request itself supports. A recommendation is removed when its text or signals:
    /// <list type="bullet">
    /// <item>claim similar members for a title that has no server-computed <see cref="CollaborativeHint"/>;</item>
    /// <item>state a head count ("3 members") that differs from the hint's supporter count;</item>
    /// <item>quote a title that is neither one the member interacted with nor the recommended title itself;</item>
    /// <item>say the member rated a title a number of stars other than what they really gave it.</item>
    /// </list>
    /// Everything else, including explanations that make none of these claims, is kept in the provider's order.
    /// </summary>
    public static IReadOnlyList<AiRecommendation> RemoveUnsupportedClaims(IReadOnlyList<AiRecommendation> recs, PersonalizedRequest request)
    {
        var hints = (request.Collaborative ?? Array.Empty<CollaborativeHint>()).ToDictionary(h => (h.TmdbId, h.MediaType));
        var mine = request.Profile.Signals.GroupBy(s => s.Title.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var candidateTitle = request.Candidates.ToDictionary(c => (c.TmdbId, c.MediaType), c => c.Title.Trim());

        bool Supported(AiRecommendation r)
        {
            hints.TryGetValue((r.TmdbId, r.MediaType), out var hint);
            var claimsSimilar = SimilarityClaim.IsMatch(r.Explanation) || r.MatchedSignals.Any(s => SimilarityClaim.IsMatch(s) || s.Equals(AiSignals.SimilarMembers, StringComparison.OrdinalIgnoreCase) || s.Equals(AiSignals.SimilarSampleMembers, StringComparison.OrdinalIgnoreCase));
            if (claimsSimilar && hint is null) return false;

            foreach (System.Text.RegularExpressions.Match m in CountClaim.Matches(r.Explanation))
                if (hint is null || int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) != hint.Supporters) return false;

            foreach (System.Text.RegularExpressions.Match m in QuotedTitle.Matches(r.Explanation))
            {
                var name = m.Groups[1].Value.Trim();
                var own = candidateTitle.TryGetValue((r.TmdbId, r.MediaType), out var t) && t.Equals(name, StringComparison.OrdinalIgnoreCase);
                if (!own && !mine.ContainsKey(name)) return false;               // a title the member never interacted with
            }
            foreach (System.Text.RegularExpressions.Match m in RatedClaim.Matches(r.Explanation))
            {
                if (!mine.TryGetValue(m.Groups[1].Value.Trim(), out var s) || s.Stars is not { } stars) return false;   // "rated" a title they did not rate
                if (Math.Abs(stars - double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) > 0.001) return false;
            }
            return true;
        }
        return recs.Where(Supported).ToList();
    }

    /// <summary>
    /// Catalog filters must be usable by the catalog layer: only known genre names (canonical spelling), no repeats, no genre that is
    /// both wanted and avoided. Null lists or a null intent mean a broken provider.
    /// </summary>
    public static MoodIntent CleanIntent(MoodIntent? raw)
    {
        if (raw is null || raw.Moods is null || raw.Genres is null || raw.AvoidGenres is null) throw Invalid("mood interpretation");

        IReadOnlyList<string> KnownGenres(IEnumerable<string?> names) => names
            .Select(n => GenreMap.UiGenres.FirstOrDefault(g => g.Equals(n?.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Where(g => g is not null).Select(g => g!).Distinct().ToList();

        var avoid = KnownGenres(raw.AvoidGenres);
        var genres = KnownGenres(raw.Genres).Where(g => !avoid.Contains(g)).ToList();
        var moods = raw.Moods.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct().Take(5).ToList();
        var direction = string.IsNullOrWhiteSpace(raw.Direction) ? null : raw.Direction.Trim();
        MediaType? type = raw.Type is { } t && Enum.IsDefined(t) ? t : null;
        return new MoodIntent(moods, direction, genres, avoid, type);
    }
}
