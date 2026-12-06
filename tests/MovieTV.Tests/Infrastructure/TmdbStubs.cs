using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests.Infrastructure;

/// <summary>HttpMessageHandler that answers from a delegate and records every request (so tests can assert on URLs, headers and call counts).</summary>
public class StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
    public List<HttpRequestMessage> Requests { get; } = new();
    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request);
        return Task.FromResult(_fn(request));
    }
}

public static class TmdbStubs
{
    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // The same id (603) exists as a movie AND as a TV show on purpose: the app must never mix them up.
    public const string DiscoverMovie = """
    { "page": 1, "total_pages": 3, "total_results": 55, "results": [
      { "id": 603, "title": "The Matrix", "release_date": "1999-03-30", "poster_path": "/matrix.jpg", "overview": "A hacker learns the truth.", "vote_average": 8.2, "vote_count": 25000, "genre_ids": [28, 878] },
      { "id": 604, "title": "No Poster Film", "release_date": "", "poster_path": null, "overview": "", "vote_average": 0, "vote_count": 0, "genre_ids": [] } ] }
    """;

    public const string DiscoverTv = """
    { "page": 1, "total_pages": 2, "total_results": 30, "results": [
      { "id": 603, "name": "Matrix: The Series", "first_air_date": "2021-05-01", "poster_path": "/series.jpg", "overview": "A show.", "vote_average": 7.0, "vote_count": 900, "genre_ids": [10765, 18] } ] }
    """;

    public const string SearchMulti = """
    { "page": 1, "total_pages": 1, "total_results": 3, "results": [
      { "media_type": "movie", "id": 603, "title": "The Matrix", "release_date": "1999-03-30", "genre_ids": [28, 878], "vote_average": 8.2, "vote_count": 100 },
      { "media_type": "person", "id": 6384, "name": "Keanu Reeves" },
      { "media_type": "tv", "id": 77, "name": "Matrix Show", "first_air_date": "2010-01-01", "genre_ids": [18], "vote_average": 6.5, "vote_count": 20 } ] }
    """;

    public const string MovieDetails = """
    { "id": 603, "title": "The Matrix", "tagline": "Welcome to the Real World.", "overview": "A hacker learns the truth.",
      "release_date": "1999-03-30", "runtime": 136, "poster_path": "/matrix.jpg", "backdrop_path": "/matrix-bg.jpg",
      "vote_average": 8.2, "vote_count": 25000, "status": "Released",
      "genres": [ { "id": 28, "name": "Action" }, { "id": 878, "name": "Science Fiction" } ],
      "credits": { "cast": [ { "name": "Keanu Reeves", "character": "Neo" }, { "name": "Carrie-Anne Moss", "character": "Trinity" } ],
                   "crew": [ { "job": "Director", "name": "Lana Wachowski" }, { "job": "Editor", "name": "Zach Staenberg" } ] } }
    """;

    public const string TvDetails = """
    { "id": 603, "name": "Matrix: The Series", "overview": "A show.", "first_air_date": "2021-05-01", "episode_run_time": [45],
      "number_of_seasons": 2, "number_of_episodes": 16, "poster_path": "/series.jpg", "vote_average": 7.0, "vote_count": 900, "status": "Returning Series",
      "genres": [ { "id": 10765, "name": "Sci-Fi & Fantasy" } ], "created_by": [ { "name": "Jane Doe" } ],
      "credits": { "cast": [ { "name": "Some Actor", "character": "Lead" } ], "crew": [] } }
    """;

    /// <summary>Routes by path like the real TMDB API does.</summary>
    public static HttpResponseMessage Default(HttpRequestMessage r)
    {
        var path = r.RequestUri!.AbsolutePath;
        if (path.EndsWith("discover/movie")) return Json(DiscoverMovie);
        if (path.EndsWith("discover/tv")) return Json(DiscoverTv);
        if (path.EndsWith("search/multi")) return Json(SearchMulti);
        if (path.EndsWith("search/movie")) return Json(DiscoverMovie);
        if (path.EndsWith("search/tv")) return Json(DiscoverTv);
        if (path.EndsWith("movie/603")) return Json(MovieDetails);
        if (path.EndsWith("tv/603")) return Json(TvDetails);
        // Any other title id from 2000 to 2999 exists (as both movie and tv) so tests can use a private title each.
        var m = System.Text.RegularExpressions.Regex.Match(path, @"/(movie|tv)/(\d+)$");
        if (m.Success && int.Parse(m.Groups[2].Value) is >= 2000 and < 3000)
        {
            var id = m.Groups[2].Value;
            return m.Groups[1].Value == "movie"
                ? Json($$"""{ "id": {{id}}, "title": "Stub Movie {{id}}", "release_date": "2001-01-01", "overview": "Generated.", "runtime": 100, "vote_average": 7.5, "vote_count": 1234, "genres": [], "credits": { "cast": [], "crew": [] } }""")
                : Json($$"""{ "id": {{id}}, "name": "Stub Show {{id}}", "first_air_date": "2002-02-02", "overview": "Generated.", "vote_average": 6.5, "vote_count": 99, "genres": [], "credits": { "cast": [], "crew": [] } }""");
        }
        return Json("""{ "success": false, "status_code": 34 }""", HttpStatusCode.NotFound);
    }
}

/// <summary>The app with a TMDB token configured and the TMDB HTTP calls answered by a stub (never the real service).</summary>
public class TmdbConfiguredFactory : AppFactory
{
    public StubHandler Handler { get; }

    public TmdbConfiguredFactory() : this(null) { }

    protected TmdbConfiguredFactory(Func<HttpRequestMessage, HttpResponseMessage>? responder) =>
        Handler = new StubHandler(responder ?? TmdbStubs.Default);

    protected override void ConfigureExtra(IWebHostBuilder builder)
    {
        builder.UseSetting("Tmdb:ReadAccessToken", "test-token-not-real-0123456789");
        builder.UseSetting("Tmdb:MaxRetries", "1");
        builder.UseSetting("Tmdb:RetryDelayMs", "0");
        builder.ConfigureTestServices(services =>
            services.AddHttpClient<ITmdbClient, TmdbClient>().ConfigurePrimaryHttpMessageHandler(() => Handler));
    }
}

/// <summary>Configured token, but TMDB answers 500 for everything (outage).</summary>
public class TmdbOutageFactory : TmdbConfiguredFactory
{
    public TmdbOutageFactory() : base(_ => TmdbStubs.Json("""{ "status_message": "boom" }""", HttpStatusCode.InternalServerError)) { }
}
