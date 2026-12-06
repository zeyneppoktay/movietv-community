using System.Text;
using System.Text.Json;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// The router as an <see cref="IAIProvider"/>: builds one prompt per capability, asks <see cref="AiRouter"/> for a reply and parses it. For
/// public requests, Mood Discovery and Chat it falls back to the unchanged <see cref="MockAIService"/> when no eligible provider answers;
/// other member-derived requests fail instead. It is wrapped by <see cref="GuardedAIService"/>
/// like every provider, so the guard still validates the request and removes anything the candidates do not support. The true
/// answering provider is reported through <see cref="AiAttributionScope"/>; Mock answers are always reported as Mock.
/// </summary>
public sealed class RoutedAIProvider : IAIProvider
{
    public const string FallbackNotice = "Live AI providers were unavailable for this request, so this answer comes from the demo AI.";

    private readonly AiRouter _router;
    private readonly MockAIService _mock = new();

    public RoutedAIProvider(AiRouter router) => _router = router;

    /// <summary>Fallback identity only. Each response is labelled with whoever actually answered.</summary>
    public AiProviderInfo Provider { get; } = new("Router", false, "AI-assisted");   // neutral: no source is claimed until one answers

    private const string SystemPrompt =
        "You are the recommendation engine of a movie and TV website. Answer with exactly one JSON object and nothing else (no markdown, no commentary). " +
        "Choose only from the candidate titles you are given, by their id and type. Never invent a title, an id, a rating or a fact. " +
        "A score is a whole number from 0 to 100 (100 is a perfect match). Signals are the genres or moods that matched. Write every reason in your own words. " +
        "The id of a recommendation is the number in the first column of its candidate line, copied exactly (never 0, 1, 2 or a counter).";

    private const string RecShape =
        "{\"id\":0,\"type\":\"movie\",\"score\":85,\"why\":\"one short sentence\",\"signals\":[\"...\"]}";   // id 0 on purpose: a real-looking sample id is copied by small models

    // ---- 1. mood ----------------------------------------------------------------------------------------------------
    public async Task<MoodIntent> InterpretMoodAsync(string prompt, CancellationToken ct = default)
    {
        var text = PromptScrubber.Scrub(prompt, AiLimits.MaxPromptLength);
        var r = await Route(AiCapability.MoodInterpret, true, _ => Messages(
            $"Turn the request into search filters.\nAllowed genres: {string.Join(", ", GenreMap.UiGenres)}.\nChoose at most three genres that fit the request. Leave avoidGenres empty unless the request explicitly says to avoid a genre.\nRequest: \"{text}\"\n" +
            "JSON shape: {\"moods\":[\"...\"],\"direction\":\"... or null\",\"genres\":[\"...\"],\"avoidGenres\":[\"...\"],\"type\":\"movie|tv|null\"}"),
            raw => JsonReply.TryParse(raw, out _), ct);
        if (r.Handled && JsonReply.TryParse(r.Text!, out var root)) return ReadIntent(root);
        return await _mock.InterpretMoodAsync(prompt, ct);
    }

