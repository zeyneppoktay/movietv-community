using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

// ---------------------------------------------------------------------------------------------------------------------------
// Content-based maths (TasteAffinity) and the rule-based provider's personalised ranking
// ---------------------------------------------------------------------------------------------------------------------------
public class TasteAffinityTests
{
    private static readonly MediaType M = MediaType.Movie;

    private static TasteProfileInput Profile(params TasteSignal[] s) => AiFx.Profile(s);

    [Fact]
    public void Ratings_above_three_stars_pull_a_genre_up_and_below_three_push_it_down()
    {
        var a = TasteAffinity.From(Profile(
            AiFx.Sig(1, M, "Loved", 5, false, false, "Drama"),
            AiFx.Sig(2, M, "Hated", 1.5, false, false, "Horror"),
            AiFx.Sig(3, M, "Watched", null, true, false, "Comedy")));
        Assert.Equal(2.0, a.Weight("Drama"));
        Assert.Equal(-1.5, a.Weight("Horror"));
        Assert.Equal(0.5, a.Weight("Comedy"));
        Assert.Equal(new[] { "Drama", "Comedy" }, a.TopGenres(5));          // a disliked genre is never a "top genre"
    }

    [Fact]
    public void Paired_tv_genres_count_as_both_parts_and_favourites_add_one()
    {
        var a = TasteAffinity.From(AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Tv, "Show", 4, false, false, "Sci-Fi & Fantasy") }, favorites: new[] { "Drama" }));
        Assert.Equal(1.0, a.Weight("Sci-Fi"));
        Assert.Equal(1.0, a.Weight("Fantasy"));
        Assert.Equal(1.0, a.Weight("Drama"));
    }

    [Fact]
    public void A_review_adds_a_small_bonus_only_to_a_positive_signal()
    {
        var a = TasteAffinity.From(Profile(
            AiFx.Sig(1, M, "Liked and reviewed", 4, false, true, "Drama"),
            AiFx.Sig(2, M, "Disliked and reviewed", 2, false, true, "Horror")));
        Assert.Equal(1.25, a.Weight("Drama"));
        Assert.Equal(-1.0, a.Weight("Horror"));
    }

    [Fact]
    public void Nearest_liked_title_uses_real_genre_overlap_and_ignores_titles_the_member_disliked()
    {
        var a = TasteAffinity.From(Profile(
            AiFx.Sig(1, M, "Favourite", 5, false, false, "Drama", "Crime"),
            AiFx.Sig(2, M, "Disliked space film", 1.5, false, false, "Sci-Fi")));

        var (sim, anchor) = a.NearestLiked(AiFx.Mk(10, M, "New crime drama", 7, "Drama", "Crime"));
        Assert.Equal(1.0, sim);
        Assert.Equal("Favourite", anchor!.Title);

        var (none, noAnchor) = a.NearestLiked(AiFx.Mk(11, M, "New space film", 7, "Sci-Fi"));   // the only overlap is with a disliked title
        Assert.Equal(0, none);
        Assert.Null(noAnchor);

        Assert.Equal(0, a.NearestLiked(AiFx.Mk(12, M, "Unrelated", 7, "Comedy")).Similarity);
    }

    [Fact]
    public void Quality_is_trusted_more_when_many_people_voted()
    {
        var fewVotes = new TitleSummary { TmdbId = 1, Title = "Few", VoteAverage = 9.5, VoteCount = 3 };
        var manyVotes = new TitleSummary { TmdbId = 2, Title = "Many", VoteAverage = 8.0, VoteCount = 30000 };
        var unrated = new TitleSummary { TmdbId = 3, Title = "None" };
        Assert.True(TasteAffinity.Quality(manyVotes) > TasteAffinity.Quality(fewVotes));
        Assert.Equal(0.5, TasteAffinity.Quality(unrated));
    }

    [Fact]
    public void Avoided_genres_are_matched_case_insensitively_including_paired_tv_genres()
    {
        var a = TasteAffinity.From(AiFx.Profile(Array.Empty<TasteSignal>(), avoid: new[] { "sci-fi" }));
        Assert.True(a.IsAvoided(AiFx.Mk(1, MediaType.Tv, "Show", 7, "Sci-Fi & Fantasy")));
        Assert.False(a.IsAvoided(AiFx.Mk(2, M, "Drama", 7, "Drama")));
    }
}

