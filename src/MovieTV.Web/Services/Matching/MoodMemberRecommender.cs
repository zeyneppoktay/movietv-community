using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Matching;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Matching;

public interface IMoodMemberRecommender
{
    /// <summary>Members whose public activity fits the interpreted mood (its genres) at <see cref="MoodMemberRecommender.MinPercent"/> or more.</summary>
    Task<MoodMemberResult> RecommendAsync(string viewerId, IReadOnlyList<string>? genres, IReadOnlyList<string>? avoidGenres, CancellationToken ct = default);
}

/// <summary>
/// "AI Member Recommendations" in Mood Discovery. The AI interprets the viewer's words into genres; this service then calculates each
/// percentage from facts on the server, so nothing about a member can be invented and nothing about them is sent to any AI provider.
/// <para>
/// Who can appear: a real member (not sample, not a demo account) whose profile the viewer may see (<see cref="Visibility"/>), who opted
/// in to similarity matching, and who is not in a block with the viewer. Used: their ratings (for the maths only; no star value of theirs
/// is returned), their reviews that are not removed, and the favourite genres on their profile. Never used: messages, watchlists (this
/// site has no setting that makes one public), avoided-genre lists. This is separate from the taste-match percentage, which is unchanged.
/// </para>
/// </summary>
public sealed class MoodMemberRecommender : IMoodMemberRecommender
{
    public const int MinPercent = 80;
    /// <summary>Fewer distinct rated or reviewed titles than this: no score at all.</summary>
    public const int MinActivityTitles = AiLimits.MinTasteSignals;
    /// <summary>Fewer of those titles in the mood's genres than this: no score at all.</summary>
    public const int MinMoodTitles = 2;
    public const double LikedStars = 3.5;
    public const int MaxResults = 6;
    private const int MaxMembers = 200, MaxTitlesPerMember = 40, MaxCatalogLookups = 150;

    private static readonly string[] DemoNames = { DemoOptions.UserName.ToUpperInvariant(), DemoOptions.AdminName.ToUpperInvariant() };

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;
    private readonly ILogger<MoodMemberRecommender>? _log;

    public MoodMemberRecommender(AppDbContext db, ICatalogService catalog, ILogger<MoodMemberRecommender>? log = null)
    {
        _db = db; _catalog = catalog; _log = log;
    }

    /// <summary>One title a member rated and/or reviewed. A review without a rating shows interest but not enthusiasm.</summary>
    public sealed record Activity(IReadOnlyList<string> Genres, double? Stars, string? ReviewedTitle);

    /// <summary>
    /// The score, 0 to 100, or null when there is not enough to judge. 40 points: how highly the mood's titles were rated; 30: how many of
    /// the mood's genres the member's liked titles or favourites cover; 20: how much of what they like is in this mood; 10: how much
    /// evidence there is (full at five titles). Liking a genre the viewer wants to avoid takes points away.
    /// </summary>
    public static int? Score(IReadOnlyList<string> wanted, IReadOnlyList<string> avoid, IReadOnlyList<Activity> activity, IReadOnlyList<string> favorites)
    {
        if (wanted.Count == 0 || activity.Count < MinActivityTitles) return null;
        static bool Has(IReadOnlyList<string> titleGenres, string g) => titleGenres.SelectMany(AiGenres.Parts).Contains(g, StringComparer.OrdinalIgnoreCase);
        var inMood = activity.Where(a => wanted.Any(g => Has(a.Genres, g))).ToList();
        var rated = inMood.Where(a => a.Stars.HasValue).ToList();
        if (rated.Count < MinMoodTitles) return null;

        var liked = activity.Where(a => a.Stars >= LikedStars).ToList();
        var likedInMood = liked.Count(a => wanted.Any(g => Has(a.Genres, g)));
        var enthusiasm = Math.Clamp((rated.Average(a => a.Stars!.Value) - 1) / 4, 0, 1);
        var coverage = (double)wanted.Count(g => favorites.Contains(g, StringComparer.OrdinalIgnoreCase) || liked.Any(a => Has(a.Genres, g))) / wanted.Count;
        var focus = liked.Count == 0 ? 0 : Math.Min(1, 1.5 * likedInMood / liked.Count);
        var evidence = Math.Min(1, rated.Count / 5.0);
        var avoided = liked.Count == 0 || avoid.Count == 0 ? 0 : (double)liked.Count(a => avoid.Any(g => Has(a.Genres, g))) / liked.Count;
        var score = 40 * enthusiasm + 30 * coverage + 20 * focus + 10 * evidence - 30 * avoided;
        return (int)Math.Floor(Math.Clamp(score, 0, 100) + 1e-9);   // rounded down: 79.9 is not 80
    }

