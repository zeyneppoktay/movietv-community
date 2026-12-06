using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Social;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Follow / unfollow and follower lists (JSON). The acting user id always comes from the authentication cookie.
/// Unknown, private and sample targets all answer the same generic 404 so existence is never revealed.
/// </summary>
[ApiController]
[Route("api/follow")]
[EnableRateLimiting("api")]
public class FollowApiController : ControllerBase
{
    private const string NotFoundMessage = "We couldn't find that member.";
    public const string DemoCannotFollowMessage = "Demo accounts can't follow members.";
    private readonly IFollowService _follows;
    private readonly IMemberDirectory _directory;
    private readonly ILogger<FollowApiController> _log;

    public FollowApiController(IFollowService follows, IMemberDirectory directory, ILogger<FollowApiController> log)
    {
        _follows = follows; _directory = directory; _log = log;
    }

    private string? ViewerId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    /// <summary>Same character set and length limit as Identity's user names; anything else cannot be a member, so it is a plain 404.</summary>
    private static bool TryCleanName(string? raw, out string name)
    {
        name = (raw ?? string.Empty).Trim();
        if (name.Length is 0 or > 256) return false;
        foreach (var ch in name)
            if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) return false;
        return true;
    }

    private IActionResult Generic404() => NotFound(new ApiError(NotFoundMessage));
    private IActionResult Generic500() => StatusCode(StatusCodes.Status500InternalServerError, new ApiError("Something went wrong. Please try again."));

    /// <summary>Whether the signed-in member may follow anyone at all. Pages use it to show no Follow controls to a demo account.</summary>
    [HttpGet("eligibility")]
    [Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Eligibility(CancellationToken ct)
    {
        try { return Ok(new { canFollow = await _directory.CanFollowAsync(ViewerId, ct) }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Follow eligibility failed."); return Generic500(); }
    }

    [HttpPost("{userName}")]
    [Authorize]
    public Task<IActionResult> Follow(string userName, CancellationToken ct) => Change(userName, follow: true, ct);

    [HttpDelete("{userName}")]
    [Authorize]
    public Task<IActionResult> Unfollow(string userName, CancellationToken ct) => Change(userName, follow: false, ct);

    private async Task<IActionResult> Change(string userName, bool follow, CancellationToken ct)
    {
        if (!TryCleanName(userName, out var name)) return Generic404();
        try
        {
            var viewer = ViewerId;
            if (string.IsNullOrEmpty(viewer)) return Unauthorized();
            // A demo (sample) account never follows or unfollows anyone. Said plainly: the caller knows what kind of account they are,
            // and nothing about any other member is revealed. (FollowService refuses too; this is the visible answer.)
            if (!await _directory.CanFollowAsync(viewer, ct)) return StatusCode(StatusCodes.Status403Forbidden, new ApiError(DemoCannotFollowMessage));
            var r = follow ? await _follows.FollowAsync(viewer, name, ct) : await _follows.UnfollowAsync(viewer, name, ct);
            return r.Outcome switch
            {
                FollowOutcome.Ok => Ok(new { isFollowing = r.IsFollowing, changed = r.Changed, followerCount = r.FollowerCount }),
                FollowOutcome.SelfFollow => BadRequest(new ApiError("You can't follow yourself.")),
                _ => Generic404(),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Follow request failed.");
            return Generic500();
        }
    }

    // The lists differ per viewer (a private member sees themselves), so they are never cached.
    [HttpGet("{userName}/followers")]
    [AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Followers(string userName, [FromQuery] int page = 1, [FromQuery] int pageSize = FollowService.DefaultPageSize, CancellationToken ct = default) =>
        List(userName, page, pageSize, followers: true, ct);

    [HttpGet("{userName}/following")]
    [AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> Following(string userName, [FromQuery] int page = 1, [FromQuery] int pageSize = FollowService.DefaultPageSize, CancellationToken ct = default) =>
        List(userName, page, pageSize, followers: false, ct);

    // The fictional demo members on the same side, kept out of the real list and the real counts.
    [HttpGet("{userName}/followers/demo")]
    [AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> DemoFollowers(string userName, [FromQuery] int page = 1, [FromQuery] int pageSize = FollowService.DefaultPageSize, CancellationToken ct = default) =>
        List(userName, page, pageSize, followers: true, ct, demo: true);

    [HttpGet("{userName}/following/demo")]
    [AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> DemoFollowing(string userName, [FromQuery] int page = 1, [FromQuery] int pageSize = FollowService.DefaultPageSize, CancellationToken ct = default) =>
        List(userName, page, pageSize, followers: false, ct, demo: true);

    private async Task<IActionResult> List(string userName, int page, int pageSize, bool followers, CancellationToken ct, bool demo = false)
    {
        if (!TryCleanName(userName, out var name)) return Generic404();
        try
        {
            var result = demo
                ? await _directory.GetDemoRelationsAsync(ViewerId, name, followers, page, pageSize, ct)
                : followers
                    ? await _follows.GetFollowersAsync(ViewerId, name, page, pageSize, ct)
                    : await _follows.GetFollowingAsync(ViewerId, name, page, pageSize, ct);
            return result is null ? Generic404() : Ok(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Follow list request failed.");
            return Generic500();
        }
    }
}
