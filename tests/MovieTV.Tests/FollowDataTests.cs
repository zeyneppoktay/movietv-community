using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Accounts;

namespace MovieTV.Tests;

// How the AddFollowsAndPrivacy migration is verified (Phase 1, data layer):
//  * Migration_from_previous_schema_keeps_data_and_adds_follows: a throwaway SQLite FILE in the temp folder is migrated with
//    IMigrator to 20261118163118_AddReviewTitleAndModeration (the schema before Phase 1), two users, a rating and a review are
//    inserted with raw SQL (the current EF model no longer matches that old schema), then it is migrated to the latest migration.
//    Assertions: all rows survive, the new IsProfilePublic / ShowInSimilarity columns are 0 for the old rows, and the Follows table
//    plus its indexes exist. A second test migrates back Down to the previous migration and checks the old data is still there
//    and that Follows and the two columns are gone.
//  * Model_matches_the_migration_snapshot: HasPendingModelChanges() must be false, i.e. the model, the snapshot and the
//    migrations agree (no forgotten migration).
//  * Foreign keys: Microsoft.Data.Sqlite turns PRAGMA foreign_keys on for every connection, exactly as in the app, so the
//    cascade tests exercise the real database behaviour. A test asserts the pragma is on.
// Every test uses its own temp SQLite file that is deleted afterwards; no web factory and no real database is involved.
public class FollowDataTests : IDisposable
{
    private const string PreviousMigration = "20261118163118_AddReviewTitleAndModeration";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"movietv-follow-{Guid.NewGuid():N}");
    private readonly string _path;

    public FollowDataTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "test.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort cleanup of the temp folder */ }
    }

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_path}").Options);

    private async Task<AppDbContext> MigratedDbAsync()
    {
        var db = NewDb();
        await db.Database.MigrateAsync();
        return db;
    }

    private static ApplicationUser NewUser(string name) =>
        new() { UserName = name, Email = $"{name}@example.com", DisplayName = name };

    private static async Task<(string a, string b)> AddTwoUsersAsync(AppDbContext db)
    {
        var a = NewUser("alice"); var b = NewUser("bob");
        db.Users.AddRange(a, b);
        await db.SaveChangesAsync();
        return (a.Id, b.Id);
    }

    // ---------------- Follow table ----------------

    [Fact]
    public async Task Sqlite_foreign_keys_are_on_for_context_connections()
    {
        await using var db = await MigratedDbAsync();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys";
        Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task A_follow_row_can_be_created_and_read_back()
    {
        await using var db = await MigratedDbAsync();
        var (a, b) = await AddTwoUsersAsync(db);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await db.SaveChangesAsync();

        await using var db2 = NewDb();
        var f = await db2.Follows.Include(x => x.Follower).Include(x => x.Followee).SingleAsync();
        Assert.Equal(a, f.FollowerId);
        Assert.Equal(b, f.FolloweeId);
        Assert.Equal("alice", f.Follower.UserName);
        Assert.Equal("bob", f.Followee.UserName);
        Assert.Equal(DateTimeKind.Utc, f.CreatedUtc.Kind);
        Assert.Single(await db2.Users.Include(u => u.Following).Where(u => u.Id == a).Select(u => u.Following).SingleAsync());
        Assert.Single(await db2.Users.Include(u => u.Followers).Where(u => u.Id == b).Select(u => u.Followers).SingleAsync());
    }

    [Fact]
    public async Task The_same_follower_and_followee_pair_cannot_be_stored_twice_but_the_reverse_pair_can()
    {
        await using var db = await MigratedDbAsync();
        var (a, b) = await AddTwoUsersAsync(db);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await db.SaveChangesAsync();

        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        await using var db2 = NewDb();
        db2.Follows.Add(new Follow { FollowerId = b, FolloweeId = a });   // mutual follow is allowed
        await db2.SaveChangesAsync();
        Assert.Equal(2, await db2.Follows.CountAsync());
    }

    [Fact]
    public async Task Following_yourself_is_rejected_by_the_check_constraint()
    {
        await using var db = await MigratedDbAsync();
        var (a, _) = await AddTwoUsersAsync(db);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = a });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Follows_NoSelf", ex.InnerException?.Message ?? ex.Message);
    }

    [Fact]
    public async Task A_follow_with_an_unknown_user_is_rejected_by_the_foreign_key()
    {
        await using var db = await MigratedDbAsync();
        var (a, _) = await AddTwoUsersAsync(db);

        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = "no-such-user" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.Follows.Add(new Follow { FollowerId = "no-such-user", FolloweeId = a });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_the_follower_removes_their_follow_rows_and_keeps_the_other_user()
    {
        await using var db = await MigratedDbAsync();
        var (a, b) = await AddTwoUsersAsync(db);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await db.SaveChangesAsync();

        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == a));
        await db.SaveChangesAsync();

        await using var db2 = NewDb();
        Assert.Empty(await db2.Follows.ToListAsync());
        Assert.True(await db2.Users.AnyAsync(u => u.Id == b));
    }

    [Fact]
    public async Task Deleting_the_followee_removes_the_follow_rows_pointing_at_them()
    {
        await using var db = await MigratedDbAsync();
        var (a, b) = await AddTwoUsersAsync(db);
        db.Follows.Add(new Follow { FollowerId = a, FolloweeId = b });
        await db.SaveChangesAsync();

        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == b));
        await db.SaveChangesAsync();

        await using var db2 = NewDb();
        Assert.Empty(await db2.Follows.ToListAsync());
        Assert.True(await db2.Users.AnyAsync(u => u.Id == a));
    }

    [Fact]
    public async Task Cascade_is_done_by_the_database_even_when_the_follows_are_not_loaded()
    {
        await using var db = await MigratedDbAsync();
        var (a, b) = await AddTwoUsersAsync(db);
        db.Follows.AddRange(new Follow { FollowerId = a, FolloweeId = b }, new Follow { FollowerId = b, FolloweeId = a });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Users.Where(u => u.Id == a).ExecuteDeleteAsync());   // set-based delete: only the FK can cascade
        Assert.Equal(0, await db.Follows.CountAsync());
    }

    // ---------------- Privacy defaults ----------------

    [Fact]
    public async Task New_users_default_to_private_profile_and_hidden_from_similarity()
    {
        await using var db = await MigratedDbAsync();
        var plain = NewUser("plain");
        Assert.False(plain.IsProfilePublic);
        Assert.False(plain.ShowInSimilarity);
        db.Users.Add(plain);
        await db.SaveChangesAsync();

        await using var db2 = NewDb();
        var read = await db2.Users.SingleAsync(u => u.UserName == "plain");
        Assert.False(read.IsProfilePublic);
        Assert.False(read.ShowInSimilarity);
    }

    [Fact]
    public async Task Users_created_through_provisioning_keep_the_private_defaults()
    {
        await using var db = await MigratedDbAsync();
        var u = NewUser("provisioned");
        db.Users.Add(u);
        await db.SaveChangesAsync();

        await new UserProvisioningService(db).ProvisionAsync(u.Id);

        await using var db2 = NewDb();
        var read = await db2.Users.SingleAsync(x => x.Id == u.Id);
        Assert.False(read.IsProfilePublic);
        Assert.False(read.ShowInSimilarity);
        Assert.True(await db2.Watchlists.AnyAsync(w => w.UserId == u.Id));   // provisioning really ran
    }

    [Fact]
    public async Task Seeded_sample_members_currently_default_to_private_and_hidden_from_similarity()
    {
        // Documents CURRENT behaviour only: the sample seeder does not set the privacy flags, so they are false.
        await using var db = await MigratedDbAsync();
        await new SampleCommunitySeeder(db, NullLogger<SampleCommunitySeeder>.Instance).SeedAsync();

        var samples = await db.Users.Where(u => u.IsSample).ToListAsync();
        Assert.NotEmpty(samples);
        Assert.All(samples, s =>
        {
            Assert.False(s.IsProfilePublic);
            Assert.False(s.ShowInSimilarity);
        });
    }

    // ---------------- Migration and model ----------------

    [Fact]
    public async Task Model_matches_the_migration_snapshot()
    {
        await using var db = NewDb();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private static async Task ExecAsync(AppDbContext db, string sql, params (string name, object value)[] args)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name; p.Value = value;
            cmd.Parameters.Add(p);
        }
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(AppDbContext db, string sql)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private async Task<AppDbContext> OldSchemaWithDataAsync()
    {
        var db = NewDb();
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        const string user = "INSERT INTO AspNetUsers (Id, DisplayName, CreatedUtc, IsSample, UserName, NormalizedUserName, Email, NormalizedEmail, " +
                            "EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount) " +
                            "VALUES ($id, $dn, '2026-03-01 00:00:00', 0, $un, $nun, $em, $nem, 1, 0, 0, 1, 0)";
        foreach (var (id, name) in new[] { ("old-1", "olduser1"), ("old-2", "olduser2") })
            await ExecAsync(db, user, ("$id", id), ("$dn", name), ("$un", name), ("$nun", name.ToUpperInvariant()),
                ("$em", $"{name}@example.com"), ("$nem", $"{name}@example.com".ToUpperInvariant()));
        await ExecAsync(db, "INSERT INTO Ratings (UserId, TmdbId, MediaType, Stars, UpdatedUtc, IsSample) VALUES ('old-1', 603, 'Movie', 4.5, '2026-03-02 00:00:00', 0)");
        await ExecAsync(db, "INSERT INTO Reviews (UserId, TmdbId, MediaType, Title, Body, CreatedUtc, IsSample, IsRemoved) " +
                            "VALUES ('old-1', 603, 'Movie', 'The Matrix', 'Still great', '2026-03-02 00:00:00', 0, 0)");
        return db;
    }

    [Fact]
    public async Task Migration_from_previous_schema_keeps_data_and_adds_follows()
    {
        await using var db = await OldSchemaWithDataAsync();
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'Follows'"));

        await db.Database.MigrateAsync();   // previous schema -> latest

        // data survived
        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Ratings WHERE UserId = 'old-1' AND TmdbId = 603 AND Stars = 4.5"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Reviews WHERE UserId = 'old-1' AND Title = 'The Matrix' AND Body = 'Still great'"));

        // new columns are false for the old rows
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers WHERE IsProfilePublic <> 0 OR ShowInSimilarity <> 0"));
        var users = await db.Users.OrderBy(u => u.UserName).ToListAsync();
        Assert.Equal(new[] { "olduser1", "olduser2" }, users.Select(u => u.UserName).ToArray());
        Assert.All(users, u => { Assert.False(u.IsProfilePublic); Assert.False(u.ShowInSimilarity); });

        // Follows table and its indexes exist, and the table is usable
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Follows'"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Follows' AND name = 'IX_Follows_FollowerId_FolloweeId' AND sql LIKE 'CREATE UNIQUE%'"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Follows' AND name = 'IX_Follows_FolloweeId'"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE tbl_name = 'Follows' AND sql LIKE '%CK_Follows_NoSelf%'"));
        db.Follows.Add(new Follow { FollowerId = "old-1", FolloweeId = "old-2" });
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.Follows.CountAsync());
    }

    [Fact]
    public async Task Migrating_down_to_the_previous_schema_keeps_the_old_data()
    {
        await using var db = await OldSchemaWithDataAsync();
        await db.Database.MigrateAsync();
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);   // latest -> previous

        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Ratings"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Reviews WHERE Title = 'The Matrix'"));
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'Follows'"));
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM pragma_table_info('AspNetUsers') WHERE name IN ('IsProfilePublic', 'ShowInSimilarity')"));
    }
}
