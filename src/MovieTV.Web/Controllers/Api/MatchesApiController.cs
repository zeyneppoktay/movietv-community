using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Matching;
using MovieTV.Web.Services.Matching;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Taste matches (JSON). The viewer id always comes from the authentication cookie. Responses differ per viewer and per rating change,
/// so they are never cached. Unknown, private, not-opted-in, blocked and sample-vs-real targets all answer the same generic 404.
/// Nothing here carries an individual star rating.
/// </summary>
[ApiController]
[Route("api/matches")]
[Authorize]
[EnableRateLimiting("api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MatchesApiController : ControllerBase
{
    private const string NotFoundMessage = "We couldn't find that member.";
    public const string SettingsUrl = "/Profile/Settings";
    private readonly IMatchingService _matches;
    private readonly ILogger<MatchesApiController> _log;

    public MatchesApiController(IMatchingService matches, ILogger<MatchesApiController> log) { _matches = matches; _log = log; }

    private string? ViewerId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    private static bool TryCleanName(string? raw, out string name)
    {
        name = (raw ?? string.Empty).Trim();
        if (name.Length is 0 or > 256) return false;
        foreach (var ch in name)
            if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) return false;
        return true;
    }

    private IActionResult Generic500() => StatusCode(StatusCodes.Status500InternalServerError, new ApiError("Something went wrong. Please try again."));

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = MatchingService.DefaultPageSize, CancellationToken ct = default)
    {
        try
        {
            var viewer = ViewerId;
            if (string.IsNullOrEmpty(viewer)) return Unauthorized();
            var r = await _matches.GetMatchesAsync(viewer, page, pageSize, ct);
            return Ok(new
            {
                viewerEligible = r.ViewerEligible,
                settingsUrl = r.ViewerEligible ? null : SettingsUrl,
                minSharedTitles = MatchingService.MinSharedTitles,
                matches = r.Items, page = r.Page, pageSize = r.PageSize, total = r.Total,
                demo = new { label = "Demo community (fictional)", matches = r.Demo },
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Matches list failed."); return Generic500(); }
    }

    [HttpGet("{userName}")]
    public async Task<IActionResult> One(string userName, CancellationToken ct)
    {
        if (!TryCleanName(userName, out var name)) return NotFound(new ApiError(NotFoundMessage));
        try
        {
            var viewer = ViewerId;
            if (string.IsNullOrEmpty(viewer)) return Unauthorized();
            var r = await _matches.GetMatchWithAsync(viewer, name, ct);
            return r.Outcome switch
            {
                MatchOutcome.Ok => Ok(r.Match),
                // Says something only about the viewer's own setting, never about the target.
                MatchOutcome.ViewerNotOptedIn => StatusCode(StatusCodes.Status403Forbidden,
                    new { error = "Turn on taste matching in your profile settings to compare with other members.", settingsUrl = SettingsUrl }),
                _ => NotFound(new ApiError(NotFoundMessage)),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Match lookup failed."); return Generic500(); }
    }
}
