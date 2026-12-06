namespace MovieTV.Web.Models.Community;

// ---- requests ---------------------------------------------------------------------------------------------------
public class SetRatingRequest
{
    public double? Stars { get; set; }
}

public class ReviewTextRequest
{
    public string? Text { get; set; }
}

public class RemoveReviewRequest
{
    public string? Reason { get; set; }
}

// ---- responses --------------------------------------------------------------------------------------------------
/// <summary>
/// The members' rating of a title. Always separate from the TMDB score, which is on a 10-point scale.
/// <see cref="Average"/> and <see cref="Count"/> are REAL members only. The fictional sample members' ratings are reported separately
/// (<see cref="SampleCount"/>, <see cref="SampleAverage"/>): they are shown and labelled as sample content but never counted in the average.
/// </summary>
public record CommunityRatingDto(double? Average, int Count, int SampleCount, double? SampleAverage = null);

public record ReviewAuthorDto(string UserName, string DisplayName, bool IsSample);

public record ReviewDto(int Id, ReviewAuthorDto Author, double? Rating, string Text, DateTime CreatedUtc, DateTime? UpdatedUtc, bool IsMine);

/// <summary>The signed-in user's own rating and review of this title (null for visitors).</summary>
public record MyActivityDto(double? Rating, MyReviewDto? Review);

public record MyReviewDto(int Id, string Text, DateTime CreatedUtc, DateTime? UpdatedUtc, bool Removed, string? RemovedReason);

public record TitleCommunityDto(
    CommunityRatingDto Community, MyActivityDto? Mine, IReadOnlyList<ReviewDto> Reviews,
    int ReviewCount, int Page, int TotalPages)
{
    /// <summary>Invented demonstration content for this title (demo mode, first page). Never part of any count or average above.</summary>
    public TitleSamplesDto? Samples { get; init; }
}

/// <summary>One invented sample entry: there is no account, rating or review behind it.</summary>
public record SampleReviewDto(string UserName, double? Rating, string? Text, DateTime CreatedUtc);

public record TitleSamplesDto(double? Average, int RatingCount, IReadOnlyList<SampleReviewDto> Entries);

public record AdminReviewDto(
    int Id, string Title, string MediaType, int TmdbId, string TitleUrl, ReviewAuthorDto Author, double? Rating, string Text,
    DateTime CreatedUtc, bool IsRemoved, string? RemovedReason, string? RemovedBy, DateTime? RemovedUtc);

public record AdminReviewListDto(IReadOnlyList<AdminReviewDto> Items, int Page, int TotalPages, int Total, int ActiveCount, int RemovedCount);

// ---- service results --------------------------------------------------------------------------------------------
public enum CommunityOutcome { Ok, Created, Duplicate, NotFound, TitleNotFound, Invalid, Removed }

public record CommunityResult(CommunityOutcome Outcome, string? Error = null, int? ReviewId = null);

public static class ReviewRules
{
    public const int MinLength = 20;
    public const int MaxLength = 1000;

    /// <summary>Trims and normalises line breaks, then checks length. Same limits as the original prototype's form and the client script.</summary>
    public static bool TryNormalize(string? text, out string normalized, out string? error)
    {
        normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (normalized.Length == 0) { error = "Write something about the title before posting."; return false; }
        if (normalized.Length < MinLength) { error = $"Please write at least {MinLength} characters ({normalized.Length} so far)."; return false; }
        if (normalized.Length > MaxLength) { error = $"Reviews can be at most {MaxLength} characters."; return false; }
        error = null; return true;
    }

    /// <summary>0.5 to 5 in half-star steps.</summary>
    public static bool IsValidStars(double? stars) =>
        stars is { } s && !double.IsNaN(s) && s >= 0.5 && s <= 5 && Math.Abs(s * 2 - Math.Round(s * 2)) < 1e-9;
}
