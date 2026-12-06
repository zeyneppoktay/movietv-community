namespace MovieTV.Web.Options;

/// <summary>
/// AI settings (section "AI"). The provider defaults to the rule-based Mock, which makes no network calls and costs nothing.
/// A real provider (for example Anthropic) is a future adapter: its key will be a secret, supplied with user-secrets or an
/// environment variable, never in a committed file or in browser code. No such key or adapter exists yet.
/// </summary>
public class AiOptions
{
    public const string SectionName = "AI";

    /// <summary>The deterministic, rule-based demo provider. Not a language model.</summary>
    public const string MockProvider = "Mock";

    /// <summary>Reserved name for a future adapter. Selecting it today is a configuration error.</summary>
    public const string AnthropicProvider = "Anthropic";

    /// <summary>The multi-provider router (live providers with a labelled Mock fallback). Opt-in: the default stays Mock.</summary>
    public const string RouterProvider = "Router";

    public string Provider { get; set; } = MockProvider;

    /// <summary>Requests per minute and client address allowed on the AI endpoints (1 to 1000). Tighter than the catalog API on purpose.</summary>
    public int RateLimitPerMinute { get; set; } = 20;
}
