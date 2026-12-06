using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Web.Controllers.Api;

/// <summary>Block / unblock members and list the caller's own blocks (JSON). The caller always comes from the cookie.</summary>
[ApiController]
[Authorize]
[Route("api/blocks")]
[EnableRateLimiting("api")]
public class BlocksApiController : ControllerBase
{
    private readonly IMemberBlockService _blocks;
    private readonly ILogger<BlocksApiController> _log;

    public BlocksApiController(IMemberBlockService blocks, ILogger<BlocksApiController> log)
    {
        _blocks = blocks; _log = log;
    }

    private string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>Same character set and length limit as Identity's user names; anything else cannot be a member, so it is a plain 404.</summary>
    private static bool TryCleanName(string? raw, out string name)
    {
        name = (raw ?? string.Empty).Trim();
        if (name.Length is 0 or > 256) return false;
        foreach (var ch in name)
            if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) return false;
        return true;
    }

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var me = UserId;
        if (string.IsNullOrEmpty(me)) return Unauthorized();
        try { return Ok(new { items = await _blocks.ListAsync(me, ct) }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Block list failed."); return MessagingApiResults.ServerError(this); }
    }

    [HttpPost("{userName}")]
    public Task<IActionResult> Block(string userName, CancellationToken ct) => Change(userName, block: true, ct);

    [HttpDelete("{userName}")]
    public Task<IActionResult> Unblock(string userName, CancellationToken ct) => Change(userName, block: false, ct);

    private async Task<IActionResult> Change(string userName, bool block, CancellationToken ct)
    {
        if (!TryCleanName(userName, out var name)) return MessagingApiResults.NotFound(this);
        var me = UserId;
        if (string.IsNullOrEmpty(me)) return Unauthorized();
        try
        {
            var r = block ? await _blocks.BlockAsync(me, name, ct) : await _blocks.UnblockAsync(me, name, ct);
            return r.Outcome switch
            {
                BlockOutcome.Ok => Ok(new { isBlocked = r.IsBlocked, changed = r.Changed }),
                BlockOutcome.SelfBlock => BadRequest(new ApiError("You can't block yourself.")),
                _ => MessagingApiResults.NotFound(this),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Block change failed."); return MessagingApiResults.ServerError(this); }
    }
}
