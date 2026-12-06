using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MovieTV.Web.Controllers;

/// <summary>The friends activity page shell. Activities load from /api/feed (fetch + JSON). Visitors are sent to the login page.</summary>
[Authorize]
public class FeedController : Controller
{
    [HttpGet]
    public IActionResult Index()
    {
        ViewData["Title"] = "Friends activity";
        ViewData["Nav"] = "feed";
        return View();
    }
}
