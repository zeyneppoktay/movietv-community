using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Controllers;

public class BrowseController : Controller
{
    private readonly ICatalogService _catalog;

    public BrowseController(ICatalogService catalog) => _catalog = catalog;

    /// <summary>The page shell. Results are loaded by browse.js from /api/titles/browse (fetch + JSON).</summary>
    [HttpGet]
    public IActionResult Index()
    {
        ViewData["Title"] = "Browse movies and TV series";
        ViewData["Nav"] = "browse";
        return View(new BrowseViewModel
        {
            Genres = GenreMap.UiGenres,
            Years = BrowseQuery.Years,
            IsSampleMode = _catalog.IsSampleMode,
        });
    }
}