    private static List<string> Canonical(IReadOnlyList<string>? names) =>
        (names ?? Array.Empty<string>()).Select(n => GenreMap.UiGenres.FirstOrDefault(g => g.Equals(n?.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OfType<string>().Distinct().Take(GenrePreferences.MaxPerList).ToList();

    public async Task<MoodMemberResult> RecommendAsync(string viewerId, IReadOnlyList<string>? genres, IReadOnlyList<string>? avoidGenres, CancellationToken ct = default)
    {
        var avoid = Canonical(avoidGenres);
        var wanted = Canonical(genres).Where(g => !avoid.Contains(g)).ToList();
        if (wanted.Count == 0) return Empty("The mood did not point to a genre, so members cannot be compared with it.");
        // A sample (demo) identity never reads real members' activity.
        if (string.IsNullOrWhiteSpace(viewerId) || !await _db.Users.AsNoTracking().AnyAsync(u => u.Id == viewerId && !u.IsSample, ct))
            return Empty("Member recommendations are not available for this account.");

        var demo = DemoNames;
        var members = await _db.Users.AsNoTracking()
            .Where(u => u.Id != viewerId && !u.IsSample && u.ShowInSimilarity && !demo.Contains(u.NormalizedUserName!))
            .Where(Visibility.Members(viewerId))
            .Where(u => !_db.MemberBlocks.Any(b => (b.BlockerId == viewerId && b.BlockedId == u.Id) || (b.BlockerId == u.Id && b.BlockedId == viewerId)))
            .Where(u => u.Ratings.Any(r => !r.IsSample) || u.Reviews.Any(r => !r.IsSample && !r.IsRemoved))
            .OrderBy(u => u.NormalizedUserName).Take(MaxMembers)
            .Select(u => new { u.Id, u.UserName, u.DisplayName }).ToListAsync(ct);
        if (members.Count == 0) return Empty("No member who shares their taste with others has public activity yet.");

        var ids = members.Select(m => m.Id).ToList();
        var ratings = await _db.Ratings.AsNoTracking().Where(r => ids.Contains(r.UserId) && !r.IsSample)
            .Select(r => new { r.UserId, r.MediaType, r.TmdbId, r.Stars, r.UpdatedUtc }).ToListAsync(ct);
        var reviews = await _db.Reviews.AsNoTracking().Where(r => ids.Contains(r.UserId) && !r.IsSample && !r.IsRemoved)
            .Select(r => new { r.UserId, r.MediaType, r.TmdbId, r.Title, r.CreatedUtc }).ToListAsync(ct);
        var favorites = (await _db.UserPreferences.AsNoTracking().Where(p => ids.Contains(p.UserId)).Select(p => new { p.UserId, p.FavoriteGenres }).ToListAsync(ct))
            .GroupBy(p => p.UserId).ToDictionary(g => g.Key, g => GenrePreferences.Parse(g.First().FavoriteGenres));

        var perMember = members.ToDictionary(m => m.Id, m => ratings.Where(r => r.UserId == m.Id).Select(r => (r.MediaType, r.TmdbId, When: r.UpdatedUtc))
            .Concat(reviews.Where(r => r.UserId == m.Id).Select(r => (r.MediaType, r.TmdbId, When: r.CreatedUtc)))
            .GroupBy(x => (x.MediaType, x.TmdbId)).OrderByDescending(g => g.Max(x => x.When)).Take(MaxTitlesPerMember).Select(g => g.Key).ToList());
        var titleGenres = await GenresAsync(perMember.Values.SelectMany(v => v).GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList(), ct);

        var scored = new List<(string Id, string UserName, string Name, int Percent, string Why)>();
        var insufficient = 0;
        foreach (var m in members)
        {
            var mine = favorites.GetValueOrDefault(m.Id) ?? Array.Empty<string>();
            var activity = perMember[m.Id].Where(k => titleGenres.ContainsKey(k)).Select(k => new Activity(
                titleGenres[k],
                ratings.Where(r => r.UserId == m.Id && r.MediaType == k.MediaType && r.TmdbId == k.TmdbId).Select(r => (double?)r.Stars).FirstOrDefault(),
                reviews.Where(r => r.UserId == m.Id && r.MediaType == k.MediaType && r.TmdbId == k.TmdbId).Select(r => r.Title).FirstOrDefault())).ToList();
            if (Score(wanted, avoid, activity, mine) is not { } percent) { insufficient++; continue; }
            if (percent < MinPercent) continue;
            scored.Add((m.Id, m.UserName!, string.IsNullOrWhiteSpace(m.DisplayName) ? m.UserName! : m.DisplayName, percent, Explain(wanted, activity, mine)));
        }

        var top = scored.OrderByDescending(s => s.Percent).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.UserName, StringComparer.Ordinal).Take(MaxResults).ToList();
        var topIds = top.Select(s => s.Id).ToList();
        var followed = (await _db.Follows.AsNoTracking().Where(f => f.FollowerId == viewerId && topIds.Contains(f.FolloweeId)).Select(f => f.FolloweeId).ToListAsync(ct)).ToHashSet();
        var items = top.Select(s => new MoodMember(s.UserName, s.Name, s.Percent, s.Why, "/u/" + Uri.EscapeDataString(s.UserName), !followed.Contains(s.Id), followed.Contains(s.Id))).ToList();

        var note = items.Count > 0 ? null
            : insufficient == members.Count ? "There is not enough public activity yet to compare any member with this mood."
            : $"No member reaches {MinPercent}% for this mood.";
        return new MoodMemberResult(items, MinPercent, wanted, note, insufficient);
    }

    private static MoodMemberResult Empty(string note) => new(Array.Empty<MoodMember>(), MinPercent, Array.Empty<string>(), note, 0);

    /// <summary>Facts only: favourites shown on the profile, genres their activity leans to, and titles they reviewed publicly. No star values.</summary>
    private static string Explain(IReadOnlyList<string> wanted, IReadOnlyList<Activity> activity, IReadOnlyList<string> favorites)
    {
        var liked = activity.Where(a => a.Stars >= LikedStars).ToList();
        var lean = wanted.Where(g => liked.Any(a => a.Genres.SelectMany(AiGenres.Parts).Contains(g, StringComparer.OrdinalIgnoreCase))).ToList();
        var parts = new List<string>();
        if (lean.Count > 0) parts.Add($"Their activity shows a strong liking for {string.Join(" and ", lean.Take(3))}.");
        var fav = wanted.Where(g => favorites.Contains(g, StringComparer.OrdinalIgnoreCase)).Take(3).ToList();
        if (fav.Count > 0) parts.Add($"{string.Join(" and ", fav)} {(fav.Count == 1 ? "is a favourite genre" : "are favourite genres")} on their profile.");
        var reviewed = activity.Where(a => !string.IsNullOrWhiteSpace(a.ReviewedTitle) && a.Stars >= LikedStars && wanted.Any(g => a.Genres.SelectMany(AiGenres.Parts).Contains(g, StringComparer.OrdinalIgnoreCase)))
            .Select(a => "“" + a.ReviewedTitle + "”").Distinct().Take(2).ToList();
        if (reviewed.Count > 0) parts.Add($"They reviewed {string.Join(" and ", reviewed)}.");
        return string.Join(" ", parts);
    }

    /// <summary>Genres from the real catalog, most shared titles first, bounded. A title that cannot be looked up is simply not counted.</summary>
    private async Task<Dictionary<(MediaType MediaType, int TmdbId), IReadOnlyList<string>>> GenresAsync(List<(MediaType MediaType, int TmdbId)> keys, CancellationToken ct)
    {
        var result = new Dictionary<(MediaType, int), IReadOnlyList<string>>();
        foreach (var k in keys.Take(MaxCatalogLookups))
        {
            try
            {
                var d = await _catalog.GetDetailsAsync(k.MediaType, k.TmdbId, ct);
                if (d is not null && d.Genres.Any()) result[k] = d.Genres.ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { _log?.LogWarning("Member recommendations: a title lookup failed ({Type}).", ex.GetType().Name); }
        }
        return result;
    }
}
