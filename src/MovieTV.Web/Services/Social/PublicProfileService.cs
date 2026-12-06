using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Social;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// Public profiles (/u/{username}) and the signed-in member's own profile settings.
/// Visibility is applied at read time on every call: a member is visible to a viewer iff sample, public, or the viewer themselves.
/// Nothing is cached, so edits, deletes and moderation show up on the next request.
/// </summary>
public class PublicProfileService : IPublicProfileService
{
    public const int MaxDisplayName = 40, MaxBio = 300, MaxGenres = 8, ReviewsShown = 5, ExcerptLength = 180;

    private readonly AppDbContext _db;
    public PublicProfileService(AppDbContext db) => _db = db;

    private static string Norm(string? userName) => (userName ?? string.Empty).Trim().ToUpperInvariant();

    public async Task<PublicProfile?> GetPublicProfileAsync(string? viewerId, string userName, CancellationToken ct = default)
    {
        var v = viewerId ?? string.Empty;
        var normalized = Norm(userName);
        if (normalized.Length == 0) return null;

        var m = await _db.Users.AsNoTracking()
            .Where(u => u.NormalizedUserName == normalized)
            .Where(Visibility.Members(viewerId))
            .Select(u => new { u.Id, u.UserName, u.DisplayName, u.Bio, u.IsSample, u.CreatedUtc })
            .FirstOrDefaultAsync(ct);
        if (m is null) return null;

        // Counts include only REAL members the viewer may see (the same filter as the lists); sample/demo members are shown separately.
        var followers = await _db.Follows.AsNoTracking()
            .Where(f => f.FolloweeId == m.Id && !f.Follower.IsSample).Where(Visibility.Of<Follow>(f => f.Follower, viewerId)).CountAsync(ct);
        // Who this member follows: real members the viewer may see, plus the few labelled Sample members the site allows following (FictionalFollow).
        // Counted from the stored follow rows, with the same filter as the Following list, so the number and the list always agree.
        var followable = FictionalFollow.NormalizedNames;
        var following = await _db.Follows.AsNoTracking()
            .Where(f => f.FollowerId == m.Id && (!f.Followee.IsSample || followable.Contains(f.Followee.NormalizedUserName!))).Where(Visibility.Of<Follow>(f => f.Followee, viewerId)).CountAsync(ct);
        var isSelf = v.Length > 0 && m.Id == v;
        var isFollowing = v.Length > 0 && !isSelf && await _db.Follows.AsNoTracking().AnyAsync(f => f.FollowerId == v && f.FolloweeId == m.Id, ct);

        var genresRaw = await _db.UserPreferences.AsNoTracking().Where(p => p.UserId == m.Id).Select(p => p.FavoriteGenres).FirstOrDefaultAsync(ct);
        var name = string.IsNullOrWhiteSpace(m.DisplayName) ? (m.UserName ?? "") : m.DisplayName;
        return new PublicProfile(m.UserName ?? string.Empty, name, string.IsNullOrWhiteSpace(m.Bio) ? null : m.Bio, SplitGenres(genresRaw),
            m.IsSample, isSelf, followers, following, isFollowing, m.CreatedUtc);
    }

    /// <summary>Latest visible reviews of a visible member (soft-removed reviews are excluded). Same visibility rule, read at request time.</summary>
    public async Task<IReadOnlyList<PublicReviewItem>> GetRecentReviewsAsync(string? viewerId, string userName, CancellationToken ct = default)
    {
        var normalized = Norm(userName);
        var rows = await _db.Reviews.AsNoTracking()
            .Where(r => !r.IsRemoved && r.User.NormalizedUserName == normalized)
            .Where(Visibility.Of<Review>(r => r.User, viewerId))
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(ReviewsShown)
            .Select(r => new { r.MediaType, r.TmdbId, r.Title, r.Body, r.CreatedUtc })
            .ToListAsync(ct);
        return rows.Select(r => new PublicReviewItem(
            string.IsNullOrWhiteSpace(r.Title) ? "Untitled" : r.Title, $"/title/{r.MediaType.ToSlug()}/{r.TmdbId}", r.MediaType.Label(), Excerpt(r.Body), r.CreatedUtc)).ToList();
    }

    public async Task<IReadOnlyList<SampleRatingItem>> GetSampleRatingsAsync(string? viewerId, string userName, CancellationToken ct = default)
    {
        var normalized = Norm(userName);
        if (!SampleMatchDemoData.Members.Any(m => m.UserName.ToUpperInvariant() == normalized)) return Array.Empty<SampleRatingItem>();
        var rows = await _db.Ratings.AsNoTracking()
            .Where(r => r.IsSample && r.User.IsSample && r.User.NormalizedUserName == normalized)
            .Where(Visibility.Of<Rating>(r => r.User, viewerId))
            .OrderByDescending(r => r.Stars).ThenBy(r => r.TmdbId)
            .Select(r => new { r.MediaType, r.TmdbId, r.Stars }).ToListAsync(ct);
        return rows.Where(r => SampleMatchDemoData.Titles.ContainsKey((r.MediaType, r.TmdbId)))
            .Select(r => new SampleRatingItem(SampleMatchDemoData.Titles[(r.MediaType, r.TmdbId)], $"/title/{r.MediaType.ToSlug()}/{r.TmdbId}", r.MediaType.Label(), r.Stars)).ToList();
    }

