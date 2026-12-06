using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>Seeds the fictional sample members, ratings and reviews. Idempotent: running it again adds nothing and never overwrites edits.</summary>
public class SampleCommunitySeeder
{
    private readonly AppDbContext _db;
    private readonly ILogger<SampleCommunitySeeder> _log;

    public SampleCommunitySeeder(AppDbContext db, ILogger<SampleCommunitySeeder> log)
    {
        _db = db; _log = log;
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        // 1) members: real Identity rows without a password, so nobody can sign in as them
        var existing = await _db.Users.Where(u => u.IsSample).Select(u => u.UserName!).ToListAsync(ct);
        // The original sample community plus the six labelled fictional characters (same record types, same rules).
        foreach (var m in SampleCommunityData.Members.Concat(FictionalCharacterData.Members).Where(m => !existing.Contains(m.UserName)))
        {
            _db.Users.Add(new ApplicationUser
            {
                UserName = m.UserName, NormalizedUserName = m.UserName.ToUpperInvariant(),
                Email = $"{m.UserName}@sample.invalid", NormalizedEmail = $"{m.UserName}@sample.invalid".ToUpperInvariant(),
                EmailConfirmed = true, DisplayName = m.DisplayName, Bio = m.Bio, IsSample = true,
                SecurityStamp = Guid.NewGuid().ToString("N"), LockoutEnabled = true,
                LockoutEnd = DateTimeOffset.MaxValue,      // belt and braces: locked out forever, on top of having no password
                CreatedUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            });
        }
        await _db.SaveChangesAsync(ct);

        // 2) ratings and reviews, only where the member has none yet for that title
        var ids = await _db.Users.Where(u => u.IsSample).ToDictionaryAsync(u => u.UserName!, u => u.Id, ct);
        var haveRatings = (await _db.Ratings.Where(r => r.IsSample).Select(r => new { r.UserId, r.TmdbId, r.MediaType }).ToListAsync(ct))
            .Select(r => (r.UserId, r.TmdbId, r.MediaType)).ToHashSet();
        var haveReviews = (await _db.Reviews.Where(r => r.IsSample).Select(r => new { r.UserId, r.TmdbId, r.MediaType }).ToListAsync(ct))
            .Select(r => (r.UserId, r.TmdbId, r.MediaType)).ToHashSet();

        int ratings = 0, reviews = 0;
        foreach (var e in SampleCommunityData.Entries.Concat(FictionalCharacterData.Entries))
        {
            if (!ids.TryGetValue(e.UserName, out var uid)) continue;
            var key = (uid, e.TmdbId, e.Type);
            var when = SampleCommunityData.DateFor(e.UserName, e.TmdbId, e.Type);
            if (!haveRatings.Contains(key)) { _db.Ratings.Add(new Rating { UserId = uid, TmdbId = e.TmdbId, MediaType = e.Type, Stars = e.Stars, UpdatedUtc = when, IsSample = true }); ratings++; }
            if (e.Review is not null && !haveReviews.Contains(key))
            {
                _db.Reviews.Add(new Review { UserId = uid, TmdbId = e.TmdbId, MediaType = e.Type, Title = e.Title, Body = e.Review, CreatedUtc = when, IsSample = true });
                reviews++;
            }
        }
        await _db.SaveChangesAsync(ct);
        if (ratings + reviews > 0) _log.LogInformation("Seeded {Ratings} sample ratings and {Reviews} sample reviews.", ratings, reviews);
    }
}
