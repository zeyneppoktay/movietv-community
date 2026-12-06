using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// Mood Discovery goes to Groq, then Ollama, then the demo AI, and only the typed text and public title details leave the server. Chat stays
/// local. The whole application runs here against a STUBBED network: nothing contacts Groq, Ollama or any other service.
/// </summary>
public class AiMoodRoutingTests
{
    private const string FakeKey = "test-only-key-5521";

    private sealed class Wired : AppFactory
    {
        private readonly bool _groq;
        public Wired() : this(true) { }                 // a real parameterless constructor, so TestIsolationTests covers this factory
        public Wired(bool groq) => _groq = groq;

        public int GroqStatus = 200, OllamaStatus = 200;
        public readonly List<(string Host, string Body)> Sent = new();
        public IReadOnlyList<string> To(string host) => Sent.Where(s => s.Host == host).Select(s => s.Body).ToList();
        public IReadOnlyList<string> Groq => To("api.groq.com");
        public IReadOnlyList<string> Ollama => To("127.0.0.1");

        private static string Answer(string prompt) =>
            prompt.Contains("Turn the request") ? "{\"moods\":[\"Hopeful\"],\"direction\":null,\"genres\":[\"Sci-Fi\"],\"avoidGenres\":[],\"type\":\"movie\"}"
            : prompt.Contains("Conversation so far") ? "{\"reply\":\"Here is an idea.\",\"suggestions\":[]}"
            : "{\"recommendations\":[{\"id\":\"157336\",\"type\":\"movie\",\"score\":95,\"why\":\"fits\",\"signals\":[\"Sci-Fi\"]},{\"id\":27205,\"type\":\"movie\",\"score\":90,\"why\":\"fits\",\"signals\":[\"Sci-Fi\"]}],\"notice\":null}";

        protected override void ConfigureExtra(IWebHostBuilder builder)
        {
            builder.UseSetting("AI:Provider", "Router");
            builder.UseSetting("AiProviders:Providers:groq:Enabled", _groq ? "true" : "false");
            builder.UseSetting("AiProviders:Providers:groq:ApiKey", FakeKey);   // never a developer's saved key
            builder.UseSetting("AiProviders:Providers:ollama-local:Enabled", "true");
            builder.UseSetting("AiProviders:Providers:ovh-anonymous:Enabled", "true");   // another free cloud: must never see mood or chat text
            var wire = new AiStubHandler
            {
                OnSend = async (request, ct) =>
                {
                    var host = request.RequestUri!.Host;
                    if (request.Method == HttpMethod.Get) return AiStubHandler.Json(HttpStatusCode.OK, "{\"models\":[{\"name\":\"granite3.3:2b\"}]}");
                    var body = await request.Content!.ReadAsStringAsync(ct);
                    lock (Sent) Sent.Add((host, body));
                    var prompt = JsonDocument.Parse(body).RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
                    var status = host == "api.groq.com" ? GroqStatus : OllamaStatus;
                    if (status != 200) return new HttpResponseMessage((HttpStatusCode)status);
                    var content = JsonSerializer.Serialize(Answer(prompt));
                    return AiStubHandler.Json(HttpStatusCode.OK, host == "api.groq.com"
                        ? "{\"choices\":[{\"message\":{\"content\":" + content + "},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":9,\"completion_tokens\":4}}"
                        : "{\"message\":{\"content\":" + content + "},\"done\":true,\"prompt_eval_count\":9,\"eval_count\":4}");
                },
            };
            builder.ConfigureServices(s => s.AddHttpClient("ai-llm").ConfigurePrimaryHttpMessageHandler(() => wire));
        }
    }

