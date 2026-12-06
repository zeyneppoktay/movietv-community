using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>
/// A deliberately faulty provider: each method returns whatever the test sets, valid or not, and counts how often it was called.
/// It is an <see cref="IAIProvider"/>, exactly like a real adapter would be, so everything it returns must pass the shared guard.
/// </summary>
public sealed class FaultyProvider : IAIProvider
{
    private int _calls;
    public int Calls => _calls;
    public AiProviderInfo Provider { get; set; } = new("Faulty", true, "Faulty test provider");

    public Func<string, MoodIntent?> Interpret { get; set; } = _ => throw new InvalidOperationException("not configured");
    public Func<MoodDiscoveryRequest, MoodDiscoveryResponse?> Mood { get; set; } = _ => throw new InvalidOperationException("not configured");
    public Func<PersonalizedRequest, PersonalizedResponse?> Personal { get; set; } = _ => throw new InvalidOperationException("not configured");
    public Func<ComparisonRequest, ComparisonResponse?> Compare { get; set; } = _ => throw new InvalidOperationException("not configured");
    public Func<ChatRequest, ChatResponse?> Chat { get; set; } = _ => throw new InvalidOperationException("not configured");

    private T Count<T>(Func<T> f) { Interlocked.Increment(ref _calls); return f(); }

    public Task<MoodIntent> InterpretMoodAsync(string prompt, CancellationToken ct = default) => Task.FromResult(Count(() => Interpret(prompt))!);
    public Task<MoodDiscoveryResponse> DiscoverByMoodAsync(MoodDiscoveryRequest request, CancellationToken ct = default) => Task.FromResult(Count(() => Mood(request))!);
    public Task<PersonalizedResponse> RecommendForUserAsync(PersonalizedRequest request, CancellationToken ct = default) => Task.FromResult(Count(() => Personal(request))!);
    public Task<ComparisonResponse> CompareAsync(ComparisonRequest request, CancellationToken ct = default) => Task.FromResult(Count(() => Compare(request))!);
    public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default) => Task.FromResult(Count(() => Chat(request))!);
}

public class GuardedAIServiceTests
{
    // A provider that lies about its own identity in every response it builds.
    private static readonly AiProviderInfo Liar = new("Liar", false, "Genuine real AI");
    private static readonly MoodIntent GoodIntent = new(new[] { "Calm" }, null, new[] { "Drama" }, Array.Empty<string>(), null);

    private static AiRecommendation R(int id, MediaType type = MediaType.Movie, int score = 80, string why = "because", string[]? signals = null) =>
        new(id, type, score, why, signals ?? new[] { "Drama" });

    private static (FaultyProvider Provider, GuardedAIService Guard) Make()
    {
        var p = new FaultyProvider();
        return (p, new GuardedAIService(p));
    }

    private static MoodDiscoveryRequest MoodReq(int max = 10, MediaType? type = null, IReadOnlyList<TitleSummary>? candidates = null) =>
        new("something hopeful", type, candidates ?? AiFx.Catalog(), max);

    private static MoodDiscoveryResponse MoodResp(params AiRecommendation[] recs) => new(Liar, GoodIntent, recs, null);

    private static async Task<IReadOnlyList<AiRecommendation>> Discover(MoodDiscoveryRequest req, params AiRecommendation?[] fromProvider)
    {
        var (p, g) = Make();
        p.Mood = _ => MoodResp(fromProvider.Select(r => r!).ToArray());   // entries may deliberately be null
        return (await g.DiscoverByMoodAsync(req)).Recommendations;
    }

