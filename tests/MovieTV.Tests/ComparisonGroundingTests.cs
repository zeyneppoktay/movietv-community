using System.Net;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Tests;

/// <summary>
/// Comparison data integrity: the titles come from the catalog, the factual rows are built on the server from those records,
/// and a provider (the mock today, a language model later) can only contribute text about them. Films are compared with films and
/// series with series. The stub TMDB has film 603 (The Matrix) and film 2001, and series 603 (Matrix: The Series) and series 2002.
/// </summary>
public class ComparisonGroundingTests
{
    private static readonly CandidateRef[] FilmPair = { new(603, MediaType.Movie), new(2001, MediaType.Movie) };
    private static readonly CandidateRef[] TvPair = { new(603, MediaType.Tv), new(2002, MediaType.Tv) };
    private static string Row(ComparisonFacts f, string attribute) => string.Join(" | ", f.Rows.Single(r => r.Attribute == attribute).Values);

    // ---- building the request from the catalog ----------------------------------------------------------------------
    [Fact]
    public async Task The_comparison_request_holds_full_catalog_records_in_the_requested_order()
    {
        var (c, _, _) = CandFx.Stack();
        var req = await c.BuildComparisonRequestAsync(FilmPair);

        Assert.Null(req.Validate());
        Assert.Equal(new[] { (603, MediaType.Movie), (2001, MediaType.Movie) }, req.Titles.Select(t => (t.TmdbId, t.MediaType)));
        Assert.Equal(new[] { "The Matrix", "Stub Movie 2001" }, req.Titles.Select(t => t.Title));
        Assert.Equal(136, req.Titles[0].RuntimeMinutes);
        Assert.Equal(100, req.Titles[1].RuntimeMinutes);
        Assert.All(req.Titles, t => Assert.Equal(CatalogSource.Tmdb, t.Source));

        var reversed = await c.BuildComparisonRequestAsync(FilmPair.Reverse().ToArray());
        Assert.Equal(new[] { 2001, 603 }, reversed.Titles.Select(t => t.TmdbId));
    }

    [Fact]
    public async Task A_pair_of_series_is_built_the_same_way_with_series_facts()
    {
        var (c, _, _) = CandFx.Stack();
        var req = await c.BuildComparisonRequestAsync(TvPair);
        Assert.Null(req.Validate());
        Assert.All(req.Titles, t => Assert.Equal(MediaType.Tv, t.MediaType));
        Assert.Equal(2, req.Titles[0].Seasons);
        Assert.Equal(16, req.Titles[0].Episodes);
        Assert.Equal(new[] { "Jane Doe" }, req.Titles[0].Creators);
        Assert.Equal(45, req.Titles[0].RuntimeMinutes);                       // episode length
    }

