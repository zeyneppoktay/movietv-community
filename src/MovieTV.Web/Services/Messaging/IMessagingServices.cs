using MovieTV.Web.Models.Messaging;

namespace MovieTV.Web.Services.Messaging;

// Service contracts for Phase B. Owned by the Integration Owner; writers implement them but must not edit this file.
// NOTHING is registered in Program.cs yet: the real implementations are registered by the Integration Owner in Step B3, so there are no
// placeholder ("stub") services in the DI container (the production DI guard test would reject them).

public interface IMessagingService
{
    /// <summary>The member's conversations, newest activity first. Unread counts and ProfileAvailable are computed at read time.</summary>
    Task<ConversationPage> ListConversationsAsync(string userId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// Starts a conversation with a member and sends the first message, or, when the pair already has a conversation, sends it there
    /// (that path needs no eligibility: both participants already know each other). Checks, in order: own profile public (NotEligible),
    /// not self (SelfTarget), body valid (Invalid), target exists / public / not sample / not blocked (NotFound), throttles (Throttled).
    /// </summary>
    Task<MessagingResult> StartConversationAsync(string userId, StartConversationRequest request, CancellationToken ct = default);

    /// <summary>Messages of a conversation the member takes part in, newest page first by "before" cursor. Null = NotFound (also for non-participants and administrators).</summary>
    Task<MessagePage?> GetMessagesAsync(string userId, int conversationId, int? before, int limit, CancellationToken ct = default);

    /// <summary>Sends a message. A repeated ClientToken returns the original message with Ok. Blocked either way = Unavailable.</summary>
    Task<MessagingResult> SendMessageAsync(string userId, int conversationId, SendMessageRequest request, CancellationToken ct = default);

    /// <summary>Marks the conversation read up to and including the message id. Only moves forward; never fails for a repeat.</summary>
    Task<MessagingOutcome> MarkReadAsync(string userId, int conversationId, int upToMessageId, CancellationToken ct = default);

    /// <summary>Unsends the caller's own message for everyone (blanks the body). Repeating it is Ok. Another participant's message = NotSender.</summary>
    Task<MessagingOutcome> DeleteMessageAsync(string userId, int conversationId, int messageId, CancellationToken ct = default);

    /// <summary>Total unread messages across the member's conversations (navigation badge).</summary>
    Task<int> GetUnreadCountAsync(string userId, CancellationToken ct = default);
}

public interface IMessageReportService
{
    /// <summary>Stores a snapshot of ONE received message. Only the recipient of a message that has not been unsent can report it.</summary>
    Task<ReportResult> ReportAsync(string userId, int conversationId, int messageId, ReportMessageRequest request, CancellationToken ct = default);

    /// <summary>Administrators only (the controller enforces the role). Snapshot data only; status is "open", "dismissed", "actioned" or "all".</summary>
    Task<AdminMessageReportPage> ListAsync(string status, int page, int pageSize, CancellationToken ct = default);

    Task<ResolveResult> ResolveAsync(string adminUserName, int reportId, ResolveReportRequest request, CancellationToken ct = default);
}

public interface IMemberBlockService
{
    Task<BlockResult> BlockAsync(string userId, string targetUserName, CancellationToken ct = default);
    Task<BlockResult> UnblockAsync(string userId, string targetUserName, CancellationToken ct = default);
    Task<IReadOnlyList<BlockedMember>> ListAsync(string userId, CancellationToken ct = default);
}
