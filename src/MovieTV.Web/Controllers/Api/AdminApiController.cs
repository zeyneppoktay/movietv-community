using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Services.Community;

namespace MovieTV.Web.Controllers.Api;

/// <summary>Moderation endpoints. The Admin role is enforced on the server for every call (hiding the button is not the control).</summary>
[ApiController]
[Authorize(Roles = Roles.Admin)]
[Route("api/admin/reviews")]
[EnableRateLimiting("api")]
public class AdminApiController : ControllerBase
{
    private readonly IModerationService _moderation;
    private readonly ILogger<AdminApiController> _log;

    public AdminApiController(IModerationService moderation, ILogger<AdminApiController> log)
    {
        _moderation = moderation; _log = log;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        status = string.IsNullOrWhiteSpace(status) ? "active" : status.Trim().ToLowerInvariant();
        if (status is not ("active" or "removed" or "all")) return BadRequest(new ApiError("Status must be active, removed or all."));
        if (page < 1 || page > 10000) return BadRequest(new ApiError("Page is out of range."));
        return Ok(await _moderation.ListAsync(status, page, ct));
    }

    [HttpPost("{id:int}/remove")]
    public async Task<IActionResult> Remove(int id, [FromBody] RemoveReviewRequest? body, CancellationToken ct)
    {
        var admin = User.Identity?.Name ?? "admin";
        var r = await _moderation.RemoveAsync(admin, id, body?.Reason, ct);
        switch (r.Outcome)
        {
            case CommunityOutcome.Ok:
                _log.LogInformation("Review {Id} removed by {Admin}.", id, admin);
                return Ok(new { id });
            case CommunityOutcome.Invalid: return BadRequest(new ApiError(r.Error!));
            default: return NotFound(new ApiError(r.Error ?? "Not found."));
        }
    }
}
