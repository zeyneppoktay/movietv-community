using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

public class SampleCatalogTests
{
    private static BrowseQuery Q(string? q = null, string? type = null, string? genre = null, string? year = null, string? rating = null, string? sort = null, int? page = null)
    {
        Assert.True(BrowseQuery.TryCreate(q, type, genre, year, rating, sort, page, out var query, out var err), err);
        return query;
    }

    [Fact]
    public void Holds_eleven_sample_titles_with_unique_type_and_id_pairs()
    {
        Assert.Equal(11, SampleCatalog.Keys.Count);
        Assert.Equal(11, SampleCatalog.Keys.Select(k => (k.Type, k.Id)).Distinct().Count());
        Assert.Contains(SampleCatalog.Keys, k => k.Type == MediaType.Movie) ;
        Assert.Contains(SampleCatalog.Keys, k => k.Type == MediaType.Tv);
    }

    [Fact]
    public void Everything_it_returns_is_flagged_as_sample()
    {
        var cat = new SampleCatalog();
        var page = cat.Browse(Q());
        Assert.Equal(CatalogSource.Sample, page.Source);
        Assert.NotNull(page.Notice);
        Assert.All(page.Result.Items, i => Assert.True(i.IsSample));
        Assert.True(cat.GetDetails(MediaType.Movie, 27205)!.IsSample);
    }

    [Fact]
    public void Paging_splits_eleven_titles_over_two_pages()
    {
        var cat = new SampleCatalog();
        var p1 = cat.Browse(Q(page: 1)).Result; var p2 = cat.Browse(Q(page: 2)).Result; var p3 = cat.Browse(Q(page: 3)).Result;
        Assert.Equal(2, p1.TotalPages);
        Assert.Equal(11, p1.TotalResults);
        Assert.Equal(6, p1.Items.Count);
        Assert.Equal(5, p2.Items.Count);
        Assert.Empty(p3.Items);
        Assert.Empty(p1.Items.Select(i => i.TmdbId).Intersect(p2.Items.Select(i => i.TmdbId)));
    }

    [Fact]
    public void Type_genre_year_rating_and_search_filters_work()
    {
        var cat = new SampleCatalog();
        Assert.All(cat.Browse(Q(type: "tv")).Result.Items, i => Assert.Equal(MediaType.Tv, i.MediaType));
        Assert.All(cat.Browse(Q(type: "movie")).Result.Items, i => Assert.Equal(MediaType.Movie, i.MediaType));
        Assert.All(cat.Browse(Q(genre: "Animation")).Result.Items, i => Assert.Contains("Animation", i.Genres));
        Assert.All(cat.Browse(Q(year: "2010s")).Result.Items, i => Assert.InRange(i.Year!.Value, 2010, 2019));
        Assert.All(cat.Browse(Q(rating: "8.6")).Result.Items, i => Assert.True(i.VoteAverage >= 8.6));
        Assert.Equal("Inception", Assert.Single(cat.Browse(Q(q: "inception")).Result.Items).Title);
        Assert.Empty(cat.Browse(Q(q: "zzzz-no-such-title")).Result.Items);
    }

    [Fact]
    public void Details_are_looked_up_by_type_and_id_together()
    {
        var cat = new SampleCatalog();
        Assert.NotNull(cat.GetDetails(MediaType.Movie, 27205));      // Inception is a movie...
        Assert.Null(cat.GetDetails(MediaType.Tv, 27205));            // ...and not a TV show
        Assert.Null(cat.GetDetails(MediaType.Movie, 1396));          // Breaking Bad is TV only
        Assert.Equal(5, cat.GetDetails(MediaType.Tv, 1396)!.Seasons);
    }
}

/// <summary>Scenario 1: no TMDB token configured. The whole catalog flow must work on labelled sample data.</summary>
public class TokenMissingEndpointTests : IClassFixture<AppFactory>
{
    private readonly HttpClient _c;
    public TokenMissingEndpointTests(AppFactory f) => _c = f.NewClient();

