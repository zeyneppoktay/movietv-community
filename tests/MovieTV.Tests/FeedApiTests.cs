using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Feed;

namespace MovieTV.Tests;

/// <summary>Seeding and reading helpers shared by the feed and like tests. Every test uses its own user names, so one factory can be shared.</summary>
internal sealed class FeedKit
{
    public readonly AppFactory F;
    public FeedKit(AppFactory f) => F = f;

    public AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(F.ConnectionString).Options);

    /// <summary>Registers (signs in) a viewer and returns the client and the user id.</summary>
    public async Task<(HttpClient Client, string Id)> ViewerAsync(string name, bool isPublic = false)
    {
        var c = await Api.UserAsync(F, name);
        using var db = Db();
        var u = await db.Users.SingleAsync(x => x.UserName == name);
        u.IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
        return (c, u.Id);
    }

    public async Task<string> UserAsync(string name, bool isPublic = true, bool isSample = false)
    {
        using var db = Db();
        var u = new ApplicationUser
        {
            UserName = name, NormalizedUserName = name.ToUpperInvariant(), Email = name + "@example.com", NormalizedEmail = (name + "@example.com").ToUpperInvariant(),
            DisplayName = "Display " + name, IsProfilePublic = isPublic, IsSample = isSample, SecurityStamp = Guid.NewGuid().ToString(),
        };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u.Id;
    }

    public async Task SetPublicAsync(string id, bool isPublic)
    {
        using var db = Db();
        (await db.Users.SingleAsync(u => u.Id == id)).IsProfilePublic = isPublic;
        await db.SaveChangesAsync();
    }

    public async Task<int> FollowAsync(string follower, string followee, DateTime? when = null)
    {
        using var db = Db();
        var f = new Follow { FollowerId = follower, FolloweeId = followee, CreatedUtc = when ?? DateTime.UtcNow };
        db.Follows.Add(f);
        await db.SaveChangesAsync();
        return f.Id;
    }

    public async Task<int> RateAsync(string user, int tmdbId, double stars, DateTime? when = null, MediaType type = MediaType.Movie, bool sample = false)
    {
        using var db = Db();
        var r = new Rating { UserId = user, TmdbId = tmdbId, MediaType = type, Stars = stars, UpdatedUtc = when ?? DateTime.UtcNow, IsSample = sample };
        db.Ratings.Add(r);
        await db.SaveChangesAsync();
        return r.Id;
    }

    public async Task<int> ReviewAsync(string user, int tmdbId, string title, string body, DateTime? when = null, bool removed = false, MediaType type = MediaType.Movie)
    {
        using var db = Db();
        var r = new Review { UserId = user, TmdbId = tmdbId, MediaType = type, Title = title, Body = body, CreatedUtc = when ?? DateTime.UtcNow, IsRemoved = removed };
        db.Reviews.Add(r);
        await db.SaveChangesAsync();
        return r.Id;
    }

    public async Task BlockAsync(string blocker, string blocked)
    {
        using var db = Db();
        db.MemberBlocks.Add(new MemberBlock { BlockerId = blocker, BlockedId = blocked });
        await db.SaveChangesAsync();
    }

    public async Task<int> LikeRowsAsync(string key)
    {
        using var db = Db();
        return await db.FeedLikes.CountAsync(l => l.ActivityKey == key);
    }

    public static async Task<JsonElement> FeedAsync(HttpClient c, int page = 1)
    {
        var res = await c.GetAsync("/api/feed?page=" + page);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static List<string> Keys(JsonElement feed) => feed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();
    public static List<string> DemoKeys(JsonElement feed) => feed.GetProperty("demo").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();

    public static Task<HttpResponseMessage> Like(HttpClient c, string key) => Api.SendAsync(c, HttpMethod.Post, "/api/feed/likes/" + Uri.EscapeDataString(key));
    public static Task<HttpResponseMessage> Unlike(HttpClient c, string key) => Api.SendAsync(c, HttpMethod.Delete, "/api/feed/likes/" + Uri.EscapeDataString(key));
    public static Task<HttpResponseMessage> Follow(HttpClient c, string user) => Api.SendAsync(c, HttpMethod.Post, "/api/follow/" + user);
    public static Task<HttpResponseMessage> Unfollow(HttpClient c, string user) => Api.SendAsync(c, HttpMethod.Delete, "/api/follow/" + user);
}

