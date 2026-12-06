using System.Text.Json;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>Reading a model's recommendations: ids as numbers or digit strings, bad entries skipped, and a reply with nothing usable handed to the next provider. SIMULATED providers only.</summary>
public class AiReplyParsingTests
{
    private static readonly IReadOnlyList<TitleSummary> Catalog = AiFx.Catalog();
    private static string Slug(TitleSummary t) => t.MediaType == MediaType.Movie ? "movie" : "tv";

    /// <summary>A reply whose recommendation ids are written exactly as the given JSON.</summary>
    private static string Reply(params (string IdJson, string Type)[] items) =>
        "{\"recommendations\":[" + string.Join(',', items.Select(i => $"{{\"id\":{i.IdJson},\"type\":\"{i.Type}\",\"score\":88,\"why\":\"fits well\",\"signals\":[\"Drama\"]}}")) + "]}";

    private static (string, string) Number(TitleSummary t) => (t.TmdbId.ToString(), Slug(t));
    private static (string, string) Text(TitleSummary t) => ($"\"{t.TmdbId}\"", Slug(t));

    private sealed record Chain(RouterRig Rig, FakeLlm Groq, FakeLlm Ollama);

    private static Chain Providers(string groqReply, string? ollamaReply = null)
    {
        var groq = new FakeLlm("groq").Returns(groqReply);
        var ollama = new FakeLlm("ollama-local").Returns(ollamaReply ?? Reply(Number(Catalog[0])));
        return new Chain(RouterRig.Create(new Spec("groq", groq), new Spec("ollama-local", ollama, AiPool.Local, Member: true)), groq, ollama);
    }

    private static async Task<MoodDiscoveryResponse> Mood(Chain c)
    {
        using var feature = AiFeatureScope.Begin(AiFeature.MoodDiscovery);
        return await new GuardedAIService(new RoutedAIProvider(c.Rig.Router)).DiscoverByMoodAsync(new MoodDiscoveryRequest("something hopeful", null, Catalog, 5));
    }

    [Fact]
    public async Task Numeric_ids_and_digit_string_ids_are_both_read()
    {
        var c = Providers(Reply(Number(Catalog[0]), Text(Catalog[1])));
        var r = await Mood(c);
        Assert.Equal("groq", r.Provider.Name);
        Assert.Equal(new[] { Catalog[0].TmdbId, Catalog[1].TmdbId }, r.Recommendations.Select(x => x.TmdbId));
        Assert.Equal(0, c.Ollama.Calls);
    }

    [Theory]
    [InlineData("\"abc\"")] [InlineData("\"12a\"")] [InlineData("\" 12\"")] [InlineData("\"-5\"")] [InlineData("\"1.5\"")] [InlineData("\"\"")]
    [InlineData("1.5")] [InlineData("\"99999999999999999999\"")] [InlineData("99999999999999999999")] [InlineData("null")] [InlineData("true")] [InlineData("[1]")] [InlineData("{\"v\":1}")]
    public async Task A_malformed_id_is_skipped_and_the_valid_recommendations_are_kept(string bad)
    {
        var c = Providers(Reply((bad, "movie"), Text(Catalog[0])));
        var r = await Mood(c);
        Assert.Equal("groq", r.Provider.Name);
        Assert.Equal(new[] { Catalog[0].TmdbId }, r.Recommendations.Select(x => x.TmdbId));
    }

