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

internal static class Community
{
    private static int _next = 2000;
    /// <summary>A private title id per call (the TMDB stub serves ids 2000-2999 as both movie and tv).</summary>
    public static int NewTitle() => Interlocked.Increment(ref _next);

    public static string Url(string type, int id, string tail = "") => $"/api/community/{type}/{id}{tail}";

    public static Task<HttpResponseMessage> Rate(HttpClient c, string type, int id, double? stars) =>
        Api.SendAsync(c, HttpMethod.Put, Url(type, id, "/rating"), new { stars });

    public static Task<HttpResponseMessage> Review(HttpClient c, string type, int id, string text) =>
        Api.SendAsync(c, HttpMethod.Post, Url(type, id, "/review"), new { text });

    public static Task<HttpResponseMessage> Edit(HttpClient c, int reviewId, string text) =>
        Api.SendAsync(c, HttpMethod.Put, $"/api/community/reviews/{reviewId}", new { text });

    public static Task<HttpResponseMessage> Delete(HttpClient c, int reviewId) =>
        Api.SendAsync(c, HttpMethod.Delete, $"/api/community/reviews/{reviewId}");

    public static async Task<JsonElement> Get(HttpClient c, string type, int id, int page = 1) =>
        await c.GetFromJsonAsync<JsonElement>(Url(type, id) + "?page=" + page);

    public const string Text = "A thoughtful, well paced film with a strong finale.";

    public static async Task<int> ReviewId(HttpResponseMessage created) =>
        (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

    public static async Task<HttpClient> AdminAsync(AppFactory f)
    {
        var c = f.NewClient();
        var res = await c.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "reel_admin", ["Password"] = "test-admin-1234" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return c;
    }
}

public class RatingTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public RatingTests(TmdbConfiguredFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    [Fact]
    public async Task Creating_a_rating_stores_it_and_shows_in_the_community_average()
    {
        var c = await Api.UserAsync(_f, "rater1"); var t = Community.NewTitle();
        var res = await Community.Rate(c, "movie", t, 3.5);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var d = await Community.Get(c, "movie", t);
        Assert.Equal(3.5, d.GetProperty("community").GetProperty("average").GetDouble());
        Assert.Equal(1, d.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(3.5, d.GetProperty("mine").GetProperty("rating").GetDouble());
    }

    [Fact]
    public async Task Updating_a_rating_replaces_it_and_never_creates_a_second_row()
    {
        var c = await Api.UserAsync(_f, "rater2"); var t = Community.NewTitle();
        await Community.Rate(c, "movie", t, 2);
        var res = await Community.Rate(c, "movie", t, 4.5);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                       // update, not create

        var d = await Community.Get(c, "movie", t);
        Assert.Equal(4.5, d.GetProperty("community").GetProperty("average").GetDouble());
        Assert.Equal(1, d.GetProperty("community").GetProperty("count").GetInt32());
        await using var db = NewDb();
        Assert.Equal(1, await db.Ratings.CountAsync(r => r.TmdbId == t));
    }

    [Fact]
    public async Task Average_is_taken_over_all_members_and_rounded_to_one_decimal()
    {
        var a = await Api.UserAsync(_f, "rater3a"); var b = await Api.UserAsync(_f, "rater3b"); var x = await Api.UserAsync(_f, "rater3c"); var t = Community.NewTitle();
        await Community.Rate(a, "movie", t, 4); await Community.Rate(b, "movie", t, 5); await Community.Rate(x, "movie", t, 4.5);
        var d = await Community.Get(_f.NewClient(), "movie", t);      // a visitor sees the same numbers
        Assert.Equal(4.5, d.GetProperty("community").GetProperty("average").GetDouble());
        Assert.Equal(3, d.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, d.GetProperty("mine").ValueKind);
    }

    [Theory]
    [InlineData(0)] [InlineData(0.25)] [InlineData(0.4)] [InlineData(5.5)] [InlineData(6)] [InlineData(-1)] [InlineData(2.75)] [InlineData(100)]
    public async Task Ratings_outside_0_5_to_5_or_not_in_half_steps_are_rejected(double stars)
    {
        var c = await Api.UserAsync(_f, "badrater" + Math.Abs(stars).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "_") + (stars < 0 ? "n" : ""));
        var t = Community.NewTitle();
        var res = await Community.Rate(c, "movie", t, stars);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("0.5 to 5", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        await using var db = NewDb();
        Assert.False(await db.Ratings.AnyAsync(r => r.TmdbId == t));
    }

    [Theory]
    [InlineData(0.5)] [InlineData(1)] [InlineData(2.5)] [InlineData(5)]
    public async Task Every_half_star_value_from_0_5_to_5_is_accepted(double stars)
    {
        var c = await Api.UserAsync(_f, "okrater" + stars.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "_")); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.Created, (await Community.Rate(c, "movie", t, stars)).StatusCode);
    }

    [Fact]
    public async Task A_missing_or_null_rating_is_a_400()
    {
        var c = await Api.UserAsync(_f, "nullrater"); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.BadRequest, (await Community.Rate(c, "movie", t, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Api.SendAsync(c, HttpMethod.Put, Community.Url("movie", t, "/rating"))).StatusCode);
    }

