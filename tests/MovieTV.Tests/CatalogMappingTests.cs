using System.Text.Json;
using Microsoft.Extensions.Options;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

/// <summary>ITmdbClient that answers from the canned TMDB JSON and records the endpoints and parameters used.</summary>
public class RecordingTmdbClient : ITmdbClient
{
    public List<(string Path, Dictionary<string, string?> Query)> Calls { get; } = new();

    public Task<JsonElement?> GetAsync(string path, IReadOnlyDictionary<string, string?> query, TimeSpan ttl, CancellationToken ct = default)
    {
        Calls.Add((path, new Dictionary<string, string?>(query)));
        var res = TmdbStubs.Default(new HttpRequestMessage(HttpMethod.Get, "https://x/3/" + path));
        if (!res.IsSuccessStatusCode) return Task.FromResult<JsonElement?>(null);
        return Task.FromResult<JsonElement?>(JsonDocument.Parse(res.Content.ReadAsStringAsync(ct).Result).RootElement.Clone());
    }
}

public class CatalogMappingTests
{
    private static (TmdbCatalog Catalog, RecordingTmdbClient Client) Make()
    {
        var c = new RecordingTmdbClient();
        return (new TmdbCatalog(c, Options.Create(new TmdbOptions { ReadAccessToken = "t" })), c);
    }

    private static BrowseQuery Q(string? q = null, string? type = null, string? genre = null, string? year = null, string? rating = null, string? sort = null, int? page = null)
    {
        Assert.True(BrowseQuery.TryCreate(q, type, genre, year, rating, sort, page, out var query, out var err), err);
        return query;
    }

    [Fact]
    public async Task Discover_maps_fields_and_keeps_movie_and_tv_distinct()
    {
        var (catalog, client) = Make();
        var page = await catalog.BrowseAsync(Q(), CancellationToken.None);

        Assert.Equal(CatalogSource.Tmdb, page.Source);
        Assert.Contains(client.Calls, c => c.Path == "discover/movie");
        Assert.Contains(client.Calls, c => c.Path == "discover/tv");

        var matrixMovie = page.Result.Items.Single(i => i.TmdbId == 603 && i.MediaType == MediaType.Movie);
        var matrixTv = page.Result.Items.Single(i => i.TmdbId == 603 && i.MediaType == MediaType.Tv);
        Assert.Equal("The Matrix", matrixMovie.Title);
        Assert.Equal(1999, matrixMovie.Year);
        Assert.Equal("/matrix.jpg", matrixMovie.PosterPath);
        Assert.Equal(new[] { "Action", "Sci-Fi" }, matrixMovie.Genres);
        Assert.Equal("Matrix: The Series", matrixTv.Title);
        Assert.Equal(2021, matrixTv.Year);
        Assert.Contains("Sci-Fi & Fantasy", matrixTv.Genres);
        Assert.Equal(3, page.Result.TotalPages);                 // max of the two lists
        Assert.Equal(85, page.Result.TotalResults);              // 55 + 30
    }

    [Fact]
    public async Task Unrated_titles_have_no_score_and_missing_dates_are_tolerated()
    {
        var (catalog, _) = Make();
        var page = await catalog.BrowseAsync(Q(type: "movie"), CancellationToken.None);
        var bare = page.Result.Items.Single(i => i.TmdbId == 604);
        Assert.Null(bare.VoteAverage);
        Assert.Null(bare.Year);
        Assert.Null(bare.ReleaseDate);
        Assert.Empty(bare.Genres);
    }

    [Fact]
    public async Task Type_filter_queries_only_that_media_type()
    {
        var (catalog, client) = Make();
        await catalog.BrowseAsync(Q(type: "tv"), CancellationToken.None);
        Assert.All(client.Calls, c => Assert.Equal("discover/tv", c.Path));
    }

