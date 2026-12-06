namespace MovieTV.Web.Models.Messaging;

// View and page models for the messaging screens. These are additions of the messaging feature itself; the shared contracts stay in
// MessagingModels.cs.

/// <summary>
/// What the conversation screen needs beyond the message list. Built for a participant only. <see cref="CanSend"/> is false when a block
/// exists in either direction, and the screen then shows one generic notice; <see cref="YouBlockedThem"/> is true only when the CALLER
/// blocked the other member (so the screen may offer "Unblock"), never the other way round, so nobody learns who blocked whom.
/// </summary>
public sealed record ConversationDetail(int Id, ParticipantInfo Other, int? OtherLastReadMessageId, bool CanSend, bool YouBlockedThem);

public enum NewConversationStatus
{
    /// <summary>The caller may start a conversation with this member.</summary>
    Ready,
    /// <summary>A conversation with this member already exists: continue there.</summary>
    Existing,
    /// <summary>The caller's own profile is private.</summary>
    NotEligible,
    /// <summary>Unknown, private, sample or blocked member: all the same generic answer.</summary>
    NotFound,
    SelfTarget,
}

public sealed record NewConversationTarget(NewConversationStatus Status, string? UserName = null, string? DisplayName = null, int? ConversationId = null);

/// <summary>Model of the partial that adds Message / Block / Unblock controls to a public profile.</summary>
public sealed record ProfileMessageActionsModel(string TargetUserName, bool IsSelf, bool IsAuthenticated);

/// <summary>Model of the conversation page shell. Messages themselves are loaded by the page script from the JSON API.</summary>
public sealed record ConversationPageModel(ConversationDetail Detail, int PageSize, int MaxBodyLength);

/// <summary>
/// Model of the chat page (conversation list on the left, the selected conversation on the right). Which conversation is open, or which
/// member a first message is addressed to, comes from the URL; the list and the messages themselves are loaded from the JSON API.
/// <c>NewStatus</c> is "ready", "not-eligible" or "self" (only for /Messages/New/{user}); otherwise null.
/// </summary>
public sealed record ChatPageModel(int? ConversationId, string? NewStatus, string? NewUserName, string? NewDisplayName, int MaxBodyLength, int PageSize);
