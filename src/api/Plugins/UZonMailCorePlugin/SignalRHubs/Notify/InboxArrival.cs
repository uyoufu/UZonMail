namespace UzonMail.CorePlugin.SignalRHubs.Notify;

/// <summary>Identifies an unread message committed during incremental synchronization.</summary>
public sealed record InboxArrival(
    long ConversationId,
    long MessageId,
    string Title,
    string? Subject,
    DateTime OccurredAtUtc
);

public sealed record InboxArrivalNotification(
    long ConversationId,
    long MessageId,
    string Title,
    string? Subject,
    int Count
);
