using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>Configuration, registration and isolation of the router: defaults, validation, secrets hygiene, the opt-in "Router" provider and what must stay untouched.</summary>
public class AiRoutingConfigTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiRoutingConfigTests(AppFactory f) => _f = f;

    private static ServiceProvider Build(Dictionary<string, string?> data)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(data).Build();
        var services = new ServiceCollection();
        services.AddAiServices(cfg);
        return services.BuildServiceProvider();
    }

    // ---- defaults and validation ------------------------------------------------------------------------------------
    [Fact]
    public void The_defaults_match_the_approved_values()
    {
        var o = new AiProvidersOptions();
        Assert.Equal(90, o.UsageRetentionDays); Assert.Equal(90, o.PrivacyEvidenceMaxAgeDays);
        Assert.Equal((10, 500, true), (o.Cache.TtlMinutes, o.Cache.MaxEntries, o.Cache.Enabled));
        Assert.Equal((3, 60), (o.Circuit.FailureThreshold, o.Circuit.OpenSeconds));
        Assert.Equal(new Dictionary<string, int> { ["MoodInterpret"] = 200, ["MoodDiscover"] = 800, ["Personalized"] = 800, ["Compare"] = 600, ["Chat"] = 400 }, o.OutputTokenCaps);
        Assert.Null(o.Validate());
    }

    [Fact]
    public void A_model_specific_token_cap_overrides_the_capability_cap()
    {
        var o = new AiProvidersOptions();
        o.Providers["groq"] = new ProviderSettingsOptions { ModelTokenCaps = { ["openai/gpt-oss-20b"] = 333 } };
        Assert.Equal(333, o.TokenCap(AiCapability.Chat, "openai/gpt-oss-20b")); Assert.Equal(400, o.TokenCap(AiCapability.Chat, "other"));
    }

    [Theory]
    [InlineData("RetentionZero")] [InlineData("TtlZero")] [InlineData("EntriesHuge")] [InlineData("CapTiny")] [InlineData("CapUnknown")] [InlineData("UnknownProvider")] [InlineData("PriorityZero")]
    public void Invalid_settings_are_rejected_with_a_message(string case_)
    {
        var o = new AiProvidersOptions();
        switch (case_)
        {
            case "RetentionZero": o.UsageRetentionDays = 0; break;
            case "TtlZero": o.Cache.TtlMinutes = 0; break;
            case "EntriesHuge": o.Cache.MaxEntries = 10_001; break;
            case "CapTiny": o.OutputTokenCaps["Chat"] = 10; break;
            case "CapUnknown": o.OutputTokenCaps["Nonsense"] = 100; break;
            case "UnknownProvider": o.Providers["not-a-provider"] = new ProviderSettingsOptions(); break;
            case "PriorityZero": o.Providers["groq"] = new ProviderSettingsOptions { Priority = 0 }; break;
        }
        Assert.False(string.IsNullOrWhiteSpace(o.Validate()));
    }

    [Fact]
    public void Provider_specific_rules_protect_against_paid_models_and_non_local_inference()
    {
        Assert.NotNull(AiProvidersOptions.ValidateProvider("openrouter-free", 10, 10, new[] { "meta/model" }, null));
        Assert.Null(AiProvidersOptions.ValidateProvider("openrouter-free", 10, 10, new[] { "meta/model:free" }, null));
        Assert.NotNull(AiProvidersOptions.ValidateProvider("ollama-local", 10, 10, new[] { "x:cloud" }, null));
        Assert.NotNull(AiProvidersOptions.ValidateProvider("ollama-local", 10, 10, Array.Empty<string>(), "http://192.168.1.5:11434"));
        Assert.NotNull(AiProvidersOptions.ValidateProvider("ollama-local", 10, 10, Array.Empty<string>(), "https://ollama.example.com"));
        Assert.Null(AiProvidersOptions.ValidateProvider("ollama-local", 10, 10, new[] { "granite3.3:2b" }, "http://127.0.0.1:11434"));
        Assert.NotNull(AiProvidersOptions.ValidateProvider("groq", 10, 10, Array.Empty<string>(), "http://insecure.example.com"));   // cloud endpoints must be https
        Assert.NotNull(AiProvidersOptions.ValidateProvider("groq", 10, 121, Array.Empty<string>(), null));
    }

    [Fact]
    public void Invalid_configuration_fails_when_the_options_are_read()
    {
        using var sp = Build(new() { ["AiProviders:Cache:TtlMinutes"] = "0" });
        Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value);
    }

    // ---- secrets hygiene --------------------------------------------------------------------------------------------
    [Fact]
    public void A_key_is_bound_from_configuration_but_is_never_serialized_and_the_committed_settings_hold_no_keys()
    {
        using var sp = Build(new() { ["AiProviders:Providers:groq:ApiKey"] = "KEY-SECRET-123", ["AiProviders:Providers:groq:Enabled"] = "true" });
        var s = sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value.Providers["groq"];
        Assert.True(s.HasKey); Assert.True(s.Enabled);
        Assert.DoesNotContain("KEY-SECRET-123", JsonSerializer.Serialize(s)); Assert.DoesNotContain("ApiKey", JsonSerializer.Serialize(s), StringComparison.OrdinalIgnoreCase);

        var dir = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(dir, "appsettings*.json"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(new Regex(@"""(api[_-]?key|secret|token|password)""\s*:\s*""[^""]+""", RegexOptions.IgnoreCase), text);   // no committed key has a value
        }
    }

    [Fact]
    public void The_test_host_has_no_provider_keys_and_so_connects_no_provider_and_the_default_stays_Mock()
    {
        var config = _f.Services.GetRequiredService<IConfiguration>();
        Assert.Equal("Mock", config["AI:Provider"]);
        Assert.IsType<MockAIService>(_f.Services.GetRequiredService<IAIProvider>());
        var registry = _f.Services.GetRequiredService<AiProviderRegistry>();
        Assert.All(registry.Descriptors, d => Assert.False(registry.IsConnected(d.Id)));   // the application works with no external keys at all
    }

    // ---- registration -----------------------------------------------------------------------------------------------
    [Fact]
    public void The_router_is_opt_in_wrapped_by_the_guard_and_the_guard_stays_the_only_IAIService()
    {
        using var sp = Build(new() { ["AI:Provider"] = "router" });
        Assert.IsType<RoutedAIProvider>(sp.GetRequiredService<IAIProvider>());
        var ai = sp.GetRequiredService<IAIService>();
        Assert.IsType<GuardedAIService>(ai); Assert.Equal("Router", ai.Provider.Name);
        Assert.False(typeof(IAIService).IsAssignableFrom(typeof(RoutedAIProvider)));
        Assert.Equal(new[] { typeof(GuardedAIService) }, typeof(IAIService).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IAIService).IsAssignableFrom(t)).ToList());
    }

    [Fact]
    public void Adapters_are_connected_only_for_allowed_providers_that_have_what_they_need()
    {
        using var sp = Build(new()
        {
            ["AI:Provider"] = "Router",
            ["AiProviders:Providers:groq:ApiKey"] = "k", ["AiProviders:Providers:groq:Enabled"] = "true",
            ["AiProviders:Providers:gemini-free:Enabled"] = "true",                       // enabled but no key: not connected
            ["AiProviders:Providers:zai:ApiKey"] = "k", ["AiProviders:Providers:nvidia:ApiKey"] = "k", ["AiProviders:Providers:together:ApiKey"] = "k",   // blocked / paid: never connected, whatever is configured
            ["AiProviders:Providers:cloudflare:ApiKey"] = "k",                            // no account id, so no endpoint: not connected
            ["AiProviders:Providers:ollama-local:Enabled"] = "true",
        });
        var r = sp.GetRequiredService<AiProviderRegistry>();
        Assert.True(r.IsConnected("groq")); Assert.True(r.IsConnected("ollama-local"));
        foreach (var id in new[] { "gemini-free", "zai", "nvidia", "together", "cloudflare", "openrouter-free" }) Assert.False(r.IsConnected(id), id);
    }

    [Fact]
    public void An_unknown_provider_name_still_fails_clearly_and_lists_the_supported_values()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(new() { ["AI:Provider"] = "Bogus" }));
        Assert.Contains("Supported values", ex.Message); Assert.Contains("Mock", ex.Message); Assert.Contains("Router", ex.Message);
        Assert.Contains("future adapter", Assert.Throws<InvalidOperationException>(() => Build(new() { ["AI:Provider"] = "Anthropic" })).Message);
    }

    // ---- isolation --------------------------------------------------------------------------------------------------
    [Fact]
    public void Private_messaging_code_has_no_dependency_on_the_AI_layer_so_a_message_can_never_reach_a_provider()
    {
        var aiNamespace = "MovieTV.Web.Services.AI";
        var messaging = typeof(Program).Assembly.GetTypes().Where(t => (t.Namespace ?? "").StartsWith("MovieTV.Web.Services.Messaging") || (t.Namespace ?? "").StartsWith("MovieTV.Web.Models.Messaging")
            || (t.Name.Contains("Messag") && (t.Namespace ?? "").Contains("Controllers"))).ToList();
        Assert.NotEmpty(messaging);
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var t in messaging)
        {
            var used = t.GetConstructors(all).SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(t.GetFields(all).Select(f => f.FieldType)).Concat(t.GetProperties(all).Select(p => p.PropertyType))
                .Concat(t.GetMethods(all).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)));
            Assert.DoesNotContain(used, u => (u.Namespace ?? "").StartsWith(aiNamespace) || u.GenericTypeArguments.Any(a => (a.Namespace ?? "").StartsWith(aiNamespace)));
        }
    }
}
