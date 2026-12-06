using System.Linq.Expressions;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// The canonical ordering of a conversation's two participants and THE participant test. A conversation stores its members as
/// <c>(UserLowId, UserHighId)</c> with <c>UserLowId</c> ordinally smaller (the database checks it and the unique index makes the pair
/// unique). Every read or write of a conversation or its messages must include <see cref="Participant"/> in the same query, so a
/// non-participant (an administrator included) can never load it.
/// </summary>
public static class ConversationPair
{
    /// <summary>The two ids in storage order. Ordinal comparison matches SQLite's default (BINARY) text comparison used by the check constraint.</summary>
    public static (string Low, string High) Canonical(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) throw new ArgumentException("Both member ids are required.");
        var order = string.CompareOrdinal(a, b);
        if (order == 0) throw new ArgumentException("A conversation needs two different members.");
        return order < 0 ? (a, b) : (b, a);
    }

    /// <summary>Query filter: conversations the member takes part in.</summary>
    public static Expression<Func<Conversation, bool>> Participant(string userId) =>
        c => c.UserLowId == userId || c.UserHighId == userId;

    /// <summary>The other member's id, or null when <paramref name="userId"/> is not a participant.</summary>
    public static string? OtherId(Conversation c, string userId) =>
        c.UserLowId == userId ? c.UserHighId : c.UserHighId == userId ? c.UserLowId : null;

    /// <summary>True when <paramref name="userId"/> is the low-side participant (selects which last-read column belongs to them).</summary>
    public static bool IsLow(Conversation c, string userId) => c.UserLowId == userId;
}
