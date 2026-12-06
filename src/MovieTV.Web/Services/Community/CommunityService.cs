using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Options;
using MovieTV.Web.Services.Feed;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.Community;

/// <summary>
/// Ratings and reviews. Every write is scoped to the signed-in user's id, so other people's records cannot be reached:
/// they are reported as "not found", exactly like records that do not exist.
/// </summary>
public interface ICommunityService
{
    Task<CommunityRatingDto> GetRatingAsync(MediaType type, int tmdbId, CancellationToken ct = default);
    Task<TitleCommunityDto> GetAsync(string? userId, MediaType type, int tmdbId, int page, CancellationToken ct = default);

    Task<CommunityResult> SetRatingAsync(string userId, MediaType type, int tmdbId, double? stars, CancellationToken ct = default);
    Task<CommunityResult> ClearRatingAsync(string userId, MediaType type, int tmdbId, CancellationToken ct = default);

    Task<CommunityResult> CreateReviewAsync(string userId, MediaType type, int tmdbId, string? text, CancellationToken ct = default);
    Task<CommunityResult> UpdateReviewAsync(string userId, int reviewId, string? text, CancellationToken ct = default);
    Task<CommunityResult> DeleteReviewAsync(string userId, int reviewId, CancellationToken ct = default);
}

public class CommunityService : ICommunityService
{
    public const int PageSize = 10;

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;

    private readonly bool _demoMode;
    private readonly TimeProvider _clock;

    public CommunityService(AppDbContext db, ICatalogService catalog, IOptions<DemoOptions>? demo = null, TimeProvider? clock = null)
    {
        _db = db; _catalog = catalog; _demoMode = demo?.Value.Enabled ?? false; _clock = clock ?? TimeProvider.System;
    }

    // ------------------------------------------------------------------ read
    public async Task<CommunityRatingDto> GetRatingAsync(MediaType type, int tmdbId, CancellationToken ct = default)
    {
        var all = _db.Ratings.AsNoTracking().Where(r => r.TmdbId == tmdbId && r.MediaType == type);
        // The community rating is made of REAL members' ratings only. Ratings by the fictional sample members are counted and averaged
        // on their own, so the page can still show them (clearly labelled) without letting them move the real average.
        var real = all.Where(r => !r.IsSample);
        var sample = all.Where(r => r.IsSample);
        var realCount = await real.CountAsync(ct);
        var sampleCount = await sample.CountAsync(ct);
        double? realAvg = realCount > 0 ? Math.Round(await real.AverageAsync(r => r.Stars, ct), 1) : null;
        double? sampleAvg = sampleCount > 0 ? Math.Round(await sample.AverageAsync(r => r.Stars, ct), 1) : null;
        return new CommunityRatingDto(realAvg, realCount, sampleCount, sampleAvg);
    }

    public async Task<TitleCommunityDto> GetAsync(string? userId, MediaType type, int tmdbId, int page, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var community = await GetRatingAsync(type, tmdbId, ct);

        // Everyone else's visible reviews (my own review is returned separately so it can be edited in place).
        var others = _db.Reviews.AsNoTracking()
            .Where(r => r.TmdbId == tmdbId && r.MediaType == type && !r.IsRemoved && r.UserId != userId);
        var othersCount = await others.CountAsync(ct);

        var rows = await others.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(r => new
            {
                r.Id, r.Body, r.CreatedUtc, r.UpdatedUtc,
                r.User.UserName, r.User.DisplayName, r.User.IsSample,
                Stars = _db.Ratings.Where(x => x.UserId == r.UserId && x.TmdbId == r.TmdbId && x.MediaType == r.MediaType).Select(x => (double?)x.Stars).FirstOrDefault(),
            }).ToListAsync(ct);
        var reviews = rows.Select(r => new ReviewDto(r.Id, new ReviewAuthorDto(r.UserName!, r.DisplayName, r.IsSample), r.Stars, r.Body, r.CreatedUtc, r.UpdatedUtc, false)).ToList();

        MyActivityDto? mine = null;
        var mineVisible = 0;
        if (userId is not null)
        {
            var myRating = await _db.Ratings.AsNoTracking().Where(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type)
                .Select(r => (double?)r.Stars).FirstOrDefaultAsync(ct);
            var myReview = await _db.Reviews.AsNoTracking().Where(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type)
                .Select(r => new MyReviewDto(r.Id, r.Body, r.CreatedUtc, r.UpdatedUtc, r.IsRemoved, r.RemovedReason)).FirstOrDefaultAsync(ct);
            mine = new MyActivityDto(myRating, myReview);
            if (myReview is { Removed: false }) mineVisible = 1;
        }

        var totalPages = (int)Math.Ceiling(othersCount / (double)PageSize);
        return new TitleCommunityDto(community, mine, reviews, othersCount + mineVisible, page, totalPages)
        {
            Samples = _demoMode && page == 1 ? ShowcaseTitleContent.ForTitle(type, tmdbId, _clock.GetUtcNow()) : null,
        };
    }

