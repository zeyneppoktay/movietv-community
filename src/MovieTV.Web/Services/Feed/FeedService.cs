using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Feed;
using MovieTV.Web.Options;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Feed;

/// <summary>
/// Friends activity feed. Nothing is stored except likes: activities are derived at read time from Ratings, Reviews and Follows, so
/// edits, deletes, moderation removals and privacy changes apply immediately. Every query is scoped to the actors the viewer follows
/// who are REAL (not sample, not a demo account), visible to the viewer through <see cref="Visibility"/>, and not in a block with the
/// viewer (either direction). Sample members appear only in the separate demo list, which is inert (no likes).
/// </summary>
public class FeedService : IFeedService
{
    public const int FeedWindowDays = 10;
    public const int PageSize = 20;
    public const int MaxPage = 50;
    public const int DemoCount = 10;
    public const int ExcerptLength = 180;
    private const int MaxCatalogLookups = 20;

    private static readonly string[] DemoNames = { DemoOptions.UserName.ToUpperInvariant(), DemoOptions.AdminName.ToUpperInvariant() };

    private readonly AppDbContext _db;
    private readonly ICatalogService _catalog;
    private readonly TimeProvider _clock;
    private readonly ILogger<FeedService> _log;

    private readonly bool _demoMode;
    private readonly TmdbImageUrls? _images;

    public FeedService(AppDbContext db, ICatalogService catalog, ILogger<FeedService> log, TimeProvider? clock = null,
        IOptions<DemoOptions>? demo = null, TmdbImageUrls? images = null)
    {
        _demoMode = demo?.Value.Enabled ?? false; _images = images;
        _db = db; _catalog = catalog; _log = log; _clock = clock ?? TimeProvider.System;
    }

    private DateTime Cutoff() => _clock.GetUtcNow().UtcDateTime.AddDays(-FeedWindowDays);

    // ------------------------------------------------------------------ the visible-activity queries (single source of the filters)

    /// <summary>Ids of the real members the viewer follows that the viewer may see and is not blocked with.</summary>
    private IQueryable<string> Actors(string v)
    {
        var demo = DemoNames;
        return _db.Follows.AsNoTracking()
            .Where(f => f.FollowerId == v && !f.Follower.IsSample)   // a sample (demo) viewer has no real feed: it never reads real members' activity
            .Where(Visibility.Of<Follow>(f => f.Followee, v))
            .Where(f => !f.Followee.IsSample && !demo.Contains(f.Followee.NormalizedUserName!))
            .Where(f => !_db.MemberBlocks.Any(b => (b.BlockerId == v && b.BlockedId == f.FolloweeId) || (b.BlockerId == f.FolloweeId && b.BlockedId == v)))
            .Select(f => f.FolloweeId);
    }

    private IQueryable<Rating> VisibleRatings(string v, DateTime cutoff)
    {
        var actors = Actors(v);
        return _db.Ratings.AsNoTracking().Where(r => !r.IsSample && r.UpdatedUtc >= cutoff && actors.Contains(r.UserId));
    }

    private IQueryable<Review> VisibleReviews(string v, DateTime cutoff)
    {
        var actors = Actors(v);
        return _db.Reviews.AsNoTracking().Where(r => !r.IsSample && !r.IsRemoved && r.CreatedUtc >= cutoff && actors.Contains(r.UserId));
    }

    /// <summary>Follows made by followed members. The target must also be visible to the viewer, real, and not blocked with the viewer.</summary>
    private IQueryable<Follow> VisibleFollows(string v, DateTime cutoff)
    {
        var actors = Actors(v);
        var demo = DemoNames;
        return _db.Follows.AsNoTracking()
            .Where(f => f.CreatedUtc >= cutoff && actors.Contains(f.FollowerId))
            .Where(Visibility.Of<Follow>(f => f.Followee, v))
            .Where(f => !f.Followee.IsSample && !demo.Contains(f.Followee.NormalizedUserName!))
            .Where(f => !_db.MemberBlocks.Any(b => (b.BlockerId == v && b.BlockedId == f.FolloweeId) || (b.BlockerId == f.FolloweeId && b.BlockedId == v)));
    }

