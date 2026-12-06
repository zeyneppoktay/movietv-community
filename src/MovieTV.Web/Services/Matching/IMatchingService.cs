using MovieTV.Web.Models.Matching;

namespace MovieTV.Web.Services.Matching;

/// <summary>
/// Taste matching between members, computed at read time from the Ratings table. The caller supplies the viewer id from the
/// authentication cookie. Both members must have opted in (<c>ShowInSimilarity</c>, which requires a public profile).
/// </summary>
public interface IMatchingService
{
    /// <summary>True when the viewer may use matching: a sample (demo) member, or a real member with a public profile who opted in.</summary>
    Task<bool> IsViewerEligibleAsync(string viewerId, CancellationToken ct = default);

    /// <summary>Real matches (paged, best first) plus a separate list of fictional demo matches. Empty when the viewer has not opted in.</summary>
    Task<MatchPage> GetMatchesAsync(string viewerId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>One member compared with the viewer. NotFound for unknown, private, not-opted-in, blocked, self or sample-vs-real targets.</summary>
    Task<MatchLookup> GetMatchWithAsync(string viewerId, string userName, CancellationToken ct = default);
}