    private static async Task<JsonElement> Mood(HttpClient c, string text, bool hideSeen = true)
    {
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/mood", new { prompt = text, hideSeen });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Label(JsonElement answer) => answer.GetProperty("provider").GetProperty("label").GetString()!;

    [Fact]
    public async Task Mood_Discovery_goes_to_Groq_first_and_to_nobody_else_when_Groq_answers()
    {
        using var f = new Wired();
        var answer = await Mood(await Api.UserAsync(f, "mood_first"), "hopeful space film MOODMARK");
        Assert.StartsWith("Cloud AI · Groq", Label(answer));
        Assert.Equal(2, f.Groq.Count);                                                  // read the text, then rank the titles
        Assert.All(f.Sent, s => Assert.Equal("api.groq.com", s.Host));
    }

    [Fact]
    public async Task Only_the_typed_text_and_public_title_details_are_sent_and_watched_titles_are_removed_on_this_server()
    {
        using var f = new Wired();
        var member = await Api.UserAsync(f, "mood_private");
        Assert.Equal(HttpStatusCode.Created, (await Api.SendAsync(member, HttpMethod.Put, "/api/community/movie/157336/rating", new { stars = 1.5 })).StatusCode);

        var answer = await Mood(member, "hopeful space film MOODMARK, write to me at someone@example.com");
        var sent = string.Join('\n', f.Groq);
        Assert.Contains("MOODMARK", sent);
        Assert.DoesNotContain("someone@example.com", sent);
        Assert.DoesNotContain("mood_private", sent);
        Assert.DoesNotContain("1.5", sent);                                              // the member's own rating
        foreach (var personal in new[] { "watched", "own history", "Favourite genres", "stars" })       // "History" itself is a genre name
            Assert.DoesNotContain(personal, sent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("157336|movie|", f.Groq[1]);                                     // the public list is sent whole, so nothing reveals what was seen
        var shown = answer.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("title").GetProperty("id").GetInt32()).ToList();
        Assert.DoesNotContain(157336, shown);                                            // ...and the seen title is removed here
        Assert.Contains(27205, shown);
    }

    [Theory]
    [InlineData(429)] [InlineData(503)] [InlineData(401)]
    public async Task When_Groq_is_rate_limited_down_or_refuses_Ollama_answers(int groqStatus)
    {
        using var f = new Wired { GroqStatus = groqStatus };
        var answer = await Mood(await Api.UserAsync(f, "mood_second"), "hopeful space film");
        Assert.StartsWith("Local AI · Ollama", Label(answer));
        Assert.NotEmpty(f.Groq); Assert.Equal(2, f.Ollama.Count);
        Assert.Equal("api.groq.com", f.Sent[0].Host);                                    // Groq was asked first
    }

    [Fact]
    public async Task When_Groq_and_Ollama_both_fail_the_labelled_demo_AI_answers()
    {
        using var f = new Wired { GroqStatus = 503, OllamaStatus = 503 };
        var answer = await Mood(await Api.UserAsync(f, "mood_third"), "a hopeful sci-fi film");
        Assert.True(answer.GetProperty("provider").GetProperty("isMock").GetBoolean());
        Assert.Contains("Demo AI", Label(answer));
        Assert.All(f.Sent, s => Assert.Contains(s.Host, new[] { "api.groq.com", "127.0.0.1" }));
    }

    [Theory]
    [InlineData(200, "Local AI · Ollama")] [InlineData(503, "Demo AI")]
    public async Task Chat_stays_on_this_machine_Ollama_first_then_the_demo_AI(int ollamaStatus, string label)
    {
        using var f = new Wired { OllamaStatus = ollamaStatus };
        var res = await Api.SendAsync(await Api.UserAsync(f, "chat_local"), HttpMethod.Post, "/api/ai/chat", new { message = "suggest a hopeful sci-fi film CHATMARK" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains(label, Label(await res.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.Empty(f.Groq);                                                            // neither the message nor the step that reads it
        Assert.NotEmpty(f.Ollama);
        Assert.All(f.Sent, s => Assert.Equal("127.0.0.1", s.Host));
    }

    [Fact]
    public async Task Outside_Mood_Discovery_typed_text_is_still_member_data()
    {
        var groq = new FakeLlm("groq"); var ollama = new FakeLlm("ollama-local");
        var rig = RouterRig.Create(new Spec("groq", groq), new Spec("ollama-local", ollama, AiPool.Local, Member: true));
        await new RoutedAIProvider(rig.Router).InterpretMoodAsync("something private");
        Assert.Equal(0, groq.Calls); Assert.Equal(1, ollama.Calls);
        using (AiFeatureScope.Begin(AiFeature.MoodDiscovery)) await new RoutedAIProvider(rig.Router).InterpretMoodAsync("something cosy");
        Assert.Equal(1, groq.Calls);
        Assert.Equal(AiFeature.None, AiFeatureScope.Current);
    }

    [Fact]
    public async Task An_exhausted_Groq_allowance_moves_Mood_Discovery_to_Ollama_without_asking_Groq_again()
    {
        var groq = new FakeLlm("groq")
        {
            Handler = (_, _) => throw new LlmFailureException(LlmFailureKind.RateLimited, "fake", 429) { Exhaustion = new QuotaExhaustion(QuotaKind.Daily, null, "test") },
        };
        var ollama = new FakeLlm("ollama-local");
        var rig = RouterRig.Create(new Spec("groq", groq), new Spec("ollama-local", ollama, AiPool.Local, Member: true));
        var request = RouterRig.Request(AiDataClass.MoodText);
        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(request)).ProviderId);
        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(request)).ProviderId);
        Assert.Equal(1, groq.Calls); Assert.Equal(2, ollama.Calls);
    }

    private static async Task<string> Page(AppFactory f) => await f.NewClient().GetStringAsync("/AIDiscovery");

    [Fact]
    public async Task The_page_says_that_the_typed_text_goes_to_Groq_only_when_it_does_and_makes_no_training_claim()
    {
        using var on = new Wired();
        var note = Regex.Match(await Page(on), "<p class=\"note sim\" id=\"mood-cloud-note\".*?</p>", RegexOptions.Singleline).Value;
        Assert.Contains("Your typed mood text is sent to Groq,", note);
        Assert.Contains("Your ratings, watch history, profile and messages are not sent.", note);
        Assert.Contains("Ollama", note); Assert.Contains("Demo AI", note);
        Assert.DoesNotContain("train", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("type=\"checkbox\"", note);
        Assert.DoesNotContain(FakeKey, await Page(on));

        using var off = new Wired(groq: false);
        Assert.DoesNotContain("mood-cloud-note", await Page(off));
        using var demo = new AppFactory();
        Assert.DoesNotContain("mood-cloud-note", await Page(demo));
        Assert.DoesNotContain("mood-cloud-note", await on.NewClient().GetStringAsync("/AIDiscovery/Chat"));
    }
}
