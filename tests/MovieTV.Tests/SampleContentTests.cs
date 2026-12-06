using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Feed;

namespace MovieTV.Tests;

/// <summary>The invented sample ratings, reviews and Feed activity: visible and labelled in demo mode, and never part of anything real.</summary>
public class SampleContentTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly FeedKit _k;
    public SampleContentTests(AppFactory f) { _f = f; _k = new FeedKit(f); }

    private static List<JsonElement> Items(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().ToList();

    [Theory]
    [InlineData("movie", 771)] [InlineData("movie", 238)] [InlineData("movie", 155)] [InlineData("movie", 105)]
    [InlineData("tv", 1416)] [InlineData("tv", 2316)] [InlineData("tv", 136315)] [InlineData("tv", 95480)]
    public async Task Film_and_series_pages_get_labelled_sample_ratings_and_reviews_that_count_towards_nothing(string type, int id)
    {
        var page = await Community.Get(_f.NewClient(), type, id);
        var samples = page.GetProperty("samples");
        var entries = Items(samples, "entries");
        Assert.NotEmpty(entries);
        Assert.Contains(entries, e => e.GetProperty("text").ValueKind == JsonValueKind.String && e.GetProperty("rating").ValueKind == JsonValueKind.Number);
        Assert.All(entries, e => { Assert.False(string.IsNullOrWhiteSpace(e.GetProperty("userName").GetString())); Assert.True(e.GetProperty("createdUtc").GetDateTime() < DateTime.UtcNow); });
        Assert.InRange(samples.GetProperty("average").GetDouble(), 0.5, 5);
        Assert.Equal(0, page.GetProperty("reviewCount").GetInt32());                           // not a member review
        var community = page.GetProperty("community");
        Assert.Equal(0, community.GetProperty("count").GetInt32()); Assert.Equal(0, community.GetProperty("sampleCount").GetInt32());
    }

    [Theory]
    [InlineData("movie", 157336)] [InlineData("tv", 1396)]
    public async Task The_titles_with_seeded_sample_reviews_keep_showing_them_once(string type, int id)
    {
        var page = await Community.Get(_f.NewClient(), type, id);
        Assert.Contains(Items(page, "reviews"), r => r.GetProperty("author").GetProperty("isSample").GetBoolean());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("samples").ValueKind);               // not repeated in a second block
    }

    [Fact]
    public async Task The_feed_is_full_for_a_member_with_no_real_activity_and_the_real_feed_stays_empty()
    {
        var (c, _) = await _k.ViewerAsync("sample_viewer");
        var feed = await FeedKit.FeedAsync(c);
        Assert.Empty(Items(feed, "items")); Assert.Equal(0, feed.GetProperty("total").GetInt32());
        var samples = Items(feed, "samples");
        Assert.True(samples.Count >= FeedShowcase.CommunityCount);
        Assert.Equal(new[] { "comment", "discovery", "rating", "review" }, samples.Select(s => s.GetProperty("type").GetString()!).Distinct().Order());
        Assert.True(samples.Select(s => s.GetProperty("actorName").GetString()).Distinct().Count() >= 8);
        Assert.True(samples.Select(s => s.GetProperty("titleName").GetString()).Distinct().Count() >= 15);
        var dates = samples.Select(s => s.GetProperty("whenUtc").GetDateTime()).ToList();
        Assert.Equal(dates.OrderByDescending(d => d), dates);
        Assert.True(dates.Select(d => d.Date).Distinct().Count() >= 10);
        Assert.All(dates, d => Assert.True(d <= DateTime.UtcNow));
        Assert.All(samples, s => { Assert.Equal("Sample / Demo", s.GetProperty("label").GetString()); Assert.Contains("Invented", s.GetProperty("disclaimer").GetString()); });
        var keys = samples.Select(s => s.GetProperty("key").GetString()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Equal(keys, Items(await FeedKit.FeedAsync(c), "samples").Select(s => s.GetProperty("key").GetString()));   // the same on every load
        Assert.Empty(Items(await FeedKit.FeedAsync(c, 2), "samples"));
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SendAsync(c, HttpMethod.Post, "/api/feed/likes/" + keys[0], new { })).StatusCode);
    }

    [Fact]
    public async Task Sample_content_is_never_stored_followed_or_matched_and_real_activity_is_unchanged()
    {
        var (c, viewer) = await _k.ViewerAsync("sample_real");
        var friend = await _k.UserAsync("sample_friend");
        await _k.FollowAsync(viewer, friend);
        var real = $"rating:{await _k.RateAsync(friend, 771, 4)}";
        async Task<(int, int, int)> Counts() { using var db = _k.Db(); return (await db.Users.CountAsync(), await db.Ratings.CountAsync(), await db.Reviews.CountAsync()); }
        var before = await Counts();

        var feed = await FeedKit.FeedAsync(c);
        Assert.Equal(new[] { real }, FeedKit.Keys(feed));
        var page = await Community.Get(c, "movie", 771);
        Assert.Equal(1, page.GetProperty("community").GetProperty("count").GetInt32());
        Assert.Equal(4, page.GetProperty("community").GetProperty("average").GetDouble());    // the one real rating only
        await Community.Get(c, "movie", 771);
        Assert.Equal(before, await Counts());                                                   // reading adds nothing

        var names = ShowcaseTitleContent.All.Select(e => e.UserName).Distinct().ToList();
        using (var db = _k.Db()) Assert.False(await db.Users.AnyAsync(u => names.Contains(u.UserName!)));
        Assert.Equal(HttpStatusCode.NotFound, (await Api.SendAsync(c, HttpMethod.Post, "/api/follow/" + names[0], new { })).StatusCode);
        var matches = await c.GetStringAsync("/api/matches");
        Assert.All(names, n => Assert.DoesNotContain(n, matches));
    }

    [Fact]
    public void The_content_is_deterministic_uses_only_invented_names_and_names_no_public_figure()
    {
        var all = ShowcaseTitleContent.All;
        var seeded = SampleCommunityData.Members.Concat(FictionalCharacterData.Members).Select(m => m.UserName).ToHashSet();
        Assert.DoesNotContain(all, e => seeded.Contains(e.UserName));
        Assert.Equal(all.Count, all.Select(e => e.Index).Distinct().Count());
        Assert.Equal(all.Count(e => e.Text is not null), all.Where(e => e.Text is not null).Select(e => e.Text).Distinct().Count());   // no repeated placeholder text
        Assert.True(all.Where(e => e.Media == MediaType.Movie).Select(e => e.TmdbId).Distinct().Count() >= 10);
        Assert.True(all.Where(e => e.Media == MediaType.Tv).Select(e => e.TmdbId).Distinct().Count() >= 10);
        Assert.True(all.Where(e => e.Stars is not null).Select(e => e.Stars).Distinct().Count() >= 5);
        var everything = string.Join(' ', all.Select(e => $"{e.UserName} {e.Title} {e.Text}"));
        foreach (var name in new[] { "Trump", "Epstein", "Putin", "Erdo", "Kim Jong" }) Assert.DoesNotContain(name, everything, StringComparison.OrdinalIgnoreCase);
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(ShowcaseTitleContent.Recent(now, 20), ShowcaseTitleContent.Recent(now.AddHours(5), 20));
    }

    [Fact]
    public async Task Without_demo_mode_there_is_no_sample_content()
    {
        using var f = new DemoOffAppFactory();
        Assert.Equal(JsonValueKind.Null, (await Community.Get(f.NewClient(), "movie", 771)).GetProperty("samples").ValueKind);
        var c = await Api.UserAsync(f, "sample_prod");
        Assert.Empty(Items(await FeedKit.FeedAsync(c), "samples"));
    }
}
