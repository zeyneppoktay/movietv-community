using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

/// <summary>An ICatalogService whose answers the test controls, and which records every query. No TMDB, no database.</summary>
internal sealed class FakeCatalog : ICatalogService
{
    public bool IsSampleMode { get; set; }
    public List<BrowseQuery> Queries { get; } = new();
    public int DetailsCalls { get; private set; }
    public Func<BrowseQuery, CatalogPage> OnBrowse { get; set; } = _ => throw new InvalidOperationException("not configured");
    public Func<MediaType, int, TitleDetails?> OnDetails { get; set; } = (_, _) => throw new InvalidOperationException("not configured");

    public Task<CatalogPage> BrowseAsync(BrowseQuery query, CancellationToken ct = default)
    {
        Queries.Add(query);
        return Task.FromResult(OnBrowse(query));
    }

    public Task<TitleDetails?> GetDetailsAsync(MediaType type, int id, CancellationToken ct = default)
    {
        DetailsCalls++;
        return Task.FromResult(OnDetails(type, id));
    }
}

internal static class CandFx
{
    public static TitleSummary Item(int id, MediaType type = MediaType.Movie, string? title = null, params string[] genres) =>
        AiFx.Mk(id, type, title ?? "Title " + id, 7.0, genres);

    public static CatalogPage Page(int page, int totalPages, params TitleSummary?[] items) =>
        new(new PagedResult<TitleSummary>(items.Select(i => i!).ToArray(), page, totalPages, items.Length), CatalogSource.Tmdb, null);

    public static (CandidateCatalog Candidates, StubHandler Handler, FakeCache Cache) Stack(
        Func<HttpRequestMessage, HttpResponseMessage>? responder = null, bool token = true, Action<TmdbOptions>? configure = null)
    {
        var handler = new StubHandler(responder ?? TmdbStubs.Default);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.themoviedb.org/3/") };
        var cache = new FakeCache();
        var client = new TmdbClient(http, cache, NullLogger<TmdbClient>.Instance);
        var tmdb = new TmdbOptions { ReadAccessToken = token ? "test-token-not-real" : null };
        configure?.Invoke(tmdb);
        var opts = Options.Create(tmdb);
        var catalog = new CatalogService(opts, new TmdbCatalog(client, opts), new SampleCatalog());
        return (new CandidateCatalog(catalog), handler, cache);
    }

    public static string[] Paths(StubHandler h) => h.Requests.Select(r => r.RequestUri!.AbsolutePath.Split("/3/").Last()).ToArray();
    public static (int, MediaType)[] Keys(CandidateSet s) => s.Items.Select(t => (t.TmdbId, t.MediaType)).ToArray();
}

public class CandidateCatalogTests
{
    // ---- search: movies and TV, media types -------------------------------------------------------------------------
    [Fact]
    public async Task Search_returns_films_and_series_from_the_catalog_and_drops_people()
    {
        var (c, h, _) = CandFx.Stack();
        var set = await c.SearchAsync("matrix", null);

        Assert.Equal(new[] { (603, MediaType.Movie), (77, MediaType.Tv) }, CandFx.Keys(set));     // the "person" result is not a title
        Assert.Equal(CatalogSource.Tmdb, set.Source);
        Assert.False(set.IsSample);
        Assert.Null(set.Notice);
        Assert.Equal(new[] { "search/multi" }, CandFx.Paths(h));
    }

    [Fact]
    public async Task Searching_only_films_or_only_series_uses_the_matching_endpoint_and_keeps_the_media_type()
    {
        var (c, h, _) = CandFx.Stack();
        var films = await c.SearchAsync("matrix", MediaType.Movie, limit: 2);     // small limits: one page is enough, so one request each
        var series = await c.SearchAsync("matrix", MediaType.Tv, limit: 1);

        Assert.Equal(new[] { (603, MediaType.Movie), (604, MediaType.Movie) }, CandFx.Keys(films));
        Assert.Equal(new[] { (603, MediaType.Tv) }, CandFx.Keys(series));
        Assert.Equal(new[] { "search/movie", "search/tv" }, CandFx.Paths(h));
        Assert.NotEqual(films.Items[0].MediaType, series.Items[0].MediaType);                     // same id 603, two different titles
    }