    // ------------------------------------------------------------------ feed

    private sealed record Row(FeedActivityType Type, int Id, DateTime When, string ActorUser, string ActorName,
        MediaType? Media, int TmdbId, string? ReviewTitle, string? Body, string ActorId, double? Stars, string? TargetId, string? TargetUser, string? TargetName);

    private static IEnumerable<Row> Order(IEnumerable<Row> rows) => rows.OrderByDescending(r => r.When).ThenBy(r => (int)r.Type).ThenByDescending(r => r.Id);

    public async Task<FeedPage> GetFeedAsync(string viewerId, int page, CancellationToken ct = default)
    {
        page = Math.Clamp(page, 1, MaxPage);
        var cutoff = Cutoff();
        var take = page * PageSize;

        var ratingQ = VisibleRatings(viewerId, cutoff);
        var reviewQ = VisibleReviews(viewerId, cutoff);
        var followQ = VisibleFollows(viewerId, cutoff);
        var total = await ratingQ.CountAsync(ct) + await reviewQ.CountAsync(ct) + await followQ.CountAsync(ct);

        var rows = new List<Row>();
        rows.AddRange((await ratingQ.OrderByDescending(r => r.UpdatedUtc).ThenByDescending(r => r.Id).Take(take)
            .Select(r => new { r.Id, r.UpdatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Stars, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Rating, r.Id, r.UpdatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, null, null, r.UserId, r.Stars, null, null, null)));
        rows.AddRange((await reviewQ.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(take)
            .Select(r => new { r.Id, r.CreatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Review, r.Id, r.CreatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId, null, null, null, null)));
        rows.AddRange((await followQ.OrderByDescending(f => f.CreatedUtc).ThenByDescending(f => f.Id).Take(take)
            .Select(f => new { f.Id, f.CreatedUtc, A = f.Follower.UserName, AN = f.Follower.DisplayName, f.FollowerId, f.FolloweeId, T = f.Followee.UserName, TN = f.Followee.DisplayName }).ToListAsync(ct))
            .Select(f => new Row(FeedActivityType.Follow, f.Id, f.CreatedUtc, f.A ?? "", f.AN, null, 0, null, null, f.FollowerId, null, f.FolloweeId, f.T, f.TN)));

        var pageRows = Order(rows).Skip((page - 1) * PageSize).Take(PageSize).ToList();
        var items = await BuildAsync(viewerId, pageRows, real: true, ct);

        var followingCount = await Actors(viewerId).CountAsync(ct);
        var demo = page == 1 ? await DemoAsync(ct) : new List<FeedActivity>();
        return new FeedPage(items, page, PageSize, total, FeedWindowDays, demo, followingCount)
        {
            Characters = page == 1 ? await CharactersAsync(viewerId, ct) : Array.Empty<FeedActivity>(),
            Samples = page == 1 && _demoMode ? await FeedShowcase.CommunityAsync(_clock.GetUtcNow(), _catalog, _images, _log, ct) : Array.Empty<ShowcaseActivity>(),
            Showcase = page == 1 && _demoMode ? await FeedShowcase.BuildAsync(_clock.GetUtcNow(), _catalog, _images, _log, ct) : Array.Empty<ShowcaseActivity>(),
        };
    }

    public const int CharacterCount = 12;

    /// <summary>
    /// What the fictional characters this member follows have "done": their seeded sample ratings and reviews, whatever their date (that
    /// content is fixed). Inert and labelled Sample, like all demo rows.
    /// </summary>
    private async Task<List<FeedActivity>> CharactersAsync(string viewerId, CancellationToken ct)
    {
        var names = FictionalFollow.NormalizedNames;
        var followed = _db.Follows.AsNoTracking()
            .Where(f => f.FollowerId == viewerId && !f.Follower.IsSample && f.Followee.IsSample && names.Contains(f.Followee.NormalizedUserName!))
            .Select(f => f.FolloweeId);
        var rows = new List<Row>();
        rows.AddRange((await _db.Ratings.AsNoTracking().Where(r => r.IsSample && followed.Contains(r.UserId)).OrderByDescending(r => r.UpdatedUtc).ThenByDescending(r => r.Id).Take(CharacterCount)
            .Select(r => new { r.Id, r.UpdatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Stars, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Rating, r.Id, r.UpdatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, null, null, r.UserId, r.Stars, null, null, null)));
        rows.AddRange((await _db.Reviews.AsNoTracking().Where(r => r.IsSample && !r.IsRemoved && followed.Contains(r.UserId)).OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(CharacterCount)
            .Select(r => new { r.Id, r.CreatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Review, r.Id, r.CreatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId, null, null, null, null)));
        return await BuildAsync(string.Empty, Order(rows).Take(CharacterCount).ToList(), real: false, ct);
    }

    private async Task<List<FeedActivity>> DemoAsync(CancellationToken ct)
    {
        var rows = new List<Row>();
        rows.AddRange((await _db.Ratings.AsNoTracking().Where(r => r.User.IsSample).OrderByDescending(r => r.UpdatedUtc).ThenByDescending(r => r.Id).Take(DemoCount)
            .Select(r => new { r.Id, r.UpdatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Stars, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Rating, r.Id, r.UpdatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, null, null, r.UserId, r.Stars, null, null, null)));
        rows.AddRange((await _db.Reviews.AsNoTracking().Where(r => r.User.IsSample && !r.IsRemoved).OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(DemoCount)
            .Select(r => new { r.Id, r.CreatedUtc, r.User.UserName, r.User.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId }).ToListAsync(ct))
            .Select(r => new Row(FeedActivityType.Review, r.Id, r.CreatedUtc, r.UserName ?? "", r.DisplayName, r.MediaType, r.TmdbId, r.Title, r.Body, r.UserId, null, null, null, null)));
        return await BuildAsync(string.Empty, Order(rows).Take(DemoCount).ToList(), real: false, ct);
    }

    private async Task<List<FeedActivity>> BuildAsync(string viewerId, List<Row> rows, bool real, CancellationToken ct)
    {
        if (rows.Count == 0) return new List<FeedActivity>();
        var keys = rows.Select(r => FeedActivityKey.Build(r.Type, r.Id)).ToList();

        // Stars shown on a review: the author's own rating of that title, if any.
        var reviewRows = rows.Where(r => r.Type == FeedActivityType.Review).ToList();
        var starsByAuthorTitle = new Dictionary<(string, MediaType, int), double>();
        if (reviewRows.Count > 0)
        {
            var users = reviewRows.Select(r => r.ActorId).Distinct().ToList();
            var tmdbIds = reviewRows.Select(r => r.TmdbId).Distinct().ToList();
            foreach (var x in await _db.Ratings.AsNoTracking().Where(r => users.Contains(r.UserId) && tmdbIds.Contains(r.TmdbId)).Select(r => new { r.UserId, r.MediaType, r.TmdbId, r.Stars }).ToListAsync(ct))
                starsByAuthorTitle[(x.UserId, x.MediaType, x.TmdbId)] = x.Stars;
        }

        var titles = await TitlesAsync(rows, ct);

        var counts = new Dictionary<string, int>();
        var mine = new HashSet<string>();
        if (real)
        {
            var demo = DemoNames;
            foreach (var g in await _db.FeedLikes.AsNoTracking().Where(l => keys.Contains(l.ActivityKey) && !l.User.IsSample && !demo.Contains(l.User.NormalizedUserName!))
                .GroupBy(l => l.ActivityKey).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct))
                counts[g.Key] = g.N;
            foreach (var k in await _db.FeedLikes.AsNoTracking().Where(l => l.UserId == viewerId && keys.Contains(l.ActivityKey)).Select(l => l.ActivityKey).ToListAsync(ct))
                mine.Add(k);
        }

        var followedTargets = new HashSet<string>();
        var targetIds = rows.Where(r => r.TargetId is not null).Select(r => r.TargetId!).Distinct().ToList();
        if (real && targetIds.Count > 0)
            foreach (var id in await _db.Follows.AsNoTracking().Where(f => f.FollowerId == viewerId && targetIds.Contains(f.FolloweeId)).Select(f => f.FolloweeId).ToListAsync(ct))
                followedTargets.Add(id);

        var result = new List<FeedActivity>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var key = keys[i];
            string? titleName = null, titleUrl = null, media = null, excerpt = null, targetUser = null, targetName = null;
            double? stars = r.Stars;
            if (r.Type != FeedActivityType.Follow && r.Media is { } m)
            {
                titleName = r.Type == FeedActivityType.Review && !string.IsNullOrWhiteSpace(r.ReviewTitle) ? r.ReviewTitle : titles.GetValueOrDefault((m, r.TmdbId), "Title unavailable");
                titleUrl = $"/title/{m.ToSlug()}/{r.TmdbId}";
                media = m.Label();
                if (r.Type == FeedActivityType.Review)
                {
                    excerpt = Excerpt(r.Body ?? string.Empty);
                    if (starsByAuthorTitle.TryGetValue((r.ActorId, m, r.TmdbId), out var s)) stars = s;
                }
            }
            else if (r.Type == FeedActivityType.Follow) { targetUser = r.TargetUser; targetName = string.IsNullOrWhiteSpace(r.TargetName) ? r.TargetUser : r.TargetName; }

            var canFollow = real && r.Type == FeedActivityType.Follow && r.TargetId is not null && r.TargetId != viewerId && !followedTargets.Contains(r.TargetId);
            result.Add(new FeedActivity(key, TypeName(r.Type), r.ActorUser, string.IsNullOrWhiteSpace(r.ActorName) ? r.ActorUser : r.ActorName, DateTime.SpecifyKind(r.When, DateTimeKind.Utc),
                titleName, titleUrl, media, stars, excerpt, targetUser, targetName,
                counts.GetValueOrDefault(key), mine.Contains(key), real, canFollow, !real));
        }
        return result;
    }

    private static string TypeName(FeedActivityType t) => t switch { FeedActivityType.Rating => "rating", FeedActivityType.Review => "review", _ => "follow" };

    private static string Excerpt(string body)
    {
        var text = Regex.Replace(body, @"\s+", " ").Trim();
        return text.Length <= ExcerptLength ? text : text[..ExcerptLength].TrimEnd() + "…";
    }

    /// <summary>Title names for rated/reviewed titles: from stored review titles first, then the catalog (bounded, failures tolerated).</summary>
    private async Task<Dictionary<(MediaType, int), string>> TitlesAsync(List<Row> rows, CancellationToken ct)
    {
        var known = new Dictionary<(MediaType, int), string>();
        var need = rows.Where(r => r.Media is not null).Select(r => (r.Media!.Value, r.TmdbId)).Distinct().ToList();
        foreach (var r in rows.Where(r => r.Type == FeedActivityType.Review && !string.IsNullOrWhiteSpace(r.ReviewTitle)))
            known[(r.Media!.Value, r.TmdbId)] = r.ReviewTitle!;
        var unresolved = need.Where(n => !known.ContainsKey(n)).ToList();
        if (unresolved.Count > 0)
        {
            var ids = unresolved.Select(n => n.TmdbId).Distinct().ToList();
            foreach (var x in await _db.Reviews.AsNoTracking().Where(r => ids.Contains(r.TmdbId) && !r.IsRemoved && r.Title != "").Select(r => new { r.MediaType, r.TmdbId, r.Title }).ToListAsync(ct))
                known.TryAdd((x.MediaType, x.TmdbId), x.Title);
        }
        var lookups = 0;
        foreach (var n in unresolved.Where(n => !known.ContainsKey(n)).ToList())
        {
            if (lookups++ >= MaxCatalogLookups) break;
            try
            {
                var d = await _catalog.GetDetailsAsync(n.Item1, n.TmdbId, ct);
                if (d is not null && !string.IsNullOrWhiteSpace(d.Title)) known[n] = d.Title;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log.LogWarning(ex, "Feed: title lookup failed for {Type} {Id}", n.Item1, n.TmdbId); }
        }
        return known;
    }

    // ------------------------------------------------------------------ likes

    public Task<FeedLikeResult> LikeAsync(string viewerId, string? activityKey, CancellationToken ct = default) => ChangeAsync(viewerId, activityKey, like: true, ct);
    public Task<FeedLikeResult> UnlikeAsync(string viewerId, string? activityKey, CancellationToken ct = default) => ChangeAsync(viewerId, activityKey, like: false, ct);

    private static readonly FeedLikeResult NotFound = new(FeedLikeOutcome.NotFound, false, false, 0);

    private async Task<bool> IsOwnAsync(string v, FeedActivityType type, int id, CancellationToken ct) => type switch
    {
        FeedActivityType.Rating => await _db.Ratings.AnyAsync(r => r.Id == id && r.UserId == v && !r.IsSample, ct),
        FeedActivityType.Review => await _db.Reviews.AnyAsync(r => r.Id == id && r.UserId == v && !r.IsRemoved && !r.IsSample, ct),
        _ => await _db.Follows.AnyAsync(f => f.Id == id && f.FollowerId == v, ct),
    };

    private async Task<bool> IsVisibleAsync(string v, FeedActivityType type, int id, CancellationToken ct)
    {
        var cutoff = Cutoff();
        return type switch
        {
            FeedActivityType.Rating => await VisibleRatings(v, cutoff).AnyAsync(r => r.Id == id, ct),
            FeedActivityType.Review => await VisibleReviews(v, cutoff).AnyAsync(r => r.Id == id, ct),
            _ => await VisibleFollows(v, cutoff).AnyAsync(f => f.Id == id, ct),
        };
    }

    private Task<int> CountAsync(string key, CancellationToken ct)
    {
        var demo = DemoNames;
        return _db.FeedLikes.AsNoTracking().CountAsync(l => l.ActivityKey == key && !l.User.IsSample && !demo.Contains(l.User.NormalizedUserName!), ct);
    }

    private async Task<FeedLikeResult> ChangeAsync(string viewerId, string? rawKey, bool like, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(viewerId) || !FeedActivityKey.TryParse(rawKey, out var type, out var id)) return NotFound;
        var key = FeedActivityKey.Build(type, id);   // canonical form
        if (await _db.Users.AsNoTracking().AnyAsync(u => u.Id == viewerId && u.IsSample, ct)) return NotFound;   // a sample (demo) actor never likes or unlikes: no crossing the demo/real boundary

        if (!like)
        {
            // Removing your own like needs no visibility: it reveals nothing and lets you clean up after a member turns private.
            var row = await _db.FeedLikes.FirstOrDefaultAsync(l => l.UserId == viewerId && l.ActivityKey == key, ct);
            if (row is not null)
            {
                _db.FeedLikes.Remove(row);
                try { await _db.SaveChangesAsync(ct); }
                catch (DbUpdateException) { _db.ChangeTracker.Clear(); /* removed by a concurrent request: same end state */ }
                return new FeedLikeResult(FeedLikeOutcome.Ok, false, true, await CountAsync(key, ct));
            }
            if (!await IsVisibleAsync(viewerId, type, id, ct)) return NotFound;
            return new FeedLikeResult(FeedLikeOutcome.Ok, false, false, await CountAsync(key, ct));
        }

        if (await IsOwnAsync(viewerId, type, id, ct)) return new FeedLikeResult(FeedLikeOutcome.OwnActivity, false, false, 0);
        if (!await IsVisibleAsync(viewerId, type, id, ct)) return NotFound;

        var changed = false;
        if (!await _db.FeedLikes.AnyAsync(l => l.UserId == viewerId && l.ActivityKey == key, ct))
        {
            _db.FeedLikes.Add(new FeedLike { UserId = viewerId, ActivityKey = key, CreatedUtc = _clock.GetUtcNow().UtcDateTime });
            try { await _db.SaveChangesAsync(ct); changed = true; }
            catch (DbUpdateException)
            {
                // Lost a race with a duplicate request (unique index): the like exists, which is the requested end state.
                _db.ChangeTracker.Clear();
            }
        }
        return new FeedLikeResult(FeedLikeOutcome.Ok, true, changed, await CountAsync(key, ct));
    }
}
