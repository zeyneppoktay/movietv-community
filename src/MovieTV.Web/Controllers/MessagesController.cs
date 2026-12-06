using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Web.Controllers;

/// <summary>
/// The messaging page. All three addresses show the same chat screen (conversation list on the left, the open conversation on the right);
/// the URL only decides what is open first. The page is a shell: the list and the messages are loaded by messages.js from the JSON API.
/// A conversation address for anyone who is not a participant (an administrator included) is a plain 404.
/// </summary>
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MessagesController : Controller
{
    private readonly IConversationDetailService _details;

    public MessagesController(IConversationDetailService details) => _details = details;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    private IActionResult Chat(string title, ChatPageModel model)
    {
        ViewData["Title"] = title;
        ViewData["Page"] = "messages";
        ViewData["Nav"] = "messages";
        return View("Chat", model);
    }

    private static ChatPageModel Model(int? conversationId = null, string? status = null, string? user = null, string? name = null) =>
        new(conversationId, status, user, name, MessagingLimits.MaxBodyLength, MessagingLimits.DefaultMessagePageSize);

    [HttpGet("/Messages")]
    public IActionResult Index() => Chat("Messages", Model());

    [HttpGet("/Messages/{id:int}")]
    public async Task<IActionResult> Conversation(int id, CancellationToken ct)
    {
        var detail = await _details.GetDetailAsync(UserId, id, ct);
        if (detail is null) return NotFound();
        return Chat("Conversation with " + detail.Other.DisplayName, Model(conversationId: id));
    }

    [HttpGet("/Messages/New/{userName}")]
    public async Task<IActionResult> New(string userName, CancellationToken ct)
    {
        var target = await _details.ResolveNewAsync(UserId, userName, ct);
        switch (target.Status)
        {
            case NewConversationStatus.Existing:
                return Redirect("/Messages/" + target.ConversationId);
            case NewConversationStatus.NotFound:
                return NotFound();
            case NewConversationStatus.NotEligible:
                return Chat("New message", Model(status: "not-eligible"));
            case NewConversationStatus.SelfTarget:
                return Chat("New message", Model(status: "self"));
            default:
                return Chat("New message", Model(status: "ready", user: target.UserName, name: target.DisplayName));
        }
    }
}
