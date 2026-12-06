using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Data;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Accounts;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers;

/// <summary>
/// "My profile" (the target of the user-menu link). Private: the member is always taken from the sign-in cookie, never from the URL,
/// so there is no way to ask for anyone else's profile. Visitors are sent to the login page.
/// </summary>
[Authorize]
public class ProfileController : Controller
{
    private readonly IProfileService _profiles;
    private readonly IPublicProfileService _settings;

    public ProfileController(IProfileService profiles, IPublicProfileService settings) { _profiles = profiles; _settings = settings; }

    /// <summary>Edit profile and privacy settings. The page loads the current values and saves through /api/profile/settings.</summary>
    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Settings(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Challenge();
        var settings = await _settings.GetSettingsAsync(userId, ct);
        if (settings is null) return Challenge();

        ViewData["Title"] = "Profile settings";
        ViewData["Page"] = "profile-settings";
        return View(new ProfileSettingsPageViewModel { Settings = settings, AllGenres = GenreMap.UiGenres, MaxGenres = PublicProfileService.MaxGenres });
    }

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Challenge();

        var model = await _profiles.GetAsync(userId, User.IsInRole(Roles.Admin), ct);
        if (model is null) return Challenge();            // the account no longer exists: sign in again

        ViewData["Title"] = "My profile";
        ViewData["Page"] = "profile";
        return View(model);
    }
}
