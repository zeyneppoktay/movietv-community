using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Feed;

namespace MovieTV.Tests;

public class FeedKeyParsingTests
{
    [Theory]
    [InlineData("rating:1", FeedActivityType.Rating, 1)]
    [InlineData("review:42", FeedActivityType.Review, 42)]
    [InlineData("follow:2147483647", FeedActivityType.Follow, 2147483647)]
    public void Well_formed_keys_parse_and_round_trip(string key, FeedActivityType type, int id)
    {
        Assert.True(FeedActivityKey.TryParse(key, out var t, out var i));
        Assert.Equal(type, t);
        Assert.Equal(id, i);
        Assert.Equal(key, FeedActivityKey.Build(t, i));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(":")]
    [InlineData("rating")]
    [InlineData("rating:")]
    [InlineData(":5")]
    [InlineData("rating:0")]
    [InlineData("rating:-1")]
    [InlineData("rating:+1")]
    [InlineData("rating:01")]
    [InlineData("rating:1.5")]
    [InlineData("rating:1e3")]
    [InlineData("rating: 1")]
    [InlineData("rating:1 ")]
    [InlineData("rating:١٢")]               // non-ASCII digits
    [InlineData("rating:2147483648")]       // overflows int
    [InlineData("rating:99999999999")]
    [InlineData("Rating:1")]
    [InlineData("RATING:1")]
    [InlineData("watchlist:1")]
    [InlineData("rating:1:2")]
    [InlineData("rating:1;drop table")]
    [InlineData("rating:1/../x")]
    [InlineData("rating%3A1")]
    public void Malformed_keys_are_rejected(string? key) => Assert.False(FeedActivityKey.TryParse(key, out _, out _));

    [Fact]
    public void Overlong_keys_are_rejected_even_if_otherwise_well_formed()
    {
        Assert.False(FeedActivityKey.TryParse("rating:" + new string('1', 40), out _, out _));
        Assert.False(FeedActivityKey.TryParse("rating:" + new string('1', 5000), out _, out _));
        Assert.Equal(FeedLike.MaxKeyLength, FeedActivityKey.MaxLength);
    }
}

public class LikeApiTests : IClassFixture<AppFactory>
{
    private readonly FeedKit _k;
    public LikeApiTests(AppFactory f) => _k = new FeedKit(f);

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>A viewer who follows a public member who has one rating; returns the viewer client, ids and the rating key.</summary>
    private async Task<(HttpClient C, string V, string A, string Key)> SetupAsync(string tag)
    {
        var (c, v) = await _k.ViewerAsync("lk_" + tag + "_v");
        var a = await _k.UserAsync("lk_" + tag + "_a");
        await _k.FollowAsync(v, a);
        var id = await _k.RateAsync(a, 200, 4);
        return (c, v, a, $"rating:{id}");
    }

    // ------------------------------------------------------------------ like / unlike
    [Fact]
    public async Task Like_and_unlike_are_idempotent_and_the_count_follows_the_server()
    {
        var (c, _, _, key) = await SetupAsync("idem");
        var first = await FeedKit.Like(c, key);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var j1 = await Json(first);
        Assert.True(j1.GetProperty("liked").GetBoolean());
        Assert.True(j1.GetProperty("changed").GetBoolean());
        Assert.Equal(1, j1.GetProperty("likeCount").GetInt32());

        var second = await Json(await FeedKit.Like(c, key));
        Assert.True(second.GetProperty("liked").GetBoolean());
        Assert.False(second.GetProperty("changed").GetBoolean());
        Assert.Equal(1, second.GetProperty("likeCount").GetInt32());
        Assert.Equal(1, await _k.LikeRowsAsync(key));

        var feedItem = (await FeedKit.FeedAsync(c)).GetProperty("items")[0];
        Assert.Equal(1, feedItem.GetProperty("likeCount").GetInt32());
        Assert.True(feedItem.GetProperty("likedByMe").GetBoolean());

        var un1 = await Json(await FeedKit.Unlike(c, key));
        Assert.False(un1.GetProperty("liked").GetBoolean());
        Assert.True(un1.GetProperty("changed").GetBoolean());
        Assert.Equal(0, un1.GetProperty("likeCount").GetInt32());
        var un2 = await FeedKit.Unlike(c, key);
        Assert.Equal(HttpStatusCode.OK, un2.StatusCode);
        Assert.False((await Json(un2)).GetProperty("changed").GetBoolean());
        Assert.Equal(0, await _k.LikeRowsAsync(key));
    }

