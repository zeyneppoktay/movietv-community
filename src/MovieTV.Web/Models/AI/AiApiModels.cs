using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Models.AI;

// JSON shapes of the AI endpoints (/api/ai/*). Every title shown to the user is a catalog record (TitleCardDto, the same card the
// Browse API returns); the AI contributes only the score, the explanation and the matched signals.

public class MoodApiRequest
{
    public string? Prompt { get; set; }

    /// <summary>"movie", "tv", or empty for both.</summary>
    public string? Type { get; set; }

    /// <summary>Hide titles the member has already rated, reviewed or marked as watched. Defaults to true.</summary>
    public bool? HideSeen { get; set; }
}

public class MoodMembersApiRequest
{
    /// <summary>The genres the mood was interpreted into (from the mood answer). Only the site's own genre names are used.</summary>
    public List<string>? Genres { get; set; }
    public List<string>? AvoidGenres { get; set; }
}

public record AiProviderDto(string Name, bool IsMock, string Label);

public record MoodInterpretationDto(IReadOnlyList<string> Moods, string? Direction, IReadOnlyList<string> Genres, IReadOnlyList<string> AvoidGenres, string? Type);

/// <param name="Evidence">Server-built facts behind a collaborative reason (for example how many similar members liked it). Never AI text; null when there are none.</param>
public record AiResultDto(TitleCardDto Title, int Score, string Explanation, IReadOnlyList<string> MatchedSignals, string? Evidence = null);

/// <param name="Notice">The AI side: nothing understood, nothing fits, everything hidden.</param>
/// <param name="CatalogNotice">The catalog side: sample data, or a genre that does not exist for one media type.</param>
/// <param name="CandidateCount">How many real catalog titles the AI was allowed to choose from.</param>
/// <param name="HiddenSeenCount">How many candidates were left out because the member has already seen them.</param>
public record MoodResultDto(
    AiProviderDto Provider, MoodInterpretationDto Interpretation, IReadOnlyList<AiResultDto> Items,
    string? Notice, string? CatalogNotice, string Source, bool IsSample, int CandidateCount, int HiddenSeenCount);

/// <summary>The member's saved genre preferences. Both lists use the catalog's genre names.</summary>
public record GenrePreferencesDto(IReadOnlyList<string> Favorite, IReadOnlyList<string> Avoid);

public class GenrePreferencesRequest
{
    public List<string>? Favorite { get; set; }
    public List<string>? Avoid { get; set; }
}

public class PersonalizedApiRequest
{
    /// <summary>"movie", "tv", or empty for both.</summary>
    public string? Type { get; set; }
}

/// <summary>What the member's own history contains. Counts are of the member's records; the genres are the ones the ranking leans on.</summary>
public record TasteDto(
    int SignalCount, bool Sufficient, int RatedCount, int WatchedCount, int PlannedCount, int ReviewedCount,
    IReadOnlyList<string> TopGenres, IReadOnlyList<string> FavoriteGenres, IReadOnlyList<string> AvoidGenres);

/// <summary>The similar-members search: <see cref="Used"/> is true only when at least one recommendation carries similar-members evidence.</summary>
public record CollaborativeDto(bool Used, int SimilarMembers, int SampleMembers, string Status);

/// <param name="Items">Personalised matches (with scores). Empty when the member has too little history.</param>
/// <param name="Fallback">Popular titles shown instead when there is too little history. Never scored and never labelled as personal.</param>
/// <param name="FallbackReason">Why the fallback is shown, in words.</param>
public record PersonalizedResultDto(
    AiProviderDto Provider, TasteDto Taste, CollaborativeDto Collaborative, IReadOnlyList<AiResultDto> Items,
    IReadOnlyList<TitleCardDto> Fallback, string? FallbackReason, string? Notice, string? CatalogNotice, string Source, bool IsSample,
    int CandidateCount, int HiddenSeenCount);

// ---- Movie & TV Comparison (POST /api/ai/compare) ---------------------------------------------------------------------------------

public class CompareApiTitle
{
    public int Id { get; set; }

    /// <summary>"movie" or "tv".</summary>
    public string? Type { get; set; }
}

public class CompareApiRequest
{
    public List<CompareApiTitle>? Titles { get; set; }

    /// <summary>Optional natural-language question about the compared titles.</summary>
    public string? Question { get; set; }
}

/// <summary>One attribute across the compared titles (see <c>ComparisonRow</c>): text values, which of them TMDB or the database really has, and how they relate.</summary>
public record ComparisonRowDto(
    string Key, string Group, string Label, IReadOnlyList<string> Values, IReadOnlyList<bool> Available, string Relation,
    IReadOnlyList<string> Shared, int? Leader, string? LeaderLabel, string? Note);

public record ComparisonBasisDto(string Key, string Label);

/// <param name="Kind">similarity, difference or tradeoff.</param>
/// <param name="Basis">The fact rows this observation rests on.</param>
public record ComparisonInsightDto(string Kind, string Text, IReadOnlyList<ComparisonBasisDto> Basis);

/// <param name="Question">The member's question as the server read it (trimmed), or null.</param>
/// <param name="Notice">Why something is missing or was removed, for example too few votes, or unverifiable AI text that was dropped.</param>
public record ComparisonAnalysisDto(string Summary, IReadOnlyList<ComparisonInsightDto> Insights, string? Answer, string? Question, string? Notice);

public record ComparisonResultDto(
    AiProviderDto Provider, string MediaType, IReadOnlyList<TitleCardDto> Titles, IReadOnlyList<ComparisonRowDto> Rows,
    IReadOnlyList<string> SharedGenres, ComparisonAnalysisDto Analysis, string Source, bool IsSample, string? CatalogNotice);

// ---- AI Chat (POST /api/ai/chat) --------------------------------------------------------------------------------------------------

/// <summary>One earlier turn. Role is "user" or "assistant".</summary>
public class ChatApiMessage
{
    public string? Role { get; set; }
    public string? Text { get; set; }
}

public class ChatApiRequest
{
    public string? Message { get; set; }

    /// <summary>The earlier turns of this conversation. The conversation lives only in the member's browser tab; the server keeps nothing.</summary>
    public List<ChatApiMessage>? History { get; set; }
}

/// <param name="Reply">The assistant's text. Any title it suggests is one of the Suggestions' catalog records.</param>
/// <param name="Suggestions">Real catalog titles (never invented), each with the AI's score and explanation.</param>
/// <param name="CandidateCount">How many real catalog titles the assistant was allowed to choose from.</param>
public record ChatResultDto(
    AiProviderDto Provider, string Reply, IReadOnlyList<AiResultDto> Suggestions, string? CatalogNotice, string Source, bool IsSample, int CandidateCount);