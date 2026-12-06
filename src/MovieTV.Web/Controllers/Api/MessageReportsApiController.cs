using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Web.Controllers.Api;

/// <summary>A member reports ONE message they received. Only a snapshot of that message is kept.</summary>
[ApiController]
[Authorize]
[Route("api/messages/conversations/{conversationId:int}/messages/{messageId:int}/report")]
[EnableRateLimiting("api")]
public class MessageReportsApiController : ControllerBase
{
    private readonly IMessageReportService _reports;
    private readonly ILogger<MessageReportsApiController> _log;

    public MessageReportsApiController(IMessageReportService reports, ILogger<MessageReportsApiController> log)
    {
        _reports = reports; _log = log;
    }

    [HttpPost]
    public async Task<IActionResult> Report(int conversationId, int messageId, [FromBody] ReportMessageRequest request, CancellationToken ct)
    {
        var me = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(me)) return Unauthorized();
        try
        {
            var r = await _reports.ReportAsync(me, conversationId, messageId, request, ct);
            return r.Outcome switch
            {
                ReportOutcome.Created => StatusCode(StatusCodes.Status201Created, new { reported = true, alreadyReported = false }),
                ReportOutcome.AlreadyReported => Ok(new { reported = true, alreadyReported = true }),
                ReportOutcome.Invalid => MessagingApiResults.Invalid(this, r.Errors),
                _ => MessagingApiResults.NotFound(this),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Message report failed."); return MessagingApiResults.ServerError(this); }
    }
}
