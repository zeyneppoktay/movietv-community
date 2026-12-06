namespace MovieTV.Web.Data.Entities;

// Friends activity feed. Owned by the Integration Owner; writers must not edit this file.
//
// The feed itself is NOT stored: activities are derived at read time from the existing tables (Ratings, Reviews, Follows), so edits,
// deletes, moderation removals and privacy changes apply immediately and nothing can go stale or leak. Only a LIKE is stored.

/// <summary>
/// A member's like on one feed activity. The activity is identified by a stable text key built from its source row, for example
/// "rating:42", "review:7" or "follow:19" (see FeedActivityKey in the feed contracts). When the source row is deleted the activity
/// disappears from the feed, and its likes are simply never read again. One like per member per activity (unique index).
/// </summary>
public class FeedLike
{
    public int Id { get; set; }

    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>"rating:{id}", "review:{id}" or "follow:{id}". At most <see cref="MaxKeyLength"/> characters.</summary>
    public string ActivityKey { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public const int MaxKeyLength = 40;
}
