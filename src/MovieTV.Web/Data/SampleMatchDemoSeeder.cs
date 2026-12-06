using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>
/// Development-only seeding of fictional members and ratings (<see cref="SampleMatchDemoData"/>) so the Matches page has something to show.
/// Idempotent and additive: it adds only members and ratings that are missing, never changes or deletes an existing row, and never
/// touches a real member's data. Everything it adds is flagged IsSample, so it is kept out of real-member matching and statistics.
/// It is called from Program.cs only when the environment is Development and demo mode is on.
/// </summary>
public class SampleMatchDemoSeeder
{
    private readonly AppDbContext _db;
    private readonly ILogger<SampleMatchDemoSeeder> _log;

    public SampleMatchDemoSeeder(AppDbContext db, ILogger<SampleMatchDemoSeeder> log) { _db = db; _log = log; }

    public async Task<(int Members, int Ratings)> SeedAsync(CancellationToken ct = default)
    {
        var existing = (await _db.Users.Select(u => u.NormalizedUserName!).ToListAsync(ct)).ToHashSet();
        var addedMembers = 0;
        foreach (var m in SampleMatchDemoData.Members.Where(m => !existing.Contains(m.UserName.ToUpperInvariant())))
        {
            var email = $"{m.UserName}@sample.invalid";
            _db.Users.Add(new ApplicationUser
            {
                UserName = m.UserName, NormalizedUserName = m.UserName.ToUpperInvariant(),
                Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true,
                DisplayName = m.DisplayName, Bio = m.Bio, IsSample = true,
                SecurityStamp = Guid.NewGuid().ToString("N"), LockoutEnabled = true, LockoutEnd = DateTimeOffset.MaxValue,   // no password, locked out forever
                CreatedUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            });
            addedMembers++;
        }
        await _db.SaveChangesAsync(ct);

        // Only members that this seeder owns (a sample member with that user name), never a real account that happens to share a name.
        var ids = await _db.Users.Where(u => u.IsSample).ToDictionaryAsync(u => u.UserName!, u => u.Id, ct);
        var have = (await _db.Ratings.Select(r => new { r.UserId, r.TmdbId, r.MediaType }).ToListAsync(ct)).Select(r => (r.UserId, r.TmdbId, r.MediaType)).ToHashSet();
        var addedRatings = 0;
        foreach (var r in SampleMatchDemoData.Ratings)
        {
            if (!ids.TryGetValue(r.UserName, out var uid) || have.Contains((uid, r.TmdbId, r.Type))) continue;
            _db.Ratings.Add(new Rating { UserId = uid, TmdbId = r.TmdbId, MediaType = r.Type, Stars = r.Stars, UpdatedUtc = SampleCommunityData.DateFor(r.UserName, r.TmdbId, r.Type), IsSample = true });
            addedRatings++;
        }
        await _db.SaveChangesAsync(ct);
        if (addedMembers + addedRatings > 0) _log.LogInformation("Matches demo data: added {Members} sample members and {Ratings} sample ratings.", addedMembers, addedRatings);
        return (addedMembers, addedRatings);
    }
}
