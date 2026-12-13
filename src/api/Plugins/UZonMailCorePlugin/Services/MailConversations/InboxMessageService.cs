using System.Data;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

public sealed class InboxMessageService(SqlContext db, ImapMessageContentService imap)
    : IScopedService
{
    private IQueryable<MailConversationMessage> Owned(long userId, long messageId) =>
        db.MailConversationMessages.Where(x =>
            x.Id == messageId && x.MailConversation.UserId == userId
        );

    public async Task<bool> MarkOpenedAsync(long userId, long messageId, CancellationToken ct)
    {
        await Owned(userId, messageId)
            .Where(x => !x.IsHidden && x.OpenedAtUtc == null)
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.OpenedAtUtc, DateTime.UtcNow), ct);
        return true;
    }

    public async Task<bool> DeleteAsync(
        long userId,
        long messageId,
        bool deleteOnServer,
        CancellationToken ct
    )
    {
        var target =
            await Owned(userId, messageId)
                .AsNoTracking()
                .Select(x => new { x.IsHidden, x.IncomingMailMessageId })
                .SingleOrDefaultAsync(ct) ?? throw new KnownException("邮件不存在");
        if (target.IsHidden)
            return true;
        if (deleteOnServer)
        {
            if (target.IncomingMailMessageId is not long incomingId)
                throw new KnownException("这封邮件没有已同步的服务器副本");
            await imap.MoveToTrashAsync(userId, incomingId, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            ct
        );
        var message = await Owned(userId, messageId)
            .Include(x => x.MailConversation)
            .SingleAsync(ct);
        message.IsHidden = true;
        await db.SaveChangesAsync(ct);
        await UpdateSummaryAsync(message.MailConversation, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task UpdateSummaryAsync(MailConversation conversation, CancellationToken ct)
    {
        var visible = db
            .MailConversationMessages.AsNoTracking()
            .Where(x => x.MailConversationId == conversation.Id && !x.IsHidden);
        var last = await visible
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.Id)
            .Select(x => new
            {
                x.OccurredAtUtc,
                Preview = x.IncomingMailMessage!.PreviewText ?? x.IncomingMailMessage.Subject,
                x.SendingItem!.Content
            })
            .FirstOrDefaultAsync(ct);
        conversation.LastMessagePreview = MailMessagePreviewFormatter.Normalize(
            last?.Preview ?? last?.Content
        );
        if (last is not null)
            conversation.LastMessageAtUtc = last.OccurredAtUtc;
        conversation.UnreadCount = await visible.CountAsync(
            x => x.Direction == MailMessageDirection.Incoming && !x.IsRead,
            ct
        );
    }
}
