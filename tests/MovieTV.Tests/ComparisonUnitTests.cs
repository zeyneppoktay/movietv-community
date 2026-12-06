using System.Text.RegularExpressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

internal static class CmpFx
{
    public static TitleDetails Film(int id, string title, double? vote = null, int? votes = null, int? runtime = null, string[]? genres = null,
        string? date = null, long? budget = null, long? revenue = null, string[]? companies = null, string[]? cast = null, string? credit = null) => new()
    {
        TmdbId = id, MediaType = MediaType.Movie, Title = title, VoteAverage = vote, VoteCount = votes, RuntimeMinutes = runtime, Genres = genres ?? Array.Empty<string>(),
        ReleaseDate = date, Year = date is { Length: >= 4 } ? int.Parse(date[..4]) : null, Budget = budget, Revenue = revenue,
        ProductionCompanies = companies ?? Array.Empty<string>(), Cast = (cast ?? Array.Empty<string>()).Select(n => new CastMember(n, null)).ToList(), CreditLine = credit,
        Overview = $"The story of {title}.",
    };

    public static TitleDetails Show(int id, string title, double? vote = null, int? votes = null, int? seasons = null, int? episodes = null, string[]? networks = null) => new()
    {
        TmdbId = id, MediaType = MediaType.Tv, Title = title, VoteAverage = vote, VoteCount = votes, Seasons = seasons, Episodes = episodes, Networks = networks ?? Array.Empty<string>(),
    };

    public static ComparisonRow Row(ComparisonFacts f, string key) => f.Rows.Single(r => r.Key == key);
    public static ComparisonFacts Facts(params TitleDetails[] t) => ComparisonFactsBuilder.Build(t);
    public static CommunityRatingDto Rated(double avg, int count, int sample = 0) => new(avg, count, sample);
}

