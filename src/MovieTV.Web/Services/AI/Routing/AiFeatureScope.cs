namespace MovieTV.Web.Services.AI.Routing;

public enum AiFeature { None, MoodDiscovery, Chat }

/// <summary>
/// Which feature the server is running right now. Mood Discovery and Chat share one step (reading a sentence into genres), so the
/// capability alone cannot say where the text came from. Without a scope the strictest rules apply: typed text is member data.
/// </summary>
public static class AiFeatureScope
{
    private static readonly AsyncLocal<AiFeature> Value = new();

    public static AiFeature Current => Value.Value;

    public static IDisposable Begin(AiFeature feature)
    {
        var previous = Value.Value;
        Value.Value = feature;
        return new Scope(previous);
    }

    private sealed class Scope : IDisposable
    {
        private readonly AiFeature _previous;
        public Scope(AiFeature previous) => _previous = previous;
        public void Dispose() => Value.Value = _previous;
    }
}
