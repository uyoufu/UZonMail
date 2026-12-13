using Microsoft.EntityFrameworkCore;
using MimeKit;
using MimeKit.Utils;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

public sealed class InboxNewMessageService(
    SqlContext db,
    ISendingGroupCreationService creation,
    ISendingGroupCommandService command
) : IScopedService
{
    public async Task<SendNewConversationResult> SendAsync(
        long userId,
        SendNewConversationRequest request,
        CancellationToken ct
    )
    {
        if (
            request.RequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Subject)
            || string.IsNullOrWhiteSpace(request.HtmlBody)
            || !MailboxAddress.TryParse(request.Recipient, out var address)
            || address.Address.Length > 320
        )
            throw new KnownException("请填写有效的收件人、主题和正文");

        var pending = await FindRequestAsync(userId, request.RequestId, ct);
        if (pending is null)
        {
            try
            {
                pending = await PersistAsync(userId, request, address, ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                pending = await FindRequestAsync(userId, request.RequestId, ct);
                if (pending is null)
                    throw;
            }
        }

        if (pending.Group.Status == SendingGroupStatus.Created)
            await command.SendNow(pending.Group, [pending.Result.SendingItemId]);
        return pending.Result;
    }

    private async Task<PendingMessage> PersistAsync(
        long userId,
        SendNewConversationRequest request,
        MailboxAddress address,
        CancellationToken ct
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await db
            .EmailAccounts.Include(x => x.SenderAccount)
            .SingleOrDefaultAsync(x => x.Id == request.EmailAccountId && x.UserId == userId, ct);
        if (account?.SenderAccount?.Status != SenderAccountStatus.Valid)
            throw new KnownException("没有可用的发件配置");

        var subject = request.Subject.Trim();
        var group = await creation.CreateSendingGroup(
            new SendingGroup
            {
                UserId = userId,
                InboxRequestId = request.RequestId,
                SourceType = SendingGroupSourceType.ConversationNew,
                Subjects = subject,
                Body = request.HtmlBody,
                SenderAccounts = [account.SenderAccount],
                Recipients = [new EmailAddress { Email = address.Address, Name = address.Name }],
                SendBatch = true,
                ScheduleDate = DateTime.UtcNow,
                SendingType = SendingGroupType.Instant
            }
        );
        var conversation = await GetConversationAsync(account, address, ct);
        var item = await db.SendingItems.SingleAsync(x => x.SendingGroupId == group.Id, ct);
        item.InternetMessageId = MimeUtils.GenerateMessageId();
        item.InternetMessageIdKey = item.InternetMessageId.ToLowerInvariant();
        item.Subject = subject;
        item.SenderEmail = account.Email;
        item.Content = request.HtmlBody;
        var message = AddTimelineMessage(conversation, item);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new PendingMessage(group, new(conversation.Id, message.Id, item.Id));
    }

    private async Task<MailConversation> GetConversationAsync(
        EmailAccount account,
        MailboxAddress address,
        CancellationToken ct
    )
    {
        var email = address.Address.Trim().ToLowerInvariant();
        var key = MailConversationIngestionService.CreateParticipantSetKey([email]);
        var conversation = await db.MailConversations.SingleOrDefaultAsync(
            x =>
                x.UserId == account.UserId
                && x.EmailAccountId == account.Id
                && x.ParticipantSetKey == key,
            ct
        );
        if (conversation is not null)
            return conversation;

        var contact =
            await db.MailContacts.SingleOrDefaultAsync(
                x => x.UserId == account.UserId && x.NormalizedEmail == email,
                ct
            )
            ?? new MailContact
            {
                UserId = account.UserId,
                OrganizationId = account.OrganizationId,
                Email = address.Address,
                DisplayName = address.Name
            };
        conversation = new MailConversation
        {
            UserId = account.UserId,
            OrganizationId = account.OrganizationId,
            EmailAccountId = account.Id,
            ConversationType = MailConversationType.Direct,
            ParticipantSetKey = key,
            DisplayTitle = string.IsNullOrWhiteSpace(contact.DisplayName)
                ? contact.Email
                : contact.DisplayName,
            Participants =
            [
                new MailConversationParticipant
                {
                    MailContact = contact,
                    IsActive = true,
                    JoinedAtUtc = DateTime.UtcNow
                }
            ]
        };
        db.MailConversations.Add(conversation);
        return conversation;
    }

    private MailConversationMessage AddTimelineMessage(
        MailConversation conversation,
        SendingItem item
    )
    {
        var now = DateTime.UtcNow;
        var message = new MailConversationMessage
        {
            MailConversation = conversation,
            SendingItemId = item.Id,
            SourceKey = $"sending:{item.Id}",
            Direction = MailMessageDirection.Outgoing,
            OccurredAtUtc = now,
            IsRead = true
        };
        db.MailConversationMessages.Add(message);
        conversation.LastMessageAtUtc = now;
        conversation.LastMessagePreview = MailMessagePreviewFormatter.Normalize(item.Content);
        return message;
    }

    private Task<PendingMessage?> FindRequestAsync(
        long userId,
        Guid requestId,
        CancellationToken ct
    ) =>
        (
            from sendingGroup in db.SendingGroups.AsNoTracking()
            join item in db.SendingItems on sendingGroup.Id equals item.SendingGroupId
            join message in db.MailConversationMessages on item.Id equals message.SendingItemId
            where sendingGroup.UserId == userId && sendingGroup.InboxRequestId == requestId
            select new PendingMessage(
                sendingGroup,
                new SendNewConversationResult(message.MailConversationId, message.Id, item.Id)
            )
        ).SingleOrDefaultAsync(ct);

    private sealed record PendingMessage(SendingGroup Group, SendNewConversationResult Result);
}
