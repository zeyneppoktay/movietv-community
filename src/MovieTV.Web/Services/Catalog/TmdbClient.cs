using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.Catalog;

public interface ITmdbClient
{
    /// <summary>
    /// GETs a TMDB endpoint (path relative to the v3 base URL) and returns the parsed JSON root,
    /// or null when TMDB answers 404. Responses are cached for <paramref name="ttl"/>.
    /// Throws <see cref="TmdbUnavailableException"/> when TMDB fails and no cached copy exists.
    /// </summary>
    Task<JsonElement?> GetAsync(string path, IReadOnlyDictionary<string, string?> query, TimeSpan ttl, CancellationToken ct = default);
}

/// <summary>
/// Low-level TMDB access. The bearer token is added server-side as an Authorization header
/// (never in the URL, never sent to the browser). Retries and timeouts come from the HttpClient resilience handler.
/// </summary>
public class TmdbClient : ITmdbClient
{
    private readonly HttpClient _http;
    private readonly ITmdbCache _cache;
    private readonly ILogger<TmdbClient> _log;

    public TmdbClient(HttpClient http, ITmdbCache cache, ILogger<TmdbClient> log)
    {
        _http = http; _cache = cache; _log = log;
    }

    public async Task<JsonElement?> GetAsync(string path, IReadOnlyDictionary<string, string?> query, TimeSpan ttl, CancellationToken ct = default)
    {
        var q = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["language"] = "en-US",
            ["include_adult"] = "false",
        };
        foreach (var (k, v) in query) if (!string.IsNullOrEmpty(v)) q[k] = v;

        var url = path + "?" + string.Join("&", q.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        // The cache key is the request URL (no secrets in it) so identical requests share one entry.
        var cached = await _cache.GetFreshAsync(url, ct);
        if (cached is not null) return Parse(cached);

        try
        {
            using var res = await _http.GetAsync(url, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) return null;
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _log.LogError("TMDB rejected the configured token ({Status}). Check Tmdb:ReadAccessToken.", (int)res.StatusCode);
                throw new TmdbUnavailableException("TMDB rejected the access token.");
            }
            if (!res.IsSuccessStatusCode)
            {
                _log.LogWarning("TMDB returned {Status} for {Path}", (int)res.StatusCode, path);
                throw new TmdbUnavailableException($"TMDB returned {(int)res.StatusCode}.");
            }
            var json = await res.Content.ReadAsStringAsync(ct);
            var parsed = Parse(json);
            await _cache.SetAsync(url, json, ttl, ct);
            return parsed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TmdbUnavailableException or JsonException
                                   or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            if (ct.IsCancellationRequested) throw;
            var stale = await _cache.GetStaleAsync(url, ct);
            if (stale is not null)
            {
                _log.LogWarning(ex, "TMDB unavailable for {Path}; serving a stale cached copy.", path);
                return Parse(stale);
            }
            throw ex as TmdbUnavailableException ?? new TmdbUnavailableException("TMDB could not be reached.", ex);
        }
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
