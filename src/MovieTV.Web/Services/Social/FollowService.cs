using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Social;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// Follow graph. Counts and lists contain REAL members only; sample (demo) members are listed separately by <see cref="IMemberDirectory"/>. Visibility is evaluated on every call (never cached): a member is visible to viewer V when
/// IsSample || IsProfilePublic || Id == V. Follow rows of members who later turn private stay in the database and are filtered when read.
/// </summary>
public class FollowService : IFollowService
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    /// <summary>Upper bound for <c>page</c>: a larger value would overflow the row offset. Pages beyond the data are simply empty.</summary>
    public const int MaxPage = 10_000;

    private readonly AppDbContext _db;
    public FollowService(AppDbContext db) => _db = db;

    // Identity's default normaliser is upper-invariant.
    private static string Normalize(string? userName) => (userName ?? string.Empty).Trim().ToUpperInvariant();

    private sealed record Target(string Id, bool IsSample, bool IsProfilePublic);

    private async Task<Target?> FindUserAsync(string userName, CancellationToken ct)
    {
        var norm = Normalize(userName);
        if (norm.Length == 0) return null;
        return await _db.Users.AsNoTracking()
            .Where(u => u.NormalizedUserName == norm)
            .Select(u => new Target(u.Id, u.IsSample, u.IsProfilePublic))
            .FirstOrDefaultAsync(ct);
    }

    private static bool IsVisible(Target t, string? viewerId) => Visibility.IsVisible(t.IsSample, t.IsProfilePublic, t.Id, viewerId);

    private Task<int> VisibleFollowerCountAsync(string targetId, string viewerId, CancellationToken ct) =>
        _db.Follows.AsNoTracking()
            .Where(f => f.FolloweeId == targetId && !f.Follower.IsSample)   // real members only: demo (sample) followers never raise the count
            .Where(Visibility.Of<Follow>(f => f.Follower, viewerId))
            .CountAsync(ct);

    public async Task<FollowResult> FollowAsync(string viewerId, string targetUserName, CancellationToken ct = default)
    {
        var notFound = new FollowResult(FollowOutcome.NotFound, false, false, 0);
        if (string.IsNullOrEmpty(viewerId) || !await _db.Users.AsNoTracking().AnyAsync(u => u.Id == viewerId && !u.IsSample, ct)) return notFound;   // a sample (demo) actor is outside the real-member boundary

        var target = await FindUserAsync(targetUserName, ct);
        if (target is null) return notFound;
        if (target.Id == viewerId) return new FollowResult(FollowOutcome.SelfFollow, false, false, 0);
        if ((target.IsSample && !FictionalFollow.Allows(target.IsSample, targetUserName)) || !IsVisible(target, viewerId)) return notFound;

        var changed = false;
        if (!await _db.Follows.AnyAsync(f => f.FollowerId == viewerId && f.FolloweeId == target.Id, ct))
        {
            _db.Follows.Add(new Follow { FollowerId = viewerId, FolloweeId = target.Id, CreatedUtc = DateTime.UtcNow });
            try
            {
                await _db.SaveChangesAsync(ct);
                changed = true;
            }
            catch (DbUpdateException)
            {
                // Unique-index race: a concurrent request inserted the same pair. Treat as already following if it is there now.
                _db.ChangeTracker.Clear();
                if (!await _db.Follows.AsNoTracking().AnyAsync(f => f.FollowerId == viewerId && f.FolloweeId == target.Id, ct)) throw;
            }
        }
        return new FollowResult(FollowOutcome.Ok, true, changed, await VisibleFollowerCountAsync(target.Id, viewerId, ct));
    }

    public async Task<FollowResult> UnfollowAsync(string viewerId, string targetUserName, CancellationToken ct = default)
    {
        var notFound = new FollowResult(FollowOutcome.NotFound, false, false, 0);
        if (string.IsNullOrEmpty(viewerId) || !await _db.Users.AsNoTracking().AnyAsync(u => u.Id == viewerId && !u.IsSample, ct)) return notFound;   // a sample (demo) actor is outside the real-member boundary

        var target = await FindUserAsync(targetUserName, ct);
        if (target is null) return notFound;
        if (target.Id == viewerId) return new FollowResult(FollowOutcome.SelfFollow, false, false, 0);

        // The viewer may always remove THEIR OWN existing follow, even if the target has since gone private (a member must not be stuck
        // following someone they can no longer see). This never creates anything: following a private or sample member stays impossible.
        var removed = await _db.Follows
            .Where(f => f.FollowerId == viewerId && f.FolloweeId == target.Id)
            .ExecuteDeleteAsync(ct) > 0;

        if ((target.IsSample && !FictionalFollow.Allows(target.IsSample, targetUserName)) || !IsVisible(target, viewerId))
        {
            // Only someone who actually had a follow row learns anything: they get Ok with the follower count withheld (0), never the real
            // number. Everyone else (no row) gets the same 404 as for an unknown member, so existence is still not revealed.
            return removed ? new FollowResult(FollowOutcome.Ok, false, true, 0) : notFound;
        }
        return new FollowResult(FollowOutcome.Ok, false, removed, await VisibleFollowerCountAsync(target.Id, viewerId, ct));
    }

    public Task<MemberPage?> GetFollowersAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(viewerId, userName, page, pageSize, followers: true, ct);

    public Task<MemberPage?> GetFollowingAsync(string? viewerId, string userName, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(viewerId, userName, page, pageSize, followers: false, ct);

    private async Task<MemberPage?> ListAsync(string? viewerId, string userName, int page, int pageSize, bool followers, CancellationToken ct)
    {
        var target = await FindUserAsync(userName, ct);
        if (target is null || !IsVisible(target, viewerId)) return null;

        page = Math.Clamp(page, 1, MaxPage);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);

        var edges = followers
            ? _db.Follows.AsNoTracking().Where(f => f.FolloweeId == target.Id && !f.Follower.IsSample).Where(Visibility.Of<Follow>(f => f.Follower, viewerId))
                .Select(f => new { f.Id, f.CreatedUtc, f.Follower.UserName, f.Follower.DisplayName, f.Follower.Bio, f.Follower.IsSample })
            : _db.Follows.AsNoTracking().Where(f => f.FollowerId == target.Id && (!f.Followee.IsSample || FictionalFollow.NormalizedNames.Contains(f.Followee.NormalizedUserName!))).Where(Visibility.Of<Follow>(f => f.Followee, viewerId))
                .Select(f => new { f.Id, f.CreatedUtc, f.Followee.UserName, f.Followee.DisplayName, f.Followee.Bio, f.Followee.IsSample });

        var total = await edges.CountAsync(ct);
        var rows = await edges.OrderByDescending(e => e.CreatedUtc).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var items = rows.Select(r => new MemberSummary(r.UserName ?? string.Empty, r.DisplayName, r.Bio, r.IsSample)).ToList();
        return new MemberPage(items, page, pageSize, total);
    }
}
