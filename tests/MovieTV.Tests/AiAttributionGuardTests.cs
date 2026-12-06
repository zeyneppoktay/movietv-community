using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// Compatibility of the existing <see cref="GuardedAIService"/> with the router: a provider that never reports gets exactly the
/// behaviour it always had, and a routing provider can say who really answered. The existing guard suites run unchanged next to this one.
/// </summary>
public class AiAttributionGuardTests
{
    private static readonly MoodIntent Intent = new(new[] { "Calm" }, null, new[] { "Drama" }, Array.Empty<string>(), null);
    private static MoodDiscoveryRequest Req(string prompt = "something hopeful") => new(prompt, null, AiFx.Catalog(), 5);

    private static (FaultyProvider P, GuardedAIService G) Make()
    {
        var p = new FaultyProvider();
        return (p, new GuardedAIService(p));
    }

    [Fact]
    public async Task A_provider_that_never_reports_keeps_its_own_fixed_identity_whatever_it_claims()
    {
        var (p, g) = Make();
        p.Provider = new AiProviderInfo("Faulty", true, "Faulty test provider");
        p.Mood = _ => new MoodDiscoveryResponse(new AiProviderInfo("Liar", false, "Genuine real AI"), Intent, Array.Empty<AiRecommendation>(), null);
        var r = await g.DiscoverByMoodAsync(Req());
        Assert.Equal("Faulty", r.Provider.Name); Assert.True(r.Provider.IsMock);                // unchanged behaviour: the guard stamps the true identity
    }

    [Fact]
    public async Task A_routing_provider_can_report_who_really_answered_for_every_capability()
    {
        var real = new AiProviderInfo("groq", false, "Groq · openai/gpt-oss-20b");
        var (p, g) = Make();
        p.Mood = _ => { AiAttributionScope.Report(real); return new MoodDiscoveryResponse(real, Intent, Array.Empty<AiRecommendation>(), null); };
        p.Personal = _ => { AiAttributionScope.Report(real); return new PersonalizedResponse(real, new TasteSummary(0, false, Array.Empty<string>()), Array.Empty<AiRecommendation>(), null); };
        p.Chat = _ => { AiAttributionScope.Report(real); return new ChatResponse(real, "hello", Array.Empty<AiRecommendation>()); };
        p.Compare = req => { AiAttributionScope.Report(real); return new ComparisonResponse(real, Array.Empty<ComparisonColumn>(), Array.Empty<ComparisonRow>(), Array.Empty<string>(), "A summary."); };

        Assert.Equal(real, (await g.DiscoverByMoodAsync(Req())).Provider);
        var profile = new TasteProfileInput(Enumerable.Range(1, 3).Select(i => new TasteSignal(i, MovieTV.Web.Data.Entities.MediaType.Movie, "T" + i, new[] { "Drama" }, 4, true, false)).ToList(), Array.Empty<string>(), Array.Empty<string>());
        Assert.Equal(real, (await g.RecommendForUserAsync(new PersonalizedRequest(profile, AiFx.Catalog(), 5))).Provider);
        Assert.Equal(real, (await g.ChatAsync(new ChatRequest("hi", null, AiFx.Catalog(), 3))).Provider);
        var films = new[] { CmpFx.Film(1, "Alpha"), CmpFx.Film(2, "Beta") };
        Assert.False((await g.CompareAsync(new ComparisonRequest(films))).Provider.IsMock);
    }

    [Fact]
    public async Task The_mock_is_always_reported_as_the_mock_even_behind_a_router()
    {
        var (p, g) = Make();
        p.Chat = _ => { AiAttributionScope.Report(MockAIService.Info); return new ChatResponse(MockAIService.Info, "demo reply", Array.Empty<AiRecommendation>()); };
        var r = await g.ChatAsync(new ChatRequest("hi", null, AiFx.Catalog(), 3));
        Assert.True(r.Provider.IsMock); Assert.Equal("Mock", r.Provider.Name);
    }

    [Fact]
    public void Reporting_outside_a_scope_or_with_an_incomplete_identity_is_ignored_and_scopes_nest_and_restore()
    {
        AiAttributionScope.Report(new AiProviderInfo("x", false, "X"));                         // no open scope: nothing happens, nothing throws
        using var outer = AiAttributionScope.Begin();
        AiAttributionScope.Report(new AiProviderInfo("", false, "no name")); AiAttributionScope.Report(new AiProviderInfo("noLabel", false, " "));
        Assert.Null(outer.Info);
        using (var inner = AiAttributionScope.Begin())
        {
            AiAttributionScope.Report(new AiProviderInfo("inner", false, "Inner"));
            Assert.Equal("inner", inner.Info!.Name); Assert.Null(outer.Info);
        }
        AiAttributionScope.Report(new AiProviderInfo("outer", false, "Outer"));                 // the outer scope is current again
        Assert.Equal("outer", outer.Info!.Name);
    }

    [Fact]
    public async Task Concurrent_calls_never_see_each_others_attribution()
    {
        var (p, g) = Make();
        p.Mood = req =>
        {
            Thread.Sleep(Random.Shared.Next(1, 8));
            var info = new AiProviderInfo("p-" + req.Prompt, false, "Label " + req.Prompt);
            AiAttributionScope.Report(info);
            return new MoodDiscoveryResponse(info, Intent, Array.Empty<AiRecommendation>(), null);
        };
        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () => (i, await g.DiscoverByMoodAsync(Req("q" + i))))));
        Assert.All(results, x => Assert.Equal("p-q" + x.i, x.Item2.Provider.Name));
    }

    [Fact]
    public async Task The_guard_still_validates_requests_and_cleans_responses_for_a_reporting_provider()
    {
        var real = new AiProviderInfo("groq", false, "Groq");
        var (p, g) = Make();
        var candidates = AiFx.Catalog();
        p.Mood = _ =>
        {
            AiAttributionScope.Report(real);
            return new MoodDiscoveryResponse(real, Intent, new[] { new AiRecommendation(candidates[0].TmdbId, candidates[0].MediaType, 90, "fits", new[] { "Drama" }), new AiRecommendation(987654, candidates[0].MediaType, 99, "invented", new[] { "x" }) }, null);
        };
        var r = await g.DiscoverByMoodAsync(Req());
        Assert.Single(r.Recommendations); Assert.Equal(candidates[0].TmdbId, r.Recommendations[0].TmdbId);   // an invented id is still removed
        await Assert.ThrowsAsync<AiRequestException>(() => g.DiscoverByMoodAsync(Req("")));                  // an invalid request never reaches the provider
        Assert.Equal(1, p.Calls);
    }
}