    [Fact]
    public async Task Filters_and_sort_are_translated_to_tmdb_parameters()
    {
        var (catalog, client) = Make();
        await catalog.BrowseAsync(Q(type: "movie", genre: "Sci-Fi", year: "1990s", rating: "7", sort: "top", page: 2), CancellationToken.None);
        var p = client.Calls.Single().Query;
        Assert.Equal("878", p["with_genres"]);
        Assert.Equal("vote_average.desc", p["sort_by"]);
        Assert.Equal("1990-01-01", p["primary_release_date.gte"]);
        Assert.Equal("1999-12-31", p["primary_release_date.lte"]);
        Assert.Equal("7", p["vote_average.gte"]);
        Assert.Equal("2", p["page"]);
    }

    [Fact]
    public async Task Tv_uses_its_own_genre_ids_and_date_field()
    {
        var (catalog, client) = Make();
        await catalog.BrowseAsync(Q(type: "tv", genre: "Sci-Fi", year: "2010s"), CancellationToken.None);
        var p = client.Calls.Single().Query;
        Assert.Equal("10765", p["with_genres"]);          // TV "Sci-Fi & Fantasy", not the movie id 878
        Assert.Equal("2010-01-01", p["first_air_date.gte"]);
    }

    [Fact]
    public async Task A_film_only_genre_skips_tv_and_explains_why()
    {
        var (catalog, client) = Make();
        var page = await catalog.BrowseAsync(Q(genre: "Horror"), CancellationToken.None);
        Assert.All(client.Calls, c => Assert.Equal("discover/movie", c.Path));
        Assert.Contains("film genre only", page.Notice);

        var onlyTv = await catalog.BrowseAsync(Q(type: "tv", genre: "Horror"), CancellationToken.None);
        Assert.Empty(onlyTv.Result.Items);
        Assert.NotNull(onlyTv.Notice);
    }

    [Fact]
    public async Task Genre_notices_are_worded_correctly_for_every_genre_and_media_type()
    {
        foreach (var genre in GenreMap.UiGenres)
        {
            var existsForTv = GenreMap.IdFor(MediaType.Tv, genre) is not null;
            var tvOnly = await Make().Catalog.BrowseAsync(Q(type: "tv", genre: genre), CancellationToken.None);
            var both = await Make().Catalog.BrowseAsync(Q(genre: genre), CancellationToken.None);
            var filmsOnly = await Make().Catalog.BrowseAsync(Q(type: "movie", genre: genre), CancellationToken.None);

            if (existsForTv)
            {
                Assert.Null(tvOnly.Notice);
                Assert.Null(both.Notice);
            }
            else
            {
                Assert.Equal($"The genre “{genre}” does not exist for TV series on TMDB.", tvOnly.Notice);       // was "...for tv seriess on TMDB."
                Assert.Equal($"“{genre}” is a film genre only, so TV series are not included.", both.Notice);
                Assert.Empty(tvOnly.Result.Items);
            }
            Assert.Null(filmsOnly.Notice);                                   // every UI genre exists for films
            foreach (var notice in new[] { tvOnly.Notice, both.Notice }.Where(n => n is not null))
            {
                Assert.DoesNotContain("seriess", notice);
                Assert.DoesNotContain("tv series", notice!);                  // the name is always written "TV series"
            }
        }
    }

    [Fact]
    public void Media_types_read_correctly_inside_a_sentence()
    {
        Assert.Equal("film", MediaType.Movie.Noun());
        Assert.Equal("films", MediaType.Movie.Noun(plural: true));
        Assert.Equal("TV series", MediaType.Tv.Noun());
        Assert.Equal("TV series", MediaType.Tv.Noun(plural: true));          // "series" is the same for one or many: never "seriess"
    }

    [Fact]
    public async Task Search_uses_multi_search_and_drops_people()
    {
        var (catalog, client) = Make();
        var page = await catalog.BrowseAsync(Q(q: "matrix"), CancellationToken.None);
        Assert.Equal("search/multi", client.Calls.Single().Path);
        Assert.Equal("matrix", client.Calls.Single().Query["query"]);
        Assert.Equal(2, page.Result.Items.Count);
        Assert.DoesNotContain(page.Result.Items, i => i.Title == "Keanu Reeves");
        Assert.Contains(page.Result.Items, i => i.MediaType == MediaType.Tv && i.TmdbId == 77);
    }