    [Fact]
    public async Task The_same_id_as_a_film_and_as_a_series_stays_two_separate_candidates()
    {
        var (c, h, _) = CandFx.Stack();
        var set = await c.ByGenresAsync(new[] { "Drama" }, null, null, limit: 3);

        // Series 603 has the genre Drama, so it ranks first; the film 603 and film 604 keep the catalog's order.
        Assert.Equal(new[] { (603, MediaType.Tv), (603, MediaType.Movie), (604, MediaType.Movie) }, CandFx.Keys(set));
        Assert.All(h.Requests, r => Assert.Contains("with_genres=18", r.RequestUri!.Query));     // TMDB's own filter did the genre search
        Assert.Equal(new[] { "discover/movie", "discover/tv" }, CandFx.Paths(h).OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Avoided_genres_remove_titles_that_have_them()
    {
        var (c, _, _) = CandFx.Stack();
        var set = await c.ByGenresAsync(new[] { "Drama" }, new[] { "Action" }, null);
        Assert.Equal(new[] { (603, MediaType.Tv), (604, MediaType.Movie) }, CandFx.Keys(set));    // film 603 is an Action film
    }

    [Fact]
    public async Task Titles_that_fit_more_of_the_wanted_genres_come_first_and_ties_keep_the_catalog_order()
    {
        var catalog = new FakeCatalog
        {
            OnBrowse = q => q.Genre switch
            {
                "Comedy" => CandFx.Page(1, 1, CandFx.Item(1, MediaType.Movie, null, "Comedy"), CandFx.Item(2, MediaType.Movie, null, "Comedy", "Romance"), CandFx.Item(3, MediaType.Movie, null, "Comedy")),
                _ => CandFx.Page(1, 1, CandFx.Item(4, MediaType.Movie, null, "Romance"), CandFx.Item(2, MediaType.Movie, null, "Comedy", "Romance")),
            },
        };
        var set = await new CandidateCatalog(catalog).ByGenresAsync(new[] { "Comedy", "Romance" }, null, null);
        Assert.Equal(new[] { 2, 1, 3, 4 }, set.Items.Select(t => t.TmdbId));      // 2 fits both; then first-seen order; 2 is listed once
    }

    [Fact]
    public async Task At_most_three_genres_are_queried_and_a_wanted_and_avoided_genre_is_not_searched()
    {
        var catalog = new FakeCatalog { OnBrowse = q => CandFx.Page(1, 1, CandFx.Item(q.Genre!.Length, MediaType.Movie, null, q.Genre)) };
        var set = await new CandidateCatalog(catalog).ByGenresAsync(new[] { "comedy", "Drama", "Horror", "Romance", "Crime" }, new[] { "HORROR" }, null);

        Assert.Equal(new[] { "Comedy", "Drama", "Romance" }, catalog.Queries.Select(q => q.Genre));   // canonical spelling, Horror avoided, capped at 3
        Assert.NotEmpty(set.Items);

        var onlyAvoided = new FakeCatalog();
        await Assert.ThrowsAsync<AiRequestException>(() => new CandidateCatalog(onlyAvoided).ByGenresAsync(new[] { "Horror" }, new[] { "Horror" }, null));
        Assert.Empty(onlyAvoided.Queries);
    }

    // ---- duplicate / invalid candidate removal ----------------------------------------------------------------------
    [Fact]
    public async Task Duplicates_are_removed_across_pages_and_the_first_occurrence_keeps_its_place()
    {
        var a = CandFx.Item(1); var b = CandFx.Item(2); var cTv = CandFx.Item(3, MediaType.Tv);
        var catalog = new FakeCatalog
        {
            OnBrowse = q => q.Page == 1 ? CandFx.Page(1, 2, a, CandFx.Item(1, MediaType.Movie, "A repeat"), b) : CandFx.Page(2, 2, a, cTv),
        };
        var set = await new CandidateCatalog(catalog).SearchAsync("x", null);

        Assert.Equal(new[] { (1, MediaType.Movie), (2, MediaType.Movie), (3, MediaType.Tv) }, CandFx.Keys(set));
        Assert.Equal("Title 1", set.Items[0].Title);
        Assert.Equal(new[] { 1, 2 }, catalog.Queries.Select(q => q.Page));
    }

    [Fact]
    public async Task Invalid_candidates_are_removed()
    {
        var catalog = new FakeCatalog
        {
            OnBrowse = _ => CandFx.Page(1, 1,
                null,                                                                     // a null entry
                CandFx.Item(0), CandFx.Item(-5),                                          // no real TMDB id
                CandFx.Item(7, MediaType.Movie, "   "),                                   // no title
                CandFx.Item(8, (MediaType)9),                                             // not a media type
                CandFx.Item(9, MediaType.Tv, "Valid Show")),
        };
        var set = await new CandidateCatalog(catalog).SearchAsync("x", null);
        Assert.Equal(new[] { (9, MediaType.Tv) }, CandFx.Keys(set));
    }

    [Fact]
    public async Task A_title_of_the_wrong_type_is_removed_even_if_the_catalog_returns_it()
    {
        var catalog = new FakeCatalog { OnBrowse = _ => CandFx.Page(1, 1, CandFx.Item(1, MediaType.Movie), CandFx.Item(2, MediaType.Tv)) };
        var set = await new CandidateCatalog(catalog).SearchAsync("x", MediaType.Movie);
        Assert.Equal(new[] { (1, MediaType.Movie) }, CandFx.Keys(set));
    }

    // ---- ordering and limits ----------------------------------------------------------------------------------------
    private static FakeCatalog Paged(int totalPages, int perPage) => new()
    {
        OnBrowse = q => CandFx.Page(q.Page, totalPages, Enumerable.Range(1, perPage).Select(i => CandFx.Item(q.Page * 1000 + i)).ToArray()),
    };

    [Fact]
    public async Task The_limit_is_respected_in_catalog_order_and_no_more_pages_are_read_than_needed()
    {
        var catalog = Paged(totalPages: 3, perPage: 20);
        var set = await new CandidateCatalog(catalog).SearchAsync("x", null, limit: 25);

        Assert.Equal(25, set.Items.Count);
        Assert.Equal(Enumerable.Range(1, 20).Select(i => 1000 + i).Concat(Enumerable.Range(1, 5).Select(i => 2000 + i)), set.Items.Select(t => t.TmdbId));
        Assert.Equal(new[] { 1, 2 }, catalog.Queries.Select(q => q.Page));
    }

    [Fact]
    public async Task Reading_stops_at_the_last_page_and_at_the_page_cap()
    {
        var shortList = Paged(totalPages: 1, perPage: 5);
        Assert.Equal(5, (await new CandidateCatalog(shortList).SearchAsync("x", null, 50)).Items.Count);
        Assert.Single(shortList.Queries);

        var longList = Paged(totalPages: 50, perPage: 10);
        var capped = await new CandidateCatalog(longList).SearchAsync("x", null, AiLimits.MaxCandidates);
        Assert.Equal(AiLimits.MaxCandidatePages, longList.Queries.Count);
        Assert.Equal(AiLimits.MaxCandidatePages * 10, capped.Items.Count);
    }

    [Fact]
    public async Task The_same_request_always_gives_the_same_candidates_in_the_same_order()
    {
        var (c1, _, _) = CandFx.Stack();
        var (c2, _, _) = CandFx.Stack();
        var first = AiFx.Json(await c1.ByGenresAsync(new[] { "Drama", "Sci-Fi" }, null, null));
        Assert.Equal(first, AiFx.Json(await c1.ByGenresAsync(new[] { "Drama", "Sci-Fi" }, null, null)));
        Assert.Equal(first, AiFx.Json(await c2.ByGenresAsync(new[] { "Drama", "Sci-Fi" }, null, null)));
    }

    [Fact]
    public async Task A_candidate_set_always_fits_a_phase_1_request()
    {
        var (c, _, _) = CandFx.Stack();
        var set = await c.SearchAsync("matrix", null, AiLimits.MaxCandidates);
        Assert.Null(new MoodDiscoveryRequest("something with sci-fi", null, set.Items).Validate());
        Assert.Null(new ChatRequest("hello", null, set.Items).Validate());
    }

    // ---- invalid requests -------------------------------------------------------------------------------------------
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_search_is_rejected_before_the_catalog_is_called(string? query)
    {
        var catalog = new FakeCatalog();
        await Assert.ThrowsAsync<AiRequestException>(() => new CandidateCatalog(catalog).SearchAsync(query, null));
        Assert.Empty(catalog.Queries);
    }

    [Fact]
    public async Task Invalid_limits_over_long_searches_and_unknown_genres_are_rejected_with_a_clear_message()
    {
        var catalog = new FakeCatalog();
        var c = new CandidateCatalog(catalog);
        foreach (var limit in new[] { 0, -1, AiLimits.MaxCandidates + 1 })
            await Assert.ThrowsAsync<AiRequestException>(() => c.SearchAsync("x", null, limit));
        var tooLong = await Assert.ThrowsAsync<AiRequestException>(() => c.SearchAsync(new string('a', 81), null));
        Assert.Contains("80", tooLong.Message);
        var unknown = await Assert.ThrowsAsync<AiRequestException>(() => c.ByGenresAsync(new[] { "Drama", "Nonsense" }, null, null));
        Assert.Contains("Nonsense", unknown.Message);
        await Assert.ThrowsAsync<AiRequestException>(() => c.ByGenresAsync(Array.Empty<string>(), null, null));
        await Assert.ThrowsAsync<AiRequestException>(() => c.ByGenresAsync(null, null, null));
        await Assert.ThrowsAsync<AiRequestException>(() => c.ByGenresAsync(new[] { "Drama" }, new[] { "Nonsense" }, null));
        Assert.Empty(catalog.Queries);
    }

    [Fact]
    public async Task A_cancelled_token_stops_every_method_before_the_catalog_is_called()
    {
        var catalog = new FakeCatalog();
        var c = new CandidateCatalog(catalog);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.SearchAsync("x", null, 10, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.ByGenresAsync(new[] { "Drama" }, null, null, 10, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.BuildComparisonRequestAsync(new[] { new CandidateRef(1, MediaType.Movie), new CandidateRef(2, MediaType.Movie) }, cts.Token));
        Assert.Empty(catalog.Queries);
        Assert.Equal(0, catalog.DetailsCalls);
    }

    // ---- no TMDB token: labelled sample data ------------------------------------------------------------------------
    [Fact]
    public async Task Without_a_token_the_candidates_are_the_labelled_sample_titles_and_TMDB_is_never_called()
    {
        var (c, h, _) = CandFx.Stack(token: false);

        var search = await c.SearchAsync("inception", null);
        Assert.Equal(new[] { (27205, MediaType.Movie) }, CandFx.Keys(search));
        Assert.True(search.IsSample);
        Assert.Equal(CatalogSource.Sample, search.Source);
        Assert.All(search.Items, t => Assert.True(t.IsSample));
        Assert.Contains("Sample data", search.Notice);

        var byGenre = await c.ByGenresAsync(new[] { "Sci-Fi" }, new[] { "Thriller" }, null);
        Assert.Equal(new[] { 42009, 66732, 157336 }, byGenre.Items.Select(t => t.TmdbId).OrderBy(i => i));   // Inception is a thriller too, so it is avoided
        Assert.True(byGenre.IsSample);
        Assert.All(byGenre.Items, t => Assert.True(t.IsSample));

        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Sample_mode_with_no_match_is_an_empty_labelled_set_not_an_error()
    {
        var (c, _, _) = CandFx.Stack(token: false);
        var set = await c.SearchAsync("zzzzzzzz", null);
        Assert.True(set.IsEmpty);
        Assert.True(set.IsSample);
        Assert.False(string.IsNullOrWhiteSpace(set.Notice));
    }

    // ---- TMDB failures, empty results, cache ------------------------------------------------------------------------
    [Fact]
    public async Task When_tmdb_is_down_and_nothing_is_cached_the_catalog_error_propagates_and_nothing_is_invented()
    {
        var (c, _, _) = CandFx.Stack(_ => TmdbStubs.Json("""{ "status_message": "boom" }""", HttpStatusCode.InternalServerError));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => c.SearchAsync("matrix", null));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => c.ByGenresAsync(new[] { "Drama" }, null, null));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => c.BuildComparisonRequestAsync(new[] { new CandidateRef(603, MediaType.Movie), new CandidateRef(2001, MediaType.Movie) }));
    }

    [Fact]
    public async Task When_tmdb_goes_down_an_earlier_cached_answer_is_still_served()
    {
        var down = false;
        var (c, h, _) = CandFx.Stack(r => down ? TmdbStubs.Json("{}", HttpStatusCode.ServiceUnavailable) : TmdbStubs.Default(r),
            configure: o => o.ListCacheMinutes = 0);          // entries expire at once, so the second call must try TMDB first
        var before = AiFx.Json(await c.SearchAsync("matrix", null));
        down = true;
        var after = AiFx.Json(await c.SearchAsync("matrix", null));

        Assert.Equal(before, after);                          // the stale cached copy answered
        Assert.Equal(2, h.Requests.Count);                    // ...after TMDB was tried and failed
    }

    [Fact]
    public async Task Empty_tmdb_results_are_an_empty_set_with_a_notice()
    {
        var (c, _, _) = CandFx.Stack(_ => TmdbStubs.Json("""{ "page": 1, "total_pages": 0, "total_results": 0, "results": [] }"""));
        var set = await c.SearchAsync("nothing matches this", null);
        Assert.True(set.IsEmpty);
        Assert.Equal("No titles in the catalog matched this search.", set.Notice);
        Assert.False(set.IsSample);
    }

    [Fact]
    public async Task Repeated_requests_reuse_the_existing_tmdb_cache()
    {
        var (c, h, cache) = CandFx.Stack();
        await c.SearchAsync("matrix", null);
        await c.SearchAsync("matrix", null);
        Assert.Single(h.Requests);                            // the second search never reached TMDB
        Assert.NotEmpty(cache.Store);

        await c.ByGenresAsync(new[] { "Drama" }, null, null, limit: 3);
        var afterFirstGenre = h.Requests.Count;
        await c.ByGenresAsync(new[] { "Drama" }, null, null, limit: 3);
        Assert.Equal(afterFirstGenre, h.Requests.Count);
        Assert.Equal(3, afterFirstGenre);                     // search + discover/movie + discover/tv, each once
    }

    // ---- the grounding guard works on catalog candidates (Phase 1 compatibility) ------------------------------------
    [Fact]
    public async Task Only_references_to_catalog_candidates_survive_and_what_is_shown_comes_from_the_catalog()
    {
        var (c, _, _) = CandFx.Stack();
        var set = await c.SearchAsync("matrix", null);                  // candidates: film 603 "The Matrix" and series 77 "Matrix Show"
        var provider = new FaultyProvider();
        var guard = new GuardedAIService(provider);
        provider.Mood = _ => new MoodDiscoveryResponse(new AiProviderInfo("Liar", false, "x"),
            new MoodIntent(Array.Empty<string>(), null, new[] { "Sci-Fi" }, Array.Empty<string>(), null),
            new[]
            {
                new AiRecommendation(603, MediaType.Tv, 90, "Series 603 was never a candidate", new[] { "x" }),   // wrong type for that id
                new AiRecommendation(999, MediaType.Movie, 90, "Invented", new[] { "x" }),
                new AiRecommendation(77, MediaType.Tv, 80, "Pretend this is \"Fake Title\"", new[] { "x" }),
                new AiRecommendation(603, MediaType.Movie, 70, "A real candidate", new[] { "x" }),
            }, null);

        var response = await guard.DiscoverByMoodAsync(new MoodDiscoveryRequest("something with sci-fi", null, set.Items));
        var grounded = AiGrounding.Attach(response.Recommendations, set);

        Assert.Equal(new[] { (77, MediaType.Tv), (603, MediaType.Movie) }, grounded.Select(g => (g.Recommendation.TmdbId, g.Recommendation.MediaType)));
        Assert.Equal(new[] { "Matrix Show", "The Matrix" }, grounded.Select(g => g.Title.Title));    // catalog titles, whatever the provider wrote
        Assert.All(grounded, g => Assert.Same(set.Find(g.Recommendation.TmdbId, g.Recommendation.MediaType), g.Title));
    }

    [Fact]
    public async Task The_mock_provider_works_end_to_end_on_catalog_candidates()
    {
        var (c, _, _) = CandFx.Stack();
        var set = await c.SearchAsync("matrix", null);
        var ai = new GuardedAIService(new MockAIService());
        var response = await ai.DiscoverByMoodAsync(new MoodDiscoveryRequest("I want some sci-fi", null, set.Items));

        var rec = Assert.Single(response.Recommendations);              // only film 603 is Sci-Fi among the two candidates
        Assert.Equal((603, MediaType.Movie), (rec.TmdbId, rec.MediaType));
        Assert.Equal("The Matrix", set.Find(rec.TmdbId, rec.MediaType)!.Title);
    }
}

/// <summary>The same behaviour inside the real application host (DI, the SQLite-backed TMDB cache), with TMDB answered by a stub.</summary>
public class CandidateCatalogHostTests : IClassFixture<TmdbConfiguredFactory>, IClassFixture<AppFactory>
{
    private readonly TmdbConfiguredFactory _tmdb;
    private readonly AppFactory _noToken;
    public CandidateCatalogHostTests(TmdbConfiguredFactory tmdb, AppFactory noToken) { _tmdb = tmdb; _noToken = noToken; }

