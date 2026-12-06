using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The dashboard's numbers: measured usage, reference (list-price) cost and provider-billed cost are three separate figures, estimated
/// tokens are flagged, unpriced models are never given an invented price, and the 90-day retention sweep deletes old rows.
/// </summary>
public class AiGovernanceTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiGovernanceTests(AppFactory f) => _f = f;

    private static AiUsageRecord Row(string gateway, string model, string outcome, int input = 0, int output = 0, bool estimated = false, double? billed = null, Guid? request = null, string capability = "Compare") => new()
    {
        RequestId = request ?? Guid.NewGuid(), Attempt = 1, Gateway = gateway, Model = model, Independence = "independent", Capability = capability, DataClass = "PublicCatalog",
        Outcome = outcome, InputTokens = input, OutputTokens = output, TokensEstimated = estimated, BilledUsd = billed, LatencyMs = 120,
    };

    private async Task<JsonElement> UsageAsync(HttpClient admin) => await admin.GetFromJsonAsync<JsonElement>("/api/admin/ai/usage?days=7");

    [Fact]
    public async Task Measured_usage_reference_cost_and_billed_cost_are_separate_and_unpriced_models_get_no_invented_price()
    {
        var admin = await Community.AdminAsync(_f);
        var before = (await UsageAsync(admin)).GetProperty("totals");
        double B(string name) => before.GetProperty(name).GetDouble();

        var log = _f.Services.GetRequiredService<AiUsageLogger>();
        log.Log(Row("groq", "openai/gpt-oss-20b", "success", 1_000_000, 500_000));                    // list price 0.075 in / 0.30 out per 1M: 0.075 + 0.15
        log.Log(Row("groq", "openai/gpt-oss-120b", "success", 0, 0, billed: 0.5));                    // the provider itself reported a cost of 0.5
        log.Log(Row("openrouter-free", "vendor/model:free", "success", 10_000, 2_000, estimated: true));   // no list price exists for a ':free' model
        log.Log(Row("groq", "openai/gpt-oss-20b", "rate_limited"));
        log.Log(Row("mock", "rule-based", "mock_fallback"));
        await log.FlushAsync(TimeSpan.FromSeconds(10));

        var after = await UsageAsync(admin);
        var t = after.GetProperty("totals");
        double D(string name) => t.GetProperty(name).GetDouble() - B(name);

        Assert.Equal(4, D("attempts"));                                                   // the demo AI is not a provider attempt
        Assert.Equal(3, D("successes")); Assert.Equal(1, D("failures")); Assert.Equal(1, D("mockAnswers"));
        Assert.Equal(1_010_000, D("inputTokens")); Assert.Equal(502_000, D("outputTokens"));
        Assert.Equal(1, D("estimatedTokenAttempts"));                                     // estimated tokens are counted apart from reported ones
        Assert.Equal(0.225, D("referenceCostUsd"), 6);                                    // only priced models contribute to the reference cost
        Assert.Equal(1, D("unpricedAttempts"));
        Assert.Equal(0.5, D("billedCostUsd"), 6); Assert.Equal(1, D("billedReportedAttempts"));   // billed is never inferred from a price list

        var rows = after.GetProperty("byProvider").EnumerateArray().ToList();
        var priced = rows.First(r => r.GetProperty("model").GetString() == "openai/gpt-oss-20b");
        Assert.True(priced.GetProperty("referenceCostUsd").GetDouble() >= 0.225); Assert.Contains("groq.com", priced.GetProperty("priceSource").GetString());
        var free = rows.First(r => r.GetProperty("gateway").GetString() == "openrouter-free");
        Assert.Equal(JsonValueKind.Null, free.GetProperty("referenceCostUsd").ValueKind);   // "no list price", not zero
        Assert.DoesNotContain(rows, r => r.GetProperty("gateway").GetString() == "mock");
        Assert.DoesNotContain("prompt", after.GetRawText(), StringComparison.OrdinalIgnoreCase);   // the report holds counts and codes, never a prompt
    }

    [Fact]
    public async Task The_provider_list_shows_persisted_attempts_and_the_fallback_list_shows_recent_fallbacks()
    {
        var admin = await Community.AdminAsync(_f);
        var log = _f.Services.GetRequiredService<AiUsageLogger>(); var id = Guid.NewGuid();
        var first = Row("cloudflare", "@cf/openai/gpt-oss-20b", "unavailable", request: id); var second = Row("groq", "openai/gpt-oss-20b", "success", 10, 5, request: id);
        second.Attempt = 2; second.FallbackReason = "after:unavailable";
        log.Log(first); log.Log(second); await log.FlushAsync(TimeSpan.FromSeconds(10));

        var providers = await admin.GetFromJsonAsync<JsonElement>("/api/admin/ai/providers");
        var cf = providers.EnumerateArray().Single(p => p.GetProperty("id").GetString() == "cloudflare");
        Assert.True(cf.GetProperty("attempts").GetInt64() >= 1); Assert.True(cf.GetProperty("failures").GetInt64() >= 1);

        var usage = await UsageAsync(admin);
        Assert.Contains(usage.GetProperty("fallbacks").EnumerateArray(), f => f.GetProperty("gateway").GetString() == "groq" && f.GetProperty("reason").GetString() == "after:unavailable");
    }

    [Fact]
    public void Reference_prices_are_effective_dated_official_list_prices_and_models_without_a_list_price_have_none()
    {
        var before = ReferencePriceBook.Find("gemini-free", "gemini-3.8-flash", new DateOnly(2026, 12, 31));
        var after = ReferencePriceBook.Find("gemini-free", "gemini-3.8-flash", new DateOnly(2027, 1, 1));
        Assert.Equal((0.75, 3.75), (before!.InputUsdPer1M, before.OutputUsdPer1M)); Assert.Equal((1.50, 7.50), (after!.InputUsdPer1M, after.OutputUsdPer1M));
        Assert.Null(ReferencePriceBook.Find("openrouter-free", "any:free", new DateOnly(2026, 11, 28)));
        Assert.Null(ReferencePriceBook.Find("ollama-local", "granite3.3:2b", new DateOnly(2026, 11, 28)));
        Assert.All(ReferencePriceBook.Defaults, p => { Assert.StartsWith("https://", p.SourceUrl); Assert.True(p.VerifiedOn >= new DateOnly(2026, 11, 28)); });
        Assert.Equal(0.225, ReferencePriceBook.Cost(ReferencePriceBook.Find("groq", "openai/gpt-oss-20b", new DateOnly(2026, 11, 28))!, 1_000_000, 500_000), 9);
        // a database override of a price wins over the built-in one
        var over = new ReferencePrice("groq", "openai/gpt-oss-20b", 9, 9, new DateOnly(2026, 11, 1), "https://example.test", new DateOnly(2026, 11, 28));
        Assert.Equal(9, ReferencePriceBook.Find("groq", "openai/gpt-oss-20b", new DateOnly(2026, 11, 28), new[] { over })!.InputUsdPer1M);
    }
}

