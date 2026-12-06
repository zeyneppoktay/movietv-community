using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>The waiting message names only the source that is working on the request right now. SIMULATED providers only: no network.</summary>
public class AiProgressTests
{
    private static RouteRequest Request() => RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, "progress");

    /// <summary>A fake provider that notes what the waiting message would say while it is working.</summary>
    private static FakeLlm Watching(string id, AiProgress progress, Guid request, List<string> seen, bool fails = false) => new(id)
    {
        Handler = (r, _) =>
        {
            seen.Add(progress.SourceOf("u", request));
            if (fails) throw new LlmFailureException(LlmFailureKind.Unavailable, "fake", 503);
            return Task.FromResult(FakeLlm.Reply("{\"ok\":true}")(r));
        },
    };

    [Theory]
    [InlineData("groq", "groq")]
    [InlineData("ollama-local", "ollama")]
    [InlineData("gemini-free", "unknown")]
    [InlineData("openrouter-free", "unknown")]
    public async Task While_a_provider_is_working_the_source_is_that_provider_and_afterwards_it_is_unknown(string provider, string expected)
    {
        var progress = new AiProgress(); var id = Guid.NewGuid(); var seen = new List<string>();
        var pool = provider == "ollama-local" ? AiPool.Local : AiPool.Primary;
        var rig = RouterRig.Create(new Spec(provider, Watching(provider, progress, id, seen), pool, Member: pool == AiPool.Local));
        using (progress.Begin("u", id))
        {
            Assert.Equal("unknown", progress.SourceOf("u", id));              // nothing has been called yet: the preferred provider is not assumed
            await rig.Router.RouteAsync(Request());
            Assert.Equal("unknown", progress.SourceOf("u", id));
        }
        Assert.Equal(new[] { expected }, seen);
    }

    [Fact]
    public async Task After_a_failure_the_source_changes_to_the_provider_that_takes_over()
    {
        var progress = new AiProgress(); var id = Guid.NewGuid(); var seen = new List<string>();
        var rig = RouterRig.Create(new Spec("groq", Watching("groq", progress, id, seen, fails: true), Priority: 1),
            new Spec("ollama-local", Watching("ollama-local", progress, id, seen), AiPool.Local, Member: true));
        using var scope = progress.Begin("u", id);
        await rig.Router.RouteAsync(Request());
        Assert.Equal(new[] { "groq", "ollama" }, seen);
    }

    [Fact]
    public async Task When_every_provider_fails_the_demo_AI_is_named_only_while_it_takes_over()
    {
        var progress = new AiProgress(); var id = Guid.NewGuid(); var seen = new List<string>();
        var rig = RouterRig.Create(new Spec("groq", Watching("groq", progress, id, seen, fails: true)));
        using var scope = progress.Begin("u", id);
        await new RoutedAIProvider(rig.Router).CompareAsync(new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }));
        Assert.Equal(new[] { "groq" }, seen);
        Assert.Equal("demo", progress.SourceOf("u", id));
    }

    [Fact]
    public async Task The_demo_provider_is_named_during_its_own_call()
    {
        var progress = new AiProgress(); var id = Guid.NewGuid(); var during = "";
        var fake = new FaultyProvider { Interpret = _ => { during = progress.SourceOf("u", id); return MoodIntent.None; } };   // identifies itself as a mock
        using var scope = progress.Begin("u", id);
        await new GuardedAIService(fake).InterpretMoodAsync("funny");
        Assert.Equal("demo", during);
        Assert.Equal("unknown", progress.SourceOf("u", id));
    }

    [Fact]
    public void A_request_is_visible_only_to_its_own_member_and_only_while_it_runs()
    {
        var progress = new AiProgress(); var id = Guid.NewGuid();
        var scope = progress.Begin("u", id)!;
        AiProgress.Calling("groq");
        Assert.Equal("groq", progress.SourceOf("u", id));
        Assert.Equal("unknown", progress.SourceOf("someone-else", id));
        Assert.Null(progress.Begin("u", id));
        scope.Dispose();
        Assert.Equal("unknown", progress.SourceOf("u", id));
        AiProgress.Calling("groq");                                              // outside a followed request: nothing happens
        Assert.Equal("unknown", progress.SourceOf("u", id));
    }

    private sealed class SlowGroq : AppFactory
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseSetting("AI:Provider", "Router");
            builder.UseSetting("AiProviders:Providers:groq:Enabled", "true");
            builder.UseSetting("AiProviders:Providers:groq:ApiKey", "test-only-key");   // never a developer's saved key
            builder.UseSetting("AiProviders:Providers:ollama-local:Enabled", "false");
            builder.UseSetting("AiProviders:Providers:ovh-anonymous:Enabled", "false");
            var wire = new AiStubHandler
            {
                OnSend = async (_, _) =>
                {
                    Entered.TrySetResult();
                    await Release.Task;
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                },
            };
            builder.ConfigureServices(s => s.AddHttpClient("ai-llm").ConfigurePrimaryHttpMessageHandler(() => wire));
        }
    }

    [Fact]
    public async Task Through_the_application_a_member_can_ask_who_is_working_on_their_own_request()
    {
        using var f = new SlowGroq();
        var id = Guid.NewGuid();
        var url = "/api/ai/progress/" + id;
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.NewClient().GetAsync(url)).StatusCode);

        var member = await Api.UserAsync(f, "progress_one");
        var other = await Api.UserAsync(f, "progress_two");
        async Task<string> Ask(HttpClient c) => (await c.GetFromJsonAsync<JsonElement>(url)).GetProperty("source").GetString()!;
        Assert.Equal("unknown", await Ask(member));

        member.DefaultRequestHeaders.Add("X-AI-Request", id.ToString());
        var pending = Api.SendAsync(member, HttpMethod.Post, "/api/ai/compare",
            new { titles = new[] { new { id = 27205, type = "movie" }, new { id = 157336, type = "movie" } } });
        await f.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("groq", await Ask(member));
        Assert.Equal("unknown", await Ask(other));

        f.Release.SetResult();
        var answer = await (await pending).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Demo AI (rule-based mock, no language model)", answer.GetProperty("provider").GetProperty("label").GetString());
        Assert.Equal("unknown", await Ask(member));
    }

    [Theory]
    [InlineData("groq", "Still working: Groq is generating your answer...")]
    [InlineData("ollama", "Still working: Ollama is generating your answer...")]
    [InlineData("demo", "Still working: Demo AI is preparing your simulated answer...")]
    [InlineData("unknown", "Still working: your AI provider is generating your answer...")]
    public async Task The_page_script_has_the_agreed_wording_for_each_source(string source, string text)
    {
        using var f = new AppFactory();
        var js = await f.NewClient().GetStringAsync("/js/ai-common.js");
        Assert.Contains($"{source}: \"{text}\"", js);
    }

    [Fact]
    public async Task The_pages_send_the_request_id_and_the_script_asks_the_server_instead_of_guessing()
    {
        using var f = new AppFactory();
        var c = f.NewClient();
        var common = await c.GetStringAsync("/js/ai-common.js");
        Assert.Contains("/api/ai/progress/", common);
        Assert.Contains("AI.WAIT_TEXTS.unknown", common);                          // anything unrecognised gets the neutral wording
        Assert.DoesNotContain("local model can take", common);
        foreach (var page in new[] { "ai-mood.js", "ai-foryou.js", "ai-compare.js", "ai-chat.js" })
            Assert.Contains("headers: wait.headers", await c.GetStringAsync("/js/" + page));
        Assert.Contains("Object.assign({}, opts.headers", await c.GetStringAsync("/js/site.js"));
    }
}
