using System.Collections.Concurrent;
using System.Net.NetworkInformation;

namespace MovieTV.Web.Services.AI.Routing;

public interface IConnectivity
{
    /// <summary>False when cloud providers should be skipped because there is no internet connection.</summary>
    bool IsOnline { get; }

    /// <summary>A cloud call failed before reaching any server (name resolution or connection failure).</summary>
    void ReportUnreachable(string providerId);

    void ReportReachable();
}

/// <summary>
/// Offline detection without probing anybody: no network interface means offline; so does two DIFFERENT cloud providers failing to
/// connect within a minute, for <see cref="OfflineFor"/>. After that the next request tries the cloud again.
/// </summary>
public sealed class ConnectivityMonitor : IConnectivity
{
    public static readonly TimeSpan OfflineFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time;
    private readonly Func<bool> _networkUp;
    private long _offlineUntilTicks;

    public ConnectivityMonitor(TimeProvider? time = null, Func<bool>? networkUp = null)
    {
        _time = time ?? TimeProvider.System;
        _networkUp = networkUp ?? NetworkInterface.GetIsNetworkAvailable;
    }

    public bool IsOnline => _networkUp() && _time.GetUtcNow().UtcTicks >= Interlocked.Read(ref _offlineUntilTicks);

    public void ReportUnreachable(string providerId)
    {
        var now = _time.GetUtcNow();
        _failed[providerId] = now;
        if (_failed.Count(f => now - f.Value < Window) < 2) return;
        Interlocked.Exchange(ref _offlineUntilTicks, (now + OfflineFor).UtcTicks);
        _failed.Clear();
    }

    public void ReportReachable()
    {
        _failed.Clear();
        Interlocked.Exchange(ref _offlineUntilTicks, 0);
    }
}
