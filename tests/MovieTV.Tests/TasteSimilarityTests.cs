using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Matching;

namespace MovieTV.Tests;

/// <summary>The one shared taste formula: cosine of ratings centred on 3 stars, times n / (n + 2). Every expected value is worked out by hand.</summary>
public class TasteSimilarityTests
{
    private static TasteSimilarityResult Of(params (double Mine, double Theirs)[] pairs) => TasteSimilarity.Compute(pairs);

    [Fact]
    public void Perfect_agreement_on_three_titles_has_cosine_one_and_is_capped_at_sixty_percent_by_shrinkage()
    {
        // mine = theirs = 5, 4, 1  ->  centred 2, 1, -2: dot = 4+1+4 = 9, |x|^2 = |y|^2 = 9, cosine = 9 / sqrt(81) = 1.
        // n = 3 -> shrinkage 3/5 = 0.6 -> 60 %.
        var r = Of((5, 5), (4, 4), (1, 1));
        Assert.Equal(3, r.SharedCount);
        Assert.Equal(1.0, r.Cosine!.Value, 12);
        Assert.Equal(0.6, r.Shrunk!.Value, 12);
        Assert.Equal(60, TasteSimilarity.ToPercent(r.Shrunk.Value));
    }

    [Fact]
    public void Shrinkage_grows_with_the_number_of_shared_titles()
    {
        // Identical, non-neutral ratings: cosine is 1, so the result is exactly n / (n + 2).
        var four = Of((5, 5), (4, 4), (1, 1), (2, 2));        // 4/6 = 0.66667 -> 67 %
        var eight = Of(Enumerable.Repeat(((double)5, (double)5), 8).ToArray());   // 8/10 = 0.8 -> 80 %
        Assert.Equal(4.0 / 6.0, four.Shrunk!.Value, 12);
        Assert.Equal(67, TasteSimilarity.ToPercent(four.Shrunk.Value));
        Assert.Equal(0.8, eight.Shrunk!.Value, 12);
        Assert.Equal(80, TasteSimilarity.ToPercent(eight.Shrunk.Value));
    }

    [Fact]
    public void Partly_agreeing_members_get_a_fractional_cosine()
    {
        // mine 5, 4, 2 -> 2, 1, -1 ; theirs 4, 3, 1 -> 1, 0, -2.
        // dot = 2*1 + 1*0 + (-1)(-2) = 4 ; |x|^2 = 6 ; |y|^2 = 5 ; cosine = 4 / sqrt(30) = 0.730297 ; times 3/5 = 0.438178 -> 44 %.
        var r = Of((5, 4), (4, 3), (2, 1));
        Assert.Equal(4 / Math.Sqrt(30), r.Cosine!.Value, 12);
        Assert.Equal(4 / Math.Sqrt(30) * 3 / 5, r.Shrunk!.Value, 12);
        Assert.Equal(44, TasteSimilarity.ToPercent(r.Shrunk.Value));
    }

    [Fact]
    public void Opposite_taste_has_a_negative_similarity_that_displays_as_zero_percent()
    {
        // mine 5, 4, 1 -> 2, 1, -2 ; theirs 1, 2, 5 -> -2, -1, 2 : dot = -4 -1 -4 = -9 ; cosine = -1 ; shrunk = -0.6 -> clamped to 0 -> 0 %.
        var r = Of((5, 1), (4, 2), (1, 5));
        Assert.Equal(-1.0, r.Cosine!.Value, 12);
        Assert.Equal(-0.6, r.Shrunk!.Value, 12);
        Assert.Equal(0, TasteSimilarity.ToPercent(r.Shrunk.Value));
    }