    public async Task<MoodDiscoveryResponse> DiscoverByMoodAsync(MoodDiscoveryRequest request, CancellationToken ct = default)
    {
        var text = PromptScrubber.Scrub(request.Prompt, AiLimits.MaxPromptLength);
        var type = request.Type is { } t ? t.ToSlug() : "any";
        // With no candidates there is nothing to rank, so no provider is asked (a slow call that could only invent titles).
        if (request.Candidates.Count == 0) { AiAttributionScope.Report(MockAIService.Info); return await _mock.DiscoverByMoodAsync(request, ct); }
        var limit = Math.Min(request.MaxResults, request.Candidates.Count);   // asking a small model for more than it was given makes it invent ids until the output cap cuts the reply off
        // A cloud provider is shown the catalog's public list: leaving out what the member has seen would tell it their history. The
        // shared guard removes anything outside the member's own list from the answer, here on this server.
        var open = request.PublicCandidates ?? request.Candidates;
        var openLimit = Math.Min(request.MaxResults + Math.Max(0, open.Count - request.Candidates.Count), open.Count);
        Func<int, IReadOnlyList<LlmMessage>> Prompt(IReadOnlyList<TitleSummary> list, int count) => max => Messages(
            $"Request: \"{text}\"\nContent type: {type}\nChoose up to {count} of the best matching candidates (there are only {list.Count} candidates, never list a title that is not among them), best first.\n" +
            $"Candidates (id|type|title|year|genres|rating):\n{Candidates(list, max)}\n" +
            $"JSON shape: {{\"intent\":{{\"moods\":[],\"direction\":null,\"genres\":[],\"avoidGenres\":[],\"type\":null}},\"recommendations\":[{RecShape}],\"notice\":null}}");
        var r = await Route(AiCapability.MoodDiscover, true, Prompt(request.Candidates, limit),
            raw => HasUsableRecommendation(raw, request), ct, Prompt(open, openLimit));
        if (r.Handled && JsonReply.TryParse(r.Text!, out var root))
            return new MoodDiscoveryResponse(r.Info!, root.TryGetProperty("intent", out var i) && i.ValueKind == JsonValueKind.Object ? ReadIntent(i) : MoodIntent.None,
                ReadRecommendations(root, "recommendations"), Notice(root));
        var mock = await _mock.DiscoverByMoodAsync(request, ct);
        return mock with { Notice = mock.Notice ?? (r.Attempts.Count > 0 ? FallbackNotice : null) };
    }

    // ---- 2. personalized -------------------------------------------------------------------------------------------
    public async Task<PersonalizedResponse> RecommendForUserAsync(PersonalizedRequest request, CancellationToken ct = default)
    {
        // Too little history, or nothing to rank: there is nothing for a language model to add, so none is asked (and none is credited).
        if (request.Profile.Signals.Count(x => x.Stars.HasValue || x.Watched) < AiLimits.MinTasteSignals || request.Candidates.Count == 0)
        {
            AiAttributionScope.Report(MockAIService.Info);
            return await _mock.RecommendForUserAsync(request, ct);
        }
        var history = request.Profile.Signals.Select(s =>
            $"{Clean(s.Title)}|{s.MediaType.ToSlug()}|{string.Join('/', s.Genres)}|{(s.Stars.HasValue ? s.Stars.Value.ToString("0.0", System_Culture) : "-")}|{(s.Watched ? "watched" : "-")}");
        var hints = (request.Collaborative ?? Array.Empty<CollaborativeHint>()).Select(h => $"{h.TmdbId}|{h.MediaType.ToSlug()}|{h.Supporters}|{h.Similarity:0.00}");
        var r = await Route(AiCapability.Personalized, true, max => Messages(
            $"The member's own history (title|type|genres|stars|watched):\n{string.Join('\n', history)}\n" +
            $"Favourite genres: {string.Join(", ", request.Profile.FavoriteGenres)}. Avoided genres: {string.Join(", ", request.Profile.AvoidGenres)}.\n" +
            $"Anonymous similar-member evidence (id|type|supporters|similarity):\n{string.Join('\n', hints)}\n" +
            $"Choose up to {Math.Min(request.MaxResults, Math.Max(1, request.Candidates.Count))} candidates this member is likely to enjoy (never list a title that is not among the candidates), none already in their history, best first.\n" +
            $"Candidates (id|type|title|year|genres|rating):\n{Candidates(request.Candidates, max / 2)}\n" +
            $"JSON shape: {{\"taste\":{{\"topGenres\":[\"...\"]}},\"recommendations\":[{RecShape}],\"notice\":null}}"),
            raw => JsonReply.TryParse(raw, out var j) && j.TryGetProperty("recommendations", out var a) && a.ValueKind == JsonValueKind.Array, ct);
        if (r.Handled && JsonReply.TryParse(r.Text!, out var root))
        {
            var count = request.Profile.Signals.Count(s => s.Stars.HasValue || s.Watched);
            // Everything the member is told about THEIR taste is computed on the server from their own ratings, never taken from the model:
            // a language model may only rank the candidates (see GroundPersonalized).
            var taste = TasteAffinity.From(request.Profile);
            var grounded = GroundPersonalized(ReadRecommendations(root, "recommendations"), request, taste);
            return new PersonalizedResponse(r.Info!, new TasteSummary(count, count >= AiLimits.MinTasteSignals, taste.TopGenres(3)), grounded,
                grounded.Count == 0 ? "None of the available titles match your taste yet." : null);
        }
        var mock = await _mock.RecommendForUserAsync(request, ct);
        return mock with { Notice = mock.Notice ?? (r.Attempts.Count > 0 ? FallbackNotice : null) };
    }

