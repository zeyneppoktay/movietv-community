using System.Collections.Concurrent;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Which source is working on a member's AI request at this moment, so the waiting message can name it. It is set only when a call to
/// that source actually starts and cleared when the call ends; the preferred or configured order is never used. Entries live only as
/// long as their request, are visible only to the member who made it, and hold nothing but one of the four values below.
/// </summary>
public sealed class AiProgress
{
    public const string Groq = "groq", Ollama = "ollama", Demo = "demo", Unknown = "unknown";

    private static readonly AsyncLocal<Entry?> Current = new();
    private readonly ConcurrentDictionary<(string User, Guid Request), Entry> _active = new();

    private sealed class Entry { public volatile string Source = Unknown; }

    /// <summary>Starts following one request. A null result (the id is already in use) means this request is simply not followed.</summary>
    public IDisposable? Begin(string userId, Guid requestId)
    {
        var entry = new Entry();
        if (!_active.TryAdd((userId, requestId), entry)) return null;
        Current.Value = entry;
        return new Scope(() => { _active.TryRemove((userId, requestId), out _); Current.Value = null; });
    }

    public string SourceOf(string userId, Guid requestId) => _active.TryGetValue((userId, requestId), out var e) ? e.Source : Unknown;

    /// <summary>A call to this provider is starting now. Providers without a name of their own in the waiting message stay unknown.</summary>
    public static void Calling(string providerId) => Set(providerId switch { "groq" => Groq, "ollama-local" => Ollama, _ => Unknown });

    /// <summary>The demo AI is producing the answer now.</summary>
    public static void CallingDemo() => Set(Demo);

    /// <summary>No call is in progress (it ended, failed, or the request is doing other work).</summary>
    public static void Idle() => Set(Unknown);

    private static void Set(string source)
    {
        if (Current.Value is { } e) e.Source = source;
    }

    private sealed class Scope : IDisposable
    {
        private readonly Action _end;
        public Scope(Action end) => _end = end;
        public void Dispose() => _end();
    }
}
