namespace MovieTV.Web.Models.Messaging;

// Shared contracts for Phase B (direct messaging, message reports, blocking). Owned by the Integration Owner; writers must not edit this file.
//
// Rules every implementation follows (decided with the product owner):
//  * The acting member's id always comes from the authentication cookie. It never appears in a request type below.
//  * To START a conversation both members need a public profile (MessagingEligibility). Sample members can never take part.
//  * An EXISTING conversation stays readable and usable by its two participants even if either later goes private.
//  * Only the two participants can reach a conversation or its messages. Everyone else, administrators included, gets NotFound,
//    identical to "no such conversation".
//  * Blocking: if either member has blocked the other, StartConversation answers NotFound (nobody learns why), SendMessage in an
//    existing conversation answers Unavailable, and reading the existing history is still allowed.
//  * A report keeps a snapshot of the ONE reported message. Nothing else of the conversation is ever exposed to an administrator.

public static class MessagingLimits
{
    public const int MaxBodyLength = 2000;
    public const int MaxNoteLength = 500;
    public const int MaxClientTokenLength = 64;
    public const int PreviewLength = 80;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int DefaultMessagePageSize = 30;
    public const int MaxMessagePageSize = 50;

    /// <summary>Per-member send limit, enforced from the database because the HTTP rate limiter runs before sign-in and only knows the client address.</summary>
    public const int MessagesPerMinute = 30;
    public const int NewConversationsPerDay = 10;
}

public enum MessagingOutcome
{
    /// <summary>Done (or already done: repeated sends with the same client token, repeated reads and repeated unsends are successes).</summary>
    Ok,
    /// <summary>A new conversation and/or message was created. Surfaced as 201.</summary>
    Created,
    /// <summary>No such conversation / message / member, not a participant, an ineligible or blocked target, or an administrator asking. Always the same generic 404.</summary>
    NotFound,
    /// <summary>The caller's own profile is private, so they may not start conversations. Surfaced as 403.</summary>
    NotEligible,
    /// <summary>Validation failed; see the Errors map (field name to safe message). Surfaced as 400.</summary>
    Invalid,
    /// <summary>The caller tried to message themselves. Surfaced as 400.</summary>
    SelfTarget,
    /// <summary>Send limit reached; see RetryAfterSeconds. Surfaced as 429.</summary>
    Throttled,
    /// <summary>The caller may see the message but is not its sender (unsend). Surfaced as 403.</summary>
    NotSender,
    /// <summary>Sending is not possible in this existing conversation right now (a block either way). Generic message; does not say who blocked whom. Surfaced as 403.</summary>
    Unavailable,
}

/// <summary>The other participant as one member sees them. ProfileAvailable is the Visibility rule evaluated at read time: false means do not link to /u/{username}.</summary>
public sealed record ParticipantInfo(string UserName, string DisplayName, bool ProfileAvailable);

public sealed record ConversationSummary(int Id, ParticipantInfo Other, string LastPreview, DateTime LastMessageUtc, int UnreadCount);

public sealed record ConversationPage(IReadOnlyList<ConversationSummary> Items, int Page, int PageSize, int Total);

/// <summary>One message as shown to a participant. The sender's id is never exposed; FromMe says which side it is. An unsent message has an empty Body and IsDeleted = true.</summary>
public sealed record MessageDto(int Id, int ConversationId, bool FromMe, string Body, DateTime SentUtc, bool IsDeleted);

/// <summary>Messages oldest-first within the page. NextBefore is the id to pass as "before" to load older ones, or null when there are none.</summary>
public sealed record MessagePage(IReadOnlyList<MessageDto> Items, int? NextBefore);

public sealed record StartConversationRequest(string? UserName, string? Body, string? ClientToken);
public sealed record SendMessageRequest(string? Body, string? ClientToken);

public sealed record MessagingResult(
    MessagingOutcome Outcome,
    ConversationSummary? Conversation = null,
    MessageDto? Message = null,
    IReadOnlyDictionary<string, string>? Errors = null,
    int RetryAfterSeconds = 0)
{
    public static MessagingResult Of(MessagingOutcome outcome) => new(outcome);
    public static MessagingResult Invalid(IReadOnlyDictionary<string, string> errors) => new(MessagingOutcome.Invalid, Errors: errors);
}

// ---------------------------------------------------------------- reports

public enum ReportOutcome
{
    /// <summary>A new report was stored. Surfaced as 201.</summary>
    Created,
    /// <summary>The caller already reported this message. Surfaced as 200; nothing new is stored.</summary>
    AlreadyReported,
    /// <summary>No such message, not a participant, the caller is the sender, or the message was unsent. Generic 404.</summary>
    NotFound,
    /// <summary>Validation failed (unknown reason, note too long, bad characters). Surfaced as 400.</summary>
    Invalid,
}

/// <summary>Reason is one of Harassment, Spam, Inappropriate, Threat, Other (case-insensitive).</summary>
public sealed record ReportMessageRequest(string? Reason, string? Note);

public sealed record ReportResult(ReportOutcome Outcome, IReadOnlyDictionary<string, string>? Errors = null);

/// <summary>
/// What an administrator sees. It is built only from the report's own snapshot columns. There is deliberately no conversation id,
/// no message id and no way to ask for the neighbouring messages.
/// </summary>
public sealed record AdminMessageReportDto(
    int Id, string Reason, string? Note, string ReporterUserName, string ReportedUserName,
    string SnapshotBody, DateTime SnapshotSentUtc, DateTime ReportedUtc,
    string Status, string? ReviewedBy, DateTime? ReviewedUtc, string? ResolutionNote);

public sealed record AdminMessageReportPage(IReadOnlyList<AdminMessageReportDto> Items, int Page, int PageSize, int Total);

/// <summary>Outcome is "dismissed" or "actioned" (case-insensitive). Recording a decision never changes anything else automatically.</summary>
public sealed record ResolveReportRequest(string? Outcome, string? Note);

public enum ResolveOutcome { Ok, NotFound, Invalid, AlreadyResolved }

public sealed record ResolveResult(ResolveOutcome Outcome, AdminMessageReportDto? Report = null, IReadOnlyDictionary<string, string>? Errors = null);

// ---------------------------------------------------------------- blocking

public enum BlockOutcome
{
    /// <summary>Now blocked / no longer blocked. Repeating either call is a success with Changed = false.</summary>
    Ok,
    /// <summary>No such member, or a member the caller may not see (private, sample): the same generic 404 as for following.</summary>
    NotFound,
    /// <summary>The caller tried to block themselves. Surfaced as 400.</summary>
    SelfBlock,
}

public sealed record BlockResult(BlockOutcome Outcome, bool IsBlocked, bool Changed);

public sealed record BlockedMember(string UserName, string DisplayName);
