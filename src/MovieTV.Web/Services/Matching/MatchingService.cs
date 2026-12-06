using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Matching;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Matching;

public sealed class MatchingService : IMatchingService
{
    /// <summary>Fewer shared rated titles than this: no number, the text "Not enough data".</summary>
    public const int MinSharedTitles = 3;
    public const string NotEnoughData = "Not enough data";
    public const int DefaultPageSize = 10;
    public const int MaxPageSize = 50;
    public const int DemoLimit = 10;
    public const int ListSharedTitles = 5;
    public const int DetailSharedTitles = 12;
    private const int MaxOwnRatings = 500;

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;

    public MatchingService(AppDbContext db, ICatalogService catalog) { _db = db; _catalog = catalog; }

    private sealed record Viewer(string Id, bool IsSample);
    private sealed record Row(string UserId, string UserName, string DisplayName, bool IsSample, int TmdbId, MediaType MediaType, double Stars);
    /// <summary>A scored member. The stars were used for the maths only; <see cref="Shared"/> keeps just the title keys.</summary>
    private sealed record Scored(string UserId, string UserName, string DisplayName, bool IsSample, TasteSimilarityResult Taste, IReadOnlyList<(int Id, MediaType Type)> Shared);

    private async Task<Viewer?> EligibleViewerAsync(string viewerId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(viewerId)) return null;
        // Sample members count as opted in by definition; a real member needs the opt-in AND a public profile (both, never either).
        // This is a consent rule for being matched, not the visibility rule (that one lives only in Visibility.cs and is used for candidates).
        return await _db.Users.AsNoTracking()
            .Where(u => u.Id == viewerId && (u.IsSample || (u.ShowInSimilarity && u.IsProfilePublic)))
            .Select(u => new Viewer(u.Id, u.IsSample)).FirstOrDefaultAsync(ct);
    }

    public async Task<bool> IsViewerEligibleAsync(string viewerId, CancellationToken ct = default) => await EligibleViewerAsync(viewerId, ct) is not null;

    public async Task<MatchPage> GetMatchesAsync(string viewerId, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var viewer = await EligibleViewerAsync(viewerId, ct);
        if (viewer is null) return new MatchPage(false, [], page, pageSize, 0, []);

        var mine = await MyRatingsAsync(viewer.Id, ct);
        // A sample (demo) viewer is compared only with other fictional members: it never enters real-member matching.
        var real = viewer.IsSample ? [] : Rank(Score(mine, await LoadRowsAsync(viewer, mine, sample: false, null, ct)));
        var demo = Rank(Score(mine, await LoadRowsAsync(viewer, mine, sample: true, null, ct))).Take(DemoLimit).ToList();
        var items = real.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var names = await ResolveNamesAsync(items.Concat(demo).SelectMany(s => s.Shared.Take(ListSharedTitles)).Distinct().ToList(), ct);
        // Who on this page the viewer already follows (read now, so the list always shows the true state). Real members can be followed from here,
        // and so can the few labelled sample members FictionalFollow allows; every other demo member carries no follow control.
        var ids = items.Concat(demo).Select(s => s.UserId).ToList();
        var followed = ids.Count == 0 ? new HashSet<string>()
            : (await _db.Follows.AsNoTracking().Where(f => f.FollowerId == viewer.Id && ids.Contains(f.FolloweeId)).Select(f => f.FolloweeId).ToListAsync(ct)).ToHashSet();
        return new MatchPage(true,
            items.Select(s => Summary(s, names, ListSharedTitles) with { CanFollow = !viewer.IsSample && !s.IsSample, ViewerFollows = followed.Contains(s.UserId) }).ToList(),
            page, pageSize, real.Count,
            // A demo member can be followed only when it is one of the labelled sample members the site allows following (FictionalFollow); never by a sample viewer.
            demo.Select(s => Summary(s, names, ListSharedTitles) with { CanFollow = !viewer.IsSample && FictionalFollow.Allows(s.IsSample, s.UserName), ViewerFollows = followed.Contains(s.UserId) }).ToList());
    }

    public async Task<MatchLookup> GetMatchWithAsync(string viewerId, string userName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(viewerId)) return new(MatchOutcome.NotFound, null);
        var viewer = await EligibleViewerAsync(viewerId, ct);
        if (viewer is null) return new(MatchOutcome.ViewerNotOptedIn, null);
        var normalized = (userName ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0) return new(MatchOutcome.NotFound, null);

        var target = await _db.Users.AsNoTracking().Where(u => u.NormalizedUserName == normalized)
            .Select(u => new { u.Id, u.UserName, u.DisplayName, u.IsSample }).FirstOrDefaultAsync(ct);
        // A sample viewer is compared only with sample members.
        if (target is null || target.Id == viewer.Id || (viewer.IsSample && !target.IsSample)) return new(MatchOutcome.NotFound, null);
        // Same eligibility as the list: unknown, private, not-opted-in and blocked members all look identical (NotFound).
        if (!await Candidates(viewer, target.IsSample).AnyAsync(u => u.Id == target.Id, ct)) return new(MatchOutcome.NotFound, null);

        var mine = await MyRatingsAsync(viewer.Id, ct);
        var scored = Score(mine, await LoadRowsAsync(viewer, mine, target.IsSample, target.Id, ct)).FirstOrDefault()
            ?? new Scored(target.Id, target.UserName!, target.DisplayName, target.IsSample, TasteSimilarity.Compute([]), []);
        var names = await ResolveNamesAsync(scored.Shared.Take(DetailSharedTitles).ToList(), ct);
        return new(MatchOutcome.Ok, Summary(scored, names, DetailSharedTitles));
    }

    // ------------------------------------------------------------------------------------------------ data

    private async Task<Dictionary<(int, MediaType), double>> MyRatingsAsync(string viewerId, CancellationToken ct)
    {
        var rows = await _db.Ratings.AsNoTracking().Where(r => r.UserId == viewerId)
            .OrderByDescending(r => r.UpdatedUtc).ThenBy(r => r.TmdbId).Take(MaxOwnRatings)
            .Select(r => new { r.TmdbId, r.MediaType, r.Stars }).ToListAsync(ct);
        return rows.ToDictionary(r => (r.TmdbId, r.MediaType), r => r.Stars);
    }

    /// <summary>
    /// Members who may be compared with the viewer. Real: not sample, visible to the viewer through the shared <see cref="Visibility"/> rule,
    /// opted in, and not blocked in either direction. Sample: fictional demo members (opted in by definition).
    /// </summary>
    private IQueryable<ApplicationUser> Candidates(Viewer viewer, bool sample)
    {
        var q = _db.Users.AsNoTracking().Where(u => u.Id != viewer.Id);
        if (sample) return q.Where(u => u.IsSample);
        var id = viewer.Id;
        return q.Where(u => !u.IsSample && u.ShowInSimilarity).Where(Visibility.Members(id))
            .Where(u => !_db.MemberBlocks.Any(b => (b.BlockerId == id && b.BlockedId == u.Id) || (b.BlockerId == u.Id && b.BlockedId == id)));
    }

    private async Task<List<Row>> LoadRowsAsync(Viewer viewer, Dictionary<(int, MediaType), double> mine, bool sample, string? onlyUserId, CancellationToken ct)
    {
        if (mine.Count == 0) return [];
        var ids = mine.Keys.Select(k => k.Item1).Distinct().ToList();
        var candidates = Candidates(viewer, sample);
        if (onlyUserId is not null) candidates = candidates.Where(u => u.Id == onlyUserId);
        var rows = await candidates
            .SelectMany(u => u.Ratings.Where(r => ids.Contains(r.TmdbId)), (u, r) => new Row(u.Id, u.UserName!, u.DisplayName, u.IsSample, r.TmdbId, r.MediaType, r.Stars))
            .ToListAsync(ct);
        return rows.Where(r => mine.ContainsKey((r.TmdbId, r.MediaType))).ToList();   // same id, other media type is a different title
    }

    // ------------------------------------------------------------------------------------------------ scoring

    private static List<Scored> Score(Dictionary<(int, MediaType), double> mine, List<Row> rows) =>
        rows.GroupBy(r => r.UserId).Select(g =>
        {
            var shared = g.GroupBy(r => (r.TmdbId, r.MediaType)).Select(x => x.First())
                .OrderBy(r => r.MediaType).ThenBy(r => r.TmdbId).ToList();
            var taste = TasteSimilarity.Compute(shared.Select(r => (mine[(r.TmdbId, r.MediaType)], r.Stars)));
            var first = shared[0];
            return new Scored(g.Key, first.UserName, first.DisplayName, first.IsSample, taste, shared.Select(r => (r.TmdbId, r.MediaType)).ToList());
        }).ToList();

    private static List<Scored> Rank(List<Scored> all) => all
        .Where(s => s.Taste.SharedCount >= MinSharedTitles && s.Taste.Shrunk is not null)
        .OrderByDescending(s => TasteSimilarity.ToPercent(s.Taste.Shrunk!.Value))
        .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.UserName, StringComparer.Ordinal).ToList();

    private static MatchSummary Summary(Scored s, IReadOnlyDictionary<(int, MediaType), string> names, int maxTitles)
    {
        int? percent = s.Taste.SharedCount >= MinSharedTitles && s.Taste.Shrunk is { } v ? TasteSimilarity.ToPercent(v) : null;
        var titles = s.Shared.Take(maxTitles).Select(k =>
            new SharedTitle(k.Id, k.Type.ToSlug(), names.GetValueOrDefault((k.Id, k.Type)) ?? "Title #" + k.Id, $"/title/{k.Type.ToSlug()}/{k.Id}")).ToList();
        var n = s.Taste.SharedCount;
        var why = n == 0 ? "You have not rated any of the same titles yet." : $"You both rated {n} {(n == 1 ? "title" : "titles")}.";
        return new MatchSummary(s.UserName, s.DisplayName, s.IsSample, percent, percent is { } p ? p + "%" : NotEnoughData, n, titles, why);
    }

    /// <summary>Title names from rows we already hold (watchlist, reviews), then the catalog; a failure only means a placeholder name.</summary>
    private async Task<Dictionary<(int, MediaType), string>> ResolveNamesAsync(List<(int Id, MediaType Type)> keys, CancellationToken ct)
    {
        var result = new Dictionary<(int, MediaType), string>();
        if (keys.Count == 0) return result;
        var ids = keys.Select(k => k.Id).Distinct().ToList();
        var wl = await _db.WatchlistItems.AsNoTracking().Where(i => ids.Contains(i.TmdbId) && i.Title != "")
            .Select(i => new { i.TmdbId, i.MediaType, i.Title }).ToListAsync(ct);
        foreach (var w in wl) result.TryAdd((w.TmdbId, w.MediaType), w.Title);
        var rv = await _db.Reviews.AsNoTracking().Where(r => ids.Contains(r.TmdbId) && r.Title != "")
            .Select(r => new { r.TmdbId, r.MediaType, r.Title }).ToListAsync(ct);
        foreach (var r in rv) result.TryAdd((r.TmdbId, r.MediaType), r.Title);
        foreach (var key in keys.Where(k => !result.ContainsKey((k.Id, k.Type))))
        {
            try
            {
                var d = await _catalog.GetDetailsAsync(key.Type, key.Id, ct);
                if (d is not null && !string.IsNullOrWhiteSpace(d.Title)) result[(key.Id, key.Type)] = d.Title;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* catalog unavailable: the placeholder name is used */ }
        }
        return result;
    }
}
