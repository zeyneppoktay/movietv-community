using Microsoft.AspNetCore.Mvc;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Controllers;

/// <summary>
/// The AI Discovery pages (public: visitors can read them, and are asked to log in when they try a feature). Results are loaded by
/// the page scripts from /api/ai/* (fetch + JSON), where login is enforced on the server.
/// </summary>
public class AIDiscoveryController : Controller
{
    private readonly ICatalogService _catalog;
    private readonly IAIService _ai;

    private readonly AiRouter _router;

    public AIDiscoveryController(ICatalogService catalog, IAIService ai, AiRouter router)
    {
        _catalog = catalog; _ai = ai; _router = router;
    }

    /// <summary>Mood &amp; Content Discovery (the default tab).</summary>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewData["Title"] = "AI Discovery";
        ViewData["Nav"] = "ai";
        var cloud = !_ai.Provider.IsMock && await _router.MoodTextMayReachCloudAsync(ct);
        return View(new AiPageViewModel(_catalog.IsSampleMode, _ai.Provider.Label, _ai.Provider.IsMock, cloud));
    }

    /// <summary>Movie &amp; TV Comparison. The page is public; comparing needs login, which the API enforces.</summary>
    [HttpGet]
    public IActionResult Compare()
    {
        ViewData["Title"] = "Compare · AI Discovery";
        ViewData["Nav"] = "ai";
        return View(new AiPageViewModel(_catalog.IsSampleMode, _ai.Provider.Label, _ai.Provider.IsMock));
    }

    /// <summary>Personalized Recommendations ("For you"). The page is public; the data loads from POST /api/ai/personalized, which needs login.</summary>
    [HttpGet]
    public IActionResult ForYou()
    {
        ViewData["Title"] = "For you · AI Discovery";
        ViewData["Nav"] = "ai";
        return View(new AiPageViewModel(_catalog.IsSampleMode, _ai.Provider.Label, _ai.Provider.IsMock));
    }

    /// <summary>AI Chat. The page is public; sending a message needs login, which POST /api/ai/chat enforces. The conversation stays in the browser tab.</summary>
    [HttpGet]
    public IActionResult Chat()
    {
        ViewData["Title"] = "Chat · AI Discovery";
        ViewData["Nav"] = "ai";
        return View(new AiPageViewModel(_catalog.IsSampleMode, _ai.Provider.Label, _ai.Provider.IsMock));
    }
}
