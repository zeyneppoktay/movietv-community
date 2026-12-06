using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Controllers.Api;

/// <summary>JSON endpoints used by the Browse and Home pages (fetch/AJAX). Public: catalog data only.</summary>
[ApiController]
[Route("api/titles")]
[EnableRateLimiting("api")]
public class TitlesApiController : ControllerBase
{
    private readonly ICatalogService _catalog;
    private readonly TmdbImageUrls _images;
    private readonly ILogger<TitlesApiController> _log;

    public TitlesApiController(ICatalogService catalog, TmdbImageUrls images, ILogger<TitlesApiController> log)
    {
        _catalog = catalog; _images = images; _log = log;
    }

    [HttpGet("browse")]
    [ProducesResponseType(typeof(BrowseResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Browse(
        [FromQuery] string? q, [FromQuery] string? type, [FromQuery] string? genre, [FromQuery] string? year,
        [FromQuery] string? rating, [FromQuery] string? sort, [FromQuery] int? page, CancellationToken ct)
    {
        if (!BrowseQuery.TryCreate(q, type, genre, year, rating, sort, page, out var query, out var error))
            return BadRequest(new ApiError(error!));

        try
        {
            var result = await _catalog.BrowseAsync(query, ct);
            var items = result.Result.Items.Select(i => new TitleCardDto(
                i.TmdbId, i.MediaType.ToSlug(), i.Title, i.Year, _images.Poster(i.PosterPath), Trim(i.Overview, 220),
                i.Genres.Take(3).ToList(), i.VoteAverage, i.VoteCount,
                Url.Action("Details", "Title", new { type = i.MediaType.ToSlug(), id = i.TmdbId }) ?? "#", i.IsSample)).ToList();

            return Ok(new BrowseResponse(result.Source, result.Notice, result.Result.Page, result.Result.TotalPages, result.Result.TotalResults, items));
        }
        catch (TmdbUnavailableException ex)
        {
            _log.LogWarning(ex, "Browse failed because TMDB is unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ApiError("Movie and TV data is temporarily unavailable. Please try again in a moment."));
        }
    }

    private static string? Trim(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
