using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Feed;
using MovieTV.Web.Services.Feed;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Friends activity feed and likes (JSON). The acting user id always comes from the authentication cookie. A malformed key, an unknown
/// activity and an activity the viewer may not see all answer the same generic 404.
/// </summary>
[ApiController]
[Route("api/feed")]
[EnableRateLimiting("api")]
[Authorize]
public class FeedApiController : ControllerBase
{
    private readonly IFeedService _feed;
    private readonly ILogger<FeedApiController> _log;

    public FeedApiController(IFeedService feed, ILogger<FeedApiController> log) { _feed = feed; _log = log; }

    private string? ViewerId => User.FindFirstValue(ClaimTypes.NameIdentifier);
    private IActionResult Generic404() => NotFound(new ApiError("We couldn't find that activity."));
    private IActionResult Generic500() => StatusCode(StatusCodes.Status500InternalServerError, new ApiError("Something went wrong. Please try again."));

    // Per-viewer content, so it must never be cached.
    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get([FromQuery] int page = 1, CancellationToken ct = default)
    {
        var viewer = ViewerId;
        if (string.IsNullOrEmpty(viewer)) return Unauthorized();
        try
        {
            return Ok(await _feed.GetFeedAsync(viewer, page, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Feed request failed."); return Generic500(); }
    }

    [HttpPost("likes/{activityKey}")]
    public Task<IActionResult> Like(string activityKey, CancellationToken ct) => Change(activityKey, like: true, ct);

    [HttpDelete("likes/{activityKey}")]
    public Task<IActionResult> Unlike(string activityKey, CancellationToken ct) => Change(activityKey, like: false, ct);

    private async Task<IActionResult> Change(string key, bool like, CancellationToken ct)
    {
        var viewer = ViewerId;
        if (string.IsNullOrEmpty(viewer)) return Unauthorized();
        try
        {
            var r = like ? await _feed.LikeAsync(viewer, key, ct) : await _feed.UnlikeAsync(viewer, key, ct);
            return r.Outcome switch
            {
                FeedLikeOutcome.Ok => Ok(new { liked = r.Liked, changed = r.Changed, likeCount = r.LikeCount }),
                FeedLikeOutcome.OwnActivity => BadRequest(new ApiError("You can't like your own activity.")),
                _ => Generic404(),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "Feed like request failed."); return Generic500(); }
    }
}