public class FeedApiTests : IClassFixture<AppFactory>
{
    private readonly FeedKit _k;
    public FeedApiTests(AppFactory f) => _k = new FeedKit(f);

    // ------------------------------------------------------------------ access
    [Fact]
    public async Task Anonymous_visitors_get_401_from_the_api_and_a_login_redirect_from_the_page()
    {
        var c = _k.F.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/feed")).StatusCode);
        var page = await c.GetAsync("/Feed");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/Account/Login", page.Headers.Location!.ToString());
    }

    [Fact]
    public async Task The_page_renders_for_a_signed_in_member_with_the_demo_section_labelled()
    {
        var (c, _) = await _k.ViewerAsync("fd_page_v");
        var res = await c.GetAsync("/Feed");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("/js/feed.js", html);
        Assert.Contains("/css/feed.css", html);
        Assert.Contains("Follow members to see their activity", html);
        Assert.Contains("Demo community activity (fictional)", html);
        Assert.Contains("Sample / Fictional", html);
    }

    [Fact]
    public async Task The_feed_response_is_never_cached()
    {
        var (c, _) = await _k.ViewerAsync("fd_cache_v");
        var res = await c.GetAsync("/api/feed");
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
    }

    // ------------------------------------------------------------------ content
    [Fact]
    public async Task A_member_with_no_follows_gets_an_empty_feed()
    {
        var (c, _) = await _k.ViewerAsync("fd_none_v");
        var feed = await FeedKit.FeedAsync(c);
        Assert.Empty(FeedKit.Keys(feed));
        Assert.Equal(0, feed.GetProperty("total").GetInt32());
        Assert.Equal(0, feed.GetProperty("followingCount").GetInt32());
        Assert.Equal(10, feed.GetProperty("windowDays").GetInt32());
    }

    [Fact]
    public async Task Each_activity_type_appears_for_a_followed_public_member_with_its_details()
    {
        var (c, v) = await _k.ViewerAsync("fd_types_v");
        var a = await _k.UserAsync("fd_types_a");
        var target = await _k.UserAsync("fd_types_t");
        await _k.FollowAsync(v, a);
        var ratingId = await _k.RateAsync(a, 27205, 4.5, DateTime.UtcNow.AddMinutes(-3));
        var reviewId = await _k.ReviewAsync(a, 1396, "Breaking Bad", "A great show.", DateTime.UtcNow.AddMinutes(-2), type: MediaType.Tv);
        var followId = await _k.FollowAsync(a, target, DateTime.UtcNow.AddMinutes(-1));

        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(new[] { $"follow:{followId}", $"review:{reviewId}", $"rating:{ratingId}" }, FeedKit.Keys(feed));
        var items = feed.GetProperty("items").EnumerateArray().ToList();

        var follow = items[0];
        Assert.Equal("follow", follow.GetProperty("type").GetString());
        Assert.Equal("fd_types_a", follow.GetProperty("actorUserName").GetString());
        Assert.Equal("Display fd_types_a", follow.GetProperty("actorDisplayName").GetString());
        Assert.Equal("fd_types_t", follow.GetProperty("targetUserName").GetString());
        Assert.True(follow.GetProperty("canFollowTarget").GetBoolean());

        var review = items[1];
        Assert.Equal("review", review.GetProperty("type").GetString());
        Assert.Equal("Breaking Bad", review.GetProperty("titleName").GetString());
        Assert.Equal("/title/tv/1396", review.GetProperty("titleUrl").GetString());
        Assert.Equal("TV series", review.GetProperty("mediaLabel").GetString());
        Assert.Equal("A great show.", review.GetProperty("excerpt").GetString());
        Assert.Equal(JsonValueKind.Null, review.GetProperty("stars").ValueKind);   // the author did not rate this title

        var rating = items[2];
        Assert.Equal("rating", rating.GetProperty("type").GetString());
        Assert.Equal(4.5, rating.GetProperty("stars").GetDouble());
        Assert.Equal("/title/movie/27205", rating.GetProperty("titleUrl").GetString());
        Assert.Equal("Film", rating.GetProperty("mediaLabel").GetString());
        Assert.False(string.IsNullOrWhiteSpace(rating.GetProperty("titleName").GetString()));
        Assert.True(rating.GetProperty("canLike").GetBoolean());
        Assert.False(rating.GetProperty("isSample").GetBoolean());
        Assert.Equal(0, rating.GetProperty("likeCount").GetInt32());
        Assert.False(rating.GetProperty("likedByMe").GetBoolean());
    }