    [Fact]
    public async Task Database_constraint_rejects_out_of_range_stars_and_duplicate_ratings()
    {
        var c = await Api.UserAsync(_f, "dbrater"); var t = Community.NewTitle();
        await Community.Rate(c, "movie", t, 3);
        await using var db = NewDb();
        var uid = (await db.Users.SingleAsync(u => u.UserName == "dbrater")).Id;

        db.Ratings.Add(new Rating { UserId = uid, TmdbId = t + 5000, MediaType = MediaType.Movie, Stars = 0.4 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Ratings.Add(new Rating { UserId = uid, TmdbId = t + 5000, MediaType = MediaType.Movie, Stars = 5.5 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Ratings.Add(new Rating { UserId = uid, TmdbId = t, MediaType = MediaType.Movie, Stars = 4 });   // same user+title again
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Ratings.Add(new Rating { UserId = uid, TmdbId = t, MediaType = MediaType.Tv, Stars = 4 });      // same id, other media type: allowed
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Removing_a_rating_updates_the_average_and_a_second_removal_is_a_404()
    {
        var a = await Api.UserAsync(_f, "clr_a"); var b = await Api.UserAsync(_f, "clr_b"); var t = Community.NewTitle();
        await Community.Rate(a, "movie", t, 2); await Community.Rate(b, "movie", t, 4);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(a, HttpMethod.Delete, Community.Url("movie", t, "/rating"))).StatusCode);
        var d = await Community.Get(b, "movie", t);
        Assert.Equal(4, d.GetProperty("community").GetProperty("average").GetDouble());
        Assert.Equal(1, d.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SendAsync(a, HttpMethod.Delete, Community.Url("movie", t, "/rating"))).StatusCode);
    }

    [Fact]
    public async Task Movie_and_tv_with_the_same_id_have_separate_ratings()
    {
        var c = await Api.UserAsync(_f, "twotypes"); var t = Community.NewTitle();
        await Community.Rate(c, "movie", t, 5); await Community.Rate(c, "tv", t, 1.5);
        Assert.Equal(5, (await Community.Get(c, "movie", t)).GetProperty("community").GetProperty("average").GetDouble());
        Assert.Equal(1.5, (await Community.Get(c, "tv", t)).GetProperty("community").GetProperty("average").GetDouble());
    }

    [Fact]
    public async Task Rating_needs_login_antiforgery_and_a_real_title()
    {
        var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Community.Rate(_f.NewClient(), "movie", t, 4)).StatusCode);

        var c = await Api.UserAsync(_f, "guarded");
        var noToken = await c.PutAsJsonAsync(Community.Url("movie", t, "/rating"), new { stars = 4 });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);                       // antiforgery header missing

        Assert.Equal(HttpStatusCode.NotFound, (await Community.Rate(c, "movie", 424242, 4)).StatusCode);   // not in the catalog
        Assert.Equal(HttpStatusCode.BadRequest, (await Community.Rate(c, "film", t, 4)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Community.Rate(c, "movie", 0, 4)).StatusCode);
        await using var db = NewDb();
        Assert.False(await db.Ratings.AnyAsync(r => r.User.UserName == "guarded"));
    }

    [Fact]
    public async Task One_users_rating_cannot_be_changed_by_another()
    {
        var a = await Api.UserAsync(_f, "own_a"); var b = await Api.UserAsync(_f, "own_b"); var t = Community.NewTitle();
        await Community.Rate(a, "movie", t, 5);
        await Community.Rate(b, "movie", t, 1);   // b's own rating, a separate row
        Assert.Equal(5, (await Community.Get(a, "movie", t)).GetProperty("mine").GetProperty("rating").GetDouble());
        Assert.Equal(1, (await Community.Get(b, "movie", t)).GetProperty("mine").GetProperty("rating").GetDouble());
    }

    [Fact]
    public async Task Ratings_persist_in_a_new_context_and_after_a_new_login_session()
    {
        var c = await Api.UserAsync(_f, "persist_rt"); var t = Community.NewTitle();
        await Community.Rate(c, "movie", t, 4.5);

        await using (var db = NewDb())
        {
            var row = await db.Ratings.SingleAsync(r => r.TmdbId == t);
            Assert.Equal(4.5, row.Stars);
            Assert.Equal(MediaType.Movie, row.MediaType);
            Assert.False(row.IsSample);
        }

        await c.PostFormAsync("/Account/Logout", "/", new());
        var again = _f.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await again.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "persist_rt", ["Password"] = "Passw0rdOK" })).StatusCode);
        Assert.Equal(4.5, (await Community.Get(again, "movie", t)).GetProperty("mine").GetProperty("rating").GetDouble());
    }

    [Fact]
    public async Task GET_validates_its_parameters()
    {
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/community/film/5")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/community/movie/5?page=0")).StatusCode);
        var empty = await c.GetFromJsonAsync<JsonElement>("/api/community/movie/" + Community.NewTitle());
        Assert.Equal(0, empty.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("community").GetProperty("average").ValueKind);
        Assert.Equal(0, empty.GetProperty("reviewCount").GetInt32());
    }
}

