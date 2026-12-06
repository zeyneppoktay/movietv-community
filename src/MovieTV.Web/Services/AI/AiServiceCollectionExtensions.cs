using MovieTV.Web.Options;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI;

public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the AI layer for the provider named in configuration ("AI:Provider", default "Mock").
    /// <para>
    /// The chosen provider is registered as <see cref="IAIProvider"/> and the application receives it only through
    /// <see cref="IAIService"/>, which is always a <see cref="GuardedAIService"/> wrapped around that provider. Providers do not
    /// implement <see cref="IAIService"/>, so a provider cannot be registered without the guard. A future adapter adds one branch to
    /// <c>RegisterProvider</c> and nothing else.
    /// </para>
    /// A misconfigured provider fails at startup with a clear message instead of silently falling back to the mock, so a demo
    /// can never be mistaken for a real provider.
    /// </summary>
    public static IServiceCollection AddAiServices(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(AiOptions.SectionName);
        services.Configure<AiOptions>(section);

        var provider = section.Get<AiOptions>()?.Provider;
        provider = string.IsNullOrWhiteSpace(provider) ? AiOptions.MockProvider : provider.Trim();

        services.AddAiRouting(configuration);   // router state, usage logging and the admin governance data; inert unless AI:Provider is "Router"
        RegisterProvider(services, provider);
        services.AddScoped<ICandidateCatalog, CandidateCatalog>();   // the only source of candidates; sits on the existing ICatalogService
        services.AddScoped<ISeenTitles, SeenTitles>();               // read-only: what the member has already rated, reviewed or watched
        services.AddScoped<IGenrePreferences, GenrePreferences>();         // the member's saved favourite / avoided genres
        services.AddScoped<ITasteProfileBuilder, TasteProfileBuilder>();   // the member's own ratings, reviews, watchlist and preferences
        services.AddScoped<ICollaborativeFilter, CollaborativeFilter>();   // anonymous aggregates from members with similar ratings
        services.AddScoped<IAiComparisonService, AiComparisonService>();   // Movie & TV Comparison: catalog facts + community ratings + the AI's explanation
        services.AddScoped<IAiDiscoveryService, AiDiscoveryService>();   // the grounded pipeline the AI endpoints call
        services.AddSingleton<IAIService>(sp => new GuardedAIService(sp.GetRequiredService<IAIProvider>(), sp.GetService<ILogger<GuardedAIService>>()));
        return services;
    }

    private static void RegisterProvider(IServiceCollection services, string provider)
    {
        if (provider.Equals(AiOptions.MockProvider, StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IAIProvider, MockAIService>();   // stateless and deterministic, so one instance is enough
            return;
        }

        if (provider.Equals(AiOptions.RouterProvider, StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IAIProvider, RoutedAIProvider>();   // still wrapped by GuardedAIService below, like every provider
            return;
        }

        if (provider.Equals(AiOptions.AnthropicProvider, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"AI:Provider \"{AiOptions.AnthropicProvider}\" is reserved for a future adapter and is not available yet. Use \"{AiOptions.MockProvider}\".");

        throw new InvalidOperationException($"Unknown AI:Provider \"{provider}\". Supported values: {AiOptions.MockProvider}, {AiOptions.RouterProvider}.");
    }
}
