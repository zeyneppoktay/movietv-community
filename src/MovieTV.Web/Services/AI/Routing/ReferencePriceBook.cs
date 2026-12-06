namespace MovieTV.Web.Services.AI.Routing;

/// <summary>An official LIST price. It is a reference for governance, not a cost the application incurred (free tiers bill nothing).</summary>
public sealed record ReferencePrice(string ProviderId, string Model, double InputUsdPer1M, double OutputUsdPer1M, DateOnly EffectiveFrom, string SourceUrl, DateOnly VerifiedOn);

/// <summary>
/// Official list prices read from provider pricing pages on 2026-11-28. Where a provider has no list price for a model (OpenRouter
/// ':free', local inference) there is no entry and the dashboard says "no reference price": nothing is invented. Prices are effective
/// dated, because some change on a known date (Gemini's published rise on 2027-01-01).
/// </summary>
public static class ReferencePriceBook
{
    private static readonly DateOnly Checked = new(2026, 11, 28);
    private static readonly DateOnly Always = new(2020, 1, 1);

    public static IReadOnlyList<ReferencePrice> Defaults { get; } = new[]
    {
        new ReferencePrice("groq", "openai/gpt-oss-20b", 0.075, 0.30, Always, "https://console.groq.com/docs/models", Checked),
        new ReferencePrice("groq", "openai/gpt-oss-120b", 0.15, 0.60, Always, "https://console.groq.com/docs/models", Checked),
        new ReferencePrice("cloudflare", "@cf/openai/gpt-oss-20b", 0.200, 0.300, Always, "https://developers.cloudflare.com/workers-ai/platform/pricing/", Checked),
        new ReferencePrice("cloudflare", "@cf/openai/gpt-oss-120b", 0.350, 0.750, Always, "https://developers.cloudflare.com/workers-ai/platform/pricing/", Checked),
        new ReferencePrice("cloudflare", "@cf/meta/llama-3.2-3b-instruct", 0.051, 0.335, Always, "https://developers.cloudflare.com/workers-ai/platform/pricing/", Checked),
        new ReferencePrice("cloudflare", "@cf/zai-org/glm-4.7-flash", 0.060, 0.400, Always, "https://developers.cloudflare.com/workers-ai/platform/pricing/", Checked),
        new ReferencePrice("gemini-free", "gemini-3.5-flash-lite", 0.30, 2.50, Always, "https://ai.google.dev/gemini-api/docs/pricing", Checked),
        new ReferencePrice("gemini-free", "gemini-3.8-flash", 0.75, 3.75, Always, "https://ai.google.dev/gemini-api/docs/pricing", Checked),
        new ReferencePrice("gemini-free", "gemini-3.8-flash", 1.50, 7.50, new DateOnly(2027, 1, 1), "https://ai.google.dev/gemini-api/docs/pricing", Checked),
    };

    /// <summary>The price in force on <paramref name="day"/>: the latest entry whose effective date has arrived. Overrides win over defaults.</summary>
    public static ReferencePrice? Find(string providerId, string model, DateOnly day, IEnumerable<ReferencePrice>? overrides = null)
    {
        return (overrides ?? Array.Empty<ReferencePrice>()).Concat(Defaults)
            .Where(p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Model, model, StringComparison.OrdinalIgnoreCase) && p.EffectiveFrom <= day)
            .OrderByDescending(p => p.EffectiveFrom)
            .FirstOrDefault();
    }

    public static double Cost(ReferencePrice price, long inputTokens, long outputTokens) =>
        (inputTokens * price.InputUsdPer1M + outputTokens * price.OutputUsdPer1M) / 1_000_000d;
}
