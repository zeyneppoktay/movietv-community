using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Models.ViewModels;

/// <summary>A title the member rated. The title text comes from their own reviews/watchlist or the catalog, never invented.</summary>
public record ProfileRatingItem(MediaType MediaType, int TmdbId, string Title, string Url, double Stars, DateTime UpdatedUtc);

public record ProfileReviewItem(
    int Id, MediaType MediaType, int TmdbId, string Title, string Url, string Excerpt, DateTime CreatedUtc,
    bool Removed, string? RemovedReason);

public record ProfileWatchItem(MediaType MediaType, int TmdbId, string Title, string Url, int? Year, WatchStatus Status, DateTime AddedUtc);

/// <summary>Everything on the signed-in member's own profile page. Built only from that member's rows.</summary>
public class ProfileViewModel
{
    public string UserName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Initials { get; init; } = "?";
    public bool IsAdmin { get; init; }
    public DateTime MemberSinceUtc { get; init; }

    public int RatingCount { get; init; }
    public double? AverageStars { get; init; }
    public IReadOnlyList<ProfileRatingItem> Ratings { get; init; } = Array.Empty<ProfileRatingItem>();

    public int ReviewCount { get; init; }
    public int RemovedReviewCount { get; init; }
    public IReadOnlyList<ProfileReviewItem> Reviews { get; init; } = Array.Empty<ProfileReviewItem>();

    public int WatchlistCount { get; init; }
    public int PlannedCount { get; init; }
    public int WatchingCount { get; init; }
    public int WatchedCount { get; init; }
    public IReadOnlyList<ProfileWatchItem> Watchlist { get; init; } = Array.Empty<ProfileWatchItem>();
}
