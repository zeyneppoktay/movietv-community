using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Member directory (JSON, read-only). Anyone may read it; only real members with public profiles are listed, and the fictional demo
/// members come back in a separate <c>demo</c> list. The viewer id comes from the cookie only. Never cached, because it differs per viewer.
/// </summary>
[ApiController]
[Route("api/members")]
[EnableRateLimiting("api")]
public class MembersApiController : ControllerBase
{
    private readonly IMemberDirectory _directory;
    private readonly ILogger<MembersApiController> _log;
    public MembersApiController(IMemberDirectory directory, ILogger<MembersApiController> log) { _directory = directory; _log = log; }

    [HttpGet, AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Search([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = MemberDirectoryService.DefaultPageSize, CancellationToken ct = default)
    {
        try
        {
            var r = await _directory.SearchAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), q, page, pageSize, ct);
            return Ok(new { members = r.Members, demo = r.Demo });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Member directory request failed.");
            return StatusCode(StatusCodes.Status500InternalServerError, new ApiError("Something went wrong. Please try again."));
        }
    }
}
