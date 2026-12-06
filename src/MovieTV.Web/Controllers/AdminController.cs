using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Data;

namespace MovieTV.Web.Controllers;

/// <summary>Moderation page shell (administrators only). Signed-out visitors go to the login page, other users get "Access denied".</summary>
[Authorize(Roles = Roles.Admin)]
public class AdminController : Controller
{
    [HttpGet]
    public IActionResult Index()
    {
        ViewData["Title"] = "Moderation";
        ViewData["Nav"] = "admin";
        return View();
    }

    /// <summary>AI Cost Optimization: provider pool, usage, quota and cost governance. Administrators only; the data comes from <c>api/admin/ai</c>, which enforces the role again.</summary>
    [HttpGet]
    public IActionResult AiCostOptimization()
    {
        ViewData["Title"] = "AI Cost Optimization";
        ViewData["Nav"] = "aicost";
        return View();
    }
}
