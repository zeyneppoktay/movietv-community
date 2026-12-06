using MovieTV.Web.Models.Social;

namespace MovieTV.Web.Models.ViewModels;

/// <summary>A visible, non-removed review shown on a public profile.</summary>
public record PublicReviewItem(string Title, string Url, string TypeLabel, string Excerpt, DateTime CreatedUtc);

/// <summary>A star rating of a labelled Sample member, shown on that member's profile.</summary>
public record SampleRatingItem(string Title, string Url, string TypeLabel, double Stars);

public class PublicProfilePageViewModel
{
    public required PublicProfile Profile { get; init; }
    public IReadOnlyList<PublicReviewItem> Reviews { get; init; } = Array.Empty<PublicReviewItem>();
    public IReadOnlyList<SampleRatingItem> SampleRatings { get; init; } = Array.Empty<SampleRatingItem>();
    public bool IsAuthenticated { get; init; }
    /// <summary>
    /// False when the signed-in viewer is a demo account (the demo user or the demo administrator): the page then renders no Follow control,
    /// decided on the server by the same rule the follow API enforces. Always true for visitors and for every ordinary registered member.
    /// </summary>
    public bool ViewerCanFollow { get; init; } = true;
}

public class MemberListPageViewModel
{
    public required PublicProfile Profile { get; init; }
    public required MemberPage Members { get; init; }
    /// <summary>Sample (fictional) members on this side of the relationship, shown in their own group and never counted.</summary>
    public MemberPage? Demo { get; init; }
    public required string Kind { get; init; }   // "followers" or "following"
    public int TotalPages => Members.PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Members.Total / (double)Members.PageSize));
}

public class ProfileSettingsPageViewModel
{
    public required ProfileSettings Settings { get; init; }
    public IReadOnlyList<string> AllGenres { get; init; } = Array.Empty<string>();
    public int MaxGenres { get; init; }
}

public class MembersPageViewModel
{
    public required DirectoryResult Result { get; init; }
    public bool IsAuthenticated { get; init; }
    /// <summary>False for a demo account: the page then shows no Follow buttons (and says why).</summary>
    public bool ViewerCanFollow { get; init; } = true;
    public DirectoryPage Members => Result.Members;
    public int TotalPages => Members.PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Members.Total / (double)Members.PageSize));
}
