using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Routing;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// AI Discovery endpoints (JSON). Every operation needs a signed-in user (the page itself is public) and has its own, stricter
/// rate limit. The user id always comes from the authentication cookie, never from the request. Errors are translated to clean
/// messages: provider output, exception text and stack traces are never sent to the browser.
/// </summary>
[ApiController]
[Authorize]
[Route("api/ai")]
[EnableRateLimiting("ai")]
public class AiApiController : ControllerBase
{
    private readonly IAiDiscoveryService _discovery;
    private readonly IAiComparisonService _comparison;
    private readonly IGenrePreferences _preferences;
    private readonly ILogger<AiApiController> _log;

    public AiApiController(IAiDiscoveryService discovery, IAiComparisonService comparison, IGenrePreferences preferences, ILogger<AiApiController> log)
    {
        _discovery = discovery; _comparison = comparison; _preferences = preferences; _log = log;
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>Mood &amp; Content Discovery: real TMDB titles that fit a described mood, with match scores and explanations.</summary>
    [HttpPost("mood")]
    [ProducesResponseType(typeof(MoodResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Mood([FromBody] MoodApiRequest? body, CancellationToken ct)
    {
        if (body is null) return BadRequest(new ApiError("Describe what you want to watch."));

        MediaType? type = null;
        if (!string.IsNullOrWhiteSpace(body.Type))
        {
            if (!MediaTypeExtensions.TryParseSlug(body.Type, out var parsed)) return BadRequest(new ApiError("Type must be movie or tv."));
            type = parsed;
        }

        return await Run(async () => Ok(await _discovery.DiscoverMoodAsync(UserId, body.Prompt, type, body.HideSeen ?? true, ct)));
    }

    /// <summary>
    /// AI Member Recommendations for a mood: members whose public activity fits the interpreted genres at 80% or more. The viewer comes
    /// from the cookie. Calculated on this server; no member data is sent to any AI provider.
    /// </summary>
    [HttpPost("mood/members")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> MoodMembers([FromBody] MoodMembersApiRequest? body, [FromServices] MovieTV.Web.Services.Matching.IMoodMemberRecommender members, CancellationToken ct)
    {
        if (body is null || body.Genres is { Count: > 20 } || body.AvoidGenres is { Count: > 20 }) return BadRequest(new ApiError("Send the genres of the mood."));
        return await Run(async () => Ok(await members.RecommendAsync(UserId, body.Genres, body.AvoidGenres, ct)));
    }

    /// <summary>
    /// Personalized Recommendations for the signed-in member. The member is identified only by the authentication cookie: the request
    /// carries no user id, so nobody can ask for another member's recommendations or taste data.
    /// </summary>
    [HttpPost("personalized")]
    [ProducesResponseType(typeof(PersonalizedResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Personalized([FromBody] PersonalizedApiRequest? body, CancellationToken ct)
    {
        MediaType? type = null;
        if (!string.IsNullOrWhiteSpace(body?.Type))
        {
            if (!MediaTypeExtensions.TryParseSlug(body.Type, out var parsed)) return BadRequest(new ApiError("Type must be movie or tv."));
            type = parsed;
        }

        return await Run(async () => Ok(await _discovery.RecommendAsync(UserId, type, ct)));
    }

    /// <summary>
    /// Movie &amp; TV Comparison: 2 or 3 films, or 2 or 3 TV series, compared on facts the server builds from TMDB and this site's
    /// database, with an AI explanation that can only restate those facts. Needs a signed-in member like every AI operation.
    /// </summary>
    [HttpPost("compare")]
    [ProducesResponseType(typeof(ComparisonResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Compare([FromBody] CompareApiRequest? body, CancellationToken ct)
    {
        if (body?.Titles is null) return BadRequest(new ApiError($"Choose {AiLimits.MinCompareTitles} or {AiLimits.MaxCompareTitles} titles to compare."));
        if (body.Titles.Count > AiLimits.MaxCompareTitles) return BadRequest(new ApiError($"Compare from {AiLimits.MinCompareTitles} to {AiLimits.MaxCompareTitles} titles."));

        var refs = new List<CandidateRef>();
        foreach (var t in body.Titles)
        {
            if (t is null || t.Id <= 0 || !MediaTypeExtensions.TryParseSlug(t.Type, out var type))
                return BadRequest(new ApiError("Every title needs a TMDB id and a type of movie or tv."));
            refs.Add(new CandidateRef(t.Id, type));
        }
        return await Run(async () => Ok(await _comparison.CompareAsync(refs, body.Question, ct)));
    }

    /// <summary>
    /// AI Chat: one conversation turn. The earlier turns come from the browser (sessionStorage); the server stores nothing and writes
    /// nothing to the database. Suggested titles are real catalog records only.
    /// </summary>
    [HttpPost("chat")]
    [ProducesResponseType(typeof(ChatResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Chat([FromBody] ChatApiRequest? body, CancellationToken ct)
    {
        if (body is null) return BadRequest(new ApiError("Your message is required."));

        var history = new List<ChatMessage>();
        foreach (var m in body.History ?? new List<ChatApiMessage>())
        {
            var role = m?.Role?.Trim().ToLowerInvariant();
            if (m is null || (role != "user" && role != "assistant")) return BadRequest(new ApiError("Every earlier message needs a sender of user or assistant."));
            history.Add(new ChatMessage(role == "user" ? ChatRole.User : ChatRole.Assistant, m.Text ?? string.Empty));
        }
        return await Run(async () => Ok(await _discovery.ChatAsync(body.Message, history, ct)));
    }

    /// <summary>The signed-in member's favourite and avoided genres.</summary>
    [HttpGet("preferences")]
    [ProducesResponseType(typeof(GenrePreferencesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPreferences(CancellationToken ct) => Ok(await _preferences.GetAsync(UserId, ct));

    /// <summary>Replaces the member's favourite and avoided genres. Only the member's own record is ever touched.</summary>
    [HttpPut("preferences")]
    [ProducesResponseType(typeof(GenrePreferencesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SavePreferences([FromBody] GenrePreferencesRequest? body, CancellationToken ct)
    {
        if (body is null) return BadRequest(new ApiError("Choose your favourite and avoided genres."));
        return await Run(async () => Ok(await _preferences.SaveAsync(UserId, body.Favorite, body.Avoid, ct)));
    }

    // ------------------------------------------------------------------ helpers
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        // The page may send an id for this request so it can ask who is working on it during a long wait.
        using var progress = Guid.TryParse(Request.Headers[AiProgressController.RequestHeader], out var requestId)
            ? HttpContext.RequestServices.GetRequiredService<AiProgress>().Begin(UserId, requestId) : null;
        try
        {
            return await action();
        }
        catch (AiRequestException ex)
        {
            return BadRequest(new ApiError(ex.Message));      // written for the user: safe to show
        }
        catch (TmdbUnavailableException ex)
        {
            _log.LogWarning(ex, "AI request failed: the catalog is unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ApiError("Movie and TV data is temporarily unavailable, so we could not find titles. Please try again in a moment."));
        }
        catch (AiProviderUnavailableException ex)
        {
            _log.LogWarning(ex, "AI request failed: the AI provider is unavailable.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiError("The AI service is temporarily unavailable. Please try again in a moment."));
        }
        catch (AiInvalidResponseException ex)
        {
            _log.LogError(ex, "The AI provider returned an unusable response.");
            return StatusCode(StatusCodes.Status502BadGateway, new ApiError("The AI service returned an answer we could not use. Please try again."));
        }
    }
}
