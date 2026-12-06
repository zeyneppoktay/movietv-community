using MovieTV.Web.Models.Social;

namespace MovieTV.Web.Services.Social;

/// <summary>Member directory (find people to follow) and the demo-only side of follower/following lists.</summary>
public interface IMemberDirectory
{
    /// <summary>
    /// Real members with public profiles (never sample members, never the viewer), filtered by an optional search of display name / username,
    /// plus the fictional demo members in a separate list. Visibility is applied at read time through <see cref="Visibility"/>.
    /// </summary>
    Task<DirectoryResult> SearchAsync(string? viewerId, string? query, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// The sample (fictional) members on one side of a member's follow relationships, for the separate "Demo (fictional)" group.
    /// Null when the member is not visible to the viewer (-> 404).
    /// </summary>
    Task<MemberPage?> GetDemoRelationsAsync(string? viewerId, string userName, bool followers, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// May this signed-in member follow or unfollow anyone? False for demo (sample) accounts such as the demo user and the demo administrator:
    /// they live in the separate demo environment and never act on real members. True for every ordinary registered member.
    /// </summary>
    Task<bool> CanFollowAsync(string? viewerId, CancellationToken ct = default);
}
