using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Tells a signed-in member which source is working on their own AI request right now ("groq", "ollama", "demo" or "unknown"). It calls
/// no provider. It is a separate controller so that these reads do not use up the stricter limit of the AI endpoints.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai/progress")]
[EnableRateLimiting("api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AiProgressController : ControllerBase
{
    public const string RequestHeader = "X-AI-Request";

    [HttpGet("{requestId:guid}")]
    public IActionResult Get(Guid requestId, [FromServices] AiProgress progress) =>
        Ok(new { source = progress.SourceOf(User.FindFirstValue(ClaimTypes.NameIdentifier)!, requestId) });
}
