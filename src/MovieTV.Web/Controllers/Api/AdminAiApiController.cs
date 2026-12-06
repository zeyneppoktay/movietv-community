using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MovieTV.Web.Data;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.AI.Cost;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Controllers.Api;

/// <summary>
/// Admin-only endpoints of the AI Cost Optimization dashboard. The Admin role is enforced on the server for every call (hiding the
/// navigation link is not the control). Nothing returned contains a prompt, a response, a user id or an API key: a key is only ever
/// reported as "configured" or not. Every change is validated and recorded as an audit event with the acting administrator's id.
/// </summary>
[ApiController]
[Authorize(Roles = Roles.Admin)]
[Route("api/admin/ai")]
[EnableRateLimiting("api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminAiApiController : ControllerBase
{
    private readonly AiGovernanceService _governance;
    private readonly AiProviderSettingsStore _settings;
    private readonly PublicCatalogCache _cache;
    private readonly AiUsageLogger _log;
    private readonly AiRouter _router;

    public AdminAiApiController(AiGovernanceService governance, AiProviderSettingsStore settings, PublicCatalogCache cache, AiUsageLogger log, AiRouter router)
    {
        _governance = governance; _settings = settings; _cache = cache; _log = log; _router = router;
    }

    private string? ActorId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [HttpGet("providers")]
    public async Task<IActionResult> Providers(CancellationToken ct) => Ok(await _governance.ProvidersAsync(ct));

    [HttpGet("usage")]
    public async Task<IActionResult> Usage([FromQuery] int days = 7, CancellationToken ct = default)
    {
        if (days is < 1 or > 365) return BadRequest(new ApiError("Days must be 1 to 365."));
        return Ok(await _governance.UsageAsync(days, ct));
    }

    [HttpGet("events")]
    public async Task<IActionResult> Events([FromQuery] int take = 50, CancellationToken ct = default)
    {
        if (take is < 1 or > 200) return BadRequest(new ApiError("Take must be 1 to 200."));
        return Ok(await _governance.EventsAsync(take, ct));
    }

    [HttpGet("prices")]
    public IActionResult Prices() => Ok(_governance.Prices());

    [HttpGet("settings")]
    public IActionResult Settings() => Ok(_governance.Settings());

    public sealed record UpdateProviderRequest(bool? Enabled, int? Priority, List<string>? Models);

    /// <summary>Enable or disable a provider, change its priority or its model ids. Privacy eligibility cannot be changed here.</summary>
    [HttpPost("providers/{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateProviderRequest? body, CancellationToken ct)
    {
        if (body is null || (body.Enabled is null && body.Priority is null && body.Models is null)) return BadRequest(new ApiError("Nothing to change."));
        var error = await _settings.SetAsync(id, body.Enabled, body.Priority, body.Models, ActorId, ct);
        return error is null ? Ok(new { ok = true }) : BadRequest(new ApiError(error));
    }

    /// <summary>Sends one small fixed prompt (no member data) to a connected, enabled provider and reports the outcome (audited).</summary>
    [HttpPost("providers/{id}/test")]
    public async Task<IActionResult> Test(string id, CancellationToken ct)
    {
        if (id.Length > 40) return BadRequest(new ApiError("Unknown provider."));
        var result = await _router.ProbeAsync(id, ct);
        _log.LogEvent("admin_test", id, result.Model, result.Outcome, ActorId);
        return Ok(result);
    }

    /// <summary>The provider rotation now: order, which one is next, why others are skipped, and who answered last.</summary>
    [HttpGet("routing")]
    public async Task<IActionResult> Routing(CancellationToken ct) => Ok(new[]
    {
        await _router.PlanAsync(AiDataClass.PublicCatalog, ct),
        await _router.PlanAsync(AiDataClass.MemberDerived, ct),
        await _router.PlanAsync(AiDataClass.MoodText, ct),
    });

    public sealed record OrderRequest(List<string>? Ids);

    /// <summary>Reorders providers: the listed ids get priorities 10, 20, 30 and so on (audited).</summary>
    [HttpPost("order")]
    public async Task<IActionResult> Order([FromBody] OrderRequest? body, CancellationToken ct)
    {
        var ids = body?.Ids;
        if (ids is null || ids.Count is < 1 or > 40 || ids.Distinct().Count() != ids.Count) return BadRequest(new ApiError("Send each provider id once."));
        var known = (await _settings.GetAsync(ct));
        if (ids.FirstOrDefault(i => i is null || !known.ContainsKey(i)) is { } unknown) return BadRequest(new ApiError($"Unknown provider '{unknown}'."));
        for (var i = 0; i < ids.Count; i++)
            if (await _settings.SetAsync(ids[i], null, (i + 1) * 10, null, ActorId, ct) is { } error) return BadRequest(new ApiError(error));
        return Ok(new { ok = true });
    }

    /// <summary>Clears this site's quota record for one provider (audited).</summary>
    [HttpPost("providers/{id}/reset-quota")]
    public IActionResult ResetQuota(string id) =>
        _router.ResetQuota(id, ActorId) is { } error ? BadRequest(new ApiError(error)) : Ok(new { ok = true });

    /// <summary>Empties the public-catalog cache (audited).</summary>
    [HttpPost("cache/clear")]
    public IActionResult ClearCache()
    {
        _cache.Clear();
        _log.LogEvent("admin_change", null, null, "public-catalog cache cleared", ActorId);
        return Ok(new { ok = true });
    }
}
