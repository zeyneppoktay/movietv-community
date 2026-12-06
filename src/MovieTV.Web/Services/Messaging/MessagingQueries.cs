using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// Queries and small rules shared by the messaging services. Who may start a conversation is decided by <see cref="MessagingEligibility"/>
/// and <see cref="Visibility"/> only; this class never tests the profile flags itself.
/// </summary>
internal static partial class MessagingQueries
{
    public static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    public static string Normalize(string? userName) => (userName ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>The conversation, only when <paramref name="userId"/> is one of its two participants (anyone else, administrators included, gets null).</summary>
    public static Task<Conversation?> FindParticipantConversationAsync(AppDbContext db, string userId, int conversationId, CancellationToken ct) =>
        db.Conversations.Where(ConversationPair.Participant(userId)).FirstOrDefaultAsync(c => c.Id == conversationId, ct);

    public static Task<bool> IsBlockedEitherWayAsync(AppDbContext db, string a, string b, CancellationToken ct) =>
        db.MemberBlocks.AnyAsync(x => (x.BlockerId == a && x.BlockedId == b) || (x.BlockerId == b && x.BlockedId == a), ct);

    /// <summary>May this member start conversations? (a real member whose profile is visible to everyone)</summary>
    public static Task<bool> CanInitiateAsync(AppDbContext db, string userId, CancellationToken ct) =>
        db.Users.Where(u => u.Id == userId)
            .Where(Visibility.Members(null))                                   // visible to an anonymous viewer = public
            .Where(MessagingEligibility.NotSampleNotSelf(string.Empty))        // no member has an empty id, so this is "not a sample member"
            .AnyAsync(ct);

    /// <summary>The id of the member the initiator may start a conversation with, or null (unknown, private, sample, self).</summary>
    public static Task<string?> FindEligibleTargetIdAsync(AppDbContext db, string initiatorId, string userName, CancellationToken ct)
    {
        var norm = Normalize(userName);
        return db.Users.Where(u => u.NormalizedUserName == norm)
            .Where(Visibility.Members(initiatorId))
            .Where(MessagingEligibility.NotSampleNotSelf(initiatorId))
            .Select(u => u.Id)
            .FirstOrDefaultAsync(ct);
    }

    public static async Task<string?> FindAnyUserIdAsync(AppDbContext db, string userName, CancellationToken ct)
    {
        var norm = Normalize(userName);
        if (norm.Length is 0 or > 256) return null;
        return await db.Users.Where(u => u.NormalizedUserName == norm).Select(u => u.Id).FirstOrDefaultAsync(ct);
    }

    public static Task<Conversation?> FindPairAsync(AppDbContext db, string a, string b, CancellationToken ct)
    {
        var (low, high) = ConversationPair.Canonical(a, b);
        return db.Conversations.FirstOrDefaultAsync(c => c.UserLowId == low && c.UserHighId == high, ct);
    }

    /// <summary>The members among <paramref name="ids"/> whose profile the viewer may link to (the Visibility rule, evaluated now).</summary>
    public static async Task<HashSet<string>> VisibleIdsAsync(AppDbContext db, string viewerId, IReadOnlyCollection<string> ids, CancellationToken ct) =>
        (await db.Users.Where(u => ids.Contains(u.Id)).Where(Visibility.Members(viewerId)).Select(u => u.Id).ToListAsync(ct)).ToHashSet();

    // ------------------------------------------------------------ validation

    [GeneratedRegex(@"^[A-Za-z0-9_\-:.]+$")]
    private static partial Regex TokenPattern();

    /// <summary>Trims and validates a message body. Returns the clean body, or null with an error message.</summary>
    public static string? CheckBody(string? raw, out string? error)
    {
        var body = (raw ?? string.Empty).Trim();
        error = null;
        if (body.Length == 0) error = "Write a message first.";
        else if (body.Length > MessagingLimits.MaxBodyLength) error = $"A message can be at most {MessagingLimits.MaxBodyLength} characters.";
        else error = ProfileTextRules.CheckMessage(body);
        return error is null ? body : null;
    }

    /// <summary>Validates the optional client token. Null token = none. Returns false with an error when it is malformed.</summary>
    public static bool CheckToken(string? raw, out string? token, out string? error)
    {
        token = null; error = null;
        var t = raw?.Trim();
        if (string.IsNullOrEmpty(t)) return true;
        if (t.Length > MessagingLimits.MaxClientTokenLength || !TokenPattern().IsMatch(t))
        {
            error = $"The client token must be at most {MessagingLimits.MaxClientTokenLength} letters, digits, dashes, underscores, dots or colons.";
            return false;
        }
        token = t;
        return true;
    }

    public static MessageDto ToDto(Message m, string viewerId) =>
        new(m.Id, m.ConversationId, m.SenderId == viewerId, m.Body, Utc(m.CreatedUtc), m.DeletedUtc is not null);

    /// <summary>One-line inbox preview of the newest message (the sender's own messages are prefixed with "You: ").</summary>
    public static string Preview(string body, bool deleted, bool fromMe)
    {
        if (deleted) return fromMe ? "You: Message unsent" : "Message unsent";   // the text itself is never shown again, only that it was unsent
        var one = Whitespace().Replace(body, " ").Trim();
        if (one.Length > MessagingLimits.PreviewLength)
        {
            var cut = MessagingLimits.PreviewLength - 1;
            if (char.IsHighSurrogate(one[cut - 1])) cut--;        // never split an emoji
            one = one[..cut].TrimEnd() + "…";
        }
        return fromMe ? "You: " + one : one;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), max);
}
