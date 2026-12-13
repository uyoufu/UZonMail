using System.ComponentModel.DataAnnotations;
using UzonMail.DB.SQL.Core.MailConversations;

namespace UzonMail.CorePlugin.Controllers.MailConversations.DTOs;

/// <summary>Omitted fields leave their settings intact. Empty text clears the saved override.</summary>
public sealed record ConversationPreferencesRequest(
    [StringLength(200)] string? CustomTitle,
    [StringLength(2000)] string? Remark,
    MailConversationPriority? Priority,
    bool? IsPinned,
    bool? IsMuted,
    bool? IsManuallyUnread
);

/// <summary>Assigns an existing category, creates one by name, or removes the current assignment.</summary>
public sealed record ConversationCategoryRequest(
    long? CategoryId,
    [StringLength(100)] string? Name
);

/// <summary>Omitted fields preserve their values. An empty remark clears the saved note.</summary>
public sealed record ConversationCategoryPreferencesRequest(
    [StringLength(100)] string? Name,
    [StringLength(2000)] string? Remark,
    MailConversationPriority? Priority,
    bool? IsPinned,
    bool? IsMuted,
    bool? IsManuallyUnread
);

public sealed record ConversationCategoryChoiceDto(long Id, string Name, bool HasUnread);

public sealed record ConversationCategoryDto(
    long Id,
    string Name,
    bool HasUnread,
    string? Remark,
    MailConversationPriority Priority,
    bool IsPinned,
    bool IsMuted,
    bool IsManuallyUnread,
    List<MailTagDto> Tags
);
