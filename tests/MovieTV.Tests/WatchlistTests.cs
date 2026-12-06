using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

internal static class Api
{
    /// <summary>Registers (and thereby signs in) a new user on a fresh cookie jar.</summary>
    public static async Task<HttpClient> UserAsync(AppFactory f, string username)
    {
        var c = f.NewClient();
        var res = await c.PostFormAsync("/Account/Register", "/Account/Register", HttpHelpers.RegisterFields(username));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return c;
    }

    /// <summary>JSON request with the antiforgery header, exactly as site.js sends it.</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient c, HttpMethod method, string url, object? body = null)
    {
        var token = await c.GetTokenAsync("/");
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add("RequestVerificationToken", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return await c.SendAsync(req);
    }

    public static Task<HttpResponseMessage> Add(HttpClient c, string type, int id) => SendAsync(c, HttpMethod.Post, "/api/watchlist/items", new { tmdbId = id, mediaType = type });
    public static Task<HttpResponseMessage> SetStatus(HttpClient c, int itemId, string status) => SendAsync(c, HttpMethod.Put, $"/api/watchlist/items/{itemId}", new { status });
    public static Task<HttpResponseMessage> Remove(HttpClient c, int itemId) => SendAsync(c, HttpMethod.Delete, $"/api/watchlist/items/{itemId}");
    public static async Task<JsonElement> List(HttpClient c, string query = "") => await c.GetFromJsonAsync<JsonElement>("/api/watchlist" + query);
}

public class WatchlistTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public WatchlistTests(AppFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    // ------------------------------------------------------------------ authentication
    [Fact]
    public async Task Anonymous_visitors_cannot_use_the_api_and_are_redirected_from_the_page()
    {
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/watchlist")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/watchlist/keys")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api.Add(c, "movie", 27205)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api.SetStatus(c, 1, "watching")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api.Remove(c, 1)).StatusCode);

        var page = await c.GetAsync("/Watchlist");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/Account/Login", page.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Requests_without_the_antiforgery_header_are_rejected()
    {
        var c = await Api.UserAsync(_f, "csrfuser");
        var res = await c.PostAsJsonAsync("/api/watchlist/items", new { tmdbId = 27205, mediaType = "movie" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, (await Api.List(c)).GetProperty("items").GetArrayLength());
    }

    // ------------------------------------------------------------------ add
    [Fact]
    public async Task Adding_a_title_saves_it_with_planned_status_and_catalog_data()
    {
        var c = await Api.UserAsync(_f, "adder");
        var res = await Api.Add(c, "movie", 27205);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var item = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Inception", item.GetProperty("title").GetString());   // title comes from the catalog, not from the client
        Assert.Equal("movie", item.GetProperty("mediaType").GetString());
        Assert.Equal(27205, item.GetProperty("tmdbId").GetInt32());
        Assert.Equal(2010, item.GetProperty("year").GetInt32());
        Assert.Equal("planned", item.GetProperty("status").GetString());
        Assert.Equal("Plan to watch", item.GetProperty("statusLabel").GetString());
        Assert.Equal("/title/movie/27205", item.GetProperty("url").GetString());

        var list = await Api.List(c);
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
        Assert.Equal(1, list.GetProperty("counts").GetProperty("planned").GetInt32());
        Assert.Equal(1, list.GetProperty("counts").GetProperty("all").GetInt32());
    }

    [Fact]
    public async Task Adding_the_same_title_twice_is_a_conflict_and_creates_no_second_row()
    {
        var c = await Api.UserAsync(_f, "dupeadder");
        var first = await (await Api.Add(c, "tv", 1396)).Content.ReadFromJsonAsync<JsonElement>();
        var again = await Api.Add(c, "tv", 1396);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var body = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("already on your watchlist", body.GetProperty("error").GetString());
        Assert.Equal(first.GetProperty("id").GetInt32(), body.GetProperty("item").GetProperty("id").GetInt32());
        Assert.Equal(1, (await Api.List(c)).GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("film", 27205)]      // unknown media type
    [InlineData(null, 27205)]        // missing media type
    [InlineData("movie", 0)]
    [InlineData("movie", -5)]
    public async Task Invalid_input_is_a_400(string? type, int id)
    {
        var c = await Api.UserAsync(_f, "badinput" + Math.Abs(id) + (type ?? "none"));
        var res = await Api.Add(c, type!, id);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.False(string.IsNullOrEmpty((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task A_title_that_does_not_exist_cannot_be_saved()
    {
        var c = await Api.UserAsync(_f, "ghostadder");
        Assert.Equal(HttpStatusCode.NotFound, (await Api.Add(c, "movie", 999999)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Api.Add(c, "tv", 27205)).StatusCode);   // 27205 is a movie, not a TV show
        Assert.Equal(0, (await Api.List(c)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_missing_request_body_is_a_400()
    {
        var c = await Api.UserAsync(_f, "nobody");
        var res = await Api.SendAsync(c, HttpMethod.Post, "/api/watchlist/items");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    // ------------------------------------------------------------------ status
    [Fact]
    public async Task Status_can_be_updated_through_all_three_values_and_counts_follow()
    {
        var c = await Api.UserAsync(_f, "statususer");
        var id = (await (await Api.Add(c, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        foreach (var (slug, label) in new[] { ("watching", "Watching"), ("watched", "Completed"), ("planned", "Plan to watch") })
        {
            var res = await Api.SetStatus(c, id, slug);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(slug, body.GetProperty("status").GetString());
            Assert.Equal(label, body.GetProperty("statusLabel").GetString());
        }

        await Api.SetStatus(c, id, "watched");
        var list = await Api.List(c);
        Assert.Equal(1, list.GetProperty("counts").GetProperty("watched").GetInt32());
        Assert.Equal(0, list.GetProperty("counts").GetProperty("planned").GetInt32());
        Assert.Equal(1, (await Api.List(c, "?status=watched")).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await Api.List(c, "?status=planned")).GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("finished")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_invalid_status_is_rejected_and_the_item_is_unchanged(string? status)
    {
        var c = await Api.UserAsync(_f, "badstatus" + (status ?? "null") + status?.Length);
        var id = (await (await Api.Add(c, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await Api.SetStatus(c, id, status!)).StatusCode);
        Assert.Equal("planned", (await Api.List(c)).GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Listing_with_an_invalid_status_filter_is_a_400()
    {
        var c = await Api.UserAsync(_f, "badfilter");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/watchlist?status=nope")).StatusCode);
    }

    [Fact]
    public async Task Updating_an_unknown_item_is_a_404()
    {
        var c = await Api.UserAsync(_f, "unknownitem");
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SetStatus(c, 987654, "watching")).StatusCode);
    }

    // ------------------------------------------------------------------ remove
    [Fact]
    public async Task Removing_an_item_deletes_it_and_a_second_delete_is_a_404()
    {
        var c = await Api.UserAsync(_f, "remover");
        var id = (await (await Api.Add(c, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Api.Add(c, "tv", 1396);

        Assert.Equal(HttpStatusCode.NoContent, (await Api.Remove(c, id)).StatusCode);
        var list = await Api.List(c);
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
        Assert.Equal("Breaking Bad", list.GetProperty("items")[0].GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Api.Remove(c, id)).StatusCode);
    }

    [Fact]
    public async Task A_removed_title_can_be_added_again()
    {
        var c = await Api.UserAsync(_f, "readder");
        var id = (await (await Api.Add(c, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Api.Remove(c, id);
        Assert.Equal(HttpStatusCode.Created, (await Api.Add(c, "movie", 27205)).StatusCode);
    }

    [Fact]
    public async Task Keys_endpoint_lists_type_id_and_status_for_button_state()
    {
        var c = await Api.UserAsync(_f, "keysuser");
        var id = (await (await Api.Add(c, "tv", 1396)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Api.SetStatus(c, id, "watching");
        var keys = await c.GetFromJsonAsync<JsonElement>("/api/watchlist/keys");
        var k = Assert.Single(keys.EnumerateArray());
        Assert.Equal(1396, k.GetProperty("tmdbId").GetInt32());
        Assert.Equal("tv", k.GetProperty("mediaType").GetString());
        Assert.Equal("watching", k.GetProperty("status").GetString());
    }

    // ------------------------------------------------------------------ ownership (authorization)
    [Fact]
    public async Task A_user_cannot_see_modify_or_delete_another_users_items()
    {
        var alice = await Api.UserAsync(_f, "alice_wl");
        var bob = await Api.UserAsync(_f, "bob_wl");
        var aliceItem = (await (await Api.Add(alice, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // Bob's own view and key list do not contain Alice's item
        Assert.Equal(0, (await Api.List(bob)).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await bob.GetFromJsonAsync<JsonElement>("/api/watchlist/keys")).GetArrayLength());

        // ...and he gets the same 404 as for an id that does not exist, so ownership is not revealed
        var put = await Api.SetStatus(bob, aliceItem, "watched");
        var del = await Api.Remove(bob, aliceItem);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, del.StatusCode);

        // Alice's item is untouched
        var list = await Api.List(alice);
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
        Assert.Equal("planned", list.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Two_users_can_save_the_same_title_independently()
    {
        var a = await Api.UserAsync(_f, "twin_a");
        var b = await Api.UserAsync(_f, "twin_b");
        var ia = (await (await Api.Add(a, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var rb = await Api.Add(b, "movie", 27205);
        Assert.Equal(HttpStatusCode.Created, rb.StatusCode);   // not a duplicate: duplicates are per user
        var ib = (await rb.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.NotEqual(ia, ib);

        await Api.SetStatus(a, ia, "watched");
        Assert.Equal("planned", (await Api.List(b)).GetProperty("items")[0].GetProperty("status").GetString());
        await Api.Remove(a, ia);
        Assert.Equal(1, (await Api.List(b)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_user_id_in_the_request_is_ignored_only_the_cookie_identity_counts()
    {
        var alice = await Api.UserAsync(_f, "spoof_a");
        var bob = await Api.UserAsync(_f, "spoof_b");
        string bobId;
        using (var scope = _f.Services.CreateScope())
            bobId = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("spoof_b"))!.Id;

        // Alice tries to smuggle Bob's id in the body and the query string
        var res = await Api.SendAsync(alice, HttpMethod.Post, "/api/watchlist/items?userId=" + bobId, new { tmdbId = 27205, mediaType = "movie", userId = bobId });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(0, (await Api.List(bob)).GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await Api.List(alice)).GetProperty("items").GetArrayLength());
    }

    // ------------------------------------------------------------------ persistence
    [Fact]
    public async Task Changes_are_stored_in_sqlite_and_visible_to_a_brand_new_database_context()
    {
        var c = await Api.UserAsync(_f, "persister");
        var id = (await (await Api.Add(c, "movie", 27205)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await Api.Add(c, "tv", 1396);
        await Api.SetStatus(c, id, "watching");

        await using (var db = NewDb())   // a new context = what a restarted application would see
        {
            var rows = await db.WatchlistItems.Include(i => i.Watchlist).ThenInclude(w => w.User)
                .Where(i => i.Watchlist.User.UserName == "persister").OrderBy(i => i.Id).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(MediaType.Movie, rows[0].MediaType);
            Assert.Equal(27205, rows[0].TmdbId);
            Assert.Equal(WatchStatus.Watching, rows[0].Status);
            Assert.Equal("Inception", rows[0].Title);
            Assert.Equal(MediaType.Tv, rows[1].MediaType);
        }

        await Api.Remove(c, id);
        await using (var db = NewDb())
        {
            var rows = await db.WatchlistItems.Where(i => i.Watchlist.User.UserName == "persister").ToListAsync();
            var only = Assert.Single(rows);
            Assert.Equal(1396, only.TmdbId);
        }
    }

    [Fact]
    public async Task The_watchlist_survives_logging_out_and_back_in()
    {
        var c = await Api.UserAsync(_f, "relogger");
        await Api.Add(c, "movie", 27205);
        await c.PostFormAsync("/Account/Logout", "/", new());

        var again = _f.NewClient();
        var login = await again.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "relogger", ["Password"] = "Passw0rdOK" });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(1, (await Api.List(again)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Deleting_a_user_removes_their_watchlist_rows()
    {
        var c = await Api.UserAsync(_f, "leaver");
        await Api.Add(c, "movie", 27205);
        await using var db = NewDb();
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
        var user = await db.Users.SingleAsync(u => u.UserName == "leaver");
        db.Users.Remove(user);
        await db.SaveChangesAsync();
        Assert.False(await db.WatchlistItems.AnyAsync(i => i.Watchlist.UserId == user.Id));
    }

    // ------------------------------------------------------------------ pages
    [Fact]
    public async Task Watchlist_page_renders_the_project2_layout_for_a_signed_in_user()
    {
        var c = await Api.UserAsync(_f, "pageuser");
        var html = await c.GetStringAsync("/Watchlist");
        foreach (var part in new[] { "My watchlist", "id=\"wl-grid\"", "id=\"wl-filter\"", "id=\"wl-sort\"", "id=\"wl-empty\"", "id=\"wl-error\"", "watchlist-page.js", "data-auth=\"1\"" })
            Assert.Contains(part, html);
    }

    [Fact]
    public async Task Title_page_has_the_watchlist_button_and_status_picker()
    {
        var c = await Api.UserAsync(_f, "titlepageuser");
        var html = await c.GetStringAsync("/title/movie/27205");
        Assert.Contains("data-wl data-type=\"movie\" data-id=\"27205\"", html);
        Assert.Contains("data-wl-status", html);
        Assert.Contains("watchlist.js", html);
        var visitor = await _f.NewClient().GetStringAsync("/title/movie/27205");
        Assert.Contains("data-auth=\"0\"", visitor);   // visitors see the button too; clicking it asks them to log in
        Assert.Contains("data-wl ", visitor);
    }

    [Fact]
    public async Task Card_template_and_login_prompt_are_wired_in_the_scripts()
    {
        var c = _f.NewClient();
        var catalog = await c.GetStringAsync("/js/catalog.js");
        Assert.Contains("data-wl data-type", catalog);
        Assert.Contains("requireLogin", await c.GetStringAsync("/js/site.js"));
    }
}

public class WatchlistTypeTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public WatchlistTypeTests(TmdbConfiguredFactory f) => _f = f;

    [Fact]
    public async Task Same_tmdb_id_as_movie_and_as_tv_are_two_separate_entries()
    {
        var c = await Api.UserAsync(_f, "bothtypes");
        var movie = await Api.Add(c, "movie", 603);
        var tv = await Api.Add(c, "tv", 603);
        Assert.Equal(HttpStatusCode.Created, movie.StatusCode);
        Assert.Equal(HttpStatusCode.Created, tv.StatusCode);   // not treated as a duplicate of the movie
        Assert.Equal(HttpStatusCode.Conflict, (await Api.Add(c, "movie", 603)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Api.Add(c, "tv", 603)).StatusCode);

        var items = (await Api.List(c)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.GetProperty("mediaType").GetString() == "movie" && i.GetProperty("title").GetString() == "The Matrix");
        Assert.Contains(items, i => i.GetProperty("mediaType").GetString() == "tv" && i.GetProperty("title").GetString() == "Matrix: The Series");

        // removing the movie leaves the TV entry alone
        var movieId = items.Single(i => i.GetProperty("mediaType").GetString() == "movie").GetProperty("id").GetInt32();
        await Api.Remove(c, movieId);
        var left = (await Api.List(c)).GetProperty("items");
        Assert.Equal("tv", Assert.Single(left.EnumerateArray()).GetProperty("mediaType").GetString());
    }

    [Fact]
    public async Task Poster_urls_for_saved_titles_point_at_the_tmdb_image_cdn()
    {
        var c = await Api.UserAsync(_f, "posteruser");
        var item = await (await Api.Add(c, "movie", 603)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://image.tmdb.org/t/p/w342/matrix.jpg", item.GetProperty("posterUrl").GetString());
    }
}

public class WatchlistOutageTests : IClassFixture<TmdbOutageFactory>
{
    private readonly TmdbOutageFactory _f;
    public WatchlistOutageTests(TmdbOutageFactory f) => _f = f;

    [Fact]
    public async Task While_tmdb_is_down_adding_fails_cleanly_but_existing_items_stay_fully_usable()
    {
        var c = await Api.UserAsync(_f, "outageuser");

        // adding needs the catalog, so it reports a temporary problem and stores nothing
        var add = await Api.Add(c, "movie", 603);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, add.StatusCode);
        Assert.Contains("temporarily unavailable", (await add.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(0, (await Api.List(c)).GetProperty("items").GetArrayLength());

        // an item saved earlier (stored title and year) is listed, re-statused and removed without calling TMDB
        int itemId;
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == "outageuser");
            var list = await db.Watchlists.FirstAsync(w => w.UserId == user.Id);
            var item = new WatchlistItem { WatchlistId = list.Id, TmdbId = 603, MediaType = MediaType.Movie, Title = "The Matrix", Year = 1999 };
            db.WatchlistItems.Add(item);
            await db.SaveChangesAsync();
            itemId = item.Id;
        }
        var listed = await Api.List(c);
        Assert.Equal("The Matrix", listed.GetProperty("items")[0].GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Api.SetStatus(c, itemId, "watched")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Api.Remove(c, itemId)).StatusCode);
    }
}
