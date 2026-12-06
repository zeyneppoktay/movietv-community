using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Lists;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Lists;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// The signed-in user's watchlist (JSON). The user id always comes from the authentication cookie, never from the request,
/// and items owned by someone else answer 404 exactly like items that do not exist.
/// </summary>
[ApiController]
[Authorize]
[Route("api/watchlist")]
[EnableRateLimiting("api")]
public class WatchlistApiController : ControllerBase
{
    private readonly IWatchlistService _watchlist;
    private readonly TmdbImageUrls _images;
    private readonly ILogger<WatchlistApiController> _log;

    public WatchlistApiController(IWatchlistService watchlist, TmdbImageUrls images, ILogger<WatchlistApiController> log)
    {
        _watchlist = watchlist; _images = images; _log = log;
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>All of my items, newest first, with a per-status count. Optional ?status=planned|watching|watched.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, CancellationToken ct)
    {
        WatchStatus? filter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!WatchStatusExtensions.TryParseSlug(status, out var parsed)) return BadRequest(new ApiError("Status must be planned, watching or watched."));
            filter = parsed;
        }
        var all = await _watchlist.ListAsync(UserId, null, ct);
        var counts = new Dictionary<string, int>
        {
            ["all"] = all.Count,
            ["planned"] = all.Count(i => i.Status == WatchStatus.Planned),
            ["watching"] = all.Count(i => i.Status == WatchStatus.Watching),
            ["watched"] = all.Count(i => i.Status == WatchStatus.Watched),
        };
        var items = all.Where(i => filter is null || i.Status == filter).Select(ToDto).ToList();
        return Ok(new WatchlistResponse(items, counts));
    }

    /// <summary>Compact list of (type, tmdb id, status) used to mark the buttons on Browse, Home and Title pages.</summary>
    [HttpGet("keys")]
    public async Task<IActionResult> Keys(CancellationToken ct)
    {
        var all = await _watchlist.ListAsync(UserId, null, ct);
        return Ok(all.Select(i => new WatchKeyDto(i.Id, i.TmdbId, i.MediaType.ToSlug(), i.Status.ToSlug())));
    }

    [HttpPost("items")]
    public async Task<IActionResult> Add([FromBody] AddWatchlistRequest? request, CancellationToken ct)
    {
        if (request is null) return BadRequest(new ApiError("A request body is required."));
        if (!MediaTypeExtensions.TryParseSlug(request.MediaType, out var type)) return BadRequest(new ApiError("mediaType must be movie or tv."));
        if (request.TmdbId <= 0) return BadRequest(new ApiError("tmdbId must be a positive number."));

        try
        {
            var result = await _watchlist.AddAsync(UserId, type, request.TmdbId, ct);
            return result.Outcome switch
            {
                AddOutcome.Added => Created($"/api/watchlist/items/{result.Item!.Id}", ToDto(result.Item)),
                AddOutcome.Duplicate => Conflict(new { error = "This title is already on your watchlist.", item = ToDto(result.Item!) }),
                _ => NotFound(new ApiError("We couldn't find that title.")),
            };
        }
        catch (TmdbUnavailableException ex)
        {
            _log.LogWarning(ex, "Could not add to watchlist: catalog unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiError("Movie and TV data is temporarily unavailable, so the title could not be added. Please try again in a moment."));
        }
    }

    [HttpPut("items/{id:int}")]
    public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateStatusRequest? request, CancellationToken ct)
    {
        if (request is null || !WatchStatusExtensions.TryParseSlug(request.Status, out var status))
            return BadRequest(new ApiError("Status must be planned, watching or watched."));
        var item = await _watchlist.UpdateStatusAsync(UserId, id, status, ct);
        return item is null ? NotFound(new ApiError("That item is not on your watchlist.")) : Ok(ToDto(item));
    }

    [HttpDelete("items/{id:int}")]
    public async Task<IActionResult> Remove(int id, CancellationToken ct) =>
        await _watchlist.RemoveAsync(UserId, id, ct) ? NoContent() : NotFound(new ApiError("That item is not on your watchlist."));

    private WatchlistItemDto ToDto(WatchlistItem i) => new(
        i.Id, i.TmdbId, i.MediaType.ToSlug(), i.Title, i.Year, _images.Poster(i.PosterPath),
        i.Status.ToSlug(), i.Status.Label(), i.AddedUtc,
        Url.Action("Details", "Title", new { type = i.MediaType.ToSlug(), id = i.TmdbId }) ?? "#");
}