    [Fact]
    public async Task A_review_shows_the_authors_stars_and_a_long_body_is_cut_to_an_excerpt()
    {
        var (c, v) = await _k.ViewerAsync("fd_exc_v");
        var a = await _k.UserAsync("fd_exc_a");
        await _k.FollowAsync(v, a);
        await _k.RateAsync(a, 603, 3.5, DateTime.UtcNow.AddDays(-5));
        var body = "word " + new string('x', 400) + "\r\n\r\nend";
        await _k.ReviewAsync(a, 603, "The Matrix", body);
        var review = (await FeedKit.FeedAsync(c)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("type").GetString() == "review");
        Assert.Equal(3.5, review.GetProperty("stars").GetDouble());
        var ex = review.GetProperty("excerpt").GetString()!;
        Assert.True(ex.Length <= FeedService.ExcerptLength + 1);
        Assert.EndsWith("…", ex);
        Assert.DoesNotContain('\n', ex);
    }

    [Fact]
    public async Task The_viewers_own_activity_never_appears_in_their_own_feed()
    {
        var (c, v) = await _k.ViewerAsync("fd_own_v", isPublic: true);
        var a = await _k.UserAsync("fd_own_a");
        await _k.FollowAsync(v, a);
        await _k.RateAsync(v, 100, 5);
        await _k.ReviewAsync(v, 100, "Mine", "my words");
        await _k.FollowAsync(v, await _k.UserAsync("fd_own_t"));   // the viewer's own follow
        var feed = await FeedKit.FeedAsync(c);
        Assert.Empty(FeedKit.Keys(feed));
    }

    [Fact]
    public async Task A_follow_of_the_viewer_by_a_followed_member_is_shown_without_a_follow_button()
    {
        var (c, v) = await _k.ViewerAsync("fd_me_v");
        var a = await _k.UserAsync("fd_me_a");
        await _k.FollowAsync(v, a);
        await _k.FollowAsync(a, v);
        var item = (await FeedKit.FeedAsync(c)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("fd_me_v", item.GetProperty("targetUserName").GetString());
        Assert.False(item.GetProperty("canFollowTarget").GetBoolean());
    }

    // ------------------------------------------------------------------ ordering, paging, window
    [Fact]
    public async Task Ordering_is_time_descending_then_type_then_id_and_paging_is_stable()
    {
        var (c, v) = await _k.ViewerAsync("fd_page_ord_v");
        var a = await _k.UserAsync("fd_page_ord_a");
        await _k.FollowAsync(v, a);
        var tie = DateTime.UtcNow.AddHours(-1);
        var rA = await _k.RateAsync(a, 1, 3, tie);
        var rB = await _k.RateAsync(a, 2, 3, tie);
        var rv = await _k.ReviewAsync(a, 3, "T3", "x", tie);
        var expectedTie = new[] { $"rating:{rB}", $"rating:{rA}", $"review:{rv}" };   // type rating before review, id descending inside a type
        var all = new List<string>();
        for (var i = 0; i < 22; i++) all.Add($"rating:{await _k.RateAsync(a, 1000 + i, 4, DateTime.UtcNow.AddMinutes(-10 - i))}");

        var p1 = await FeedKit.FeedAsync(c, 1);
        var p2 = await FeedKit.FeedAsync(c, 2);
        var p3 = await FeedKit.FeedAsync(c, 3);
        Assert.Equal(25, p1.GetProperty("total").GetInt32());
        Assert.Equal(20, FeedKit.Keys(p1).Count);
        Assert.Equal(5, FeedKit.Keys(p2).Count);
        Assert.Empty(FeedKit.Keys(p3));
        Assert.Equal(2, p2.GetProperty("page").GetInt32());

        var combined = FeedKit.Keys(p1).Concat(FeedKit.Keys(p2)).ToList();
        Assert.Equal(25, combined.Distinct().Count());                       // no duplicates across pages
        Assert.Equal(all.Count + 3, combined.Count);
        // newest first: the tie group (1 hour ago) comes before the minutes-old ones? No: minutes are NEWER than 1 hour, so they lead.
        Assert.Equal(all, combined.Take(22).ToList());
        Assert.Equal(expectedTie, combined.Skip(22).ToList());
        var times = p1.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("whenUtc").GetDateTime()).ToList();
        Assert.Equal(times.OrderByDescending(t => t).ToList(), times);
    }

