using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>Records the candidate limit every feature asks the catalog for, and delegates to the real catalog.</summary>
internal sealed class LimitRecordingCatalog : ICandidateCatalog
{
    private readonly ICandidateCatalog _inner; private readonly ConcurrentQueue<int> _limits;
    public LimitRecordingCatalog(ICandidateCatalog inner, ConcurrentQueue<int> limits) { _inner = inner; _limits = limits; }

    public Task<CandidateSet> SearchAsync(string? query, MediaType? type, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    { _limits.Enqueue(limit); return _inner.SearchAsync(query, type, limit, ct); }

    public Task<CandidateSet> ByGenresAsync(IReadOnlyList<string>? genres, IReadOnlyList<string>? avoidGenres, MediaType? type, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    { _limits.Enqueue(limit); return _inner.ByGenresAsync(genres, avoidGenres, type, limit, ct); }

    public Task<CandidateSet> PopularAsync(MediaType? type, IReadOnlyList<string>? avoidGenres, int limit = AiLimits.DefaultCandidateLimit, CancellationToken ct = default)
    { _limits.Enqueue(limit); return _inner.PopularAsync(type, avoidGenres, limit, ct); }

    public Task<ComparisonRequest> BuildComparisonRequestAsync(IReadOnlyList<CandidateRef>? titles, CancellationToken ct = default) =>
        _inner.BuildComparisonRequestAsync(titles, ct);
}

/// <summary>The app with the stubbed TMDB catalog, a scriptable AI provider, and a catalog that records the limits it is asked for.</summary>
public sealed class LimitProbeFactory : PersonalizedFactory
{
    public FaultyProvider Provider { get; } = new();
    public ConcurrentQueue<int> CatalogLimits { get; } = new();

    protected override void ConfigureExtra(IWebHostBuilder builder)
    {
        base.ConfigureExtra(builder);
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAIProvider>(); s.AddSingleton<IAIProvider>(Provider);
            s.RemoveAll<ICandidateCatalog>();
            s.AddScoped<CandidateCatalog>();
            s.AddScoped<ICandidateCatalog>(sp => new LimitRecordingCatalog(sp.GetRequiredService<CandidateCatalog>(), CatalogLimits));
        });
    }
}

/// <summary>
/// Mood Discovery uses a small pool (15 candidates) and a short list (6 results) so a CPU-only local model can finish inside its time
/// budget. For you keeps its 12 results and, together with Chat, its 30-title pool: the three features no longer share one limit.
/// </summary>
public class AiDiscoveryLimitsTests : IClassFixture<LimitProbeFactory>
{
    private readonly LimitProbeFactory _f;
    public AiDiscoveryLimitsTests(LimitProbeFactory f) => _f = f;

    private static readonly MoodIntent Drama = new(new[] { "Calm" }, null, new[] { "Drama" }, Array.Empty<string>(), null);
    private static AiRecommendation Rec(int id) => new(id, MediaType.Movie, 80, "because it fits", new[] { "Drama" });

    [Fact]
    public void The_limits_are_the_agreed_numbers_and_mood_no_longer_shares_them_with_for_you()
    {
        Assert.Equal(15, AiLimits.DefaultCandidateLimit);                       // the reduced default
        Assert.Equal(15, AiDiscoveryService.MoodCandidateLimit);
        Assert.Equal(6, AiDiscoveryService.MoodResultLimit);
        Assert.Equal(12, AiDiscoveryService.ResultLimit);                       // For you keeps its 12
        Assert.Equal(30, AiDiscoveryService.CandidateLimit);                    // For you and Chat keep their 30-title pool
        Assert.Equal(30, AiLimits.WideCandidateLimit);
        Assert.NotEqual(AiDiscoveryService.MoodResultLimit, AiDiscoveryService.ResultLimit);
        Assert.NotEqual(AiDiscoveryService.MoodCandidateLimit, AiDiscoveryService.CandidateLimit);
        Assert.InRange(AiDiscoveryService.MoodCandidateLimit, 1, AiLimits.MaxCandidates);
    }

    [Fact]
    public async Task Mood_asks_the_catalog_for_15_titles_and_the_provider_for_6_results()
    {
        _f.CatalogLimits.Clear(); MoodDiscoveryRequest? got = null;
        _f.Provider.Interpret = _ => Drama;
        _f.Provider.Mood = r => { got = r; return new MoodDiscoveryResponse(_f.Provider.Provider, Drama, new[] { Rec(2101) }, null); };
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        var (status, body) = await AiApi.Mood(c, "something calm and dramatic");

        Assert.Equal(System.Net.HttpStatusCode.OK, status);
        Assert.NotNull(got);
        Assert.Equal(6, got!.MaxResults);
        Assert.Equal(new[] { 15 }, _f.CatalogLimits.ToArray());                 // exactly one catalog search, for 15 titles
        Assert.InRange(got.Candidates.Count, 1, 15);
        Assert.Equal(2101, body.GetProperty("items")[0].GetProperty("title").GetProperty("id").GetInt32());   // the final recommendation still reaches the page, with its explanation
        Assert.Equal("because it fits", body.GetProperty("items")[0].GetProperty("explanation").GetString());
    }

    [Fact]
    public async Task For_you_keeps_12_results_and_its_30_title_pool()
    {
        _f.CatalogLimits.Clear(); PersonalizedRequest? got = null;
        _f.Provider.Personal = r => { got = r; return new PersonalizedResponse(_f.Provider.Provider, new TasteSummary(5, true, new[] { "Drama" }), new[] { Rec(2102) }, null); };
        var c = await Api.UserAsync(_f, AiApi.NewUser());
        await ForYouApi.DramaFan(c);

        var (status, _) = await ForYouApi.Get(c);

        Assert.Equal(System.Net.HttpStatusCode.OK, status);
        Assert.NotNull(got);
        Assert.Equal(12, got!.MaxResults);
        Assert.Contains(30, _f.CatalogLimits);
        Assert.DoesNotContain(15, _f.CatalogLimits);                            // the mood pool never leaks into For you
    }

    [Fact]
    public async Task Chat_keeps_its_30_title_pool()
    {
        _f.CatalogLimits.Clear(); ChatRequest? got = null;
        _f.Provider.Interpret = _ => Drama;
        _f.Provider.Chat = r => { got = r; return new ChatResponse(_f.Provider.Provider, "Try Drama One.", new[] { Rec(2101) }); };
        var c = await Api.UserAsync(_f, AiApi.NewUser());

        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/ai/chat", new { message = "something dramatic", history = Array.Empty<object>() });

        Assert.Equal(System.Net.HttpStatusCode.OK, res.StatusCode);
        Assert.NotNull(got);
        Assert.Equal(new[] { 30 }, _f.CatalogLimits.ToArray());
        Assert.Equal(AiDiscoveryService.ChatSuggestionLimit, got!.MaxSuggestions);      // its own suggestion limit is untouched
    }
}