    [Fact]
    public async Task Search_filters_narrow_the_returned_results()
    {
        var (catalog, _) = Make();
        var sciFi = await catalog.BrowseAsync(Q(q: "matrix", genre: "Sci-Fi"), CancellationToken.None);
        Assert.Equal(603, Assert.Single(sciFi.Result.Items).TmdbId);

        var old = await catalog.BrowseAsync(Q(q: "matrix", year: "pre1990"), CancellationToken.None);
        Assert.Empty(old.Result.Items);
    }

    [Fact]
    public async Task Movie_details_include_credits_runtime_genres_and_director()
    {
        var (catalog, client) = Make();
        var d = await catalog.GetDetailsAsync(MediaType.Movie, 603, CancellationToken.None);
        Assert.Equal("movie/603", client.Calls.Single().Path);
        Assert.Equal("credits", client.Calls.Single().Query["append_to_response"]);
        Assert.NotNull(d);
        Assert.Equal(136, d!.RuntimeMinutes);
        Assert.Equal("/matrix-bg.jpg", d.BackdropPath);
        Assert.Equal("Welcome to the Real World.", d.Tagline);
        Assert.Equal(new[] { "Action", "Sci-Fi" }, d.Genres);
        Assert.Equal("Directed by Lana Wachowski", d.CreditLine);
        Assert.Equal("Neo", d.Cast[0].Character);
    }

    [Fact]
    public async Task Tv_details_use_seasons_and_creators_not_movie_fields()
    {
        var (catalog, client) = Make();
        var d = await catalog.GetDetailsAsync(MediaType.Tv, 603, CancellationToken.None);
        Assert.Equal("tv/603", client.Calls.Single().Path);
        Assert.Equal("Matrix: The Series", d!.Title);
        Assert.Equal(2, d.Seasons);
        Assert.Equal(16, d.Episodes);
        Assert.Equal(45, d.RuntimeMinutes);
        Assert.Equal("Created by Jane Doe", d.CreditLine);
        Assert.Equal(MediaType.Tv, d.MediaType);
    }

    [Fact]
    public async Task Unknown_title_returns_null()
    {
        var (catalog, _) = Make();
        Assert.Null(await catalog.GetDetailsAsync(MediaType.Movie, 424242, CancellationToken.None));
    }
}

public class BrowseQueryTests
{
    [Theory]
    [InlineData("x", "film", null, null, null, null, 1)]          // bad type
    [InlineData(null, null, "NotAGenre", null, null, null, 1)]
    [InlineData(null, null, null, "1850s", null, null, 1)]
    [InlineData(null, null, null, null, "11", null, 1)]
    [InlineData(null, null, null, null, "abc", null, 1)]
    [InlineData(null, null, null, null, null, "cheapest", 1)]
    [InlineData(null, null, null, null, null, null, 0)]
    [InlineData(null, null, null, null, null, null, 501)]
    public void Invalid_input_is_rejected(string? q, string? type, string? genre, string? year, string? rating, string? sort, int page)
    {
        Assert.False(BrowseQuery.TryCreate(q, type, genre, year, rating, sort, page, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Overlong_search_text_is_rejected()
    {
        Assert.False(BrowseQuery.TryCreate(new string('a', 81), null, null, null, null, null, 1, out _, out _));
    }

    [Fact]
    public void Defaults_and_normalisation()
    {
        Assert.True(BrowseQuery.TryCreate("  matrix ", "TV", "sci-fi", "2010S", "7.5", null, null, out var q, out _));
        Assert.Equal("matrix", q.Q);
        Assert.Equal(MediaType.Tv, q.Type);
        Assert.Equal("Sci-Fi", q.Genre);
        Assert.Equal("relevance", q.Sort);   // default when searching
        Assert.Equal(1, q.Page);

        Assert.True(BrowseQuery.TryCreate(null, null, null, null, null, "relevance", null, out var q2, out _));
        Assert.Equal("popular", q2.Sort);    // "relevance" makes no sense without a search text
    }
}