    [Fact]
    public void Neutral_three_star_ratings_carry_no_direction_so_there_is_no_similarity()
    {
        var allNeutral = Of((3, 3), (3, 3), (3, 3));
        var oneSideNeutral = Of((3, 5), (3, 4), (3, 1));
        Assert.Null(allNeutral.Cosine); Assert.Null(allNeutral.Shrunk); Assert.Equal(3, allNeutral.SharedCount);
        Assert.Null(oneSideNeutral.Shrunk);
        // A neutral title among non-neutral ones is simply a zero in the sums: 5,3,1 vs 5,3,1 -> dot 4+0+4 = 8, norms 8 and 8 -> cosine 1.
        Assert.Equal(1.0, Of((5, 5), (3, 3), (1, 1)).Cosine!.Value, 12);
    }

    [Fact]
    public void No_shared_titles_gives_no_similarity()
    {
        var r = Of();
        Assert.Equal(0, r.SharedCount);
        Assert.Null(r.Shrunk);
    }

    [Theory]
    [InlineData(0.6, 60)]
    [InlineData(0.5, 50)]
    [InlineData(0.4382, 44)]
    [InlineData(1.0, 100)]
    [InlineData(1.7, 100)]      // clamped to 1
    [InlineData(0.0, 0)]
    [InlineData(-0.01, 0)]      // clamped to 0
    [InlineData(-1.0, 0)]
    [InlineData(0.004, 0)]
    [InlineData(0.996, 100)]
    public void Percent_is_the_rounded_clamped_similarity(double shrunk, int expected) =>
        Assert.Equal(expected, TasteSimilarity.ToPercent(shrunk));

    [Fact]
    public void Matching_has_its_own_minimum_of_three_shared_titles_and_the_ai_filter_keeps_two()
    {
        Assert.Equal(3, MatchingService.MinSharedTitles);
        Assert.Equal(2, CollaborativeFilter.MinOverlap);
        Assert.Equal(0.25, CollaborativeFilter.MinSimilarity);
    }
}

/// <summary>Proof of a single formula: the number the AI neighbour search computes equals <see cref="TasteSimilarity"/> for the same data.</summary>
public class TasteSimilarityConsistencyTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public TasteSimilarityConsistencyTests(AppFactory f) => _f = f;

    [Fact]
    public async Task The_collaborative_filter_similarity_equals_the_shared_formula_for_the_same_ratings()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        int a = 910_001, b = 910_002, c = 910_003, loved = 910_004;
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var me = new ApplicationUser { Id = "tc_me_" + tag, UserName = "tc_me_" + tag, NormalizedUserName = ("tc_me_" + tag).ToUpperInvariant(), DisplayName = "me" };
        var sample = new ApplicationUser { Id = "tc_s_" + tag, UserName = "tc_s_" + tag, NormalizedUserName = ("tc_s_" + tag).ToUpperInvariant(), DisplayName = "s", IsSample = true };
        db.Users.AddRange(me, sample);
        void Rate(ApplicationUser u, int id, double stars) => db.Ratings.Add(new Rating { UserId = u.Id, TmdbId = id, MediaType = MediaType.Movie, Stars = stars, IsSample = u.IsSample });
        Rate(me, a, 5); Rate(me, b, 4); Rate(me, c, 2);
        Rate(sample, a, 4); Rate(sample, b, 3); Rate(sample, c, 1); Rate(sample, loved, 5);
        await db.SaveChangesAsync();

        var result = await new CollaborativeFilter(db).FindAsync(me.Id, new HashSet<(int, MediaType)>());
        var hint = Assert.Single(result.Hints);                      // one sample neighbour loved one unseen title
        var expected = TasteSimilarity.Compute(new[] { (5.0, 4.0), (4.0, 3.0), (2.0, 1.0) }).Shrunk!.Value;
        Assert.Equal(loved, hint.TmdbId);
        Assert.Equal(expected, hint.Similarity, 12);                 // hint similarity = that single neighbour's similarity
        Assert.Equal(4 / Math.Sqrt(30) * 3 / 5, hint.Similarity, 12); // and it is the hand-computed number
    }
}
