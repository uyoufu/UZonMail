using MailKit;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.SignalRHubs.Notify;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>Persists a mailbox summary and its location into the inbox within the caller's transaction.</summary>
public sealed class ImapMailboxMessageWriter(
    SqlContext db,
    IMailConversationIngestionService ingestion
) : IScopedService
{
    internal async Task<(bool Created, InboxArrival? Arrival)> UpsertMessageAsync(
        ReceivingAccount receivingAccount,
        ImapMailbox localMailbox,
        ImapMailboxSpecialUse specialUse,
        long uidValidity,
        IMessageSummary summary,
        CancellationToken cancellationToken
    )
    {
        var uid = Convert.ToInt64(summary.UniqueId.Id);
        var location = await db
            .IncomingMailLocations.Include(x => x.IncomingMailMessage)
            .FirstOrDefaultAsync(
                x =>
                    x.ImapMailboxId == localMailbox.Id
                    && x.UidValidity == uidValidity
                    && x.Uid == uid,
                cancellationToken
            );
        if (location is not null)
        {
            location.Flags = ConvertFlags(summary.Flags);
            location.IsPresentOnServer = true;
            location.LastSynchronizedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return (false, null);
        }

        var messageIdKey = NormalizeMessageId(summary.Envelope?.MessageId);
        var message = messageIdKey is null
            ? null
            : await db.IncomingMailMessages.FirstOrDefaultAsync(
                x =>
                    x.ReceivingAccountId == receivingAccount.Id
                    && x.InternetMessageIdKey == messageIdKey,
                cancellationToken
            );
        var wasCreated = message is null;
        if (message is null)
        {
            message = new IncomingMailMessage
            {
                ReceivingAccountId = receivingAccount.Id,
                Direction =
                    specialUse == ImapMailboxSpecialUse.Sent
                        ? MailMessageDirection.Outgoing
                        : MailMessageDirection.Incoming,
                InternetMessageId = summary.Envelope?.MessageId,
                InternetMessageIdKey = messageIdKey,
                Subject = summary.Envelope?.Subject,
                SentAtUtc = summary.Envelope?.Date?.UtcDateTime,
                ReceivedAtUtc = summary.InternalDate?.UtcDateTime ?? DateTime.UtcNow,
                Size = summary.Size ?? 0,
                BodyContentStatus = IncomingMailBodyContentStatus.NotRequested,
            };
            if (message.Direction == MailMessageDirection.Outgoing && messageIdKey is not null)
            {
                message.SendingItemId = await db
                    .SendingItems.Where(x => x.InternetMessageIdKey == messageIdKey)
                    .Select(x => (long?)x.Id)
                    .FirstOrDefaultAsync(cancellationToken);
            }
            db.IncomingMailMessages.Add(message);
            AddAddresses(message, summary.Envelope);
            AddReferences(message, summary.Envelope?.InReplyTo, summary.References);
            await db.SaveChangesAsync(cancellationToken);
        }

        db.IncomingMailLocations.Add(
            new IncomingMailLocation
            {
                ReceivingAccountId = receivingAccount.Id,
                IncomingMailMessageId = message.Id,
                ImapMailboxId = localMailbox.Id,
                UidValidity = uidValidity,
                Uid = uid,
                Flags = ConvertFlags(summary.Flags),
                IsPresentOnServer = true,
                FirstSeenAtUtc = DateTime.UtcNow,
                LastSynchronizedAtUtc = DateTime.UtcNow,
            }
        );
        await db.SaveChangesAsync(cancellationToken);
        var arrival = await ingestion.IngestAsync(message.Id, cancellationToken);
        return (wasCreated, arrival);
    }

    private static void AddAddresses(IncomingMailMessage message, Envelope? envelope)
    {
        if (envelope is null)
            return;
        AddAddressList(message, envelope.From, IncomingMailAddressType.From);
        AddAddressList(message, envelope.Sender, IncomingMailAddressType.Sender);
        AddAddressList(message, envelope.ReplyTo, IncomingMailAddressType.ReplyTo);
        AddAddressList(message, envelope.To, IncomingMailAddressType.To);
        AddAddressList(message, envelope.Cc, IncomingMailAddressType.Cc);
        AddAddressList(message, envelope.Bcc, IncomingMailAddressType.Bcc);
    }

    private static void AddAddressList(
        IncomingMailMessage message,
        InternetAddressList? addresses,
        IncomingMailAddressType addressType
    )
    {
        if (addresses is null)
            return;
        var position = 0;
        foreach (var mailboxAddress in addresses.Mailboxes)
        {
            message.Addresses.Add(
                new IncomingMailAddress
                {
                    AddressType = addressType,
                    Email = mailboxAddress.Address,
                    DisplayName = mailboxAddress.Name,
                    Position = position++,
                }
            );
        }
    }

    private static void AddReferences(
        IncomingMailMessage message,
        string? inReplyTo,
        MessageIdList? references
    )
    {
        if (!string.IsNullOrWhiteSpace(inReplyTo))
        {
            message.References.Add(
                new IncomingMailReference
                {
                    ReferenceType = IncomingMailReferenceType.InReplyTo,
                    InternetMessageId = inReplyTo,
                    Position = 0,
                }
            );
        }
        if (references is null)
            return;
        var position = 0;
        foreach (var reference in references)
        {
            message.References.Add(
                new IncomingMailReference
                {
                    ReferenceType = IncomingMailReferenceType.References,
                    InternetMessageId = reference,
                    Position = position++,
                }
            );
        }
    }

    private static ImapMessageFlags ConvertFlags(MessageFlags? flags)
    {
        var source = flags ?? MessageFlags.None;
        var result = ImapMessageFlags.None;
        if (source.HasFlag(MessageFlags.Seen))
            result |= ImapMessageFlags.Seen;
        if (source.HasFlag(MessageFlags.Answered))
            result |= ImapMessageFlags.Answered;
        if (source.HasFlag(MessageFlags.Flagged))
            result |= ImapMessageFlags.Flagged;
        if (source.HasFlag(MessageFlags.Draft))
            result |= ImapMessageFlags.Draft;
        if (source.HasFlag(MessageFlags.Deleted))
            result |= ImapMessageFlags.Deleted;
        if (source.HasFlag(MessageFlags.Recent))
            result |= ImapMessageFlags.Recent;
        return result;
    }

    private static string? NormalizeMessageId(string? messageId) =>
        string.IsNullOrWhiteSpace(messageId) ? null : messageId.Trim().ToLowerInvariant();
}
