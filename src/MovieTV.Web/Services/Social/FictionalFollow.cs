using MovieTV.Web.Data;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// The one exception to "sample members cannot be followed", by the site owner's decision: the labelled fictional characters of
/// <see cref="FictionalCharacterData"/> and the six labelled Sample members of the Matches demo (<see cref="SampleMatchDemoData"/>). Following is all it allows. They stay sample members everywhere else: they cannot be messaged,
/// never raise a real member's "following" count, and stay out of community averages and real matching.
/// </summary>
public static class FictionalFollow
{
    /// <summary>Their user names in Identity's normalised (upper-invariant) form, for use in database queries.</summary>
    public static readonly string[] NormalizedNames = FictionalCharacterData.Members.Select(m => m.UserName).Concat(SampleMatchDemoData.Members.Select(m => m.UserName)).Select(n => n.ToUpperInvariant()).ToArray();

    public static bool Allows(bool isSample, string? userName) =>
        isSample && NormalizedNames.Contains((userName ?? string.Empty).Trim().ToUpperInvariant(), StringComparer.Ordinal);
}
