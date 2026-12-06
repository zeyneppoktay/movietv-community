using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

// Phase B, Step B1: the messaging data layer and the AddMessaging migration.
// How the migration is verified (every test uses its own throwaway SQLite FILE in the temp folder, deleted afterwards; no web factory,
// no shipped or original database is involved):
//  * Migration_only_adds_the_four_messaging_tables_and_leaves_every_existing_table_byte_identical: a database is migrated to the
//    previous migration (AddFollowsAndPrivacy), the SQL of every existing table and index is recorded, the database is migrated to the
//    latest migration, and the recorded SQL must be unchanged and the only new tables must be the four messaging tables.
//  * Migration_from_previous_schema_keeps_existing_data: users and follows inserted with raw SQL before the upgrade are still there afterwards.
//  * Migrating_down_removes_only_the_messaging_tables: latest -> previous, the old data (including follows) survives.
//  * Model_matches_the_migration_snapshot: HasPendingModelChanges() is false.
// Foreign keys are on for every connection (Microsoft.Data.Sqlite default), as in the app, so the cascade tests exercise real behaviour.
public class MessagingDataTests : IDisposable
{
    private const string PreviousMigration = "20261124131234_AddFollowsAndPrivacy";
    private static readonly string[] MessagingTables = { "Conversations", "MemberBlocks", "MessageReports", "Messages" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"movietv-msg-{Guid.NewGuid():N}");
    private readonly string _path;

    public MessagingDataTests()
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

    private static ApplicationUser NewUser(string name, bool sample = false, bool isPublic = false) =>
        new() { UserName = name, Email = $"{name}@example.com", DisplayName = name, IsSample = sample, IsProfilePublic = isPublic };

    /// <summary>Two users and a conversation between them, stored in canonical order.</summary>
    private static async Task<(string a, string b, Conversation conv)> PairAsync(AppDbContext db)
    {
        var ua = NewUser("alice"); var ub = NewUser("bob");
        db.Users.AddRange(ua, ub);
        await db.SaveChangesAsync();
        var (low, high) = ConversationPair.Canonical(ua.Id, ub.Id);
        var c = new Conversation { UserLowId = low, UserHighId = high };
        db.Conversations.Add(c);
        await db.SaveChangesAsync();
        return (ua.Id, ub.Id, c);
    }

    private static string Detail(Exception ex) => ex.InnerException?.Message ?? ex.Message;

    // ---------------------------------------------------------------- model / snapshot

