namespace MovieTV.Web.Models.Social;

// Shared contracts for Phase 1 (follow, public profiles, privacy). Owned by the Integration Owner; writers must not edit this file.

/// <summary>
/// Result of a follow/unfollow call. Never a 409. For a member the caller may see, both operations are idempotent: repeating them is a
/// success with Changed=false. One deliberate exception: unfollowing a member who has since gone private removes the caller's OWN row
/// once (Ok, Changed=true, follower count withheld as 0); repeating it then returns NotFound, exactly like an unknown member, so the
/// existence of a private profile is not revealed.
/// </summary>
public enum FollowOutcome
{
    /// <summary>The relationship now exists / no longer exists. See <see cref="FollowResult.Changed"/> for whether this call changed it.</summary>
    Ok,
    /// <summary>Target does not exist, is private (and not the caller), or is a sample member, and the caller has no follow of it to remove. Surfaced as 404 so existence is not revealed.</summary>
    NotFound,
    /// <summary>The caller tried to follow themselves. Surfaced as 400.</summary>
    SelfFollow,
}

public sealed record FollowResult(FollowOutcome Outcome, bool IsFollowing, bool Changed, int FollowerCount);

/// <summary>A member as shown in follower/following lists. Never built for a private, non-sample member unless the viewer is that member.</summary>
public sealed record MemberSummary(string UserName, string DisplayName, string? Bio, bool IsSample);

public sealed record MemberPage(IReadOnlyList<MemberSummary> Items, int Page, int PageSize, int Total);

/// <summary>What /u/{username} shows. Built only for a visible profile; the service returns null (404) otherwise.</summary>
public sealed record PublicProfile(
    string UserName, string DisplayName, string? Bio, IReadOnlyList<string> FavoriteGenres,
    bool IsSample, bool IsSelf, int FollowerCount, int FollowingCount, bool ViewerIsFollowing,
    DateTime JoinedUtc);

/// <summary>The signed-in member's own editable settings. Privacy toggles default to false.</summary>
public sealed record ProfileSettings(string DisplayName, string? Bio, IReadOnlyList<string> FavoriteGenres, bool IsProfilePublic, bool ShowInSimilarity);

/// <summary>Input for a settings update (display name 1-40 chars, bio max 300, genres from the known list). User id never appears here.</summary>
public sealed record UpdateProfileSettingsRequest(string? DisplayName, string? Bio, IReadOnlyList<string>? FavoriteGenres, bool IsProfilePublic, bool ShowInSimilarity);

public sealed record SettingsResult(bool Success, IReadOnlyDictionary<string, string> Errors, ProfileSettings? Settings);
