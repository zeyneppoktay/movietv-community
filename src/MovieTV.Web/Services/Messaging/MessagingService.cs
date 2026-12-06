using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;

namespace MovieTV.Web.Services.Messaging;

/// <summary>
/// Direct messaging between two members. The acting member's id is always passed in by the caller (it comes from the authentication cookie).
/// Every conversation or message load goes through <see cref="ConversationPair.Participant"/>, so a non-participant (an administrator
/// included) sees exactly what an unknown id looks like. Send limits are counted from the database because the HTTP rate limiter runs
/// before sign-in and only knows the client address.
/// </summary>
public sealed class MessagingService : IMessagingService
{
    private readonly AppDbContext _db;

    public MessagingService(AppDbContext db) => _db = db;

    // ------------------------------------------------------------------ inbox

    public async Task<ConversationPage> ListConversationsAsync(string userId, int page, int pageSize, CancellationToken ct = default)
    {
        pageSize = pageSize <= 0 ? MessagingLimits.DefaultPageSize : MessagingQueries.Clamp(pageSize, 1, MessagingLimits.MaxPageSize);
        page = Math.Max(page, 1);

        var mine = _db.Conversations.Where(ConversationPair.Participant(userId));
        var total = await mine.CountAsync(ct);
        var convs = await mine.OrderByDescending(c => c.LastMessageUtc).ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new ConversationPage(await BuildSummariesAsync(userId, convs, ct), page, pageSize, total);
    }

    internal async Task<IReadOnlyList<ConversationSummary>> BuildSummariesAsync(string userId, List<Conversation> convs, CancellationToken ct)
    {
        if (convs.Count == 0) return Array.Empty<ConversationSummary>();
        var otherIds = convs.Select(c => ConversationPair.OtherId(c, userId)!).Distinct().ToList();
        var others = await _db.Users.Where(u => otherIds.Contains(u.Id)).Select(u => new { u.Id, u.UserName, u.DisplayName }).ToDictionaryAsync(u => u.Id, ct);
        var available = await MessagingQueries.VisibleIdsAsync(_db, userId, otherIds, ct);

        var lastIds = convs.Where(c => c.LastMessageId is not null).Select(c => c.LastMessageId!.Value).ToList();
        var lasts = await _db.Messages.Where(m => lastIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);

        var convIds = convs.Select(c => c.Id).ToList();
        // Unread = the other member's undeleted messages after this member's "last read" marker, in conversations this member is part of.
        // Written as a plain join from the message to its conversation: a correlated SelectMany needs SQL APPLY, which SQLite cannot translate.
        var unreadRows = await _db.Messages
            .Where(m => convIds.Contains(m.ConversationId) && m.SenderId != userId && m.DeletedUtc == null
                && (m.Conversation.UserLowId == userId || m.Conversation.UserHighId == userId)
                && ((m.Conversation.UserLowId == userId ? m.Conversation.LowLastReadMessageId : m.Conversation.HighLastReadMessageId) == null
                    || m.Id > (m.Conversation.UserLowId == userId ? m.Conversation.LowLastReadMessageId : m.Conversation.HighLastReadMessageId)))
            .GroupBy(m => m.ConversationId).Select(g => new { Id = g.Key, N = g.Count() }).ToListAsync(ct);
        var unread = unreadRows.ToDictionary(r => r.Id, r => r.N);

        var list = new List<ConversationSummary>(convs.Count);
        foreach (var c in convs)
        {
            var otherId = ConversationPair.OtherId(c, userId)!;
            others.TryGetValue(otherId, out var o);
            var preview = c.LastMessageId is int lid && lasts.TryGetValue(lid, out var m)
                ? MessagingQueries.Preview(m.Body, m.DeletedUtc is not null, m.SenderId == userId)
                : string.Empty;
            list.Add(new ConversationSummary(
                c.Id,
                new ParticipantInfo(o?.UserName ?? string.Empty, o?.DisplayName ?? string.Empty, available.Contains(otherId)),
                preview, MessagingQueries.Utc(c.LastMessageUtc), unread.GetValueOrDefault(c.Id)));
        }
        return list;
    }

    // ------------------------------------------------------------------ start / send