public class PersonalizedMockRankingTests
{
    private static readonly MockAIService Mock = new();
    private static readonly MediaType M = MediaType.Movie;

    private static TasteProfileInput Taste() => AiFx.Profile(new[]
    {
        AiFx.Sig(90, M, "Drama One", 5, false, false, "Drama"),
        AiFx.Sig(91, M, "Crime Drama", 4.5, false, false, "Drama", "Crime"),
        AiFx.Sig(92, M, "Space Misfire", 2, false, false, "Sci-Fi"),
        AiFx.Sig(93, M, "Funny One", null, true, false, "Comedy"),
    });

    private static IReadOnlyList<TitleSummary> Pool() => new[]
    {
        AiFx.Mk(1, M, "Drama Alpha", 8.2, "Drama"),
        AiFx.Mk(2, M, "Drama Romance", 6.8, "Drama", "Romance"),
        AiFx.Mk(3, M, "Crime Thriller", 7.4, "Crime", "Thriller"),
        AiFx.Mk(4, M, "Scary Comedy", 6.0, "Horror", "Comedy"),
        AiFx.Mk(5, M, "Plain Comedy", 7.0, "Comedy"),
        AiFx.Mk(6, M, "Space Opera", 8.0, "Sci-Fi"),
    };

    private static Task<PersonalizedResponse> Run(IReadOnlyList<CollaborativeHint>? hints = null, IReadOnlyList<TitleSummary>? pool = null) =>
        Mock.RecommendForUserAsync(new PersonalizedRequest(Taste(), pool ?? Pool(), 10, hints));

