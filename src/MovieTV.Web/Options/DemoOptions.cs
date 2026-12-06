namespace MovieTV.Web.Options;

/// <summary>
/// Demo mode switches (section "Demo"). Disabled by default; enabled in appsettings.Development.json. Program.cs forces it
/// off in every environment except Development (and the automated "Testing" one), whatever the configuration says.
/// When disabled, no demo accounts are seeded and the demo sign-in endpoint does not exist.
/// </summary>
public class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; }


    /// <summary>Fictional, publicly documented demo credentials for local Development only (see appsettings.Development.json). Supplied by configuration, never hard-coded in source. Only used to CREATE a missing demo account; an existing account's password is never changed.</summary>
    public string? UserPassword { get; set; }
    public string? AdminPassword { get; set; }

    public const string UserName = "mia_reels";
    public const string AdminName = "reel_admin";
}
