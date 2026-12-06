namespace MovieTV.Web.Data.Entities;

// Phase B (direct messaging). Owned by the Integration Owner; writers must not edit this file.

/// <summary>
/// One private conversation between exactly two members. The two ids are stored in canonical order
/// (<c>UserLowId</c> sorts before <c>UserHighId</c> with ordinal comparison; see ConversationPair), so a pair can have at most one
/// conversation (unique index) and "is this member a participant" is a single, symmetrical test.
/// </summary>
public class Conversation
{
    public int Id { get; set; }

    public string UserLowId { get; set; } = string.Empty;
    public ApplicationUser UserLow { get; set; } = null!;
    public string UserHighId { get; set; } = string.Empty;
    public ApplicationUser UserHigh { get; set; } = null!;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The member who started the conversation (one of the two participants; a database check enforces it). It exists only so the
    /// "10 new conversations per day" limit can count conversations a member STARTED. A plain id, not a foreign key: both participants
    /// already have foreign keys and cascade rules, and the conversation is deleted with either of them. Null only for rows that
    /// predate this column (none are expected: the messaging feature was not wired up before it was added).
    /// </summary>
    public string? StartedById { get; set; }

    /// <summary>Newest message (kept so the inbox list needs no join). A plain id, not a foreign key, to avoid a circular reference.</summary>
    public int? LastMessageId { get; set; }
    public DateTime LastMessageUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Highest message id each participant has read. Unread = messages from the other member with an id above this.</summary>
    public int? LowLastReadMessageId { get; set; }
    public int? HighLastReadMessageId { get; set; }

    public List<Message> Messages { get; set; } = new();
}

public class Message
{
    public int Id { get; set; }
    public int ConversationId { get; set; }
    public Conversation Conversation { get; set; } = null!;

    /// <summary>Always one of the conversation's two participants (enforced by the service; the id comes from the cookie, never the request).</summary>
    public string SenderId { get; set; } = string.Empty;
    public ApplicationUser Sender { get; set; } = null!;

    /// <summary>1 to 2000 characters, or empty once unsent (a database check enforces "deleted means blank").</summary>
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Set when the sender unsends the message for everyone. The body is blanked at the same time.</summary>
    public DateTime? DeletedUtc { get; set; }

    /// <summary>Client-generated id that makes a retried send idempotent. Unique per sender when present.</summary>
    public string? ClientToken { get; set; }
}

public enum ReportReason
{
    Harassment = 0,
    Spam = 1,
    Inappropriate = 2,
    Threat = 3,
    Other = 4,
}

public enum ReportStatus
{
    Open = 0,
    Dismissed = 1,
    ActionTaken = 2,
}

/// <summary>
/// A member's report of ONE message they received. It stores a snapshot of that message only. It deliberately has no conversation id,
/// no foreign key to <see cref="Message"/> and no navigation to the other messages, so an administrator reviewing reports has no path to
/// the rest of the conversation, and the evidence survives the sender unsending the message.
/// </summary>
public class MessageReport
{
    public int Id { get; set; }

    /// <summary>The reported message's id at report time. Deliberately NOT a foreign key (the report must outlive the message).</summary>
    public int MessageId { get; set; }

    public string ReporterId { get; set; } = string.Empty;
    public ApplicationUser Reporter { get; set; } = null!;
    public string ReportedUserId { get; set; } = string.Empty;
    public ApplicationUser ReportedUser { get; set; } = null!;

    public string SnapshotBody { get; set; } = string.Empty;
    public DateTime SnapshotSentUtc { get; set; }
    /// <summary>The sender's user name when reported (text, so it still reads correctly later).</summary>
    public string SnapshotSenderUserName { get; set; } = string.Empty;

    public ReportReason Reason { get; set; }
    public string? Note { get; set; }
    public ReportStatus Status { get; set; } = ReportStatus.Open;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>User name of the administrator who resolved the report.</summary>
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    public string? ResolutionNote { get; set; }
}

/// <summary>"Blocker does not want to hear from Blocked." Unique per pair; self-block is prevented by a check constraint.</summary>
public class MemberBlock
{
    public int Id { get; set; }
    public string BlockerId { get; set; } = string.Empty;
    public ApplicationUser Blocker { get; set; } = null!;
    public string BlockedId { get; set; } = string.Empty;
    public ApplicationUser Blocked { get; set; } = null!;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