    [Fact]
    public async Task Scores_spread_out_instead_of_clustering_and_follow_taste()
    {
        var r = await Run();
        var scores = r.Recommendations.Select(x => x.MatchScore).ToList();
        Assert.True(scores.Distinct().Count() >= 4, "scores: " + string.Join(",", scores));
        Assert.True(scores.Max() - scores.Min() >= 15, "scores: " + string.Join(",", scores));
        Assert.Equal(scores.OrderByDescending(s => s), scores);
        Assert.Equal(1, r.Recommendations[0].TmdbId);                                 // the best-rated drama closest to the favourites
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 6);                 // a genre the member rated low is not recommended
    }

    [Fact]
    public async Task Output_is_deterministic()
    {
        Assert.Equal(AiFx.Json(await Run()), AiFx.Json(await Run()));
    }

    [Fact]
    public async Task Explanations_mention_only_titles_and_genres_the_member_really_has()
    {
        var r = await Run();
        var mine = new[] { "Drama One", "Crime Drama", "Space Misfire", "Funny One" };
        foreach (var rec in r.Recommendations)
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(rec.Explanation, "“([^”]+)”"))
                Assert.Contains(m.Groups[1].Value, mine);
            Assert.DoesNotContain("similar", rec.Explanation, StringComparison.OrdinalIgnoreCase);     // no hint was supplied: no similarity claim
            Assert.DoesNotContain(AiSignals.SimilarMembers, rec.MatchedSignals);
        }
        var top = r.Recommendations[0].Explanation;
        Assert.Contains("“Drama One”", top);
        Assert.Contains("rated 5.0 out of 5", top);
    }

    [Fact]
    public async Task A_similar_members_hint_lifts_the_score_and_is_the_only_way_to_make_a_similarity_claim()
    {
        var without = (await Run()).Recommendations.Single(x => x.TmdbId == 3);
        var hint = new[] { new CollaborativeHint(3, M, 3, 0.7, 1) };
        var with = (await Run(hint)).Recommendations.Single(x => x.TmdbId == 3);

        Assert.True(with.MatchScore > without.MatchScore);
        Assert.Contains("Members with similar ratings liked it", with.Explanation);
        Assert.Contains(AiSignals.SimilarMembers, with.MatchedSignals);
        Assert.DoesNotContain("similar", without.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task More_supporters_and_higher_similarity_rank_higher()
    {
        var weak = (await Run(new[] { new CollaborativeHint(3, M, 1, 0.3, 0) })).Recommendations.Single(x => x.TmdbId == 3).MatchScore;
        var strong = (await Run(new[] { new CollaborativeHint(3, M, 8, 0.9, 0) })).Recommendations.Single(x => x.TmdbId == 3).MatchScore;
        Assert.True(strong > weak);
    }

    [Fact]
    public async Task A_title_outside_the_members_genre_taste_is_offered_only_when_similar_members_back_it()
    {
        Assert.DoesNotContain((await Run()).Recommendations, x => x.TmdbId == 6);
        var backed = await Run(new[] { new CollaborativeHint(6, M, 2, 0.6, 0) });
        var rec = backed.Recommendations.Single(x => x.TmdbId == 6);
        Assert.Equal(new[] { AiSignals.SimilarMembers }, rec.MatchedSignals);        // no genre reason is invented for it
        Assert.False(string.IsNullOrWhiteSpace(rec.Explanation));
    }

    [Fact]
    public async Task Titles_the_member_already_has_or_avoids_are_never_returned()
    {
        var profile = AiFx.Profile(Taste().Signals, avoid: new[] { "Horror" });
        var pool = Pool().Concat(new[] { AiFx.Mk(90, M, "Drama One", 8, "Drama") }).ToList();   // already rated
        var r = await Mock.RecommendForUserAsync(new PersonalizedRequest(profile, pool, 10));
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 90);
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 4);                // Scary Comedy has the avoided genre Horror
    }

    [Fact]
    public async Task A_member_with_a_ratings_history_but_no_positive_genre_gets_a_clear_notice()
    {
        var profile = AiFx.Profile(new[]
        {
            AiFx.Sig(1, M, "A", 1, false, false, "Horror"), AiFx.Sig(2, M, "B", 1.5, false, false, "Horror"), AiFx.Sig(3, M, "C", 2, false, false, "Horror"),
        });
        var r = await Mock.RecommendForUserAsync(new PersonalizedRequest(profile, Pool(), 10));
        Assert.True(r.Taste.Sufficient);
        Assert.Empty(r.Recommendations);
        Assert.Contains("favourite genre", r.Notice);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The guard: collaborative claims need server evidence, and hints are validated
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedGuardTests
{
    private static readonly MediaType M = MediaType.Movie;

    private static TasteProfileInput Taste() => AiFx.Profile(new[]
    {
        AiFx.Sig(90, M, "A", 5, false, false, "Drama"), AiFx.Sig(91, M, "B", 4, false, false, "Drama"), AiFx.Sig(92, M, "C", 4, false, false, "Drama"),
    });

    private static (FaultyProvider P, GuardedAIService G) Make(params AiRecommendation[] recs)
    {
        var p = new FaultyProvider();
        p.Personal = _ => new PersonalizedResponse(new("X", false, "X"), new TasteSummary(3, true, new[] { "Drama" }), recs, null);
        return (p, new GuardedAIService(p));
    }

    private static AiRecommendation R(int id, string why, params string[] signals) => new(id, M, 70, why, signals);

    [Fact]
    public async Task A_similar_members_claim_without_a_hint_is_removed_but_a_supported_one_stays()
    {
        var (_, g) = Make(
            R(1, "Members with similar ratings liked it.", "Drama"),         // claim in the text, no hint for #1
            R(2, "Fits your taste for Drama.", "Drama", AiSignals.SimilarMembers),   // claim in the signals, no hint for #2
            R(3, "Users with similar taste loved it.", "Drama"),              // supported by a hint
            R(4, "Fits your taste for Drama.", "Drama"));                     // makes no similarity claim
        var req = new PersonalizedRequest(Taste(), AiFx.Catalog().Take(0).Concat(new[]
        {
            AiFx.Mk(1, M, "One", 7, "Drama"), AiFx.Mk(2, M, "Two", 7, "Drama"), AiFx.Mk(3, M, "Three", 7, "Drama"), AiFx.Mk(4, M, "Four", 7, "Drama"),
        }).ToList(), 10, new[] { new CollaborativeHint(3, M, 2, 0.5, 0) });

        var ids = (await g.RecommendForUserAsync(req)).Recommendations.Select(r => r.TmdbId).ToList();
        Assert.Equal(new[] { 3, 4 }, ids);
    }

    [Fact]
    public async Task The_result_count_is_capped_after_unsupported_claims_are_removed()
    {
        var recs = new List<AiRecommendation> { R(1, "Similar members liked it.", "Drama") };
        recs.AddRange(Enumerable.Range(2, 5).Select(i => R(i, "Fits your taste.", "Drama")));
        var (_, g) = Make(recs.ToArray());
        var pool = Enumerable.Range(1, 6).Select(i => AiFx.Mk(i, M, "T" + i, 7, "Drama")).ToList();
        var r = await g.RecommendForUserAsync(new PersonalizedRequest(Taste(), pool, 3));
        Assert.Equal(new[] { 2, 3, 4 }, r.Recommendations.Select(x => x.TmdbId));     // 3 valid ones, not 2
    }

    [Theory]
    [InlineData(99, 2, 0.5, 0, "refer to one of the candidate")]         // not a candidate
    [InlineData(1, 0, 0.5, 0, "at least one supporter")]                  // nobody supports it
    [InlineData(1, 2, 0.0, 0, "similarity above 0")]
    [InlineData(1, 2, 1.5, 0, "similarity above 0")]
    [InlineData(1, 2, 0.5, 3, "at least one supporter")]                  // more sample supporters than supporters
    public async Task Invalid_hints_reject_the_request_before_the_provider_is_called(int id, int supporters, double similarity, int sample, string message)
    {
        var (p, g) = Make();
        var req = new PersonalizedRequest(Taste(), new[] { AiFx.Mk(1, M, "One", 7, "Drama") }, 5, new[] { new CollaborativeHint(id, M, supporters, similarity, sample) });
        var ex = await Assert.ThrowsAsync<AiRequestException>(() => g.RecommendForUserAsync(req));
        Assert.Contains(message, ex.Message);
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Duplicate_hints_are_rejected()
    {
        var (_, g) = Make();
        var req = new PersonalizedRequest(Taste(), new[] { AiFx.Mk(1, M, "One", 7, "Drama") }, 5,
            new[] { new CollaborativeHint(1, M, 2, 0.5, 0), new CollaborativeHint(1, M, 3, 0.6, 0) });
        await Assert.ThrowsAsync<AiRequestException>(() => g.RecommendForUserAsync(req));
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Collaborative filtering against a real (temporary) database
// ---------------------------------------------------------------------------------------------------------------------------
public class CollaborativeFilterTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public CollaborativeFilterTests(AppFactory f) => _f = f;

    private static int _id = 700_000;
    private static readonly IReadOnlySet<(int, MediaType)> None = new HashSet<(int, MediaType)>();

    private sealed record R(int Id, double Stars, MediaType Type = MediaType.Movie);

    /// <summary>Titles are private to each test (unique ids), so tests cannot influence each other.</summary>
    private static int Id() => Interlocked.Increment(ref _id);

    private async Task<string> Member(string name, bool sample, params R[] ratings)
    {
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = name, NormalizedUserName = name.ToUpperInvariant(), DisplayName = name, IsSample = sample };
        db.Users.Add(user);
        foreach (var r in ratings) db.Ratings.Add(new Rating { UserId = user.Id, TmdbId = r.Id, MediaType = r.Type, Stars = r.Stars, IsSample = sample });
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<CollaborativeResult> Find(string userId, IReadOnlySet<(int, MediaType)>? exclude = null)
    {
        using var scope = _f.Services.CreateScope();
        return await new CollaborativeFilter(scope.ServiceProvider.GetRequiredService<AppDbContext>()).FindAsync(userId, exclude ?? None);
    }

    [Fact]
    public async Task A_new_member_without_ratings_gets_no_neighbours_and_no_hints()
    {
        var me = await Member("cf_new_" + Id(), false);
        var r = await Find(me);
        Assert.Equal(0, r.NeighborCount);
        Assert.Empty(r.Hints);
    }

    [Fact]
    public async Task Too_little_overlap_means_no_neighbours()
    {
        var (a, b, loved) = (Id(), Id(), Id());
        var me = await Member("cf_one_" + a, false, new R(a, 5), new R(b, 4));
        await Member("cf_other_" + a, false, new R(a, 5), new R(loved, 5));            // shares only ONE rated title with me
        var r = await Find(me);
        Assert.Equal(0, r.NeighborCount);
        Assert.Empty(r.Hints);
    }

    [Fact]
    public async Task Similar_members_make_their_loved_unseen_titles_hints_and_nothing_else_does()
    {
        var (a, b, c, loved, meh, seen) = (Id(), Id(), Id(), Id(), Id(), Id());
        var me = await Member("cf_me_" + a, false, new R(a, 5), new R(b, 4.5), new R(c, 2), new R(seen, 4));
        await Member("cf_s1_" + a, false, new R(a, 5), new R(b, 4), new R(c, 2), new R(loved, 5), new R(meh, 3.5), new R(seen, 5));
        await Member("cf_s2_" + a, false, new R(a, 4.5), new R(b, 4.5), new R(c, 1.5), new R(loved, 4));
        await Member("cf_opposite_" + a, false, new R(a, 1), new R(b, 1), new R(c, 5), new R(Id(), 5));      // opposite taste: not a neighbour

        var r = await Find(me, new HashSet<(int, MediaType)> { (seen, MediaType.Movie) });
        Assert.Equal(2, r.NeighborCount);
        var hint = Assert.Single(r.Hints);                                              // "meh" (3.5 stars) and the seen title are not hints
        Assert.Equal(loved, hint.TmdbId);
        Assert.Equal(2, hint.Supporters);
        Assert.InRange(hint.Similarity, 0.25, 1.0);
        Assert.Equal(0, hint.SampleSupporters);
    }

    [Fact]
    public async Task Titles_the_member_has_rated_are_never_hints_and_other_media_types_do_not_count_as_overlap()
    {
        var (a, b, c) = (Id(), Id(), Id());
        var me = await Member("cf_type_" + a, false, new R(a, 5), new R(b, 4));
        // Same ids but TV: these are different titles, so there is no overlap at all.
        await Member("cf_tv_" + a, false, new R(a, 5, MediaType.Tv), new R(b, 4, MediaType.Tv), new R(c, 5, MediaType.Tv));
        Assert.Equal(0, (await Find(me)).NeighborCount);

        await Member("cf_movie_" + a, false, new R(a, 5), new R(b, 4.5), new R(c, 5), new R(a + 1_000_000, 5));
        await Member("cf_movie2_" + a, false, new R(a, 4.5), new R(b, 5), new R(c, 4.5));           // a second real member: the privacy threshold needs 2
        var r = await Find(me);
        Assert.Equal(2, r.NeighborCount);
        Assert.DoesNotContain(r.Hints, h => h.TmdbId == a || h.TmdbId == b);
        Assert.Contains(r.Hints, h => h.TmdbId == c && h.MediaType == MediaType.Movie);
    }

    [Fact]
    public async Task More_shared_titles_make_a_member_more_trustworthy_than_a_barely_overlapping_one()
    {
        var ids = Enumerable.Range(0, 7).Select(_ => Id()).ToArray();
        var (loved6, loved2) = (Id(), Id());
        var me = await Member("cf_shrink_" + ids[0], false, ids.Select(i => new R(i, 5)).ToArray());
        foreach (var n in new[] { "x", "y" })                                                                                  // two real members per group: the privacy threshold
        {
            await Member($"cf_many_{n}_" + ids[0], false, ids.Select(i => new R(i, 5)).Append(new R(loved6, 5)).ToArray());   // agrees on 7 titles
            await Member($"cf_few_{n}_" + ids[0], false, new R(ids[0], 5), new R(ids[1], 5), new R(loved2, 5));              // agrees on 2 titles
        }

        var r = await Find(me);
        var many = r.Hints.Single(h => h.TmdbId == loved6).Similarity;
        var few = r.Hints.Single(h => h.TmdbId == loved2).Similarity;
        Assert.True(many > few, $"many={many}, few={few}");
    }

    [Fact]
    public async Task Members_who_rate_everything_three_stars_say_nothing_and_are_ignored()
    {
        var (a, b, loved) = (Id(), Id(), Id());
        var me = await Member("cf_neutral_" + a, false, new R(a, 5), new R(b, 4));
        await Member("cf_neutral_other_" + a, false, new R(a, 3), new R(b, 3), new R(loved, 5));
        Assert.Equal(0, (await Find(me)).NeighborCount);
    }

    [Fact]
    public async Task Sample_members_are_counted_separately_so_they_are_never_passed_off_as_real_people()
    {
        var (a, b, loved) = (Id(), Id(), Id());
        var me = await Member("cf_sample_" + a, false, new R(a, 5), new R(b, 4.5));
        await Member("cf_sample_member_" + a, true, new R(a, 5), new R(b, 4.5), new R(loved, 5));
        await Member("cf_real_member_" + a, false, new R(a, 4.5), new R(b, 5), new R(loved, 4.5));
        var r = await Find(me);
        // ONE real member is below the privacy threshold: they are neither counted nor used, so only the fictional member shows.
        Assert.Equal(1, r.NeighborCount);
        Assert.Equal(1, r.SampleNeighborCount);
        var hint = Assert.Single(r.Hints);
        Assert.Equal(1, hint.Supporters);
        Assert.Equal(1, hint.SampleSupporters);
    }

    [Fact]
    public async Task With_two_real_members_and_a_sample_member_all_three_count_and_the_sample_one_stays_flagged()
    {
        var (a, b, loved) = (Id(), Id(), Id());
        var me = await Member("cf_mixed_" + a, false, new R(a, 5), new R(b, 4.5));
        await Member("cf_mixed_sample_" + a, true, new R(a, 5), new R(b, 4.5), new R(loved, 5));
        await Member("cf_mixed_real1_" + a, false, new R(a, 4.5), new R(b, 5), new R(loved, 4.5));
        await Member("cf_mixed_real2_" + a, false, new R(a, 5), new R(b, 4), new R(loved, 5));
        var r = await Find(me);
        Assert.Equal(3, r.NeighborCount);
        Assert.Equal(1, r.SampleNeighborCount);
        var hint = Assert.Single(r.Hints);
        Assert.Equal(3, hint.Supporters);
        Assert.Equal(1, hint.SampleSupporters);
    }

    [Fact]
    public async Task The_result_is_identical_on_every_run_and_exposes_no_identities()
    {
        var (a, b, loved) = (Id(), Id(), Id());
        var me = await Member("cf_stable_" + a, false, new R(a, 5), new R(b, 4.5));
        var other = await Member("cf_stable_other_" + a, false, new R(a, 5), new R(b, 4.5), new R(loved, 5));
        await Member("cf_stable_other2_" + a, false, new R(a, 4.5), new R(b, 5), new R(loved, 4.5));       // two real members, so a hint exists to inspect
        var one = AiFx.Json(await Find(me)); var two = AiFx.Json(await Find(me));
        Assert.Equal(one, two);
        Assert.Contains("\"Supporters\":2", one);
        Assert.DoesNotContain(other, one);
        Assert.DoesNotContain("cf_stable_other_", one);
    }

    [Fact]
    public async Task An_unknown_member_id_and_a_blank_id_find_nothing()
    {
        Assert.Equal(0, (await Find("no-such-user")).NeighborCount);
        Assert.Equal(0, (await Find("  ")).NeighborCount);
    }
}