    [Fact]
    public async Task Reviews_and_follow_activities_can_be_liked_too()
    {
        var (c, v) = await _k.ViewerAsync("lk_types_v");
        var a = await _k.UserAsync("lk_types_a");
        await _k.FollowAsync(v, a);
        var review = $"review:{await _k.ReviewAsync(a, 201, "R", "body")}";
        var follow = $"follow:{await _k.FollowAsync(a, await _k.UserAsync("lk_types_t"))}";
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, review)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, follow)).StatusCode);
        var items = (await FeedKit.FeedAsync(c)).GetProperty("items").EnumerateArray().ToList();
        Assert.All(items, i => Assert.True(i.GetProperty("likedByMe").GetBoolean()));
    }

    [Fact]
    public async Task Counts_include_other_real_members_and_ignore_sample_likers()
    {
        var (c, _, _, key) = await SetupAsync("cnt");
        var (c2, other) = await _k.ViewerAsync("lk_cnt_v2");
        string author;
        using (var db = _k.Db()) author = db.Users.Single(u => u.UserName == "lk_cnt_a").Id;
        await _k.FollowAsync(other, author);
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c2, key)).StatusCode);

        var sample = await _k.UserAsync("lk_cnt_sample", isPublic: true, isSample: true);
        using (var db = _k.Db())
        {
            db.FeedLikes.Add(new FeedLike { UserId = sample, ActivityKey = key });
            await db.SaveChangesAsync();
        }
        Assert.Equal(3, await _k.LikeRowsAsync(key));   // three rows stored, one of them from a sample member
        var item = (await FeedKit.FeedAsync(c)).GetProperty("items")[0];
        Assert.Equal(2, item.GetProperty("likeCount").GetInt32());
        var again = await Json(await FeedKit.Like(c, key));
        Assert.Equal(2, again.GetProperty("likeCount").GetInt32());
    }

    [Fact]
    public async Task Liking_your_own_activity_is_rejected_with_400()
    {
        var (c, v) = await _k.ViewerAsync("lk_own_v", isPublic: true);
        var rating = $"rating:{await _k.RateAsync(v, 202, 5)}";
        var review = $"review:{await _k.ReviewAsync(v, 202, "Mine", "x")}";
        var follow = $"follow:{await _k.FollowAsync(v, await _k.UserAsync("lk_own_t"))}";
        foreach (var key in new[] { rating, review, follow })
        {
            var res = await FeedKit.Like(c, key);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("You can't like your own activity.", (await Json(res)).GetProperty("error").GetString());
            Assert.Equal(0, await _k.LikeRowsAsync(key));
        }
    }

    [Fact]
    public async Task Concurrent_duplicate_likes_leave_exactly_one_row_and_never_fail()
    {
        var (c, _, _, key) = await SetupAsync("race");
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => FeedKit.Like(c, key)));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await _k.LikeRowsAsync(key));
    }

    [Fact]
    public async Task The_request_body_cannot_choose_the_user_the_like_belongs_to()
    {
        var (c, v, _, key) = await SetupAsync("uid");
        var victim = await _k.UserAsync("lk_uid_victim");
        var token = await c.GetTokenAsync("/");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/feed/likes/" + Uri.EscapeDataString(key)) { Content = JsonContent.Create(new { userId = victim, user = victim }) };
        req.Headers.Add("RequestVerificationToken", token);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(req)).StatusCode);
        using var db = _k.Db();
        var like = db.FeedLikes.Single(l => l.ActivityKey == key);
        Assert.Equal(v, like.UserId);
    }

    // ------------------------------------------------------------------ 404s that must not leak
    [Theory]
    [InlineData("bogus")]
    [InlineData("rating:0")]
    [InlineData("rating:-1")]
    [InlineData("rating:01")]
    [InlineData("rating:abc")]
    [InlineData("rating:99999999999")]
    [InlineData("RATING:1")]
    [InlineData("rating: 1")]
    [InlineData("watchlist:1")]
    [InlineData("rating:1:2")]
    public async Task Malformed_keys_get_the_generic_404(string key)
    {
        var (c, _) = await _k.ViewerAsync("lk_bad_" + Math.Abs(key.GetHashCode()));
        foreach (var res in new[] { await FeedKit.Like(c, key), await FeedKit.Unlike(c, key) })
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            Assert.Equal("We couldn't find that activity.", (await Json(res)).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task Overlong_keys_are_rejected_and_nothing_is_stored()
    {
        var (c, _) = await _k.ViewerAsync("lk_long_v");
        var key = "rating:" + new string('1', 200);
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Like(c, key)).StatusCode);
        Assert.Equal(0, await _k.LikeRowsAsync(key));
    }

    [Fact]
    public async Task Activities_the_viewer_cannot_see_all_answer_the_same_generic_404()
    {
        var (c, v) = await _k.ViewerAsync("lk_inv_v");
        var priv = await _k.UserAsync("lk_inv_priv", isPublic: false);
        var notFollowed = await _k.UserAsync("lk_inv_nf");
        var followed = await _k.UserAsync("lk_inv_f");
        var blocked = await _k.UserAsync("lk_inv_b");
        var sample = await _k.UserAsync("lk_inv_s", isPublic: true, isSample: true);
        foreach (var u in new[] { priv, followed, blocked, sample }) await _k.FollowAsync(v, u);
        await _k.BlockAsync(v, blocked);

        var keys = new List<string>
        {
            $"rating:{await _k.RateAsync(priv, 300, 4)}",
            $"rating:{await _k.RateAsync(notFollowed, 301, 4)}",
            $"rating:{await _k.RateAsync(blocked, 302, 4)}",
            $"rating:{await _k.RateAsync(sample, 303, 4, sample: true)}",
            $"review:{await _k.ReviewAsync(sample, 304, "S", "s")}",
            $"rating:{await _k.RateAsync(followed, 305, 4, DateTime.UtcNow.AddDays(-11))}",            // outside the window
            $"review:{await _k.ReviewAsync(followed, 306, "Gone", "g", removed: true)}",              // removed by a moderator
            $"follow:{await _k.FollowAsync(followed, priv)}",                                          // private target
            "rating:2000000000",                                                                       // unknown id
        };
        string? firstBody = null;
        foreach (var key in keys)
        {
            var res = await FeedKit.Like(c, key);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            var body = await res.Content.ReadAsStringAsync();
            firstBody ??= body;
            Assert.Equal(firstBody, body);              // identical answer: existence is not revealed
            Assert.Equal(0, await _k.LikeRowsAsync(key));
        }
    }

    [Fact]
    public async Task A_like_on_a_member_who_turned_private_is_refused_but_the_viewer_can_still_remove_an_existing_like()
    {
        var (c, _, a, key) = await SetupAsync("turn");
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, key)).StatusCode);
        await _k.SetPublicAsync(a, false);
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Like(c, key)).StatusCode);   // cannot (re)like what you can no longer see
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Unlike(c, key)).StatusCode);       // but your own like can be removed
        Assert.Equal(0, await _k.LikeRowsAsync(key));
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Unlike(c, key)).StatusCode); // nothing of yours left, and the activity is invisible
    }

    [Fact]
    public async Task A_like_does_not_survive_as_a_visible_count_when_the_activity_is_deleted()
    {
        var (c, _, a, key) = await SetupAsync("del");
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, key)).StatusCode);
        using (var db = _k.Db())
        {
            db.Ratings.Remove(db.Ratings.Single(r => r.Id == int.Parse(key.Split(':')[1])));
            await db.SaveChangesAsync();
        }
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Like(c, key)).StatusCode);
    }

    // ------------------------------------------------------------------ authentication and antiforgery
    [Fact]
    public async Task Anonymous_requests_get_401()
    {
        var c = _k.F.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await FeedKit.Like(c, "rating:1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await FeedKit.Unlike(c, "rating:1")).StatusCode);
    }

    [Fact]
    public async Task Requests_without_the_antiforgery_header_are_rejected_and_change_nothing()
    {
        var (c, _, _, key) = await SetupAsync("csrf");
        var url = "/api/feed/likes/" + Uri.EscapeDataString(key);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync(url, null)).StatusCode);
        Assert.Equal(0, await _k.LikeRowsAsync(key));
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Like(c, key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.DeleteAsync(url)).StatusCode);
        Assert.Equal(1, await _k.LikeRowsAsync(key));
    }

    [Fact]
    public async Task The_feed_script_sends_likes_through_the_antiforgery_aware_helper_and_never_a_user_id()
    {
        var (c, _) = await _k.ViewerAsync("lk_js_v");
        var js = await c.GetStringAsync("/js/feed.js");
        Assert.Contains("/api/feed/likes/", js);
        Assert.Contains("MTC.api(", js);
        Assert.DoesNotContain("fetch(", js);
        Assert.DoesNotContain("userId", js);
    }
}
