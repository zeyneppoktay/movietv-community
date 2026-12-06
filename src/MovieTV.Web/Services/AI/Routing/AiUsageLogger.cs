using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Queues usage rows and events for a background writer, so a request never waits for the database and a database problem can never
/// fail an AI call. Rows are counts and codes only: no prompt, no response, no user id, no key. Text fields are cut to their column
/// size and stripped of control characters before they are queued.
/// </summary>
public sealed class AiUsageLogger
{
    private readonly Channel<object> _channel = Channel.CreateBounded<object>(new BoundedChannelOptions(10000) { FullMode = BoundedChannelFullMode.DropOldest });
    private int _pending;

    /// <summary>The queue the background writer drains. Public so tests and diagnostics can inspect what would be stored.</summary>
    public ChannelReader<object> Reader => _channel.Reader;

    public void Log(AiUsageRecord record)
    {
        record.Gateway = Clean(record.Gateway, 40)!; record.Model = Clean(record.Model, 120)!; record.UpstreamHost = Clean(record.UpstreamHost, 80);
        record.CapacityGroup = Clean(record.CapacityGroup, 40); record.Independence = Clean(record.Independence, 12)!;
        record.Capability = Clean(record.Capability, 20)!; record.DataClass = Clean(record.DataClass, 16)!; record.Outcome = Clean(record.Outcome, 24)!;
        record.SelectionReason = Clean(record.SelectionReason, 120); record.FallbackReason = Clean(record.FallbackReason, 120);
        record.ErrorCode = Clean(record.ErrorCode, 60); record.QuotaState = Clean(record.QuotaState, 80);
        record.InputTokens = Math.Max(0, record.InputTokens); record.OutputTokens = Math.Max(0, record.OutputTokens); record.LatencyMs = Math.Max(0, record.LatencyMs);
        Enqueue(record);
    }

    public void LogEvent(string kind, string? providerId, string? model, string? detail, string? actorUserId = null) =>
        Enqueue(new AiProviderEvent { Kind = Clean(kind, 32)!, ProviderId = Clean(providerId, 40), Model = Clean(model, 120), Detail = Clean(detail, 300), ActorUserId = Clean(actorUserId, 450) });

    private void Enqueue(object item)
    {
        Interlocked.Increment(ref _pending);
        if (!_channel.Writer.TryWrite(item)) Interlocked.Decrement(ref _pending);
    }

    internal void Written(int count) => Interlocked.Add(ref _pending, -count);

    /// <summary>Waits until everything queued so far has been written (used by the admin dashboard and tests).</summary>
    public async Task FlushAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (Volatile.Read(ref _pending) > 0 && DateTime.UtcNow < until) await Task.Delay(15, ct);
    }

    internal static string? Clean(string? s, int max)
    {
        if (s is null) return null;
        var cleaned = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length > max ? cleaned[..max] : cleaned;
    }
}

/// <summary>Writes queued rows in batches and deletes rows older than the retention period. Database errors are logged and dropped.</summary>
public sealed class AiUsageWriter : BackgroundService
{
    private readonly AiUsageLogger _logger;
    private readonly IServiceScopeFactory _scopes;
    private readonly AiProvidersOptions _options;
    private readonly ILogger<AiUsageWriter>? _log;

    public AiUsageWriter(AiUsageLogger logger, IServiceScopeFactory scopes, IOptions<AiProvidersOptions> options, ILogger<AiUsageWriter>? log = null)
    {
        _logger = logger; _scopes = scopes; _options = options.Value; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSweep = DateTime.MinValue;
        var batch = new List<object>(100);
        try
        {
            while (await _logger.Reader.WaitToReadAsync(stoppingToken))
            {
                if (DateTime.UtcNow >= nextSweep) { await SweepAsync(stoppingToken); nextSweep = DateTime.UtcNow.AddHours(6); }
                batch.Clear();
                while (batch.Count < 100 && _logger.Reader.TryRead(out var item)) batch.Add(item);
                if (batch.Count == 0) continue;
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
                    db.AiUsageRecords.AddRange(batch.OfType<AiUsageRecord>());
                    db.AiProviderEvents.AddRange(batch.OfType<AiProviderEvent>());
                    await db.SaveChangesAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log?.LogWarning("AI usage rows could not be saved ({Type}); {Count} row(s) dropped.", ex.GetType().Name, batch.Count);
                }
                finally { _logger.Written(batch.Count); }
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
            var cutoff = DateTime.UtcNow.AddDays(-_options.UsageRetentionDays);
            await db.AiUsageRecords.Where(r => r.CreatedUtc < cutoff).ExecuteDeleteAsync(ct);
            // Quota state lives in these events, so they are kept longer: an exhaustion with no known reset must not expire with the report data.
            await db.AiProviderEvents.Where(e => e.CreatedUtc < cutoff && e.Kind != QuotaSignals.ExhaustedEvent && e.Kind != QuotaSignals.ResetEvent).ExecuteDeleteAsync(ct);
            var old = DateTime.UtcNow.AddDays(-400);
            await db.AiProviderEvents.Where(e => e.CreatedUtc < old).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning("AI usage retention sweep failed ({Type}).", ex.GetType().Name);
        }
    }
}
