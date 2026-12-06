using System.Net;
using System.Net.Sockets;
using MovieTV.Web.Options;

namespace MovieTV.Web.Security;

/// <summary>
/// Limits for log-in, registration and the username check (section "AuthLimits"). Every limit is temporary: it ends by itself when
/// its window ends, and nothing is written to an account. Values are clamped, so a setting can neither switch a limit off nor
/// block anyone for longer than a day.
/// </summary>
public class AuthLimitOptions
{
    public const string SectionName = "AuthLimits";

    /// <summary>All log-in submissions from one client address.</summary>
    public int LoginAttemptsPerAddress { get; set; } = 30;
    public int LoginAddressWindowSeconds { get; set; } = 300;
    /// <summary>Failed log-ins for one username from one client address.</summary>
    public int LoginFailuresPerAccountAndAddress { get; set; } = 5;
    public int LoginFailureWindowSeconds { get; set; } = 300;
    /// <summary>Failed log-ins for one username from all addresses together (distributed guessing).</summary>
    public int LoginFailuresPerAccount { get; set; } = 50;
    public int LoginAccountWindowSeconds { get; set; } = 900;
    /// <summary>All registration submissions from one client address.</summary>
    public int RegisterAttemptsPerAddress { get; set; } = 30;
    public int RegisterWindowSeconds { get; set; } = 600;
    /// <summary>Accounts created from one client address.</summary>
    public int AccountsPerAddress { get; set; } = 10;
    public int AccountsWindowSeconds { get; set; } = 3600;
    /// <summary>"Is this username free?" requests from one client address.</summary>
    public int UsernameChecksPerAddress { get; set; } = 30;
    public int UsernameCheckWindowSeconds { get; set; } = 60;
}

public readonly record struct Limit(int Permits, TimeSpan Window)
{
    public static Limit Of(int permits, int seconds) => new(Math.Clamp(permits, 1, 100_000), TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 86_400)));
}

/// <summary>
/// In-memory fixed-window counters. A permit is taken BEFORE the password is checked, so parallel requests cannot slip past a limit,
/// and refused requests never extend a window. Counters are lost on restart and are not shared between several app instances.
/// </summary>
public sealed class AuthThrottle
{
    private const int MaxKeys = 50_000;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, (int Used, DateTimeOffset Ends)> _windows = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AuthThrottle(TimeProvider clock) => _clock = clock;

    public bool TryTake(string key, Limit limit, out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            retryAfter = TimeSpan.Zero;
            if (_windows.TryGetValue(key, out var w) && w.Ends > now)
            {
                if (w.Used >= limit.Permits) { retryAfter = w.Ends - now; return false; }
                _windows[key] = (w.Used + 1, w.Ends);
                return true;
            }
            if (_windows.Count >= MaxKeys) Trim(now);
            _windows[key] = (1, now + limit.Window);
            return true;
        }
    }

    /// <summary>Gives one permit back (the attempt turned out to be legitimate).</summary>
    public void Refund(string key)
    {
        lock (_gate)
            if (_windows.TryGetValue(key, out var w) && w.Used > 0) _windows[key] = (w.Used - 1, w.Ends);
    }

    public void Reset(string key) { lock (_gate) _windows.Remove(key); }

    private void Trim(DateTimeOffset now)
    {
        foreach (var k in _windows.Where(p => p.Value.Ends <= now).Select(p => p.Key).ToList()) _windows.Remove(k);
        if (_windows.Count >= MaxKeys)
            foreach (var k in _windows.OrderBy(p => p.Value.Ends).Take(MaxKeys / 10).Select(p => p.Key).ToList()) _windows.Remove(k);
    }

    /// <summary>The client address as a counter key. IPv6 is grouped by /64, which one client normally controls completely.</summary>
    public static string ClientKey(IPAddress? address)
    {
        if (address is null) return "local";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || IPAddress.IsLoopback(address)) return address.ToString();
        return Convert.ToHexString(address.GetAddressBytes(), 0, 8);
    }
}

/// <summary>
/// The seeded demo accounts have published passwords (and the demo user needs none), so outside Development and Testing they can
/// neither sign in nor keep a session, and their names cannot be registered. This also covers a database copied from Development.
/// </summary>
public static class DemoAccountPolicy
{
    public static bool IsBlocked(IHostEnvironment env, string? userName)
    {
        if (HttpHardening.IsLocalOnly(env)) return false;
        var name = userName?.Trim();
        return string.Equals(name, DemoOptions.UserName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(name, DemoOptions.AdminName, StringComparison.OrdinalIgnoreCase);
    }
}
