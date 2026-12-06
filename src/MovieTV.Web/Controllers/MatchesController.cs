using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Services.Matching;

namespace MovieTV.Web.Controllers;

/// <summary>
/// The taste-match page. Members only (visitors are sent to log in). The server decides whether the viewer has opted in and renders the
/// opt-in prompt itself; the list is loaded from /api/matches by matches.js.
/// </summary>
[Authorize]
public class MatchesController : Controller
{
    private readonly IMatchingService _matches;
    public MatchesController(IMatchingService matches) => _matches = matches;

    [HttpGet("/Matches"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var viewer = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (viewer is null) return Challenge();
        ViewData["Title"] = "Taste matches";
        ViewData["Page"] = "matches";
        ViewData["Nav"] = "matches";
        return View(await _matches.IsViewerEligibleAsync(viewer, ct));
    }
}