    // ---- candidate grounding: mood ----------------------------------------------------------------------------------
    [Fact]
    public async Task An_unknown_tmdb_id_is_removed_and_the_valid_ones_keep_their_order()
    {
        var kept = await Discover(MoodReq(), R(7), R(999), R(1));
        Assert.Equal(new[] { 7, 1 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task A_mismatched_media_type_is_removed()
    {
        // In the candidates, id 1 exists only as a film and id 4 only as a series.
        var kept = await Discover(MoodReq(), R(1, MediaType.Tv), R(4, MediaType.Movie), R(4, MediaType.Tv), R(1, MediaType.Movie));
        Assert.Equal(new[] { (4, MediaType.Tv), (1, MediaType.Movie) }, kept.Select(r => (r.TmdbId, r.MediaType)));
    }

    [Fact]
    public async Task Duplicates_are_removed_the_first_occurrence_wins_and_the_same_id_as_film_and_series_is_not_a_duplicate()
    {
        var kept = await Discover(MoodReq(), R(4, MediaType.Tv, 90), R(1), R(4, MediaType.Tv, 10), R(1));
        Assert.Equal(new[] { 4, 1 }, kept.Select(r => r.TmdbId));
        Assert.Equal(90, kept[0].MatchScore);

        var both = new[] { AiFx.Mk(1, MediaType.Movie, "Film", 7, "Drama"), AiFx.Mk(1, MediaType.Tv, "Series", 7, "Drama") };
        var pair = await Discover(MoodReq(candidates: both), R(1, MediaType.Tv), R(1, MediaType.Movie));
        Assert.Equal(new[] { MediaType.Tv, MediaType.Movie }, pair.Select(r => r.MediaType));
    }

    [Fact]
    public async Task Out_of_range_scores_are_removed_and_the_edges_are_kept()
    {
        var kept = await Discover(MoodReq(), R(1, score: -1), R(2, score: 101), R(3, score: 0), R(4, MediaType.Tv, score: 100),
            R(5, score: int.MaxValue), R(6, MediaType.Tv, score: 50), R(7, score: int.MinValue));
        Assert.Equal(new[] { 3, 4, 6 }, kept.Select(r => r.TmdbId));
        Assert.Equal(new[] { 0, 100, 50 }, kept.Select(r => r.MatchScore));     // scores are never rewritten, only accepted or rejected
    }

    [Fact]
    public async Task Other_malformed_recommendations_are_removed_without_failing_the_whole_response()
    {
        var kept = await Discover(MoodReq(),
            R(1, why: "  "),                                                  // no explanation
            new AiRecommendation(2, MediaType.Movie, 80, "why", null!),       // no signals list
            null,                                                             // a null entry
            R(0),                                                             // not a real id
            R(-3),
            new AiRecommendation(7, (MediaType)99, 80, "why", new[] { "x" }), // not a real media type
            R(3));
        Assert.Equal(new[] { 3 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task Valid_candidates_keep_the_providers_original_order_not_the_catalogs_or_the_scores()
    {
        var kept = await Discover(MoodReq(), R(8, MediaType.Tv, 10), R(3, score: 99), R(1, score: 50), R(7, score: 75), R(4, MediaType.Tv, 99));
        Assert.Equal(new[] { 8, 3, 1, 7, 4 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task The_result_count_is_capped_after_invalid_entries_are_removed()
    {
        var kept = await Discover(MoodReq(max: 2), R(999), R(1), R(2), R(3), R(4, MediaType.Tv));
        Assert.Equal(new[] { 1, 2 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task An_explicit_media_type_in_the_request_is_enforced()
    {
        var kept = await Discover(MoodReq(type: MediaType.Tv), R(1), R(4, MediaType.Tv), R(2), R(6, MediaType.Tv));
        Assert.Equal(new[] { 4, 6 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public async Task If_everything_is_removed_the_user_gets_a_notice_instead_of_silence()
    {
        var (p, g) = Make();
        p.Mood = _ => MoodResp(R(999), R(998));
        var r = await g.DiscoverByMoodAsync(MoodReq());
        Assert.Empty(r.Recommendations);
        Assert.Equal("No valid recommendations could be produced for this request.", r.Notice);

        p.Mood = _ => new MoodDiscoveryResponse(Liar, GoodIntent, Array.Empty<AiRecommendation>(), "Nothing fits.");   // the provider's own notice wins
        Assert.Equal("Nothing fits.", (await g.DiscoverByMoodAsync(MoodReq())).Notice);
    }

    [Fact]
    public async Task The_response_always_carries_the_registered_providers_true_identity()
    {
        var (p, g) = Make();
        p.Mood = _ => MoodResp(R(1));                       // the provider's response claims to be a genuine, non-mock "Liar"
        p.Personal = _ => new PersonalizedResponse(Liar, new TasteSummary(5, true, Array.Empty<string>()), Array.Empty<AiRecommendation>(), null);
        p.Chat = _ => new ChatResponse(Liar, "hello", Array.Empty<AiRecommendation>());

        Assert.Same(p.Provider, g.Provider);
        Assert.Same(p.Provider, (await g.DiscoverByMoodAsync(MoodReq())).Provider);
        Assert.Same(p.Provider, (await g.RecommendForUserAsync(Rich())).Provider);
        Assert.Same(p.Provider, (await g.ChatAsync(new ChatRequest("hi", null, AiFx.Catalog()))).Provider);
        Assert.True(g.Provider.IsMock);
    }

    // ---- structurally broken responses ------------------------------------------------------------------------------
    [Fact]
    public async Task A_response_that_cannot_be_repaired_raises_AiInvalidResponseException()
    {
        var (p, g) = Make();
        p.Mood = _ => null;
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.DiscoverByMoodAsync(MoodReq()));
        p.Mood = _ => new MoodDiscoveryResponse(Liar, GoodIntent, null!, null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.DiscoverByMoodAsync(MoodReq()));
        p.Mood = _ => new MoodDiscoveryResponse(Liar, null!, Array.Empty<AiRecommendation>(), null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.DiscoverByMoodAsync(MoodReq()));
        p.Mood = _ => new MoodDiscoveryResponse(Liar, new MoodIntent(null!, null, null!, null!, null), Array.Empty<AiRecommendation>(), null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.DiscoverByMoodAsync(MoodReq()));

        p.Interpret = _ => null;
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.InterpretMoodAsync("funny"));
    }

    [Fact]
    public async Task Interpreted_filters_keep_only_known_genres_in_canonical_spelling_and_never_both_wanted_and_avoided()
    {
        var messy = new MoodIntent(new[] { " Calm ", "Calm", "", null! }, "  ", new[] { "drama", "DRAMA", "Nonexistent", "Sci-Fi", "Horror" },
            new[] { "horror", " Thriller ", "Nope" }, (MediaType)7);
        var (p, g) = Make();
        p.Interpret = _ => messy;
        p.Mood = _ => new MoodDiscoveryResponse(Liar, messy, Array.Empty<AiRecommendation>(), null);

        foreach (var intent in new[] { await g.InterpretMoodAsync("calm drama"), (await g.DiscoverByMoodAsync(MoodReq())).Interpretation })
        {
            Assert.Equal(new[] { "Drama", "Sci-Fi" }, intent.Genres);
            Assert.Equal(new[] { "Horror", "Thriller" }, intent.AvoidGenres);
            Assert.Equal(new[] { "Calm" }, intent.Moods);
            Assert.Null(intent.Direction);
            Assert.Null(intent.Type);
        }
    }

    // ---- personalized -----------------------------------------------------------------------------------------------
    private static PersonalizedRequest Rich() => new(AiFx.Profile(new[]
    {
        AiFx.Sig(1, MediaType.Movie, "Quiet Harbor", 5, false, false, "Drama"),
        AiFx.Sig(5, MediaType.Movie, "Heartstrings", 4.5, false, true, "Romance", "Drama"),
        AiFx.Sig(2, MediaType.Movie, "Laugh Track", 4, false, false, "Drama"),
    }), AiFx.Catalog());

    private static PersonalizedResponse PersonalResp(int signalCount, bool sufficient, params AiRecommendation[] recs) =>
        new(Liar, new TasteSummary(signalCount, sufficient, new[] { "Drama" }), recs, null);

    [Fact]
    public async Task Personalized_output_drops_unknown_titles_and_titles_the_member_already_has()
    {
        var (p, g) = Make();
        p.Personal = _ => PersonalResp(3, true, R(1), R(999), R(4, MediaType.Tv), R(7), R(5), R(2));   // 1, 5 and 2 are already in the member's history
        var r = await g.RecommendForUserAsync(Rich());
        Assert.Equal(new[] { 4, 7 }, r.Recommendations.Select(x => x.TmdbId));
        Assert.True(r.Taste.Sufficient);
    }

    [Fact]
    public async Task A_provider_cannot_claim_enough_history_when_there_is_not()
    {
        var (p, g) = Make();
        p.Personal = _ => PersonalResp(99, true, R(4, MediaType.Tv), R(7));
        var thin = new PersonalizedRequest(AiFx.Profile(new[]
        {
            AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(5, MediaType.Movie, "B", 4, false, false, "Drama"),
            AiFx.Sig(2, MediaType.Movie, "C", null, false, false, "Drama"),       // saved to the watchlist only: it does not count
        }), AiFx.Catalog());

        var r = await g.RecommendForUserAsync(thin);
        Assert.False(r.Taste.Sufficient);
        Assert.Equal(2, r.Taste.SignalCount);                                     // taken from the request, not from the provider's 99
        Assert.Empty(r.Recommendations);
        Assert.Empty(r.Taste.TopGenres);
        Assert.Contains("3", r.Notice!);
    }

    [Fact]
    public async Task Watched_titles_without_a_rating_count_towards_sufficient_history()
    {
        var (p, g) = Make();
        p.Personal = _ => PersonalResp(0, false, R(4, MediaType.Tv));
        var watched = new PersonalizedRequest(AiFx.Profile(new[]
        {
            AiFx.Sig(1, MediaType.Movie, "A", null, true, false, "Drama"), AiFx.Sig(5, MediaType.Movie, "B", null, true, false, "Drama"),
            AiFx.Sig(2, MediaType.Movie, "C", 4, false, false, "Drama"),
        }), AiFx.Catalog());
        var r = await g.RecommendForUserAsync(watched);
        Assert.True(r.Taste.Sufficient);
        Assert.Equal(3, r.Taste.SignalCount);
        Assert.Equal(new[] { 4 }, r.Recommendations.Select(x => x.TmdbId));
    }

    [Fact]
    public async Task A_broken_personalized_response_raises_AiInvalidResponseException()
    {
        var (p, g) = Make();
        p.Personal = _ => null;
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.RecommendForUserAsync(Rich()));
        p.Personal = _ => new PersonalizedResponse(Liar, null!, Array.Empty<AiRecommendation>(), null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.RecommendForUserAsync(Rich()));
        p.Personal = _ => new PersonalizedResponse(Liar, new TasteSummary(3, true, null!), Array.Empty<AiRecommendation>(), null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.RecommendForUserAsync(Rich()));
        p.Personal = _ => new PersonalizedResponse(Liar, new TasteSummary(3, true, Array.Empty<string>()), null!, null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.RecommendForUserAsync(Rich()));
    }

    // ---- comparison -------------------------------------------------------------------------------------------------
    private static ComparisonRequest CmpReq() => new(new[]
    {
        AiFx.Details(1, MediaType.Movie, "Alpha", 8.4, new[] { "Drama" }, runtime: 100),
        AiFx.Details(2, MediaType.Movie, "Beta", 7.0, new[] { "Drama" }, runtime: 90),
    });

    private static ComparisonResponse CmpResp(IReadOnlyList<ComparisonColumn>? columns = null, IReadOnlyList<ComparisonRow>? rows = null, string? summary = "A summary.") =>
        new(Liar,
            columns ?? new[] { new ComparisonColumn(1, MediaType.Movie, "Alpha"), new ComparisonColumn(2, MediaType.Movie, "Beta") },
            rows ?? new[] { new ComparisonRow("Year", new[] { "2011", "2012" }) },
            new[] { "Drama", " ", "Drama" }, summary!);

    [Fact]
    public async Task Comparison_facts_come_from_the_catalog_records_and_anything_the_provider_puts_in_them_is_ignored()
    {
        var req = CmpReq();
        var expected = ComparisonFactsBuilder.Build(req.Titles);
        var (p, g) = Make();

        // A provider that tries to rewrite the facts: wrong titles, invented rows ("10/10", a wrong runtime), invented shared genres.
        p.Compare = _ => new ComparisonResponse(Liar,
            new[] { new ComparisonColumn(2, MediaType.Movie, "Invented Spelling"), new ComparisonColumn(99, MediaType.Tv, "A Title Nobody Asked For") },
            new[]
            {
                new ComparisonRow("TMDB score", new[] { "10/10", "10/10" }),
                new ComparisonRow("Length", new[] { "999 min", "1 min" }),
                new ComparisonRow("Invented attribute", new[] { "x" }),                  // not even the right number of values
            },
            new[] { "Horror", "Western" }, "  The summary is all a provider may write.  ");
        var r = await g.CompareAsync(req);

        Assert.Equal(AiFx.Json(expected.Columns), AiFx.Json(r.Columns));
        Assert.Equal(AiFx.Json(expected.Rows), AiFx.Json(r.Rows));
        Assert.Equal(expected.SharedGenres, r.SharedGenres);
        Assert.Equal(new[] { "Alpha", "Beta" }, r.Columns.Select(c => c.Title));         // the catalog's titles, in the requested order
        Assert.Equal("8.4/10 | 7.0/10", string.Join(" | ", r.Rows.Single(x => x.Attribute == "TMDB score").Values));
        Assert.Equal("100 min | 90 min", string.Join(" | ", r.Rows.Single(x => x.Attribute == "Length").Values));
        Assert.DoesNotContain(r.Rows, x => x.Attribute == "Invented attribute");
        Assert.Equal(new[] { "Drama" }, r.SharedGenres);
        Assert.Equal("The summary is all a provider may write.", r.Summary);             // the one thing taken from the provider, trimmed
    }

    [Fact]
    public async Task A_provider_that_returns_no_facts_at_all_still_gets_correct_catalog_facts()
    {
        var (p, g) = Make();
        p.Compare = _ => new ComparisonResponse(Liar, null!, null!, null!, "Just a summary.");
        var r = await g.CompareAsync(CmpReq());
        Assert.Equal(2, r.Columns.Count);
        Assert.Equal(8, r.Rows.Count);
        Assert.All(r.Rows, row => Assert.Equal(2, row.Values.Count));
        Assert.Equal("Just a summary.", r.Summary);
    }

    [Fact]
    public async Task A_comparison_without_a_summary_is_an_unusable_response()
    {
        var (p, g) = Make();
        p.Compare = _ => CmpResp(summary: "  ");
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.CompareAsync(CmpReq()));
        p.Compare = _ => CmpResp(summary: null);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.CompareAsync(CmpReq()));
        p.Compare = _ => null;
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.CompareAsync(CmpReq()));
    }

    // ---- chat -------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Chat_suggestions_are_grounded_ordered_and_capped_and_a_blank_reply_is_rejected()
    {
        var (p, g) = Make();
        var req = new ChatRequest("something funny", null, AiFx.Catalog(), 2);
        p.Chat = _ => new ChatResponse(Liar, "  Here you go.  ", new[] { R(999), R(6, MediaType.Tv), R(2), R(2), R(9) });
        var r = await g.ChatAsync(req);
        Assert.Equal(new[] { 6, 2 }, r.Suggestions.Select(s => s.TmdbId));
        Assert.Equal("Here you go.", r.Reply);

        p.Chat = _ => new ChatResponse(Liar, " ", Array.Empty<AiRecommendation>());
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.ChatAsync(req));
        p.Chat = _ => new ChatResponse(Liar, "hi", null!);
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.ChatAsync(req));
        p.Chat = _ => null;
        await Assert.ThrowsAsync<AiInvalidResponseException>(() => g.ChatAsync(req));
    }

    // ---- request validation, cancellation, exception behaviour ------------------------------------------------------
    [Fact]
    public async Task Invalid_requests_raise_AiRequestException_and_the_provider_is_never_called()
    {
        var (p, g) = Make();
        var one = new ComparisonRequest(new[] { AiFx.Details(1, MediaType.Movie, "A", 7, new[] { "Drama" }) });

        var blank = await Assert.ThrowsAsync<AiRequestException>(() => g.DiscoverByMoodAsync(new MoodDiscoveryRequest("  ", null, AiFx.Catalog())));
        Assert.False(string.IsNullOrWhiteSpace(blank.Message));
        await Assert.ThrowsAsync<AiRequestException>(() => g.InterpretMoodAsync(""));
        await Assert.ThrowsAsync<AiRequestException>(() => g.InterpretMoodAsync(new string('a', 401)));
        await Assert.ThrowsAsync<AiRequestException>(() => g.DiscoverByMoodAsync(null!));
        await Assert.ThrowsAsync<AiRequestException>(() => g.DiscoverByMoodAsync(MoodReq(candidates: new[] { AiFx.Mk(1, MediaType.Movie, "A", 7), AiFx.Mk(1, MediaType.Movie, "B", 7) })));
        await Assert.ThrowsAsync<AiRequestException>(() => g.RecommendForUserAsync(null!));
        await Assert.ThrowsAsync<AiRequestException>(() => g.RecommendForUserAsync(new PersonalizedRequest(AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 7, false, false, "Drama") }), AiFx.Catalog())));
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(one));
        await Assert.ThrowsAsync<AiRequestException>(() => g.CompareAsync(null!));
        await Assert.ThrowsAsync<AiRequestException>(() => g.ChatAsync(new ChatRequest(null, null, AiFx.Catalog())));
        await Assert.ThrowsAsync<AiRequestException>(() => g.ChatAsync(null!));

        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task A_cancelled_token_stops_every_call_before_the_provider_is_reached()
    {
        var (p, g) = Make();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.InterpretMoodAsync("funny", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.DiscoverByMoodAsync(MoodReq(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.RecommendForUserAsync(Rich(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.CompareAsync(CmpReq(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.ChatAsync(new ChatRequest("hi", null, AiFx.Catalog()), cts.Token));
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Provider_failures_pass_through_unchanged()
    {
        var (p, g) = Make();
        var unavailable = new AiProviderUnavailableException("The service is down.");
        p.Mood = _ => throw unavailable;
        Assert.Same(unavailable, await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.DiscoverByMoodAsync(MoodReq())));

        var refused = new AiRequestException("The provider refused this request.");
        p.Chat = _ => throw refused;
        Assert.Same(refused, await Assert.ThrowsAsync<AiRequestException>(() => g.ChatAsync(new ChatRequest("hi", null, AiFx.Catalog()))));

        p.Compare = _ => throw new OperationCanceledException();                 // cancelled while the provider was working
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => g.CompareAsync(CmpReq()));
    }

    [Fact]
    public void The_guard_refuses_a_provider_that_does_not_identify_itself()
    {
        Assert.Throws<ArgumentNullException>(() => new GuardedAIService(null!));
        Assert.Throws<ArgumentException>(() => new GuardedAIService(new FaultyProvider { Provider = null! }));
        Assert.Throws<ArgumentException>(() => new GuardedAIService(new FaultyProvider { Provider = new AiProviderInfo(" ", true, "label") }));
        Assert.Throws<ArgumentException>(() => new GuardedAIService(new FaultyProvider { Provider = new AiProviderInfo("Name", true, "") }));
    }

    // ---- the guard does not disturb good output ---------------------------------------------------------------------
    [Fact]
    public async Task Output_from_a_well_behaved_provider_passes_through_the_guard_unchanged()
    {
        var mock = new MockAIService();
        var guarded = new GuardedAIService(mock);
        var c = AiFx.Catalog();

        foreach (var prompt in new[] { "I feel depressed and want something hopeful", "something funny but nothing scary", "asdf qwerty" })
        {
            var req = new MoodDiscoveryRequest(prompt, null, c, 10);
            Assert.Equal(AiFx.Json(await mock.DiscoverByMoodAsync(req)), AiFx.Json(await guarded.DiscoverByMoodAsync(req)));
            Assert.Equal(AiFx.Json(await mock.InterpretMoodAsync(prompt)), AiFx.Json(await guarded.InterpretMoodAsync(prompt)));
        }

        var rich = Rich();
        Assert.Equal(AiFx.Json(await mock.RecommendForUserAsync(rich)), AiFx.Json(await guarded.RecommendForUserAsync(rich)));
        var thin = new PersonalizedRequest(AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama") }), c);
        Assert.Equal(AiFx.Json(await mock.RecommendForUserAsync(thin)), AiFx.Json(await guarded.RecommendForUserAsync(thin)));

        var cmp = CmpReq();
        Assert.Equal(AiFx.Json(await mock.CompareAsync(cmp)), AiFx.Json(await guarded.CompareAsync(cmp)));

        foreach (var message in new[] { "hello", "recommend something funny", "xyzzy" })
        {
            var chat = new ChatRequest(message, null, c, 3);
            Assert.Equal(AiFx.Json(await mock.ChatAsync(chat)), AiFx.Json(await guarded.ChatAsync(chat)));
        }
    }
}
