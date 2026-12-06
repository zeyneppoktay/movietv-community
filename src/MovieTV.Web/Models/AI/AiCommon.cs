using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;

namespace MovieTV.Web.Models.AI;

/// <summary>Size limits shared by every AI request. They keep prompts cheap and the API safe from oversized input.</summary>
public static class AiLimits
{
    public const int MaxPromptLength = 400;
    public const int MaxChatMessageLength = 1000;
    public const int MaxChatHistory = 20;
    public const int MaxCandidates = 100;
    public const int MaxTasteSignals = 200;

    /// <summary>Fewer rated or watched titles than this is "insufficient data": no recommendation and no percentage is produced.</summary>
    public const int MinTasteSignals = 3;

    /// <summary>
    /// Privacy threshold for collaborative evidence: a claim that "members with similar ratings liked this" about REAL members is made
    /// only when at least this many distinct real members support it. With one real supporter the claim could identify them in a small
    /// community. Fictional sample members are not people, so they are exempt, and are always labelled as sample members.
    /// </summary>
    public const int MinRealSupporters = 2;

    public const int MinCompareTitles = 2;
    public const int MaxCompareTitles = 3;

    /// <summary>An optional natural-language question about the compared titles.</summary>
    public const int MaxCompareQuestionLength = 300;

    // Comparison output limits (text length and counts), checked on every provider answer.
    public const int MaxCompareSummaryLength = 900;
    public const int MaxCompareInsightLength = 320;
    public const int MaxCompareAnswerLength = 700;
    public const int MaxCompareInsights = 6;

    /// <summary>
    /// A score is only called "higher" when every compared title has at least this many TMDB votes (a 9.0 from 3 votes says nothing),
    /// and a community rating needs at least <see cref="MinCommunityRatings"/> ratings on this site for every title.
    /// </summary>
    public const int MinVotesForComparison = 100;
    public const int MinCommunityRatings = 3;
    public const int DefaultMaxResults = 10;
    public const int MaxResultsCap = 20;

    // Catalog candidate retrieval (see ICandidateCatalog). A request never carries more than MaxCandidates titles.
    /// <summary>
    /// The default size of the candidate pool a language model ranks. Kept small on purpose: on a CPU-only local model the time of the
    /// ranking call grows with the number of candidates in the prompt (measured: 1,082 prompt tokens took 23-30 s to read) and with the
    /// length of the answer, and the call must finish inside its 120 s timeout. Mood Discovery uses this value.
    /// </summary>
    public const int DefaultCandidateLimit = 15;
    /// <summary>The larger pool that For you and Chat keep (they were not changed when the default was reduced for Mood Discovery).</summary>
    public const int WideCandidateLimit = 30;
    public const int MaxCandidatePages = 5;
    public const int MaxIntentGenres = 3;
}

/// <summary>
/// Which provider produced a response. Every response carries one, so a screen can always say "Demo AI" for mock output and
/// can never present it as the work of a language model.
/// </summary>
public record AiProviderInfo(string Name, bool IsMock, string Label);

/// <summary>
/// One recommendation. It deliberately holds only a reference to a catalog record plus the AI's own judgement (score and
/// explanation). Title, poster, year and ratings are looked up from the catalog by (TmdbId, MediaType) and never come from the
/// AI, so the AI cannot invent catalog metadata.
/// </summary>
public record AiRecommendation(int TmdbId, MediaType MediaType, int MatchScore, string Explanation, IReadOnlyList<string> MatchedSignals);

/// <summary>
/// What a mood request means, as structured catalog filters. Genres use the same names as <see cref="Services.Catalog.GenreMap.UiGenres"/>,
/// so the catalog layer can turn them into TMDB queries.
/// </summary>
public record MoodIntent(
    IReadOnlyList<string> Moods, string? Direction, IReadOnlyList<string> Genres, IReadOnlyList<string> AvoidGenres, MediaType? Type)
{
    public static MoodIntent None { get; } = new(Array.Empty<string>(), null, Array.Empty<string>(), Array.Empty<string>(), null);

    /// <summary>True when nothing usable could be extracted (no genre to search for).</summary>
    public bool IsEmpty => Genres.Count == 0;
}

/// <summary>Reserved matched-signal labels. A provider may use them only when the request supports the claim (see the guard).</summary>
public static class AiSignals
{
    /// <summary>"Members with similar ratings liked it": allowed only for titles that carry a server-computed <see cref="CollaborativeHint"/>.</summary>
    public const string SimilarMembers = "Similar members";

    /// <summary>The same claim when every supporter is a fictional demo member. Never used for real members.</summary>
    public const string SimilarSampleMembers = "Similar demo members";
}

/// <summary>Validation rules shared by the request records. A null result means "valid"; otherwise the message is safe to show.</summary>
public static class AiRules
{
    public static string? ValidatePrompt(string? text, int max, string label)
    {
        var t = text?.Trim() ?? string.Empty;
        if (t.Length == 0) return $"{label} is required.";
        if (t.Length > max) return $"{label} can be at most {max} characters.";
        return null;
    }

    public static string? ValidateMaxResults(int max) =>
        max is >= 1 and <= AiLimits.MaxResultsCap ? null : $"The number of results must be from 1 to {AiLimits.MaxResultsCap}.";

    /// <summary>The AI may only choose from titles the catalog layer supplies, so the list is required and must be clean.</summary>
    public static string? ValidateCandidates(IReadOnlyList<TitleSummary>? candidates)
    {
        if (candidates is null) return "Candidate titles are required: the AI can only choose from catalog records.";
        if (candidates.Count > AiLimits.MaxCandidates) return $"At most {AiLimits.MaxCandidates} candidate titles can be sent.";
        var seen = new HashSet<(int, MediaType)>();
        foreach (var c in candidates)
        {
            if (c is null || c.TmdbId <= 0 || string.IsNullOrWhiteSpace(c.Title)) return "Every candidate title needs a TMDB id and a title.";
            if (!seen.Add((c.TmdbId, c.MediaType))) return "Candidate titles must be unique per media type and id.";
        }
        return null;
    }

    /// <summary>Same half-star rule as community ratings: 0.5 to 5 in steps of 0.5.</summary>
    public static bool IsValidStars(double stars) => ReviewRules.IsValidStars(stars);

    public static int ClampScore(double raw) => (int)Math.Clamp(Math.Round(raw, MidpointRounding.AwayFromZero), 0, 100);
}
