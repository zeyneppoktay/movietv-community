using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Controllers.Api;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>Seeding helpers for the matching tests. Titles are the sample catalog's, so their names resolve without TMDB.</summary>
internal static class MatchingKit
{
    public const int Inception = 27205, Interstellar = 157336, Parasite = 496243, Shawshank = 278, Spirited = 129, InsideOut = 150540;
    public const int BreakingBad = 1396, StrangerThings = 66732;

    public sealed record R(int Id, double Stars, MediaType Type = MediaType.Movie);
    public static R Movie(int id, double stars) => new(id, stars);
    public static R Tv(int id, double stars) => new(id, stars, MediaType.Tv);

    private static int _n;
    public static string Uniq(string prefix) => $"{prefix}{Interlocked.Increment(ref _n)}_{Guid.NewGuid():N}"[..Math.Min(30, prefix.Length + 12)];

    public static AppDbContext Db(AppFactory f) { _ = f.Services; return new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(f.ConnectionString).Options); }

    public static async Task<string> AddMember(AppFactory f, string name, bool isPublic, bool optIn, bool sample = false, params R[] ratings)
    {
        using var db = Db(f);
        var u = new ApplicationUser
        {
            Id = Guid.NewGuid().ToString("N"), UserName = name, NormalizedUserName = name.ToUpperInvariant(), DisplayName = "Name " + name,
            IsProfilePublic = isPublic, ShowInSimilarity = optIn, IsSample = sample,
        };
        db.Users.Add(u);
        foreach (var r in ratings) db.Ratings.Add(new Rating { UserId = u.Id, TmdbId = r.Id, MediaType = r.Type, Stars = r.Stars, IsSample = sample });
        await db.SaveChangesAsync();
        return u.Id;
    }

    /// <summary>A signed-in (cookie) real member.</summary>
    public static async Task<(HttpClient Client, string Id)> Viewer(AppFactory f, string name, bool isPublic, bool optIn, params R[] ratings)
    {
        var c = await Api.UserAsync(f, name);
        using var db = Db(f);
        var u = await db.Users.SingleAsync(x => x.UserName == name);
        u.IsProfilePublic = isPublic; u.ShowInSimilarity = optIn;
        foreach (var r in ratings) db.Ratings.Add(new Rating { UserId = u.Id, TmdbId = r.Id, MediaType = r.Type, Stars = r.Stars });
        await db.SaveChangesAsync();
        return (c, u.Id);
    }

    public static async Task SetStars(AppFactory f, string userId, int tmdbId, double stars, MediaType type = MediaType.Movie)
    {
        using var db = Db(f);
        var r = await db.Ratings.SingleAsync(x => x.UserId == userId && x.TmdbId == tmdbId && x.MediaType == type);
        r.Stars = stars; r.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public static async Task Block(AppFactory f, string blockerId, string blockedId)
    {
        using var db = Db(f);
        db.MemberBlocks.Add(new MemberBlock { BlockerId = blockerId, BlockedId = blockedId });
        await db.SaveChangesAsync();
    }

    public static async Task<JsonElement> List(HttpClient c, string query = "?pageSize=50") => await c.GetFromJsonAsync<JsonElement>("/api/matches" + query);

    public static string[] Names(JsonElement array) => array.EnumerateArray().Select(m => m.GetProperty("userName").GetString()!).ToArray();

    /// <summary>Every JSON property name in the tree (to prove no star / rating field exists anywhere).</summary>
    public static IEnumerable<string> PropertyNames(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject()) { yield return p.Name; foreach (var n in PropertyNames(p.Value)) yield return n; }
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray()) foreach (var n in PropertyNames(i)) yield return n;
    }

    /// <summary>A body with the per-request antiforgery meta token removed, so two 404 pages can be compared byte for byte.</summary>
    public static string Stable(string s) => System.Text.RegularExpressions.Regex.Replace(s, "<meta name=\"request-verification-token\"[^>]*>", "");
}