    [Fact]
    public async Task Model_matches_the_migration_snapshot()
    {
        await using var db = NewDb();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task The_message_length_limit_in_the_contract_matches_the_model()
    {
        await using var db = NewDb();
        Assert.Equal(MessagingLimits.MaxBodyLength, db.Model.FindEntityType(typeof(Message))!.FindProperty(nameof(Message.Body))!.GetMaxLength());
        Assert.Equal(MessagingLimits.MaxBodyLength, db.Model.FindEntityType(typeof(MessageReport))!.FindProperty(nameof(MessageReport.SnapshotBody))!.GetMaxLength());
        Assert.Equal(MessagingLimits.MaxNoteLength, db.Model.FindEntityType(typeof(MessageReport))!.FindProperty(nameof(MessageReport.Note))!.GetMaxLength());
        Assert.Equal(MessagingLimits.MaxClientTokenLength, db.Model.FindEntityType(typeof(Message))!.FindProperty(nameof(Message.ClientToken))!.GetMaxLength());
    }

    // ---------------------------------------------------------------- Conversation

    [Fact]
    public async Task A_conversation_with_messages_can_be_stored_and_read_back()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, c) = await PairAsync(db);
        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = "Hello", ClientToken = "t1" });
        await db.SaveChangesAsync();

        await using var db2 = NewDb();
        var read = await db2.Conversations.Include(x => x.Messages).SingleAsync();
        Assert.Equal(DateTimeKind.Utc, read.CreatedUtc.Kind);
        Assert.Single(read.Messages);
        Assert.Equal("Hello", read.Messages[0].Body);
        Assert.Equal(a, read.Messages[0].SenderId);
        Assert.Equal(DateTimeKind.Utc, read.Messages[0].CreatedUtc.Kind);
        Assert.Null(read.Messages[0].DeletedUtc);
        Assert.Contains(read.UserLowId, new[] { a, b });
    }

    [Fact]
    public async Task A_pair_can_have_only_one_conversation()
    {
        await using var db = await MigratedDbAsync();
        var (_, _, c) = await PairAsync(db);
        db.Conversations.Add(new Conversation { UserLowId = c.UserLowId, UserHighId = c.UserHighId });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_conversation_must_store_its_members_in_canonical_order_which_also_rules_out_talking_to_yourself()
    {
        await using var db = await MigratedDbAsync();
        var (_, _, c) = await PairAsync(db);
        await using var db2 = NewDb();

        // reversed order is refused (it would let the same pair exist twice under two spellings)
        db2.Conversations.Add(new Conversation { UserLowId = c.UserHighId, UserHighId = c.UserLowId });
        var reversed = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
        Assert.Contains("CK_Conversations_PairOrder", Detail(reversed));
        db2.ChangeTracker.Clear();

        db2.Conversations.Add(new Conversation { UserLowId = c.UserLowId, UserHighId = c.UserLowId });
        var self = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
        Assert.Contains("CK_Conversations_PairOrder", Detail(self));
    }

    [Fact]
    public async Task A_conversation_with_an_unknown_member_is_rejected_by_the_foreign_key()
    {
        await using var db = await MigratedDbAsync();
        var u = NewUser("solo");
        db.Users.Add(u);
        await db.SaveChangesAsync();
        var (low, high) = ConversationPair.Canonical(u.Id, "no-such-user");
        db.Conversations.Add(new Conversation { UserLowId = low, UserHighId = high });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ---------------------------------------------------------------- Message

    [Theory]
    [InlineData("")]                       // not deleted, so it must have text
    public async Task A_live_message_cannot_be_blank(string body)
    {
        await using var db = await MigratedDbAsync();
        var (a, _, c) = await PairAsync(db);
        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = body });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Messages_Body", Detail(ex));
    }

    [Fact]
    public async Task A_message_can_have_at_most_2000_characters()
    {
        await using var db = await MigratedDbAsync();
        var (a, _, c) = await PairAsync(db);
        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = new string('x', 2000) });
        await db.SaveChangesAsync();                                   // exactly the limit is fine

        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = new string('x', 2001) });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Messages_Body", Detail(ex));
    }

    [Fact]
    public async Task An_unsent_message_must_have_a_blank_body_and_a_live_one_must_not_be_marked_deleted_with_text()
    {
        await using var db = await MigratedDbAsync();
        var (a, _, c) = await PairAsync(db);

        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = "", DeletedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();                                   // unsent and blank: fine

        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = "still here", DeletedUtc = DateTime.UtcNow });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Messages_Body", Detail(ex));               // "deleted" with the text kept is refused: unsend really erases
    }

    [Fact]
    public async Task A_client_token_is_unique_per_sender_but_missing_tokens_and_other_senders_are_fine()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, c) = await PairAsync(db);
        db.Messages.AddRange(
            new Message { ConversationId = c.Id, SenderId = a, Body = "1", ClientToken = "same" },
            new Message { ConversationId = c.Id, SenderId = b, Body = "2", ClientToken = "same" },   // another sender: allowed
            new Message { ConversationId = c.Id, SenderId = a, Body = "3" },
            new Message { ConversationId = c.Id, SenderId = a, Body = "4" });                         // no token: any number
        await db.SaveChangesAsync();

        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = a, Body = "dup", ClientToken = "same" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_a_conversation_removes_its_messages_in_the_database()
    {
        await using var db = await MigratedDbAsync();
        var (a, _, c) = await PairAsync(db);
        db.Messages.AddRange(new Message { ConversationId = c.Id, SenderId = a, Body = "x" }, new Message { ConversationId = c.Id, SenderId = a, Body = "y" });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Conversations.Where(x => x.Id == c.Id).ExecuteDeleteAsync());   // set-based: only the FK can cascade
        Assert.Equal(0, await db.Messages.CountAsync());
    }

    [Fact]
    public async Task Deleting_a_member_removes_their_conversations_and_messages_but_not_the_other_member()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, c) = await PairAsync(db);
        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = b, Body = "from bob" });
        await db.SaveChangesAsync();

        Assert.Equal(1, await db.Users.Where(u => u.Id == a).ExecuteDeleteAsync());
        Assert.Equal(0, await db.Conversations.CountAsync());
        Assert.Equal(0, await db.Messages.CountAsync());
        Assert.True(await db.Users.AnyAsync(u => u.Id == b));
    }

    [Fact]
    public async Task A_message_from_an_unknown_sender_is_rejected_by_the_foreign_key()
    {
        await using var db = await MigratedDbAsync();
        var (_, _, c) = await PairAsync(db);
        db.Messages.Add(new Message { ConversationId = c.Id, SenderId = "no-such-user", Body = "x" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ---------------------------------------------------------------- MessageReport

    private static MessageReport Report(string reporter, string reported, int messageId, string body = "bad words") => new()
    {
        MessageId = messageId, ReporterId = reporter, ReportedUserId = reported, SnapshotBody = body,
        SnapshotSentUtc = DateTime.UtcNow, SnapshotSenderUserName = "sender", Reason = ReportReason.Harassment,
    };

    [Fact]
    public async Task A_report_stores_enums_as_text_and_defaults_to_open()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, _) = await PairAsync(db);
        db.MessageReports.Add(Report(a, b, 1));
        await db.SaveChangesAsync();

        var r = await db.MessageReports.SingleAsync();
        Assert.Equal(ReportStatus.Open, r.Status);
        Assert.Equal(DateTimeKind.Utc, r.SnapshotSentUtc.Kind);
        await using var raw = NewDb();
        var conn = raw.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Reason || '/' || Status FROM MessageReports";
        Assert.Equal("Harassment/Open", (string?)await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task A_report_survives_the_message_being_unsent_and_the_whole_conversation_being_deleted()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, c) = await PairAsync(db);
        var m = new Message { ConversationId = c.Id, SenderId = b, Body = "bad words" };
        db.Messages.Add(m);
        await db.SaveChangesAsync();
        db.MessageReports.Add(Report(a, b, m.Id, "bad words"));
        await db.SaveChangesAsync();

        await db.Messages.Where(x => x.Id == m.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Body, "").SetProperty(x => x.DeletedUtc, DateTime.UtcNow));
        Assert.Equal("bad words", (await db.MessageReports.AsNoTracking().SingleAsync()).SnapshotBody);   // the snapshot is the evidence

        await db.Conversations.Where(x => x.Id == c.Id).ExecuteDeleteAsync();                              // messages cascade away
        Assert.Equal(0, await db.Messages.CountAsync());
        Assert.Equal("bad words", (await db.MessageReports.AsNoTracking().SingleAsync()).SnapshotBody);   // the report does not
    }

    [Fact]
    public async Task A_member_can_report_a_message_only_once_and_cannot_report_themselves()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, _) = await PairAsync(db);
        db.MessageReports.Add(Report(a, b, 7));
        await db.SaveChangesAsync();

        db.MessageReports.Add(Report(a, b, 7));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.MessageReports.Add(Report(b, a, 7));          // a different reporter of the same message id is a different row
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        db.MessageReports.Add(Report(a, a, 8));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_MessageReports_NoSelf", Detail(ex));
    }

    [Fact]
    public async Task A_report_gives_an_administrator_no_route_to_the_rest_of_the_conversation()
    {
        await using var db = await MigratedDbAsync();
        var type = db.Model.FindEntityType(typeof(MessageReport))!;

        // no foreign key and no navigation to messages or conversations, and no conversation id column
        Assert.DoesNotContain(type.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(Message) || fk.PrincipalEntityType.ClrType == typeof(Conversation));
        Assert.DoesNotContain(type.GetNavigations(), n => n.TargetEntityType.ClrType == typeof(Message) || n.TargetEntityType.ClrType == typeof(Conversation));
        Assert.Null(type.FindProperty("ConversationId"));
        Assert.DoesNotContain(typeof(AdminMessageReportDto).GetProperties(), p => p.Name.Contains("Conversation", StringComparison.OrdinalIgnoreCase) || p.Name == "MessageId");

        // and the database agrees: the only foreign keys of the table point at the two members
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT group_concat(\"table\") FROM pragma_foreign_key_list('MessageReports')";
        Assert.Equal("AspNetUsers,AspNetUsers", (string?)await cmd.ExecuteScalarAsync());
    }

    // ---------------------------------------------------------------- MemberBlock

    [Fact]
    public async Task A_block_is_unique_per_direction_cannot_target_yourself_and_cascades_with_the_member()
    {
        await using var db = await MigratedDbAsync();
        var (a, b, _) = await PairAsync(db);
        db.MemberBlocks.Add(new MemberBlock { BlockerId = a, BlockedId = b });
        await db.SaveChangesAsync();

        db.MemberBlocks.Add(new MemberBlock { BlockerId = a, BlockedId = b });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.MemberBlocks.Add(new MemberBlock { BlockerId = b, BlockedId = a });      // the reverse direction is its own row
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        db.MemberBlocks.Add(new MemberBlock { BlockerId = a, BlockedId = a });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_MemberBlocks_NoSelf", Detail(ex));
        db.ChangeTracker.Clear();

        await db.Users.Where(u => u.Id == a).ExecuteDeleteAsync();
        Assert.Equal(0, await db.MemberBlocks.CountAsync());                          // both rows involved a
    }

    // ---------------------------------------------------------------- the eligibility rule against the real schema

    [Fact]
    public async Task The_eligibility_rule_in_C_sharp_and_in_SQL_give_the_same_answer_for_every_pair_of_members()
    {
        await using var db = await MigratedDbAsync();
        var kinds = new[]
        {
            NewUser("pub1", isPublic: true), NewUser("pub2", isPublic: true), NewUser("priv1"), NewUser("priv2"),
            NewUser("samplepub", sample: true, isPublic: true), NewUser("samplepriv", sample: true),
        };
        db.Users.AddRange(kinds);
        await db.SaveChangesAsync();

        foreach (var initiator in kinds)
        {
            var viaSql = (await db.Users.AsNoTracking()
                .Where(Visibility.Members(initiator.Id)).Where(MessagingEligibility.NotSampleNotSelf(initiator.Id))
                .Select(u => u.UserName!).ToListAsync()).OrderBy(n => n).ToArray();
            var viaCode = kinds.Where(t => MessagingEligibility.CanBeTarget(t.IsSample, t.IsProfilePublic, t.Id, initiator.Id))
                .Select(t => t.UserName!).OrderBy(n => n).ToArray();
            Assert.Equal(viaCode, viaSql);
        }
    }

    // ---------------------------------------------------------------- migration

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

    /// <summary>name -> CREATE statement for every table and index (internal sqlite_ objects have no SQL and are skipped).</summary>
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
        await ExecAsync(db, "INSERT INTO Reviews (UserId, TmdbId, MediaType, Title, Body, CreatedUtc, IsSample, IsRemoved) VALUES ('id-olduser1', 603, 'Movie', 'The Matrix', 'Still great', '2026-03-02 00:00:00', 0, 0)");
        return db;
    }

    [Fact]
    public async Task Migration_only_adds_the_four_messaging_tables_and_leaves_every_existing_table_and_index_unchanged()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var before = await SchemaAsync(db);
        Assert.DoesNotContain(MessagingTables, before.ContainsKey);

        await db.GetService<IMigrator>().MigrateAsync("20261126181918_AddMessaging");   // previous -> AddMessaging: the migration this test is about
        var after = await SchemaAsync(db);

        foreach (var (name, sql) in before) Assert.Equal(sql, after[name]);    // nothing that existed was altered or dropped
        var added = after.Keys.Except(before.Keys).ToList();
        Assert.Equal(MessagingTables, added.Where(n => !n.StartsWith("IX_")).OrderBy(n => n).ToArray());
        Assert.All(added.Where(n => n.StartsWith("IX_")), n => Assert.Contains(MessagingTables, t => n.StartsWith("IX_" + t + "_")));
    }

    [Fact]
    public async Task Migration_from_previous_schema_keeps_existing_data_and_the_new_tables_work()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        await db.Database.MigrateAsync();

        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Follows WHERE FollowerId = 'id-olduser1' AND FolloweeId = 'id-olduser2'"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Reviews WHERE Title = 'The Matrix' AND Body = 'Still great'"));
        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers WHERE IsProfilePublic = 1"));   // existing privacy settings untouched
        foreach (var t in MessagingTables) Assert.Equal(0, await ScalarAsync(db, $"SELECT COUNT(*) FROM {t}"));

        var (low, high) = ConversationPair.Canonical("id-olduser1", "id-olduser2");
        db.Conversations.Add(new Conversation { UserLowId = low, UserHighId = high });
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.Conversations.CountAsync());
    }

    [Fact]
    public async Task Migrating_down_removes_only_the_messaging_tables_and_keeps_the_older_data()
    {
        await using var db = await PreviousSchemaWithDataAsync();
        var previousSchema = await SchemaAsync(db);
        await db.Database.MigrateAsync();
        var (low, high) = ConversationPair.Canonical("id-olduser1", "id-olduser2");
        db.Conversations.Add(new Conversation { UserLowId = low, UserHighId = high });
        await db.SaveChangesAsync();

        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);          // latest -> previous

        foreach (var t in MessagingTables) Assert.Equal(0, await ScalarAsync(db, $"SELECT COUNT(*) FROM sqlite_master WHERE name = '{t}'"));
        Assert.Equal(previousSchema, await SchemaAsync(db));                        // exactly the previous schema again
        Assert.Equal(2, await ScalarAsync(db, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Follows"));
        Assert.Equal(1, await ScalarAsync(db, "SELECT COUNT(*) FROM Reviews"));
    }
}
