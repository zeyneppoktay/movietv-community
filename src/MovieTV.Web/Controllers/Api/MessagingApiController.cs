using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Web.Controllers.Api;

/// <summary>Body of "mark read". The member id is never part of a request: it always comes from the authentication cookie.</summary>
public sealed record MarkReadRequest(int UpToMessageId);

/// <summary>Shared answers for the messaging endpoints (generic texts so nothing reveals why a member or conversation is unavailable).</summary>
internal static class MessagingApiResults
{
    public const string NotFoundText = "We couldn't find that.";

    public static IActionResult NotFound(ControllerBase c) => c.NotFound(new ApiError(NotFoundText));
    public static IActionResult ServerError(ControllerBase c) => c.StatusCode(StatusCodes.Status500InternalServerError, new ApiError("Something went wrong. Please try again."));

    public static IActionResult Invalid(ControllerBase c, IReadOnlyDictionary<string, string>? errors)
    {
        var first = errors?.Values.FirstOrDefault() ?? "That wasn't valid.";
        return c.BadRequest(new { error = first, errors = errors ?? new Dictionary<string, string>() });
    }

    /// <summary>Maps a send/start result to the HTTP answer: Created 201, Ok 200, NotFound 404, NotEligible 403, Invalid 400, SelfTarget 400, Throttled 429 + Retry-After, Unavailable 403.</summary>
    public static IActionResult Map(ControllerBase c, MessagingResult r)
    {
        switch (r.Outcome)
        {
            case MessagingOutcome.Created:
                return c.StatusCode(StatusCodes.Status201Created, new { message = r.Message, conversation = r.Conversation });
            case MessagingOutcome.Ok:
                return c.Ok(new { message = r.Message, conversation = r.Conversation });
            case MessagingOutcome.Invalid:
                return Invalid(c, r.Errors);
            case MessagingOutcome.SelfTarget:
                return c.BadRequest(new ApiError("You can't message yourself."));
            case MessagingOutcome.NotEligible:
                return c.StatusCode(StatusCodes.Status403Forbidden, new ApiError("To start conversations, make your profile public in your profile settings."));
            case MessagingOutcome.Unavailable:
                return c.StatusCode(StatusCodes.Status403Forbidden, new ApiError("Messages can't be sent in this conversation right now."));
            case MessagingOutcome.NotSender:
                return c.StatusCode(StatusCodes.Status403Forbidden, new ApiError("You can only unsend your own messages."));
            case MessagingOutcome.Throttled:
                c.Response.Headers["Retry-After"] = Math.Max(1, r.RetryAfterSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return c.StatusCode(StatusCodes.Status429TooManyRequests, new
                {
                    error = $"You're sending messages too quickly. Please wait {Math.Max(1, r.RetryAfterSeconds)} seconds and try again.",
                    retryAfterSeconds = Math.Max(1, r.RetryAfterSeconds),
                });
            default:
                return NotFound(c);
        }
    }
}

/// <summary>
/// Direct messages (JSON). Every endpoint needs sign-in and takes the member id from the cookie only. Anything that is not the
/// caller's own conversation answers the same generic 404, administrators included.
/// </summary>
[ApiController]
[Authorize]
[Route("api/messages")]
[EnableRateLimiting("api")]
public class MessagingApiController : ControllerBase
{
    private readonly IMessagingService _messages;
    private readonly IConversationDetailService _details;
    private readonly IContactsService _contacts;
    private readonly ILogger<MessagingApiController> _log;

    public MessagingApiController(IMessagingService messages, IConversationDetailService details, IContactsService contacts, ILogger<MessagingApiController> log)
    {
        _messages = messages; _details = details; _contacts = contacts; _log = log;
    }

    private string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    private async Task<IActionResult> Guard(Func<string, Task<IActionResult>> action, CancellationToken ct)
    {
        var me = UserId;
        if (string.IsNullOrEmpty(me)) return Unauthorized();
        try { return await action(me); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Messaging request failed.");
            return MessagingApiResults.ServerError(this);
        }
    }

    [HttpGet("conversations"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = MessagingLimits.DefaultPageSize, CancellationToken ct = default) =>
        Guard(async me => Ok(await _messages.ListConversationsAsync(me, page, pageSize, ct)), ct);

    /// <summary>
    /// The members the caller follows, for the "Following" section of the inbox: who can be messaged, who already has a conversation, and
    /// who cannot (a fictional character). Listing someone here never creates a conversation, and blocked pairs are left out entirely.
    /// </summary>
    [HttpGet("contacts"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Contacts([FromQuery] int page = 1, [FromQuery] int pageSize = MessagingLimits.DefaultPageSize, CancellationToken ct = default) =>
        Guard(async me => Ok(await _contacts.ListAsync(me, page, pageSize, ct)), ct);

    [HttpPost("conversations")]
    public Task<IActionResult> Start([FromBody] StartConversationRequest request, CancellationToken ct) =>
        Guard(async me => MessagingApiResults.Map(this, await _messages.StartConversationAsync(me, request, ct)), ct);

    /// <summary>Header data for one conversation (the other member, "Seen" marker, whether sending is possible).</summary>
    [HttpGet("conversations/{id:int}"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Detail(int id, CancellationToken ct) =>
        Guard(async me => await _details.GetDetailAsync(me, id, ct) is { } d ? Ok(d) : MessagingApiResults.NotFound(this), ct);

    [HttpGet("conversations/{id:int}/messages"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Messages(int id, [FromQuery] int? before = null, [FromQuery] int limit = MessagingLimits.DefaultMessagePageSize, CancellationToken ct = default) =>
        Guard(async me =>
        {
            var detail = await _details.GetDetailAsync(me, id, ct);
            var page = detail is null ? null : await _messages.GetMessagesAsync(me, id, before, limit, ct);
            if (detail is null || page is null) return MessagingApiResults.NotFound(this);
            return Ok(new
            {
                items = page.Items, nextBefore = page.NextBefore,
                other = detail.Other, otherLastReadMessageId = detail.OtherLastReadMessageId, canSend = detail.CanSend, youBlockedThem = detail.YouBlockedThem,
            });
        }, ct);

    [HttpPost("conversations/{id:int}/messages")]
    public Task<IActionResult> Send(int id, [FromBody] SendMessageRequest request, CancellationToken ct) =>
        Guard(async me => MessagingApiResults.Map(this, await _messages.SendMessageAsync(me, id, request, ct)), ct);

    [HttpPost("conversations/{id:int}/read")]
    public Task<IActionResult> MarkRead(int id, [FromBody] MarkReadRequest request, CancellationToken ct) =>
        Guard(async me => await _messages.MarkReadAsync(me, id, request.UpToMessageId, ct) == MessagingOutcome.NotFound
            ? MessagingApiResults.NotFound(this)
            : Ok(new { unreadCount = await _messages.GetUnreadCountAsync(me, ct) }), ct);

    [HttpDelete("conversations/{id:int}/messages/{messageId:int}")]
    public Task<IActionResult> Unsend(int id, int messageId, CancellationToken ct) =>
        Guard(async me => await _messages.DeleteMessageAsync(me, id, messageId, ct) switch
        {
            MessagingOutcome.Ok => Ok(new { id = messageId, isDeleted = true }),
            MessagingOutcome.NotSender => MessagingApiResults.Map(this, MessagingResult.Of(MessagingOutcome.NotSender)),
            _ => MessagingApiResults.NotFound(this),
        }, ct);

    [HttpGet("unread-count"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> UnreadCount(CancellationToken ct) =>
        Guard(async me => Ok(new { unreadCount = await _messages.GetUnreadCountAsync(me, ct) }), ct);
}
