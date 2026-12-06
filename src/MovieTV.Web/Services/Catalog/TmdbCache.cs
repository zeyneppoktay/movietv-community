using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.Catalog;

public interface ITmdbCache
{
    /// <summary>Returns a cached, unexpired JSON body, or null.</summary>
    Task<string?> GetFreshAsync(string key, CancellationToken ct = default);

    /// <summary>Returns a cached body even if it has expired (used when TMDB is unreachable), or null.</summary>
    Task<string?> GetStaleAsync(string key, CancellationToken ct = default);

    Task SetAsync(string key, string json, TimeSpan ttl, CancellationToken ct = default);
}

/// <summary>Two-level cache for catalog responses: in-memory first, SQLite second. Never holds user data.</summary>
public class TmdbCache : ITmdbCache
{
    private readonly IMemoryCache _memory;
    private readonly AppDbContext _db;
    private readonly ILogger<TmdbCache> _log;

    public TmdbCache(IMemoryCache memory, AppDbContext db, ILogger<TmdbCache> log)
    {
        _memory = memory; _db = db; _log = log;
    }

    public async Task<string?> GetFreshAsync(string key, CancellationToken ct = default)
    {
        if (_memory.TryGetValue(key, out string? hit) && hit is not null) return hit;
        try
        {
            var now = DateTime.UtcNow;
            var row = await _db.TmdbCache.AsNoTracking().FirstOrDefaultAsync(c => c.Key == key && c.ExpiresUtc > now, ct);
            if (row is null) return null;
            _memory.Set(key, row.Json, row.ExpiresUtc - now);
            return row.Json;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "TMDB cache read failed; continuing without cache.");
            return null;
        }
    }

    public async Task<string?> GetStaleAsync(string key, CancellationToken ct = default)
    {
        try { return (await _db.TmdbCache.AsNoTracking().FirstOrDefaultAsync(c => c.Key == key, ct))?.Json; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    public async Task SetAsync(string key, string json, TimeSpan ttl, CancellationToken ct = default)
    {
        var expires = DateTime.UtcNow.Add(ttl);
        _memory.Set(key, json, ttl);
        try
        {
            var updated = await _db.TmdbCache.Where(c => c.Key == key)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Json, json).SetProperty(c => c.ExpiresUtc, expires), ct);
            if (updated == 0)
            {
                _db.TmdbCache.Add(new TmdbCacheEntry { Key = key, Json = json, ExpiresUtc = expires });
                await _db.SaveChangesAsync(ct);
            }
            // Housekeeping: drop rows that expired more than a week ago.
            var cutoff = DateTime.UtcNow.AddDays(-7);
            await _db.TmdbCache.Where(c => c.ExpiresUtc < cutoff).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A concurrent request may have inserted the same key; the memory copy is still valid.
            _db.ChangeTracker.Clear();
            _log.LogDebug(ex, "TMDB cache write skipped.");
        }
    }
}
