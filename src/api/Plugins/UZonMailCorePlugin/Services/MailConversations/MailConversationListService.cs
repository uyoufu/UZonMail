using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

/// <summary>Filters and orders the inbox conversation list and updates its read state.</summary>
public sealed class MailConversationListService(SqlContext db) : IScopedService
{
    public async Task<List<MailConversationListItemDto>> GetConversationsAsync(
        long userId,
        long? emailAccountId,
        long? tagId,
        bool unreadOnly,
        string? filter,
        DateTime? beforeAtUtc,
        long? beforeId,
        int limit,
        CancellationToken cancellationToken = default,
        long? conversationId = null,
        long? categoryId = null,
        bool beforePinned = false,
        MailConversationPriority beforePriority = MailConversationPriority.Normal
    )
    {
        limit = Math.Clamp(limit, 1, 100);
        var query = db
            .MailConversations.AsNoTracking()
            .Where(x => x.UserId == userId && x.Messages.Any(m => !m.IsHidden));
        if (conversationId is > 0)
            query = query.Where(x => x.Id == conversationId);
        else
            query = query.Where(x => x.CategoryId == categoryId);
        if (emailAccountId is > 0)
            query = query.Where(x => x.EmailAccountId == emailAccountId);
        if (tagId is > 0)
            query = query.Where(x =>
                x.Participants.Any(p => p.MailContact.Tags.Any(t => t.MailTagId == tagId))
            );
        if (unreadOnly)
            query = query.Where(x => x.UnreadCount > 0 || x.IsManuallyUnread);
        query = FilterConversations(query, filter);
        if (beforeAtUtc is not null)
        {
            var cursorId = beforeId ?? long.MaxValue;
            query = query.Where(x =>
                (beforePinned && !x.IsPinned)
                || (
                    x.IsPinned == beforePinned
                    && (
                        (int)x.Priority < (int)beforePriority
                        || (
                            x.Priority == beforePriority
                            && (
                                x.LastMessageAtUtc < beforeAtUtc
                                || (x.LastMessageAtUtc == beforeAtUtc && x.Id < cursorId)
                            )
                        )
                    )
                )
            );
        }

        var conversations = await query
            .OrderByDescending(x => x.IsPinned)
            .ThenByDescending(x => x.Priority)
            .ThenByDescending(x => x.LastMessageAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(limit)
            .Include(x => x.EmailAccount)
            .Include(x => x.Participants)
            .ThenInclude(x => x.MailContact)
            .ThenInclude(x => x.Tags)
            .ThenInclude(x => x.MailTag)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return conversations.Select(ToListItemDto).ToList();
    }

    internal static IQueryable<MailConversation> FilterConversations(
        IQueryable<MailConversation> query,
        string? filter
    )
    {
        if (string.IsNullOrWhiteSpace(filter))
            return query;
        var keyword = filter.Trim();
        var text = keyword.ToLowerInvariant();
        var categoryText = keyword.ToUpperInvariant();
        return query.Where(x =>
            (x.CustomTitle != null && x.CustomTitle.ToLower().Contains(text))
            || (x.DisplayTitle != null && x.DisplayTitle.ToLower().Contains(text))
            || x.EmailAccount.Email.ToLower().Contains(text)
            || (
                x.Category != null
                && x.Category.UserId == x.UserId
                && (
                    x.Category.NormalizedName.Contains(categoryText)
                    || x.Category.Tags.Any(t => t.MailTag.NormalizedName.Contains(text))
                )
            )
            || x.Participants.Any(p =>
                p.MailContact.NormalizedEmail.Contains(text)
                || (
                    p.MailContact.DisplayName != null
                    && p.MailContact.DisplayName.ToLower().Contains(text)
                )
                || p.MailContact.Tags.Any(t => t.MailTag.NormalizedName.Contains(text))
            )
        );
    }

    public async Task MarkConversationReadAsync(
        long userId,
        long conversationId,
        CancellationToken cancellationToken = default
    )
    {
        var conversation =
            await db.MailConversations.FirstOrDefaultAsync(
                x => x.Id == conversationId && x.UserId == userId,
                cancellationToken
            ) ?? throw new KnownException("邮件会话不存在");
        await db
            .MailConversationMessages.Where(x =>
                x.MailConversationId == conversationId && !x.IsRead
            )
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsRead, true), cancellationToken);
        conversation.UnreadCount = 0;
        conversation.IsManuallyUnread = false;
        conversation.LastReadAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static MailConversationListItemDto ToListItemDto(MailConversation conversation) =>
        new(
            conversation.Id,
            conversation.EmailAccountId,
            conversation.EmailAccount.Email,
            conversation.ConversationType,
            conversation.CustomTitle ?? conversation.DisplayTitle ?? "",
            conversation.LastMessageAtUtc,
            conversation.LastMessagePreview,
            conversation.UnreadCount,
            conversation
                .Participants.Where(x => x.IsActive)
                .Select(x => new MailContactDto(
                    x.MailContact.Id,
                    x.MailContact.Email,
                    x.MailContact.DisplayName,
                    x.MailContact.Tags.Select(t => new MailTagDto(
                        t.MailTag.Id,
                        t.MailTag.Name,
                        t.MailTag.Color,
                        t.MailTag.Icon,
                        t.MailTag.DisplayMode
                    ))
                        .ToList()
                ))
                .ToList(),
            conversation.CustomTitle,
            conversation.Remark,
            conversation.Priority,
            conversation.IsPinned,
            conversation.IsMuted,
            conversation.IsManuallyUnread,
            conversation.CategoryId
        );
}