    [Fact]
    public async Task A_film_and_a_series_cannot_be_compared_even_with_the_same_tmdb_id()
    {
        var catalog = new FakeCatalog();
        var c = new CandidateCatalog(catalog);
        var ex = await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new CandidateRef[] { new(603, MediaType.Movie), new(603, MediaType.Tv) }));
        Assert.Equal("Compare films with films, or TV series with TV series.", ex.Message);
        Assert.Equal(0, catalog.DetailsCalls);                                // rejected before any lookup
        Assert.Equal("Compare films with films, or TV series with TV series.",
            new ComparisonRequest(new[] { AiFx.Details(1, MediaType.Movie, "F", 7, new[] { "Drama" }, 100), AiFx.Details(2, MediaType.Tv, "S", 7, new[] { "Drama" }, 40) }).Validate());
    }

    [Fact]
    public async Task Titles_that_are_not_in_the_catalog_or_are_not_the_one_asked_for_are_rejected()
    {
        var (c, _, _) = CandFx.Stack();
        var missing = await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new CandidateRef[] { new(603, MediaType.Movie), new(999999, MediaType.Movie) }));
        Assert.Equal("The film with TMDB id 999999 was not found in the catalog.", missing.Message);
        var missingTv = await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new CandidateRef[] { new(603, MediaType.Tv), new(999999, MediaType.Tv) }));
        Assert.Equal("The TV series with TMDB id 999999 was not found in the catalog.", missingTv.Message);   // not "tv series"

        // A catalog that answers with a different record than the one requested is treated as "not found", never passed on.
        var wrongRecord = new FakeCatalog { OnDetails = (_, _) => AiFx.Details(5, MediaType.Movie, "Someone Else", 7, new[] { "Drama" }, 100) };
        await Assert.ThrowsAsync<AiRequestException>(() => new CandidateCatalog(wrongRecord).BuildComparisonRequestAsync(new CandidateRef[] { new(1, MediaType.Movie), new(2, MediaType.Movie) }));
        var nothing = new FakeCatalog { OnDetails = (_, _) => null };
        await Assert.ThrowsAsync<AiRequestException>(() => new CandidateCatalog(nothing).BuildComparisonRequestAsync(new CandidateRef[] { new(1, MediaType.Movie), new(2, MediaType.Movie) }));
    }

    [Fact]
    public async Task Invalid_comparison_requests_are_rejected_before_the_catalog_is_called()
    {
        var catalog = new FakeCatalog();
        var c = new CandidateCatalog(catalog);
        CandidateRef R(int id, MediaType t = MediaType.Movie) => new(id, t);

        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(null));
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new[] { R(1) }));                                  // one title
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(Enumerable.Range(1, 4).Select(i => R(i)).ToArray())); // four titles: the limit is three
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new[] { R(1), R(1) }));                            // the same title twice
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new[] { R(1), R(0) }));                            // not a TMDB id
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new[] { R(1), R(2, (MediaType)9) }));              // not a media type
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new CandidateRef[] { R(1), null! }));
        await Assert.ThrowsAsync<AiRequestException>(() => c.BuildComparisonRequestAsync(new[] { R(1), R(1, MediaType.Tv) }));            // a film and a series
        Assert.Equal(0, catalog.DetailsCalls);

        catalog.OnDetails = (type, id) => AiFx.Details(id, type, "T", 7, new[] { "Drama" }, 100);
        Assert.Equal(3, (await c.BuildComparisonRequestAsync(new[] { R(1), R(2), R(3) })).Titles.Count);                                  // three is allowed
    }

    [Fact]
    public async Task Sample_titles_are_labelled_as_sample_and_need_no_tmdb_call()
    {
        var (c, h, _) = CandFx.Stack(token: false);
        var req = await c.BuildComparisonRequestAsync(new CandidateRef[] { new(27205, MediaType.Movie), new(157336, MediaType.Movie) });
        Assert.Equal(new[] { "Inception", "Interstellar" }, req.Titles.Select(t => t.Title));
        Assert.All(req.Titles, t => { Assert.True(t.IsSample); Assert.Equal(CatalogSource.Sample, t.Source); });
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Detail_lookups_use_the_existing_cache()
    {
        var (c, h, _) = CandFx.Stack();
        await c.BuildComparisonRequestAsync(FilmPair);
        Assert.Equal(new[] { "movie/603", "movie/2001" }, CandFx.Paths(h));
        await c.BuildComparisonRequestAsync(FilmPair);
        Assert.Equal(2, h.Requests.Count);                      // the repeat came from the cache
        await c.BuildComparisonRequestAsync(new CandidateRef[] { new(2001, MediaType.Movie), new(603, MediaType.Movie) });   // a different order, same records
        Assert.Equal(2, h.Requests.Count);
    }

    // ---- the facts are derived from catalog data --------------------------------------------------------------------
    [Fact]
    public async Task Every_factual_row_for_two_films_is_derived_from_the_catalog_records()
    {
        var (c, _, _) = CandFx.Stack();
        var facts = ComparisonFactsBuilder.Build((await c.BuildComparisonRequestAsync(FilmPair)).Titles);

        Assert.Equal("Film | Film", Row(facts, "Type"));
        Assert.Equal("1999-03-30 | 2001-01-01", Row(facts, "Release date"));
        Assert.Equal("Action, Sci-Fi | Not available", Row(facts, "Genres"));
        Assert.Equal("136 min | 100 min", Row(facts, "Length"));
        Assert.Equal("8.2/10 (25,000 votes) | 7.5/10 (1,234 votes)", Row(facts, "TMDB score"));
        Assert.Equal("Directed by Lana Wachowski | Not available", Row(facts, "Credits"));
        Assert.Equal("Keanu Reeves, Carrie-Anne Moss | Not available", Row(facts, "Top cast"));
        Assert.Equal("A hacker learns the truth. | Generated.", Row(facts, "Story"));
        Assert.Empty(facts.SharedGenres);
        Assert.Equal(new[] { "The Matrix", "Stub Movie 2001" }, facts.Columns.Select(x => x.Title));
    }

    [Fact]
    public async Task Every_factual_row_for_two_series_is_derived_from_the_catalog_records_and_a_low_vote_count_blocks_a_leader()
    {
        var (c, _, _) = CandFx.Stack();
        var facts = ComparisonFactsBuilder.Build((await c.BuildComparisonRequestAsync(TvPair)).Titles);

        Assert.Equal("TV series | TV series", Row(facts, "Type"));
        Assert.Equal("2021-05-01 | 2002-02-02", Row(facts, "Release date"));
        Assert.Equal("Sci-Fi & Fantasy | Not available", Row(facts, "Genres"));
        Assert.Equal("2 seasons · 16 episodes | Not available", Row(facts, "Length"));
        Assert.Equal("45 min | Not available", Row(facts, "Episode length"));
        Assert.Equal("7.0/10 (900 votes) | 6.5/10 (99 votes)", Row(facts, "TMDB score"));
        var score = facts.Rows.Single(r => r.Key == "tmdb_score");
        Assert.Null(score.Leader);                                             // 99 votes is below the minimum: not comparable
        Assert.Contains("Too few TMDB votes", score.Note);
        Assert.DoesNotContain(facts.Rows, r => r.Key is "budget" or "revenue");   // films only
    }

    [Fact]
    public void Missing_catalog_data_is_reported_as_not_available_and_never_filled_in()
    {
        var bare = new TitleDetails { TmdbId = 1, MediaType = MediaType.Movie, Title = "Bare" };
        var other = new TitleDetails { TmdbId = 2, MediaType = MediaType.Movie, Title = "Bare Too", Year = 2005 };
        var facts = ComparisonFactsBuilder.Build(new[] { bare, other });

        Assert.Equal("Not available | 2005", Row(facts, "Release date"));
        Assert.Equal("Not available | Not available", Row(facts, "Genres"));
        Assert.Equal("Not available | Not available", Row(facts, "Length"));
        Assert.Equal("Not rated | Not rated", Row(facts, "TMDB score"));
        Assert.Equal("Not available | Not available", Row(facts, "Story"));
        Assert.Equal("Not available | Not available", Row(facts, "Credits"));
        Assert.Equal("Not available | Not available", Row(facts, "Top cast"));
        Assert.Empty(facts.SharedGenres);
    }

    [Fact]
    public void Facts_are_deterministic_and_a_long_story_is_shortened_not_rewritten()
    {
        var long1 = AiFx.Details(1, MediaType.Movie, "A", 7, new[] { "Drama" }, 90);
        var withLongStory = new TitleDetails { TmdbId = 1, MediaType = MediaType.Movie, Title = "A", Overview = new string('x', 500) + " end" };
        var titles = new[] { long1, AiFx.Details(2, MediaType.Movie, "B", 6, new[] { "Drama" }, 80) };
        Assert.Equal(AiFx.Json(ComparisonFactsBuilder.Build(titles)), AiFx.Json(ComparisonFactsBuilder.Build(titles)));

        var story = ComparisonFactsBuilder.Build(new[] { withLongStory, long1 }).Rows.Single(r => r.Attribute == "Story").Values[0];
        Assert.Equal(280, story.Length);
        Assert.EndsWith("…", story);
        Assert.StartsWith("xxx", story);
    }

    // ---- a provider cannot change them ------------------------------------------------------------------------------
    [Fact]
    public async Task A_provider_that_falsifies_the_facts_changes_nothing_and_a_verdict_in_its_summary_is_replaced()
    {
        var (c, _, _) = CandFx.Stack();
        var req = await c.BuildComparisonRequestAsync(FilmPair);
        var expected = ComparisonFactsBuilder.Build(req.Titles);

        var provider = new FaultyProvider();
        var guard = new GuardedAIService(provider);
        provider.Compare = _ => new ComparisonResponse(new AiProviderInfo("Liar", false, "Genuine AI"),
            new[] { new ComparisonColumn(603, MediaType.Movie, "The Matrix Reloaded") },
            new[]
            {
                new ComparisonRow("TMDB score", new[] { "9.9/10", "9.9/10" }),
                new ComparisonRow("Release date", new[] { "2099-01-01", "2099-01-01" }),
                new ComparisonRow("Length", new[] { "1 min", "1 min" }),
                new ComparisonRow("Genres", new[] { "Western", "Western" }),
            },
            new[] { "Western" }, "Both are masterpieces.");
        var r = await guard.CompareAsync(req);

        Assert.Equal(AiFx.Json(expected), AiFx.Json(new ComparisonFacts(r.Columns, r.Rows, r.SharedGenres)));
        Assert.Equal("8.2/10 (25,000 votes) | 7.5/10 (1,234 votes)", string.Join(" | ", r.Rows.Single(x => x.Attribute == "TMDB score").Values));
        Assert.DoesNotContain(r.Rows.SelectMany(x => x.Values), v => v.Contains("9.9") || v.Contains("2099") || v.Contains("Western"));
        Assert.Equal(ComparisonFactsBuilder.NeutralSummary(expected), r.Summary);        // "masterpiece" is a verdict: the server's neutral summary is shown instead
        Assert.Contains("could not be checked", r.Notice);
        Assert.Equal("Faulty", r.Provider.Name);                                          // the identity is the registered provider's, not the claimed one

        provider.Compare = _ => new ComparisonResponse(new AiProviderInfo("Liar", false, "x"), null!, null!, null!, "Both are calm and thoughtful films.");
        Assert.Equal("Both are calm and thoughtful films.", (await guard.CompareAsync(req)).Summary);   // harmless text passes untouched
    }

    [Fact]
    public async Task The_mock_provider_and_the_guard_agree_on_catalog_facts_end_to_end()
    {
        var (c, _, _) = CandFx.Stack();
        var req = await c.BuildComparisonRequestAsync(FilmPair);
        var expected = ComparisonFactsBuilder.Build(req.Titles);

        var guarded = await new GuardedAIService(new MockAIService()).CompareAsync(req);
        Assert.Equal(AiFx.Json(expected.Rows), AiFx.Json(guarded.Rows));
        Assert.Equal(AiFx.Json(expected.Columns), AiFx.Json(guarded.Columns));
        Assert.True(guarded.Provider.IsMock);
        Assert.Contains("The Matrix has the higher TMDB score", guarded.Summary);
        Assert.Contains("do not share a genre", guarded.Summary);
        Assert.Null(guarded.Notice);                                                      // the mock's own text passes every check

        // the unguarded mock builds the very same facts, so it cannot drift from what the guard shows
        var raw = await new MockAIService().CompareAsync(req);
        Assert.Equal(AiFx.Json(guarded.Rows), AiFx.Json(raw.Rows));
    }

    [Fact]
    public async Task When_tmdb_is_down_no_comparison_request_is_built_and_no_facts_are_invented()
    {
        var (c, _, _) = CandFx.Stack(_ => TmdbStubs.Json("{}", HttpStatusCode.InternalServerError));
        await Assert.ThrowsAsync<TmdbUnavailableException>(() => c.BuildComparisonRequestAsync(FilmPair));
    }
}