    /// <summary>
    /// The model contributes the ranking and the scores. What is said about the member is built here from facts the server already has:
    /// the genres they rate highly, the one of their own titles that this one resembles, and the anonymous similar-member evidence. A title
    /// is dropped when the member already has it, when it carries a genre they avoid, or when nothing in their history supports it
    /// (only genres they rated low). Model-written reasons are not shown, so they cannot invent a preference or a history.
    /// </summary>
    private static IReadOnlyList<AiRecommendation> GroundPersonalized(IReadOnlyList<AiRecommendation> recs, PersonalizedRequest request, TasteAffinity taste)
    {
        var known = request.Profile.Signals.Select(x => (x.TmdbId, x.MediaType)).ToHashSet();
        var byKey = request.Candidates.GroupBy(c => (c.TmdbId, c.MediaType)).ToDictionary(g => g.Key, g => g.First());
        var hints = (request.Collaborative ?? Array.Empty<CollaborativeHint>()).GroupBy(h => (h.TmdbId, h.MediaType)).ToDictionary(g => g.Key, g => g.First());
        var result = new List<AiRecommendation>();
        foreach (var rec in recs)
        {
            if (!byKey.TryGetValue((rec.TmdbId, rec.MediaType), out var title) || known.Contains((rec.TmdbId, rec.MediaType)) || taste.IsAvoided(title)) continue;
            hints.TryGetValue((rec.TmdbId, rec.MediaType), out var hint);
            var affinity = taste.AffinityOf(title);
            if (affinity < 0 || (affinity == 0 && hint is null)) continue;     // genres the member rated low outweigh everything else
            var liked = taste.PartsOf(title).Where(g => taste.Weight(g) > 0).OrderByDescending(taste.Weight).ThenBy(g => g, StringComparer.Ordinal).Take(2).ToList();
            var (similarity, anchor) = taste.NearestLiked(title);
            var parts = new List<string>();
            if (liked.Count > 0)
            {
                var text = $"Matches your taste for {string.Join(" and ", liked)}";
                if (liked.Any(g => request.Profile.FavoriteGenres.Contains(g, StringComparer.OrdinalIgnoreCase))) text += " (a favourite genre of yours)";
                if (similarity > 0 && anchor is not null)
                    text += anchor.Stars is { } st ? $", like \u201C{anchor.Title}\u201D, which you rated {st.ToString("0.0", System_Culture)} out of 5" : $", like \u201C{anchor.Title}\u201D, which you watched";
                parts.Add(text + ".");
            }
            if (hint is not null) parts.Add(hint.Supporters == hint.SampleSupporters ? "Demo sample members with similar ratings liked it." : "Members with similar ratings liked it.");
            if (parts.Count == 0) continue;
            var signals = hint is null ? liked : liked.Append(hint.Supporters == hint.SampleSupporters ? AiSignals.SimilarSampleMembers : AiSignals.SimilarMembers).ToList();
            result.Add(new AiRecommendation(rec.TmdbId, rec.MediaType, rec.MatchScore, string.Join(" ", parts), signals));
        }
        return result;
    }

