using Microsoft.EntityFrameworkCore;
using MimeKit.Utils;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

/// <summary>
/// 将会话回复转换为 SendCore 发件任务，并在入队前固化 RFC 线程头。
/// </summary>
public sealed class MailConversationSendService(
    SqlContext db,
    ISendingGroupCreationService creationService,
    ISendingGroupCommandService commandService
) : IScopedService
{
    /// <summary>Previews both recipient lists using persisted mail addresses.</summary>
    public async Task<MailReplyRecipientsDto> GetReplyRecipientsAsync(
        long userId,
        long conversationId,
        long messageId,
        CancellationToken cancellationToken = default
    )
    {
        var ownEmail =
            await db
                .MailConversations.AsNoTracking()
                .Where(x => x.Id == conversationId && x.UserId == userId)
                .Select(x => x.EmailAccount.Email)
                .FirstOrDefaultAsync(cancellationToken) ?? throw new KnownException("邮件会话不存在");
        var message =
            await db
                .MailConversationMessages.AsNoTracking()
                .Include(x => x.IncomingMailMessage)
                .ThenInclude(x => x!.Addresses)
                .Include(x => x.SendingItem)
                .FirstOrDefaultAsync(
                    x => x.Id == messageId && x.MailConversationId == conversationId,
                    cancellationToken
                ) ?? throw new KnownException("回复的邮件不存在");
        return MailReplyRecipients.Resolve(message, ownEmail);
    }

    public async Task<SendConversationMessageResult> SendAsync(
        long userId,
        long conversationId,
        SendConversationMessageRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ValidateRequest(request);
        var conversation =
            await db
                .MailConversations.Include(x => x.EmailAccount)
                .ThenInclude(x => x.SenderAccount)
                .Include(x => x.Participants)
                .ThenInclude(x => x.MailContact)
                .FirstOrDefaultAsync(
                    x => x.Id == conversationId && x.UserId == userId,
                    cancellationToken
                ) ?? throw new KnownException("邮件会话不存在");
        var senderAccount = conversation.EmailAccount.SenderAccount;
        if (
            senderAccount is null
            || senderAccount.Status != UzonMail.DB.SQL.Core.Emails.SenderAccountStatus.Valid
        )
            throw new KnownException("当前收件账号没有可用的发件配置");

        var replyTarget = await ResolveReplyTargetAsync(
            conversationId,
            request.ReplyToMessageId,
            cancellationToken
        );
        var recipients = ResolveInboxRecipients(
            replyTarget,
            conversation.EmailAccount.Email,
            request.ReplyMode
        );
        if (recipients.Count == 0)
            throw new KnownException("会话中没有可回复的外部联系人");
        var parentHeaders = ResolveParentHeaders(replyTarget);
        var group = new SendingGroup
        {
            SourceType = SendingGroupSourceType.ConversationReply,
            Subjects = request.Subject.Trim(),
            Body = request.HtmlBody,
            SenderAccounts = [senderAccount],
            Recipients = recipients,
            Attachments = request
                .AttachmentFileUsageIds.Select(x => new UzonMail.DB.SQL.Core.Files.FileUsage
                {
                    __fileUsageId = x
                })
                .ToList(),
            SendBatch = true,
            ScheduleDate = DateTime.UtcNow,
            SendingType = SendingGroupType.Instant,
        };
        var persistedGroup = await creationService.CreateSendingGroup(group);
        var sendingItem = await db
            .SendingItems.Include(x => x.Attachments)
            .SingleAsync(x => x.SendingGroupId == persistedGroup.Id, cancellationToken);
        var internetMessageId = MimeUtils.GenerateMessageId();
        sendingItem.InternetMessageId = internetMessageId;
        sendingItem.InternetMessageIdKey = internetMessageId.Trim().ToLowerInvariant();
        sendingItem.InReplyToInternetMessageId = parentHeaders.InReplyTo;
        sendingItem.ReferenceInternetMessageIds = parentHeaders.References;
        sendingItem.Subject = request.Subject.Trim();
        sendingItem.Content = request.HtmlBody;

        var timelineMessage = new MailConversationMessage
        {
            MailConversationId = conversation.Id,
            SendingItemId = sendingItem.Id,
            SourceKey = $"sending:{sendingItem.Id}",
            Direction = MailMessageDirection.Outgoing,
            OccurredAtUtc = DateTime.UtcNow,
            IsRead = true,
            ReplyToConversationMessageId = replyTarget?.Id,
        };
        db.MailConversationMessages.Add(timelineMessage);
        conversation.LastMessageAtUtc = timelineMessage.OccurredAtUtc;
        conversation.LastMessagePreview = MailMessagePreviewFormatter.Normalize(request.HtmlBody);
        await db.SaveChangesAsync(cancellationToken);
        await commandService.SendNow(persistedGroup, [sendingItem.Id]);
        return new SendConversationMessageResult(timelineMessage.Id, sendingItem.Id);
    }

    private async Task<MailConversationMessage?> ResolveReplyTargetAsync(
        long conversationId,
        long? requestedMessageId,
        CancellationToken cancellationToken
    )
    {
        if (requestedMessageId is > 0)
            return await LoadTimelineMessageAsync(
                conversationId,
                requestedMessageId.Value,
                cancellationToken
            );
        return await db
            .MailConversationMessages.Where(x => x.MailConversationId == conversationId)
            .OrderByDescending(x => x.OccurredAtUtc)
            .Include(x => x.IncomingMailMessage)
            .ThenInclude(x => x!.References)
            .Include(x => x.IncomingMailMessage)
            .ThenInclude(x => x!.Addresses)
            .Include(x => x.SendingItem)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<MailConversationMessage> LoadTimelineMessageAsync(
        long conversationId,
        long messageId,
        CancellationToken cancellationToken
    ) =>
        await db
            .MailConversationMessages.Include(x => x.IncomingMailMessage)
            .ThenInclude(x => x!.References)
            .Include(x => x.IncomingMailMessage)
            .ThenInclude(x => x!.Addresses)
            .Include(x => x.SendingItem)
            .FirstOrDefaultAsync(
                x => x.Id == messageId && x.MailConversationId == conversationId,
                cancellationToken
            ) ?? throw new KnownException("回复的邮件不存在");

    internal static List<EmailAddress> ResolveInboxRecipients(
        MailConversationMessage? target,
        string ownEmail,
        MailReplyMode mode
    )
    {
        var options = MailReplyRecipients.Resolve(target, ownEmail);
        return (mode == MailReplyMode.ReplyAll ? options.ReplyAll : options.Reply)
            .Select(x => new EmailAddress { Email = x.Email, Name = x.DisplayName })
            .ToList();
    }

    private static ParentHeaders ResolveParentHeaders(MailConversationMessage? replyTarget)
    {
        if (replyTarget is null)
            return new ParentHeaders(null, []);
        if (replyTarget.SendingItem is not null)
        {
            var parentId = replyTarget.SendingItem.InternetMessageId;
            var references = replyTarget.SendingItem.ReferenceInternetMessageIds.ToList();
            AddDistinct(references, parentId);
            return new ParentHeaders(parentId, references);
        }
        var incoming = replyTarget.IncomingMailMessage;
        if (incoming is null)
            return new ParentHeaders(null, []);
        var incomingReferences = incoming
            .References.Where(x => x.ReferenceType == IncomingMailReferenceType.References)
            .OrderBy(x => x.Position)
            .Select(x => x.InternetMessageId)
            .ToList();
        AddDistinct(incomingReferences, incoming.InternetMessageId);
        return new ParentHeaders(incoming.InternetMessageId, incomingReferences);
    }

    private static void AddDistinct(List<string> references, string? messageId)
    {
        if (
            !string.IsNullOrWhiteSpace(messageId)
            && !references.Contains(messageId, StringComparer.OrdinalIgnoreCase)
        )
            references.Add(messageId);
    }

    private static void ValidateRequest(SendConversationMessageRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Subject))
            throw new KnownException("邮件主题不能为空");
        if (string.IsNullOrWhiteSpace(request.HtmlBody))
            throw new KnownException("邮件正文不能为空");
    }

    private sealed record ParentHeaders(string? InReplyTo, List<string> References);
}
