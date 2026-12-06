using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Data;

namespace MovieTV.Web.Controllers;

/// <summary>Message-report review page shell (administrators only). The page shows report snapshots only, never a conversation.</summary>
[Authorize(Roles = Roles.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminReportsController : Controller
{
    [HttpGet("/AdminReports")]
    public IActionResult Index()
    {
        ViewData["Title"] = "Message reports";
        ViewData["Nav"] = "reports";
        ViewData["Page"] = "admin-message-reports";
        return View();
    }
}
