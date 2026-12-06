using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

// ---------------------------------------------------------------------------------------------------------------------------
// MockAIService
// ---------------------------------------------------------------------------------------------------------------------------
public class MockAIServiceTests
{
    private readonly MockAIService _ai = new();
    private static MoodDiscoveryRequest Mood(string prompt, MediaType? type = null, int max = 10, IReadOnlyList<TitleSummary>? candidates = null) =>
        new(prompt, type, candidates ?? AiFx.Catalog(), max);

    // ---- identity ---------------------------------------------------------------------------------------------------
    [Fact]
    public async Task It_is_clearly_labelled_as_a_demo_and_every_response_carries_that_label()
    {
        Assert.True(_ai.Provider.IsMock);
        Assert.Equal("Mock", _ai.Provider.Name);
        Assert.Contains("Demo", _ai.Provider.Label);
        Assert.Contains("no language model", _ai.Provider.Label);

        var c = AiFx.Catalog();
        var profile = AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "B", 4, false, false, "Drama"), AiFx.Sig(3, MediaType.Movie, "C", 4, false, false, "Drama") });
        var cmp = new ComparisonRequest(new[] { AiFx.Details(1, MediaType.Movie, "A", 7, new[] { "Drama" }, 100), AiFx.Details(2, MediaType.Movie, "B", 6, new[] { "Drama" }, 90) });

        Assert.True((await _ai.DiscoverByMoodAsync(Mood("funny"))).Provider.IsMock);
        Assert.True((await _ai.RecommendForUserAsync(new PersonalizedRequest(profile, c))).Provider.IsMock);
        Assert.True((await _ai.CompareAsync(cmp)).Provider.IsMock);
        Assert.True((await _ai.ChatAsync(new ChatRequest("hello", null, c))).Provider.IsMock);
    }

    // ---- 1. mood ----------------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_hopeful_request_after_feeling_depressed_finds_the_dramas_among_the_candidates()
    {
        var intent = await _ai.InterpretMoodAsync("I feel depressed and want something with a hopeful ending");
        Assert.Contains("Sad / Melancholic", intent.Moods);
        Assert.Equal("Hopeful", intent.Direction);
        Assert.Equal(new[] { "Drama" }, intent.Genres);

        var r = await _ai.DiscoverByMoodAsync(Mood("I feel depressed and want something with a hopeful ending"));
        Assert.Equal(new[] { 1, 4, 5 }, r.Recommendations.Select(x => x.TmdbId).OrderBy(i => i));
        Assert.All(r.Recommendations, x =>
        {
            Assert.InRange(x.MatchScore, 0, 100);
            Assert.False(string.IsNullOrWhiteSpace(x.Explanation));
            Assert.Contains("Drama", x.MatchedSignals);
        });
        var scores = r.Recommendations.Select(x => x.MatchScore).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores);          // best match first
        Assert.Null(r.Notice);
    }

    [Fact]
    public async Task Results_only_ever_reference_the_supplied_candidates()
    {
        var candidates = AiFx.Catalog().Where(c => c.TmdbId is 2 or 6).ToList();
        var r = await _ai.DiscoverByMoodAsync(Mood("something funny", candidates: candidates));
        Assert.All(r.Recommendations, x => Assert.Contains(candidates, c => c.TmdbId == x.TmdbId && c.MediaType == x.MediaType));
        Assert.Equal(2, r.Recommendations.Count);
    }

    [Fact]
    public async Task A_negated_genre_is_avoided_not_searched_for()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("something funny but nothing scary"));
        Assert.Contains("Horror", r.Interpretation.AvoidGenres);
        Assert.Contains("Comedy", r.Interpretation.Genres);
        Assert.DoesNotContain("Horror", r.Interpretation.Genres);
        Assert.Equal(new[] { 2, 6 }, r.Recommendations.Select(x => x.TmdbId).OrderBy(i => i));   // 9 "Scream Party" is a comedy but also horror
    }

    [Fact]
    public async Task A_scary_request_finds_horror_when_it_is_not_negated()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("I want something scary"));
        Assert.Equal(new[] { 3, 9 }, r.Recommendations.Select(x => x.TmdbId).OrderBy(i => i));
    }

    [Fact]
    public async Task The_type_filter_is_respected_from_the_request_and_from_the_prompt()
    {
        var tv = await _ai.DiscoverByMoodAsync(Mood("something hopeful", MediaType.Tv));
        Assert.All(tv.Recommendations, x => Assert.Equal(MediaType.Tv, x.MediaType));

        var fromPrompt = await _ai.DiscoverByMoodAsync(Mood("a hopeful movie"));
        Assert.NotEmpty(fromPrompt.Recommendations);
        Assert.All(fromPrompt.Recommendations, x => Assert.Equal(MediaType.Movie, x.MediaType));
    }

    [Fact]
    public async Task Tv_genre_names_that_combine_two_genres_still_match()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("I want a sci-fi adventure"));
        Assert.Equal(new[] { 4, 7 }, r.Recommendations.Select(x => x.TmdbId).OrderBy(i => i));      // 4 is "Sci-Fi & Fantasy"
    }

    [Fact]
    public async Task A_request_with_no_recognisable_mood_returns_a_notice_and_no_titles()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("asdf qwerty"));
        Assert.True(r.Interpretation.IsEmpty);
        Assert.Empty(r.Recommendations);
        Assert.Equal(MockAIService.NoSignalNotice, r.Notice);
    }

    [Fact]
    public async Task No_candidates_is_a_valid_empty_answer_not_an_error()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("something funny", candidates: Array.Empty<TitleSummary>()));
        Assert.Empty(r.Recommendations);
        Assert.NotNull(r.Notice);
    }

    [Fact]
    public async Task The_result_count_limit_is_respected()
    {
        var r = await _ai.DiscoverByMoodAsync(Mood("something hopeful", max: 1));
        Assert.Single(r.Recommendations);
    }

    [Fact]
    public async Task Ties_are_broken_by_a_fixed_rule_not_by_chance()
    {
        var tie = new[] { AiFx.Mk(20, MediaType.Movie, "Twenty", 7.0, "Drama"), AiFx.Mk(10, MediaType.Movie, "Ten", 7.0, "Drama") };
        var r = await _ai.DiscoverByMoodAsync(Mood("something hopeful", candidates: tie));
        Assert.Equal(new[] { 10, 20 }, r.Recommendations.Select(x => x.TmdbId));
    }

    [Fact]
    public async Task The_same_input_always_gives_exactly_the_same_output()
    {
        var first = AiFx.Json(await _ai.DiscoverByMoodAsync(Mood("I feel depressed and want something hopeful")));
        var again = AiFx.Json(await _ai.DiscoverByMoodAsync(Mood("I feel depressed and want something hopeful")));
        var other = AiFx.Json(await new MockAIService().DiscoverByMoodAsync(Mood("I feel depressed and want something hopeful")));
        Assert.Equal(first, again);
        Assert.Equal(first, other);

        var profile = AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "B", 4, false, false, "Drama"), AiFx.Sig(3, MediaType.Movie, "C", 1, false, false, "Comedy") });
        var p1 = AiFx.Json(await _ai.RecommendForUserAsync(new PersonalizedRequest(profile, AiFx.Catalog())));
        var p2 = AiFx.Json(await _ai.RecommendForUserAsync(new PersonalizedRequest(profile, AiFx.Catalog())));
        Assert.Equal(p1, p2);
    }

    // ---- 2. personalized --------------------------------------------------------------------------------------------
    [Fact]
    public async Task Too_little_history_is_insufficient_data_with_no_recommendations_and_no_percentage()
    {
        var profile = AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "B", 4, false, false, "Drama") });
        var r = await _ai.RecommendForUserAsync(new PersonalizedRequest(profile, AiFx.Catalog()));
        Assert.False(r.Taste.Sufficient);
        Assert.Equal(2, r.Taste.SignalCount);
        Assert.Empty(r.Recommendations);
        Assert.Contains("3", r.Notice!);
    }

    [Fact]
    public async Task Recommendations_follow_the_genres_the_member_rated_highly_and_skip_what_they_already_have()
    {
        // Drama: +2.0 and +1.5; Romance +1.5; Comedy -2.0. Titles 1, 5 and 2 are already rated, so they can never come back.
        var profile = AiFx.Profile(new[]
        {
            AiFx.Sig(1, MediaType.Movie, "Quiet Harbor", 5, false, false, "Drama"),
            AiFx.Sig(5, MediaType.Movie, "Heartstrings", 4.5, false, true, "Romance", "Drama"),
            AiFx.Sig(2, MediaType.Movie, "Laugh Track", 1, false, false, "Comedy"),
        });
        var r = await _ai.RecommendForUserAsync(new PersonalizedRequest(profile, AiFx.Catalog()));

        Assert.True(r.Taste.Sufficient);
        Assert.Equal("Drama", r.Taste.TopGenres[0]);
        var rec = Assert.Single(r.Recommendations);               // only 4 (Drama): comedies are disliked, the rest have no affinity
        Assert.Equal(4, rec.TmdbId);
        Assert.Equal(MediaType.Tv, rec.MediaType);
        Assert.InRange(rec.MatchScore, 1, 100);
        Assert.Contains("Drama", rec.Explanation);
        Assert.Contains("Quiet Harbor", rec.Explanation);          // the 5-star title it is "like"
    }

    [Fact]
    public async Task Avoided_genres_are_never_recommended()
    {
        var signals = new[]
        {
            AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(5, MediaType.Movie, "B", 4.5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "C", 4, false, false, "Drama"),
        };
        var r = await _ai.RecommendForUserAsync(new PersonalizedRequest(AiFx.Profile(signals, avoid: new[] { "Drama" }), AiFx.Catalog()));
        Assert.Empty(r.Recommendations);
    }

    [Fact]
    public async Task Watched_titles_without_a_rating_count_towards_the_minimum_and_towards_taste()
    {
        var signals = new[]
        {
            AiFx.Sig(1, MediaType.Movie, "A", null, true, false, "Sci-Fi"), AiFx.Sig(2, MediaType.Movie, "B", null, true, false, "Sci-Fi"), AiFx.Sig(3, MediaType.Movie, "C", null, true, false, "Sci-Fi"),
        };
        var r = await _ai.RecommendForUserAsync(new PersonalizedRequest(AiFx.Profile(signals), AiFx.Catalog()));
        Assert.True(r.Taste.Sufficient);
        Assert.Contains(r.Recommendations, x => x.TmdbId == 7);
    }

    // ---- 3. comparison ----------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_comparison_reports_only_the_catalog_facts_it_was_given()
    {
        var a = AiFx.Details(1, MediaType.Movie, "Alpha", 8.4, new[] { "Drama", "Sci-Fi" }, runtime: 148);
        var b = AiFx.Details(2, MediaType.Movie, "Beta", null, new[] { "Drama" }, runtime: 120);
        var r = await _ai.CompareAsync(new ComparisonRequest(new[] { a, b }));

        Assert.Equal(new[] { "Alpha", "Beta" }, r.Columns.Select(c => c.Title));
        string Row(string name) => string.Join(" | ", r.Rows.Single(x => x.Attribute == name).Values);
        Assert.Equal("Film | Film", Row("Type"));
        Assert.Equal("148 min | 120 min", Row("Length"));
        Assert.Equal("8.4/10 | Not rated", Row("TMDB score"));
        Assert.Equal("Drama, Sci-Fi | Drama", Row("Genres"));
        Assert.Equal("The story of Alpha. | The story of Beta.", Row("Story"));
        Assert.Equal("Actor One, Actor Two | Actor One, Actor Two", Row("Top cast"));
        Assert.All(r.Rows, row => Assert.Equal(2, row.Values.Count));        // one value per title, in column order
        Assert.Equal(new[] { "Drama" }, r.SharedGenres);
        Assert.Contains("Compared 2 films: Alpha, Beta.", r.Summary);
        Assert.Contains("They share the genre Drama.", r.Summary);
        Assert.DoesNotContain("TMDB score", r.Summary);                  // only one title is rated: no score is called higher
        Assert.Contains("verdict", r.Summary);                           // the demo says plainly that this is not a ranking
    }

    [Fact]
    public async Task A_comparison_with_no_scores_or_shared_genres_says_so_instead_of_guessing()
    {
        var a = AiFx.Details(1, MediaType.Movie, "Alpha", null, new[] { "Drama" }, runtime: 100);
        var b = AiFx.Details(2, MediaType.Movie, "Beta", null, new[] { "Comedy" }, runtime: 90);
        var r = await _ai.CompareAsync(new ComparisonRequest(new[] { a, b }));
        Assert.Empty(r.SharedGenres);
        Assert.Contains("do not share a genre", r.Summary);
        Assert.Contains("None of them has a TMDB score yet", r.Summary);
    }

    // ---- 4. chat ----------------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_greeting_gets_help_text_and_no_suggestions()
    {
        var r = await _ai.ChatAsync(new ChatRequest("hello there", null, AiFx.Catalog()));
        Assert.Empty(r.Suggestions);
        Assert.Contains("mood or a genre", r.Reply);
    }

    [Fact]
    public async Task Chat_suggestions_are_catalog_titles_named_in_the_reply()
    {
        var c = AiFx.Catalog();
        var history = new[] { new ChatMessage(ChatRole.User, "hi"), new ChatMessage(ChatRole.Assistant, "hello") };
        var r = await _ai.ChatAsync(new ChatRequest("recommend something funny", history, c, 2));

        Assert.Equal(2, r.Suggestions.Count);
        Assert.All(r.Suggestions, s => Assert.Contains(c, t => t.TmdbId == s.TmdbId && t.MediaType == s.MediaType));
        var first = c.Single(t => t.TmdbId == r.Suggestions[0].TmdbId && t.MediaType == r.Suggestions[0].MediaType);
        Assert.Contains(first.Title, r.Reply);
    }

    [Fact]
    public async Task A_chat_message_with_nothing_to_match_gets_a_friendly_reply()
    {
        var none = await _ai.ChatAsync(new ChatRequest("xyzzy", null, AiFx.Catalog()));
        Assert.Empty(none.Suggestions);
        Assert.Equal(MockAIService.NoSignalNotice, none.Reply);

        var noFit = await _ai.ChatAsync(new ChatRequest("a documentary please", null, AiFx.Catalog()));
        Assert.Empty(noFit.Suggestions);
        Assert.False(string.IsNullOrWhiteSpace(noFit.Reply));
    }

    // ---- cancellation -----------------------------------------------------------------------------------------------
    // Request validation and output grounding are NOT the mock's job any more: GuardedAIServiceTests covers them for every provider.
    [Fact]
    public async Task Every_method_honours_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var c = AiFx.Catalog();
        var cmp = new ComparisonRequest(new[] { AiFx.Details(1, MediaType.Movie, "A", 7, new[] { "Drama" }, 100), AiFx.Details(2, MediaType.Movie, "B", 7, new[] { "Drama" }, 100) });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ai.InterpretMoodAsync("funny", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ai.DiscoverByMoodAsync(Mood("funny"), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ai.RecommendForUserAsync(new PersonalizedRequest(AiFx.Profile(Array.Empty<TasteSignal>()), c), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ai.CompareAsync(cmp, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ai.ChatAsync(new ChatRequest("hi", null, c), cts.Token));
    }
}