public class MatchesApiTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public MatchesApiTests(AppFactory f) => _f = f;

    // The viewer's ratings used by most tests: 5, 4, 2 on three titles (centred 2, 1, -1).
    private static MatchingKit.R[] Mine() => [MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Parasite, 2)];

    // ------------------------------------------------------------------ authentication and transport
    [Fact]
    public async Task Anonymous_visitors_get_401_from_both_endpoints_and_are_redirected_from_the_page()
    {
        var c = _f.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/matches")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/matches/someone")).StatusCode);
        var page = await c.GetAsync("/Matches");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/Account/Login", page.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Responses_are_never_cached_and_the_controller_is_rate_limited_and_requires_login()
    {
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqnc"), true, true, Mine());
        foreach (var url in new[] { "/api/matches", "/api/matches/nobody_here" })
            Assert.Contains("no-store", (await c.GetAsync(url)).Headers.CacheControl!.ToString());
        var t = typeof(MatchesApiController);
        Assert.NotNull(t.GetCustomAttribute<EnableRateLimitingAttribute>());
        Assert.Equal("api", t.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
        Assert.NotNull(t.GetCustomAttribute<AuthorizeAttribute>());
    }

    [Fact]
    public async Task The_endpoints_only_read_so_unsafe_methods_without_the_antiforgery_header_are_rejected()
    {
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqaf"), true, true, Mine());
        foreach (var m in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            var res = await c.SendAsync(new HttpRequestMessage(m, "/api/matches") { Content = JsonContent.Create(new { }) });
            Assert.False(res.IsSuccessStatusCode);                                  // global antiforgery filter (400) or no such route (405)
            Assert.True(res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.MethodNotAllowed);
        }
    }

    [Fact]
    public async Task The_viewer_comes_only_from_the_cookie_never_from_the_request()
    {
        var other = MatchingKit.Uniq("mqck_o");
        await MatchingKit.AddMember(_f, other, true, true, false, Mine());
        var (alice, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqck_a"), true, true, Mine());
        var (bob, bobId) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqck_b"), true, false);   // bob has not opted in

        // Whatever is in the query string or headers, the answer is about the signed-in member.
        var asBob = await MatchingKit.List(bob, $"?userId={bobId}&viewerId=anything");
        Assert.False(asBob.GetProperty("viewerEligible").GetBoolean());
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/matches?userId=" + bobId);
        req.Headers.Add("X-User-Id", bobId);
        var asAlice = await (await alice.SendAsync(req)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(asAlice.GetProperty("viewerEligible").GetBoolean());
        Assert.Contains(other, MatchingKit.Names(asAlice.GetProperty("matches")));
    }

    // ------------------------------------------------------------------ the formula end to end
    [Fact]
    public async Task Three_shared_titles_give_a_percentage_computed_from_the_shared_formula()
    {
        var other = MatchingKit.Uniq("mqf3");
        // Viewer 5, 4, 2 vs other 4, 3, 1: cosine 4/sqrt(30) = 0.7303, times 3/5 = 0.4382 -> 44 %.
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 4), MatchingKit.Movie(MatchingKit.Interstellar, 3), MatchingKit.Movie(MatchingKit.Parasite, 1));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqf3v"), true, true, Mine());

        var json = await MatchingKit.List(c);
        var m = json.GetProperty("matches").EnumerateArray().Single(x => x.GetProperty("userName").GetString() == other);
        Assert.Equal(44, m.GetProperty("percent").GetInt32());
        Assert.Equal("44%", m.GetProperty("label").GetString());
        Assert.Equal(3, m.GetProperty("sharedCount").GetInt32());
        Assert.Equal("You both rated 3 titles.", m.GetProperty("explanation").GetString());
        Assert.False(m.GetProperty("isSample").GetBoolean());

        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other);
        Assert.Equal(44, one.GetProperty("percent").GetInt32());
    }

    [Fact]
    public async Task Two_shared_titles_are_not_enough_but_three_are()
    {
        var two = MatchingKit.Uniq("mqt2"); var three = MatchingKit.Uniq("mqt3");
        await MatchingKit.AddMember(_f, two, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Spirited, 5));
        await MatchingKit.AddMember(_f, three, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Parasite, 2));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqt23v"), true, true, Mine());

        var names = MatchingKit.Names((await MatchingKit.List(c)).GetProperty("matches"));
        Assert.DoesNotContain(two, names);                       // 2 shared: no number, so not in the ranked list
        Assert.Contains(three, names);

        var lone = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + two);
        Assert.Equal(JsonValueKind.Null, lone.GetProperty("percent").ValueKind);
        Assert.Equal("Not enough data", lone.GetProperty("label").GetString());
        Assert.Equal(2, lone.GetProperty("sharedCount").GetInt32());

        var ok = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + three);
        Assert.Equal(60, ok.GetProperty("percent").GetInt32());   // identical on 3 titles: capped at 3/5
    }

    [Fact]
    public async Task A_pair_with_only_neutral_overlap_has_no_number_even_with_many_shared_titles()
    {
        var other = MatchingKit.Uniq("mqz");
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 3), MatchingKit.Movie(MatchingKit.Interstellar, 3), MatchingKit.Movie(MatchingKit.Parasite, 3));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqzv"), true, true, Mine());
        Assert.DoesNotContain(other, MatchingKit.Names((await MatchingKit.List(c)).GetProperty("matches")));
        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other);
        Assert.Equal(JsonValueKind.Null, one.GetProperty("percent").ValueKind);
        Assert.Equal("Not enough data", one.GetProperty("label").GetString());
    }

    [Fact]
    public async Task Opposite_taste_displays_zero_percent()
    {
        var other = MatchingKit.Uniq("mqopp");
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 1), MatchingKit.Movie(MatchingKit.Interstellar, 2), MatchingKit.Movie(MatchingKit.Parasite, 5));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqoppv"), true, true, Mine());
        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other);
        Assert.Equal(0, one.GetProperty("percent").GetInt32());
        Assert.Equal("0%", one.GetProperty("label").GetString());
    }

    [Fact]
    public async Task Changing_a_rating_changes_the_percentage_because_it_is_computed_at_read_time()
    {
        var other = MatchingKit.Uniq("mqchg");
        var otherId = await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 4), MatchingKit.Movie(MatchingKit.Interstellar, 3), MatchingKit.Movie(MatchingKit.Parasite, 1));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqchgv"), true, true, Mine());
        Assert.Equal(44, (await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other)).GetProperty("percent").GetInt32());

        await MatchingKit.SetStars(_f, otherId, MatchingKit.Inception, 5);
        await MatchingKit.SetStars(_f, otherId, MatchingKit.Interstellar, 4);
        await MatchingKit.SetStars(_f, otherId, MatchingKit.Parasite, 2);
        Assert.Equal(60, (await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other)).GetProperty("percent").GetInt32());
    }

    [Fact]
    public async Task The_same_tmdb_id_with_another_media_type_is_a_different_title()
    {
        var other = MatchingKit.Uniq("mqmt");
        // Same ids, but TV: shares nothing with the viewer's movies.
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Tv(MatchingKit.Inception, 5), MatchingKit.Tv(MatchingKit.Interstellar, 4), MatchingKit.Tv(MatchingKit.Parasite, 2));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqmtv"), true, true, Mine());
        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other);
        Assert.Equal(0, one.GetProperty("sharedCount").GetInt32());
        Assert.Equal("Not enough data", one.GetProperty("label").GetString());
    }

    // ------------------------------------------------------------------ consent and visibility
    [Fact]
    public async Task Only_public_opted_in_real_members_are_matched_and_nobody_else_is_revealed()
    {
        var ratings = Mine();
        var good = MatchingKit.Uniq("mqcm_good"); var noOptIn = MatchingKit.Uniq("mqcm_off");
        var priv = MatchingKit.Uniq("mqcm_priv"); var sampleOther = MatchingKit.Uniq("mqcm_demo");
        await MatchingKit.AddMember(_f, good, true, true, false, ratings);
        await MatchingKit.AddMember(_f, noOptIn, true, false, false, ratings);          // public, did not opt in
        await MatchingKit.AddMember(_f, priv, false, true, false, ratings);             // opt-in flag set but profile private
        await MatchingKit.AddMember(_f, sampleOther, true, true, true, ratings);        // fictional sample member
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqcmv"), true, true, ratings);

        var json = await MatchingKit.List(c);
        var real = MatchingKit.Names(json.GetProperty("matches"));
        Assert.Contains(good, real);
        Assert.DoesNotContain(noOptIn, real); Assert.DoesNotContain(priv, real); Assert.DoesNotContain(sampleOther, real);
        var body = json.GetRawText();
        Assert.DoesNotContain(noOptIn, body); Assert.DoesNotContain(priv, body);   // not hinted at anywhere

        foreach (var hidden in new[] { noOptIn, priv })
        {
            var res = await c.GetAsync("/api/matches/" + hidden);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/matches/" + good)).StatusCode);
    }

    [Fact]
    public async Task A_viewer_who_has_not_opted_in_sees_a_prompt_and_no_matches_at_all()
    {
        var ratings = Mine();
        await MatchingKit.AddMember(_f, MatchingKit.Uniq("mqvo_other"), true, true, false, ratings);
        await MatchingKit.AddMember(_f, MatchingKit.Uniq("mqvo_demo"), true, true, true, ratings);
        var (publicNoOptIn, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqvo_a"), true, false, ratings);
        var (optInButPrivate, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqvo_b"), false, true, ratings);

        foreach (var c in new[] { publicNoOptIn, optInButPrivate })
        {
            var json = await MatchingKit.List(c);
            Assert.False(json.GetProperty("viewerEligible").GetBoolean());
            Assert.Equal("/Profile/Settings", json.GetProperty("settingsUrl").GetString());
            Assert.Equal(0, json.GetProperty("matches").GetArrayLength());
            Assert.Equal(0, json.GetProperty("demo").GetProperty("matches").GetArrayLength());
            Assert.Equal(0, json.GetProperty("total").GetInt32());

            var one = await c.GetAsync("/api/matches/someone_else");
            Assert.Equal(HttpStatusCode.Forbidden, one.StatusCode);                 // says something only about the viewer's own setting
            Assert.Equal("/Profile/Settings", (await one.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("settingsUrl").GetString());
        }
    }

    [Fact]
    public async Task Members_blocked_in_either_direction_are_excluded()
    {
        var ratings = Mine();
        var blockedByMe = MatchingKit.Uniq("mqbl_a"); var blocksMe = MatchingKit.Uniq("mqbl_b"); var fine = MatchingKit.Uniq("mqbl_c");
        var idA = await MatchingKit.AddMember(_f, blockedByMe, true, true, false, ratings);
        var idB = await MatchingKit.AddMember(_f, blocksMe, true, true, false, ratings);
        await MatchingKit.AddMember(_f, fine, true, true, false, ratings);
        var (c, me) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqblv"), true, true, ratings);
        await MatchingKit.Block(_f, me, idA);
        await MatchingKit.Block(_f, idB, me);

        var names = MatchingKit.Names((await MatchingKit.List(c)).GetProperty("matches"));
        Assert.Contains(fine, names);
        Assert.DoesNotContain(blockedByMe, names); Assert.DoesNotContain(blocksMe, names);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/matches/" + blockedByMe)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/matches/" + blocksMe)).StatusCode);
    }

    // ------------------------------------------------------------------ demo community
    [Fact]
    public async Task Sample_members_are_kept_out_of_the_real_list_and_shown_in_a_separate_labelled_demo_section()
    {
        var ratings = Mine();
        var real = MatchingKit.Uniq("mqdm_real"); var demo = MatchingKit.Uniq("mqdm_demo");
        await MatchingKit.AddMember(_f, real, true, true, false, ratings);
        await MatchingKit.AddMember(_f, demo, true, false, true, ratings);               // sample members count as opted in by definition
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqdmv"), true, true, ratings);

        var json = await MatchingKit.List(c);
        Assert.Contains(real, MatchingKit.Names(json.GetProperty("matches")));
        Assert.DoesNotContain(demo, MatchingKit.Names(json.GetProperty("matches")));
        Assert.Equal("Demo community (fictional)", json.GetProperty("demo").GetProperty("label").GetString());
        var d = json.GetProperty("demo").GetProperty("matches").EnumerateArray().Single(x => x.GetProperty("userName").GetString() == demo);
        Assert.True(d.GetProperty("isSample").GetBoolean());
        Assert.Equal(60, d.GetProperty("percent").GetInt32());
        Assert.All(json.GetProperty("demo").GetProperty("matches").EnumerateArray(), x => Assert.True(x.GetProperty("isSample").GetBoolean()));
        Assert.DoesNotContain(real, MatchingKit.Names(json.GetProperty("demo").GetProperty("matches")));

        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + demo);        // a sample target can be compared (demo data)
        Assert.True(one.GetProperty("isSample").GetBoolean());
    }

    [Fact]
    public async Task A_sample_member_never_appears_in_a_real_members_real_matches_even_with_identical_ratings()
    {
        var ratings = Mine();
        var demo = MatchingKit.Uniq("mqsx");
        await MatchingKit.AddMember(_f, demo, true, true, true, ratings);
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqsxv"), true, true, ratings);
        var json = await MatchingKit.List(c);
        Assert.DoesNotContain(demo, MatchingKit.Names(json.GetProperty("matches")));
        Assert.Equal(json.GetProperty("total").GetInt32(), json.GetProperty("matches").GetArrayLength());
    }

    // ------------------------------------------------------------------ shared titles, no stars
    [Fact]
    public async Task Shared_titles_are_named_and_linked_and_no_star_value_appears_anywhere()
    {
        var other = MatchingKit.Uniq("mqnos");
        await MatchingKit.AddMember(_f, other, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 4.5), MatchingKit.Movie(MatchingKit.Interstellar, 3.5), MatchingKit.Tv(MatchingKit.BreakingBad, 1.5), MatchingKit.Movie(MatchingKit.Parasite, 2.5));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqnosv"), true, true,
            MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4.5), MatchingKit.Tv(MatchingKit.BreakingBad, 1), MatchingKit.Movie(MatchingKit.Parasite, 2));

        var list = await MatchingKit.List(c);
        var one = await c.GetFromJsonAsync<JsonElement>("/api/matches/" + other);
        var m = list.GetProperty("matches").EnumerateArray().Single(x => x.GetProperty("userName").GetString() == other);
        Assert.Equal(4, m.GetProperty("sharedCount").GetInt32());
        var titles = m.GetProperty("sharedTitles").EnumerateArray().Select(t => t.GetProperty("title").GetString()).ToList();
        Assert.Contains("Inception", titles); Assert.Contains("Interstellar", titles); Assert.Contains("Breaking Bad", titles); Assert.Contains("Parasite", titles);
        var tv = m.GetProperty("sharedTitles").EnumerateArray().Single(t => t.GetProperty("title").GetString() == "Breaking Bad");
        Assert.Equal("tv", tv.GetProperty("mediaType").GetString());
        Assert.Equal("/title/tv/1396", tv.GetProperty("url").GetString());
        Assert.Equal(titles.Count, one.GetProperty("sharedTitles").GetArrayLength());

        foreach (var json in new[] { list, one })
        {
            Assert.DoesNotContain(MatchingKit.PropertyNames(json), n => n.Contains("star", StringComparison.OrdinalIgnoreCase) || n.Contains("rating", StringComparison.OrdinalIgnoreCase) || n.Contains("score", StringComparison.OrdinalIgnoreCase));
        }
        // Each member's shared-title object has exactly these fields and nothing more.
        Assert.Equal(new[] { "mediaType", "title", "tmdbId", "url" }, tv.EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task The_list_shows_at_most_five_shared_titles_but_reports_the_real_count()
    {
        var all = new[] { MatchingKit.Movie(MatchingKit.Inception, 5), MatchingKit.Movie(MatchingKit.Interstellar, 4), MatchingKit.Movie(MatchingKit.Parasite, 2),
            MatchingKit.Movie(MatchingKit.Shawshank, 5), MatchingKit.Movie(MatchingKit.Spirited, 1), MatchingKit.Movie(MatchingKit.InsideOut, 4), MatchingKit.Tv(MatchingKit.BreakingBad, 2) };
        var other = MatchingKit.Uniq("mqcap");
        await MatchingKit.AddMember(_f, other, true, true, false, all);
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqcapv"), true, true, all);
        var m = (await MatchingKit.List(c)).GetProperty("matches").EnumerateArray().Single(x => x.GetProperty("userName").GetString() == other);
        Assert.Equal(7, m.GetProperty("sharedCount").GetInt32());
        Assert.Equal(5, m.GetProperty("sharedTitles").GetArrayLength());
        Assert.Equal(78, m.GetProperty("percent").GetInt32());                    // identical ratings, n = 7: 7/9 = 0.7778
    }

    // ------------------------------------------------------------------ sorting and paging
    [Fact]
    public async Task Matches_are_sorted_by_percentage_then_name_and_paged()
    {
        var tag = MatchingKit.Uniq("mqsp");
        // Percentages against the viewer (5, 4, 2): identical -> 60 ; 4,3,1 -> 44 ; 1,2,5 -> 0.
        var best1 = tag + "_a"; var best2 = tag + "_b"; var mid = tag + "_c"; var worst = tag + "_d";
        await MatchingKit.AddMember(_f, worst, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 1), MatchingKit.Movie(MatchingKit.Interstellar, 2), MatchingKit.Movie(MatchingKit.Parasite, 5));
        await MatchingKit.AddMember(_f, mid, true, true, false, MatchingKit.Movie(MatchingKit.Inception, 4), MatchingKit.Movie(MatchingKit.Interstellar, 3), MatchingKit.Movie(MatchingKit.Parasite, 1));
        await MatchingKit.AddMember(_f, best2, true, true, false, Mine());
        await MatchingKit.AddMember(_f, best1, true, true, false, Mine());
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqspv"), true, true, Mine());

        var all = MatchingKit.Names((await MatchingKit.List(c, "?pageSize=50")).GetProperty("matches")).Where(n => n.StartsWith(tag)).ToArray();
        Assert.Equal(new[] { best1, best2, mid, worst }, all);                      // 60, 60 (by name), 44, 0

        var first = await MatchingKit.List(c, "?page=1&pageSize=2");
        var second = await MatchingKit.List(c, "?page=2&pageSize=2");
        Assert.Equal(2, first.GetProperty("matches").GetArrayLength());
        Assert.Equal(first.GetProperty("total").GetInt32(), second.GetProperty("total").GetInt32());
        Assert.Empty(MatchingKit.Names(first.GetProperty("matches")).Intersect(MatchingKit.Names(second.GetProperty("matches"))));
        var past = await MatchingKit.List(c, "?page=9999&pageSize=2");
        Assert.Equal(0, past.GetProperty("matches").GetArrayLength());
        var clamped = await MatchingKit.List(c, "?page=-3&pageSize=100000");
        Assert.Equal(1, clamped.GetProperty("page").GetInt32());
        Assert.Equal(50, clamped.GetProperty("pageSize").GetInt32());
    }

    // ------------------------------------------------------------------ single member lookups
    [Fact]
    public async Task Unknown_private_not_opted_in_self_and_malformed_targets_all_answer_the_same_404()
    {
        var priv = MatchingKit.Uniq("mqnf_p"); var off = MatchingKit.Uniq("mqnf_o");
        await MatchingKit.AddMember(_f, priv, false, true, false, Mine());
        await MatchingKit.AddMember(_f, off, true, false, false, Mine());
        var viewerName = MatchingKit.Uniq("mqnf_v");
        var (c, _) = await MatchingKit.Viewer(_f, viewerName, true, true, Mine());

        var bodies = new List<string>();
        foreach (var target in new[] { "no_such_member_xyz", priv, off, viewerName, "bad%20name", new string('a', 300) })
        {
            var res = await c.GetAsync("/api/matches/" + target);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            bodies.Add(await res.Content.ReadAsStringAsync());
        }
        Assert.Single(bodies.Distinct());                                           // byte-identical, so existence is not revealed
        Assert.DoesNotContain("Exception", bodies[0]);
    }

    [Fact]
    public async Task User_names_are_matched_case_insensitively()
    {
        var other = MatchingKit.Uniq("MqCase");
        await MatchingKit.AddMember(_f, other, true, true, false, Mine());
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("mqcasev"), true, true, Mine());
        var res = await c.GetAsync("/api/matches/" + other.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(other, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userName").GetString());
    }
}
