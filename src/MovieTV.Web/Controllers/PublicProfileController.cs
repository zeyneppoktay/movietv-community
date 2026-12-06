using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers;

/// <summary>
/// Public profiles. Anyone may ask; a profile that is private (and not the viewer's own) answers exactly like a user that does not
/// exist (404, same body), so existence is never revealed. Visibility is evaluated on every request.
/// </summary>
public class PublicProfileController : Controller
{
    public const int PageSize = 20;

    private readonly IPublicProfileService _profiles;
    private readonly IFollowService _follows;
    private readonly IMemberDirectory _directory;

    public PublicProfileController(IPublicProfileService profiles, IFollowService follows, IMemberDirectory directory)
    {
        _profiles = profiles; _follows = follows; _directory = directory;
    }

    private string? ViewerId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet("/u/{userName}"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string userName, CancellationToken ct)
    {
        var profile = await _profiles.GetPublicProfileAsync(ViewerId, userName, ct);
        if (profile is null) return NotFound();

        var reviews = await _profiles.GetRecentReviewsAsync(ViewerId, userName, ct);
        var sampleRatings = await _profiles.GetSampleRatingsAsync(ViewerId, userName, ct);
        ViewData["Title"] = profile.DisplayName;
        ViewData["Page"] = "public-profile";
        var signedIn = User.Identity?.IsAuthenticated == true;
        return View(new PublicProfilePageViewModel
        {
            Profile = profile, Reviews = reviews, SampleRatings = sampleRatings, IsAuthenticated = signedIn,
            ViewerCanFollow = !signedIn || await _directory.CanFollowAsync(ViewerId, ct),   // the one rule: demo accounts never follow
        });
    }

    [HttpGet("/u/{userName}/followers"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Followers(string userName, int page = 1, CancellationToken ct = default) => List(userName, page, "followers", ct);

    [HttpGet("/u/{userName}/following"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Following(string userName, int page = 1, CancellationToken ct = default) => List(userName, page, "following", ct);

    private async Task<IActionResult> List(string userName, int page, string kind, CancellationToken ct)
    {
        page = Math.Max(1, page);
        var profile = await _profiles.GetPublicProfileAsync(ViewerId, userName, ct);
        if (profile is null) return NotFound();

        var members = kind == "followers"
            ? await _follows.GetFollowersAsync(ViewerId, userName, page, PageSize, ct)
            : await _follows.GetFollowingAsync(ViewerId, userName, page, PageSize, ct);
        if (members is null) return NotFound();
        var demo = await _directory.GetDemoRelationsAsync(ViewerId, userName, kind == "followers", 1, PageSize, ct);

        ViewData["Title"] = (kind == "followers" ? "Followers of " : "Following of ") + profile.DisplayName;
        ViewData["Page"] = "public-profile";
        return View("Members", new MemberListPageViewModel { Profile = profile, Members = members, Demo = demo, Kind = kind });
    }
}
