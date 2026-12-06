using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Lists;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.Lists;

/// <summary>
/// Watchlist business logic. Every method takes the id of the signed-in user and every query is scoped to it, so a user
/// can never read or change another user's items: an item that belongs to someone else is indistinguishable from one that
/// does not exist.
/// </summary>
public interface IWatchlistService
{
    Task<IReadOnlyList<WatchlistItem>> ListAsync(string userId, WatchStatus? status = null, CancellationToken ct = default);

    /// <summary>Adds a title. The title is looked up in the catalog (so only real titles can be saved) and its display data is stored.</summary>
    Task<AddResult> AddAsync(string userId, MediaType type, int tmdbId, CancellationToken ct = default);

    /// <summary>Returns the updated item, or null if the user has no such item.</summary>
    Task<WatchlistItem?> UpdateStatusAsync(string userId, int itemId, WatchStatus status, CancellationToken ct = default);

    /// <summary>True if an item was removed; false if the user has no such item.</summary>
    Task<bool> RemoveAsync(string userId, int itemId, CancellationToken ct = default);
}

public class WatchlistService : IWatchlistService
{
    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;

    public WatchlistService(AppDbContext db, ICatalogService catalog)
    {
        _db = db; _catalog = catalog;
    }

    private IQueryable<WatchlistItem> OwnedItems(string userId) =>
        _db.WatchlistItems.Where(i => i.Watchlist.UserId == userId);

    public async Task<IReadOnlyList<WatchlistItem>> ListAsync(string userId, WatchStatus? status = null, CancellationToken ct = default)
    {
        var q = OwnedItems(userId).AsNoTracking();
        if (status is { } s) q = q.Where(i => i.Status == s);
        return await q.OrderByDescending(i => i.AddedUtc).ThenByDescending(i => i.Id).ToListAsync(ct);
    }

    public async Task<AddResult> AddAsync(string userId, MediaType type, int tmdbId, CancellationToken ct = default)
    {
        // Duplicate check first: no external call is needed for a title that is already saved.
        var existing = await OwnedItems(userId).FirstOrDefaultAsync(i => i.TmdbId == tmdbId && i.MediaType == type, ct);
        if (existing is not null) return new AddResult(AddOutcome.Duplicate, existing);

        var details = await _catalog.GetDetailsAsync(type, tmdbId, ct);   // may throw TmdbUnavailableException
        if (details is null) return new AddResult(AddOutcome.TitleNotFound, null);

        var list = await GetOrCreateListAsync(userId, ct);
        var item = new WatchlistItem
        {
            WatchlistId = list.Id, TmdbId = tmdbId, MediaType = type, Status = WatchStatus.Planned,
            Title = Truncate(details.Title, 200), PosterPath = details.PosterPath, Year = details.Year,
        };
        _db.WatchlistItems.Add(item);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two simultaneous requests: the unique index (list, tmdb id, media type) rejected the second one.
            _db.Entry(item).State = EntityState.Detached;
            var winner = await OwnedItems(userId).FirstOrDefaultAsync(i => i.TmdbId == tmdbId && i.MediaType == type, ct);
            if (winner is not null) return new AddResult(AddOutcome.Duplicate, winner);
            throw;
        }
        return new AddResult(AddOutcome.Added, item);
    }

    public async Task<WatchlistItem?> UpdateStatusAsync(string userId, int itemId, WatchStatus status, CancellationToken ct = default)
    {
        var item = await OwnedItems(userId).FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return null;
        item.Status = status;
        item.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return item;
    }

    public async Task<bool> RemoveAsync(string userId, int itemId, CancellationToken ct = default)
    {
        var item = await OwnedItems(userId).FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return false;
        _db.WatchlistItems.Remove(item);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<Data.Entities.Watchlist> GetOrCreateListAsync(string userId, CancellationToken ct)
    {
        var list = await _db.Watchlists.OrderBy(w => w.Id).FirstOrDefaultAsync(w => w.UserId == userId, ct);
        if (list is not null) return list;
        list = new Data.Entities.Watchlist { UserId = userId };
        _db.Watchlists.Add(list);
        await _db.SaveChangesAsync(ct);
        return list;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