/// <summary>Its own host, so the retention sweep (which runs when the first row is queued) has not run before this test inserts old rows.</summary>
public class AiRetentionTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiRetentionTests(AppFactory f) => _f = f;

    [Fact]
    public async Task Usage_rows_and_events_older_than_the_retention_period_are_deleted_and_recent_ones_are_kept()
    {
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
            db.AiUsageRecords.Add(new AiUsageRecord { RequestId = Guid.NewGuid(), Gateway = "old", Model = "m", Independence = "independent", Capability = "Chat", DataClass = "PublicCatalog", Outcome = "success", CreatedUtc = DateTime.UtcNow.AddDays(-100) });
            db.AiUsageRecords.Add(new AiUsageRecord { RequestId = Guid.NewGuid(), Gateway = "recent", Model = "m", Independence = "independent", Capability = "Chat", DataClass = "PublicCatalog", Outcome = "success", CreatedUtc = DateTime.UtcNow.AddDays(-80) });
            db.AiProviderEvents.Add(new AiProviderEvent { Kind = "rate_limited", ProviderId = "old", CreatedUtc = DateTime.UtcNow.AddDays(-100) });
            db.AiProviderEvents.Add(new AiProviderEvent { Kind = "rate_limited", ProviderId = "recent", CreatedUtc = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
        }
        var log = _f.Services.GetRequiredService<AiUsageLogger>();
        log.Log(new AiUsageRecord { RequestId = Guid.NewGuid(), Gateway = "trigger", Model = "m", Independence = "independent", Capability = "Chat", DataClass = "PublicCatalog", Outcome = "success" });
        await log.FlushAsync(TimeSpan.FromSeconds(10));

        using var check = _f.Services.CreateScope();
        var db2 = check.ServiceProvider.GetRequiredService<AiDbContext>();
        var gateways = await db2.AiUsageRecords.Select(r => r.Gateway).ToListAsync();
        Assert.DoesNotContain("old", gateways); Assert.Contains("recent", gateways); Assert.Contains("trigger", gateways);
        var providers = await db2.AiProviderEvents.Select(e => e.ProviderId).ToListAsync();
        Assert.DoesNotContain("old", providers); Assert.Contains("recent", providers);
    }
}