    // ------------------------------------------------------------------ ratings
    public async Task<CommunityResult> SetRatingAsync(string userId, MediaType type, int tmdbId, double? stars, CancellationToken ct = default)
    {
        if (!ReviewRules.IsValidStars(stars)) return new CommunityResult(CommunityOutcome.Invalid, "Rate from 0.5 to 5 stars, in half-star steps.");

        var rating = await _db.Ratings.FirstOrDefaultAsync(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type, ct);
        if (rating is not null)
        {
            rating.Stars = stars!.Value; rating.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return new CommunityResult(CommunityOutcome.Ok);
        }

        if (await _catalog.GetDetailsAsync(type, tmdbId, ct) is null) return new CommunityResult(CommunityOutcome.TitleNotFound, "We couldn't find that title.");
        _db.Ratings.Add(new Rating { UserId = userId, TmdbId = tmdbId, MediaType = type, Stars = stars!.Value });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // A simultaneous request created it first (unique index): update that row instead.
            _db.ChangeTracker.Clear();
            var existing = await _db.Ratings.FirstOrDefaultAsync(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type, ct);
            if (existing is null) throw;
            existing.Stars = stars!.Value; existing.UpdatedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return new CommunityResult(CommunityOutcome.Created);
    }

    public async Task<CommunityResult> ClearRatingAsync(string userId, MediaType type, int tmdbId, CancellationToken ct = default)
    {
        var rating = await _db.Ratings.FirstOrDefaultAsync(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type, ct);
        if (rating is null) return new CommunityResult(CommunityOutcome.NotFound);
        _db.Ratings.Remove(rating);
        await _db.SaveChangesAsync(ct);
        return new CommunityResult(CommunityOutcome.Ok);
    }

    // ------------------------------------------------------------------ reviews
    public async Task<CommunityResult> CreateReviewAsync(string userId, MediaType type, int tmdbId, string? text, CancellationToken ct = default)
    {
        if (!ReviewRules.TryNormalize(text, out var body, out var error)) return new CommunityResult(CommunityOutcome.Invalid, error);

        var existing = await _db.Reviews.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == userId && r.TmdbId == tmdbId && r.MediaType == type, ct);
        if (existing is not null)
            return existing.IsRemoved
                ? new CommunityResult(CommunityOutcome.Removed, "Your review of this title was removed by a moderator.", existing.Id)
                : new CommunityResult(CommunityOutcome.Duplicate, "You have already reviewed this title. Edit your review instead.", existing.Id);

        var details = await _catalog.GetDetailsAsync(type, tmdbId, ct);   // may throw TmdbUnavailableException
        if (details is null) return new CommunityResult(CommunityOutcome.TitleNotFound, "We couldn't find that title.");

        var review = new Review { UserId = userId, TmdbId = tmdbId, MediaType = type, Title = details.Title.Length > 200 ? details.Title[..200] : details.Title, Body = body };
        _db.Reviews.Add(review);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            _db.Entry(review).State = EntityState.Detached;
            return new CommunityResult(CommunityOutcome.Duplicate, "You have already reviewed this title. Edit your review instead.");
        }
        return new CommunityResult(CommunityOutcome.Created, null, review.Id);
    }

    public async Task<CommunityResult> UpdateReviewAsync(string userId, int reviewId, string? text, CancellationToken ct = default)
    {
        var review = await _db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId && r.UserId == userId, ct);   // ownership is part of the query
        if (review is null) return new CommunityResult(CommunityOutcome.NotFound, "That review was not found.");
        if (review.IsRemoved) return new CommunityResult(CommunityOutcome.Removed, "This review was removed by a moderator and can't be edited.");
        if (!ReviewRules.TryNormalize(text, out var body, out var error)) return new CommunityResult(CommunityOutcome.Invalid, error);

        review.Body = body; review.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new CommunityResult(CommunityOutcome.Ok, null, review.Id);
    }

    public async Task<CommunityResult> DeleteReviewAsync(string userId, int reviewId, CancellationToken ct = default)
    {
        var review = await _db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId && r.UserId == userId, ct);
        if (review is null) return new CommunityResult(CommunityOutcome.NotFound, "That review was not found.");
        if (review.IsRemoved) return new CommunityResult(CommunityOutcome.Removed, "This review was removed by a moderator.");
        _db.Reviews.Remove(review);
        await _db.SaveChangesAsync(ct);
        return new CommunityResult(CommunityOutcome.Ok);
    }
}
