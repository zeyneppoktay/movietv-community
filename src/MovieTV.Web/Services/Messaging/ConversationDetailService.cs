using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;

namespace MovieTV.Web.Services.Messaging;

/// <summary>What the conversation and "new message" screens need beyond the shared contracts (header, "Seen" marker, send state).</summary>
public interface IConversationDetailService
{
    /// <summary>Header data for a conversation the member takes part in; null (generic not found) for anyone else, administrators included.</summary>
    Task<ConversationDetail?> GetDetailAsync(string userId, int conversationId, CancellationToken ct = default);

    /// <summary>Resolves a user name for the "new message" screen using the same rules as StartConversation.</summary>
    Task<NewConversationTarget> ResolveNewAsync(string userId, string userName, CancellationToken ct = default);
}

public sealed class ConversationDetailService : IConversationDetailService
{
    private readonly AppDbContext _db;

    public ConversationDetailService(AppDbContext db) => _db = db;

    public async Task<ConversationDetail?> GetDetailAsync(string userId, int conversationId, CancellationToken ct = default)
    {
        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return null;
        var otherId = ConversationPair.OtherId(conv, userId)!;

        var other = await _db.Users.AsNoTracking().Where(u => u.Id == otherId).Select(u => new { u.UserName, u.DisplayName }).FirstOrDefaultAsync(ct);
        if (other is null) return null;
        var available = (await MessagingQueries.VisibleIdsAsync(_db, userId, new[] { otherId }, ct)).Contains(otherId);

        var iBlocked = await _db.MemberBlocks.AnyAsync(b => b.BlockerId == userId && b.BlockedId == otherId, ct);
        var theyBlocked = !iBlocked && await _db.MemberBlocks.AnyAsync(b => b.BlockerId == otherId && b.BlockedId == userId, ct);
        var otherRead = ConversationPair.IsLow(conv, userId) ? conv.HighLastReadMessageId : conv.LowLastReadMessageId;

        return new ConversationDetail(conv.Id, new ParticipantInfo(other.UserName ?? string.Empty, other.DisplayName, available), otherRead, !iBlocked && !theyBlocked, iBlocked);
    }

    public async Task<NewConversationTarget> ResolveNewAsync(string userId, string userName, CancellationToken ct = default)
    {
        var targetId = await MessagingQueries.FindAnyUserIdAsync(_db, userName, ct);
        if (targetId is not null && targetId != userId)
        {
            var existing = await MessagingQueries.FindPairAsync(_db, userId, targetId, ct);
            if (existing is not null)
                return await MessagingQueries.IsBlockedEitherWayAsync(_db, userId, targetId, ct)
                    ? new NewConversationTarget(NewConversationStatus.NotFound)
                    : new NewConversationTarget(NewConversationStatus.Existing, ConversationId: existing.Id);
        }

        if (!await MessagingQueries.CanInitiateAsync(_db, userId, ct)) return new NewConversationTarget(NewConversationStatus.NotEligible);
        if (targetId == userId) return new NewConversationTarget(NewConversationStatus.SelfTarget);

        var eligible = await MessagingQueries.FindEligibleTargetIdAsync(_db, userId, userName, ct);
        if (eligible is null || await MessagingQueries.IsBlockedEitherWayAsync(_db, userId, eligible, ct)) return new NewConversationTarget(NewConversationStatus.NotFound);

        var t = await _db.Users.AsNoTracking().Where(u => u.Id == eligible).Select(u => new { u.UserName, u.DisplayName }).SingleAsync(ct);
        return new NewConversationTarget(NewConversationStatus.Ready, t.UserName, t.DisplayName);
    }
}
