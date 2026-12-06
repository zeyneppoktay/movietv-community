using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Message-report review for administrators. It exposes the report snapshots only: there is no endpoint that reads a conversation or any
/// other message, and the report DTO carries no conversation or message id.
/// </summary>
[ApiController]
[Authorize(Roles = Roles.Admin)]
[Route("api/admin/message-reports")]
[EnableRateLimiting("api")]
public class AdminMessageReportsApiController : ControllerBase
{
    private readonly IMessageReportService _reports;
    private readonly ILogger<AdminMessageReportsApiController> _log;

    public AdminMessageReportsApiController(IMessageReportService reports, ILogger<AdminMessageReportsApiController> log)
    {
        _reports = reports; _log = log;
    }

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = MessagingLimits.DefaultPageSize, CancellationToken ct = default)
    {
        status = string.IsNullOrWhiteSpace(status) ? "open" : status.Trim().ToLowerInvariant();
        if (status is not ("open" or "dismissed" or "actioned" or "all")) return BadRequest(new ApiError("Status must be open, dismissed, actioned or all."));
        if (page < 1 || page > 10000) return BadRequest(new ApiError("Page is out of range."));
        try { return Ok(await _reports.ListAsync(status, page, pageSize, ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Report list failed."); return MessagingApiResults.ServerError(this); }
    }

    [HttpPost("{id:int}/resolve")]
    public async Task<IActionResult> Resolve(int id, [FromBody] ResolveReportRequest request, CancellationToken ct)
    {
        try
        {
            var r = await _reports.ResolveAsync(User.Identity?.Name ?? "admin", id, request, ct);
            return r.Outcome switch
            {
                ResolveOutcome.Ok => Ok(r.Report),
                ResolveOutcome.AlreadyResolved => Conflict(new ApiError("That report has already been resolved.")),
                ResolveOutcome.Invalid => MessagingApiResults.Invalid(this, r.Errors),
                _ => NotFound(new ApiError("We couldn't find that report.")),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Report resolve failed."); return MessagingApiResults.ServerError(this); }
    }
}
