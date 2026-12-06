using System.Globalization;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>Which allowance ran out. <see cref="Unspecified"/>: the provider asked for a long wait without naming the window.</summary>
public enum QuotaKind { Daily, Monthly, Yearly, Unspecified }

/// <summary>An exhausted allowance. <see cref="ResetAt"/> null means the reset time is NOT known: the provider stays out until an administrator resets it.</summary>
public sealed record QuotaExhaustion(QuotaKind Kind, DateTimeOffset? ResetAt, string Source);

/// <summary>
/// Tells an exhausted quota apart from an ordinary rate limit, using only signals a provider documents or states in its reply. Anything
/// else stays a temporary rate limit; an HTTP 500 or a network error is never treated as quota exhaustion.
/// </summary>
public static class QuotaSignals
{
    /// <summary>A requested wait this long cannot be a per-minute limit.</summary>
    public static readonly TimeSpan LongWait = TimeSpan.FromHours(1);

    private static string? Header(HttpResponseHeaders h, string name) => h.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    private static DateTimeOffset NextUtcDay(DateTimeOffset now) => new(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);

    private static readonly Regex Duration = new(@"^(?:(\d+)d)?(?:(\d+)h)?(?:(\d+)m(?!s))?(?:(\d+(?:\.\d+)?)s)?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Groq-style reset values such as "2m59.56s".</summary>
    public static TimeSpan? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Duration.Match(text.Trim());
        if (!m.Success) return null;
        double Part(int i) => m.Groups[i].Success ? double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        var t = TimeSpan.FromDays(Part(1)) + TimeSpan.FromHours(Part(2)) + TimeSpan.FromMinutes(Part(3)) + TimeSpan.FromSeconds(Part(4));
        return t > TimeSpan.Zero && t < TimeSpan.FromDays(400) ? t : null;
    }

    /// <summary>Reads a 429. Returns null for an ordinary, temporary rate limit.</summary>
    public static QuotaExhaustion? From429(string providerId, HttpResponseHeaders headers, string? body, TimeSpan? retryAfter, DateTimeOffset now)
    {
        // Cloudflare error 3036: "You have used up your daily free allocation"; its limits reset at 00:00 UTC. (3040 is only capacity.)
        if (providerId == "cloudflare" && body is not null && (Regex.IsMatch(body, "\"code\"\\s*:\\s*3036\\b") || body.Contains("used up your daily free allocation", StringComparison.OrdinalIgnoreCase)))
            return new(QuotaKind.Daily, NextUtcDay(now), "provider error 3036 (daily free allocation)");

        // Groq documents that the "requests" headers always refer to requests per day.
        if (providerId == "groq" && Header(headers, "x-ratelimit-remaining-requests") == "0")
        {
            var reset = ParseDuration(Header(headers, "x-ratelimit-reset-requests")) ?? retryAfter;
            return new(QuotaKind.Daily, reset is { } r ? now + r : null, "provider headers (requests per day: 0 left)");
        }

        // Headers that name the window themselves (seen from OVHcloud: x-ratelimit-remaining-year).
        foreach (var (name, kind) in new[] { ("x-ratelimit-remaining-year", QuotaKind.Yearly), ("x-ratelimit-remaining-month", QuotaKind.Monthly), ("x-ratelimit-remaining-day", QuotaKind.Daily) })
            if (Header(headers, name) == "0")
                return new(kind, retryAfter is { } r && r > TimeSpan.Zero ? now + r : null, $"provider header {name}: 0");

        // OpenRouter: X-RateLimit-Remaining 0 with X-RateLimit-Reset in milliseconds since the Unix epoch.
        if (providerId == "openrouter-free" && Header(headers, "x-ratelimit-remaining") == "0" &&
            long.TryParse(Header(headers, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms < 32503680000000)
        {
            var at = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            if (at - now >= LongWait) return new(QuotaKind.Daily, at, "provider headers (free-model allowance: 0 left)");
        }

        return retryAfter is { } wait && wait >= LongWait ? new(QuotaKind.Unspecified, now + wait, "provider asked for a wait of over an hour") : null;
    }

    // ---- storing exhaustion in the existing event table (no schema change) ------------------------------------------
    public const string ExhaustedEvent = "quota_exhausted", ResetEvent = "quota_reset";

    public static string Encode(QuotaExhaustion x) =>
        $"kind={x.Kind};until={(x.ResetAt is { } at ? at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : "unknown")};source={x.Source}";

    public static QuotaExhaustion? Decode(string? detail)
    {
        if (detail is null) return null;
        var parts = detail.Split(';', 3).Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        if (!parts.TryGetValue("kind", out var k) || !Enum.TryParse<QuotaKind>(k, out var kind)) return null;
        DateTimeOffset? until = parts.TryGetValue("until", out var u) && DateTimeOffset.TryParse(u, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        return new(kind, until, parts.GetValueOrDefault("source", "recorded earlier"));
    }
}