    [Fact]
    public async Task Browse_api_returns_labelled_sample_data()
    {
        var d = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse");
        Assert.Equal("sample", d.GetProperty("source").GetString());
        Assert.Contains("Sample data", d.GetProperty("notice").GetString());
        Assert.Equal(6, d.GetProperty("items").GetArrayLength());
        Assert.Equal(2, d.GetProperty("totalPages").GetInt32());
        Assert.All(d.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("isSample").GetBoolean()));
    }

    [Fact]
    public async Task Media_types_are_distinct_in_filters_and_in_item_urls()
    {
        var tv = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse?type=tv");
        Assert.All(tv.GetProperty("items").EnumerateArray(), i =>
        {
            Assert.Equal("tv", i.GetProperty("mediaType").GetString());
            Assert.StartsWith("/title/tv/", i.GetProperty("url").GetString());
        });
        var movies = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse?type=movie&sort=az");
        Assert.All(movies.GetProperty("items").EnumerateArray(), i => Assert.StartsWith("/title/movie/", i.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task Empty_results_and_paging_beyond_the_end_are_valid_responses()
    {
        var none = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse?q=zzzz-nothing");
        Assert.Equal(0, none.GetProperty("items").GetArrayLength());
        Assert.Equal(0, none.GetProperty("totalResults").GetInt32());
        var past = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse?page=9");
        Assert.Equal(0, past.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("type=film")]
    [InlineData("genre=Nonsense")]
    [InlineData("page=0")]
    [InlineData("page=501")]
    [InlineData("rating=99")]
    [InlineData("sort=cheapest")]
    [InlineData("year=1850s")]
    public async Task Invalid_parameters_get_400_with_a_message(string query)
    {
        var res = await _c.GetAsync("/api/titles/browse?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Browse_page_has_the_project2_filters_and_all_states()
    {
        var html = await _c.GetStringAsync("/Browse");
        foreach (var id in new[] { "id=\"filters\"", "id=\"f-genre\"", "id=\"grid\"", "id=\"no-results\"", "id=\"browse-error\"", "id=\"pager\"", "id=\"result-count\"" })
            Assert.Contains(id, html);
        Assert.Contains("Sample data", html);                 // the notice is rendered server-side too
        Assert.Contains("<option value=\"Sci-Fi\">", html);
    }

    [Fact]
    public async Task Title_page_renders_for_a_sample_title_and_is_labelled()
    {
        var res = await _c.GetAsync("/title/movie/27205");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("<h1>Inception</h1>", html);
        Assert.Contains("Sample", html);
        Assert.Contains("148 min", html);
    }

    [Theory]
    [InlineData("/title/tv/27205")]       // Inception is a movie, not a TV show
    [InlineData("/title/movie/1396")]     // Breaking Bad is a TV show, not a movie
    [InlineData("/title/series/1396")]    // unknown media type
    [InlineData("/title/movie/999999")]   // unknown id
    [InlineData("/title/movie/0")]
    public async Task Wrong_type_unknown_type_or_unknown_id_is_a_friendly_404(string url)
    {
        var res = await _c.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Contains("find that page", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Home_page_has_the_popular_rails_and_navigation_is_intact()
    {
        var html = await _c.GetStringAsync("/");
        Assert.Contains("data-rail=\"movie\"", html);
        Assert.Contains("data-rail=\"tv\"", html);
        foreach (var nav in new[] { "data-nav=\"home\"", "data-nav=\"browse\"", "data-nav=\"ai\"", "data-nav=\"watchlist\"" })
            Assert.Contains(nav, html);
        Assert.Contains("TMDB", html);
    }
}

/// <summary>Scenario 2: TMDB token configured. Real code path (client, mapping, cache) with the HTTP layer stubbed.</summary>
public class TokenConfiguredEndpointTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    private readonly HttpClient _c;
    public TokenConfiguredEndpointTests(TmdbConfiguredFactory f) { _f = f; _c = f.NewClient(); }

    [Fact]
    public async Task Browse_api_returns_tmdb_results_with_poster_urls_on_the_tmdb_cdn()
    {
        var d = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse");
        Assert.Equal("tmdb", d.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, d.GetProperty("notice").ValueKind);
        var items = d.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);                    // 2 movies + 1 tv from the stubbed TMDB lists
        var matrix = items.Single(i => i.GetProperty("id").GetInt32() == 603 && i.GetProperty("mediaType").GetString() == "movie");
        Assert.Equal("https://image.tmdb.org/t/p/w342/matrix.jpg", matrix.GetProperty("posterUrl").GetString());
        Assert.False(matrix.GetProperty("isSample").GetBoolean());
        Assert.Equal("/title/movie/603", matrix.GetProperty("url").GetString());
        // the same numeric id as a TV show is a different record with a different address
        var tv = items.Single(i => i.GetProperty("id").GetInt32() == 603 && i.GetProperty("mediaType").GetString() == "tv");
        Assert.Equal("/title/tv/603", tv.GetProperty("url").GetString());
    }

    [Fact]
    public async Task The_token_is_sent_to_tmdb_as_a_bearer_header_and_never_reaches_the_browser()
    {
        var body = await _c.GetStringAsync("/api/titles/browse");
        var page = await _c.GetStringAsync("/Browse");
        Assert.DoesNotContain("test-token-not-real", body);
        Assert.DoesNotContain("test-token-not-real", page);
        Assert.DoesNotContain("test-token-not-real", await _c.GetStringAsync("/js/browse.js"));

        var req = _f.Handler.Requests.First();
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal("test-token-not-real-0123456789", req.Headers.Authorization.Parameter);
        Assert.DoesNotContain("test-token", req.RequestUri!.ToString());
    }

    [Fact]
    public async Task Browse_page_has_no_sample_notice_when_tmdb_is_configured()
    {
        var html = await _c.GetStringAsync("/Browse");
        Assert.DoesNotContain("no TMDB access token is configured", html);
    }

    [Fact]
    public async Task Search_goes_to_tmdb_search()
    {
        var d = await _c.GetFromJsonAsync<JsonElement>("/api/titles/browse?q=matrix");
        Assert.Equal(2, d.GetProperty("items").GetArrayLength());   // the "person" result is dropped
        Assert.Contains(_f.Handler.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("search/multi") && r.RequestUri.Query.Contains("query=matrix"));
    }

    [Fact]
    public async Task Movie_details_page_shows_real_tmdb_data()
    {
        var res = await _c.GetAsync("/title/movie/603");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("<h1>The Matrix</h1>", html);
        Assert.Contains("Welcome to the Real World.", html);
        Assert.Contains("136 min", html);
        Assert.Contains("Directed by Lana Wachowski", html);
        Assert.Contains("Keanu Reeves", html);
        Assert.Contains("https://image.tmdb.org/t/p/w500/matrix.jpg", html);        // poster
        Assert.Contains("https://image.tmdb.org/t/p/w1280/matrix-bg.jpg", html);    // backdrop
        Assert.DoesNotContain("Sample data", html);
    }

    [Fact]
    public async Task Tv_and_movie_with_the_same_id_render_different_pages()
    {
        var movie = await _c.GetStringAsync("/title/movie/603");
        var tv = await _c.GetStringAsync("/title/tv/603");
        Assert.Contains("The Matrix", movie);
        Assert.DoesNotContain("Matrix: The Series", movie);
        Assert.Contains("Matrix: The Series", tv);
        Assert.Contains("2 seasons", tv);
        Assert.Contains("Created by Jane Doe", tv);
    }

    [Fact]
    public async Task Unknown_title_is_a_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _c.GetAsync("/title/movie/424242")).StatusCode);
    }
}

/// <summary>Scenario 3: token configured, but TMDB is down. The app must degrade gracefully, not crash.</summary>
public class TmdbOutageEndpointTests : IClassFixture<TmdbOutageFactory>
{
    private readonly HttpClient _c;
    public TmdbOutageEndpointTests(TmdbOutageFactory f) => _c = f.NewClient();

    [Fact]
    public async Task Browse_api_returns_503_with_a_friendly_message()
    {
        var res = await _c.GetAsync("/api/titles/browse");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("temporarily unavailable", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Title_page_shows_a_retry_page_not_a_crash()
    {
        var res = await _c.GetAsync("/title/movie/603");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("couldn't load this title", html);
        Assert.Contains("Try again", html);
    }

    [Fact]
    public async Task Core_pages_that_do_not_need_tmdb_still_work()
    {
        // Core pages keep working while the external API is down.
        Assert.Equal(HttpStatusCode.OK, (await _c.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _c.GetAsync("/Browse")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _c.GetAsync("/Account/Login")).StatusCode);
    }
}