    public async Task<MessagingResult> StartConversationAsync(string userId, StartConversationRequest request, CancellationToken ct = default)
    {
        var name = (request.UserName ?? string.Empty).Trim();
        var targetId = await MessagingQueries.FindAnyUserIdAsync(_db, name, ct);
        var existing = targetId is not null && targetId != userId ? await MessagingQueries.FindPairAsync(_db, userId, targetId, ct) : null;

        // A pair that already talks needs no eligibility check: both members already know each other. Everything else follows the documented order.
        if (existing is null)
        {
            if (!await MessagingQueries.CanInitiateAsync(_db, userId, ct)) return MessagingResult.Of(MessagingOutcome.NotEligible);
            if (targetId == userId) return MessagingResult.Of(MessagingOutcome.SelfTarget);
        }

        var errors = new Dictionary<string, string>();
        if (name.Length == 0) errors["userName"] = "Choose who to message.";
        var body = MessagingQueries.CheckBody(request.Body, out var bodyError);
        if (bodyError is not null) errors["body"] = bodyError;
        MessagingQueries.CheckToken(request.ClientToken, out var token, out var tokenError);
        if (tokenError is not null) errors["clientToken"] = tokenError;
        if (errors.Count > 0) return MessagingResult.Invalid(errors);

        if (existing is not null)
        {
            if (await MessagingQueries.IsBlockedEitherWayAsync(_db, userId, targetId!, ct)) return MessagingResult.Of(MessagingOutcome.NotFound);
            return await SendInConversationAsync(existing, userId, body!, token, includeSummary: true, ct);
        }

        var eligible = await MessagingQueries.FindEligibleTargetIdAsync(_db, userId, name, ct);
        if (eligible is null || await MessagingQueries.IsBlockedEitherWayAsync(_db, userId, eligible, ct)) return MessagingResult.Of(MessagingOutcome.NotFound);

        if (token is not null && await _db.Messages.AnyAsync(m => m.SenderId == userId && m.ClientToken == token, ct))
            return TokenReused();

        var wait = await ThrottleAsync(userId, newConversation: true, ct);
        if (wait > 0) return new MessagingResult(MessagingOutcome.Throttled, RetryAfterSeconds: wait);

        var (low, high) = ConversationPair.Canonical(userId, eligible);
        var now = DateTime.UtcNow;
        var conv = new Conversation { UserLowId = low, UserHighId = high, StartedById = userId, CreatedUtc = now, LastMessageUtc = now };
        var msg = new Message { SenderId = userId, Body = body!, CreatedUtc = now, ClientToken = token };
        conv.Messages.Add(msg);
        try
        {
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            _db.Conversations.Add(conv);
            await _db.SaveChangesAsync(ct);
            conv.LastMessageId = msg.Id;
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Lost a race: the same pair (or the same client token) was created a moment ago by a parallel request. Continue in what exists.
            _db.ChangeTracker.Clear();
            var again = await MessagingQueries.FindPairAsync(_db, userId, eligible, ct);
            if (again is null) throw;
            return await SendInConversationAsync(again, userId, body!, token, includeSummary: true, ct);
        }

        var summary = (await BuildSummariesAsync(userId, new List<Conversation> { conv }, ct))[0];
        return new MessagingResult(MessagingOutcome.Created, summary, MessagingQueries.ToDto(msg, userId));
    }

    public async Task<MessagingResult> SendMessageAsync(string userId, int conversationId, SendMessageRequest request, CancellationToken ct = default)
    {
        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return MessagingResult.Of(MessagingOutcome.NotFound);

        var errors = new Dictionary<string, string>();
        var body = MessagingQueries.CheckBody(request.Body, out var bodyError);
        if (bodyError is not null) errors["body"] = bodyError;
        MessagingQueries.CheckToken(request.ClientToken, out var token, out var tokenError);
        if (tokenError is not null) errors["clientToken"] = tokenError;
        if (errors.Count > 0) return MessagingResult.Invalid(errors);

        if (await MessagingQueries.IsBlockedEitherWayAsync(_db, conv.UserLowId, conv.UserHighId, ct)) return MessagingResult.Of(MessagingOutcome.Unavailable);
        return await SendInConversationAsync(conv, userId, body!, token, includeSummary: false, ct);
    }

    private async Task<MessagingResult> SendInConversationAsync(Conversation conv, string userId, string body, string? token, bool includeSummary, CancellationToken ct)
    {
        async Task<MessagingResult> Done(MessagingOutcome outcome, Message m)
        {
            ConversationSummary? summary = null;
            if (includeSummary) summary = (await BuildSummariesAsync(userId, new List<Conversation> { conv }, ct))[0];
            return new MessagingResult(outcome, summary, MessagingQueries.ToDto(m, userId));
        }

        if (token is not null)
        {
            var original = await _db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.SenderId == userId && m.ClientToken == token, ct);
            if (original is not null) return original.ConversationId == conv.Id ? await Done(MessagingOutcome.Ok, original) : TokenReused();
        }

        var wait = await ThrottleAsync(userId, newConversation: false, ct);
        if (wait > 0) return new MessagingResult(MessagingOutcome.Throttled, RetryAfterSeconds: wait);

