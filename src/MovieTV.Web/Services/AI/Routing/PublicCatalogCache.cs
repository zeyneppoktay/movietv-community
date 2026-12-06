using System.Security.Cryptography;
using System.Text;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.AI.Routing;

public sealed record CachedCompletion(string Text, string ProviderId, string Model, string? UpstreamHost, DateTimeOffset ExpiresAt);

public sealed record CacheStats(int Entries, long Hits, long Misses, bool Enabled, int TtlMinutes, int MaxEntries);

/// <summary>
/// Short-lived, size-bounded cache of PUBLIC-CATALOG provider replies. The router asks for it only after a request has been classified
/// as public; member-derived data, user-typed text, private messages and credentials are never stored, and Mock output is never cached.
/// The key is a hash of the prompt text, so it holds no identity, and the stored value is the model's reply, not the prompt.
/// </summary>
public sealed class PublicCatalogCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CachedCompletion> _items = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly CacheOptions _options;
    private readonly TimeProvider _time;
    private long _hits, _misses;

    public PublicCatalogCache(CacheOptions? options = null, TimeProvider? time = null)
    {
        _options = options ?? new CacheOptions();
        _time = time ?? TimeProvider.System;
    }

    public static string KeyFor(AiCapability capability, IReadOnlyList<LlmMessage> messages)
    {
        var sb = new StringBuilder().Append(capability).Append('\n');
        foreach (var m in messages) sb.Append(m.Role).Append('\u0001').Append(m.Content).Append('\u0002');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public bool TryGet(string key, out CachedCompletion entry)
    {
        entry = null!;
        if (!_options.Enabled) return false;
        lock (_gate)
        {
            if (_items.TryGetValue(key, out var found) && found.ExpiresAt > _time.GetUtcNow()) { entry = found; _hits++; return true; }
            if (found is not null) _items.Remove(key);   // expired
            _misses++;
            return false;
        }
    }

    public void Set(string key, string text, string providerId, string model, string? upstreamHost)
    {
        if (!_options.Enabled) return;
        lock (_gate)
        {
            if (!_items.ContainsKey(key)) _order.Enqueue(key);
            _items[key] = new CachedCompletion(text, providerId, model, upstreamHost, _time.GetUtcNow().AddMinutes(_options.TtlMinutes));
            while (_items.Count > _options.MaxEntries && _order.Count > 0) _items.Remove(_order.Dequeue());   // oldest first
        }
    }

    public void Clear() { lock (_gate) { _items.Clear(); _order.Clear(); } }

    public CacheStats Stats() { lock (_gate) return new CacheStats(_items.Count, _hits, _misses, _options.Enabled, _options.TtlMinutes, _options.MaxEntries); }
}
