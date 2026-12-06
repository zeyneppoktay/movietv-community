namespace MovieTV.Web.Models.Social;

/// <summary>
/// One real member in the directory. Only name, username, bio, follower count, the viewer's follow state and a sample flag are exposed.
/// <see cref="FollowerCount"/> counts REAL, visible followers only (sample/demo followers never raise it).
/// </summary>
public sealed record DirectoryMember(string UserName, string DisplayName, string? Bio, int FollowerCount, bool IsFollowing, bool IsSample);

/// <summary>One page of real, public members matching the search.</summary>
public sealed record DirectoryPage(IReadOnlyList<DirectoryMember> Items, int Page, int PageSize, int Total, string Query);

/// <summary>The directory: real members (paged) and, kept apart, the fictional demo members. Demo members can never be followed.</summary>
public sealed record DirectoryResult(DirectoryPage Members, IReadOnlyList<MemberSummary> Demo)
{
    /// <summary>User names of the fictional characters in <see cref="Demo"/> that the viewer already follows.</summary>
    public IReadOnlySet<string> FollowedCharacters { get; init; } = new HashSet<string>();
}
