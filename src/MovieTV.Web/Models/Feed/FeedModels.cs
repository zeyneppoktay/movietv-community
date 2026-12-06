namespace MovieTV.Web.Models.Feed;

public enum FeedActivityType { Rating = 0, Review = 1, Follow = 2 }

/// <summary>
/// Stable activity keys: "rating:{id}", "review:{id}", "follow:{id}" built from the source row id. Parsing is strict: the key is
/// untrusted input from a URL, so anything other than exactly one of these three prefixes, a colon and a positive 32-bit integer
/// without sign, spaces or leading zeros is rejected (and the whole key must fit the 40-character column).
/// </summary>
public static class FeedActivityKey
{
    public const int MaxLength = 40;

    private static string Prefix(FeedActivityType t) => t switch
    {
        FeedActivityType.Rating => "rating",
        FeedActivityType.Review => "review",
        _ => "follow",
    };

    public static string Build(FeedActivityType type, int id) => Prefix(type) + ":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool TryParse(string? key, out FeedActivityType type, out int id)
    {
        type = default; id = 0;
        if (string.IsNullOrEmpty(key) || key.Length > MaxLength) return false;
        var colon = key.IndexOf(':');
        if (colon <= 0 || colon == key.Length - 1) return false;
        var prefix = key[..colon];
        var digits = key[(colon + 1)..];
        FeedActivityType t;
        switch (prefix)
        {
            case "rating": t = FeedActivityType.Rating; break;
            case "review": t = FeedActivityType.Review; break;
            case "follow": t = FeedActivityType.Follow; break;
            default: return false;
        }
        if (digits.Length > 10 || digits[0] == '0') return false;
        foreach (var ch in digits) if (ch is < '0' or > '9') return false;
        if (!int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id) || id <= 0) return false;
        type = t;
        return true;
    }
}

/// <summary>One activity as shown on the feed page. Text fields are plain text (encoded on output). Likes are always 0/false/disabled for demo rows.</summary>
public sealed record FeedActivity(
    string Key,
    string Type,                 // "rating" | "review" | "follow"
    string ActorUserName,
    string ActorDisplayName,
    DateTime WhenUtc,
    string? TitleName,
    string? TitleUrl,
    string? MediaLabel,          // "Film" | "TV series"
    double? Stars,
    string? Excerpt,
    string? TargetUserName,
    string? TargetDisplayName,
    int LikeCount,
    bool LikedByMe,
    bool CanLike,
    bool CanFollowTarget,
    bool IsSample);

public sealed record FeedPage(
    IReadOnlyList<FeedActivity> Items,
    int Page,
    int PageSize,
    int Total,
    int WindowDays,
    IReadOnlyList<FeedActivity> Demo,
    int FollowingCount)
{
    /// <summary>Latest sample ratings and reviews of the fictional characters the viewer follows (page 1). Never part of the real feed.</summary>
    public IReadOnlyList<FeedActivity> Characters { get; init; } = Array.Empty<FeedActivity>();

    /// <summary>Invented activity by sample usernames (demo mode, page 1 only). Never part of the viewer's feed or its counts.</summary>
    public IReadOnlyList<ShowcaseActivity> Samples { get; init; } = Array.Empty<ShowcaseActivity>();

    /// <summary>Clearly labelled fictional demonstration activity (demo mode, page 1 only). Never part of the viewer's feed or its counts.</summary>
    public IReadOnlyList<ShowcaseActivity> Showcase { get; init; } = Array.Empty<ShowcaseActivity>();
}

/// <summary>One fictional demonstration activity. It has no account behind it: nothing to follow, like or open.</summary>
public sealed record ShowcaseActivity(
    string Key, string ActorName, string Type, string TitleName, string TitleUrl, string MediaLabel, double? Stars, string? Text,
    DateTime WhenUtc, string? PosterUrl, string Label, string Disclaimer);

public enum FeedLikeOutcome { Ok, NotFound, OwnActivity }

public sealed record FeedLikeResult(FeedLikeOutcome Outcome, bool Liked, bool Changed, int LikeCount);
