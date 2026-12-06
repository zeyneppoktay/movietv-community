using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>A member's taste as the AI layer receives it, plus the counts the page shows and every title they already have.</summary>
/// <param name="Input">What goes to the provider: titles with catalog genres, ratings, watched flags, favourite and avoided genres. No identifiers.</param>
/// <param name="Known">Every title the member rated, reviewed or saved (any status), including ones left out of <see cref="Input"/>.</param>
public sealed record TasteProfile(TasteProfileInput Input, int RatedCount, int WatchedCount, int PlannedCount, int ReviewedCount,
    IReadOnlySet<(int TmdbId, MediaType MediaType)> Known);

/// <summary>Builds the signed-in member's <see cref="TasteProfile"/> from their own records. It never reads another member's data.</summary>
public interface ITasteProfileBuilder
{
    /// <summary>Throws <see cref="TmdbUnavailableException"/> when the catalog is down and the genres of their titles are not cached.</summary>
    Task<TasteProfile> BuildAsync(string userId, CancellationToken ct = default);
}

/// <summary>
/// Sources: the member's star ratings, written reviews, watchlist entries (planned, watching, watched) and their saved favourite and
/// avoided genres. Genres of each title come from the catalog (so they are real and cached), never from the AI; a title the catalog
/// no longer knows is skipped as a signal (its genres are unknown, and none are invented) but still counts as "already seen".
/// To keep catalog calls bounded, the <see cref="MaxTitles"/> titles with the strongest opinion are used (see <see cref="Opinion"/>), then watched, then the most recent.
/// </summary>
public sealed class TasteProfileBuilder : ITasteProfileBuilder
{
    public const int MaxTitles = 25;

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;

    public TasteProfileBuilder(AppDbContext db, ICatalogService catalog)
    {
        _db = db; _catalog = catalog;
    }

    public async Task<TasteProfile> BuildAsync(string userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ratings = await _db.Ratings.AsNoTracking().Where(r => r.UserId == userId)
            .Select(r => new { r.TmdbId, r.MediaType, r.Stars, r.UpdatedUtc }).ToListAsync(ct);
        var reviews = await _db.Reviews.AsNoTracking().Where(r => r.UserId == userId).Select(r => new { r.TmdbId, r.MediaType }).ToListAsync(ct);
        var items = await _db.WatchlistItems.AsNoTracking().Where(i => i.Watchlist.UserId == userId)
            .Select(i => new { i.TmdbId, i.MediaType, i.Status, i.UpdatedUtc }).ToListAsync(ct);
        var prefs = await _db.UserPreferences.AsNoTracking().Where(p => p.UserId == userId).FirstOrDefaultAsync(ct);

        // One record per title, merged from the three sources.
        var byTitle = new Dictionary<(int, MediaType), Entry>();
        Entry Get(int id, MediaType type) { if (!byTitle.TryGetValue((id, type), out var e)) byTitle[(id, type)] = e = new Entry(); return e; }
        foreach (var r in ratings) { var e = Get(r.TmdbId, r.MediaType); e.Stars = r.Stars; e.When = Max(e.When, r.UpdatedUtc); }
        foreach (var r in reviews) Get(r.TmdbId, r.MediaType).Reviewed = true;
        foreach (var i in items)
        {
            var e = Get(i.TmdbId, i.MediaType);
            e.Watched |= i.Status == WatchStatus.Watched;
            e.InList = true;
            e.When = Max(e.When, i.UpdatedUtc);
        }

        var ordered = byTitle.Select(kv => (Key: kv.Key, Entry: kv.Value))
            .OrderByDescending(x => Opinion(x.Entry)).ThenByDescending(x => x.Entry.Watched).ThenByDescending(x => x.Entry.When)
            .ThenBy(x => x.Key.Item1).ThenBy(x => x.Key.Item2).ToList();

        var signals = new List<TasteSignal>();
        foreach (var (key, e) in ordered)
        {
            if (signals.Count >= MaxTitles) break;
            if (e.Stars is null && !e.Watched && !e.InList) continue;            // a review alone says nothing about taste without a rating
            var details = await _catalog.GetDetailsAsync(key.Item2, key.Item1, ct);   // cached by the catalog layer; null = unknown title
            if (details is null || details.TmdbId != key.Item1 || details.MediaType != key.Item2) continue;
            signals.Add(new TasteSignal(details.TmdbId, details.MediaType, details.Title, details.Genres, e.Stars, e.Watched, e.Reviewed));
        }

        var input = new TasteProfileInput(signals, GenrePreferences.Parse(prefs?.FavoriteGenres), GenrePreferences.Parse(prefs?.AvoidGenres));
        return new TasteProfile(input,
            RatedCount: ratings.Count,
            WatchedCount: byTitle.Values.Count(e => e.Watched),
            PlannedCount: byTitle.Values.Count(e => e.InList && !e.Watched && e.Stars is null),
            ReviewedCount: reviews.Select(r => (r.TmdbId, r.MediaType)).Distinct().Count(),
            Known: byTitle.Keys.ToHashSet());
    }

    private sealed class Entry
    {
        public double? Stars; public bool Watched; public bool Reviewed; public bool InList; public DateTime When;
    }

    /// <summary>
    /// How strong a statement the entry makes about taste: distance from the neutral 3 stars (so a 1-star pan counts as much as a 5-star
    /// rave), then watched (0.5), then merely saved (0.25). Ordering by this, not by stars, keeps dislikes in the profile when the
    /// member has more titles than <see cref="MaxTitles"/>; ordering by stars would drop exactly the titles that say what to avoid.
    /// </summary>
    private static double Opinion(Entry e) => e.Stars is { } s ? Math.Abs(s - 3.0) : e.Watched ? 0.5 : 0.25;

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}
