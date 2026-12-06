using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Social;

namespace MovieTV.Web.Services.Social;

public class MemberDirectoryService : IMemberDirectory
{
    public const int DefaultPageSize = 12;
    public const int MaxPageSize = 50;
    public const int MaxPage = 10_000;
    public const int MaxQueryLength = 50;
    /// <summary>The demo list is small by design (fixed seed data); it is capped so it can never grow into a large response.</summary>
    public const int MaxDemo = 30;

    private readonly AppDbContext _db;
    public MemberDirectoryService(AppDbContext db) => _db = db;

    public async Task<bool> CanFollowAsync(string? viewerId, CancellationToken ct = default) =>
        !string.IsNullOrEmpty(viewerId) && await _db.Users.AsNoTracking().AnyAsync(u => u.Id == viewerId && !u.IsSample, ct);

    /// <summary>Drops control characters, trims and caps the length. Wildcards are escaped separately when the LIKE pattern is built.</summary>
    public static string CleanQuery(string? q)
    {
        var t = new string((q ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return t.Length > MaxQueryLength ? t[..MaxQueryLength].Trim() : t;
    }

    private static string LikePattern(string q) => "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public async Task<DirectoryResult> SearchAsync(string? viewerId, string? query, int page, int pageSize, CancellationToken ct = default)
    {
        var q = CleanQuery(query);
        page = Math.Clamp(page, 1, MaxPage);
        pageSize = pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var viewer = viewerId ?? string.Empty;

        IQueryable<ApplicationUser> Matching(IQueryable<ApplicationUser> users)
        {
            if (q.Length == 0) return users;
            var pattern = LikePattern(q);
            return users.Where(u => EF.Functions.Like(u.DisplayName, pattern, "\\") || EF.Functions.Like(u.UserName!, pattern, "\\"));
        }

        // Real, visible, not the viewer. Visibility alone would let the viewer's own (possibly private) profile through, so self is excluded:
        // the directory is a list of people to follow.
        var real = Matching(_db.Users.AsNoTracking().Where(u => !u.IsSample && u.Id != viewer).Where(Visibility.Members(viewerId)));
        var total = await real.CountAsync(ct);
        var rows = await real.OrderBy(u => u.DisplayName).ThenBy(u => u.NormalizedUserName).ThenBy(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(u => new { u.Id, UserName = u.UserName ?? string.Empty, u.DisplayName, u.Bio })
            .ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();

        var counts = ids.Count == 0 ? new Dictionary<string, int>() : await _db.Follows.AsNoTracking()
            .Where(f => ids.Contains(f.FolloweeId) && !f.Follower.IsSample)
            .Where(Visibility.Of<Follow>(f => f.Follower, viewerId))
            .GroupBy(f => f.FolloweeId).Select(g => new { Id = g.Key, N = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var following = viewer.Length == 0 || ids.Count == 0 ? new HashSet<string>() : (await _db.Follows.AsNoTracking()
            .Where(f => f.FollowerId == viewer && ids.Contains(f.FolloweeId)).Select(f => f.FolloweeId).ToListAsync(ct)).ToHashSet();

        var items = rows.Select(r => new DirectoryMember(r.UserName, r.DisplayName, string.IsNullOrWhiteSpace(r.Bio) ? null : r.Bio,
            counts.GetValueOrDefault(r.Id), following.Contains(r.Id), false)).ToList();

        var demoRows = await Matching(_db.Users.AsNoTracking().Where(u => u.IsSample).Where(Visibility.Members(viewerId)))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.NormalizedUserName).Take(MaxDemo)
            .Select(u => new { UserName = u.UserName ?? string.Empty, u.DisplayName, u.Bio }).ToListAsync(ct);
        var demo = demoRows.Select(d => new MemberSummary(d.UserName, d.DisplayName, string.IsNullOrWhiteSpace(d.Bio) ? null : d.Bio, true)).ToList();

        var characters = FictionalFollow.NormalizedNames;
        var followedCharacters = viewer.Length == 0 ? new List<string>() : await _db.Follows.AsNoTracking()
            .Where(f => f.FollowerId == viewer && f.Followee.IsSample && characters.Contains(f.Followee.NormalizedUserName!))
            .Select(f => f.Followee.UserName!).ToListAsync(ct);

        return new DirectoryResult(new DirectoryPage(items, page, pageSize, total, q), demo) { FollowedCharacters = followedCharacters.ToHashSet() };
    }

    public async Task<MemberPage?> GetDemoRelationsAsync(string? viewerId, string userName, bool followers, int page, int pageSize, CancellationToken ct = default)
    {
        var norm = (userName ?? string.Empty).Trim().ToUpperInvariant();
        if (norm.Length == 0) return null;
        var targetId = await _db.Users.AsNoTracking().Where(u => u.NormalizedUserName == norm).Where(Visibility.Members(viewerId))
            .Select(u => u.Id).FirstOrDefaultAsync(ct);
        if (targetId is null) return null;

        page = Math.Clamp(page, 1, MaxPage);
        pageSize = pageSize <= 0 ? FollowService.DefaultPageSize : Math.Min(pageSize, FollowService.MaxPageSize);

        var edges = followers
            ? _db.Follows.AsNoTracking().Where(f => f.FolloweeId == targetId && f.Follower.IsSample)
                .Select(f => new { f.Id, f.CreatedUtc, f.Follower.UserName, f.Follower.DisplayName, f.Follower.Bio })
            : _db.Follows.AsNoTracking().Where(f => f.FollowerId == targetId && f.Followee.IsSample && !FictionalFollow.NormalizedNames.Contains(f.Followee.NormalizedUserName!))   // the followable ones are in the main list, not here
                .Select(f => new { f.Id, f.CreatedUtc, f.Followee.UserName, f.Followee.DisplayName, f.Followee.Bio });
        var total = await edges.CountAsync(ct);
        var rows = await edges.OrderByDescending(e => e.CreatedUtc).ThenByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new MemberPage(rows.Select(r => new MemberSummary(r.UserName ?? string.Empty, r.DisplayName, r.Bio, true)).ToList(), page, pageSize, total);
    }
}
