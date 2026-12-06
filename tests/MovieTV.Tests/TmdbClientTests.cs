using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

public class FakeCache : ITmdbCache
{
    public Dictionary<string, (string Json, DateTime Expires)> Store { get; } = new();
    public Task<string?> GetFreshAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(Store.TryGetValue(key, out var e) && e.Expires > DateTime.UtcNow ? e.Json : null);
    public Task<string?> GetStaleAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(Store.TryGetValue(key, out var e) ? e.Json : null);
    public Task SetAsync(string key, string json, TimeSpan ttl, CancellationToken ct = default)
    { Store[key] = (json, DateTime.UtcNow.Add(ttl)); return Task.CompletedTask; }
}

public class TmdbClientTests
{
    private static (TmdbClient Client, StubHandler Handler, FakeCache Cache) Make(Func<HttpRequestMessage, HttpResponseMessage> fn)
    {
        var handler = new StubHandler(fn);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.themoviedb.org/3/") };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "secret-token-xyz");
        var cache = new FakeCache();
        return (new TmdbClient(http, cache, NullLogger<TmdbClient>.Instance), handler, cache);
    }

    private static readonly Dictionary<string, string?> NoQuery = new();

    [Fact]
    public async Task Sends_the_token_as_a_header_and_never_in_the_url()
    {
        var (client, handler, _) = Make(_ => TmdbStubs.Json("""{ "ok": true }"""));
        await client.GetAsync("discover/movie", new Dictionary<string, string?> { ["page"] = "2" }, TimeSpan.FromMinutes(5));

        var req = handler.Requests.Single();
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.DoesNotContain("secret-token-xyz", req.RequestUri!.ToString());
        Assert.Contains("page=2", req.RequestUri.Query);
        Assert.Contains("include_adult=false", req.RequestUri.Query);
    }

    [Fact]
    public async Task Second_identical_request_is_served_from_cache()
    {
        var (client, handler, _) = Make(_ => TmdbStubs.Json("""{ "n": 1 }"""));
        await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5));
        await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Expired_cache_entries_trigger_a_new_request()
    {
        var (client, handler, _) = Make(_ => TmdbStubs.Json("""{ "n": 1 }"""));
        await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMilliseconds(-1)); // already expired
        await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Not_found_returns_null()
    {
        var (client, _, _) = Make(_ => TmdbStubs.Json("{}", HttpStatusCode.NotFound));
        Assert.Null(await client.GetAsync("movie/999999999", NoQuery, TimeSpan.FromMinutes(5)));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Failures_without_a_cached_copy_raise_TmdbUnavailable(HttpStatusCode code)
    {
        var (client, _, _) = Make(_ => TmdbStubs.Json("{}", code));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task Network_errors_raise_TmdbUnavailable()
    {
        var (client, _, _) = Make(_ => throw new HttpRequestException("connection refused"));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task When_tmdb_fails_a_stale_cached_copy_is_served_instead()
    {
        var fail = false;
        var (client, _, cache) = Make(_ => fail ? TmdbStubs.Json("{}", HttpStatusCode.ServiceUnavailable) : TmdbStubs.Json("""{ "title": "Cached" }"""));
        await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMilliseconds(-1)); // stored, but already expired
        fail = true;

        var result = await client.GetAsync("movie/1", NoQuery, TimeSpan.FromMinutes(5));
        Assert.Equal("Cached", result!.Value.GetProperty("title").GetString());
        Assert.Single(cache.Store);
    }
}
