using System.Linq.Expressions;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// THE one definition of who may see a member's profile and appear in lists and counts shown to a viewer:
/// <c>member.IsSample || member.IsProfilePublic || member.Id == viewer</c>. Sample members are public demo data; a private real member
/// is visible only to themselves; an anonymous viewer matches nobody as "self". Every read path (profile page, follower / following
/// lists and counts, reviews on a profile) must use this class instead of re-writing the rule, and a test fails if a copy appears.
/// </summary>
public static class Visibility
{
    /// <summary>The rule for a member already loaded (for example a projected row).</summary>
    public static bool IsVisible(bool isSample, bool isProfilePublic, string memberId, string? viewerId) =>
        isSample || isProfilePublic || (!string.IsNullOrEmpty(viewerId) && memberId == viewerId);

    /// <summary>The rule as a query filter on members (translated to SQL, so the filtering happens at read time in the database).</summary>
    public static Expression<Func<ApplicationUser, bool>> Members(string? viewerId)
    {
        var viewer = viewerId ?? string.Empty;   // no member has an empty id, so an anonymous viewer is never "self"
        return u => u.IsSample || u.IsProfilePublic || u.Id == viewer;
    }

    /// <summary>
    /// The same rule applied to the member reached through a navigation of some other row, for example
    /// <c>Of&lt;Follow&gt;(f =&gt; f.Follower, viewerId)</c> or <c>Of&lt;Review&gt;(r =&gt; r.User, viewerId)</c>.
    /// </summary>
    public static Expression<Func<T, bool>> Of<T>(Expression<Func<T, ApplicationUser>> member, string? viewerId)
    {
        var rule = Members(viewerId);
        var body = new Swap(rule.Parameters[0], member.Body).Visit(rule.Body)!;
        return Expression.Lambda<Func<T, bool>>(body, member.Parameters);
    }

    private sealed class Swap(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
