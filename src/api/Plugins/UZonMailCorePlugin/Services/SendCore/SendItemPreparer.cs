using UzonMail.CorePlugin.Database.SQL.EmailSending;
using UzonMail.CorePlugin.Services.EmailDecorator;
using UzonMail.CorePlugin.Services.EmailDecorator.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Extensions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore;

/// <summary>
/// 将数据库载荷、模板、设置和附件组装为不可变的发送快照。
/// </summary>
public sealed class SendItemPreparer(
    AppSettingsManager settingsService,
    SendAttachmentResolver attachmentResolver,
    EmailContentDecorateService contentDecorateService
) : ISendItemPreparer, IScopedService<ISendItemPreparer>
{
    /// <inheritdoc />
    public async Task<PreparedSendItem> PrepareAsync(
        SendingContext sendingContext,
        SendItemPayload payload,
        SenderEmailAddress senderAccount,
        SendingGroup sendingGroup,
        SendingGroupTemplateResolver templateResolver,
        IReadOnlyList<long> proxyIds
    )
    {
        var db = sendingContext.SqlContext;
        var sendingItem = payload.Item;
        sendingItem.UnsubscribeToken = Sigin.ObjectId.ObjectId.NewObjectId().ToString();
        var variables = new SendingItemExcelData(sendingItem.Data);
        var setting = await settingsService.GetSetting<SendingSetting>(db, sendingItem.UserId);
        var attachments = await attachmentResolver.ResolveAsync(sendingItem);
        var originBody = await GetOriginBodyAsync(
            db,
            sendingGroup,
            templateResolver,
            sendingItem,
            variables
        );
        var (subject, htmlBody) = await PrepareContentAsync(
            sendingItem,
            senderAccount,
            sendingGroup,
            variables,
            setting,
            originBody
        );
        var replyToEmails = payload
            .ReplyToEmails.SplitBySeparators()
            .Where(email => email.Length > 0)
            .Distinct()
            .ToArray();
        if (replyToEmails.Length == 0)
            replyToEmails = [.. setting.ReplyToEmailsList.Where(email => email.Length > 0)];

        return new PreparedSendItem(
            sendingItem,
            senderAccount,
            variables,
            subject,
            htmlBody,
            attachments,
            replyToEmails,
            [.. proxyIds],
            setting
        );
    }

    private async Task<(string Subject, string HtmlBody)> PrepareContentAsync(
        SendingItem sendingItem,
        SenderEmailAddress senderAccount,
        SendingGroup sendingGroup,
        SendingItemExcelData variables,
        SendingSetting setting,
        string originBody
    )
    {
        var isNewInboxMessage = sendingGroup.SourceType == SendingGroupSourceType.ConversationNew;
        var originSubject =
            isNewInboxMessage && sendingItem.Subject is not null
                ? sendingItem.Subject
                : GetSubject(sendingGroup, variables);

        var bodyParams = new EmailDecoratorParams(
            setting,
            sendingItem,
            variables,
            senderAccount.SenderAccount,
            originSubject,
            originBody
        );
        var htmlBody = await contentDecorateService.Decorate(
            bodyParams,
            originBody,
            resolveVariables: !isNewInboxMessage
        );
        var subjectParams = new EmailDecoratorParams(
            setting,
            sendingItem,
            variables,
            senderAccount.SenderAccount,
            originSubject,
            htmlBody
        );
        var subject = isNewInboxMessage
            ? originSubject
            : await contentDecorateService.ResolveVariables(subjectParams, originSubject);
        return (subject, htmlBody);
    }

    private static async Task<string> GetOriginBodyAsync(
        SqlContext db,
        SendingGroup sendingGroup,
        SendingGroupTemplateResolver templateResolver,
        SendingItem sendingItem,
        SendingItemExcelData? variables
    )
    {
        if (sendingItem.IsSendingBatch)
        {
            if (!string.IsNullOrEmpty(sendingGroup.Body))
                return sendingGroup.Body;
            return (await templateResolver.GetTemplate(db, sendingItem.Id))?.Content
                ?? string.Empty;
        }

        if (variables != null)
        {
            if (!string.IsNullOrEmpty(variables.Body))
                return variables.Body;
            if (variables.TemplateId > 0)
            {
                var template = await templateResolver.GetTemplateById(db, variables.TemplateId);
                if (template != null)
                    return template.Content;
            }
            if (!string.IsNullOrEmpty(variables.TemplateName))
            {
                var template = await templateResolver.GetTemplateByName(db, variables.TemplateName);
                if (template != null)
                    return template.Content;
            }
        }

        if (!string.IsNullOrEmpty(sendingGroup.Body))
            return sendingGroup.Body;
        return (await templateResolver.GetTemplate(db, sendingItem.Id))?.Content ?? string.Empty;
    }

    private static string GetSubject(SendingGroup sendingGroup, SendingItemExcelData? variables) =>
        variables != null && !string.IsNullOrEmpty(variables.Subject)
            ? variables.Subject
            : sendingGroup.GetRandSubject();
}
