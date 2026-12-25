using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using log4net;
using MimeKit;
using MimeKit.Utils;
using UzonMail.CorePlugin.Services.EmailDecorator;
using UzonMail.CorePlugin.Services.EmailDecorator.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Sender;
using UzonMail.CorePlugin.Services.SendCore.Transport;

namespace UzonMail.CorePlugin.Services.SendCore.ResponsibilityChains;

/// <summary>
/// 构造 MIME 消息并调用匹配的邮件 Transport。
/// </summary>
public sealed class LocalEmailSendingHandler(
    EmailSendersManager sendersManager,
    PreparedSendItemValidator validator,
    Limits.SendRateAdmission admission
) : AbstractSendingHandler
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(LocalEmailSendingHandler));
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);
    private static readonly HashSet<string> IgnoredElementTagNames =
        new(StringComparer.OrdinalIgnoreCase) { "head", "script", "style", "noscript" };
    private static readonly HashSet<string> BlockElementTagNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "address",
            "article",
            "blockquote",
            "div",
            "h1",
            "h2",
            "h3",
            "h4",
            "h5",
            "h6",
            "li",
            "p",
            "table",
            "tr",
        };

    protected override async Task<IHandlerResult> HandleCore(SendingContext context)
    {
        if (context.IsFailed())
            return HandlerResult.Skiped();

        var currentAttempt = context.CurrentAttempt;
        if (currentAttempt == null)
            return HandlerResult.Skiped();

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            context.CancellationToken,
            context.GroupTask?.CancellationToken ?? default
        );
        var result =
            context.TransportResult
            ?? await SubmitAsync(context, currentAttempt.PreparedItem, cancellation.Token);
        context.TransportResult = result;

        if (result.FailureKind == SendFailureKind.SenderAccountPermanent)
            currentAttempt.PreparedItem.SenderAccount.MarkInvalid(result.Message);

        return result switch
        {
            { IsSuccess: true } => HandlerResult.Success(result.Message),
            { FailureKind: SendFailureKind.Cancelled or SendFailureKind.RateLimited }
                => HandlerResult.Skiped(result.Message),
            _ => HandlerResult.Failed(result.Message),
        };
    }

    private async Task<TransportResult> SubmitAsync(
        SendingContext context,
        PreparedSendItem item,
        CancellationToken token
    )
    {
        var batch = context.Batch;
        var transport = sendersManager.GetEmailSender(item.SenderAccount.SendingProtocol);
        if (batch == null)
            return await SendOneAsync(context, item, transport, token);
        var store = context.Provider.GetRequiredService<DeliveryStore>();
        var pending = new Queue<string[]>();
        pending.Enqueue(batch.Addresses);
        var last = TransportResult.Failure(SendFailureKind.LocalData, "没有可投递地址");
        while (pending.TryDequeue(out var addresses))
        {
            batch.Select(addresses);
            await batch.FilterAsync(token);
            if (batch.Addresses.Length == 0)
                continue;
            if (item.SourceItem.AttemptId != null || addresses.Length != batch.Addresses.Length)
            {
                item = await context.GroupTask!.PrepareRemainingAsync(context, item);
                context.CurrentAttempt = context.CurrentAttempt! with { PreparedItem = item };
                if (context.TransportResult is { } error)
                    return error;
            }
            var validation = validator.Validate(item);
            if (!validation.IsValid)
                return TransportResult.Failure(SendFailureKind.LocalData, validation.Message);
            context.ResultPersisted = false;
            last = await SendOneAsync(context, item, transport, token);
            if (
                last.FailureKind
                is SendFailureKind.RecipientBatch
                    or SendFailureKind.RecipientTemporary
                    or SendFailureKind.RecipientPermanent
                    or SendFailureKind.HardBounce
            )
            {
                await HandleRecipientFailureAsync(context, pending, store, last);
                continue;
            }
            if (!last.IsSuccess || pending.Count == 0)
                return last;
            await store.SaveAsync(
                context,
                last,
                new(SendAttemptDisposition.Succeeded, last.Message)
            );
        }
        batch.Select([]);
        return last;
    }

    private async Task<TransportResult> SendOneAsync(
        SendingContext context,
        PreparedSendItem item,
        IEmailTransport transport,
        CancellationToken token
    )
    {
        var sender = item.SenderAccount;
        var resolver = context.Provider.GetRequiredService<Networking.INetworkRouteResolver>();
        var previous = sender.GetRotationTarget(item.SendingSetting.ChangeIpAfterEmailCount);
        var resolved = await resolver.ResolveAsync(
            new(
                new(sender.UserId, sender.Id),
                sender.SendingProtocol,
                sender.Email,
                item.EffectiveProxyId,
                item.AvailableProxyIds,
                previous
            ),
            token
        );
        if (!resolved.IsSuccess || resolved.Route is not { } route)
            return resolved.RetryAtUtc is { } retry
                ? TransportResult.Deferred(retry, resolved.Message)
                : TransportResult.Failure(resolved.FailureKind, resolved.Message);
        var blocked = await admission.AdmitAsync(context, route.EgressKey, token);
        if (blocked != null)
            return blocked;
        MimeMessage message;
        try
        {
            message = await CreateMimeMessageAsync(context, item);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or FormatException
                        or ArgumentException
            )
        {
            return TransportResult.Failure(
                SendFailureKind.LocalData,
                $"构造邮件失败（{ex.GetType().Name}）"
            );
        }
        using var messageLifetime = message;
        if (
            context.Batch != null
            && !await context
                .Provider.GetRequiredService<DeliveryStore>()
                .BeginAsync(
                    context,
                    message.MessageId ?? throw new InvalidDataException("缺少 Message-Id"),
                    token
                )
        )
            return TransportResult.Failure(SendFailureKind.Cancelled, "发件资格已失效");
        if (route.ProxyClient != null)
        {
            if (previous == route.EgressKey)
                await context
                    .Provider.GetRequiredService<Sender.Smtp.ISmtpClientsManager>()
                    .DisposeSmtpClientsAsync(new(sender.UserId, sender.Id));
            sender.RecordRouteAttempt(route.EgressKey, previous != null);
        }
        return await transport.SendAsync(new(sender, route, message, context.SqlContext), token);
    }

    private static async Task HandleRecipientFailureAsync(
        SendingContext context,
        Queue<string[]> pending,
        DeliveryStore store,
        TransportResult result
    )
    {
        var batch = context.Batch!;
        var addresses = batch.Addresses;
        var rejected = RecipientBatch.Normalize(result.RejectedRecipientEmail);
        var item = context.CurrentAttempt!.PreparedItem;
        if (!addresses.Contains(rejected) && addresses.Length > 1)
        {
            if (result.FailureKind == SendFailureKind.RecipientBatch)
            {
                var middle = addresses.Length / 2;
                pending.Enqueue(addresses[..middle]);
                pending.Enqueue(addresses[middle..]);
                await store.SaveAsync(
                    context,
                    result,
                    new(SendAttemptDisposition.Release, result.Message)
                );
            }
            else
                await store.SaveAsync(
                    context,
                    result,
                    new(SendAttemptDisposition.Failed, result.Message)
                );
            return;
        }
        if (addresses.Length == 1)
            rejected = addresses[0];
        batch.Select([rejected]);
        var count = batch
            .Rows.First(row => RecipientBatch.Normalize(row.RecipientEmail) == rejected)
            .TriedCount;
        if (result.FailureKind == SendFailureKind.RecipientBatch)
            result = result with { FailureKind = SendFailureKind.RecipientPermanent };
        await store.SaveAsync(
            context,
            result,
            SendAttemptDecisionPolicy.Decide(result, count, item.MaxRetryCount, null)
        );
        var remaining = addresses.Where(x => x != rejected).ToArray();
        if (remaining.Length > 0)
            pending.Enqueue(remaining);
    }

    private static async Task<MimeMessage> CreateMimeMessageAsync(
        SendingContext context,
        PreparedSendItem item
    )
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(item.SenderAccount.Name, item.SenderAccount.Email));
        message.To.AddRange(
            item.Recipients.Where(x => !string.IsNullOrEmpty(x.Email))
                .Select(x => new MailboxAddress(x.Name, x.Email))
        );
        message.Cc.AddRange(
            item.CC.Where(x => !string.IsNullOrEmpty(x.Email))
                .Select(x => new MailboxAddress(x.Name, x.Email))
        );
        message.Bcc.AddRange(
            item.BCC.Where(x => !string.IsNullOrEmpty(x.Email))
                .Select(x => new MailboxAddress(x.Name, x.Email))
        );
        message.ReplyTo.AddRange(item.ReplyToEmails.Select(x => new MailboxAddress(x, x)));
        message.Subject = item.Subject;
        message.MessageId =
            item.SourceItem.AttemptId != null
            || string.IsNullOrWhiteSpace(item.SourceItem.InternetMessageId)
                ? MimeUtils.GenerateMessageId()
                : item.SourceItem.InternetMessageId;
        item.SourceItem.InternetMessageId = message.MessageId;
        item.SourceItem.InternetMessageIdKey = message.MessageId.Trim().ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(item.SourceItem.InReplyToInternetMessageId))
            message.InReplyTo = item.SourceItem.InReplyToInternetMessageId;
        foreach (var referenceMessageId in item.SourceItem.ReferenceInternetMessageIds)
        {
            if (!string.IsNullOrWhiteSpace(referenceMessageId))
                message.References.Add(referenceMessageId);
        }

        message.Body = CreateMessageBody(item.HtmlBody, item.Attachments);

        var decoratorParams = new EmailDecoratorParams(
            item.SendingSetting,
            item.SourceItem,
            item.Variables,
            item.SenderAccount.SenderAccount,
            item.Subject,
            item.HtmlBody
        );
        return await context
            .Provider.GetRequiredService<MimeMessageDecorateService>()
            .Decorate(decoratorParams, message);
    }

    /// <summary>
    /// 根据最终 HTML 和附件构造规范 MIME 正文。
    /// 有可见文本时同时提供纯文本替代部分，避免接收方将 HTML 邮件识别为替代正文不一致。
    /// </summary>
    internal static MimeEntity CreateMessageBody(
        string htmlBody,
        IReadOnlyList<PreparedSendAttachment> attachments
    )
    {
        ArgumentNullException.ThrowIfNull(htmlBody);
        ArgumentNullException.ThrowIfNull(attachments);

        var bodyBuilder = new BodyBuilder { HtmlBody = htmlBody };
        var plainTextBody = CreatePlainTextAlternative(htmlBody);
        if (!string.IsNullOrWhiteSpace(plainTextBody))
            bodyBuilder.TextBody = plainTextBody;

        foreach (var attachment in attachments)
        {
            bodyBuilder.Attachments.Add(attachment.File.FullName);
            var mimeAttachment = bodyBuilder.Attachments.Last();
            mimeAttachment.ContentType.Name = attachment.FileName;
            mimeAttachment.ContentDisposition?.FileName = attachment.FileName;
        }

        return bodyBuilder.ToMessageBody();
    }

    private static string CreatePlainTextAlternative(string htmlBody)
    {
        var htmlDocument = new HtmlParser().ParseDocument(htmlBody);
        var contentElement = htmlDocument.Body ?? htmlDocument.DocumentElement;
        if (contentElement is null)
            return string.Empty;

        var plainTextBuilder = new StringBuilder();
        AppendPlainText(contentElement, plainTextBuilder);

        var normalizedText = plainTextBuilder.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
        return string.Join(
            Environment.NewLine,
            normalizedText
                .Split('\n')
                .Select(line => WhitespacePattern.Replace(line, " ").Trim())
                .Where(line => !string.IsNullOrEmpty(line))
        );
    }

    /// <summary>
    /// 按 HTML 文档顺序收集可读文本，使纯文本部分与 HTML 正文保持语义一致。
    /// </summary>
    private static void AppendPlainText(INode node, StringBuilder plainTextBuilder)
    {
        if (node is IText textNode)
        {
            plainTextBuilder.Append(textNode.TextContent);
            return;
        }

        if (node is not IElement element)
            return;

        if (IgnoredElementTagNames.Contains(element.LocalName))
            return;

        if (element.LocalName.Equals("br", StringComparison.OrdinalIgnoreCase))
        {
            plainTextBuilder.Append('\n');
            return;
        }

        if (element.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase))
        {
            plainTextBuilder.Append(element.GetAttribute("alt")?.Trim());
            return;
        }

        var isBlockElement = BlockElementTagNames.Contains(element.LocalName);
        if (isBlockElement)
            plainTextBuilder.Append('\n');

        foreach (var childNode in element.ChildNodes)
            AppendPlainText(childNode, plainTextBuilder);

        if (isBlockElement)
            plainTextBuilder.Append('\n');
    }
}
