using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.MailConversations;

namespace UzonMail.CorePlugin.Controllers.MailConversations.DTOs;

public sealed record MailTagDto(
    long Id,
    string Name,
    string Color,
    string? Icon = null,
    MailTagDisplayMode DisplayMode = MailTagDisplayMode.Name
);

public sealed record MailContactDto(
    long Id,
    string Email,
    string? DisplayName,
    IReadOnlyList<MailTagDto> Tags
);

public sealed record MailConversationListItemDto(
    long Id,
    long EmailAccountId,
    string EmailAccount,
    MailConversationType ConversationType,
    string DisplayTitle,
    DateTime LastMessageAtUtc,
    string? LastMessagePreview,
    int UnreadCount,
    IReadOnlyList<MailContactDto> Participants,
    string? CustomTitle,
    string? Remark,
    MailConversationPriority Priority,
    bool IsPinned,
    bool IsMuted,
    bool IsManuallyUnread,
    long? CategoryId
);

public sealed record MailMessageContextDto(
    IReadOnlyList<MailConversationMessageDto> Messages,
    bool HasOlder,
    bool HasNewer
);

public sealed record MailAddressDto(string Email, string? DisplayName);

/// <summary>The ordered recipient lists for both reply modes.</summary>
public sealed record MailReplyRecipientsDto(
    IReadOnlyList<MailAddressDto> Reply,
    IReadOnlyList<MailAddressDto> ReplyAll
);

public sealed record MailAttachmentDto(
    long Id,
    string FileName,
    string ContentType,
    long? Size,
    bool IsOutgoingFileUsage
);

public sealed record MailConversationMessageDto(
    long Id,
    MailMessageDirection Direction,
    string? Subject,
    DateTime OccurredAtUtc,
    bool IsRead,
    long? ReplyToMessageId,
    bool HasThreadReplies,
    SendingItemStatus? SendingStatus,
    IReadOnlyList<MailAddressDto> From,
    IReadOnlyList<MailAddressDto> To,
    IReadOnlyList<MailAddressDto> Cc,
    string? PreviewText,
    IReadOnlyList<MailAttachmentDto> Attachments,
    DateTime? OpenedAtUtc = null,
    bool HasServerCopy = false
);

public sealed record MailThreadNeighborsDto(
    MailConversationMessageDto? PreviousMessage,
    IReadOnlyList<MailConversationMessageDto> NextMessages
);

public sealed record MailDeliveryHopDto(string ReceivedHeader, IReadOnlyList<string> IpAddresses);

public sealed record MailMessageMetadataDto(
    long ConversationMessageId,
    MailMessageDirection Direction,
    string? Subject,
    IReadOnlyList<MailAddressDto> From,
    IReadOnlyList<MailAddressDto> Sender,
    IReadOnlyList<MailAddressDto> ReplyTo,
    IReadOnlyList<MailAddressDto> To,
    IReadOnlyList<MailAddressDto> Cc,
    DateTime? SentAtUtc,
    DateTime? ReceivedAtUtc,
    long? Size,
    string? SenderTimeZoneOffset,
    string? InternetMessageId,
    IReadOnlyList<string> InReplyToMessageIds,
    IReadOnlyList<string> ReferenceMessageIds,
    IReadOnlyList<MailDeliveryHopDto> DeliveryHops
);

public sealed record MailMessageContentDto(
    long ConversationMessageId,
    string? HtmlBody,
    string? TextBody,
    IReadOnlyList<MailAttachmentDto> Attachments
);

public enum MailReplyMode
{
    Reply = 0,
    ReplyAll = 1,
}

public sealed class SendConversationMessageRequest
{
    public long? ReplyToMessageId { get; set; }
    public MailReplyMode ReplyMode { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string HtmlBody { get; set; } = string.Empty;
    public List<long> AttachmentFileUsageIds { get; set; } = [];
}

public sealed record SendConversationMessageResult(long ConversationMessageId, long SendingItemId);

public sealed class UpsertMailTagRequest
{
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = "#1976d2";
    public string? Icon { get; set; }
    public MailTagDisplayMode DisplayMode { get; set; }
}

public sealed record SaveContactTagItem(long? Id, UpsertMailTagRequest? Definition);

public sealed record SaveContactTagSelection(List<SaveContactTagItem> Tags);

public sealed record InboxAddressDto(
    string Email,
    string? Name,
    long? ContactId,
    IReadOnlyList<MailTagDto> Tags
);

public sealed record InboxSenderDto(long Id, string Email, string? Name);

public sealed record SendNewConversationRequest(
    Guid RequestId,
    long EmailAccountId,
    string Recipient,
    string Subject,
    string HtmlBody
);

public sealed record SendNewConversationResult(
    long ConversationId,
    long MessageId,
    long SendingItemId
);

public sealed class SetMailContactTagsRequest
{
    public List<long> TagIds { get; set; } = [];
}