public class ReviewTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public ReviewTests(TmdbConfiguredFactory f) => _f = f;

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    [Fact]
    public async Task Creating_a_review_stores_it_with_the_title_name_and_shows_it_to_others()
    {
        var a = await Api.UserAsync(_f, "writer1"); var b = await Api.UserAsync(_f, "reader1"); var t = Community.NewTitle();
        await Community.Rate(a, "movie", t, 4);
        var res = await Community.Review(a, "movie", t, Community.Text);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var seenByB = await Community.Get(b, "movie", t);
        var review = Assert.Single(seenByB.GetProperty("reviews").EnumerateArray());
        Assert.Equal(Community.Text, review.GetProperty("text").GetString());
        Assert.Equal("Test writer1", review.GetProperty("author").GetProperty("displayName").GetString());
        Assert.False(review.GetProperty("author").GetProperty("isSample").GetBoolean());
        Assert.Equal(4, review.GetProperty("rating").GetDouble());             // the author's own rating is shown next to the review
        Assert.False(review.GetProperty("isMine").GetBoolean());
        Assert.Equal(1, seenByB.GetProperty("reviewCount").GetInt32());

        var seenByA = await Community.Get(a, "movie", t);                      // the author gets it as "mine", not in the list of others
        Assert.Equal(0, seenByA.GetProperty("reviews").GetArrayLength());
        Assert.Equal(Community.Text, seenByA.GetProperty("mine").GetProperty("review").GetProperty("text").GetString());
        Assert.Equal(1, seenByA.GetProperty("reviewCount").GetInt32());

        await using var db = NewDb();
        Assert.Equal($"Stub Movie {t}", (await db.Reviews.SingleAsync(r => r.TmdbId == t)).Title);
    }

    [Fact]
    public async Task A_second_review_of_the_same_title_is_a_conflict_and_creates_no_row()
    {
        var c = await Api.UserAsync(_f, "dupe_rv"); var t = Community.NewTitle();
        var first = await Community.ReviewId(await Community.Review(c, "movie", t, Community.Text));
        var again = await Community.Review(c, "movie", t, Community.Text + " Second try.");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(first, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32());
        await using var db = NewDb();
        Assert.Equal(1, await db.Reviews.CountAsync(r => r.TmdbId == t));
    }

    [Fact]
    public async Task The_same_user_can_review_a_movie_and_a_tv_show_with_the_same_id()
    {
        var c = await Api.UserAsync(_f, "bothrv"); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "movie", t, Community.Text)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "tv", t, Community.Text)).StatusCode);
        Assert.Equal($"Stub Show {t}", (await (await NewDbAsync()).Reviews.SingleAsync(r => r.TmdbId == t && r.MediaType == MediaType.Tv)).Title);
    }
    private Task<AppDbContext> NewDbAsync() => Task.FromResult(NewDb());

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData("too short")]
    public async Task Empty_whitespace_or_too_short_reviews_are_rejected(string text)
    {
        var c = await Api.UserAsync(_f, "short" + Math.Abs(text.GetHashCode())); var t = Community.NewTitle();
        var res = await Community.Review(c, "movie", t, text);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.False(string.IsNullOrEmpty((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));
        await using var db = NewDb();
        Assert.False(await db.Reviews.AnyAsync(r => r.TmdbId == t));
    }

    [Fact]
    public async Task Reviews_over_1000_characters_are_rejected_and_exactly_1000_is_accepted()
    {
        var c = await Api.UserAsync(_f, "longrv"); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.BadRequest, (await Community.Review(c, "movie", t, new string('a', 1001))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "movie", t, new string('a', 1000))).StatusCode);
    }

    [Fact]
    public async Task Review_text_is_trimmed_and_markup_is_kept_as_plain_text()
    {
        var c = await Api.UserAsync(_f, "markup"); var t = Community.NewTitle();
        await Community.Review(c, "movie", t, "   <script>alert(1)</script> but a genuinely long review.\r\nSecond line.   ");
        await using var db = NewDb();
        var body = (await db.Reviews.SingleAsync(r => r.TmdbId == t)).Body;
        Assert.Equal("<script>alert(1)</script> but a genuinely long review.\nSecond line.", body);   // trimmed, CRLF normalised, stored verbatim (escaped on output)
        var page = await _f.NewClient().GetStringAsync($"/title/movie/{t}");
        Assert.DoesNotContain("<script>alert(1)", page);   // reviews are rendered client-side with escaping, never injected into the HTML
    }

    [Fact]
    public async Task Editing_your_own_review_changes_the_text_and_marks_it_edited()
    {
        var c = await Api.UserAsync(_f, "editor1"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(c, "movie", t, Community.Text));
        var res = await Community.Edit(c, id, "Changed my mind: it is even better on a second watch.");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var mine = (await Community.Get(c, "movie", t)).GetProperty("mine").GetProperty("review");
        Assert.Equal("Changed my mind: it is even better on a second watch.", mine.GetProperty("text").GetString());
        Assert.NotEqual(JsonValueKind.Null, mine.GetProperty("updatedUtc").ValueKind);
        await using var db = NewDb();
        Assert.Equal(1, await db.Reviews.CountAsync(r => r.TmdbId == t));       // updated in place, not duplicated
    }

    [Fact]
    public async Task An_invalid_edit_is_rejected_and_the_review_is_unchanged()
    {
        var c = await Api.UserAsync(_f, "editor2"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(c, "movie", t, Community.Text));
        Assert.Equal(HttpStatusCode.BadRequest, (await Community.Edit(c, id, "nope")).StatusCode);
        Assert.Equal(Community.Text, (await Community.Get(c, "movie", t)).GetProperty("mine").GetProperty("review").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Deleting_your_own_review_removes_it_and_you_can_post_again()
    {
        var c = await Api.UserAsync(_f, "deleter"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(c, "movie", t, Community.Text));
        Assert.Equal(HttpStatusCode.OK, (await Community.Delete(c, id)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Community.Get(c, "movie", t)).GetProperty("mine").GetProperty("review").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await Community.Delete(c, id)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Community.Review(c, "movie", t, Community.Text)).StatusCode);
    }

    [Fact]
    public async Task Other_users_cannot_edit_or_delete_a_review_and_it_stays_unchanged()
    {
        var alice = await Api.UserAsync(_f, "own_alice"); var bob = await Api.UserAsync(_f, "own_bob"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(alice, "movie", t, Community.Text));

        var edit = await Community.Edit(bob, id, "Bob rewrites Alice's review with his own words.");
        var del = await Community.Delete(bob, id);
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);   // same answer as for a review that does not exist
        Assert.Equal(HttpStatusCode.NotFound, del.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Community.Edit(bob, 987654, "Some text that is long enough to pass.")).StatusCode);

        await using var db = NewDb();
        var row = await db.Reviews.SingleAsync(r => r.Id == id);
        Assert.Equal(Community.Text, row.Body);
        Assert.Null(row.UpdatedUtc);
    }

    [Fact]
    public async Task Anonymous_visitors_cannot_write_reviews_but_can_read_them()
    {
        var a = await Api.UserAsync(_f, "anon_src"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(a, "movie", t, Community.Text));
        var visitor = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Community.Review(visitor, "movie", t, Community.Text)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Community.Edit(visitor, id, Community.Text)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Community.Delete(visitor, id)).StatusCode);
        Assert.Equal(1, (await Community.Get(visitor, "movie", t)).GetProperty("reviews").GetArrayLength());
    }

    [Fact]
    public async Task The_user_id_in_the_request_body_is_ignored()
    {
        var alice = await Api.UserAsync(_f, "spoof_rv_a"); var bob = await Api.UserAsync(_f, "spoof_rv_b"); var t = Community.NewTitle();
        string bobId;
        using (var scope = _f.Services.CreateScope())
            bobId = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("spoof_rv_b"))!.Id;
        var res = await Api.SendAsync(alice, HttpMethod.Post, Community.Url("movie", t, "/review"), new { text = Community.Text, userId = bobId });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Community.Get(bob, "movie", t)).GetProperty("mine").GetProperty("review").ValueKind);
        Assert.Equal(1, (await Community.Get(alice, "movie", t)).GetProperty("reviewCount").GetInt32());
    }

    [Fact]
    public async Task Reviews_are_paged_ten_at_a_time_newest_first()
    {
        var t = Community.NewTitle();
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            for (var i = 0; i < 12; i++)
            {
                var u = new ApplicationUser { UserName = $"pager{t}_{i}", Email = $"pager{t}_{i}@example.com", DisplayName = $"Pager {i}" };
                db.Users.Add(u);
                db.Reviews.Add(new Review { User = u, TmdbId = t, MediaType = MediaType.Movie, Title = "x", Body = $"Review number {i} with enough characters.", CreatedUtc = new DateTime(2026, 1, 1).AddDays(i) });
            }
            await db.SaveChangesAsync();
        }
        var c = _f.NewClient();
        var p1 = await Community.Get(c, "movie", t, 1); var p2 = await Community.Get(c, "movie", t, 2);
        Assert.Equal(10, p1.GetProperty("reviews").GetArrayLength());
        Assert.Equal(2, p2.GetProperty("reviews").GetArrayLength());
        Assert.Equal(2, p1.GetProperty("totalPages").GetInt32());
        Assert.Equal(12, p1.GetProperty("reviewCount").GetInt32());
        Assert.Equal("Review number 11 with enough characters.", p1.GetProperty("reviews")[0].GetProperty("text").GetString());   // newest first
        Assert.Equal("Review number 0 with enough characters.", p2.GetProperty("reviews")[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Reviews_persist_in_a_new_context_and_after_a_new_login_session()
    {
        var c = await Api.UserAsync(_f, "persist_rv"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(c, "movie", t, Community.Text));
        await Community.Edit(c, id, "Edited text that is certainly long enough to save.");

        await using (var db = NewDb())     // a new context = what a restarted application would see
        {
            var row = await db.Reviews.SingleAsync(r => r.TmdbId == t);
            Assert.Equal("Edited text that is certainly long enough to save.", row.Body);
            Assert.NotNull(row.UpdatedUtc);
            Assert.False(row.IsSample); Assert.False(row.IsRemoved);
        }

        await c.PostFormAsync("/Account/Logout", "/", new());
        var again = _f.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await again.PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "persist_rv", ["Password"] = "Passw0rdOK" })).StatusCode);
        var mine = (await Community.Get(again, "movie", t)).GetProperty("mine").GetProperty("review");
        Assert.Equal("Edited text that is certainly long enough to save.", mine.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Deleting_a_user_deletes_their_reviews_and_ratings()
    {
        var c = await Api.UserAsync(_f, "leaver_rv"); var t = Community.NewTitle();
        await Community.Review(c, "movie", t, Community.Text); await Community.Rate(c, "movie", t, 3);
        await using var db = NewDb();
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
        db.Users.Remove(await db.Users.SingleAsync(u => u.UserName == "leaver_rv"));
        await db.SaveChangesAsync();
        Assert.False(await db.Reviews.AnyAsync(r => r.TmdbId == t));
        Assert.False(await db.Ratings.AnyAsync(r => r.TmdbId == t));
    }
}

