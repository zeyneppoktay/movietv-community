using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Lists;

namespace MovieTV.Web.Services.Accounts;

public interface IProfileService
{
    /// <summary>The member's own profile, or null when no such (real, non-sample) account exists. Only that member's rows are read.</summary>
    Task<ProfileViewModel?> GetAsync(string userId, bool isAdmin, CancellationToken ct = default);
}

/// <summary>Builds the "My profile" page from existing data: the member's ratings, reviews and watchlist (via <see cref="IWatchlistService"/>).</summary>
public class ProfileService : IProfileService
{
    public const int RatingsShown = 8, ReviewsShown = 8, WatchlistShown = 6, ExcerptLength = 180;

    private readonly AppDbContext _db;
    private readonly IWatchlistService _watchlist;
    private readonly ICatalogService _catalog;
    private readonly ILogger<ProfileService> _log;

    public ProfileService(AppDbContext db, IWatchlistService watchlist, ICatalogService catalog, ILogger<ProfileService> log)
    {
        _db = db; _watchlist = watchlist; _catalog = catalog; _log = log;
    }

    public async Task<ProfileViewModel?> GetAsync(string userId, bool isAdmin, CancellationToken ct = default)
    {
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && !u.IsSample, ct);
        if (user is null) return null;

        // ---- ratings (own rows only)
        var ratings = _db.Ratings.AsNoTracking().Where(r => r.UserId == userId);
        var ratingCount = await ratings.CountAsync(ct);
        double? average = ratingCount > 0 ? await ratings.AverageAsync(r => r.Stars, ct) : null;
        var recentRatings = await ratings.OrderByDescending(r => r.UpdatedUtc).ThenByDescending(r => r.Id).Take(RatingsShown).ToListAsync(ct);

        // ---- reviews (own rows only; a removed review is shown to its author, with the reason)
        var reviews = _db.Reviews.AsNoTracking().Where(r => r.UserId == userId);
        var reviewCount = await reviews.CountAsync(ct);
        var removedCount = await reviews.CountAsync(r => r.IsRemoved, ct);
        var recentReviews = await reviews.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(ReviewsShown).ToListAsync(ct);

        // ---- watchlist (existing service; already scoped to the member)
        var items = await _watchlist.ListAsync(userId, null, ct);

        // Titles the member already has a name for (from their own reviews and watchlist), so most ratings need no catalog call.
        var known = new Dictionary<(MediaType, int), string>();
        foreach (var r in await reviews.Select(r => new { r.MediaType, r.TmdbId, r.Title }).ToListAsync(ct))
            if (!string.IsNullOrWhiteSpace(r.Title)) known[(r.MediaType, r.TmdbId)] = r.Title;
        foreach (var i in items)
            if (!string.IsNullOrWhiteSpace(i.Title)) known[(i.MediaType, i.TmdbId)] = i.Title;

        var ratingItems = new List<ProfileRatingItem>();
        foreach (var r in recentRatings)
            ratingItems.Add(new ProfileRatingItem(r.MediaType, r.TmdbId, await TitleOfAsync(known, r.MediaType, r.TmdbId, ct), UrlOf(r.MediaType, r.TmdbId), r.Stars, r.UpdatedUtc));

        var name = string.IsNullOrWhiteSpace(user.DisplayName) ? (user.UserName ?? "") : user.DisplayName;
        return new ProfileViewModel
        {
            UserName = user.UserName ?? string.Empty,
            DisplayName = name,
            Initials = InitialsOf(name),
            IsAdmin = isAdmin,
            MemberSinceUtc = user.CreatedUtc,

            RatingCount = ratingCount,
            AverageStars = average,
            Ratings = ratingItems,

            ReviewCount = reviewCount,
            RemovedReviewCount = removedCount,
            Reviews = recentReviews.Select(r => new ProfileReviewItem(
                r.Id, r.MediaType, r.TmdbId, string.IsNullOrWhiteSpace(r.Title) ? "Untitled" : r.Title, UrlOf(r.MediaType, r.TmdbId),
                Excerpt(r.Body), r.CreatedUtc, r.IsRemoved, r.RemovedReason)).ToList(),

            WatchlistCount = items.Count,
            PlannedCount = items.Count(i => i.Status == WatchStatus.Planned),
            WatchingCount = items.Count(i => i.Status == WatchStatus.Watching),
            WatchedCount = items.Count(i => i.Status == WatchStatus.Watched),
            Watchlist = items.Take(WatchlistShown).Select(i => new ProfileWatchItem(
                i.MediaType, i.TmdbId, string.IsNullOrWhiteSpace(i.Title) ? "Untitled" : i.Title, UrlOf(i.MediaType, i.TmdbId), i.Year, i.Status, i.AddedUtc)).ToList(),
        };
    }

    private async Task<string> TitleOfAsync(Dictionary<(MediaType, int), string> known, MediaType type, int id, CancellationToken ct)
    {
        if (known.TryGetValue((type, id), out var title)) return title;
        try
        {
            var details = await _catalog.GetDetailsAsync(type, id, ct);
            if (details is not null && !string.IsNullOrWhiteSpace(details.Title)) return known[(type, id)] = details.Title;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // TMDB down or the title is gone: the profile must still load. The link still works and the title page explains.
            _log.LogWarning(ex, "Could not look up the title of {Type} {Id} for a profile", type, id);
        }
        return "Title unavailable";
    }

    private static string UrlOf(MediaType type, int id) => $"/title/{type.ToSlug()}/{id}";

    private static string Excerpt(string body)
    {
        var text = (body ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ').Trim();
        return text.Length <= ExcerptLength ? text : text[..ExcerptLength].TrimEnd() + "…";
    }

    private static string InitialsOf(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var initials = parts.Length switch { 0 => "?", 1 => parts[0][..1], _ => parts[0][..1] + parts[^1][..1] };
        return initials.ToUpperInvariant();
    }
}
