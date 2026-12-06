namespace MovieTV.Web.Data.Entities;

/// <summary>A directed "follower follows followee" relationship. Unique per pair; self-follow is blocked by a check constraint.</summary>
public class Follow
{
    public int Id { get; set; }
    public string FollowerId { get; set; } = string.Empty;
    public ApplicationUser Follower { get; set; } = null!;
    public string FolloweeId { get; set; } = string.Empty;
    public ApplicationUser Followee { get; set; } = null!;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
