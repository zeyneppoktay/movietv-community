using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MovieTV.Web.Data;

namespace MovieTV.Tests;

// The AddAiRouting migration (AiDbContext, its own history table __AiMigrationsHistory): four tables for the multi-provider router, nothing else.
// The application's own migration chain (AppDbContext) is deliberately not involved, so the existing schema-pin tests are unaffected. Every test uses its own throwaway SQLite
// FILE in the temp folder (deleted afterwards). No shipped or original database is involved.
public class AiRoutingSchemaTests : IDisposable
{
    private const string PreviousMigration = "0";   // the router has its own migration history: "before" is an empty database
    private const string ThisMigration = "20261129111612_AddAiRouting";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"movietv-airouting-{Guid.NewGuid():N}");
    private readonly string _path;

    public AiRoutingSchemaTests() { Directory.CreateDirectory(_dir); _path = Path.Combine(_dir, "test.db"); }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    private AiDbContext NewDb() => new(new DbContextOptionsBuilder<AiDbContext>().UseSqlite($"Data Source={_path}", o => o.MigrationsHistoryTable(AiDbContext.HistoryTable)).Options);

    private static async Task ExecAsync(AiDbContext db, string sql)
    {
        var c = db.Database.GetDbConnection(); if (c.State != System.Data.ConnectionState.Open) await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = sql; await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(AiDbContext db, string sql)
    {
        var c = db.Database.GetDbConnection(); if (c.State != System.Data.ConnectionState.Open) await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<Dictionary<string, string>> SchemaAsync(AiDbContext db)
    {
        var c = db.Database.GetDbConnection(); if (c.State != System.Data.ConnectionState.Open) await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%'";
        var result = new Dictionary<string, string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) result[r.GetString(0)] = r.GetString(1);
        return result;
    }

    private static async Task<List<string>> ColumnsAsync(AiDbContext db, string table)
    {
        var c = db.Database.GetDbConnection(); if (c.State != System.Data.ConnectionState.Open) await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY cid";
        var cols = new List<string>(); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) cols.Add(r.GetString(0));
        return cols;
    }

    private AppDbContext NewAppDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_path}").Options);

    /// <summary>The application's full current schema with some data (made by AppDbContext), then the router context opened on the same file.</summary>
    private async Task<AiDbContext> PreviousSchemaWithDataAsync()
    {
        await using (var app = NewAppDb())
        {
            await app.Database.MigrateAsync();
            const string user = "INSERT INTO AspNetUsers (Id, DisplayName, CreatedUtc, IsSample, IsProfilePublic, ShowInSimilarity, UserName, NormalizedUserName, Email, NormalizedEmail, " +
                                "EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount) " +
                                "VALUES ('{0}', '{1}', '2026-03-01 00:00:00', 0, 1, 0, '{1}', '{2}', '{1}@example.com', '{3}', 1, 0, 0, 1, 0)";
            var c = app.Database.GetDbConnection(); if (c.State != System.Data.ConnectionState.Open) await c.OpenAsync();
            foreach (var n in new[] { "oldai1", "oldai2" })
            { await using var cmd = c.CreateCommand(); cmd.CommandText = string.Format(user, "id-" + n, n, n.ToUpperInvariant(), (n + "@example.com").ToUpperInvariant()); await cmd.ExecuteNonQueryAsync(); }
            await using var f = c.CreateCommand(); f.CommandText = "INSERT INTO Follows (FollowerId, FolloweeId, CreatedUtc) VALUES ('id-oldai1', 'id-oldai2', '2026-03-02 00:00:00')"; await f.ExecuteNonQueryAsync();
        }
        return NewDb();
    }

    [Fact]
    public async Task The_migration_adds_only_the_four_router_tables_and_their_indexes_and_leaves_every_other_table_unchanged()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var before = await SchemaAsync(db);
        Assert.DoesNotContain("AiUsageRecords", before.Keys);

        await db.GetService<IMigrator>().MigrateAsync(ThisMigration);
        var after = await SchemaAsync(db);

        foreach (var (name, sql) in before) Assert.Equal(sql, after[name]);               // every existing table and index is byte-for-byte the same
        var added = after.Keys.Except(before.Keys).Where(k => k != AiDbContext.HistoryTable).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[]
        {
            "AiModelPrices", "AiProviderEvents", "AiProviderSettings", "AiUsageRecords",
            "IX_AiModelPrices_ProviderId_Model_EffectiveFromUtc", "IX_AiProviderEvents_CreatedUtc", "IX_AiProviderEvents_ProviderId_CreatedUtc",
            "IX_AiProviderSettings_ProviderId", "IX_AiUsageRecords_CreatedUtc", "IX_AiUsageRecords_Gateway_CreatedUtc", "IX_AiUsageRecords_RequestId",
        }.OrderBy(n => n, StringComparer.Ordinal), added);
    }

    [Fact]
    public async Task Existing_data_survives_the_migration_and_the_latest_migration_is_this_one()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        await db.Database.MigrateAsync();                                                  // previous -> latest, as the application does at start-up
        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Follows"));
        Assert.Equal(ThisMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(0, await ScalarAsync(db, "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId LIKE '%AddAiRouting%'"));   // never recorded in the application's own history
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Rolling_the_migration_back_removes_only_the_router_tables()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var before = await SchemaAsync(db);
        await db.GetService<IMigrator>().MigrateAsync(ThisMigration);
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        before.Remove(AiDbContext.HistoryTable);                                           // the history table itself is created by the first migrate
        var restored = await SchemaAsync(db); restored.Remove(AiDbContext.HistoryTable);
        Assert.Equal(before.OrderBy(k => k.Key), restored.OrderBy(k => k.Key));
    }

    [Fact]
    public async Task The_tables_hold_no_prompt_response_message_user_or_key_columns_and_the_checks_hold()
    {
        await using var db = NewDb();
        await db.GetService<IMigrator>().MigrateAsync(ThisMigration);

        var usage = (await ColumnsAsync(db, "AiUsageRecords")).Select(c => c.ToLowerInvariant()).ToList();
        foreach (var forbidden in new[] { "prompt", "response", "message", "body", "text", "user", "email", "name", "key", "secret", "password", "content" })
            Assert.DoesNotContain(usage, c => c.Contains(forbidden));                      // usage rows are counts and codes: nothing that could hold a prompt or a person

        var settings = (await ColumnsAsync(db, "AiProviderSettings")).Select(c => c.ToLowerInvariant());
        Assert.DoesNotContain(settings, c => c.Contains("key") || c.Contains("secret") || c.Contains("password"));

        await Assert.ThrowsAsync<SqliteException>(() => ExecAsync(db, "INSERT INTO AiUsageRecords (RequestId, Attempt, CreatedUtc, Gateway, Model, Independence, Capability, DataClass, Outcome, InputTokens, OutputTokens, TokensEstimated, LatencyMs, ServedFromCache) " +
            "VALUES ('00000000-0000-0000-0000-000000000000', 0, '2026-01-01', 'g', 'm', 'independent', 'Chat', 'PublicCatalog', 'success', 1, 1, 0, 1, 0)"));   // Attempt must be at least 1
        await Assert.ThrowsAsync<SqliteException>(() => ExecAsync(db, "INSERT INTO AiModelPrices (ProviderId, Model, InputUsdPer1M, OutputUsdPer1M, EffectiveFromUtc, SourceUrl, VerifiedUtc) VALUES ('p', 'm', -1, 0, '2026-01-01', 'https://x', '2026-01-01')"));
    }
}