        var now = DateTime.UtcNow;
        var msg = new Message { ConversationId = conv.Id, SenderId = userId, Body = body, CreatedUtc = now, ClientToken = token };
        try
        {
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            _db.Messages.Add(msg);
            await _db.SaveChangesAsync(ct);
            conv.LastMessageId = msg.Id;
            conv.LastMessageUtc = now;
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException) when (token is not null)
        {
            // Two requests with the same client token raced: the unique index let only one in. Answer with the stored one.
            _db.ChangeTracker.Clear();
            var stored = await _db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.SenderId == userId && m.ClientToken == token, ct);
            if (stored is null) throw;
            return stored.ConversationId == conv.Id ? await Done(MessagingOutcome.Ok, stored) : TokenReused();
        }
        return await Done(MessagingOutcome.Created, msg);
    }

    private static MessagingResult TokenReused() =>
        MessagingResult.Invalid(new Dictionary<string, string> { ["clientToken"] = "That client token was already used for another message." });

    /// <summary>
    /// Seconds to wait when a limit is reached, otherwise 0: at most 30 messages per member per minute and, when starting, at most
    /// 10 new conversations per member per day. Unsent messages still count (unsending does not buy more sends).
    /// </summary>
    private async Task<int> ThrottleAsync(string userId, bool newConversation, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (newConversation)
        {
            var since = now.AddDays(-1);
            var started = await _db.Conversations.Where(c => c.StartedById == userId && c.CreatedUtc >= since)
                .OrderBy(c => c.CreatedUtc).Select(c => c.CreatedUtc).Take(MessagingLimits.NewConversationsPerDay).ToListAsync(ct);
            if (started.Count >= MessagingLimits.NewConversationsPerDay) return Seconds(started[0].AddDays(1) - now);
        }
        var minute = now.AddSeconds(-60);
        var recent = await _db.Messages.Where(m => m.SenderId == userId && m.CreatedUtc >= minute)
            .OrderBy(m => m.CreatedUtc).Select(m => m.CreatedUtc).Take(MessagingLimits.MessagesPerMinute).ToListAsync(ct);
        return recent.Count >= MessagingLimits.MessagesPerMinute ? Seconds(recent[0].AddSeconds(60) - now) : 0;
    }

    private static int Seconds(TimeSpan span) => Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));

    // ------------------------------------------------------------------ read

    public async Task<MessagePage?> GetMessagesAsync(string userId, int conversationId, int? before, int limit, CancellationToken ct = default)
    {
        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return null;

        limit = limit <= 0 ? MessagingLimits.DefaultMessagePageSize : MessagingQueries.Clamp(limit, 1, MessagingLimits.MaxMessagePageSize);
        var q = _db.Messages.AsNoTracking().Where(m => m.ConversationId == conv.Id);
        if (before is int b) q = q.Where(m => m.Id < b);
        var rows = await q.OrderByDescending(m => m.Id).Take(limit + 1).ToListAsync(ct);
        var more = rows.Count > limit;
        rows = rows.Take(limit).Reverse().ToList();
        return new MessagePage(rows.Select(m => MessagingQueries.ToDto(m, userId)).ToList(), more && rows.Count > 0 ? rows[0].Id : null);
    }

    public async Task<MessagingOutcome> MarkReadAsync(string userId, int conversationId, int upToMessageId, CancellationToken ct = default)
    {
        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return MessagingOutcome.NotFound;
        if (upToMessageId <= 0) return MessagingOutcome.Ok;

        // Clamp to the newest message that really exists here, so a huge id cannot make future messages look read.
        var newest = await _db.Messages.Where(m => m.ConversationId == conv.Id).MaxAsync(m => (int?)m.Id, ct);
        if (newest is null) return MessagingOutcome.Ok;
        var target = Math.Min(upToMessageId, newest.Value);

        if (ConversationPair.IsLow(conv, userId)) { if ((conv.LowLastReadMessageId ?? 0) < target) conv.LowLastReadMessageId = target; }
        else if ((conv.HighLastReadMessageId ?? 0) < target) conv.HighLastReadMessageId = target;
        await _db.SaveChangesAsync(ct);
        return MessagingOutcome.Ok;
    }

    public async Task<MessagingOutcome> DeleteMessageAsync(string userId, int conversationId, int messageId, CancellationToken ct = default)
    {
        var conv = await MessagingQueries.FindParticipantConversationAsync(_db, userId, conversationId, ct);
        if (conv is null) return MessagingOutcome.NotFound;
        var msg = await _db.Messages.FirstOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conv.Id, ct);
        if (msg is null) return MessagingOutcome.NotFound;
        if (msg.SenderId != userId) return MessagingOutcome.NotSender;
        if (msg.DeletedUtc is not null) return MessagingOutcome.Ok;

        msg.Body = string.Empty;
        msg.DeletedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return MessagingOutcome.Ok;
    }

    public Task<int> GetUnreadCountAsync(string userId, CancellationToken ct = default) =>
        _db.Messages
            .Where(m => m.SenderId != userId && m.DeletedUtc == null
                && (m.Conversation.UserLowId == userId || m.Conversation.UserHighId == userId)
                && ((m.Conversation.UserLowId == userId ? m.Conversation.LowLastReadMessageId : m.Conversation.HighLastReadMessageId) == null
                    || m.Id > (m.Conversation.UserLowId == userId ? m.Conversation.LowLastReadMessageId : m.Conversation.HighLastReadMessageId)))
            .CountAsync(ct);
}
