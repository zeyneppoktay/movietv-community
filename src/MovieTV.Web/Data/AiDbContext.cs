using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>
/// Governance data of the multi-provider AI router (provider overrides, reference prices, usage records, audit events). It is a
/// separate context with its own migrations history table (<see cref="HistoryTable"/>) in the same SQLite file, so the router can
/// be added or removed without touching the application's own migration chain (AppDbContext). It has no foreign keys to other tables
/// and stores no prompts, no user ids and no keys.
/// </summary>
public class AiDbContext : DbContext
{
    public const string HistoryTable = "__AiMigrationsHistory";

    public AiDbContext(DbContextOptions<AiDbContext> options) : base(options) { }

    public DbSet<AiProviderSetting> AiProviderSettings => Set<AiProviderSetting>();
    public DbSet<AiModelPrice> AiModelPrices => Set<AiModelPrice>();
    public DbSet<AiUsageRecord> AiUsageRecords => Set<AiUsageRecord>();
    public DbSet<AiProviderEvent> AiProviderEvents => Set<AiProviderEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // ---- Multi-provider AI router (admin-only governance data; no prompts, no user ids, no keys) ----
        b.Entity<AiProviderSetting>(e =>
        {
            e.Property(s => s.ProviderId).HasMaxLength(40).IsRequired();
            e.Property(s => s.Models).HasMaxLength(1500);
            e.Property(s => s.UpdatedBy).HasMaxLength(450);
            e.HasIndex(s => s.ProviderId).IsUnique();
        });

        b.Entity<AiModelPrice>(e =>
        {
            e.Property(p => p.ProviderId).HasMaxLength(40).IsRequired();
            e.Property(p => p.Model).HasMaxLength(120).IsRequired();
            e.Property(p => p.SourceUrl).HasMaxLength(300).IsRequired();
            e.HasIndex(p => new { p.ProviderId, p.Model, p.EffectiveFromUtc }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_AiModelPrices_NonNegative", "InputUsdPer1M >= 0 AND OutputUsdPer1M >= 0"));
        });

        b.Entity<AiUsageRecord>(e =>
        {
            e.Property(r => r.Gateway).HasMaxLength(40).IsRequired();
            e.Property(r => r.UpstreamHost).HasMaxLength(80);
            e.Property(r => r.Model).HasMaxLength(120).IsRequired();
            e.Property(r => r.CapacityGroup).HasMaxLength(40);
            e.Property(r => r.Independence).HasMaxLength(12).IsRequired();
            e.Property(r => r.Capability).HasMaxLength(20).IsRequired();
            e.Property(r => r.DataClass).HasMaxLength(16).IsRequired();
            e.Property(r => r.Outcome).HasMaxLength(24).IsRequired();
            e.Property(r => r.SelectionReason).HasMaxLength(120);
            e.Property(r => r.FallbackReason).HasMaxLength(120);
            e.Property(r => r.ErrorCode).HasMaxLength(60);
            e.Property(r => r.QuotaState).HasMaxLength(80);
            e.HasIndex(r => r.CreatedUtc);                                           // retention sweep and date-range reports
            e.HasIndex(r => new { r.Gateway, r.CreatedUtc });                       // per-provider usage
            e.HasIndex(r => r.RequestId);
            e.ToTable(t => t.HasCheckConstraint("CK_AiUsageRecords_Counts", "InputTokens >= 0 AND OutputTokens >= 0 AND Attempt >= 1 AND LatencyMs >= 0"));
        });

        b.Entity<AiProviderEvent>(e =>
        {
            e.Property(v => v.Kind).HasMaxLength(32).IsRequired();
            e.Property(v => v.ProviderId).HasMaxLength(40);
            e.Property(v => v.Model).HasMaxLength(120);
            e.Property(v => v.Detail).HasMaxLength(300);
            e.Property(v => v.ActorUserId).HasMaxLength(450);
            e.HasIndex(v => v.CreatedUtc);
            e.HasIndex(v => new { v.ProviderId, v.CreatedUtc });
        });
    }
}
