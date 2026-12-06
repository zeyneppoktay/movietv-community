using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>Small fixtures shared by the AI tests. Titles are plain in-memory catalog records: no TMDB, no database.</summary>
internal static class AiFx
{
    public static TitleSummary Mk(int id, MediaType type, string title, double? vote, params string[] genres) =>
        new() { TmdbId = id, MediaType = type, Title = title, Year = 2000 + id, VoteAverage = vote, Genres = genres };

    public static IReadOnlyList<TitleSummary> Catalog() => new[]
    {
        Mk(1, MediaType.Movie, "Quiet Harbor", 7.8, "Drama"),
        Mk(2, MediaType.Movie, "Laugh Track", 7.1, "Comedy"),
        Mk(3, MediaType.Movie, "Night Terrors", 6.9, "Horror", "Thriller"),
        Mk(4, MediaType.Tv, "Starbound", 8.2, "Sci-Fi & Fantasy", "Drama"),
        Mk(5, MediaType.Movie, "Heartstrings", 7.5, "Romance", "Drama"),
        Mk(6, MediaType.Tv, "Cozy Corner", 7.9, "Comedy", "Family"),
        Mk(7, MediaType.Movie, "Deep Space Run", 8.0, "Sci-Fi", "Action"),
        Mk(8, MediaType.Tv, "Cold Case Files", 7.4, "Crime", "Mystery"),
        Mk(9, MediaType.Movie, "Scream Party", 6.0, "Comedy", "Horror"),
    };

    public static TitleDetails Details(int id, MediaType type, string title, double? vote, string[] genres, int? runtime = null, int? seasons = null, int? episodes = null) =>
        new()
        {
            TmdbId = id, MediaType = type, Title = title, Year = 2010 + id, VoteAverage = vote, Genres = genres,
            RuntimeMinutes = runtime, Seasons = seasons, Episodes = episodes, Overview = $"The story of {title}.",
            CreditLine = type == MediaType.Movie ? "Directed by A. Director" : "Created by A. Creator",
            Cast = new[] { new CastMember("Actor One", "Lead"), new CastMember("Actor Two", null) },
        };

    public static TasteSignal Sig(int id, MediaType type, string title, double? stars, bool watched = false, bool review = false, params string[] genres) =>
        new(id, type, title, genres, stars, watched, review);

    public static TasteProfileInput Profile(IReadOnlyList<TasteSignal> signals, string[]? favorites = null, string[]? avoid = null) =>
        new(signals, favorites ?? Array.Empty<string>(), avoid ?? Array.Empty<string>());

    public static string Json(object o) => JsonSerializer.Serialize(o);
}

