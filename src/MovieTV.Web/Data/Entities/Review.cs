namespace MovieTV.Web.Data.Entities;

public class Review
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public int TmdbId { get; set; }
    public MediaType MediaType { get; set; }
    /// <summary>Title name at the time of posting (kept so admin lists and profiles can show it without a catalog call).</summary>
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; set; }

    /// <summary>Fictional sample content, always labelled Sample in the UI.</summary>
    public bool IsSample { get; set; }

    /// <summary>Soft removal by an administrator (basic moderation).</summary>
    public bool IsRemoved { get; set; }
    public string? RemovedReason { get; set; }
    public DateTime? RemovedUtc { get; set; }

    /// <summary>User name of the administrator who removed the review.</summary>
    public string? RemovedBy { get; set; }
}

public class Rating
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public int TmdbId { get; set; }
    public MediaType MediaType { get; set; }

    /// <summary>0.5 to 5 in half-star steps.</summary>
    public double Stars { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public bool IsSample { get; set; }
}