    [Fact]
    public async Task An_id_that_is_not_in_the_catalog_is_never_shown()
    {
        var mixed = await Mood(Providers(Reply(("987654321", "movie"), ("\"987654322\"", "movie"), Number(Catalog[0]))));
        Assert.Equal(new[] { Catalog[0].TmdbId }, mixed.Recommendations.Select(x => x.TmdbId));

        var onlyUnknown = Providers(Reply(("\"987654321\"", "movie")));
        var r = await Mood(onlyUnknown);
        Assert.Equal("ollama-local", r.Provider.Name);                                      // nothing real in it: a provider failure
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 987654321);
    }

    [Theory]
    [InlineData("Sorry, I cannot help with that.")] [InlineData("{\"recommendations\":[")] [InlineData("{}")]
    [InlineData("{\"recommendations\":null}")] [InlineData("{\"recommendations\":\"none\"}")] [InlineData("{\"recommendations\":[]}")]
    [InlineData("{\"recommendations\":[1,\"two\",null]}")] [InlineData("{\"recommendations\":[{\"id\":\"x\",\"type\":\"movie\"}]}")]
    [InlineData("{\"recommendations\":[{\"id\":157336,\"type\":7}]}")]
    public async Task An_unusable_reply_from_Groq_is_a_failure_and_Ollama_takes_over(string reply)
    {
        var c = Providers(reply);
        var r = await Mood(c);
        Assert.Equal("ollama-local", r.Provider.Name);
        Assert.Equal(1, c.Groq.Calls); Assert.Equal(1, c.Ollama.Calls);                      // Groq once, never retried
        Assert.Equal(new[] { "malformed_output", "success" }, c.Rig.Drain().Usage.Select(u => u.Outcome));
    }

    [Fact]
    public async Task When_both_replies_are_unusable_the_labelled_demo_AI_answers()
    {
        var c = Providers("{\"recommendations\":[]}", "not json at all");
        var r = await Mood(c);
        Assert.True(r.Provider.IsMock);
        Assert.Equal(1, c.Groq.Calls); Assert.Equal(1, c.Ollama.Calls);
        Assert.Equal(new[] { "malformed_output", "malformed_output", "mock_fallback" }, c.Rig.Drain().Usage.Select(u => u.Outcome));
    }

    [Fact]
    public async Task A_check_that_throws_counts_as_an_unusable_reply()
    {
        var c = Providers("{}");
        var request = new RouteRequest(AiCapability.MoodDiscover, AiDataClass.MoodText, _ => new[] { new LlmMessage("user", "u") },
            text => text == "{}" ? throw new InvalidOperationException("broken shape") : true);
        Assert.Equal("ollama-local", (await c.Rig.Router.RouteAsync(request)).ProviderId);
    }

    [Fact]
    public async Task Chat_stays_local_reads_quoted_ids_and_may_still_suggest_nothing()
    {
        var suggestion = $"{{\"reply\":\"Here is an idea.\",\"suggestions\":[{{\"id\":\"{Catalog[0].TmdbId}\",\"type\":\"{Slug(Catalog[0])}\",\"score\":80,\"why\":\"fits\",\"signals\":[]}},{{\"id\":\"x\",\"type\":\"movie\"}}]}}";
        var c = Providers(Reply(Number(Catalog[0])), suggestion);
        var g = new GuardedAIService(new RoutedAIProvider(c.Rig.Router));
        var with = await g.ChatAsync(new ChatRequest("suggest a gentle film", null, Catalog, 3));
        Assert.Equal(new[] { Catalog[0].TmdbId }, with.Suggestions.Select(x => x.TmdbId));

        c.Ollama.Returns("{\"reply\":\"Which genre do you mean?\",\"suggestions\":[]}");
        var without = await g.ChatAsync(new ChatRequest("something else entirely", null, Catalog, 3));
        Assert.Equal("ollama-local", without.Provider.Name); Assert.Empty(without.Suggestions);
        Assert.Equal(0, c.Groq.Calls);
    }

    [Fact]
    public async Task For_you_reads_quoted_ids_from_the_local_model_and_never_uses_a_cloud_provider()
    {
        var pick = Catalog.First(t => t.Genres.Contains("Drama"));
        var c = Providers(Reply(Number(Catalog[0])), Reply(("\"junk\"", "movie"), Text(pick)));
        var profile = new PersonalizedRequest(new TasteProfileInput(
            Enumerable.Range(1, 4).Select(i => new TasteSignal(900_000 + i, MediaType.Movie, "Seen " + i, new[] { "Drama" }, 4.5, true, false)).ToList(),
            new[] { "Drama" }, Array.Empty<string>()), Catalog, 5);
        var r = await new GuardedAIService(new RoutedAIProvider(c.Rig.Router)).RecommendForUserAsync(profile);
        Assert.Equal(new[] { pick.TmdbId }, r.Recommendations.Select(x => x.TmdbId));
        Assert.Equal(0, c.Groq.Calls);
    }
}
