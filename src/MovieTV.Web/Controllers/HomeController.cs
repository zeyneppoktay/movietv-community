using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models;

namespace MovieTV.Web.Controllers;

public class HomeController : Controller
{
    public IActionResult Index()
    {
        ViewData["Nav"] = "home";
        return View();
    }

    [Route("Home/Status")]
    public IActionResult Status(int code)
    {
        ViewData["Title"] = code == 404 ? "Page not found" : "Something went wrong";
        ViewData["Code"] = code;
        Response.StatusCode = code is >= 400 and < 600 ? code : 500;
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        ViewData["Title"] = "Error";
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
