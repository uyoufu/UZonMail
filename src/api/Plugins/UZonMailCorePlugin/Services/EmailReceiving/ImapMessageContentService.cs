using MailKit;
using MailKit.Net.Imap;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Resources.Langs;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>
/// 在用户实际查看时下载正文或附件，避免初次同步被大邮件阻塞。
/// </summary>
public sealed class ImapMessageContentService(
    SqlContext db,
    ICredentialProtector credentialProtector
) : IImapMessageContentService, IScopedService<IImapMessageContentService>, IScopedService
{
    public async Task EnsureBodyAsync(
        long userId,
        long mailboxMessageId,
        CancellationToken cancellationToken = default
    )
    {
        var mailboxMessage = await GetOwnedMessageAsync(
            userId,
            mailboxMessageId,
            cancellationToken
        );
        if (
            mailboxMessage.BodyContentStatus == IncomingMailBodyContentStatus.Available
            && mailboxMessage.BodyExpiresAtUtc > DateTime.UtcNow
        )
            return;

        var markSeen = mailboxMessage.Direction == MailMessageDirection.Incoming;
        var mimeMessage =
            await ReadMessageAsync<MimeMessage>(
                mailboxMessage,
                markSeen ? FolderAccess.ReadWrite : FolderAccess.ReadOnly,
                async (folder, uid, location, ct) =>
                {
                    var mime = await folder.GetMessageAsync(uid, ct);
                    if (markSeen)
                        await MarkSeenAsync(folder, uid, location, ct);
                    return mime;
                },
                cancellationToken
            ) ?? throw RemoteMessageUnavailable();

        await new DeliveryReportProcessor(db).ApplyAsync(userId, mimeMessage, cancellationToken);
        var cachedAt = DateTime.UtcNow;
        mailboxMessage.CachedHtmlBody = mimeMessage.HtmlBody;
        mailboxMessage.CachedTextBody = mimeMessage.TextBody;
        mailboxMessage.BodyCachedAtUtc = cachedAt;
        mailboxMessage.BodyExpiresAtUtc = cachedAt.AddDays(
            mailboxMessage.ReceivingAccount.ContentRetentionDays
        );
        mailboxMessage.BodyContentStatus = IncomingMailBodyContentStatus.Available;
        ReplaceAttachmentMetadata(mailboxMessage, mimeMessage);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<MailboxAttachmentContent> GetAttachmentAsync(
        long userId,
        long mailboxMessageId,
        long mimePartId,
        CancellationToken cancellationToken = default
    )
    {
        var mailboxMessage = await GetOwnedMessageAsync(
            userId,
            mailboxMessageId,
            cancellationToken
        );
        var mimePart =
            mailboxMessage.MimeParts.FirstOrDefault(x =>
                x.Id == mimePartId && x.PartKind == IncomingMailMimePartKind.Attachment
            ) ?? throw new KnownException("邮件附件不存在");
        if (!TryParseAttachmentIndex(mimePart.MimePartPath, out var attachmentIndex))
            throw new KnownException("邮件附件索引无效");

        var mimeMessage =
            await ReadMessageAsync<MimeMessage>(
                mailboxMessage,
                FolderAccess.ReadOnly,
                async (folder, uid, _, ct) => await folder.GetMessageAsync(uid, ct),
                cancellationToken
            ) ?? throw RemoteMessageUnavailable();
        var attachment =
            mimeMessage.Attachments.ElementAtOrDefault(attachmentIndex)
            ?? throw new KnownException("远端邮件附件不存在");
        return await DecodeAttachmentAsync(
            attachment,
            mimePart,
            attachmentIndex,
            cancellationToken
        );
    }

    private static async Task<MailboxAttachmentContent> DecodeAttachmentAsync(
        MimeEntity attachment,
        IncomingMailMimePart mimePart,
        int attachmentIndex,
        CancellationToken cancellationToken
    )
    {
        var stream = new MemoryStream();
        try
        {
            if (attachment is MessagePart messagePart && messagePart.Message is not null)
                await messagePart.Message.WriteToAsync(stream, cancellationToken);
            else if (attachment is MimePart binaryPart)
            {
                if (binaryPart.Content is null)
                    throw new KnownException("邮件附件内容为空");
                await binaryPart.Content.DecodeToAsync(stream, cancellationToken);
            }
            else
                throw new KnownException("不支持的邮件附件类型");
            stream.Position = 0;
            var fileName = mimePart.FileName ?? $"attachment-{attachmentIndex + 1}";
            var contentType = mimePart.MediaType ?? "application/octet-stream";
            return new MailboxAttachmentContent(fileName, contentType, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 读取邮件原始头中的展示元数据，不缓存正文或改变邮件已读状态。
    /// </summary>
    public async Task<MailboxMessageHeaderMetadata?> GetMetadataAsync(
        long userId,
        long mailboxMessageId,
        CancellationToken cancellationToken = default
    )
    {
        var mailboxMessage = await GetOwnedMessageAsync(
            userId,
            mailboxMessageId,
            cancellationToken
        );
        var summary = await ReadMessageAsync<IMessageSummary>(
            mailboxMessage,
            FolderAccess.ReadOnly,
            async (folder, uid, _, ct) =>
                (
                    await folder.FetchAsync(
                        [uid],
                        MessageSummaryItems.UniqueId
                            | MessageSummaryItems.Envelope
                            | MessageSummaryItems.Headers,
                        ct
                    )
                ).FirstOrDefault(x => x.UniqueId == uid),
            cancellationToken
        );
        if (summary is null)
            return null;
        var declaredSentAt = summary.Envelope?.Date;
        var receivedHeaders =
            summary
                .Headers?.Where(x => x.Field.Equals("Received", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Value)
                .ToList() ?? [];
        return new MailboxMessageHeaderMetadata(declaredSentAt, receivedHeaders);
    }

    private async Task<T?> ReadMessageAsync<T>(
        IncomingMailMessage message,
        FolderAccess access,
        Func<IMailFolder, UniqueId, IncomingMailLocation?, CancellationToken, Task<T?>> read,
        CancellationToken ct
    )
        where T : class
    {
        var messageId = (message.InternetMessageIdKey ?? message.InternetMessageId)?.Trim();
        if (
            string.IsNullOrWhiteSpace(messageId) && !message.Locations.Any(x => x.IsPresentOnServer)
        )
            return null;

        using var client = await ConnectAsync(message.ReceivingAccountId, ct);
        var known = await ImapMessageLookup.ReadKnownAsync(
            client,
            message.Locations,
            access,
            read,
            ct
        );
        if (known is not null || string.IsNullOrWhiteSpace(messageId))
            return known;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var names = await db
                .ImapMailboxes.Where(x =>
                    x.ReceivingAccountId == message.ReceivingAccountId && x.IsSynchronizationEnabled
                )
                .OrderBy(x => x.Id)
                .Select(x => x.RemoteFullName)
                .AsNoTracking()
                .ToListAsync(timeout.Token);
            return await ImapMessageLookup.RecoverAsync(
                client,
                names,
                messageId,
                access,
                read,
                timeout.Token
            );
        }
        catch (OperationCanceledException)
            when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new KnownException(new LocalizedApiError(ApiErrorKey.RequestFailed))
            {
                Code = StatusCodes.Status504GatewayTimeout,
            };
        }
    }

    private static KnownException RemoteMessageUnavailable() =>
        new(new LocalizedApiError(ApiErrorKey.RemoteMailMessageUnavailable))
        {
            Code = StatusCodes.Status404NotFound,
        };

    private async Task<IncomingMailMessage> GetOwnedMessageAsync(
        long userId,
        long mailboxMessageId,
        CancellationToken cancellationToken
    ) =>
        await db
            .IncomingMailMessages.Include(x => x.ReceivingAccount)
            .ThenInclude(x => x.EmailAccount)
            .Include(x => x.Locations)
            .ThenInclude(x => x.ImapMailbox)
            .Include(x => x.MimeParts)
            .FirstOrDefaultAsync(
                x => x.Id == mailboxMessageId && x.ReceivingAccount.EmailAccount.UserId == userId,
                cancellationToken
            ) ?? throw new KnownException("邮件不存在");

    public async Task MoveToTrashAsync(
        long userId,
        long mailboxMessageId,
        CancellationToken cancellationToken
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var message = await GetOwnedMessageAsync(userId, mailboxMessageId, ct);
        while (message.Locations.Any(x => x.IsPresentOnServer))
        {
            using var connection = await OpenMessageAsync(message, true, ct);
            await connection.MoveToTrashAsync(ct);
            connection.Location.IsPresentOnServer = false;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<OpenedImapMessage> OpenMessageAsync(
        IncomingMailMessage mailboxMessage,
        bool writeAccess,
        CancellationToken cancellationToken
    )
    {
        var location =
            mailboxMessage
                .Locations.Where(x => x.IsPresentOnServer)
                .OrderByDescending(x => x.LastSynchronizedAtUtc)
                .FirstOrDefault() ?? throw new KnownException("邮件已不在远端邮箱中");
        var client = await ConnectAsync(mailboxMessage.ReceivingAccountId, cancellationToken);
        try
        {
            var folder = await client.GetFolderAsync(
                location.ImapMailbox.RemoteFullName,
                cancellationToken
            );
            await folder.OpenAsync(
                writeAccess ? FolderAccess.ReadWrite : FolderAccess.ReadOnly,
                cancellationToken
            );
            return new OpenedImapMessage(
                client,
                folder,
                new UniqueId((uint)location.Uid),
                location
            );
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task<ImapClient> ConnectAsync(
        long receivingAccountId,
        CancellationToken cancellationToken
    )
    {
        var credential =
            await db
                .ReceivingAccountImapCredentials.AsNoTracking()
                .Select(x => new
                {
                    x.ReceivingAccountId,
                    x.Host,
                    x.Port,
                    x.ConnectionSecurity,
                    x.LoginName,
                    x.EncryptedPassword,
                    x.EncryptionKeyVersion,
                    AccountEmail = x.ReceivingAccount.EmailAccount.Email
                })
                .FirstOrDefaultAsync(
                    x => x.ReceivingAccountId == receivingAccountId,
                    cancellationToken
                ) ?? throw new KnownException("IMAP 凭据未配置");
        if (
            string.IsNullOrWhiteSpace(credential.EncryptedPassword)
            || string.IsNullOrWhiteSpace(credential.EncryptionKeyVersion)
        )
            throw new KnownException("IMAP 凭据不完整");

        var client = new ImapClient();
        try
        {
            await client.ConnectAsync(
                credential.Host,
                credential.Port,
                credential.ConnectionSecurity.ToMailKitSecureSocketOptions(),
                cancellationToken
            );
            var password = credentialProtector.Unprotect(
                credential.EncryptedPassword,
                credential.EncryptionKeyVersion
            );
            await client.AuthenticateAsync(
                ProtocolAuthentication.ResolveLoginName(
                    credential.LoginName,
                    credential.AccountEmail
                ),
                password,
                cancellationToken
            );
            await ImapClientIdentification.IdentifyAsync(client, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private void ReplaceAttachmentMetadata(
        IncomingMailMessage mailboxMessage,
        MimeMessage mimeMessage
    )
    {
        var existingParts = mailboxMessage.MimeParts.ToDictionary(x => x.MimePartPath);
        var retainedPaths = new HashSet<string>(StringComparer.Ordinal);
        var attachmentIndex = 0;
        foreach (var attachment in mimeMessage.Attachments)
        {
            var mimePartPath = $"attachment:{attachmentIndex++}";
            var contentType = attachment.ContentType;
            var fileName = attachment.ContentDisposition?.FileName ?? contentType.Name;
            retainedPaths.Add(mimePartPath);
            if (!existingParts.TryGetValue(mimePartPath, out var mimePart))
            {
                mimePart = new IncomingMailMimePart
                {
                    IncomingMailMessageId = mailboxMessage.Id,
                    MimePartPath = mimePartPath,
                };
                db.IncomingMailMimeParts.Add(mimePart);
            }
            mimePart.IsDeleted = false;
            mimePart.PartKind = IncomingMailMimePartKind.Attachment;
            mimePart.ContentDisposition = IncomingMailContentDisposition.Attachment;
            mimePart.FileName = fileName;
            mimePart.MediaType = contentType.MimeType;
            mimePart.FetchStatus = IncomingMailMimePartFetchStatus.NotDownloaded;
            mimePart.ExpiresAtUtc = mailboxMessage.BodyExpiresAtUtc;
        }
        foreach (var existingPart in mailboxMessage.MimeParts)
            existingPart.IsDeleted = !retainedPaths.Contains(existingPart.MimePartPath);
        mailboxMessage.AttachmentCount = attachmentIndex;
    }

    private static async Task MarkSeenAsync(
        IMailFolder folder,
        UniqueId uid,
        IncomingMailLocation? location,
        CancellationToken cancellationToken
    )
    {
        if (folder.Access != FolderAccess.ReadWrite || folder.UidValidity != uid.Validity)
            return;
        try
        {
            await folder.AddFlagsAsync(uid, MessageFlags.Seen, true, cancellationToken);
            if (location is not null)
                location.Flags |= ImapMessageFlags.Seen;
        }
        catch (MessageNotFoundException)
        {
            // The message can be expunged after the full body was downloaded.
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static bool TryParseAttachmentIndex(string mimePartPath, out int attachmentIndex)
    {
        const string prefix = "attachment:";
        attachmentIndex = -1;
        return mimePartPath.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(mimePartPath[prefix.Length..], out attachmentIndex)
            && attachmentIndex >= 0;
    }

    private sealed class OpenedImapMessage(
        ImapClient client,
        IMailFolder folder,
        UniqueId uniqueId,
        IncomingMailLocation location
    ) : IDisposable
    {
        public IMailFolder Folder { get; } = folder;
        public UniqueId UniqueId { get; } = uniqueId;
        public IncomingMailLocation Location { get; } = location;

        public async Task MoveToTrashAsync(CancellationToken ct)
        {
            if (Folder.UidValidity != Location.UidValidity || !UniqueId.IsValid)
                throw new KnownException("服务器邮件标识已变更，请重新同步");
            if (!client.Capabilities.HasFlag(ImapCapabilities.Move))
                throw new KnownException("服务器不支持移动单封邮件");
            IMailFolder? trash;
            try
            {
                trash = client.GetFolder(SpecialFolder.Trash);
            }
            catch (FolderNotFoundException)
            {
                throw new KnownException("服务器未提供废纸篓");
            }
            if (trash is null || trash.FullName == Folder.FullName)
                throw new KnownException("服务器未提供可用的废纸篓");
            await Folder.MoveToAsync([UniqueId], trash, ct);
        }

        public void Dispose()
        {
            client.Dispose();
        }
    }
}
