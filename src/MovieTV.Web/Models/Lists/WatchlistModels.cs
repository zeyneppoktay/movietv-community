using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Models.Lists;

public static class WatchStatusExtensions
{
    /// <summary>JSON spelling: planned | watching | watched.</summary>
    public static string ToSlug(this WatchStatus s) => s switch
    {
        WatchStatus.Planned => "planned",
        WatchStatus.Watching => "watching",
        _ => "watched",
    };

    public static string Label(this WatchStatus s) => s switch
    {
        WatchStatus.Planned => "Plan to watch",
        WatchStatus.Watching => "Watching",
        _ => "Completed",
    };

    public static bool TryParseSlug(string? s, out WatchStatus status)
    {
        switch (s?.Trim().ToLowerInvariant())
        {
            case "planned": status = WatchStatus.Planned; return true;
            case "watching": status = WatchStatus.Watching; return true;
            case "watched": status = WatchStatus.Watched; return true;
            default: status = default; return false;
        }
    }
}

// ---- requests ---------------------------------------------------------------------------------------------------
public class AddWatchlistRequest
{
    public int TmdbId { get; set; }
    public string? MediaType { get; set; }
}

public class UpdateStatusRequest
{
    public string? Status { get; set; }
}

// ---- responses --------------------------------------------------------------------------------------------------
public record WatchlistItemDto(
    int Id, int TmdbId, string MediaType, string Title, int? Year, string? PosterUrl,
    string Status, string StatusLabel, DateTime AddedUtc, string Url);

public record WatchlistResponse(IReadOnlyList<WatchlistItemDto> Items, IReadOnlyDictionary<string, int> Counts);

/// <summary>Compact entry used to mark the right buttons on Browse/Home/Title pages.</summary>
public record WatchKeyDto(int Id, int TmdbId, string MediaType, string Status);

public enum AddOutcome { Added, Duplicate, TitleNotFound }

public record AddResult(AddOutcome Outcome, WatchlistItem? Item);