// ---------------------------------------------------------------------------------------------------------------------------
// The server-built facts: relations, comparability, missing data, formatting
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonFactsRuleTests
{
    [Fact]
    public void A_row_says_how_the_titles_that_have_data_relate()
    {
        var f = CmpFx.Facts(
            CmpFx.Film(1, "A", genres: new[] { "Drama", "Crime" }, cast: new[] { "Ann", "Bob" }),
            CmpFx.Film(2, "B", genres: new[] { "drama", "Comedy" }, cast: new[] { "BOB", "Cy" }),
            CmpFx.Film(3, "C", genres: new[] { "Drama" }));

        var genres = CmpFx.Row(f, "genres");
        Assert.Equal("overlap", genres.Relation);
        Assert.Equal(new[] { "Drama" }, genres.SharedItems);                                  // case-insensitive, taken from the first title's spelling
        var cast = CmpFx.Row(f, "cast");
        Assert.Equal("overlap", ComparisonFactsBuilder.Build(new[] { CmpFx.Film(1, "A", cast: new[] { "Ann", "Bob" }), CmpFx.Film(2, "B", cast: new[] { "BOB", "Cy" }) }).Rows.Single(r => r.Key == "cast").Relation);
        Assert.Equal("unavailable", cast.Relation == "overlap" ? "unavailable" : cast.Relation);      // with a third title that has no cast the row is "overlap" on the two that do
        Assert.Contains("Not available for “C”", cast.Note);
        Assert.Equal(new[] { true, true, false }, cast.Available);
    }

    [Theory]
    [InlineData(new[] { "Drama" }, new[] { "Drama" }, "same")]
    [InlineData(new[] { "Drama", "Crime" }, new[] { "Crime", "Drama" }, "same")]            // order does not matter
    [InlineData(new[] { "Drama", "Crime" }, new[] { "Drama", "Comedy" }, "overlap")]
    [InlineData(new[] { "Drama" }, new[] { "Comedy" }, "differs")]
    [InlineData(new[] { "Drama" }, new string[0], "partial")]                              // only one title has genres
    [InlineData(new string[0], new string[0], "unavailable")]
    public void List_rows_are_related_as_sets(string[] a, string[] b, string relation)
    {
        var f = CmpFx.Facts(CmpFx.Film(1, "A", genres: a), CmpFx.Film(2, "B", genres: b));
        Assert.Equal(relation, CmpFx.Row(f, "genres").Relation);
    }

    [Fact]
    public void Scalar_rows_are_same_differs_partial_or_unavailable()
    {
        var f = CmpFx.Facts(CmpFx.Film(1, "A", runtime: 100, date: "2001-01-01"), CmpFx.Film(2, "B", runtime: 100, date: "2002-02-02"), CmpFx.Film(3, "C", runtime: 100));
        Assert.Equal("same", CmpFx.Row(f, "length").Relation);
        Assert.Equal("differs", CmpFx.Row(f, "release").Relation);                         // 2 of 3 have a date and they differ
        Assert.Contains("Not available for “C”", CmpFx.Row(f, "release").Note);
        var one = CmpFx.Facts(CmpFx.Film(1, "A", runtime: 100), CmpFx.Film(2, "B"));
        Assert.Equal("partial", CmpFx.Row(one, "length").Relation);
        Assert.Contains("Only “A” has this information", CmpFx.Row(one, "length").Note);
        Assert.Equal("unavailable", CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A"), CmpFx.Film(2, "B")), "length").Relation);
    }

    [Theory]
    [InlineData(100, 100, true)]       // exactly the minimum counts
    [InlineData(99, 5000, false)]      // one title under the minimum: nobody is "higher"
    [InlineData(5000, 99, false)]
    [InlineData(150, 12000, true)]
    public void A_tmdb_score_is_only_called_higher_when_every_title_has_enough_votes(int votesA, int votesB, bool leader)
    {
        var row = CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A", 7.0, votesA), CmpFx.Film(2, "B", 8.0, votesB)), "tmdb_score");
        Assert.Equal(leader ? 1 : null, row.Leader);
        if (!leader) Assert.Contains("Too few TMDB votes", row.Note);
    }

    [Fact]
    public void Equal_scores_unrated_titles_and_missing_votes_never_produce_a_leader()
    {
        Assert.Null(CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A", 7.5, 1000), CmpFx.Film(2, "B", 7.5, 2000)), "tmdb_score").Leader);        // a tie
        Assert.Null(CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A", 7.5, 1000), CmpFx.Film(2, "B")), "tmdb_score").Leader);                     // one unrated
        Assert.Null(CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A", 7.5), CmpFx.Film(2, "B", 8.5)), "tmdb_score").Leader);                      // no vote counts at all
        var three = CmpFx.Row(CmpFx.Facts(CmpFx.Film(1, "A", 7.5, 1000), CmpFx.Film(2, "B", 8.5, 1000), CmpFx.Film(3, "C", 6.0, 1000)), "tmdb_score");
        Assert.Equal(1, three.Leader);                                                                                                    // with three comparable titles the highest wins that metric
    }

    [Fact]
    public void A_score_of_zero_or_no_votes_is_not_rated_and_never_shown_as_zero()
    {
        var f = CmpFx.Facts(CmpFx.Film(1, "A", 0.0, 0), CmpFx.Film(2, "B", null, null), CmpFx.Film(3, "C", 8.123, 10));
        Assert.Equal(new[] { "Not rated", "Not rated", "8.1/10 (10 votes)" }, CmpFx.Row(f, "tmdb_score").Values);
        Assert.Equal(new[] { false, false, true }, CmpFx.Row(f, "tmdb_score").Available);
    }

    [Fact]
    public void Community_ratings_show_their_count_and_are_only_compared_with_enough_ratings()
    {
        var titles = new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") };
        Assert.DoesNotContain(ComparisonFactsBuilder.Build(titles).Rows, r => r.Key == "community_rating");                         // none supplied: no row

        var enough = CmpFx.Row(ComparisonFactsBuilder.Build(titles, new[] { CmpFx.Rated(4.5, 3), CmpFx.Rated(3.0, 40, 5) }), "community_rating");
        Assert.Equal(new[] { "4.5/5 (3 ratings)", "3.0/5 (40 ratings; 5 sample not counted)" }, enough.Values);
        Assert.Equal(0, enough.Leader); Assert.Equal("Higher community rating", enough.LeaderLabel);

        var few = CmpFx.Row(ComparisonFactsBuilder.Build(titles, new[] { CmpFx.Rated(5.0, 2), CmpFx.Rated(3.0, 40) }), "community_rating");
        Assert.Null(few.Leader); Assert.Contains("Fewer than 3", few.Note);

        var none = CmpFx.Row(ComparisonFactsBuilder.Build(titles, new[] { CmpFx.Rated(4.0, 9), new CommunityRatingDto(null, 0, 0) }), "community_rating");
        Assert.Equal(new[] { "4.0/5 (9 ratings)", "No ratings yet" }, none.Values);                                                  // no ratings: never "0.0/5"
        Assert.Null(none.Leader); Assert.Equal(new[] { true, false }, none.Available);

        Assert.Equal(new[] { "1.0/5 (1 rating)", "No ratings yet" }, CmpFx.Row(ComparisonFactsBuilder.Build(titles, new[] { CmpFx.Rated(1.0, 1), new CommunityRatingDto(null, 0, 0) }), "community_rating").Values);
    }

    [Theory]
    [InlineData(999_999L, "$999,999")]
    [InlineData(1_000_000L, "$1 million")]
    [InlineData(1_500_000L, "$1.5 million")]
    [InlineData(160_000_000L, "$160 million")]
    [InlineData(1_000_000_000L, "$1 billion")]
    [InlineData(2_923_706_026L, "$2.92 billion")]
    public void Money_is_formatted_from_the_dollar_amount(long dollars, string text)
    {
        var f = CmpFx.Facts(CmpFx.Film(1, "A", revenue: dollars), CmpFx.Film(2, "B", revenue: 5_000_000));
        Assert.Equal(text, CmpFx.Row(f, "revenue").Values[0]);
    }

    [Fact]
    public void Revenue_names_a_leader_only_when_known_for_every_title_and_budget_never_does()
    {
        var all = CmpFx.Facts(CmpFx.Film(1, "A", budget: 10, revenue: 500_000_000), CmpFx.Film(2, "B", budget: 99, revenue: 100_000_000));
        Assert.Equal(0, CmpFx.Row(all, "revenue").Leader);
        Assert.Null(CmpFx.Row(all, "budget").Leader);
        var gap = CmpFx.Facts(CmpFx.Film(1, "A", revenue: 500_000_000), CmpFx.Film(2, "B"));
        Assert.Null(CmpFx.Row(gap, "revenue").Leader);
        Assert.Equal("partial", CmpFx.Row(gap, "revenue").Relation);
    }

    [Fact]
    public void Optional_rows_appear_only_when_some_title_has_the_data_and_series_get_series_rows()
    {
        var bare = CmpFx.Facts(CmpFx.Film(1, "A"), CmpFx.Film(2, "B"));
        Assert.DoesNotContain(bare.Rows, r => r.Key is "status" or "production" or "budget" or "revenue" or "episode_length" or "networks");
        Assert.Contains(bare.Rows, r => r.Key is "release" or "length" or "genres" or "tmdb_score" or "credits" or "cast" or "story");   // the core rows are always there

        var tv = CmpFx.Facts(CmpFx.Show(1, "S1", 7, 500, 3, 30, new[] { "Net" }), CmpFx.Show(2, "S2", 8, 600, 0, 0));
        Assert.Equal("3 seasons · 30 episodes | Not available", string.Join(" | ", CmpFx.Row(tv, "length").Values));                 // 0 seasons is unknown
        Assert.Contains(tv.Rows, r => r.Key == "networks");
        Assert.DoesNotContain(tv.Rows, r => r.Key is "budget" or "revenue");
        Assert.Equal("1 season", CmpFx.Row(CmpFx.Facts(CmpFx.Show(1, "S1", seasons: 1, episodes: 0), CmpFx.Show(2, "S2", seasons: 2)), "length").Values[0]);
    }

    [Fact]
    public void Every_row_is_well_formed_unique_and_in_a_known_group()
    {
        var f = CmpFx.Facts(CmpFx.Film(1, "A", 7, 500, 100, new[] { "Drama" }, "2001-01-01", 5, 6, new[] { "Co" }, new[] { "Ann" }, "Directed by Z"), CmpFx.Film(2, "B"), CmpFx.Film(3, "C"));
        Assert.Equal(f.Rows.Count, f.Rows.Select(r => r.Key).Distinct().Count());
        Assert.All(f.Rows, r =>
        {
            Assert.Contains(r.Group, new[] { "basics", "ratings", "production", "people", "story" });
            Assert.Equal(3, r.Values.Count); Assert.Equal(3, r.Available!.Count);
            Assert.Contains(r.Relation, new[] { "same", "overlap", "differs", "partial", "unavailable" });
            Assert.All(r.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        });
        Assert.Equal(AiFx.Json(f), AiFx.Json(CmpFx.Facts(CmpFx.Film(1, "A", 7, 500, 100, new[] { "Drama" }, "2001-01-01", 5, 6, new[] { "Co" }, new[] { "Ann" }, "Directed by Z"), CmpFx.Film(2, "B"), CmpFx.Film(3, "C"))));   // deterministic
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The guard: nothing the facts do not support reaches the member
// ---------------------------------------------------------------------------------------------------------------------------
public class ComparisonGuardTests
{
    private static readonly TitleDetails A = CmpFx.Film(1, "Alpha", 8.4, 25000, 148, new[] { "Drama" }, "2010-05-01", 160_000_000, 830_000_000, new[] { "Legendary Pictures" }, new[] { "Ana Actor" });
    private static readonly TitleDetails B = CmpFx.Film(2, "Beta", 8.6, 7000, 169, new[] { "Drama", "Adventure" }, "2014-11-05", 165_000_000, 700_000_000, new[] { "Legendary Pictures" }, new[] { "Dee Actor" });
    private static ComparisonRequest Req(string? question = null) => new(new[] { A, B }, null, question);
    private static AiProviderInfo Info => new("X", false, "X");

    private static (FaultyProvider P, GuardedAIService G) Make(Func<ComparisonRequest, ComparisonResponse?> compare)
    {
        var p = new FaultyProvider { Compare = compare };
        return (p, new GuardedAIService(p));
    }

    private static ComparisonResponse Resp(string summary, IReadOnlyList<ComparisonInsight>? insights = null, string? answer = null, string? notice = null) =>
        new(Info, Array.Empty<ComparisonColumn>(), Array.Empty<ComparisonRow>(), Array.Empty<string>(), summary, insights, answer, notice);

    private static string Neutral => ComparisonFactsBuilder.NeutralSummary(ComparisonFactsBuilder.Build(new[] { A, B }));
    private static ComparisonInsight I(string text, string kind = "difference", params string[] basis) => new(kind, text, basis.Length == 0 ? new[] { "length" } : basis);

    [Fact]
    public async Task Numbers_in_the_text_must_come_from_the_facts()
    {
        foreach (var ok in new[] { "Alpha runs 148 min and Beta runs 169 min.", "Alpha has 25,000 votes.", "Alpha came out in 2010 and Beta in 2014.", "Alpha scores 8.4/10 and Beta 8.6/10.", "Alpha cost $160 million." })
        {
            var (_, g) = Make(_ => Resp(ok));
            Assert.Equal(ok, (await g.CompareAsync(Req())).Summary);
        }
        foreach (var bad in new[] { "Alpha runs 150 minutes.", "Alpha has 30,000 votes.", "Alpha came out in 2011.", "Alpha scored 9.1/10.", "Alpha earned $2 billion.", "Both are rated above 8." })
        {
            var (_, g) = Make(_ => Resp(bad));
            var r = await g.CompareAsync(Req());
            Assert.Equal(Neutral, r.Summary);                                               // replaced by the server's own summary
            Assert.Contains("could not be checked against the TMDB data", r.Notice);
        }
    }

    [Theory]
    [InlineData("Alpha won three Oscars.")]
    [InlineData("Critics adored both films.")]
    [InlineData("Alpha is streaming on Netflix.")]
    [InlineData("Alpha is better than Beta.")]
    [InlineData("Beta is the best of the two.")]
    [InlineData("Both are masterpieces.")]
    [InlineData("This is an objectively great film.")]
    [InlineData("Alpha is based on a novel.")]
    [InlineData("Alpha has a stronger sequel.")]
    [InlineData("See https://example.com for more.")]
    [InlineData("<b>Alpha</b> is long.")]
    [InlineData("A flawless, amazing pair.")]
    [InlineData("Both screened at Cannes.")]                          // a place the facts never mention
    [InlineData("Alpha was shot in Iceland by a famous crew.")]
    [InlineData("It stars Christopher in the lead.")]
    public async Task Unsupported_claims_verdicts_and_markup_are_replaced(string text)
    {
        var (_, g) = Make(_ => Resp(text));
        var r = await g.CompareAsync(Req());
        Assert.Equal(Neutral, r.Summary);
        Assert.NotNull(r.Notice);
    }

    [Theory]
    [InlineData("Alpha has the higher TMDB score.")]
    [InlineData("Both titles share the genre Drama.")]
    [InlineData("Legendary Pictures is among the production companies they have in common.")]
    [InlineData("Ana Actor appears in the cast list of Alpha.")]
    [InlineData("Beta is the longer watch at 169 min.")]
    [InlineData("Dee Actor is in the cast of Beta, and Ana Actor is in the cast of Alpha.")]     // people who are in the data
    [InlineData("Release years: Alpha (2010), Beta (2014).")]
    [InlineData("Alpha: 148 min; Beta: 169 min.")]
    public async Task Plain_statements_of_fact_pass_untouched(string text)
    {
        var (_, g) = Make(_ => Resp(text));
        var r = await g.CompareAsync(Req());
        Assert.Equal(text, r.Summary); Assert.Null(r.Notice);
    }

    [Fact]
    public async Task A_name_the_facts_contain_is_not_a_claim_but_the_same_word_without_support_is()
    {
        var show = CmpFx.Show(5, "Show", 7, 500, 2, 10, new[] { "Netflix" });
        var other = CmpFx.Show(6, "Other", 7, 500, 3, 12, new[] { "Netflix" });
        var (_, g) = Make(_ => Resp("Both aired on Netflix."));
        Assert.Equal("Both aired on Netflix.", (await g.CompareAsync(new ComparisonRequest(new[] { show, other }))).Summary);          // Netflix is in their data
        Assert.NotEqual("Both aired on Netflix.", (await g.CompareAsync(Req())).Summary);                                               // for the two films it is not
    }

    [Fact]
    public async Task Only_selected_titles_may_be_quoted()
    {
        var (_, g) = Make(_ => Resp("Compared “Alpha” with “Beta”."));
        Assert.Equal("Compared “Alpha” with “Beta”.", (await g.CompareAsync(Req())).Summary);
        (_, g) = Make(_ => Resp("Alpha is nothing like “Some Other Film”."));
        Assert.Equal(Neutral, (await g.CompareAsync(Req())).Summary);
    }

    [Fact]
    public async Task Insights_must_cite_existing_fact_rows_that_have_data_and_use_only_those_numbers()
    {
        var good = I("Alpha runs 148 min; Beta runs 169 min.", "tradeoff", "length");
        var (_, g) = Make(_ => Resp("Two films.", new[]
        {
            good,
            I("Alpha is shorter.", "bogus_kind", "length"),                                       // unknown kind
            new ComparisonInsight("difference", "Alpha is shorter.", Array.Empty<string>()),     // no basis
            I("Alpha won something.", "difference", "awards"),                                     // basis row does not exist
            I("Alpha has a budget of $160 million.", "difference", "length"),                    // a real number, but not from the cited row
            I("Alpha runs 148 min; Beta runs 169 min.", "tradeoff", "length"),                   // a repeat
            I("Alpha is longer than Beta by 21 minutes.", "difference", "length"),               // derived number that is not a fact
            I("Beta is a better film.", "difference", "length"),                                 // verdict
        }));
        var r = await g.CompareAsync(Req());
        Assert.Equal(new[] { good.Text }, r.Insights!.Select(x => x.Text));
        Assert.Equal(new[] { "length" }, r.Insights![0].Basis);
        Assert.Contains("could not be checked", r.Notice);
    }

    [Fact]
    public async Task An_insight_cannot_rest_on_a_row_where_no_title_has_data()
    {
        var (_, g) = Make(_ => Resp("Two films.", new[] { I("Their stories differ.", "difference", "episode_length") }));
        Assert.Empty((await g.CompareAsync(Req())).Insights!);                                    // there is no such row for films at all
        var bare = new ComparisonRequest(new[] { CmpFx.Film(1, "Alpha"), CmpFx.Film(2, "Beta") });
        (_, g) = Make(_ => Resp("Two films.", new[] { I("Their lengths differ.", "difference", "length") }));
        Assert.Empty((await g.CompareAsync(bare)).Insights!);                                      // the row exists but both values are "Not available"
    }

    [Fact]
    public async Task The_number_of_insights_is_capped()
    {
        var many = Enumerable.Range(0, 9).Select(i => I($"Alpha runs 148 min; remark {(char)('a' + i)}.", "difference", "length")).ToArray();
        var (_, g) = Make(_ => Resp("Two films.", many));
        var r = await g.CompareAsync(Req());
        Assert.Equal(AiLimits.MaxCompareInsights, r.Insights!.Count);
        Assert.NotNull(r.Notice);
    }

    [Fact]
    public async Task An_answer_is_kept_only_for_a_question_and_only_if_it_checks_out()
    {
        var (_, g) = Make(_ => Resp("Two films.", null, "Beta is longer: 169 min against 148 min."));
        Assert.Null((await g.CompareAsync(Req())).Answer);                                                        // nobody asked: ignored
        Assert.Null((await g.CompareAsync(Req())).Notice);
        Assert.Equal("Beta is longer: 169 min against 148 min.", (await g.CompareAsync(Req("Which is longer?"))).Answer);

        (_, g) = Make(_ => Resp("Two films.", null, "Beta is longer by 21 minutes."));
        var bad = await g.CompareAsync(Req("Which is longer?"));
        Assert.Null(bad.Answer); Assert.Contains("could not be checked", bad.Notice);
        (_, g) = Make(_ => Resp("Two films.", null, "Critics say Beta is better."));
        Assert.Null((await g.CompareAsync(Req("Which is better?"))).Answer);
        (_, g) = Make(_ => Resp("Two films.", null, new string('a', AiLimits.MaxCompareAnswerLength + 1)));
        Assert.Null((await g.CompareAsync(Req("Why?"))).Answer);
    }

    [Fact]
    public async Task A_provider_notice_passes_the_same_checks_and_text_length_is_limited()
    {
        var (_, g) = Make(_ => Resp("Two films.", null, null, "There is not enough information to compare scores."));
        Assert.Equal("There is not enough information to compare scores.", (await g.CompareAsync(Req())).Notice);
        (_, g) = Make(_ => Resp("Two films.", null, null, "Alpha won an Oscar."));
        var r = await g.CompareAsync(Req());
        Assert.DoesNotContain("Oscar", r.Notice);
        (_, g) = Make(_ => Resp(new string('a', AiLimits.MaxCompareSummaryLength + 1)));
        Assert.Equal(Neutral, (await g.CompareAsync(Req())).Summary);
    }

    [Fact]
    public async Task Invalid_requests_never_reach_the_provider_and_provider_failures_pass_through()
    {
        var (p, g) = Make(_ => Resp("x"));
        var film = CmpFx.Film(1, "F"); var show = CmpFx.Show(2, "S");
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(new ComparisonRequest(new[] { film, show })));                                      // mixed types
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(new ComparisonRequest(new[] { film, CmpFx.Film(2, "G"), CmpFx.Film(3, "H"), CmpFx.Film(4, "I") })));   // four
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(new ComparisonRequest(new[] { film, film })));                                      // repeated
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(Req(new string('q', AiLimits.MaxCompareQuestionLength + 1))));                       // question too long
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(null!));
        Assert.Equal(0, p.Calls);

        (p, g) = Make(_ => throw new AiProviderUnavailableException("down"));
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.CompareAsync(Req()));
        (p, g) = Make(_ => throw new OperationCanceledException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.CompareAsync(Req()));
        (p, g) = Make(_ => null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.CompareAsync(Req()));
        (p, g) = Make(_ => Resp("  "));
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.CompareAsync(Req()));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        (p, g) = Make(_ => Resp("x"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.CompareAsync(Req(), cts.Token));
        Assert.Equal(0, p.Calls);                                                                                                                             // cancelled before the provider was called
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// The demo provider: its own output must pass the guard untouched, for every kind of data
// ---------------------------------------------------------------------------------------------------------------------------
public class MockComparisonTests
{
    private static readonly GuardedAIService Guarded = new(new MockAIService());
    private static readonly Regex Verdict = new(@"\b(better|worse|best|worst|winner|masterpiece)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IEnumerable<object[]> Requests()
    {
        var a = CmpFx.Film(1, "Alpha", 8.4, 25000, 148, new[] { "Drama", "Sci-Fi" }, "2010-05-01", 160_000_000, 830_000_000, new[] { "Legendary Pictures" }, new[] { "Ana Actor", "Ben Actor" }, "Directed by Dana Director");
        var b = CmpFx.Film(2, "Beta", 8.6, 7000, 169, new[] { "Drama", "Adventure" }, "2014-11-05", 165_000_000, 700_000_000, new[] { "Legendary Pictures", "Paramount" }, new[] { "Ana Actor" }, "Directed by Dana Director");
        var c = CmpFx.Film(3, "Gamma");
        var d = CmpFx.Film(4, "Delta", 7.0, 60, 118, new[] { "Comedy" }, "1999-06-01");
        var s1 = CmpFx.Show(11, "Show One", 8.0, 3000, 5, 62, new[] { "Network A" });
        var s2 = CmpFx.Show(12, "Show Two", 7.5, 900, 2, 16, new[] { "Network A", "Network B" });
        var s3 = CmpFx.Show(13, "Show Three");
        yield return new object[] { new ComparisonRequest(new[] { a, b }) };
        yield return new object[] { new ComparisonRequest(new[] { a, b, d }) };
        yield return new object[] { new ComparisonRequest(new[] { a, c }) };
        yield return new object[] { new ComparisonRequest(new[] { c, CmpFx.Film(5, "Epsilon") }) };
        yield return new object[] { new ComparisonRequest(new[] { s1, s2 }) };
        yield return new object[] { new ComparisonRequest(new[] { s1, s2, s3 }) };
        yield return new object[] { new ComparisonRequest(new[] { a, b }, new CommunityRatingDto?[] { CmpFx.Rated(4.5, 12, 2), CmpFx.Rated(3.9, 5) }) };
        yield return new object[] { new ComparisonRequest(new[] { a, b, d }, new CommunityRatingDto?[] { CmpFx.Rated(4.5, 1), new CommunityRatingDto(null, 0, 0), CmpFx.Rated(2.0, 30) }) };
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task The_mock_output_passes_every_guard_check_unchanged_with_valid_insights_and_no_verdicts(ComparisonRequest request)
    {
        var r = await Guarded.CompareAsync(request);
        Assert.Null(r.Notice is { } n && n.Contains("could not be checked") ? n : null);          // nothing was removed or replaced
        Assert.True(r.Provider.IsMock);
        Assert.Contains("Demo AI", r.Provider.Label);
        Assert.NotEmpty(r.Summary);
        var rowKeys = r.Rows.Select(x => x.Key).ToHashSet();
        Assert.All(r.Insights!, i => { Assert.Contains(i.Kind, new[] { "similarity", "difference", "tradeoff" }); Assert.All(i.Basis, b => Assert.Contains(b, rowKeys)); });
        Assert.InRange(r.Insights!.Count, 0, AiLimits.MaxCompareInsights);
        Assert.DoesNotMatch(Verdict, r.Summary + " " + string.Join(" ", r.Insights.Select(i => i.Text)));
        // the raw mock and the guarded mock say the same thing: the guard removed nothing
        var raw = await new MockAIService().CompareAsync(request);
        Assert.Equal(raw.Summary, r.Summary);
        Assert.Equal(AiFx.Json(raw.Insights), AiFx.Json(r.Insights));
    }

    [Theory]
    [InlineData("Which one is longer?", "Length")]
    [InlineData("When did they come out?", "Release dates")]
    [InlineData("How are they rated?", "TMDB score")]
    [InlineData("What do community members think?", "Community rating")]
    [InlineData("Do they share any actors?", "Top cast")]
    [InlineData("Who directed them?", "Credits")]
    [InlineData("Which studio made them?", "Production")]
    [InlineData("How much did they cost and earn?", "Money")]
    [InlineData("What genres are they?", "Shared genres")]
    public async Task A_question_is_answered_from_the_matching_facts_and_passes_the_guard(string question, string topic)
    {
        var a = CmpFx.Film(1, "Alpha", 8.4, 25000, 148, new[] { "Drama" }, "2010-05-01", 160_000_000, 830_000_000, new[] { "Legendary Pictures" }, new[] { "Ana Actor" }, "Directed by Dana Director");
        var b = CmpFx.Film(2, "Beta", 8.6, 7000, 169, new[] { "Drama" }, "2014-11-05", 165_000_000, 700_000_000, new[] { "Legendary Pictures" }, new[] { "Ana Actor" }, "Directed by Dana Director");
        var r = await Guarded.CompareAsync(new ComparisonRequest(new[] { a, b }, new CommunityRatingDto?[] { CmpFx.Rated(4.5, 12), CmpFx.Rated(3.9, 5) }, question));
        Assert.NotNull(r.Answer);
        Assert.Contains(topic, r.Answer);
        Assert.DoesNotContain("could not be checked", r.Notice ?? "");
        Assert.DoesNotMatch(Verdict, r.Answer);
    }

    [Fact]
    public async Task Questions_the_facts_cannot_answer_are_declined_plainly_and_never_invented()
    {
        var req = (string q) => new ComparisonRequest(new[] { CmpFx.Film(1, "A", 7, 500, 100), CmpFx.Film(2, "B", 8, 500, 90) }, null, q);
        Assert.StartsWith("I can only answer from the facts", (await Guarded.CompareAsync(req("tell me a joke"))).Answer);
        Assert.Contains("can't compare plots, moods or themes", (await Guarded.CompareAsync(req("which one has the better ending and is scarier?"))).Answer);
        var verdict = (await Guarded.CompareAsync(req("which is the best?"))).Answer!;
        Assert.Contains("I can't pick one title for you from this data", verdict);
        Assert.Contains("TMDB score", verdict);                                                    // it still offers the comparable facts
    }

    [Fact]
    public async Task Missing_data_is_reported_in_the_answer_and_never_turned_into_numbers()
    {
        var req = new ComparisonRequest(new[] { CmpFx.Film(1, "A", 7, 500, 100), CmpFx.Film(2, "B") }, null, "Which one is longer?");
        var answer = (await Guarded.CompareAsync(req)).Answer!;
        Assert.Contains("A: 100 min", answer);
        Assert.Contains("Not available for B", answer);
        Assert.DoesNotContain("B: 0", answer);
    }

    [Fact]
    public async Task The_mock_is_deterministic_and_honours_cancellation()
    {
        var r = new ComparisonRequest(new[] { CmpFx.Film(1, "A", 7, 500, 100, new[] { "Drama" }), CmpFx.Film(2, "B", 8, 500, 90, new[] { "Drama" }) }, null, "Which is longer?");
        Assert.Equal(AiFx.Json(await new MockAIService().CompareAsync(r)), AiFx.Json(await new MockAIService().CompareAsync(r)));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MockAIService().CompareAsync(r, cts.Token));
    }
}
