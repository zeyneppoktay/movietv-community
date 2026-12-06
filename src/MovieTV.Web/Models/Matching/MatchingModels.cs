namespace MovieTV.Web.Models.Matching;

/// <summary>A title both members rated. Deliberately carries NO star value: only that both rated it.</summary>
public record SharedTitle(int TmdbId, string MediaType, string Title, string Url);

/// <summary>
/// One member compared with the viewer. <see cref="Percent"/> is null (and <see cref="Label"/> is "Not enough data") when fewer than
/// the minimum number of rated titles are shared or the pair has no non-neutral overlap.
/// </summary>
public record MatchSummary(
    string UserName, string DisplayName, bool IsSample, int? Percent, string Label,
    int SharedCount, IReadOnlyList<SharedTitle> SharedTitles, string Explanation,
    bool CanFollow = false, bool ViewerFollows = false);

public record MatchPage(
    bool ViewerEligible, IReadOnlyList<MatchSummary> Items, int Page, int PageSize, int Total,
    IReadOnlyList<MatchSummary> Demo);

public enum MatchOutcome { Ok, ViewerNotOptedIn, NotFound }

public record MatchLookup(MatchOutcome Outcome, MatchSummary? Match);

/// <summary>A member recommended for a mood. <c>Percent</c> is at least the recommendation threshold. It is NOT the taste-match percentage.</summary>
public record MoodMember(string UserName, string DisplayName, int Percent, string Explanation, string ProfileUrl, bool CanFollow, bool ViewerFollows);

/// <param name="InsufficientCount">How many eligible members had too little public activity to be scored (a count only, no names).</param>
public record MoodMemberResult(IReadOnlyList<MoodMember> Items, int MinimumPercent, IReadOnlyList<string> Genres, string? Note, int InsufficientCount);