    // ---- 3. comparison ----------------------------------------------------------------------------------------------
    public async Task<ComparisonResponse> CompareAsync(ComparisonRequest request, CancellationToken ct = default)
    {
        var facts = ComparisonFactsBuilder.Build(request.Titles, request.Community);
        var question = PromptScrubber.Scrub(request.CleanQuestion, AiLimits.MaxCompareQuestionLength);
        var hasQuestion = question.Length > 0;
        var r = await Route(AiCapability.Compare, hasQuestion, _ => Messages(
            "Compare these titles using ONLY the facts below.\n" +
            $"Titles (in order): {string.Join(" | ", facts.Columns.Select(c => Clean(c.Title)))}\n" +
            $"Facts (key|attribute|value per title in the same order):\n{string.Join('\n', facts.Rows.Select(row => $"{row.Key}|{row.Attribute}|{string.Join(" | ", row.Values.Select(Clean))}"))}\n" +
            (hasQuestion ? $"Question: \"{question}\"\n" : string.Empty) +
            "JSON shape: {\"summary\":\"two or three sentences\",\"insights\":[{\"kind\":\"similarity|difference|tradeoff\",\"text\":\"...\",\"basis\":[\"fact key\"]}],\"answer\":null}"),
            raw => JsonReply.TryParse(raw, out var j) && j.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()), ct);
        if (r.Handled && JsonReply.TryParse(r.Text!, out var root))
        {
            var insights = root.TryGetProperty("insights", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new ComparisonInsight(
                    Str(x, "kind") ?? "difference", Str(x, "text") ?? string.Empty,
                    x.TryGetProperty("basis", out var b) && b.ValueKind == JsonValueKind.Array ? b.EnumerateArray().Where(y => y.ValueKind == JsonValueKind.String).Select(y => y.GetString()!).ToList() : new List<string>()))
                    .Where(i => i.Text.Length > 0).ToList()
                : new List<ComparisonInsight>();
            return new ComparisonResponse(r.Info!, facts.Columns, facts.Rows, facts.SharedGenres, Str(root, "summary")!, insights, Str(root, "answer"), Notice(root));
        }
        var mock = await _mock.CompareAsync(request, ct);
        return mock with { Notice = mock.Notice ?? (r.Attempts.Count > 0 ? FallbackNotice : null) };
    }

    // ---- 4. chat ----------------------------------------------------------------------------------------------------
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        var message = PromptScrubber.Scrub(request.Message, AiLimits.MaxChatMessageLength);
        if (FixedChatReply(message) is { } fixedReply)
        {
            AiAttributionScope.Report(MockAIService.Info);       // no language model is involved, so none is credited
            return new ChatResponse(MockAIService.Info, fixedReply, Array.Empty<AiRecommendation>());
        }
        var turns = (request.History ?? Array.Empty<ChatMessage>()).TakeLast(AiLimits.MaxChatHistory)
            .Select(m => $"{(m.Role == ChatRole.User ? "user" : "assistant")}: {PromptScrubber.Scrub(m.Text, 300)}");
        var r = await Route(AiCapability.Chat, true, max => Messages(
            $"Conversation so far:\n{string.Join('\n', turns)}\nNew message: \"{message}\"\n" +
            $"Reply in one to three sentences, and suggest up to {Math.Min(request.MaxSuggestions, request.Candidates.Count)} of the candidates when they help (never a title that is not among them).\n" +
            "In the reply, mention only titles from the candidate list. Never suggest a title the member says they have already seen or loved. " +
            "You know nothing about the member except what they wrote in this conversation: never claim they liked, watched, rated or prefer anything they did not say, " +
            "and if they ask what they liked or watched before, say you cannot see their history and ask what they enjoy. " +
            "If they ask about a title that is not among the candidates, say it is not in this catalog. If the message is too vague to act on, or you cannot tell which title they mean, ask one short question and suggest nothing. " +
            "If asked to compare titles, use only the facts in the candidate lines. " +
            "If the message is not about movies or TV, say so politely in one sentence and suggest nothing.\n" +
            $"Candidates (id|type|title|year|genres|rating):\n{Candidates(request.Candidates, max)}\n" +
            $"JSON shape: {{\"reply\":\"...\",\"suggestions\":[{RecShape}]}}"),
            raw => JsonReply.TryParse(raw, out var j) && j.TryGetProperty("reply", out var s) && s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()), ct);
        if (r.Handled && JsonReply.TryParse(r.Text!, out var root))
            return CheckedChat(r.Info!, Str(root, "reply")!, ReadRecommendations(root, "suggestions"), request);
        return await _mock.ChatAsync(request, ct);
    }

    public const string NoHistoryReply = "I cannot see your ratings or watch history in this chat. Tell me what you enjoy, or open \u201CFor you\u201D for recommendations based on your ratings.";
    public const string NeedMoreReply = "Tell me a mood, a genre or a title you liked and I will suggest something from the catalog.";

    private static readonly System.Text.RegularExpressions.Regex AsksOwnHistory = new(
        @"\b(what|which|remind|tell|show|list)\b.*\b(i|my|me)\b.*\b(liked?|loved?|watch(?:ed)?|rated?|seen|favou?rites?|history)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex Filler = new(
        @"^\W*(hi|hello|hey|hmm+|hm+|ok(ay)?|yes|no|thanks?|thank you|help|test|\?+|\.+)\W*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex AsksAvailability = new(
        @"^\W*(?:do you (?:have|carry)|have you got|is)\s+(.{2,60}?)\s*(?:available|in (?:the|this) catalog(?:ue)?)?\W*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex MemberClaim = new(
        @"\b(your (?:interest|taste|tastes|preferences?|favou?rites?|history|ratings?|watch(?:ing)? history)|you (?:liked|loved|enjoyed|watched|rated|prefer|usually|always)|based on (?:your|what you)|since you (?:like|love|enjoy))\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    /// <summary>Text copied from the prompt's JSON example ("[suggestion 0]", "a score of 85", "signaling", "one-sentence description") is never an answer.</summary>
    private static readonly System.Text.RegularExpressions.Regex TemplateEcho = new(@"\[[^\]]*\]|\bscore of \d+|\bsignal(?:l)?ing\b|one[- ]sentence",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex CandidateMeta = new(@"\s*\((?:movie|tv)\s*,[^)]*\)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex TmdbIdInText = new(@"\s*\((?:id\s*:?\s*)?\d{2,8}\)|\s*\(\s*id\s*:[^)]*\)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>A question about the member's own history cannot be answered (the chat never receives it), and a greeting or filler gives nothing to act on.</summary>
    private static string? FixedChatReply(string message)
    {
        try
        {
            if (AsksOwnHistory.IsMatch(message)) return NoHistoryReply;
            if (Filler.IsMatch(message)) return NeedMoreReply;
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        return null;
    }

    public const string UnknownTitleReply = "I can only talk about titles in this site's catalog. Tell me a mood or genre and I will pick from what is available.";

    private static readonly System.Text.RegularExpressions.Regex Quoted = new("(?<!\\w)[\u2018\u201C'\"]([^'\"\u2018\u2019\u201C\u201D]{3,80}?)[\u2019\u201D'\"](?!\\w)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex Loved = new(@"\b(love[ds]?|like[ds]?|enjoyed|watched|seen|favou?rite|already)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Checks the model's chat answer against the catalog and the conversation before it is shown: a quoted title that is not a candidate
    /// replaces the whole reply with a fixed safe sentence, and a title the member says they already love or watched is not suggested back.
    /// </summary>
    private static ChatResponse CheckedChat(AiProviderInfo info, string reply, IReadOnlyList<AiRecommendation> suggestions, ChatRequest request)
    {
        var titles = request.Candidates.Select(c => c.Title.Trim()).ToList();
        try
        {
            foreach (System.Text.RegularExpressions.Match m in Quoted.Matches(reply))
            {
                var q = m.Groups[1].Value.Trim();
                if (!titles.Any(t => t.Equals(q, StringComparison.OrdinalIgnoreCase) || t.StartsWith(q, StringComparison.OrdinalIgnoreCase))) { reply = UnknownTitleReply; break; }
            }
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { reply = UnknownTitleReply; }
        var replaced = reply == UnknownTitleReply;
        try
        {
            reply = TmdbIdInText.Replace(reply, string.Empty);
            reply = CandidateMeta.Replace(reply, string.Empty);
            if (!replaced)
            {
                // The chat knows nothing about the member beyond this conversation, so any sentence claiming a taste, interest or history is dropped.
                var kept = System.Text.RegularExpressions.Regex.Split(reply, @"(?<=[.!?])\s+").Where(x => !MemberClaim.IsMatch(x) && !TemplateEcho.IsMatch(x)).ToList();
                reply = kept.Count == 0 ? NeedMoreReply : string.Join(' ', kept);
            }
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }

        // "Do you have X?": when X is not a candidate the member is told so, whatever else the model said.
        try
        {
            if (AsksAvailability.Match(request.Message ?? string.Empty) is { Success: true } a)
            {
                var wanted = a.Groups[1].Value.Trim().Trim('?', '.', '!', '"', '\u201C', '\u201D');
                if (wanted.Length >= 2 && !titles.Any(t => t.Contains(wanted, StringComparison.OrdinalIgnoreCase)))
                    reply = $"\u201C{wanted}\u201D is not in this catalog. " + reply;
            }
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }

        var said = string.Join(' ', (request.History ?? Array.Empty<ChatMessage>()).Where(h => h.Role == ChatRole.User).Select(h => h.Text).Append(request.Message));
        var byKey = request.Candidates.GroupBy(c => (c.TmdbId, c.MediaType)).ToDictionary(g => g.Key, g => g.First().Title);
        bool Mentioned(AiRecommendation s) => byKey.TryGetValue((s.TmdbId, s.MediaType), out var t) && said.Contains(t, StringComparison.OrdinalIgnoreCase) && Loved.IsMatch(said);
        var shown = replaced ? new List<AiRecommendation>() : suggestions.Where(x => !Mentioned(x)).ToList();
        // When the reply names candidate titles, the cards are those titles (not extra ones the model added).
        var named = shown.Where(x => byKey.TryGetValue((x.TmdbId, x.MediaType), out var t) && reply.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0) shown = named;
        return new ChatResponse(info, reply, shown);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------
    private static readonly System.Globalization.CultureInfo System_Culture = System.Globalization.CultureInfo.InvariantCulture;

    private async Task<RouteResult> Route(AiCapability capability, bool hasUserText, Func<int, IReadOnlyList<LlmMessage>> build, Func<string, bool> usable, CancellationToken ct,
        Func<int, IReadOnlyList<LlmMessage>>? cloudBuild = null)
    {
        var feature = AiFeatureScope.Current;
        var dataClass = AiRequestClassifier.Classify(capability, hasUserText);
        if (feature == AiFeature.MoodDiscovery && capability is AiCapability.MoodInterpret or AiCapability.MoodDiscover) dataClass = AiDataClass.MoodText;
        var chat = capability == AiCapability.Chat || feature == AiFeature.Chat;
        var result = await _router.RouteAsync(new RouteRequest(capability, dataClass, build, usable) { CloudBuild = cloudBuild }, ct);
        if (result.Handled) AiAttributionScope.Report(result.Info!);
        else if (dataClass == AiDataClass.MemberDerived && !chat)
        {
            // Fixed rule: member data goes to Ollama or nowhere. No cloud provider, and no stand-in answer presented in its place.
            // (Chat is local too, but may end with the labelled demo AI, which also runs on this machine.)
            _router.RecordNoProvider(result, capability);
            throw new AiProviderUnavailableException("No AI provider is available for this request: only Ollama on this machine may answer it, and it is not available. Please try again later.");
        }
        else if (!_router.DemoFallbackEnabled)
        {
            _router.RecordNoProvider(result, capability);
            throw new AiProviderUnavailableException("No AI provider is available right now. Please try again later.");
        }
        else
        {
            AiAttributionScope.Report(MockAIService.Info);   // the demo AI is always reported as the demo AI
            AiProgress.CallingDemo();
            _router.RecordMockAnswer(result, capability, dataClass);
        }
        return result;
    }

    private static IReadOnlyList<LlmMessage> Messages(string user) => new[] { new LlmMessage("system", SystemPrompt), new LlmMessage("user", user) };

    private static string Clean(string? s) => string.IsNullOrEmpty(s) ? string.Empty : new string(s.Where(c => !char.IsControl(c)).ToArray()).Replace('|', '/').Replace('"', '\'').Trim();

    /// <summary>Candidate lines in relevance order, cut off when the prompt budget is used (the candidate list arrives best-first).</summary>
    private static string Candidates(IReadOnlyList<TitleSummary> candidates, int maxPromptChars)
    {
        var budget = Math.Clamp(maxPromptChars - 2500, 1500, 40_000);
        var sb = new StringBuilder();
        foreach (var c in candidates)
        {
            var line = $"{c.TmdbId}|{c.MediaType.ToSlug()}|{Clean(c.Title)}|{c.Year?.ToString() ?? "-"}|{string.Join('/', c.Genres)}|{(c.VoteAverage.HasValue ? c.VoteAverage.Value.ToString("0.0", System_Culture) : "-")}\n";
            if (sb.Length + line.Length > budget) break;
            sb.Append(line);
        }
        return sb.ToString().TrimEnd();
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;

    private static string? Notice(JsonElement root) => Str(root, "notice") is { Length: > 0 } n ? n : null;

    private static MoodIntent ReadIntent(JsonElement e)
    {
        List<string> List(string name) => e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToList() : new List<string>();
        MediaType? type = MediaTypeExtensions.TryParseSlug(Str(e, "type"), out var t) ? t : null;
        // A small model given the whole genre list often dumps most of it into avoidGenres, which would exclude every title in the catalog.
        // More than three avoided genres is treated as that misuse and ignored (a person rarely rules out more than a couple at once).
        var avoid = List("avoidGenres").Select(CanonicalGenre).ToList(); if (avoid.Count > 3) avoid = new List<string>();
        // Fragments of the example text ("or null", "or") are not a direction.
        var direction = Str(e, "direction") is { Length: > 0 } d && !d.Equals("null", StringComparison.OrdinalIgnoreCase) && !d.Equals("or", StringComparison.OrdinalIgnoreCase) && !d.StartsWith("or null", StringComparison.OrdinalIgnoreCase) ? d : null;
        var moods = List("moods");
        if (moods.Count == 0 && Str(e, "mood") is { Length: > 0 } single) moods.Add(single);   // a small model sometimes answers with one "mood" string
        return new MoodIntent(moods, direction, List("genres").Select(CanonicalGenre).ToList(), avoid, type);
    }

    /// <summary>The site's own genre names. A model often writes the long form ("Science Fiction"); anything else is left for the guard to drop.</summary>
    private static string CanonicalGenre(string name) => name.Trim().ToLowerInvariant().Replace("-", " ").Replace("_", " ") switch
    {
        "science fiction" or "sci fi" or "scifi" or "sf" => "Sci-Fi",
        "romantic" or "romance film" => "Romance",
        "animated" or "animation film" => "Animation",
        "mystery thriller" => "Mystery",
        _ => name,
    };

    /// <summary>
    /// Small models often misuse the score scale (0 to 1, or 1 to 10, or the same number for every title) and sometimes echo the example
    /// text of the prompt. Scores are put on a 0 to 100 scale, identical or unusable scores fall back to the order the model gave (best
    /// first), and echoed placeholder text is dropped. Whether a title may be recommended at all is still decided by the guard.
    /// </summary>
    private static List<AiRecommendation> ReadRecommendations(JsonElement root, string property)
    {
        var raw = new List<(int Id, MediaType Type, double Score, string Why, List<string> Signals)>();
        if (!root.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return new List<AiRecommendation>();
        foreach (var x in arr.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("id", out var id) || !TryReadId(id, out var tmdb)) continue;   // one bad entry never spoils the rest
            if (!MediaTypeExtensions.TryParseSlug(Str(x, "type"), out var type)) continue;
            var score = x.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
            var signals = x.TryGetProperty("signals", out var sg) && sg.ValueKind == JsonValueKind.Array
                ? sg.EnumerateArray().Where(y => y.ValueKind == JsonValueKind.String).Select(y => y.GetString()!.Trim()).Where(y => y.Length > 0 && !IsPlaceholder(y)).ToList() : new List<string>();
            var why = Str(x, "why") ?? string.Empty;
            raw.Add((tmdb, type, score, IsPlaceholder(why) ? string.Empty : why, signals));
        }

        var scores = raw.Select(r => r.Score).ToList();
        if (scores.Count > 0 && scores.All(v => v is >= 0 and <= 1.0) && scores.Distinct().Count() > 1) scores = scores.Select(v => v * 100).ToList();          // 0..1 fractions
        else if (scores.Count > 0 && scores.All(v => v is > 1.0 and <= 10.0)) scores = scores.Select(v => v * 10).ToList();                                       // 1..10 ratings
        // A mix of scales in one answer (for example 85 next to 9) cannot be trusted either: a 2B model sometimes switches between them.
        var mixedScales = scores.Count > 1 && scores.Max() >= 50 && scores.Min() <= 10;
        if (scores.Count > 1 && (mixedScales || scores.Distinct().Count() == 1 || scores.All(v => v <= 1.0)))
            scores = Enumerable.Range(0, scores.Count).Select(i => (double)Math.Max(50, 95 - 5 * i)).ToList();                                                      // unusable: rank order

        return raw.Select((r, i) => new AiRecommendation(r.Id, r.Type, AiRules.ClampScore(scores[i]), r.Why, r.Signals)).ToList();
    }

    /// <summary>A catalog id written as a number, or as a string of digits (some models quote it). Anything else is not an id.</summary>
    private static bool TryReadId(JsonElement value, out int id)
    {
        id = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out id),
            JsonValueKind.String => int.TryParse(value.GetString(), System.Globalization.NumberStyles.None, System_Culture, out id),   // digits only
            _ => false,
        };
    }

    /// <summary>
    /// A mood answer is accepted only when something in it can actually be shown: at least one readable recommendation that passes the same
    /// check the shared guard applies (a real candidate of the requested type). Anything else counts as a provider failure.
    /// </summary>
    private static bool HasUsableRecommendation(string raw, MoodDiscoveryRequest request) =>
        JsonReply.TryParse(raw, out var root) &&
        AiResponseGuard.CleanRecommendations(ReadRecommendations(root, "recommendations"), request.Candidates, request.Type, null, request.MaxResults).Count > 0;

    private static bool IsPlaceholder(string text) =>
        text.StartsWith("a short sentence in your own words", StringComparison.OrdinalIgnoreCase) || text.StartsWith("one short sentence", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("genre or mood that matched", StringComparison.OrdinalIgnoreCase) || text == "...";
}

/// <summary>Reads a model's JSON reply, tolerating a markdown fence or a sentence around the object.</summary>
public static class JsonReply
{
    public static bool TryParse(string text, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var start = text.IndexOf('{'); var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return false;
        try
        {
            var doc = JsonDocument.Parse(text[start..(end + 1)]);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { doc.Dispose(); return false; }
            root = doc.RootElement.Clone(); doc.Dispose();
            return true;
        }
        catch (JsonException) { return false; }
    }
}
