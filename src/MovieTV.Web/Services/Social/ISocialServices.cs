using MovieTV.Web.Models.Social;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// Follow graph. The acting user id always comes from the auth cookie. Privacy is applied at read time on every method:
/// a private (non-sample) member is invisible to everyone but themselves, and sample members are never follow targets.
/// </summary>
public interface IFollowService
{
    Task<FollowResult> FollowAsync(string viewerId, string targetUserName, CancellationToken ct = default);
    Task<FollowResult> UnfollowAsync(string viewerId, string targetUserName, CancellationToken ct = default);

    /// <summary>Members following <paramref name="userName"/>, or null when that profile is not visible to the viewer (-> 404). Private members are omitted unless they are the viewer.</summary>
    Task<MemberPage?> GetFollowersAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Members that <paramref name="userName"/> follows, same visibility rules as <see cref="GetFollowersAsync"/>.</summary>
    Task<MemberPage?> GetFollowingAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default);
}

public interface IPublicProfileService
{
    /// <summary>The profile at /u/{username}, or null (-> 404, identical for "no such user" and "private") when the viewer may not see it.</summary>
    Task<PublicProfile?> GetPublicProfileAsync(string? viewerId, string userName, CancellationToken ct = default);

    /// <summary>The member's latest reviews for the public page, newest first. Soft-removed reviews are never included, and an empty list is returned when the member is not visible to the viewer.</summary>
    Task<IReadOnlyList<MovieTV.Web.Models.ViewModels.PublicReviewItem>> GetRecentReviewsAsync(string? viewerId, string userName, CancellationToken ct = default);

    /// <summary>The star ratings shown on the profile of one of the labelled Sample members of the Matches demo (empty for every other member).</summary>
    Task<IReadOnlyList<MovieTV.Web.Models.ViewModels.SampleRatingItem>> GetSampleRatingsAsync(string? viewerId, string userName, CancellationToken ct = default);

    Task<ProfileSettings?> GetSettingsAsync(string userId, CancellationToken ct = default);
    Task<SettingsResult> UpdateSettingsAsync(string userId, UpdateProfileSettingsRequest request, CancellationToken ct = default);
}
