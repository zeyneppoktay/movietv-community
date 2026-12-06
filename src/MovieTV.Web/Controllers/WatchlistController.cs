using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MovieTV.Web.Controllers;

/// <summary>The watchlist page shell. Items load from /api/watchlist (fetch + JSON). Visitors are sent to the login page.</summary>
[Authorize]
public class WatchlistController : Controller
{
    [HttpGet]
    public IActionResult Index()
    {
        ViewData["Title"] = "My watchlist";
        ViewData["Nav"] = "watchlist";
        return View();
    }
}
