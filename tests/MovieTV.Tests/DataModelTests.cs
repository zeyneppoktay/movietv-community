using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

public class DataModelTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"movietv-dm-{Guid.NewGuid():N}.db");
    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_path}").Options);

    private async Task<string> SeedUserAsync()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        var u = new ApplicationUser { UserName = "u1", Email = "u1@example.com", DisplayName = "U One" };
        db.Users.Add(u);
        db.Watchlists.Add(new Watchlist { UserId = u.Id });
        await db.SaveChangesAsync();
        return u.Id;
    }

    [Fact]
    public async Task Migrations_apply_and_data_persists_across_new_contexts()
    {
        var uid = await SeedUserAsync();
        await using (var db = NewDb())
        {
            var wl = await db.Watchlists.SingleAsync(w => w.UserId == uid);
            db.WatchlistItems.Add(new WatchlistItem { WatchlistId = wl.Id, TmdbId = 603, MediaType = MediaType.Movie, Title = "The Matrix" });
            await db.SaveChangesAsync();
        }
        await using (var db = NewDb())   // simulates an application restart
        {
            var item = await db.WatchlistItems.SingleAsync();
            Assert.Equal(603, item.TmdbId);
            Assert.Equal(MediaType.Movie, item.MediaType);
        }
    }

    [Fact]
    public async Task Same_tmdb_id_may_exist_as_movie_and_tv_but_not_twice_per_type()
    {
        var uid = await SeedUserAsync();
        await using var db = NewDb();
        var wl = await db.Watchlists.SingleAsync(w => w.UserId == uid);
        db.WatchlistItems.Add(new WatchlistItem { WatchlistId = wl.Id, TmdbId = 1399, MediaType = MediaType.Movie, Title = "A" });
        db.WatchlistItems.Add(new WatchlistItem { WatchlistId = wl.Id, TmdbId = 1399, MediaType = MediaType.Tv, Title = "B" });
        await db.SaveChangesAsync();   // movie 1399 and tv 1399 are different records

        db.WatchlistItems.Add(new WatchlistItem { WatchlistId = wl.Id, TmdbId = 1399, MediaType = MediaType.Tv, Title = "dupe" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task One_review_and_one_rating_per_user_and_title_and_stars_are_range_checked()
    {
        var uid = await SeedUserAsync();
        await using var db = NewDb();
        db.Reviews.Add(new Review { UserId = uid, TmdbId = 27205, MediaType = MediaType.Movie, Body = "Great" });
        db.Ratings.Add(new Rating { UserId = uid, TmdbId = 27205, MediaType = MediaType.Movie, Stars = 4.5 });
        await db.SaveChangesAsync();

        db.Reviews.Add(new Review { UserId = uid, TmdbId = 27205, MediaType = MediaType.Movie, Body = "Again" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.Ratings.Add(new Rating { UserId = uid, TmdbId = 999, MediaType = MediaType.Movie, Stars = 7 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_a_user_cascades_to_their_records()
    {
        var uid = await SeedUserAsync();
        await using var db = NewDb();
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
        db.Reviews.Add(new Review { UserId = uid, TmdbId = 1, MediaType = MediaType.Tv, Body = "x" });
        await db.SaveChangesAsync();
        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == uid));
        await db.SaveChangesAsync();
        Assert.Empty(await db.Reviews.ToListAsync());
        Assert.Empty(await db.Watchlists.ToListAsync());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-shm", _path + "-wal" })
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
    }
}
