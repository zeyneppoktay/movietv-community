using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The titles a member has already seen, so recommendations can leave them out ("unseen titles"): everything they rated,
/// everything they wrote a review about (including reviews a moderator removed: they did comment on it) and everything they marked
/// as watched. Titles that are only planned or being watched are not "seen". Read-only: it never changes any record.
/// </summary>
public interface ISeenTitles
{
    Task<IReadOnlySet<(int TmdbId, MediaType MediaType)>> GetAsync(string userId, CancellationToken ct = default);
}

public sealed class SeenTitles : ISeenTitles
{
    private readonly AppDbContext _db;

    public SeenTitles(AppDbContext db) => _db = db;

    public async Task<IReadOnlySet<(int TmdbId, MediaType MediaType)>> GetAsync(string userId, CancellationToken ct = default)
    {
        var seen = new HashSet<(int, MediaType)>();

        foreach (var r in await _db.Ratings.AsNoTracking().Where(r => r.UserId == userId).Select(r => new { r.TmdbId, r.MediaType }).ToListAsync(ct))
            seen.Add((r.TmdbId, r.MediaType));
        foreach (var r in await _db.Reviews.AsNoTracking().Where(r => r.UserId == userId).Select(r => new { r.TmdbId, r.MediaType }).ToListAsync(ct))
            seen.Add((r.TmdbId, r.MediaType));
        foreach (var i in await _db.WatchlistItems.AsNoTracking()
                     .Where(i => i.Watchlist.UserId == userId && i.Status == WatchStatus.Watched).Select(i => new { i.TmdbId, i.MediaType }).ToListAsync(ct))
            seen.Add((i.TmdbId, i.MediaType));

        return seen;
    }
}
