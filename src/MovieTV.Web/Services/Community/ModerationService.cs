using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;

namespace MovieTV.Web.Services.Community;

/// <summary>
/// Basic moderation: an administrator can list reviews and remove one. Removal is a soft delete (the row stays, hidden from
/// everyone but its author, who is told). Callers must already have checked the Admin role; this service never decides who is an admin.
/// </summary>
public interface IModerationService
{
    Task<AdminReviewListDto> ListAsync(string status, int page, CancellationToken ct = default);
    Task<CommunityResult> RemoveAsync(string adminUserName, int reviewId, string? reason, CancellationToken ct = default);
}

public class ModerationService : IModerationService
{
    public const int PageSize = 15;
    public const int MaxReasonLength = 200;
    private readonly AppDbContext _db;

    public ModerationService(AppDbContext db) => _db = db;

    public async Task<AdminReviewListDto> ListAsync(string status, int page, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var all = _db.Reviews.AsNoTracking();
        var active = await all.CountAsync(r => !r.IsRemoved, ct);
        var removed = await all.CountAsync(r => r.IsRemoved, ct);

        var q = status switch { "removed" => all.Where(r => r.IsRemoved), "all" => all, _ => all.Where(r => !r.IsRemoved) };
        var total = status switch { "removed" => removed, "all" => active + removed, _ => active };

        var rows = await q.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Skip((page - 1) * PageSize).Take(PageSize)
            .Select(r => new
            {
                r.Id, r.Title, r.MediaType, r.TmdbId, r.Body, r.CreatedUtc, r.IsRemoved, r.RemovedReason, r.RemovedBy, r.RemovedUtc,
                r.User.UserName, r.User.DisplayName, r.User.IsSample,
                Stars = _db.Ratings.Where(x => x.UserId == r.UserId && x.TmdbId == r.TmdbId && x.MediaType == r.MediaType).Select(x => (double?)x.Stars).FirstOrDefault(),
            }).ToListAsync(ct);

        var items = rows.Select(r => new AdminReviewDto(
            r.Id, r.Title, r.MediaType.ToSlug(), r.TmdbId, $"/title/{r.MediaType.ToSlug()}/{r.TmdbId}",
            new ReviewAuthorDto(r.UserName!, r.DisplayName, r.IsSample), r.Stars, r.Body, r.CreatedUtc, r.IsRemoved, r.RemovedReason, r.RemovedBy, r.RemovedUtc)).ToList();

        return new AdminReviewListDto(items, page, (int)Math.Ceiling(total / (double)PageSize), total, active, removed);
    }

    public async Task<CommunityResult> RemoveAsync(string adminUserName, int reviewId, string? reason, CancellationToken ct = default)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason is { Length: > MaxReasonLength }) return new CommunityResult(CommunityOutcome.Invalid, $"The reason can be at most {MaxReasonLength} characters.");

        var review = await _db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId, ct);
        if (review is null) return new CommunityResult(CommunityOutcome.NotFound, "That review was not found.");
        if (review.IsRemoved) return new CommunityResult(CommunityOutcome.Ok, null, review.Id);   // already removed: idempotent

        review.IsRemoved = true; review.RemovedReason = reason; review.RemovedUtc = DateTime.UtcNow; review.RemovedBy = adminUserName;
        await _db.SaveChangesAsync(ct);
        return new CommunityResult(CommunityOutcome.Ok, null, review.Id);
    }
}
