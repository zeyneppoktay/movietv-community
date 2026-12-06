using System.Linq.Expressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// THE one definition of who may START a conversation, built on <see cref="Visibility"/> (it does not re-write the visibility rule):
/// <list type="bullet">
/// <item>The initiator must be a real (non-sample) member whose profile is public to everyone, that is, visible to an anonymous viewer.</item>
/// <item>The target must be a real member other than the initiator whom the initiator may see (public). Sample members can never take part.</item>
/// </list>
/// It applies only to NEW conversations. A conversation that already exists stays usable by its participants whatever either profile
/// setting becomes. Every messaging read/write path must call this class instead of testing the profile flags itself; a test fails if
/// the flags are mentioned in any other messaging file.
/// </summary>
public static class MessagingEligibility
{
    /// <summary>May this member start conversations?</summary>
    public static bool CanInitiate(bool isSample, bool isProfilePublic, string memberId) =>
        !isSample && !string.IsNullOrEmpty(memberId) && Visibility.IsVisible(isSample, isProfilePublic, memberId, null);

    /// <summary>May the initiator start a conversation with this target?</summary>
    public static bool CanBeTarget(bool isSample, bool isProfilePublic, string targetId, string? initiatorId) =>
        !isSample && !string.IsNullOrEmpty(initiatorId) && targetId != initiatorId
        && Visibility.IsVisible(isSample, isProfilePublic, targetId, initiatorId);

    /// <summary>
    /// Query filter for eligible targets. Combine it with <c>Visibility.Members(initiatorId)</c>:
    /// <c>users.Where(Visibility.Members(me)).Where(MessagingEligibility.NotSampleNotSelf(me))</c>. Together they equal <see cref="CanBeTarget"/>.
    /// </summary>
    public static Expression<Func<ApplicationUser, bool>> NotSampleNotSelf(string initiatorId) =>
        u => !u.IsSample && u.Id != initiatorId;
}
