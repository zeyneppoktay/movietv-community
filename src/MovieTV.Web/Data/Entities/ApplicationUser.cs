using Microsoft.AspNetCore.Identity;

namespace MovieTV.Web.Data.Entities;

public class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
    public string? Bio { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>True for fictional sample community members (they cannot sign in).</summary>
    public bool IsSample { get; set; }

    /// <summary>Whether other members may see this profile at /u/{username}. Off by default (privacy first). Sample members are always public demo data.</summary>
    public bool IsProfilePublic { get; set; }

    /// <summary>Opt-in to appear (name and score only) on other members' taste-match pages. Off by default; also requires <see cref="IsProfilePublic"/>.</summary>
    public bool ShowInSimilarity { get; set; }

    public UserPreferences? Preferences { get; set; }
    public List<Watchlist> Watchlists { get; set; } = new();
    public List<Review> Reviews { get; set; } = new();
    public List<Rating> Ratings { get; set; } = new();
    public List<Follow> Following { get; set; } = new();
    public List<Follow> Followers { get; set; } = new();
}
