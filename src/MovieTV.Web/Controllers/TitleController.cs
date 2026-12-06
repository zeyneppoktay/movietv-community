using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Community;

namespace MovieTV.Web.Controllers;

public class TitleController : Controller
{
    private readonly ICatalogService _catalog;
    private readonly ICommunityService _community;
    private readonly TmdbImageUrls _images;
    private readonly ILogger<TitleController> _log;

    public TitleController(ICatalogService catalog, ICommunityService community, TmdbImageUrls images, ILogger<TitleController> log)
    {
        _catalog = catalog; _community = community; _images = images; _log = log;
    }

    /// <summary>/title/movie/27205 and /title/tv/1396. The media type is part of the address: a movie id is never looked up as TV.</summary>
    [HttpGet("title/{type}/{id:int}")]
    public async Task<IActionResult> Details(string type, int id, CancellationToken ct)
    {
        if (!MediaTypeExtensions.TryParseSlug(type, out var mediaType) || id <= 0) return NotFound();

        try
        {
            var details = await _catalog.GetDetailsAsync(mediaType, id, ct);
            if (details is null) return NotFound();

            // Community numbers come from our own database and are shown separately from the TMDB score.
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var community = await _community.GetRatingAsync(mediaType, id, ct);
            double? myRating = null;
            if (userId is not null) myRating = (await _community.GetAsync(userId, mediaType, id, 1, ct)).Mine?.Rating;

            ViewData["Title"] = details.Year is { } y ? $"{details.Title} ({y})" : details.Title;
            ViewData["Nav"] = "browse";
            ViewData["Description"] = details.Overview;
            return View(new TitleDetailsViewModel
            {
                Title = details,
                PosterUrl = _images.PosterLarge(details.PosterPath),
                BackdropUrl = _images.Backdrop(details.BackdropPath),
                Community = community,
                MyRating = myRating,
            });
        }
        catch (TmdbUnavailableException ex)
        {
            _log.LogWarning(ex, "Title details unavailable for {Type} {Id}", type, id);
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ViewData["Title"] = "Temporarily unavailable";
            ViewData["Nav"] = "browse";
            return View("Unavailable");
        }
    }
}
