using System.Text.Json;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The router as a provider behind the real guard, with fake providers. It proves the whole path: classification, the privacy gate, the
/// prompts that would leave the server, JSON parsing, the labelled Mock fallback, and that the guard still cleans what a provider returns.
/// </summary>
public class AiRoutedProviderTests
{
    private static GuardedAIService Guard(RouterRig rig) => new(new RoutedAIProvider(rig.Router));

    private static string Recs(params (int Id, string Type)[] items) =>
        JsonSerializer.Serialize(new { recommendations = items.Select(i => new { id = i.Id, type = i.Type, score = 88, why = "fits well", signals = new[] { "Drama" } }), notice = (string?)null });

    private static (int Id, string Type) Slug(TitleSummary t) => (t.TmdbId, t.MediaType == MediaType.Movie ? "movie" : "tv");

    private static PersonalizedRequest Profile(IReadOnlyList<TitleSummary> candidates) => new(
        new TasteProfileInput(Enumerable.Range(1, 4).Select(i => new TasteSignal(100 + i, MediaType.Movie, "Seen " + i, new[] { "Drama" }, 4.5, true, false)).ToList(), new[] { "Drama" }, new[] { "Horror" }),
        candidates, 5);

    // ---- a real provider answers, the guard still cleans, the label is the true provider ----------------------------
    [Fact]
    public async Task A_local_provider_answers_a_mood_request_and_the_response_is_labelled_with_it_not_as_the_demo_ai()
    {
        var candidates = AiFx.Catalog();
        var local = new FakeLlm("ollama-local").Returns(JsonSerializer.Serialize(new
        {
            intent = new { moods = new[] { "Hopeful" }, direction = (string?)null, genres = new[] { "Drama" }, avoidGenres = Array.Empty<string>(), type = (string?)null },
            recommendations = new object[] { new { id = candidates[0].TmdbId, type = Slug(candidates[0]).Type, score = 91, why = "fits", signals = new[] { "Drama" } }, new { id = 987654, type = "movie", score = 99, why = "invented", signals = Array.Empty<string>() } },
        }));
        var rig = RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true));
        var r = await Guard(rig).DiscoverByMoodAsync(new MoodDiscoveryRequest("something hopeful", null, candidates, 5));

        Assert.False(r.Provider.IsMock); Assert.Equal("ollama-local", r.Provider.Name);
        Assert.Single(r.Recommendations); Assert.Equal(candidates[0].TmdbId, r.Recommendations[0].TmdbId);   // the invented id was removed by the guard
        Assert.Contains("Drama", r.Interpretation.Genres);
    }

    [Fact]
    public async Task All_five_capabilities_work_through_a_provider_and_parse_its_json()
    {
        var c = AiFx.Catalog();
        var intent = JsonSerializer.Serialize(new { moods = new[] { "Calm" }, direction = "gentle", genres = new[] { "Drama" }, avoidGenres = Array.Empty<string>(), type = "movie" });
        var chat = JsonSerializer.Serialize(new { reply = "Try this one.", suggestions = new[] { new { id = c[0].TmdbId, type = Slug(c[0]).Type, score = 80, why = "fits", signals = Array.Empty<string>() } } });
        var compare = JsonSerializer.Serialize(new { summary = "Here is how the two titles compare.", insights = new[] { new { kind = "similarity", text = "Both are films.", basis = new[] { "type" } } }, answer = (string?)null });
        var personal = JsonSerializer.Serialize(new { taste = new { topGenres = new[] { "Drama" } }, recommendations = new[] { new { id = c[0].TmdbId, type = Slug(c[0]).Type, score = 77, why = "you like drama", signals = new[] { "Drama" } } } });

        var local = new FakeLlm("ollama-local");
        local.Handler = (r, _) =>
        {
            var u = r.Messages[1].Content;
            var text = u.StartsWith("Turn the request") ? intent : u.StartsWith("Conversation") ? chat : u.StartsWith("Compare") ? compare : u.StartsWith("The member") ? personal : Recs(Slug(c[0]));
            return Task.FromResult(FakeLlm.Reply(text)(r));
        };
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));

        var i = await g.InterpretMoodAsync("a calm film");
        Assert.Contains("Calm", i.Moods); Assert.Equal(MediaType.Movie, i.Type);
        Assert.Equal("Try this one.", (await g.ChatAsync(new ChatRequest("suggest a gentle film", null, c, 3))).Reply);
        var p = await g.RecommendForUserAsync(Profile(c));
        Assert.Contains("Drama", p.Taste.TopGenres); Assert.False(p.Provider.IsMock);
        var films = new[] { CmpFx.Film(1, "Alpha", genres: new[] { "Drama" }), CmpFx.Film(2, "Beta", genres: new[] { "Drama" }) };
        var cmp = await g.CompareAsync(new ComparisonRequest(films, null, "which is longer?"));
        Assert.Equal("Here is how the two titles compare.", cmp.Summary); Assert.False(cmp.Provider.IsMock);
        var mood = await g.DiscoverByMoodAsync(new MoodDiscoveryRequest("something calm", null, c, 5));
        Assert.False(mood.Provider.IsMock); Assert.Single(mood.Recommendations);
        Assert.Equal(5, local.Calls);   // one provider call per capability
    }

    // ---- privacy gate end to end ------------------------------------------------------------------------------------
    [Fact]
    public async Task Member_derived_requests_never_reach_a_cloud_provider_and_without_Ollama_only_chat_gets_the_labelled_demo_AI()
    {
        var cloud = new FakeLlm("groq").Returns(Recs((1, "movie")));
        var rig = RouterRig.Create(new Spec("groq", cloud, Public: true, Member: false));
        var g = Guard(rig);
        var candidates = AiFx.Catalog();

        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.DiscoverByMoodAsync(new MoodDiscoveryRequest("something hopeful", null, candidates, 5)));
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.RecommendForUserAsync(Profile(candidates)));
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.CompareAsync(new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }, null, "any question")));   // a question is user text
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.InterpretMoodAsync("a calm film"));
        Assert.Equal(0, cloud.Calls);                                                    // the cloud provider received nothing at all
        Assert.DoesNotContain(rig.Drain().Usage, u => u.Gateway == "mock");              // and no stand-in answer was produced
        Assert.True((await g.ChatAsync(new ChatRequest("suggest a gentle film", null, candidates, 3))).Provider.IsMock);   // chat: local, then demo
        Assert.Equal(0, cloud.Calls);
    }

    [Fact]
    public async Task A_public_compare_without_a_question_may_use_an_approved_cloud_provider()
    {
        var cloud = new FakeLlm("groq").Returns(JsonSerializer.Serialize(new { summary = "A short comparison of the two titles.", insights = Array.Empty<object>(), answer = (string?)null }));
        var g = Guard(RouterRig.Create(new Spec("groq", cloud, Public: true, Member: false)));
        var r = await g.CompareAsync(new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }));
        Assert.False(r.Provider.IsMock); Assert.Equal("groq", r.Provider.Name); Assert.Equal(1, cloud.Calls);
    }

    // ---- fallback to the mock ---------------------------------------------------------------------------------------
    [Fact]
    public async Task When_the_provider_fails_the_mock_answers_labelled_as_the_mock_with_a_notice()
    {
        var cloud = new FakeLlm("groq").Throws(LlmFailureKind.Unavailable, status: 503);
        var rig = RouterRig.Create(new Spec("groq", cloud, Public: true, Member: false));
        var r = await Guard(rig).CompareAsync(new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }));
        Assert.True(r.Provider.IsMock); Assert.Equal(RoutedAIProvider.FallbackNotice, r.Notice);   // never a real-looking answer
        var rows = rig.Drain().Usage;
        Assert.Equal(new[] { "unavailable", "mock_fallback" }, rows.Select(x => x.Outcome));
    }

    [Fact]
    public async Task A_reply_that_is_not_valid_json_falls_back_to_the_mock_for_a_public_request_and_chat_and_fails_for_other_member_requests()
    {
        var local = new FakeLlm("ollama-local").Returns("Sure! Here are some films you might like.");
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));
        Assert.True((await g.CompareAsync(new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }))).Provider.IsMock);
        Assert.True((await g.ChatAsync(new ChatRequest("suggest a gentle film", null, AiFx.Catalog(), 3))).Provider.IsMock);
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => g.InterpretMoodAsync("a calm film"));
    }

    [Fact]
    public async Task With_no_provider_configured_a_public_request_is_answered_exactly_like_the_plain_mock()
    {
        var g = Guard(RouterRig.Create());
        var plain = new GuardedAIService(new MockAIService());
        var req = new ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") });
        var routed = await g.CompareAsync(req); var direct = await plain.CompareAsync(req);
        Assert.True(routed.Provider.IsMock); Assert.Equal(direct.Summary, routed.Summary);
        Assert.Null(routed.Notice);                                                      // no provider was even tried, so there is nothing to apologise for
    }

    // ---- what actually leaves the server ----------------------------------------------------------------------------
    [Fact]
    public async Task Text_a_member_typed_is_scrubbed_before_it_is_sent()
    {
        var local = new FakeLlm("ollama-local");
        local.Handler = (r, _) => Task.FromResult(FakeLlm.Reply(r.Messages[1].Content.StartsWith("Conversation") ? "{\"reply\":\"Here is an idea.\",\"suggestions\":[]}" : Recs(Slug(AiFx.Catalog()[0])))(r));   // each request gets a usable reply
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));
        await g.DiscoverByMoodAsync(new MoodDiscoveryRequest("a cosy film, mail me at bob@example.com or call +90 555 123 45 67 https://evil.example/x", null, AiFx.Catalog(), 5));
        await g.ChatAsync(new ChatRequest("hi, I am bob@example.com", new[] { new ChatMessage(ChatRole.User, "my number is 0212 555 01 00") }, AiFx.Catalog(), 3));
        var sent = string.Join('\n', local.Requests.SelectMany(r => r.Messages).Select(m => m.Content));
        Assert.DoesNotContain("bob@example.com", sent); Assert.DoesNotContain("555", sent); Assert.DoesNotContain("evil.example", sent);
        Assert.Contains("[email]", sent);
    }

    [Fact]
    public async Task Prompts_carry_catalog_and_taste_signals_only_and_are_trimmed_to_the_providers_size_limit()
    {
        var many = Enumerable.Range(1, 90).Select(i => AiFx.Mk(i, MediaType.Movie, "Film number " + i, 7, "Drama")).ToList();
        var small = new FakeLlm("ollama-local", maxPromptChars: 4000).Returns(Recs((1, "movie")));
        await Guard(RouterRig.Create(new Spec("ollama-local", small, AiPool.Local, Member: true))).DiscoverByMoodAsync(new MoodDiscoveryRequest("anything", null, many, 5));
        var lines = small.Requests[0].Messages[1].Content.Split('\n').Count(l => l.Contains("|movie|Film number"));
        Assert.InRange(lines, 1, 60);                                                    // a small local model is not sent all 90 candidates

        var big = new FakeLlm("ollama-local").Returns(Recs((1, "movie")));
        await Guard(RouterRig.Create(new Spec("ollama-local", big, AiPool.Local, Member: true))).DiscoverByMoodAsync(new MoodDiscoveryRequest("anything", null, many, 5));
        Assert.Equal(90, big.Requests[0].Messages[1].Content.Split('\n').Count(l => l.Contains("|movie|Film number")));

        var profile = new FakeLlm("ollama-local").Returns(JsonSerializer.Serialize(new { taste = new { topGenres = new[] { "Drama" } }, recommendations = Array.Empty<object>() }));
        await Guard(RouterRig.Create(new Spec("ollama-local", profile, AiPool.Local, Member: true))).RecommendForUserAsync(Profile(AiFx.Catalog()));
        var prompt = profile.Requests[0].Messages[1].Content;
        Assert.Contains("Seen 1|movie|Drama|4.5|watched", prompt);                       // titles, genres and stars: the signals the feature needs
        Assert.DoesNotContain("userId", prompt, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("@", prompt);
    }

    [Fact]
    public async Task The_json_mode_flag_and_the_capability_token_cap_are_sent_with_every_request()
    {
        var local = new FakeLlm("ollama-local").Returns(Recs(Slug(AiFx.Catalog()[0])));
        await Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true))).DiscoverByMoodAsync(new MoodDiscoveryRequest("x y", null, AiFx.Catalog(), 5));
        Assert.True(local.Requests[0].JsonOutput); Assert.Equal(800, local.Requests[0].MaxOutputTokens);
        Assert.Contains("JSON", local.Requests[0].Messages[0].Content);
        Assert.Contains("first column of its candidate line", local.Requests[0].Messages[0].Content);   // small models otherwise answer with a counter (0, 1, 2) instead of the real id
    }

    // ---- small local models misuse the score scale and echo the prompt's placeholders ------------------------------------
    private static async Task<IReadOnlyList<AiRecommendation>> RawRecs(string json)
    {
        var local = new FakeLlm("ollama-local").Returns(json);
        var provider = new RoutedAIProvider(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)).Router);
        return (await provider.DiscoverByMoodAsync(new MoodDiscoveryRequest("anything calm", null, AiFx.Catalog(), 5))).Recommendations;
    }

    private static string Scored(params (int Id, double Score)[] items) =>
        JsonSerializer.Serialize(new { recommendations = items.Select(i => new { id = i.Id, type = "movie", score = i.Score, why = "fits", signals = new[] { "Drama" } }) });

    [Fact]
    public async Task Scores_on_a_zero_to_one_or_one_to_ten_scale_are_put_on_a_zero_to_one_hundred_scale()
    {
        var c = AiFx.Catalog();
        Assert.Equal(new[] { 90, 70 }, (await RawRecs(Scored((c[0].TmdbId, 0.9), (c[1].TmdbId, 0.7)))).Select(r => r.MatchScore));
        Assert.Equal(new[] { 80, 60 }, (await RawRecs(Scored((c[0].TmdbId, 8), (c[1].TmdbId, 6)))).Select(r => r.MatchScore));
        Assert.Equal(new[] { 92, 55 }, (await RawRecs(Scored((c[0].TmdbId, 92), (c[1].TmdbId, 55)))).Select(r => r.MatchScore));   // a sensible scale is left alone
    }

    [Fact]
    public async Task Identical_or_unusable_scores_fall_back_to_the_order_the_model_gave()
    {
        var c = AiFx.Catalog();
        Assert.Equal(new[] { 95, 90, 85 }, (await RawRecs(Scored((c[0].TmdbId, 1), (c[1].TmdbId, 1), (c[2].TmdbId, 1)))).Select(r => r.MatchScore));   // the "1%" seen from a real local model
        Assert.Equal(new[] { 95, 90 }, (await RawRecs(Scored((c[0].TmdbId, 70), (c[1].TmdbId, 70)))).Select(r => r.MatchScore));
        Assert.Equal(new[] { 95, 90, 85 }, (await RawRecs(Scored((c[0].TmdbId, 85), (c[1].TmdbId, 9), (c[2].TmdbId, 9)))).Select(r => r.MatchScore));   // "85, 9, 9" seen from granite in the chat: mixed scales are not trusted
    }

    [Fact]
    public async Task Placeholder_text_echoed_from_the_prompt_is_dropped()
    {
        var c = AiFx.Catalog();
        // The second entry is a usable one: a reply holding only echoed placeholders is treated as a provider failure.
        var json = JsonSerializer.Serialize(new { recommendations = new[] { new { id = c[0].TmdbId, type = "movie", score = 80, why = "a short sentence in your own words", signals = new[] { "genre or mood that matched", "Drama" } }, new { id = c[1].TmdbId, type = "movie", score = 70, why = "fits", signals = new[] { "Drama" } } } });
        var rec = (await RawRecs(json))[0];
        Assert.Equal(new[] { "Drama" }, rec.MatchedSignals); Assert.Equal(string.Empty, rec.Explanation);
    }

    [Fact]
    public async Task An_avoid_list_that_covers_most_genres_is_ignored_so_a_small_model_cannot_empty_the_candidate_pool()
    {
        var all = new[] { "Horror", "Thriller", "Action", "Adventure", "Sci-Fi", "Crime", "Mystery", "Drama", "History", "War", "Comedy", "Animation", "Fantasy", "Documentary" };
        var local = new FakeLlm("ollama-local").Returns(JsonSerializer.Serialize(new { moods = new[] { "hopeful", "calm" }, direction = "or null", genres = new[] { "Romance", "Family" }, avoidGenres = all, type = "movie|tv" }));
        var provider = new RoutedAIProvider(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)).Router);
        var intent = await provider.InterpretMoodAsync("something calm and hopeful");
        Assert.Equal(new[] { "Romance", "Family" }, intent.Genres);
        Assert.Empty(intent.AvoidGenres);                                                  // the dumped list is dropped
        Assert.Null(intent.Direction); Assert.Null(intent.Type);                           // echoed example text ("or null", "movie|tv") is not a value

        var few = new FakeLlm("ollama-local").Returns(JsonSerializer.Serialize(new { moods = new[] { "tense" }, genres = new[] { "Thriller" }, avoidGenres = new[] { "Horror" }, type = "movie" }));
        var keep = await new RoutedAIProvider(RouterRig.Create(new Spec("ollama-local", few, AiPool.Local, Member: true)).Router).InterpretMoodAsync("a thriller, no horror");
        Assert.Equal(new[] { "Horror" }, keep.AvoidGenres); Assert.Equal(MediaType.Movie, keep.Type);   // a real, short avoid list is kept
    }

    [Fact]
    public async Task No_provider_is_asked_when_there_are_no_candidates_and_the_count_requested_never_exceeds_the_candidates_offered()
    {
        var local = new FakeLlm("ollama-local").Returns(Recs(Slug(AiFx.Catalog()[0])));
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));
        var none = await g.DiscoverByMoodAsync(new MoodDiscoveryRequest("anything", null, Array.Empty<TitleSummary>(), 12));
        Assert.Equal(0, local.Calls); Assert.True(none.Provider.IsMock); Assert.Empty(none.Recommendations);   // nothing to rank: no slow call that could only invent titles

        var two = AiFx.Catalog().Take(2).ToList();
        await g.DiscoverByMoodAsync(new MoodDiscoveryRequest("anything", null, two, 12));
        var prompt = local.Requests.Single().Messages[1].Content;
        Assert.Contains("Choose up to 2 of the best matching candidates", prompt); Assert.Contains("only 2 candidates", prompt);   // 12 were requested, 2 were offered
    }

    [Fact]
    public async Task Long_genre_names_and_a_single_mood_string_from_a_small_model_are_understood_and_a_stray_or_is_not_a_direction()
    {
        // what granite3.3:2b really answered for "mind-bending science fiction"
        var local = new FakeLlm("ollama-local").Returns("{\"genres\":[\"Science Fiction\"],\"direction\":\"or\",\"mood\":\"Mind-bending\",\"avoidGenres\":[],\"type\":\"movie\"}");
        var provider = new RoutedAIProvider(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)).Router);
        var intent = await provider.InterpretMoodAsync("mind-bending science fiction");
        Assert.Equal(new[] { "Sci-Fi" }, intent.Genres);
        Assert.Equal(new[] { "Mind-bending" }, intent.Moods);
        Assert.Null(intent.Direction);
        Assert.Equal(MediaType.Movie, intent.Type);
    }

    [Fact]
    public async Task The_chat_prompt_forbids_titles_outside_the_candidates_titles_already_loved_and_answering_off_topic_questions()
    {
        var local = new FakeLlm("ollama-local").Returns("{\"reply\":\"Try this one.\",\"suggestions\":[]}");
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));
        await g.ChatAsync(new ChatRequest("I loved Inception, what next?", null, AiFx.Catalog(), 3));
        var user = local.Requests.Single().Messages[1].Content;
        Assert.Contains("mention only titles from the candidate list", user);
        Assert.Contains("already seen or loved", user);
        Assert.Contains("not about movies or TV", user);   // small models otherwise invent a title (granite named one that is not in the catalog) or answer trivia
    }

    [Fact]
    public async Task Personalized_answers_say_only_what_the_server_knows_about_the_member_and_never_what_the_model_claims()
    {
        var c = AiFx.Catalog();     // 1 Quiet Harbor (Drama), 2 Laugh Track (Comedy), 3 Night Terrors (Horror, Thriller), 5 Heartstrings (Romance, Drama), 7 Deep Space Run (Sci-Fi, Action)
        // history: loved two dramas, hated a sci-fi film; avoids Horror. IDs 101..103 are the member's own titles.
        var profile = new TasteProfileInput(new[]
        {
            new TasteSignal(101, MediaType.Movie, "Drama One", new[] { "Drama" }, 5.0, true, false),
            new TasteSignal(102, MediaType.Movie, "Drama Two", new[] { "Drama", "Romance" }, 4.5, true, false),
            new TasteSignal(103, MediaType.Movie, "Space Flop", new[] { "Sci-Fi", "Action" }, 1.5, true, false),
            new TasteSignal(104, MediaType.Movie, "Drama Three", new[] { "Drama" }, 4.0, true, false),
            new TasteSignal(105, MediaType.Movie, "Laughs", new[] { "Comedy" }, 3.0, true, false),
        }, Array.Empty<string>(), new[] { "Horror" });
        var request = new PersonalizedRequest(profile, c, 5);
        // the model invents a taste ("Westerns"), a history ("you loved Heat") and recommends a disliked genre, an avoided genre and a title the member already has
        var json = JsonSerializer.Serialize(new
        {
            taste = new { topGenres = new[] { "Westerns", "Musicals" } },
            recommendations = new object[]
            {
                new { id = 7, type = "movie", score = 95, why = "You loved Heat and Westerns, so you will love this", signals = new[] { "Westerns" } },
                new { id = 3, type = "movie", score = 90, why = "Because you love horror", signals = new[] { "Horror" } },
                new { id = 5, type = "movie", score = 85, why = "Your favourite director made it", signals = new[] { "Romance" } },
                new { id = 1, type = "movie", score = 80, why = "You already know it", signals = new[] { "Drama" } },
            },
        });
        var local = new FakeLlm("ollama-local").Returns(json);
        var r = await Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true))).RecommendForUserAsync(request);

        Assert.DoesNotContain("Westerns", r.Taste.TopGenres);                       // the summary comes from the member's own ratings
        Assert.Contains("Drama", r.Taste.TopGenres); Assert.DoesNotContain("Sci-Fi", r.Taste.TopGenres);
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 7);               // only genres the member rated low: no real reason to recommend it
        Assert.DoesNotContain(r.Recommendations, x => x.TmdbId == 3);               // a genre the member avoids
        var heart = Assert.Single(r.Recommendations, x => x.TmdbId == 5);
        Assert.Equal(85, heart.MatchScore);                                         // the model's ranking and score are kept
        Assert.StartsWith("Matches your taste for Drama and Romance", heart.Explanation);
        Assert.Contains("which you rated", heart.Explanation);
        Assert.DoesNotContain("director", heart.Explanation); Assert.DoesNotContain("Heat", heart.Explanation);   // nothing the model said reaches the member
        Assert.Equal(new[] { "Drama", "Romance" }, heart.MatchedSignals);
    }

    [Fact]
    public async Task A_chat_reply_that_names_a_title_outside_the_catalog_is_replaced_and_a_loved_title_is_not_suggested_back()
    {
        var c = AiFx.Catalog();
        var json = JsonSerializer.Serialize(new
        {
            reply = "You might enjoy 'Amelie' (2001), a charming French film.",
            suggestions = new object[] { new { id = 1, type = "movie", score = 90, why = "same mood", signals = new[] { "Drama" } }, new { id = 5, type = "movie", score = 80, why = "also gentle", signals = new[] { "Romance" } } },
        });
        var g = Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(json), AiPool.Local, Member: true)));
        var r = await g.ChatAsync(new ChatRequest("I loved Quiet Harbor, what next?", null, c, 3));
        Assert.Equal(RoutedAIProvider.UnknownTitleReply, r.Reply);                  // 'Amelie' is not a candidate
        Assert.Empty(r.Suggestions);                                                // a replaced reply carries no cards

        var ok = JsonSerializer.Serialize(new { reply = "Try 'Heartstrings', a gentle romance.", suggestions = Array.Empty<object>() });
        var kept = await Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(ok), AiPool.Local, Member: true))).ChatAsync(new ChatRequest("something gentle", null, c, 3));
        Assert.Equal("Try 'Heartstrings', a gentle romance.", kept.Reply);          // a quoted candidate title is fine
    }

    [Fact]
    public async Task The_chat_prompt_says_the_assistant_cannot_see_the_members_history_and_to_ask_when_the_message_is_vague()
    {
        var local = new FakeLlm("ollama-local").Returns("{\"reply\":\"ok\",\"suggestions\":[]}");
        await Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true))).ChatAsync(new ChatRequest("any gentle film for tonight?", null, AiFx.Catalog(), 3));
        var user = local.Requests.Single().Messages[1].Content;
        Assert.Contains("cannot see their history", user); Assert.Contains("too vague", user); Assert.Contains("not in this catalog", user); Assert.Contains("only the facts in the candidate lines", user);
    }

    [Fact]
    public async Task Questions_about_the_members_own_history_and_greetings_are_answered_without_asking_any_model()
    {
        var local = new FakeLlm("ollama-local").Returns("{\"reply\":\"I know you love westerns\",\"suggestions\":[]}");
        var g = Guard(RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true)));
        foreach (var q in new[] { "What movies did I like before?", "which films have I watched", "remind me what I rated highly" })
        {
            var r = await g.ChatAsync(new ChatRequest(q, null, AiFx.Catalog(), 3));
            Assert.Equal(RoutedAIProvider.NoHistoryReply, r.Reply); Assert.Empty(r.Suggestions); Assert.True(r.Provider.IsMock);   // no model is credited
        }
        foreach (var q in new[] { "hmm", "hi", "ok", "?" })
        {
            var r = await g.ChatAsync(new ChatRequest(q, null, AiFx.Catalog(), 3));
            Assert.Equal(RoutedAIProvider.NeedMoreReply, r.Reply); Assert.True(r.Provider.IsMock);
        }
        Assert.Equal(0, local.Calls);
        await g.ChatAsync(new ChatRequest("I loved that, what next?", null, AiFx.Catalog(), 3));   // a normal sentence still reaches the model
        Assert.Equal(1, local.Calls);
    }

    [Fact]
    public async Task Chat_cards_follow_the_reply_ids_are_removed_from_the_text_and_an_unavailable_title_is_called_out()
    {
        var c = AiFx.Catalog();
        var json = JsonSerializer.Serialize(new
        {
            reply = "Try Quiet Harbor (1) or Heartstrings (5 )... also Quiet Harbor (123456).",
            suggestions = new object[] { new { id = 1, type = "movie", score = 90, why = "calm", signals = new[] { "Drama" } }, new { id = 2, type = "movie", score = 80, why = "funny", signals = new[] { "Comedy" } } },
        });
        var g = Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(json), AiPool.Local, Member: true)));
        var r = await g.ChatAsync(new ChatRequest("Do you have Titanic?", null, c, 3));
        Assert.StartsWith("\u201CTitanic\u201D is not in this catalog.", r.Reply);       // Titanic is not a candidate
        Assert.DoesNotContain("123456", r.Reply);                                          // a TMDB id never appears in the text
        Assert.Equal(new[] { 1 }, r.Suggestions.Select(s => s.TmdbId));                    // only the title the reply names gets a card

        // text copied from the prompt's JSON example, and "(id:..., score:...)" blocks, never reach the member
        var echo = JsonSerializer.Serialize(new { reply = "Sorry, I can only suggest titles from the catalog. Here are a few: [suggestion 0] with a score of 85, signaling a one-sentence description. Try Quiet Harbor (id:1, score:85, why:calm).", suggestions = Array.Empty<object>() });
        var cleaned = await Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(echo), AiPool.Local, Member: true))).ChatAsync(new ChatRequest("suggest something calm", null, c, 3));
        Assert.Equal("Sorry, I can only suggest titles from the catalog. Try Quiet Harbor.", cleaned.Reply);

        var have = await g.ChatAsync(new ChatRequest("Do you have Quiet Harbor?", null, c, 3));
        Assert.DoesNotContain("is not in this catalog", have.Reply);                       // an available title is not denied
    }

    [Fact]
    public async Task Contractions_are_not_quotations_and_sentences_claiming_something_about_the_member_are_removed()
    {
        var c = AiFx.Catalog();
        var reply = "Here is what it's about and that's all. Based on your interest in dramas, try Quiet Harbor (movie, Drama, 2001). You loved heartfelt films.";
        var json = JsonSerializer.Serialize(new { reply, suggestions = new object[] { new { id = 1, type = "movie", score = 90, why = "calm", signals = new[] { "Drama" } } } });
        var g = Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(json), AiPool.Local, Member: true)));
        var r = await g.ChatAsync(new ChatRequest("something calm", null, c, 3));
        Assert.NotEqual(RoutedAIProvider.UnknownTitleReply, r.Reply);              // "it's ... that's" is not a quoted title
        Assert.Equal("Here is what it's about and that's all.", r.Reply);          // the two sentences about the member's taste and history are gone, and so is the "(movie, Drama, 2001)" echo
        Assert.Equal(new[] { 1 }, r.Suggestions.Select(s => s.TmdbId));            // the cleaned reply names no title, so the model's valid card stays
    }

    [Fact]
    public async Task A_title_made_of_genres_the_member_rated_low_is_not_recommended_even_when_similar_members_liked_it()
    {
        var c = AiFx.Catalog();     // 7 Deep Space Run (Sci-Fi, Action), 1 Quiet Harbor (Drama)
        var profile = new TasteProfileInput(new[]
        {
            new TasteSignal(101, MediaType.Movie, "Drama One", new[] { "Drama" }, 5.0, true, false),
            new TasteSignal(102, MediaType.Movie, "Drama Two", new[] { "Drama" }, 4.5, true, false),
            new TasteSignal(103, MediaType.Movie, "Space Flop", new[] { "Sci-Fi", "Action" }, 1.0, true, false),
            new TasteSignal(104, MediaType.Movie, "Space Bore", new[] { "Sci-Fi" }, 1.5, true, false),
            new TasteSignal(105, MediaType.Movie, "Drama Four", new[] { "Drama" }, 4.0, true, false),
        }, Array.Empty<string>(), Array.Empty<string>());
        var hints = new[] { new CollaborativeHint(7, MediaType.Movie, 4, 0.9, 0), new CollaborativeHint(1, MediaType.Movie, 4, 0.9, 0) };
        var json = JsonSerializer.Serialize(new { taste = new { topGenres = new[] { "x" } }, recommendations = new object[]
        {
            new { id = 7, type = "movie", score = 95, why = "similar members", signals = new[] { "Sci-Fi" } },
            new { id = 1, type = "movie", score = 90, why = "drama", signals = new[] { "Drama" } },
        } });
        var r = await Guard(RouterRig.Create(new Spec("ollama-local", new FakeLlm("ollama-local").Returns(json), AiPool.Local, Member: true))).RecommendForUserAsync(new PersonalizedRequest(profile, c, 5, hints));
        Assert.Equal(new[] { 1 }, r.Recommendations.Select(x => x.TmdbId));        // the sci-fi title goes, the drama stays
    }
}