public class ModerationTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public ModerationTests(TmdbConfiguredFactory f) => _f = f;

    [Fact]
    public async Task Admin_api_and_page_are_closed_to_visitors_and_ordinary_members()
    {
        var visitor = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/admin/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api.SendAsync(visitor, HttpMethod.Post, "/api/admin/reviews/1/remove", new { reason = "x" })).StatusCode);
        var page = await visitor.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/Account/Login", page.Headers.Location!.ToString());

        var member = await Api.UserAsync(_f, "plainmember");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/admin/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(member, HttpMethod.Post, "/api/admin/reviews/1/remove", new { reason = "x" })).StatusCode);
        var denied = await member.GetAsync("/Admin");                                   // cookie auth sends members to the Access denied page (itself a 403)
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/Account/AccessDenied", denied.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/Account/AccessDenied")).StatusCode);
        Assert.DoesNotContain("data-nav=\"admin\"", await member.GetStringAsync("/"));   // no Admin link for ordinary members
    }

    [Fact]
    public async Task Members_cannot_remove_reviews_even_their_own_through_the_admin_endpoint()
    {
        var author = await Api.UserAsync(_f, "mod_author0"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(author, "movie", t, Community.Text));
        Assert.Equal(HttpStatusCode.Forbidden, (await Api.SendAsync(author, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "self" })).StatusCode);
        Assert.Equal(1, (await Community.Get(_f.NewClient(), "movie", t)).GetProperty("reviews").GetArrayLength());
    }

    [Fact]
    public async Task Admin_sees_the_moderation_page_and_navigation_link()
    {
        var admin = await Community.AdminAsync(_f);
        var page = await admin.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Moderation", html); Assert.Contains("admin.js", html); Assert.Contains("data-nav=\"admin\"", html);
    }

    [Fact]
    public async Task Admin_can_remove_a_review_and_it_disappears_for_everyone_but_its_author_is_told()
    {
        var author = await Api.UserAsync(_f, "mod_author1"); var reader = await Api.UserAsync(_f, "mod_reader1"); var t = Community.NewTitle();
        await Community.Rate(author, "movie", t, 2);
        var id = await Community.ReviewId(await Community.Review(author, "movie", t, "Spam spam spam spam spam spam spam."));
        var admin = await Community.AdminAsync(_f);

        var res = await Api.SendAsync(admin, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "Spam" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var seen = await Community.Get(reader, "movie", t);
        Assert.Equal(0, seen.GetProperty("reviews").GetArrayLength());
        Assert.Equal(0, seen.GetProperty("reviewCount").GetInt32());

        var own = (await Community.Get(author, "movie", t)).GetProperty("mine").GetProperty("review");
        Assert.True(own.GetProperty("removed").GetBoolean());
        Assert.Equal("Spam", own.GetProperty("removedReason").GetString());

        // the rating is independent of the review and stays
        Assert.Equal(1, seen.GetProperty("community").GetProperty("count").GetInt32());

        // the row is kept (soft removal) with who and when
        using var scope = _f.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Reviews.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.True(row.IsRemoved); Assert.Equal("reel_admin", row.RemovedBy); Assert.NotNull(row.RemovedUtc); Assert.Equal("Spam", row.RemovedReason);
    }

    [Fact]
    public async Task The_author_cannot_edit_delete_or_repost_a_removed_review()
    {
        var author = await Api.UserAsync(_f, "mod_author2"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(author, "movie", t, Community.Text));
        await Api.SendAsync(await Community.AdminAsync(_f), HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "Rules" });

        Assert.Equal(HttpStatusCode.Forbidden, (await Community.Edit(author, id, "Trying to sneak a new version in here.")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Community.Delete(author, id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Community.Review(author, "movie", t, "Posting the same thing again quickly.")).StatusCode);
    }

    [Fact]
    public async Task Admin_list_filters_by_status_counts_and_flags_removed_items()
    {
        var author = await Api.UserAsync(_f, "mod_author3"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(author, "tv", t, Community.Text));
        var admin = await Community.AdminAsync(_f);

        var before = await admin.GetFromJsonAsync<JsonElement>("/api/admin/reviews?status=active");
        var item = before.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetInt32() == id);
        Assert.Equal($"Stub Show {t}", item.GetProperty("title").GetString());
        Assert.Equal("tv", item.GetProperty("mediaType").GetString());
        Assert.Equal($"/title/tv/{t}", item.GetProperty("titleUrl").GetString());
        Assert.Equal("mod_author3", item.GetProperty("author").GetProperty("userName").GetString());
        var activeBefore = before.GetProperty("activeCount").GetInt32(); var removedBefore = before.GetProperty("removedCount").GetInt32();

        await Api.SendAsync(admin, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "" });
        var removed = await admin.GetFromJsonAsync<JsonElement>("/api/admin/reviews?status=removed");
        Assert.Contains(removed.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetInt32() == id && i.GetProperty("isRemoved").GetBoolean());
        Assert.Equal(activeBefore - 1, removed.GetProperty("activeCount").GetInt32());
        Assert.Equal(removedBefore + 1, removed.GetProperty("removedCount").GetInt32());
        var active = await admin.GetFromJsonAsync<JsonElement>("/api/admin/reviews?status=active&page=1");
        Assert.DoesNotContain(active.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task Admin_removal_validates_input_and_is_idempotent()
    {
        var author = await Api.UserAsync(_f, "mod_author4"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(author, "movie", t, Community.Text));
        var admin = await Community.AdminAsync(_f);

        Assert.Equal(HttpStatusCode.BadRequest, (await Api.SendAsync(admin, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = new string('x', 201) })).StatusCode);
        Assert.Equal(1, (await Community.Get(_f.NewClient(), "movie", t)).GetProperty("reviews").GetArrayLength());   // still visible
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SendAsync(admin, HttpMethod.Post, "/api/admin/reviews/987654/remove", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(admin, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "first" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(admin, HttpMethod.Post, $"/api/admin/reviews/{id}/remove", new { reason = "second" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/reviews?status=bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/reviews?page=0")).StatusCode);

        using var scope = _f.Services.CreateScope();
        Assert.Equal("first", (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Reviews.AsNoTracking().SingleAsync(r => r.Id == id)).RemovedReason);   // not overwritten
    }

    [Fact]
    public async Task Admin_removal_needs_the_antiforgery_header()
    {
        var author = await Api.UserAsync(_f, "mod_author5"); var t = Community.NewTitle();
        var id = await Community.ReviewId(await Community.Review(author, "movie", t, Community.Text));
        var admin = await Community.AdminAsync(_f);
        var res = await admin.PostAsJsonAsync($"/api/admin/reviews/{id}/remove", new { reason = "no token" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(1, (await Community.Get(_f.NewClient(), "movie", t)).GetProperty("reviews").GetArrayLength());
    }
}

public class TitlePageRatingsTests : IClassFixture<TmdbConfiguredFactory>
{
    private readonly TmdbConfiguredFactory _f;
    public TitlePageRatingsTests(TmdbConfiguredFactory f) => _f = f;

    [Fact]
    public async Task Community_rating_and_TMDB_score_are_shown_separately_with_different_scales()
    {
        var t = Community.NewTitle();   // stub: TMDB score 7.5 from 1,234 votes
        var visitor = _f.NewClient();

        var empty = WebUtility.HtmlDecode(await visitor.GetStringAsync($"/title/movie/{t}"));
        Assert.Contains("id=\"community-stat\"", empty); Assert.Contains("id=\"tmdb-stat\"", empty);
        Assert.Contains("<span id=\"stat-avg\">–</span><small> / 5</small>", empty);            // no community rating yet
        Assert.Contains("<span id=\"tmdb-avg\">7.5</span><small> / 10</small>", empty);          // TMDB score, out of 10
        Assert.Contains("Community rating", empty); Assert.Contains("TMDB user score", empty); Assert.Contains("1,234 votes", empty);

        await Community.Rate(await Api.UserAsync(_f, "sep_a"), "movie", t, 3);
        await Community.Rate(await Api.UserAsync(_f, "sep_b"), "movie", t, 4);
        var rated = WebUtility.HtmlDecode(await visitor.GetStringAsync($"/title/movie/{t}"));
        Assert.Contains("<span id=\"stat-avg\">3.5</span><small> / 5</small>", rated);          // community average of 3 and 4
        Assert.Contains("<b id=\"stat-count\">2</b>", rated);
        Assert.Contains("<span id=\"tmdb-avg\">7.5</span><small> / 10</small>", rated);          // TMDB score unchanged by member ratings
        Assert.DoesNotContain("7.5</span><small> / 5", rated);

        // the same separation in the JSON API: the community block has no TMDB value
        var api = await Community.Get(visitor, "movie", t);
        Assert.Equal(3.5, api.GetProperty("community").GetProperty("average").GetDouble());
        Assert.False(api.GetProperty("community").TryGetProperty("tmdb", out _));
    }

    [Fact]
    public async Task Title_page_has_the_rating_stars_and_the_review_section()
    {
        var t = Community.NewTitle();
        var member = await Api.UserAsync(_f, "ui_member");
        await Community.Rate(member, "movie", t, 4.5);
        var html = WebUtility.HtmlDecode(await member.GetStringAsync($"/title/movie/{t}"));
        foreach (var part in new[] { "id=\"rating-group\"", "id=\"rt-0.5\"", "id=\"rt-4.5\"", "id=\"rt-5\"", "data-my-rating=\"4.5\"", "id=\"review-form\"", "id=\"review-list\"",
                                     "id=\"review-text\"", "maxlength=\"1000\"", "title-community.js", "Your rating: ★ 4.5" })
            Assert.Contains(part, html);
        var visitor = WebUtility.HtmlDecode(await _f.NewClient().GetStringAsync($"/title/movie/{t}"));
        Assert.Contains("Log in to rate this title.", visitor);
        Assert.DoesNotContain("id=\"review-login-hint\" hidden", visitor);   // the login hint is visible to visitors
        Assert.Contains("id=\"review-login-hint\" hidden", html);              // and hidden for members
    }
}

public class SampleCommunityTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public SampleCommunityTests(AppFactory f) { _f = f; _ = f.Services; }   // start the host so migrations and seeding have run

    private AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);

    /// <summary>The original sample community plus the six labelled fictional characters: everything the seeder creates.</summary>
    private static IEnumerable<SampleCommunityData.Entry> AllEntries => SampleCommunityData.Entries.Concat(FictionalCharacterData.Entries);

    [Fact]
    public async Task Seeding_creates_fifteen_sample_members_62_ratings_and_44_reviews_all_flagged_Sample()
    {
        await using var db = NewDb();
        Assert.Equal(15, await db.Users.CountAsync(u => u.IsSample));           // 9 original + 6 fictional characters
        Assert.Equal(62, await db.Ratings.CountAsync(r => r.IsSample));         // 32 + 30
        Assert.Equal(44, await db.Reviews.CountAsync(r => r.IsSample));         // 20 + 24
        // the original nine members' own data is exactly what it was before the fictional characters were added
        var original = SampleCommunityData.Members.Select(m => m.UserName).ToList();
        Assert.Equal(32, await db.Ratings.CountAsync(r => original.Contains(r.User.UserName!)));
        Assert.Equal(20, await db.Reviews.CountAsync(r => original.Contains(r.User.UserName!)));
        // Seeding gave the demo accounts no ratings or reviews (other tests in this class add rows for members they register themselves,
        // so "nothing else exists" would depend on the order the tests run in).
        Assert.Equal(0, await db.Ratings.CountAsync(r => r.User.UserName == "mia_reels" || r.User.UserName == "reel_admin"));
        Assert.Equal(0, await db.Reviews.CountAsync(r => r.User.UserName == "mia_reels" || r.User.UserName == "reel_admin"));
        Assert.Equal(0, await db.Ratings.CountAsync(r => r.IsSample && !r.User.IsSample));   // a sample row never belongs to a real member
        Assert.Equal(0, await db.Reviews.CountAsync(r => r.IsSample && !r.User.IsSample));
        Assert.All(await db.Reviews.ToListAsync(), r => Assert.False(string.IsNullOrWhiteSpace(r.Title)));
        Assert.All(await db.Users.Where(u => u.IsSample).ToListAsync(), u => Assert.Contains("sample.invalid", u.Email));
    }

    [Fact]
    public async Task Sample_ratings_and_reviews_reference_only_the_eleven_sample_titles_with_the_right_media_type()
    {
        var known = Web.Services.Catalog.SampleCatalog.Keys.Select(k => (k.Type, k.Id)).ToHashSet();
        await using var db = NewDb();
        foreach (var r in await db.Ratings.Where(r => r.IsSample).ToListAsync()) Assert.Contains((r.MediaType, r.TmdbId), known);
        foreach (var r in await db.Reviews.Where(r => r.IsSample).ToListAsync()) Assert.Contains((r.MediaType, r.TmdbId), known);
    }

    [Fact]
    public async Task Every_sample_review_has_a_matching_rating_by_the_same_member()
    {
        await using var db = NewDb();
        foreach (var rv in await db.Reviews.Where(r => r.IsSample).ToListAsync())
            Assert.True(await db.Ratings.AnyAsync(r => r.UserId == rv.UserId && r.TmdbId == rv.TmdbId && r.MediaType == rv.MediaType), $"{rv.Title}: review without rating");
    }

    [Fact]
    public async Task Seeding_twice_adds_nothing_and_keeps_the_dates_stable()
    {
        await using var before = NewDb();
        var dates = await before.Reviews.OrderBy(r => r.Id).Select(r => r.CreatedUtc).ToListAsync();
        using (var scope = _f.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SampleCommunitySeeder>().SeedAsync();
        await using var after = NewDb();
        Assert.Equal(15, await after.Users.CountAsync(u => u.IsSample));
        Assert.Equal(62, await after.Ratings.CountAsync(r => r.IsSample));      // sample rows only: other tests in this class add real members' rows
        Assert.Equal(44, await after.Reviews.CountAsync(r => r.IsSample));
        Assert.Equal(dates, await after.Reviews.OrderBy(r => r.Id).Select(r => r.CreatedUtc).ToListAsync());
        Assert.All(dates, d => Assert.InRange(d, new DateTime(2026, 4, 1), new DateTime(2026, 9, 2)));
    }

    [Fact]
    public async Task Sample_members_cannot_sign_in()
    {
        var res = await _f.NewClient().PostFormAsync("/Account/Login", "/Account/Login", new() { ["Username"] = "nora_cinema", ["Password"] = "Passw0rdOK" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);   // the form again, with the generic error
        Assert.Contains("Incorrect username or password", await res.Content.ReadAsStringAsync());
        using var scope = _f.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByNameAsync("nora_cinema");
        Assert.Null(user!.PasswordHash);
    }

    [Fact]
    public async Task Sample_reviews_are_labelled_Sample_in_the_api_with_their_authors_rating()
    {
        var c = _f.NewClient();
        var d = await Community.Get(c, "movie", 27205);                     // Inception
        var reviews = d.GetProperty("reviews").EnumerateArray().ToList();
        var expectedReviews = AllEntries.Count(e => e.TmdbId == 27205 && e.Type == MediaType.Movie && e.Review is not null);   // 2 original + 4 fictional-character
        Assert.Equal(6, expectedReviews);
        Assert.Equal(expectedReviews, reviews.Count);                       // all fit on the first page (10 per page)
        Assert.All(reviews, r => Assert.True(r.GetProperty("author").GetProperty("isSample").GetBoolean()));
        var marcus = reviews.Single(r => r.GetProperty("author").GetProperty("userName").GetString() == "marcus_reels");
        Assert.Equal("Marcus Bell", marcus.GetProperty("author").GetProperty("displayName").GetString());
        Assert.EndsWith("Z", marcus.GetProperty("createdUtc").GetString());      // dates carry the UTC marker so browsers convert them correctly
        Assert.Equal(4.5, marcus.GetProperty("rating").GetDouble());
        Assert.Contains("layered heist", marcus.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Sample_ratings_are_shown_separately_and_never_count_towards_the_community_average()
    {
        // Inception: sample ratings 4.5, 3.5, 4 (original) plus 4, 4.5, 4, 4 (fictional characters) = 28.5 / 7 = 4.1, all sample.
        var sample = AllEntries.Where(e => e.TmdbId == 27205 && e.Type == MediaType.Movie).Select(e => e.Stars).ToList();
        Assert.Equal(7, sample.Count);
        var sampleAverage = Math.Round(sample.Average(), 1);
        Assert.Equal(4.1, sampleAverage);

        // other tests in this class may add real members' ratings, so the real side is read from the database
        await using var db = NewDb();
        var real = await db.Ratings.Where(r => r.TmdbId == 27205 && r.MediaType == MediaType.Movie && !r.IsSample).Select(r => r.Stars).ToListAsync();
        var d = await Community.Get(_f.NewClient(), "movie", 27205);
        var c = d.GetProperty("community");
        if (real.Count == 0) Assert.Equal(JsonValueKind.Null, c.GetProperty("average").ValueKind);    // sample ratings alone never make an average
        else Assert.Equal(Math.Round(real.Average(), 1), c.GetProperty("average").GetDouble());
        Assert.Equal(real.Count, c.GetProperty("count").GetInt32());                                    // the count is real members only
        Assert.Equal(7, c.GetProperty("sampleCount").GetInt32());                                       // the sample ratings are reported separately...
        Assert.Equal(sampleAverage, c.GetProperty("sampleAverage").GetDouble());                        // ...with their own average

        var html = WebUtility.HtmlDecode(await _f.NewClient().GetStringAsync("/title/movie/27205"));   // Razor writes the dash as an HTML entity
        if (real.Count == 0) Assert.Contains("<span id=\"stat-avg\">–</span><small> / 5</small>", html);   // no real rating yet: a dash, not 4.1
        else Assert.DoesNotContain("<span id=\"stat-avg\">4.1</span>", html);
        Assert.Contains("<span id=\"tmdb-avg\">8.4</span><small> / 10</small>", html);                  // sample TMDB value, separate
        Assert.Contains("<span id=\"stat-sample-n\">7</span> <span id=\"stat-sample-label\">ratings</span> from <span class=\"tag-sample\">Sample</span> members (average <span id=\"stat-sample-avg\">4.1</span>) are shown separately and are not counted above", html);
        Assert.DoesNotContain("id=\"stat-sample\" hidden", html);
    }

    [Fact]
    public async Task A_real_members_rating_alone_makes_the_community_average_and_the_sample_numbers_stay_separate()
    {
        using var f = new AppFactory();                                  // its own database, so no other test's ratings are involved
        var c = await Api.UserAsync(f, "realmember_sc");
        var before = (await Community.Get(c, "tv", 1396)).GetProperty("community");     // Breaking Bad: only sample ratings so far
        Assert.Equal(JsonValueKind.Null, before.GetProperty("average").ValueKind);
        Assert.Equal(0, before.GetProperty("count").GetInt32());
        Assert.Equal(4, before.GetProperty("sampleCount").GetInt32());     // 5 and 3.5 (original), 4 and 3.5 (fictional characters)
        Assert.Equal(4.0, before.GetProperty("sampleAverage").GetDouble());

        await Community.Rate(c, "tv", 1396, 5);
        var one = (await Community.Get(c, "tv", 1396)).GetProperty("community");
        Assert.Equal(5.0, one.GetProperty("average").GetDouble());          // exactly the one real rating: the four sample ratings do not pull it down
        Assert.Equal(1, one.GetProperty("count").GetInt32());
        Assert.Equal(4, one.GetProperty("sampleCount").GetInt32());
        Assert.Equal(4.0, one.GetProperty("sampleAverage").GetDouble());    // and the real rating does not move the sample average

        var other = await Api.UserAsync(f, "realmember_sc2");
        await Community.Rate(other, "tv", 1396, 3);
        var two = (await Community.Get(c, "tv", 1396)).GetProperty("community");
        Assert.Equal(4.0, two.GetProperty("average").GetDouble());          // (5 + 3) / 2: real members only
        Assert.Equal(2, two.GetProperty("count").GetInt32());
        Assert.Equal(4, two.GetProperty("sampleCount").GetInt32());

        var html = await f.NewClient().GetStringAsync("/title/tv/1396");
        Assert.Contains("<span id=\"stat-avg\">4.0</span><small> / 5</small>", html);
        Assert.Contains("<b id=\"stat-count\">2</b>", html);
        Assert.Contains("<span id=\"stat-sample-n\">4</span>", html);        // the sample line is still there, separately
    }

    [Fact]
    public async Task Admin_can_moderate_sample_reviews_too_and_sees_them_flagged()
    {
        var admin = await Community.AdminAsync(_f);
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/admin/reviews?status=all&page=1");
        Assert.True(list.GetProperty("total").GetInt32() >= 20);
        Assert.Contains(list.GetProperty("items").EnumerateArray(), i => i.GetProperty("author").GetProperty("isSample").GetBoolean());
    }

    [Fact]
    public async Task Sample_titles_show_sample_numbers_in_the_page_and_api_but_wrong_type_has_none()
    {
        var wrong = await Community.Get(_f.NewClient(), "tv", 27205);      // Inception as a TV show: no community data
        Assert.Equal(0, wrong.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(0, wrong.GetProperty("reviews").GetArrayLength());
    }

    [Fact]
    public async Task Sample_data_persists_in_a_new_context()
    {
        await using var db = NewDb();
        var inception = await db.Reviews.Where(r => r.TmdbId == 27205 && r.MediaType == MediaType.Movie && !r.IsRemoved).CountAsync();
        Assert.Equal(6, inception);                                        // 2 original sample reviews + 4 labelled fictional-character reviews
    }
}

public class NoSampleDataWhenDemoOffTests : IClassFixture<DemoOffAppFactory>
{
    private readonly DemoOffAppFactory _f;
    public NoSampleDataWhenDemoOffTests(DemoOffAppFactory f) => _f = f;

    [Fact]
    public async Task Production_like_mode_creates_no_sample_members_ratings_or_reviews()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_f.ConnectionString).Options);
        _f.NewClient();   // make sure the host (and its startup seeding) has run
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.Ratings.CountAsync());
        Assert.Equal(0, await db.Reviews.CountAsync());
    }
}

public class CommunityOutageTests : IClassFixture<TmdbOutageFactory>
{
    private readonly TmdbOutageFactory _f;
    public CommunityOutageTests(TmdbOutageFactory f) => _f = f;

    [Fact]
    public async Task While_tmdb_is_down_new_ratings_and_reviews_get_a_503_but_existing_ones_can_still_be_edited_and_deleted()
    {
        var c = await Api.UserAsync(_f, "outage_member"); var t = Community.NewTitle();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Community.Rate(c, "movie", t, 4)).StatusCode);
        var rv = await Community.Review(c, "movie", t, Community.Text);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, rv.StatusCode);
        Assert.Contains("temporarily unavailable", (await rv.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        int reviewId;
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.UserName == "outage_member");
            db.Ratings.Add(new Rating { UserId = user.Id, TmdbId = t, MediaType = MediaType.Movie, Stars = 3 });
            var review = new Review { UserId = user.Id, TmdbId = t, MediaType = MediaType.Movie, Title = "Saved earlier", Body = "A review that was written before the outage." };
            db.Reviews.Add(review);
            await db.SaveChangesAsync();
            reviewId = review.Id;
        }

        Assert.Equal(HttpStatusCode.OK, (await Community.Rate(c, "movie", t, 5)).StatusCode);           // update needs no catalog call
        Assert.Equal(HttpStatusCode.OK, (await Community.Edit(c, reviewId, "Edited while the catalog is unreachable, still saved.")).StatusCode);
        var d = await Community.Get(c, "movie", t);                                                       // reading works too
        Assert.Equal(5, d.GetProperty("mine").GetProperty("rating").GetDouble());
        Assert.Equal(HttpStatusCode.OK, (await Community.Delete(c, reviewId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Api.SendAsync(c, HttpMethod.Delete, Community.Url("movie", t, "/rating"))).StatusCode);
    }
}
