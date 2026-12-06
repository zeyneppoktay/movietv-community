using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Social;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// The signed-in member's own profile settings (JSON). The user id always comes from the authentication cookie; nothing in the
/// request body can select another member. Antiforgery is enforced globally (header RequestVerificationToken).
/// </summary>
[ApiController]
[Authorize]
[Route("api/profile/settings")]
[EnableRateLimiting("api")]
public class ProfileSettingsApiController : ControllerBase
{
    private readonly IPublicProfileService _profiles;
    private readonly UserManager<ApplicationUser> _users;
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly ILogger<ProfileSettingsApiController> _log;

    public ProfileSettingsApiController(IPublicProfileService profiles, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, ILogger<ProfileSettingsApiController> log)
    {
        _profiles = profiles; _users = users; _signIn = signIn; _log = log;
    }

    private string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]   // the member's own bio and privacy flags: never cached
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (UserId is null) return Unauthorized();
        var settings = await _profiles.GetSettingsAsync(UserId, ct);
        return settings is null ? NotFound(new { error = "Account not found." }) : Ok(settings);
    }

    [HttpPut]
    public async Task<IActionResult> Put([FromBody] UpdateProfileSettingsRequest? request, CancellationToken ct)
    {
        if (UserId is null) return Unauthorized();
        if (request is null) return BadRequest(new { error = "Send the settings as JSON.", errors = new Dictionary<string, string>() });

        var result = await _profiles.UpdateSettingsAsync(UserId, request, ct);
        if (!result.Success)
        {
            if (result.Errors.ContainsKey("_")) return NotFound(new { error = "Account not found." });
            return BadRequest(new { error = "Please fix the highlighted fields.", errors = result.Errors });
        }

        // The display name lives in the auth cookie (display_name claim): refresh it so the header shows the new name at once.
        try
        {
            var user = await _users.FindByIdAsync(UserId);
            if (user is not null) await _signIn.RefreshSignInAsync(user);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not refresh the sign-in cookie after a settings update"); }

        return Ok(result.Settings);
    }
}