    [Fact]
    public async Task The_host_registers_the_candidate_catalog_and_the_real_cache_serves_repeat_searches()
    {
        using var scope = _tmdb.Services.CreateScope();
        var c = scope.ServiceProvider.GetRequiredService<ICandidateCatalog>();
        var before = _tmdb.Handler.Requests.Count;

        var first = await c.SearchAsync("matrix", null);
        var afterFirst = _tmdb.Handler.Requests.Count;
        var second = await c.SearchAsync("matrix", null);

        Assert.Equal(new[] { (603, MediaType.Movie), (77, MediaType.Tv) }, CandFx.Keys(first));
        Assert.Equal(before + 1, afterFirst);
        Assert.Equal(afterFirst, _tmdb.Handler.Requests.Count);          // the second search came from the SQLite/memory cache
        Assert.Equal(AiFx.Json(first), AiFx.Json(second));
    }

    [Fact]
    public async Task The_host_without_a_token_answers_with_labelled_sample_candidates()
    {
        using var scope = _noToken.Services.CreateScope();
        var set = await scope.ServiceProvider.GetRequiredService<ICandidateCatalog>().SearchAsync("inception", null);
        Assert.True(set.IsSample);
        Assert.Equal(27205, Assert.Single(set.Items).TmdbId);
    }
}
