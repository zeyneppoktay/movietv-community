using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>The AI disclosure: the site banner and the label on each answer say only what is true for the source. SIMULATED providers only.</summary>
public class AiDisclosureTests
{
    private sealed class RouterFactory : AppFactory
    {
        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseSetting("AI:Provider", "Router");
            builder.UseSetting("AiProviders:Providers:groq:Enabled", "false");   // a developer's saved key must never be used by a test
            builder.UseSetting("AiProviders:Providers:groq:ApiKey", "");
            builder.ConfigureServices(s => s.AddHttpClient("ai-llm").ConfigurePrimaryHttpMessageHandler(() => new AiStubHandler()));
        }
    }

    private sealed class DemoFactory : AppFactory
    {
        protected override void ConfigureExtra(IWebHostBuilder builder) => builder.UseSetting("AI:Provider", "Mock");
    }

    private static string Banner(string html) => Regex.Match(html, "<div class=\"demo-banner\">.*?</div></div>", RegexOptions.Singleline).Value;

    private static string FooterLine(string html, string id) => Regex.Match(html, "<p [^>]*id=\"" + id + "\">.*?</p>", RegexOptions.Singleline).Value;

    [Theory]
    [InlineData(false, "currently set to the simulated Demo AI")]
    [InlineData(true, "these come from the configured AI providers")]
    public async Task The_footer_keeps_fictional_sample_content_apart_from_AI_responses(bool router, string aiWording)
    {
        using AppFactory f = router ? new RouterFactory() : new DemoFactory();
        var html = await f.NewClient().GetStringAsync("/");
        Assert.Contains("labelled Sample are fictional demo content", FooterLine(html, "foot-sample"));
        Assert.DoesNotContain("AI", FooterLine(html, "foot-sample"));
        Assert.Contains(aiWording, FooterLine(html, "foot-ai"));
        Assert.DoesNotContain("demo-generated", html);
        Assert.DoesNotContain("demo-generated", await f.NewClient().GetStringAsync("/Account/Register"));
    }

    [Fact]
    public async Task With_the_demo_provider_the_banner_says_answers_are_simulated()
    {
        using var f = new DemoFactory();
        var banner = Banner(await f.NewClient().GetStringAsync("/AIDiscovery"));
        Assert.Contains("AI answers are simulated Demo AI responses made by fixed rules, not by an AI model.", banner);
        Assert.DoesNotContain("cloud AI provider", banner);
    }

    [Fact]
    public async Task With_the_router_the_banner_names_the_possible_sources_without_claiming_one_or_exposing_configuration()
    {
        using var f = new RouterFactory();
        var html = await f.NewClient().GetStringAsync("/AIDiscovery");
        var banner = Banner(html);
        Assert.Contains("may come from a cloud AI provider, a locally running AI model or the simulated Demo AI", banner);
        Assert.DoesNotContain("not from a real AI model", html);
        Assert.DoesNotContain("not by an AI model", banner);
        foreach (var detail in new[] { "Groq", "Ollama", "gpt-oss", "granite", "ApiKey", "http://", "AI router" })
            Assert.DoesNotContain(detail, banner);
        Assert.DoesNotContain("AI router (", html);
    }

    [Fact]
    public async Task A_cloud_answer_is_labelled_cloud_AI_and_a_local_answer_local_AI()
    {
        var cloud = RouterRig.Create(new Spec("groq", new FakeLlm("groq")));
        var fromCloud = await cloud.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, "1"));
        Assert.StartsWith("Cloud AI · ", fromCloud.Info!.Label);
        Assert.False(fromCloud.Info.IsMock);

        var local = RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local"), AiPool.Local, Member: true));
        var fromLocal = await local.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, "1"));
        Assert.StartsWith("Local AI · ", fromLocal.Info!.Label);
        Assert.False(fromLocal.Info.IsMock);
    }
}
