using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers;

/// <summary>
/// Member directory at /Members: real members with public profiles (search and paging) and a separate fictional demo section.
/// Anyone may browse; the page is rendered on the server, and members.js only wires the Follow buttons to /api/follow/{userName}.
/// Visibility is applied on every request, so a member who turns private disappears from the next load.
/// </summary>
public class MembersController : Controller
{
    private readonly IMemberDirectory _directory;
    public MembersController(IMemberDirectory directory) => _directory = directory;

    private string? ViewerId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet("/Members"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? q, int page = 1, CancellationToken ct = default)
    {
        var result = await _directory.SearchAsync(ViewerId, q, page, MemberDirectoryService.DefaultPageSize, ct);
        ViewData["Title"] = "Members";
        ViewData["Page"] = "members";
        ViewData["Nav"] = "members";
        var signedIn = User.Identity?.IsAuthenticated == true;
        return View(new MembersPageViewModel { Result = result, IsAuthenticated = signedIn, ViewerCanFollow = !signedIn || await _directory.CanFollowAsync(ViewerId, ct) });
    }
}
