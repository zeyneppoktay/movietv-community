using MovieTV.Web.Models.Feed;

namespace MovieTV.Web.Services.Feed;

public interface IFeedService
{
    /// <summary>The viewer's feed (activity of real, visible members they follow, last <see cref="FeedService.FeedWindowDays"/> days) plus, on page 1, the separate demo section.</summary>
    Task<FeedPage> GetFeedAsync(string viewerId, int page, CancellationToken ct = default);

    /// <summary>Idempotent like. NotFound for malformed keys and for activities the viewer cannot currently see; OwnActivity for the viewer's own.</summary>
    Task<FeedLikeResult> LikeAsync(string viewerId, string? activityKey, CancellationToken ct = default);

    /// <summary>Idempotent unlike. Removes the viewer's own like row for a well-formed key even if the activity has since become invisible.</summary>
    Task<FeedLikeResult> UnlikeAsync(string viewerId, string? activityKey, CancellationToken ct = default);
}