    public async Task<ProfileSettings?> GetSettingsAsync(string userId, CancellationToken ct = default)
    {
        var u = await _db.Users.AsNoTracking().Where(x => x.Id == userId && !x.IsSample)
            .Select(x => new { x.DisplayName, x.Bio, x.IsProfilePublic, x.ShowInSimilarity }).FirstOrDefaultAsync(ct);
        if (u is null) return null;
        var genres = await _db.UserPreferences.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.FavoriteGenres).FirstOrDefaultAsync(ct);
        return new ProfileSettings(u.DisplayName, u.Bio, SplitGenres(genres), u.IsProfilePublic, u.ShowInSimilarity);
    }

    public async Task<SettingsResult> UpdateSettingsAsync(string userId, UpdateProfileSettingsRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        var name = (request.DisplayName ?? string.Empty).Trim();
        if (name.Length == 0) errors["displayName"] = "Enter a display name.";
        else if (name.Length > MaxDisplayName) errors["displayName"] = $"Keep the display name to {MaxDisplayName} characters or fewer.";
        else if (ProfileTextRules.CheckDisplayName(name) is { } nameProblem) errors["displayName"] = nameProblem;

        var bio = (request.Bio ?? string.Empty).Trim();
        if (bio.Length > MaxBio) errors["bio"] = $"Keep the bio to {MaxBio} characters or fewer.";
        else if (ProfileTextRules.CheckBio(bio) is { } bioProblem) errors["bio"] = bioProblem;

        var genres = new List<string>();
        foreach (var g in request.FavoriteGenres ?? Array.Empty<string>())
        {
            var canonical = GenreMap.UiGenres.FirstOrDefault(x => x.Equals((g ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonical is null) { errors["favoriteGenres"] = "Choose genres from the list only."; break; }
            if (!genres.Contains(canonical)) genres.Add(canonical);
        }
        if (!errors.ContainsKey("favoriteGenres") && genres.Count > MaxGenres) errors["favoriteGenres"] = $"Choose at most {MaxGenres} genres.";

        // A genre cannot be both a favourite and one the member avoids on the AI page (that page rejects the combination on its next save).
        // The avoided list is read only to check this; it is never changed here.
        if (!errors.ContainsKey("favoriteGenres") && genres.Count > 0)
        {
            var avoided = GenrePreferences.Parse(await _db.UserPreferences.AsNoTracking()
                .Where(p => p.UserId == userId).Select(p => p.AvoidGenres).FirstOrDefaultAsync(ct));
            var clash = genres.FirstOrDefault(g => avoided.Contains(g));
            if (clash is not null) errors["favoriteGenres"] = $"“{clash}” is in your avoided genres. Remove it from the avoided list on the AI page first.";
        }

        // Rule: a profile that is not public cannot opt in to similarity matching. Rejected (not silently changed) so the member knows.
        if (request.ShowInSimilarity && !request.IsProfilePublic) errors["showInSimilarity"] = "Make your profile public before opting in to similarity matches.";

        if (errors.Count > 0) return new SettingsResult(false, errors, null);

        var user = await _db.Users.FirstOrDefaultAsync(x => x.Id == userId && !x.IsSample, ct);
        if (user is null) return new SettingsResult(false, new Dictionary<string, string> { ["_"] = "Account not found." }, null);

        user.DisplayName = name;
        user.Bio = bio.Length == 0 ? null : bio;
        user.IsProfilePublic = request.IsProfilePublic;
        user.ShowInSimilarity = request.ShowInSimilarity;

        var prefs = await _db.UserPreferences.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (prefs is null) { prefs = new UserPreferences { UserId = userId }; _db.UserPreferences.Add(prefs); }
        prefs.FavoriteGenres = string.Join(",", genres);

        await _db.SaveChangesAsync(ct);
        return new SettingsResult(true, new Dictionary<string, string>(), new ProfileSettings(user.DisplayName, user.Bio, genres, user.IsProfilePublic, user.ShowInSimilarity));
    }

    private static IReadOnlyList<string> SplitGenres(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? Array.Empty<string>() : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string Excerpt(string body)
    {
        var text = (body ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ').Trim();
        return text.Length <= ExcerptLength ? text : text[..ExcerptLength].TrimEnd() + "…";
    }
}
