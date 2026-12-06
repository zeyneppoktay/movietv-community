using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.Accounts;

public interface IUserProvisioningService
{
    /// <summary>Creates the preferences row and the default watchlist for a user if they do not exist yet.</summary>
    Task ProvisionAsync(string userId, CancellationToken ct = default);
}

public class UserProvisioningService : IUserProvisioningService
{
    private readonly AppDbContext _db;

    public UserProvisioningService(AppDbContext db) => _db = db;

    public async Task ProvisionAsync(string userId, CancellationToken ct = default)
    {
        if (!await _db.UserPreferences.AnyAsync(p => p.UserId == userId, ct))
            _db.UserPreferences.Add(new UserPreferences { UserId = userId });

        if (!await _db.Watchlists.AnyAsync(w => w.UserId == userId, ct))
            _db.Watchlists.Add(new Watchlist { UserId = userId });

        await _db.SaveChangesAsync(ct);
    }
}