// ---------------------------------------------------------------------------------------------------------------------------
// Service registration
// ---------------------------------------------------------------------------------------------------------------------------
public class AiRegistrationTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public AiRegistrationTests(AppFactory f) => _f = f;

    private static ServiceProvider Build(string? provider)
    {
        var data = new Dictionary<string, string?>();
        if (provider is not null) data["AI:Provider"] = provider;
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(data).Build();
        var services = new ServiceCollection();
        services.AddAiServices(cfg);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Mock_is_the_default_when_nothing_is_configured()
    {
        using var sp = Build(null);
        Assert.IsType<MockAIService>(sp.GetRequiredService<IAIProvider>());
        var ai = sp.GetRequiredService<IAIService>();
        Assert.IsType<GuardedAIService>(ai);           // the application never gets the raw provider
        Assert.True(ai.Provider.IsMock);
    }

    [Theory]
    [InlineData("Mock")]
    [InlineData("mock")]
    [InlineData("MOCK")]
    [InlineData("  Mock  ")]
    [InlineData("")]
    public void The_provider_name_is_case_insensitive_and_blank_means_Mock(string name)
    {
        using var sp = Build(name);
        Assert.IsType<MockAIService>(sp.GetRequiredService<IAIProvider>());
        Assert.IsType<GuardedAIService>(sp.GetRequiredService<IAIService>());
    }

    [Fact]
    public void The_Anthropic_name_is_reserved_and_fails_clearly_instead_of_silently_using_the_mock()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build("Anthropic"));
        Assert.Contains("future adapter", ex.Message);
        Assert.Contains("Mock", ex.Message);
    }

    [Fact]
    public void An_unknown_provider_is_a_startup_error_that_lists_the_supported_ones()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build("Bogus"));
        Assert.Contains("Bogus", ex.Message);
        Assert.Contains("Supported values", ex.Message);
    }

    [Fact]
    public void The_service_is_a_single_shared_instance()
    {
        using var sp = Build("Mock");
        using var a = sp.CreateScope();
        using var b = sp.CreateScope();
        Assert.Same(a.ServiceProvider.GetRequiredService<IAIService>(), b.ServiceProvider.GetRequiredService<IAIService>());
    }

    [Fact]
    public void The_real_app_host_registers_the_mock_by_default()
    {
        // AppFactory runs the real Program against a throw-away temp database, never the Development database.
        var config = _f.Services.GetRequiredService<IConfiguration>();
        Assert.Equal("Mock", config["AI:Provider"]);
        var ai = _f.Services.GetRequiredService<IAIService>();
        Assert.IsType<GuardedAIService>(ai);
        Assert.IsType<MockAIService>(_f.Services.GetRequiredService<IAIProvider>());
        Assert.Equal(AiOptions.MockProvider, ai.Provider.Name);
        Assert.True(ai.Provider.IsMock);
    }

    [Fact]
    public void A_provider_can_only_reach_the_application_through_the_guard()
    {
        // Providers implement IAIProvider only, so "services.AddSingleton<IAIService, SomeProvider>()" does not even compile.
        Assert.False(typeof(IAIService).IsAssignableFrom(typeof(MockAIService)));
        Assert.True(typeof(IAIProvider).IsAssignableFrom(typeof(MockAIService)));

        // Architecture guard: across the whole web assembly, GuardedAIService is the only class that implements IAIService.
        // A future adapter that implements IAIService directly (and so could skip the guard) fails this test.
        var implementers = typeof(IAIService).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IAIService).IsAssignableFrom(t)).ToList();
        Assert.Equal(new[] { typeof(GuardedAIService) }, implementers);
    }

    [Fact]
    public void No_provider_key_is_configured_anywhere_in_the_app()
    {
        var config = _f.Services.GetRequiredService<IConfiguration>();
        var keys = config.GetSection("AI").GetChildren().Select(c => c.Key).ToList();
        Assert.Contains("Provider", keys);
        Assert.DoesNotContain(keys, k => System.Text.RegularExpressions.Regex.IsMatch(k, "key|secret|token|endpoint|model|url", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        Assert.Equal("Mock", config["AI:Provider"]);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// DTO validation
// ---------------------------------------------------------------------------------------------------------------------------
public class AiDtoValidationTests
{
    private static MoodDiscoveryRequest Mood(string? prompt, IReadOnlyList<TitleSummary>? candidates = null, int max = 10) =>
        new(prompt, null, candidates ?? AiFx.Catalog(), max);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_mood_prompt_is_invalid(string? prompt) => Assert.NotNull(Mood(prompt).Validate());

    [Fact]
    public void The_prompt_limit_is_400_characters_after_trimming()
    {
        Assert.Null(Mood(new string('a', 400)).Validate());
        Assert.Null(Mood("  " + new string('a', 400) + "  ").Validate());
        Assert.NotNull(Mood(new string('a', 401)).Validate());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(21)]
    public void The_number_of_results_must_be_1_to_20(int max) => Assert.NotNull(Mood("funny", null, max).Validate());

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void The_edge_result_counts_are_valid(int max) => Assert.Null(Mood("funny", null, max).Validate());

    [Fact]
    public void Candidates_are_required_because_the_ai_may_only_choose_from_the_catalog()
    {
        Assert.NotNull(new MoodDiscoveryRequest("funny", null, null!, 5).Validate());
        Assert.Null(Mood("funny", Array.Empty<TitleSummary>()).Validate());   // an empty list is allowed: the answer is simply "nothing fits"
    }

    [Fact]
    public void Candidates_must_be_unique_per_type_and_id_but_movie_and_tv_may_share_an_id()
    {
        var dup = new[] { AiFx.Mk(1, MediaType.Movie, "A", 7, "Drama"), AiFx.Mk(1, MediaType.Movie, "B", 7, "Drama") };
        var ok = new[] { AiFx.Mk(1, MediaType.Movie, "A", 7, "Drama"), AiFx.Mk(1, MediaType.Tv, "B", 7, "Drama") };
        Assert.NotNull(Mood("funny", dup).Validate());
        Assert.Null(Mood("funny", ok).Validate());
    }

    [Fact]
    public void Candidates_need_an_id_and_a_title_and_are_capped_at_100()
    {
        Assert.NotNull(Mood("funny", new[] { AiFx.Mk(0, MediaType.Movie, "A", 7) }).Validate());
        Assert.NotNull(Mood("funny", new[] { AiFx.Mk(5, MediaType.Movie, "  ", 7) }).Validate());
        var many = Enumerable.Range(1, 101).Select(i => AiFx.Mk(i, MediaType.Movie, "T" + i, 7)).ToList();
        Assert.NotNull(Mood("funny", many).Validate());
        Assert.Null(Mood("funny", many.Take(100).ToList()).Validate());
    }

    private static PersonalizedRequest Personal(params TasteSignal[] signals) => new(AiFx.Profile(signals), AiFx.Catalog());

    [Theory]
    [InlineData(0.0)]
    [InlineData(5.5)]
    [InlineData(3.3)]
    [InlineData(-1.0)]
    public void Ratings_outside_half_star_steps_from_0_5_to_5_are_invalid(double stars) =>
        Assert.NotNull(Personal(AiFx.Sig(1, MediaType.Movie, "A", stars, false, false, "Drama")).Validate());

    [Fact]
    public void Valid_taste_signals_pass_and_an_unrated_watched_title_is_allowed()
    {
        Assert.Null(Personal(AiFx.Sig(1, MediaType.Movie, "A", 4.5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "B", null, true, false, "Comedy")).Validate());
    }

    [Fact]
    public void Taste_signals_must_be_complete_unique_and_capped()
    {
        Assert.NotNull(Personal(AiFx.Sig(0, MediaType.Movie, "A", 4, false, false, "Drama")).Validate());
        Assert.NotNull(Personal(AiFx.Sig(1, MediaType.Movie, " ", 4, false, false, "Drama")).Validate());
        Assert.NotNull(Personal(AiFx.Sig(1, MediaType.Movie, "A", 4, false, false, "Drama"), AiFx.Sig(1, MediaType.Movie, "A", 4, false, false, "Drama")).Validate());
        var tooMany = Enumerable.Range(1, 201).Select(i => AiFx.Sig(i, MediaType.Movie, "T" + i, 4, false, false, "Drama")).ToArray();
        Assert.NotNull(Personal(tooMany).Validate());
        Assert.NotNull(new PersonalizedRequest(null!, AiFx.Catalog()).Validate());
    }

    [Fact]
    public void Ai_requests_carry_no_user_identity()
    {
        var forbidden = new[] { "UserId", "UserName", "User", "Email", "DisplayName" };
        foreach (var type in new[] { typeof(TasteSignal), typeof(TasteProfileInput), typeof(PersonalizedRequest), typeof(MoodDiscoveryRequest), typeof(ChatRequest), typeof(ComparisonRequest) })
            Assert.Empty(type.GetProperties().Select(p => p.Name).Intersect(forbidden, StringComparer.OrdinalIgnoreCase));
    }

    private static ComparisonRequest Compare(params TitleDetails[] titles) => new(titles);

    [Fact]
    public void A_comparison_needs_two_or_three_distinct_titles_of_the_same_type()
    {
        TitleDetails D(int id, MediaType t = MediaType.Movie) => AiFx.Details(id, t, "T" + id, 7, new[] { "Drama" }, 100);
        Assert.NotNull(Compare(D(1)).Validate());
        Assert.Null(Compare(D(1), D(2)).Validate());
        Assert.Null(Compare(D(1), D(2), D(3)).Validate());
        Assert.NotNull(Compare(D(1), D(2), D(3), D(4)).Validate());      // three is the limit
        Assert.NotNull(Compare(D(1), D(1)).Validate());                  // the same title twice
        Assert.Equal("Compare films with films, or TV series with TV series.", Compare(D(1), D(1, MediaType.Tv)).Validate());   // a film and a series: not comparable
        Assert.Null(Compare(D(1, MediaType.Tv), D(2, MediaType.Tv)).Validate());
        Assert.NotNull(new ComparisonRequest(null!).Validate());
    }

    [Fact]
    public void A_comparison_question_is_optional_and_limited_in_length()
    {
        TitleDetails D(int id) => AiFx.Details(id, MediaType.Movie, "T" + id, 7, new[] { "Drama" }, 100);
        var titles = new[] { D(1), D(2) };
        Assert.Null(new ComparisonRequest(titles).Validate());
        Assert.Null(new ComparisonRequest(titles, null, "   ").Validate());                                  // blank is the same as none
        Assert.Null(new ComparisonRequest(titles, null, new string('a', AiLimits.MaxCompareQuestionLength)).Validate());
        Assert.Contains("at most", new ComparisonRequest(titles, null, new string('a', AiLimits.MaxCompareQuestionLength + 1)).Validate());
        Assert.Null(new ComparisonRequest(titles, null, "  Which is longer?  ").CleanQuestion is "Which is longer?" ? null : "question not trimmed");
        Assert.Null(new ComparisonRequest(titles, null, "  ").CleanQuestion);
        Assert.NotNull(new ComparisonRequest(titles, new CommunityRatingDto?[] { null }).Validate());         // one community entry per title
    }

    [Fact]
    public void Chat_messages_and_history_are_limited()
    {
        var c = AiFx.Catalog();
        Assert.Null(new ChatRequest("hello", null, c).Validate());
        Assert.NotNull(new ChatRequest("  ", null, c).Validate());
        Assert.Null(new ChatRequest(new string('a', 1000), null, c).Validate());
        Assert.NotNull(new ChatRequest(new string('a', 1001), null, c).Validate());

        var history = Enumerable.Range(0, 20).Select(i => new ChatMessage(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, "m" + i)).ToList();
        Assert.Null(new ChatRequest("hi", history, c).Validate());
        history.Add(new ChatMessage(ChatRole.User, "one too many"));
        Assert.NotNull(new ChatRequest("hi", history, c).Validate());

        Assert.NotNull(new ChatRequest("hi", new[] { new ChatMessage((ChatRole)99, "x") }, c).Validate());
        Assert.NotNull(new ChatRequest("hi", new[] { new ChatMessage(ChatRole.User, " ") }, c).Validate());
        Assert.NotNull(new ChatRequest("hi", null, c, 0).Validate());
    }

    [Fact]
    public void The_score_is_always_clamped_to_0_to_100()
    {
        Assert.Equal(0, AiRules.ClampScore(-5));
        Assert.Equal(100, AiRules.ClampScore(180));
        Assert.Equal(56, AiRules.ClampScore(55.5));
        Assert.Equal(55, AiRules.ClampScore(55.4));
    }

    [Fact]
    public void A_recommendation_holds_only_a_catalog_reference_and_the_ai_s_own_judgement()
    {
        // No title, poster, year or rating: those can only be looked up from the catalog, so the AI cannot invent them.
        var names = typeof(AiRecommendation).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Explanation", "MatchScore", "MatchedSignals", "MediaType", "TmdbId" }, names);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// Grounding guard
// ---------------------------------------------------------------------------------------------------------------------------
public class AiGroundingTests
{
    private static AiRecommendation Rec(int id, MediaType type) => new(id, type, 80, "why", new[] { "Drama" });

    [Fact]
    public void References_to_titles_that_are_not_candidates_are_dropped_and_the_order_is_kept()
    {
        var candidates = AiFx.Catalog();
        var recs = new[] { Rec(7, MediaType.Movie), Rec(999, MediaType.Movie), Rec(1, MediaType.Movie) };
        var kept = AiGrounding.RestrictToCandidates(recs, candidates);
        Assert.Equal(new[] { 7, 1 }, kept.Select(r => r.TmdbId));
    }

    [Fact]
    public void The_media_type_matters_and_repeats_are_removed()
    {
        var candidates = AiFx.Catalog();                           // id 1 exists only as a Movie
        var kept = AiGrounding.RestrictToCandidates(new[] { Rec(1, MediaType.Tv), Rec(1, MediaType.Movie), Rec(1, MediaType.Movie) }, candidates);
        Assert.Single(kept);
        Assert.Equal(MediaType.Movie, kept[0].MediaType);
        Assert.True(AiGrounding.IsGrounded(Rec(4, MediaType.Tv), candidates));
        Assert.False(AiGrounding.IsGrounded(Rec(4, MediaType.Movie), candidates));
    }
}
