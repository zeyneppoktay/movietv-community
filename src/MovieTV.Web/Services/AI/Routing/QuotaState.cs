using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Rebuilds the in-memory quota tracker from what is already stored: usage rows (today and this month) and the exhaustion / reset events.
/// An administrator reset is a stored event, so counts from before it are not restored.
/// </summary>
public static class QuotaState
{
    public static async Task RestoreAsync(AiDbContext db, QuotaTracker quota, DateTime nowUtc, CancellationToken ct = default)
    {
        var events = await db.AiProviderEvents.AsNoTracking().Where(e => e.Kind == QuotaSignals.ExhaustedEvent || e.Kind == QuotaSignals.ResetEvent)
            .OrderBy(e => e.CreatedUtc).ThenBy(e => e.Id).ToListAsync(ct);
        var resets = events.Where(e => e.Kind == QuotaSignals.ResetEvent && e.ProviderId != null)
            .GroupBy(e => e.ProviderId!).ToDictionary(g => g.Key, g => g.Max(e => e.CreatedUtc));

        var today = nowUtc.Date;
        var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = await db.AiUsageRecords.AsNoTracking().Where(r => r.CreatedUtc >= month && r.Gateway != "mock" && r.Outcome != "cached")
            .Select(r => new { r.Gateway, r.Model, r.CreatedUtc, r.Outcome, r.InputTokens, r.OutputTokens }).ToListAsync(ct);
        foreach (var g in rows.Where(r => !resets.TryGetValue(r.Gateway, out var at) || r.CreatedUtc > at).GroupBy(r => (r.Gateway, r.Model)))
        {
            var day = g.Where(r => r.CreatedUtc >= today).ToList();
            quota.Seed(g.Key.Gateway, g.Key.Model, day.Count, day.Count(r => r.Outcome == "success"), day.Sum(r => (long)r.InputTokens), day.Sum(r => (long)r.OutputTokens));
            quota.SeedMonth(g.Key.Gateway, g.Key.Model, g.Count(), g.Sum(r => (long)r.InputTokens + r.OutputTokens));
        }

        foreach (var g in events.Where(e => e.Kind == QuotaSignals.ExhaustedEvent && e.ProviderId != null && e.Model != null).GroupBy(e => (Provider: e.ProviderId!, Model: e.Model!)))
        {
            var latest = g.Last();
            if (resets.TryGetValue(g.Key.Provider, out var at) && latest.CreatedUtc <= at) continue;
            if (QuotaSignals.Decode(latest.Detail) is not { } x) continue;
            if (x.ResetAt is { } reset && reset.UtcDateTime <= nowUtc) continue;
            quota.MarkExhausted(g.Key.Provider, g.Key.Model, x);
        }
    }
}
