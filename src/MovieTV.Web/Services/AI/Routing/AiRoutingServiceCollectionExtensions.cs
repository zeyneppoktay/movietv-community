using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI.Providers;

namespace MovieTV.Web.Services.AI.Routing;

public static class AiRoutingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the router's parts. They are always present (the admin dashboard shows the provider inventory even with no keys), but
    /// nothing calls a provider unless <c>AI:Provider</c> is "Router". With no key and no local model the router has no client to call
    /// and every request is answered by the labelled Mock, so the application works with no external keys at all.
    /// </summary>
    public static IServiceCollection AddAiRouting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiProvidersOptions>().Bind(configuration.GetSection(AiProvidersOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AiProvidersOptions>, AiProvidersOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IConnectivity>(sp => new ConnectivityMonitor(sp.GetRequiredService<TimeProvider>()));
        // Unset means: the demo AI may stand in only in Development and Testing. Production gets a clear error instead.
        services.AddOptions<AiProvidersOptions>().PostConfigure<IServiceProvider>((o, sp) =>
        {
            var env = sp.GetService<IHostEnvironment>();
            o.DemoFallbackEnabled ??= env is null || env.IsDevelopment() || env.IsEnvironment("Testing");
        });
        services.AddHttpClient(AiClientFactory.HttpClientName, c => c.Timeout = System.Threading.Timeout.InfiniteTimeSpan)   // each call has its own timeout
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });                // a redirect must never move a prompt elsewhere

        services.TryAddSingleton(sp =>
        {
            var registry = new AiProviderRegistry();
            AiClientFactory.Connect(registry, sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value, sp.GetRequiredService<IHttpClientFactory>());
            return registry;
        });
        services.TryAddSingleton(sp => new QuotaTracker(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new ProviderHealthMonitor(sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value.Circuit, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new PublicCatalogCache(sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value.Cache, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<AiUsageLogger>();
        services.TryAddSingleton<AiProviderSettingsStore>();
        services.TryAddSingleton<AiRouter>();
        services.TryAddSingleton<AiProgress>();   // who is working on a request right now, for the waiting message
        // The router's own context (separate migrations history, same SQLite file); created before the usage writer starts.
        var connection = configuration.GetConnectionString("Default") ?? "Data Source=App_Data/movietv.db";
        services.AddDbContext<AiDbContext>(o => o.UseSqlite(connection, s => s.MigrationsHistoryTable(AiDbContext.HistoryTable)));
        services.AddHostedService<AiSchemaInitializer>();
        services.AddHostedService<AiUsageWriter>();
        services.AddScoped<Cost.AiGovernanceService>();
        return services;
    }
}

public sealed class AiProvidersOptionsValidator : IValidateOptions<AiProvidersOptions>
{
    public ValidateOptionsResult Validate(string? name, AiProvidersOptions options) =>
        options.Validate() is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
}

/// <summary>Connects an adapter for every provider that has one, is allowed in a pool and has what it needs (a key, or a loopback address for local).</summary>
public static class AiClientFactory
{
    public const string HttpClientName = "ai-llm";

    public static void Connect(AiProviderRegistry registry, AiProvidersOptions options, IHttpClientFactory http)
    {
        foreach (var d in registry.Descriptors)
        {
            if (!d.HasAdapter || d.BlockedReason is not null || d.Pool == AiPool.None) continue;
            if (!options.Providers.TryGetValue(d.Id, out var s)) continue;
            var baseUrl = s.BaseUrl ?? ProviderDefaults.BaseUrl(d.Id, s.AccountId);
            if (baseUrl is null) continue;

            var chars = ProviderDefaults.MaxPromptChars(d.Id);
            if (d.Id == "ollama-local")
                registry.Connect(new OllamaClient(d.Id, http.CreateClient(HttpClientName), baseUrl));
            else if (d.Class == ProviderClass.LocalInference)
                registry.Connect(new LocalOpenAiClient(d.Id, http.CreateClient(HttpClientName), baseUrl, chars));
            else if (d.Keyless)
                registry.Connect(new OpenAiCompatibleClient(d.Id, http.CreateClient(HttpClientName), baseUrl, apiKey: null, chars));   // never a key: that would be billed
            else if (s.HasKey)
                registry.Connect(new OpenAiCompatibleClient(d.Id, http.CreateClient(HttpClientName), baseUrl, s.ApiKey, chars));
        }
    }
}

/// <summary>Applies the router's own migrations at start-up (the application's AppDbContext migrations are not involved).</summary>
public sealed class AiSchemaInitializer : IHostedService
{
    private readonly IServiceScopeFactory _scopes;
    public AiSchemaInitializer(IServiceScopeFactory scopes) => _scopes = scopes;

    public async Task StartAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AiDbContext>();
        await db.Database.MigrateAsync(ct);

        // Usage and exhausted allowances survive a restart, so limits are not silently forgotten.
        if (scope.ServiceProvider.GetService<QuotaTracker>() is not { } quota) return;
        await QuotaState.RestoreAsync(db, quota, DateTime.UtcNow, ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
