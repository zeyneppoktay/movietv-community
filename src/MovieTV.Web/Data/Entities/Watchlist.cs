namespace MovieTV.Web.Data.Entities;

public class Watchlist
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;
    public string Name { get; set; } = "My watchlist";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<WatchlistItem> Items { get; set; } = new();
}

public class WatchlistItem
{
    public int Id { get; set; }
    public int WatchlistId { get; set; }
    public Watchlist Watchlist { get; set; } = null!;

    public int TmdbId { get; set; }
    public MediaType MediaType { get; set; }
    public WatchStatus Status { get; set; } = WatchStatus.Planned;
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    // Denormalised display data so the list still renders if TMDB is unreachable.
    public string Title { get; set; } = string.Empty;
    public string? PosterPath { get; set; }
    public int? Year { get; set; }
}
