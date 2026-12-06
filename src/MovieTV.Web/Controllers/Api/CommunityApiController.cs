using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Community;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Community ratings and reviews (JSON). Reading is public. Writing needs a signed-in user, and the user id always comes from
/// the authentication cookie, never from the request. Other people's reviews answer 404, exactly like reviews that do not exist.
/// </summary>
[ApiController]
[Route("api/community")]
[EnableRateLimiting("api")]
public class CommunityApiController : ControllerBase
{
    private readonly ICommunityService _community;
    private readonly ILogger<CommunityApiController> _log;

    public CommunityApiController(ICommunityService community, ILogger<CommunityApiController> log)
    {
        _community = community; _log = log;
    }

    private string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet("{type}/{id:int}")]
    public async Task<IActionResult> Get(string type, int id, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        if (!TryTitle(type, id, out var mediaType, out var bad)) return bad!;
        if (page < 1 || page > 1000) return BadRequest(new ApiError("Page is out of range."));
        return Ok(await _community.GetAsync(UserId, mediaType, id, page, ct));
    }

    [Authorize, HttpPut("{type}/{id:int}/rating")]
    public async Task<IActionResult> SetRating(string type, int id, [FromBody] SetRatingRequest? body, CancellationToken ct)
    {
        if (!TryTitle(type, id, out var mediaType, out var bad)) return bad!;
        return await Run(() => _community.SetRatingAsync(UserId!, mediaType, id, body?.Stars, ct));
    }

    [Authorize, HttpDelete("{type}/{id:int}/rating")]
    public async Task<IActionResult> ClearRating(string type, int id, CancellationToken ct)
    {
        if (!TryTitle(type, id, out var mediaType, out var bad)) return bad!;
        return await Run(() => _community.ClearRatingAsync(UserId!, mediaType, id, ct));
    }

    [Authorize, HttpPost("{type}/{id:int}/review")]
    public async Task<IActionResult> CreateReview(string type, int id, [FromBody] ReviewTextRequest? body, CancellationToken ct)
    {
        if (!TryTitle(type, id, out var mediaType, out var bad)) return bad!;
        return await Run(() => _community.CreateReviewAsync(UserId!, mediaType, id, body?.Text, ct));
    }

    [Authorize, HttpPut("reviews/{reviewId:int}")]
    public async Task<IActionResult> UpdateReview(int reviewId, [FromBody] ReviewTextRequest? body, CancellationToken ct) =>
        await Run(() => _community.UpdateReviewAsync(UserId!, reviewId, body?.Text, ct));

    [Authorize, HttpDelete("reviews/{reviewId:int}")]
    public async Task<IActionResult> DeleteReview(int reviewId, CancellationToken ct) =>
        await Run(() => _community.DeleteReviewAsync(UserId!, reviewId, ct));

    // ------------------------------------------------------------------ helpers
    private bool TryTitle(string type, int id, out MediaType mediaType, out IActionResult? error)
    {
        error = null;
        if (!MediaTypeExtensions.TryParseSlug(type, out mediaType)) { error = BadRequest(new ApiError("Type must be movie or tv.")); return false; }
        if (id <= 0) { error = BadRequest(new ApiError("The title id must be a positive number.")); return false; }
        return true;
    }

    private async Task<IActionResult> Run(Func<Task<CommunityResult>> action)
    {
        try
        {
            var r = await action();
            return r.Outcome switch
            {
                CommunityOutcome.Created => StatusCode(StatusCodes.Status201Created, new { id = r.ReviewId }),
                CommunityOutcome.Ok => Ok(new { id = r.ReviewId }),
                CommunityOutcome.Invalid => BadRequest(new ApiError(r.Error ?? "Invalid request.")),
                CommunityOutcome.Duplicate => Conflict(new { error = r.Error, id = r.ReviewId }),
                CommunityOutcome.Removed => StatusCode(StatusCodes.Status403Forbidden, new ApiError(r.Error ?? "This review was removed by a moderator.")),
                _ => NotFound(new ApiError(r.Error ?? "Not found.")),
            };
        }
        catch (TmdbUnavailableException ex)
        {
            _log.LogWarning(ex, "Community write failed: catalog unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiError("Movie and TV data is temporarily unavailable, so this could not be saved. Please try again in a moment."));
        }
    }
}
