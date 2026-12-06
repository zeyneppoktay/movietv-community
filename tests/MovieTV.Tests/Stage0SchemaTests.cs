using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Tests;

// Full-scope implementation, Stage 0: the AddFeedLikesAndConversationStarter migration.
//  * FeedLikes: the only stored part of the friends activity feed (activities are derived at read time).
//  * Conversations.StartedById: who started a conversation, so "10 new conversations per day" can be counted per starter.
// Every test uses its own throwaway SQLite FILE in the temp folder (deleted afterwards). No shipped or original database is involved.
public class Stage0SchemaTests : IDisposable
{
    private const string PreviousMigration = "20261126181918_AddMessaging";
    private const string ThisMigration = "20261127195135_AddFeedLikesAndConversationStarter";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"movietv-stage0-{Guid.NewGuid():N}");
    private readonly string _path;

    public Stage0SchemaTests()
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

    private static async Task ExecAsync(AppDbContext db, string sql)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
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

    private static async Task<Dictionary<string, string>> SchemaAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%'";
        var result = new Dictionary<string, string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) result[r.GetString(0)] = r.GetString(1);
        return result;
    }

    private static async Task<List<string>> ColumnsAsync(AppDbContext db, string table)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY cid";
        var cols = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) cols.Add(r.GetString(0));
        return cols;
    }

    private static ApplicationUser NewUser(string name) =>
        new() { UserName = name, Email = $"{name}@example.com", DisplayName = name, IsProfilePublic = true };

    private async Task<AppDbContext> PreviousSchemaWithDataAsync()
    {
        var db = NewDb();
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        const string user = "INSERT INTO AspNetUsers (Id, DisplayName, CreatedUtc, IsSample, IsProfilePublic, ShowInSimilarity, UserName, NormalizedUserName, Email, NormalizedEmail, " +
                            "EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount) " +
                            "VALUES ('{0}', '{1}', '2026-03-01 00:00:00', 0, 1, 0, '{1}', '{2}', '{1}@example.com', '{3}', 1, 0, 0, 1, 0)";
        foreach (var name in new[] { "olduser1", "olduser2" })
            await ExecAsync(db, string.Format(user, "id-" + name, name, name.ToUpperInvariant(), (name + "@example.com").ToUpperInvariant()));
        await ExecAsync(db, "INSERT INTO Follows (FollowerId, FolloweeId, CreatedUtc) VALUES ('id-olduser1', 'id-olduser2', '2026-03-02 00:00:00')");
        await ExecAsync(db, "INSERT INTO Conversations (UserLowId, UserHighId, CreatedUtc, LastMessageUtc) VALUES ('id-olduser1', 'id-olduser2', '2026-03-03 00:00:00', '2026-03-03 00:00:00')");
        await ExecAsync(db, "INSERT INTO Messages (ConversationId, SenderId, Body, CreatedUtc) VALUES (1, 'id-olduser1', 'hello from before', '2026-03-03 00:00:01')");
        return db;
    }

    // ------------------------------------------------------------------ migration safety

    [Fact]
    public async Task The_migration_adds_only_FeedLikes_and_the_Conversations_starter_column_and_leaves_every_other_table_unchanged()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var before = await SchemaAsync(db);
        var conversationColumnsBefore = await ColumnsAsync(db, "Conversations");
        Assert.DoesNotContain("FeedLikes", before.Keys);

        await db.Database.MigrateAsync();                 // previous -> latest (what the app does at start-up)
        var after = await SchemaAsync(db);

        // every table and index that is not Conversations (or one of its indexes) is byte-for-byte the same
        foreach (var (name, sql) in before.Where(kv => kv.Key != "Conversations" && !kv.Key.StartsWith("IX_Conversations_")))
            Assert.Equal(sql, after[name]);

        // Conversations kept every old column and only gained StartedById
        var conversationColumnsAfter = await ColumnsAsync(db, "Conversations");
        Assert.Equal(conversationColumnsBefore.Concat(new[] { "StartedById" }).OrderBy(c => c), conversationColumnsAfter.OrderBy(c => c));
        // its old indexes still exist and the new one was added
        foreach (var name in before.Keys.Where(n => n.StartsWith("IX_Conversations_"))) Assert.Contains(name, after.Keys);
        Assert.Contains("IX_Conversations_StartedById_CreatedUtc", after.Keys);

        // the only new tables/indexes are FeedLikes and its indexes
        var added = after.Keys.Except(before.Keys).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "FeedLikes", "IX_Conversations_StartedById_CreatedUtc", "IX_FeedLikes_ActivityKey", "IX_FeedLikes_UserId_ActivityKey" }, added);
    }

    [Fact]
    public async Task Existing_data_survives_and_old_conversations_have_no_starter()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        await db.Database.MigrateAsync();

        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Follows"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Conversations"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Messages WHERE Body = 'hello from before'"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Conversations WHERE StartedById IS NULL"));
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM FeedLikes"));
    }

    [Fact]
    public async Task Migrating_down_removes_FeedLikes_and_the_starter_column_and_keeps_the_older_data()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var columnsBefore = await ColumnsAsync(db, "Conversations");
        await db.Database.MigrateAsync();

        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);          // latest -> previous

        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'FeedLikes'"));
        // SQLite rebuilds the table when a column or check is dropped, so the column ORDER may change; the column SET must not.
        Assert.Equal(columnsBefore.OrderBy(c => c), (await ColumnsAsync(db, "Conversations")).OrderBy(c => c));
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'IX_Conversations_StartedById_CreatedUtc'"));
        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Follows"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Conversations"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Messages"));
    }

    [Fact]
    public async Task The_model_matches_the_migration_snapshot()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        Assert.False(db.GetService<IMigrationsAssembly>().ModelSnapshot is null);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Contains(ThisMigration, await db.Database.GetAppliedMigrationsAsync());
    }

    // ------------------------------------------------------------------ Conversations.StartedById

    [Fact]
    public async Task A_conversation_can_be_started_by_either_participant_or_by_nobody_recorded()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        var a = NewUser("alice"); var b = NewUser("bob"); var c = NewUser("carol"); var d = NewUser("dave");
        db.Users.AddRange(a, b, c, d);
        await db.SaveChangesAsync();

        var (lowAB, highAB) = ConversationPair.Canonical(a.Id, b.Id);
        db.Conversations.Add(new Conversation { UserLowId = lowAB, UserHighId = highAB, StartedById = lowAB });
        var (lowCD, highCD) = ConversationPair.Canonical(c.Id, d.Id);
        db.Conversations.Add(new Conversation { UserLowId = lowCD, UserHighId = highCD, StartedById = highCD });
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.Conversations.CountAsync(x => x.StartedById != null));

        // a legacy-style row with no starter is also accepted
        var e = NewUser("erin"); var f = NewUser("frank");
        db.Users.AddRange(e, f);
        await db.SaveChangesAsync();
        var (lowEF, highEF) = ConversationPair.Canonical(e.Id, f.Id);
        db.Conversations.Add(new Conversation { UserLowId = lowEF, UserHighId = highEF, StartedById = null });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_conversation_cannot_be_started_by_someone_who_is_not_a_participant()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        var a = NewUser("alice"); var b = NewUser("bob"); var outsider = NewUser("mallory");
        db.Users.AddRange(a, b, outsider);
        await db.SaveChangesAsync();
        var (low, high) = ConversationPair.Canonical(a.Id, b.Id);

        db.Conversations.Add(new Conversation { UserLowId = low, UserHighId = high, StartedById = outsider.Id });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ------------------------------------------------------------------ FeedLikes

    [Fact]
    public async Task A_member_can_like_an_activity_once_and_a_different_member_can_like_the_same_activity()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        var a = NewUser("alice"); var b = NewUser("bob");
        db.Users.AddRange(a, b);
        await db.SaveChangesAsync();

        db.FeedLikes.Add(new FeedLike { UserId = a.Id, ActivityKey = "rating:1" });
        db.FeedLikes.Add(new FeedLike { UserId = b.Id, ActivityKey = "rating:1" });
        db.FeedLikes.Add(new FeedLike { UserId = a.Id, ActivityKey = "review:1" });
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.FeedLikes.CountAsync(l => l.ActivityKey == "rating:1"));

        db.FeedLikes.Add(new FeedLike { UserId = a.Id, ActivityKey = "rating:1" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_like_needs_a_real_member_and_a_non_empty_key_and_goes_when_the_member_is_deleted()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        var a = NewUser("alice");
        db.Users.Add(a);
        await db.SaveChangesAsync();

        db.FeedLikes.Add(new FeedLike { UserId = "no-such-member", ActivityKey = "rating:1" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.FeedLikes.Add(new FeedLike { UserId = a.Id, ActivityKey = "" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.FeedLikes.Add(new FeedLike { UserId = a.Id, ActivityKey = "follow:3" });
        await db.SaveChangesAsync();
        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == a.Id));
        await db.SaveChangesAsync();
        Assert.Equal(0, await db.FeedLikes.CountAsync());
    }
}
