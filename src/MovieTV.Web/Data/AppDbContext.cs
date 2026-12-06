using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

public class AppDbContext : IdentityDbContext<ApplicationUser>
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<UserPreferences> UserPreferences => Set<UserPreferences>();
    public DbSet<Watchlist> Watchlists => Set<Watchlist>();
    public DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<Follow> Follows => Set<Follow>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageReport> MessageReports => Set<MessageReport>();
    public DbSet<MemberBlock> MemberBlocks => Set<MemberBlock>();
    public DbSet<FeedLike> FeedLikes => Set<FeedLike>();
    public DbSet<TmdbCacheEntry> TmdbCache => Set<TmdbCacheEntry>();

    // SQLite stores dates without a time zone. Everything we store is UTC, so mark values as UTC when they are read back
    // (otherwise JSON dates have no "Z" and browsers treat them as local time).
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    private class UtcDateTimeConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>
    {
        public UtcDateTimeConverter() : base(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
    }

    private class NullableUtcDateTimeConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime?, DateTime?>
    {
        public NullableUtcDateTimeConverter() : base(v => v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v) { }
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.DisplayName).HasMaxLength(40).IsRequired();
            e.Property(u => u.Bio).HasMaxLength(300);
            e.Property(u => u.IsProfilePublic).HasDefaultValue(false);
            e.Property(u => u.ShowInSimilarity).HasDefaultValue(false);
        });

        b.Entity<Follow>(e =>
        {
            e.HasOne(f => f.Follower).WithMany(u => u.Following)
                .HasForeignKey(f => f.FollowerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(f => f.Followee).WithMany(u => u.Followers)
                .HasForeignKey(f => f.FolloweeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(f => new { f.FollowerId, f.FolloweeId }).IsUnique();
            e.HasIndex(f => f.FolloweeId);
            e.ToTable(t => t.HasCheckConstraint("CK_Follows_NoSelf", "FollowerId <> FolloweeId"));
        });

        // ---- Phase B: direct messaging ----
        b.Entity<Conversation>(e =>
        {
            e.HasOne(c => c.UserLow).WithMany().HasForeignKey(c => c.UserLowId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.UserHigh).WithMany().HasForeignKey(c => c.UserHighId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.UserLowId, c.UserHighId }).IsUnique();          // one conversation per pair
            e.HasIndex(c => new { c.UserLowId, c.LastMessageUtc });                 // inbox ordering for either side
            e.HasIndex(c => new { c.UserHighId, c.LastMessageUtc });
            e.Property(c => c.StartedById).HasMaxLength(450);
            e.HasIndex(c => new { c.StartedById, c.CreatedUtc });                   // "10 new conversations per day" per starter
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Conversations_PairOrder", "UserLowId < UserHighId");   // canonical order, so no self-conversation
                t.HasCheckConstraint("CK_Conversations_Starter", "StartedById IS NULL OR StartedById = UserLowId OR StartedById = UserHighId");
            });
        });

        // ---- Friends activity feed: only likes are stored; activities are derived at read time ----
        b.Entity<FeedLike>(e =>
        {
            e.HasOne(l => l.User).WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(l => l.ActivityKey).HasMaxLength(FeedLike.MaxKeyLength).IsRequired();
            e.HasIndex(l => new { l.UserId, l.ActivityKey }).IsUnique();             // one like per member per activity
            e.HasIndex(l => l.ActivityKey);                                          // like counts per activity
            e.ToTable(t => t.HasCheckConstraint("CK_FeedLikes_Key", "length(ActivityKey) > 0"));
        });

        b.Entity<Message>(e =>
        {
            e.HasOne(m => m.Conversation).WithMany(c => c.Messages).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(m => m.Sender).WithMany().HasForeignKey(m => m.SenderId).OnDelete(DeleteBehavior.Cascade);
            e.Property(m => m.Body).HasMaxLength(2000).IsRequired();
            e.Property(m => m.ClientToken).HasMaxLength(64);
            e.HasIndex(m => new { m.ConversationId, m.Id });
            e.HasIndex(m => new { m.SenderId, m.CreatedUtc });                      // per-user send throttle
            e.HasIndex(m => new { m.SenderId, m.ClientToken }).IsUnique();         // idempotent retries (NULL tokens never collide)
            e.ToTable(t => t.HasCheckConstraint("CK_Messages_Body",
                "(DeletedUtc IS NULL AND length(Body) BETWEEN 1 AND 2000) OR (DeletedUtc IS NOT NULL AND Body = '')"));
        });

        b.Entity<MessageReport>(e =>
        {
            // MessageId is intentionally a plain column (no foreign key, no navigation): the report holds a snapshot of ONE message
            // and must give an administrator no route to the conversation it came from.
            e.HasOne(r => r.Reporter).WithMany().HasForeignKey(r => r.ReporterId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(r => r.ReportedUser).WithMany().HasForeignKey(r => r.ReportedUserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.SnapshotBody).HasMaxLength(2000).IsRequired();
            e.Property(r => r.SnapshotSenderUserName).HasMaxLength(256).IsRequired();
            e.Property(r => r.Reason).HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Note).HasMaxLength(500);
            e.Property(r => r.ReviewedBy).HasMaxLength(256);
            e.Property(r => r.ResolutionNote).HasMaxLength(500);
            e.HasIndex(r => new { r.ReporterId, r.MessageId }).IsUnique();         // one report per reporter per message
            e.HasIndex(r => new { r.Status, r.CreatedUtc });
            e.HasIndex(r => r.ReportedUserId);
            e.ToTable(t => t.HasCheckConstraint("CK_MessageReports_NoSelf", "ReporterId <> ReportedUserId"));
        });

        b.Entity<MemberBlock>(e =>
        {
            e.HasOne(x => x.Blocker).WithMany().HasForeignKey(x => x.BlockerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Blocked).WithMany().HasForeignKey(x => x.BlockedId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.BlockerId, x.BlockedId }).IsUnique();
            e.HasIndex(x => x.BlockedId);
            e.ToTable(t => t.HasCheckConstraint("CK_MemberBlocks_NoSelf", "BlockerId <> BlockedId"));
        });

        b.Entity<UserPreferences>(e =>
        {
            e.HasIndex(p => p.UserId).IsUnique();
            e.HasOne(p => p.User).WithOne(u => u.Preferences)
                .HasForeignKey<UserPreferences>(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(p => p.FavoriteGenres).HasMaxLength(300);
            e.Property(p => p.AvoidGenres).HasMaxLength(300);
        });

        b.Entity<Watchlist>(e =>
        {
            e.HasOne(w => w.User).WithMany(u => u.Watchlists)
                .HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(w => w.UserId);
            e.Property(w => w.Name).HasMaxLength(60).IsRequired();
        });

        b.Entity<WatchlistItem>(e =>
        {
            e.HasOne(i => i.Watchlist).WithMany(w => w.Items)
                .HasForeignKey(i => i.WatchlistId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(i => new { i.WatchlistId, i.TmdbId, i.MediaType }).IsUnique();
            e.HasIndex(i => i.Status);
            e.Property(i => i.Status).HasConversion<string>().HasMaxLength(12);
            e.Property(i => i.MediaType).HasConversion<string>().HasMaxLength(8);
            e.Property(i => i.Title).HasMaxLength(200).IsRequired();
            e.Property(i => i.PosterPath).HasMaxLength(200);
        });

        b.Entity<Review>(e =>
        {
            e.HasOne(r => r.User).WithMany(u => u.Reviews)
                .HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.UserId, r.TmdbId, r.MediaType }).IsUnique();
            e.HasIndex(r => new { r.TmdbId, r.MediaType });
            e.Property(r => r.MediaType).HasConversion<string>().HasMaxLength(8);
            e.Property(r => r.Body).HasMaxLength(2000).IsRequired();
            e.Property(r => r.RemovedReason).HasMaxLength(200);
            e.Property(r => r.RemovedBy).HasMaxLength(40);
            e.Property(r => r.Title).HasMaxLength(200).IsRequired();
            e.HasIndex(r => new { r.IsRemoved, r.CreatedUtc });
        });

        b.Entity<Rating>(e =>
        {
            e.HasOne(r => r.User).WithMany(u => u.Ratings)
                .HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.UserId, r.TmdbId, r.MediaType }).IsUnique();
            e.HasIndex(r => new { r.TmdbId, r.MediaType });
            e.Property(r => r.MediaType).HasConversion<string>().HasMaxLength(8);
            e.ToTable(t => t.HasCheckConstraint("CK_Ratings_Stars", "Stars >= 0.5 AND Stars <= 5"));
        });

        b.Entity<TmdbCacheEntry>(e =>
        {
            e.HasIndex(c => c.Key).IsUnique();
            e.HasIndex(c => c.ExpiresUtc);
            e.Property(c => c.Key).HasMaxLength(300).IsRequired();
        });
    }
}
