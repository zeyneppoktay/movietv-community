using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;
using Xunit.Abstractions;

namespace MovieTV.Tests;

// ---------------------------------------------------------------------------------------------------------------------------
// 4 (unit level): every checkable claim in an explanation is compared with the request's own data
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedClaimGuardTests
{
    private static readonly MediaType M = MediaType.Movie;

    private static TasteProfileInput Taste() => AiFx.Profile(new[]
    {
        AiFx.Sig(90, M, "Drama One", 5, false, false, "Drama"), AiFx.Sig(91, M, "Crime Drama", 4.5, false, false, "Drama", "Crime"),
        AiFx.Sig(92, M, "Watched Only", null, true, false, "Drama"),
    });

    private static async Task<IReadOnlyList<int>> Run(string explanation, CollaborativeHint? hint = null)
    {
        var p = new FaultyProvider();
        p.Personal = _ => new PersonalizedResponse(new("X", false, "X"), new TasteSummary(3, true, new[] { "Drama" }),
            new[] { new AiRecommendation(1, M, 70, explanation, new[] { "Drama" }) }, null);
        var req = new PersonalizedRequest(Taste(), new[] { AiFx.Mk(1, M, "Candidate One", 7, "Drama") }, 5, hint is null ? null : new[] { hint });
        return (await new GuardedAIService(p).RecommendForUserAsync(req)).Recommendations.Select(r => r.TmdbId).ToList();
    }

    private static readonly CollaborativeHint Two = new(1, M, 2, 0.6, 0);      // two real members

    [Theory]
    [InlineData("2 members with similar ratings liked it.", true)]
    [InlineData("2 similar users loved it.", true)]
    [InlineData("3 members with similar ratings liked it.", false)]             // the data says 2
    [InlineData("12 other people with similar ratings liked it.", false)]
    [InlineData("Members with similar ratings liked it.", true)]                // no number: nothing to contradict
    public async Task A_stated_head_count_must_equal_the_real_number_of_supporters(string text, bool kept)
    {
        Assert.Equal(kept, (await Run(text, Two)).Count == 1);
    }

    [Fact]
    public async Task A_head_count_without_any_hint_is_removed()
    {
        Assert.Empty(await Run("5 members liked it."));
    }

    [Theory]
    [InlineData("Like “Drama One”, which you rated 5.0 out of 5.", true)]
    [InlineData("Like \"Drama One\", which you rated 5 out of 5.", true)]       // straight quotes are checked too
    [InlineData("Like “Crime Drama”, which you rated 4.5 out of 5.", true)]
    [InlineData("Like “drama one”, which you rated 5.0 out of 5.", true)]       // case-insensitive
    [InlineData("Like “Drama One”, which you rated 4.0 out of 5.", false)]      // they gave 5
    [InlineData("Like “Watched Only”, which you rated 5.0 out of 5.", false)]   // they never rated it
    [InlineData("Like “Never Seen It”, which you rated 5.0 out of 5.", false)]  // not in their history
    [InlineData("Like “Never Seen It”.", false)]                                 // quoting an unknown title at all
    [InlineData("Like “Candidate One” itself.", true)]                           // the recommended title's own name is fine
    [InlineData("A calm drama.", true)]
    public async Task Quoted_titles_and_star_ratings_must_match_what_the_member_really_did(string text, bool kept)
    {
        Assert.Equal(kept, (await Run(text)).Count == 1);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 6: ranking, score range and duplicate handling
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedRankingReviewTests
{
    private static readonly MockAIService Mock = new();
    private static readonly MediaType M = MediaType.Movie;

    private static TasteProfileInput Taste(double dramaStars) => AiFx.Profile(new[]
    {
        AiFx.Sig(90, M, "Drama One", dramaStars, false, false, "Drama"),
        AiFx.Sig(91, M, "Crime One", 4, false, false, "Crime"),
        AiFx.Sig(92, M, "Comedy One", 3.5, false, false, "Comedy"),
    });

    [Fact]
    public async Task Liking_a_genre_more_raises_the_score_of_titles_in_it()
    {
        var pool = new[] { AiFx.Mk(1, M, "Drama Alpha", 7.5, "Drama"), AiFx.Mk(2, M, "Crime Alpha", 7.5, "Crime") };
        int Score(double stars, int id) => Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(stars), pool, 10)).Result.Recommendations.Single(r => r.TmdbId == id).MatchScore;
        Assert.True(Score(5, 1) > Score(3.5, 1));                                   // loved it more: the drama scores higher
    }

    [Fact]
    public async Task Scores_always_stay_between_0_and_100_even_for_extreme_input()
    {
        var all5 = AiFx.Profile(Enumerable.Range(1, 12).Select(i => AiFx.Sig(i, M, "T" + i, 5, false, true, "Drama", "Crime", "Thriller")).ToArray(), favorites: new[] { "Drama", "Crime", "Thriller" });
        var pool = Enumerable.Range(100, 30).Select(i => new TitleSummary
        {
            TmdbId = i, MediaType = M, Title = "C" + i, VoteAverage = i % 2 == 0 ? 10.0 : 0.0, VoteCount = 50_000, Genres = new[] { "Drama", "Crime", "Thriller" },
        }).ToList();                                                                  // the best and the worst possible TMDB score, both with many votes
        var hints = pool.Select(c => new CollaborativeHint(c.TmdbId, c.MediaType, 500, 1.0, 0)).ToList();
        var r = await Mock.RecommendForUserAsync(new PersonalizedRequest(all5, pool, 20, hints));
        Assert.All(r.Recommendations, x => Assert.InRange(x.MatchScore, 0, 100));
        Assert.True(r.Recommendations[0].MatchScore > r.Recommendations[^1].MatchScore);   // quality still separates otherwise identical titles
    }

    [Fact]
    public async Task Equal_titles_are_ordered_by_a_fixed_rule_so_the_page_never_reshuffles()
    {
        var pool = Enumerable.Range(1, 5).Select(i => AiFx.Mk(10 - i, M, "Twin " + i, 7.0, "Drama")).ToList();      // identical but for the id
        var a = await Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(5), pool, 10));
        var b = await Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(5), pool.AsEnumerable().Reverse().ToList(), 10));
        Assert.Equal(new[] { 5, 6, 7, 8, 9 }, a.Recommendations.Select(r => r.TmdbId));                            // lowest id first, whatever the input order
        Assert.Equal(a.Recommendations.Select(r => r.TmdbId), b.Recommendations.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task The_same_tmdb_id_as_a_film_and_as_a_series_stays_two_titles_and_hints_stay_with_their_own_type()
    {
        var pool = new[] { AiFx.Mk(603, MediaType.Movie, "Matrix Film", 8, "Drama"), AiFx.Mk(603, MediaType.Tv, "Matrix Series", 8, "Drama") };
        var hint = new[] { new CollaborativeHint(603, MediaType.Tv, 2, 0.6, 0) };
        var r = await Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(5), pool, 10, hint));
        var film = r.Recommendations.Single(x => x.MediaType == MediaType.Movie);
        var series = r.Recommendations.Single(x => x.MediaType == MediaType.Tv);
        Assert.DoesNotContain(AiSignals.SimilarMembers, film.MatchedSignals);                // the hint is for the series only
        Assert.Contains(AiSignals.SimilarMembers, series.MatchedSignals);
        Assert.True(series.MatchScore > film.MatchScore);
    }

    [Fact]
    public async Task The_guard_drops_repeats_and_unknown_ids_from_a_provider_but_keeps_film_and_series_apart()
    {
        var p = new FaultyProvider();
        AiRecommendation R(int id, MediaType t) => new(id, t, 70, "Fits your taste.", new[] { "Drama" });
        p.Personal = _ => new PersonalizedResponse(new("X", false, "X"), new TasteSummary(3, true, new[] { "Drama" }),
            new[] { R(1, M), R(1, M), R(1, MediaType.Tv), R(999, M), R(2, M) }, null);
        var req = new PersonalizedRequest(Taste(5), new[] { AiFx.Mk(1, M, "A", 7, "Drama"), AiFx.Mk(1, MediaType.Tv, "A tv", 7, "Drama"), AiFx.Mk(2, M, "B", 7, "Drama") }, 10);
        var r = await new GuardedAIService(p).RecommendForUserAsync(req);
        Assert.Equal(new[] { (1, M), (1, MediaType.Tv), (2, M) }, r.Recommendations.Select(x => (x.TmdbId, x.MediaType)));
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 1 (independent oracle), the profile cap, and 7 (scale): real database
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedDataReviewTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly ITestOutputHelper _out;
    public PersonalizedDataReviewTests(AppFactory f, ITestOutputHelper output) { _f = f; _out = output; }

    private static int _block = 1_000_000;
    private static int Block() => Interlocked.Add(ref _block, 1000);

    private async Task<string> AddUser(AppDbContext db, string name, bool sample = false)
    {
        var user = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = name, NormalizedUserName = name.ToUpperInvariant(), DisplayName = name, IsSample = sample };
        db.Users.Add(user);
        await Task.CompletedTask;
        return user.Id;
    }

    // ---- an independent, deliberately naive re-implementation of the documented similarity rules ----
    internal record Oracle(int Neighbors, Dictionary<(int, MediaType), (int Supporters, double Similarity)> Hints, Dictionary<(int, MediaType), List<string>> SupporterIds);

    internal static Oracle Expected(Dictionary<(int, MediaType), double> mine, Dictionary<string, Dictionary<(int, MediaType), double>> others, ISet<string>? sample = null)
    {
        sample ??= new HashSet<string>();
        var neighbours = new List<(string Id, double Sim)>();
        foreach (var (id, theirs) in others)
        {
            var shared = mine.Keys.Where(theirs.ContainsKey).ToList();
            if (shared.Count < 2) continue;
            double dot = shared.Sum(k => (mine[k] - 3) * (theirs[k] - 3));
            double na = Math.Sqrt(shared.Sum(k => Math.Pow(mine[k] - 3, 2))), nb = Math.Sqrt(shared.Sum(k => Math.Pow(theirs[k] - 3, 2)));
            if (na == 0 || nb == 0) continue;
            var sim = dot / (na * nb) * shared.Count / (shared.Count + 2.0);
            if (sim >= 0.25) neighbours.Add((id, sim));
        }
        var top = neighbours.OrderByDescending(n => n.Sim).ThenBy(n => n.Id, StringComparer.Ordinal).Take(20).ToList();
        var realTop = top.Count(n => !sample.Contains(n.Id));
        var disclosed = realTop >= 2 ? top.Count : top.Count(n => sample.Contains(n.Id));                // privacy: fewer than 2 real neighbours are not counted
        var hints = new Dictionary<(int, MediaType), (int, double)>();
        var who = new Dictionary<(int, MediaType), List<string>>();
        foreach (var title in top.SelectMany(n => others[n.Id].Where(r => r.Value >= 4 && !mine.ContainsKey(r.Key)).Select(r => r.Key)).Distinct())
        {
            var supporters = top.Where(n => others[n.Id].TryGetValue(title, out var s) && s >= 4).ToList();
            var real = supporters.Count(s => !sample.Contains(s.Id));
            if (real < 2) supporters = supporters.Where(s => sample.Contains(s.Id)).ToList();             // privacy: below 2 real supporters only sample members may back it
            if (supporters.Count == 0) continue;
            hints[title] = (supporters.Count, supporters.Average(s => s.Sim));
            who[title] = supporters.Select(s => s.Id).ToList();
        }
        return new Oracle(disclosed, hints, who);
    }

    [Theory]
    [InlineData(7)] [InlineData(42)] [InlineData(2024)]
    public async Task The_collaborative_filter_agrees_with_an_independent_calculation_on_random_ratings(int seed)
    {
        var rng = new Random(seed);
        var b = Block();
        var titles = Enumerable.Range(0, 12).Select(i => (b + i, i % 3 == 0 ? MediaType.Tv : MediaType.Movie)).ToList();
        double Stars() => 1 + rng.Next(0, 9) * 0.5;

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var mine = titles.OrderBy(_ => rng.Next()).Take(7).ToDictionary(t => t, _ => Stars());
        var meId = await AddUser(db, $"or_me_{seed}_{b}");
        foreach (var (k, v) in mine) db.Ratings.Add(new Rating { UserId = meId, TmdbId = k.Item1, MediaType = k.Item2, Stars = v });

        var others = new Dictionary<string, Dictionary<(int, MediaType), double>>();
        for (var u = 0; u < 25; u++)
        {
            var id = await AddUser(db, $"or_u{u}_{seed}_{b}");
            var theirs = titles.OrderBy(_ => rng.Next()).Take(3 + rng.Next(0, 7)).ToDictionary(t => t, _ => Stars());
            others[id] = theirs;
            foreach (var (k, v) in theirs) db.Ratings.Add(new Rating { UserId = id, TmdbId = k.Item1, MediaType = k.Item2, Stars = v });
        }
        await db.SaveChangesAsync();

        var want = Expected(mine, others);
        var got = await new CollaborativeFilter(db).FindAsync(meId, new HashSet<(int, MediaType)>());

        Assert.Equal(want.Neighbors, got.NeighborCount);
        Assert.Equal(want.Hints.Keys.OrderBy(k => k), got.Hints.Select(h => (h.TmdbId, h.MediaType)).OrderBy(k => k));
        foreach (var h in got.Hints)
        {
            var (supporters, sim) = want.Hints[(h.TmdbId, h.MediaType)];
            Assert.Equal(supporters, h.Supporters);
            Assert.Equal(sim, h.Similarity, 9);
        }
        _out.WriteLine($"seed {seed}: {got.NeighborCount} neighbours, {got.Hints.Count} hints (oracle agrees)");
    }

    // ---- the profile cap must not drop the titles that say what to avoid ----
    private sealed class FakeCatalog : ICatalogService
    {
        public bool IsSampleMode => false;
        public Task<CatalogPage> BrowseAsync(BrowseQuery query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TitleDetails?> GetDetailsAsync(MediaType type, int id, CancellationToken ct = default) =>
            Task.FromResult<TitleDetails?>(new TitleDetails { TmdbId = id, MediaType = type, Title = "T" + id, Genres = new[] { id >= 5000 ? "Horror" : "Drama" } });
    }

    [Fact]
    public async Task With_more_titles_than_the_cap_strong_dislikes_stay_in_the_profile()
    {
        var b = Block();
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await AddUser(db, "cap_" + b);
        foreach (var i in Enumerable.Range(0, 26)) db.Ratings.Add(new Rating { UserId = id, TmdbId = 1000 + i, MediaType = MediaType.Movie, Stars = 4 });      // 26 mild likes
        foreach (var i in Enumerable.Range(0, 4)) db.Ratings.Add(new Rating { UserId = id, TmdbId = 5000 + i, MediaType = MediaType.Movie, Stars = 1 });       // 4 strong dislikes
        await db.SaveChangesAsync();

        var profile = await new TasteProfileBuilder(db, new FakeCatalog()).BuildAsync(id);

        Assert.Equal(TasteProfileBuilder.MaxTitles, profile.Input.Signals.Count);
        Assert.Equal(4, profile.Input.Signals.Count(s => s.Stars == 1));                          // every dislike made it in (ordering by stars would have dropped them all)
        Assert.Equal(30, profile.RatedCount);                                                     // the counts and the "already seen" set still cover everything
        Assert.Equal(30, profile.Known.Count);
        var taste = TasteAffinity.From(profile.Input);
        Assert.True(taste.Weight("Horror") < 0);                                                  // so the genre is correctly known as disliked
        Assert.Contains("Drama", taste.TopGenres(3)); Assert.DoesNotContain("Horror", taste.TopGenres(3));
    }

    // ---- scale: measured, not assumed ----
    [Fact]
    public async Task The_collaborative_search_stays_fast_with_thousands_of_members()
    {
        var b = Block();
        const int Members = 2000, PerMember = 25, Catalog = 400;
        var rng = new Random(99);
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        var meId = await AddUser(db, "scale_me_" + b);
        var mine = Enumerable.Range(0, 25).Select(i => b + i).ToList();                           // I rated 25 of the 400 titles
        foreach (var t in mine) db.Ratings.Add(new Rating { UserId = meId, TmdbId = t, MediaType = MediaType.Movie, Stars = 1 + rng.Next(0, 9) * 0.5 });
        for (var u = 0; u < Members; u++)
        {
            var uid = await AddUser(db, $"scale_u{u}_{b}", sample: u % 10 == 0);
            foreach (var t in Enumerable.Range(0, Catalog).OrderBy(_ => rng.Next()).Take(PerMember))
                db.Ratings.Add(new Rating { UserId = uid, TmdbId = b + t, MediaType = MediaType.Movie, Stars = 1 + rng.Next(0, 9) * 0.5 });
        }
        var seedTimer = Stopwatch.StartNew();
        await db.SaveChangesAsync();
        _out.WriteLine($"seeded {Members:N0} members, {Members * PerMember + 25:N0} ratings in {seedTimer.ElapsedMilliseconds} ms");

        var filter = new CollaborativeFilter(db);
        await filter.FindAsync(meId, new HashSet<(int, MediaType)>());                             // warm-up
        var timer = Stopwatch.StartNew();
        var result = await filter.FindAsync(meId, new HashSet<(int, MediaType)>());
        timer.Stop();
        _out.WriteLine($"collaborative search over {Members:N0} members: {timer.ElapsedMilliseconds} ms, {result.NeighborCount} neighbours, {result.Hints.Count} hints");

        Assert.InRange(result.NeighborCount, 1, CollaborativeFilter.MaxNeighbors);
        Assert.InRange(result.Hints.Count, 1, CollaborativeFilter.MaxHints);
        Assert.True(timer.ElapsedMilliseconds < 10_000, $"took {timer.ElapsedMilliseconds} ms");   // a loose bound: it is measured above, not tuned to
    }
}