    [Fact]
    public async Task Out_of_range_page_numbers_are_clamped_not_errors()
    {
        var (c, _) = await _k.ViewerAsync("fd_clamp_v");
        foreach (var p in new[] { "0", "-5", "999999", "2147483647" })
        {
            var res = await c.GetAsync("/api/feed?page=" + p);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/feed?page=abc")).StatusCode);
    }

    [Fact]
    public async Task The_ten_day_window_includes_9_days_23_hours_and_excludes_10_days_1_hour()
    {
        var (c, v) = await _k.ViewerAsync("fd_win_v");
        var a = await _k.UserAsync("fd_win_a");
        await _k.FollowAsync(v, a);
        var inside = await _k.RateAsync(a, 11, 4, DateTime.UtcNow.AddDays(-10).AddHours(1));
        var outside = await _k.RateAsync(a, 12, 4, DateTime.UtcNow.AddDays(-10).AddHours(-1));
        var oldReview = await _k.ReviewAsync(a, 13, "Old", "old", DateTime.UtcNow.AddDays(-11));
        var oldFollow = await _k.FollowAsync(a, await _k.UserAsync("fd_win_t"), DateTime.UtcNow.AddDays(-30));
        var keys = FeedKit.Keys(await FeedKit.FeedAsync(c));
        Assert.Equal(new[] { $"rating:{inside}" }, keys);
        Assert.DoesNotContain($"rating:{outside}", keys);
        Assert.DoesNotContain($"review:{oldReview}", keys);
        Assert.DoesNotContain($"follow:{oldFollow}", keys);
    }

    // ------------------------------------------------------------------ privacy
    [Fact]
    public async Task A_private_followee_is_hidden_and_a_member_who_turns_private_later_disappears_immediately()
    {
        var (c, v) = await _k.ViewerAsync("fd_priv_v");
        var priv = await _k.UserAsync("fd_priv_p", isPublic: false);
        var pub = await _k.UserAsync("fd_priv_q", isPublic: true);
        await _k.FollowAsync(v, priv);
        await _k.FollowAsync(v, pub);
        await _k.RateAsync(priv, 21, 5);
        var visible = await _k.RateAsync(pub, 22, 4);
        Assert.Equal(new[] { $"rating:{visible}" }, FeedKit.Keys(await FeedKit.FeedAsync(c)));

        await _k.SetPublicAsync(pub, false);
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
        await _k.SetPublicAsync(pub, true);
        Assert.Single(FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    [Fact]
    public async Task A_follow_activity_whose_target_is_private_is_not_shown()
    {
        var (c, v) = await _k.ViewerAsync("fd_ft_v");
        var a = await _k.UserAsync("fd_ft_a");
        var hidden = await _k.UserAsync("fd_ft_hidden", isPublic: false);
        var shown = await _k.UserAsync("fd_ft_shown", isPublic: true);
        await _k.FollowAsync(v, a);
        await _k.FollowAsync(a, hidden);
        var ok = await _k.FollowAsync(a, shown);
        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(new[] { $"follow:{ok}" }, FeedKit.Keys(feed));
        Assert.DoesNotContain("fd_ft_hidden", feed.ToString());
        await _k.SetPublicAsync(shown, false);   // the target turning private later hides it too
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    [Fact]
    public async Task Members_blocked_in_either_direction_are_excluded()
    {
        var (c, v) = await _k.ViewerAsync("fd_blk_v");
        var blockedByMe = await _k.UserAsync("fd_blk_a");
        var blocksMe = await _k.UserAsync("fd_blk_b");
        var fine = await _k.UserAsync("fd_blk_c");
        foreach (var u in new[] { blockedByMe, blocksMe, fine }) await _k.FollowAsync(v, u);
        await _k.BlockAsync(v, blockedByMe);
        await _k.BlockAsync(blocksMe, v);
        await _k.RateAsync(blockedByMe, 31, 4);
        await _k.RateAsync(blocksMe, 32, 4);
        var ok = await _k.RateAsync(fine, 33, 4);
        // a follow activity pointing AT a member blocked with the viewer is excluded as well
        await _k.FollowAsync(fine, blockedByMe);
        var keys = FeedKit.Keys(await FeedKit.FeedAsync(c));
        Assert.Equal(new[] { $"rating:{ok}" }, keys);
    }

    // ------------------------------------------------------------------ sample / demo isolation
    [Fact]
    public async Task Sample_members_never_enter_the_real_feed_and_appear_only_in_the_labelled_demo_section()
    {
        var (c, v) = await _k.ViewerAsync("fd_demo_v");
        var sample = await _k.UserAsync("fd_demo_s", isPublic: true, isSample: true);
        var real = await _k.UserAsync("fd_demo_r");
        await _k.FollowAsync(v, sample);          // cannot happen through the API, but even a stray row must not leak
        await _k.FollowAsync(v, real);
        var sampleRating = await _k.RateAsync(sample, 41, 5, DateTime.UtcNow, sample: true);
        var sampleReview = await _k.ReviewAsync(sample, 42, "Fictional Film", "invented words");
        var realFollowsSample = await _k.FollowAsync(real, sample);
        var feed = await FeedKit.FeedAsync(c);

        Assert.Empty(FeedKit.Keys(feed));         // real followee did nothing visible except following a sample member
        Assert.DoesNotContain(FeedKit.Keys(feed), k => k == $"follow:{realFollowsSample}");
        var demo = FeedKit.DemoKeys(feed);
        Assert.Contains($"rating:{sampleRating}", demo);
        Assert.Contains($"review:{sampleReview}", demo);
        foreach (var d in feed.GetProperty("demo").EnumerateArray())
        {
            Assert.True(d.GetProperty("isSample").GetBoolean());
            Assert.False(d.GetProperty("canLike").GetBoolean());
            Assert.Equal(0, d.GetProperty("likeCount").GetInt32());
            Assert.NotEqual("follow", d.GetProperty("type").GetString());
        }
        Assert.True(feed.GetProperty("demo").GetArrayLength() <= 10);
        Assert.Equal(0, feed.GetProperty("total").GetInt32());   // demo rows are not counted in the real total
    }

    [Fact]
    public async Task The_demo_section_is_only_on_page_one_and_lists_the_newest_sample_activity()
    {
        var (c, _) = await _k.ViewerAsync("fd_demo_old_v");
        var sample = await _k.UserAsync("fd_demo_old_s", isPublic: true, isSample: true);
        var newer = await _k.RateAsync(sample, 44, 4, DateTime.UtcNow.AddSeconds(5), sample: true);
        var feed = await FeedKit.FeedAsync(c);
        Assert.Contains($"rating:{newer}", FeedKit.DemoKeys(feed));
        Assert.Empty(FeedKit.DemoKeys(await FeedKit.FeedAsync(c, 2)));
        Assert.Equal(0, feed.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Seeded_sample_data_fills_the_demo_section_even_though_it_is_older_than_the_window()
    {
        var (c, _) = await _k.ViewerAsync("fd_demo_seed_v");
        var feed = await FeedKit.FeedAsync(c);
        Assert.NotEmpty(FeedKit.DemoKeys(feed));
        Assert.Empty(FeedKit.Keys(feed));
    }

    [Fact]
    public async Task Demo_accounts_are_kept_out_of_the_real_feed()
    {
        var (c, v) = await _k.ViewerAsync("fd_acct_v");
        string demoId;
        using (var db = _k.Db())
        {
            var demo = await db.Users.SingleAsync(u => u.UserName == "mia_reels");
            demo.IsProfilePublic = true;
            demoId = demo.Id;
            await db.SaveChangesAsync();
        }
        await _k.FollowAsync(v, demoId);
        await _k.RateAsync(demoId, 45, 5);
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    // ------------------------------------------------------------------ live derivation
    [Fact]
    public async Task Removed_reviews_deleted_ratings_and_deleted_follows_disappear_and_an_edited_rating_moves_to_its_new_time()
    {
        var (c, v) = await _k.ViewerAsync("fd_live_v");
        var a = await _k.UserAsync("fd_live_a");
        await _k.FollowAsync(v, a);
        var t = await _k.UserAsync("fd_live_t");
        var rating = await _k.RateAsync(a, 51, 3, DateTime.UtcNow.AddHours(-5));
        var other = await _k.RateAsync(a, 52, 3, DateTime.UtcNow.AddHours(-4));
        var review = await _k.ReviewAsync(a, 53, "R", "text", DateTime.UtcNow.AddHours(-3));
        var follow = await _k.FollowAsync(a, t, DateTime.UtcNow.AddHours(-2));
        Assert.Equal(new[] { $"follow:{follow}", $"review:{review}", $"rating:{other}", $"rating:{rating}" }, FeedKit.Keys(await FeedKit.FeedAsync(c)));

        using (var db = _k.Db())    // edit: the rating changes and moves to the top
        {
            var r = await db.Ratings.SingleAsync(x => x.Id == rating);
            r.Stars = 5; r.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal($"rating:{rating}", FeedKit.Keys(feed)[0]);
        Assert.Equal(5, feed.GetProperty("items")[0].GetProperty("stars").GetDouble());

        using (var db = _k.Db())
        {
            (await db.Reviews.SingleAsync(x => x.Id == review)).IsRemoved = true;     // moderation removal
            db.Ratings.Remove(await db.Ratings.SingleAsync(x => x.Id == other));
            db.Follows.Remove(await db.Follows.SingleAsync(x => x.Id == follow));
            await db.SaveChangesAsync();
        }
        Assert.Equal(new[] { $"rating:{rating}" }, FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    [Fact]
    public async Task Watchlist_additions_never_appear()
    {
        var (c, v) = await _k.ViewerAsync("fd_wl_v");
        var other = await Api.UserAsync(_k.F, "fd_wl_a");
        string aId;
        using (var db = _k.Db())
        {
            var u = await db.Users.SingleAsync(x => x.UserName == "fd_wl_a");
            u.IsProfilePublic = true; aId = u.Id;
            await db.SaveChangesAsync();
        }
        await _k.FollowAsync(v, aId);
        Assert.Equal(HttpStatusCode.Created, (await Api.Add(other, "movie", 27205)).StatusCode);
        var feed = await FeedKit.FeedAsync(c);
        Assert.Empty(FeedKit.Keys(feed));
        Assert.Equal(0, feed.GetProperty("total").GetInt32());
        Assert.Equal(1, feed.GetProperty("followingCount").GetInt32());
    }

    [Fact]
    public async Task Following_and_unfollowing_through_the_api_changes_the_feed_immediately()
    {
        var (c, _) = await _k.ViewerAsync("fd_flip_v");
        var a = await _k.UserAsync("fd_flip_a");
        var id = await _k.RateAsync(a, 61, 4);
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(c, "fd_flip_a")).StatusCode);
        Assert.Equal(new[] { $"rating:{id}" }, FeedKit.Keys(await FeedKit.FeedAsync(c)));
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Unfollow(c, "fd_flip_a")).StatusCode);
        Assert.Empty(FeedKit.Keys(await FeedKit.FeedAsync(c)));
    }

    [Fact]
    public async Task The_follow_button_flag_turns_off_after_the_viewer_follows_the_target_through_the_existing_endpoint()
    {
        var (c, v) = await _k.ViewerAsync("fd_fb_v");
        var a = await _k.UserAsync("fd_fb_a");
        var t = await _k.UserAsync("fd_fb_t");
        await _k.FollowAsync(v, a);
        await _k.FollowAsync(a, t);
        Assert.True((await FeedKit.FeedAsync(c)).GetProperty("items")[0].GetProperty("canFollowTarget").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(c, "fd_fb_t")).StatusCode);
        Assert.False((await FeedKit.FeedAsync(c)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("type").GetString() == "follow").GetProperty("canFollowTarget").GetBoolean());
    }

    // ------------------------------------------------------------------ encoding
    [Fact]
    public async Task Markup_in_titles_and_review_text_is_carried_as_plain_text_and_the_page_and_script_never_use_innerHTML()
    {
        var (c, v) = await _k.ViewerAsync("fd_enc_v");
        var a = await _k.UserAsync("fd_enc_a");
        await _k.FollowAsync(v, a);
        await _k.ReviewAsync(a, 71, "<img src=x onerror=alert(1)>", "<script>alert('x')</script> & more");
        var item = (await FeedKit.FeedAsync(c)).GetProperty("items")[0];
        Assert.Equal("<img src=x onerror=alert(1)>", item.GetProperty("titleName").GetString());
        Assert.Equal("<script>alert('x')</script> & more", item.GetProperty("excerpt").GetString());

        var html = await c.GetStringAsync("/Feed");
        Assert.DoesNotContain("onerror", html);
        var js = await c.GetStringAsync("/js/feed.js");
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("insertAdjacentHTML", js);
        Assert.Contains("textContent", js);
        Assert.Contains("MTC.api", js);
    }
}
