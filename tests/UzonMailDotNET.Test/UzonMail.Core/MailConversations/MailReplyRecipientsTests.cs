using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.MailConversations;

[TestClass]
public sealed class MailReplyRecipientsTests
{
    private const string OwnEmail = "me@example.test";
    private const string Sender = "sender@example.test";
    private const string ReplyTo = "reply@example.test";
    private const string Copy = "copy@example.test";

    [TestMethod]
    public void IncomingReplyUsesCurrentPublicAddressesAndMatchesSendRecipients()
    {
        var message = new MailConversationMessage
        {
            IncomingMailMessage = new()
            {
                Addresses =
                [
                    Address(IncomingMailAddressType.ReplyTo, "later@example.test", 1),
                    Address(IncomingMailAddressType.ReplyTo, ReplyTo),
                    Address(IncomingMailAddressType.From, Sender),
                    Address(IncomingMailAddressType.To, OwnEmail),
                    Address(IncomingMailAddressType.To, ReplyTo.ToUpperInvariant(), 1),
                    Address(IncomingMailAddressType.Cc, Copy),
                    Address(IncomingMailAddressType.Bcc, "hidden@example.test")
                ]
            }
        };

        var options = MailReplyRecipients.Resolve(message, OwnEmail);
        CollectionAssert.AreEqual(new[] { ReplyTo }, options.Reply.Select(x => x.Email).ToArray());
        CollectionAssert.AreEqual(
            new[] { ReplyTo, Copy },
            options.ReplyAll.Select(x => x.Email).ToArray()
        );
        foreach (var mode in Enum.GetValues<MailReplyMode>())
        {
            var preview = mode == MailReplyMode.Reply ? options.Reply : options.ReplyAll;
            var send = MailConversationSendService.ResolveInboxRecipients(message, OwnEmail, mode);
            CollectionAssert.AreEqual(
                preview.Select(x => x.Email).ToArray(),
                send.Select(x => x.Email).ToArray()
            );
        }
    }

    [TestMethod]
    public void IncomingReplyFallsBackToFromAndRequiresAnExternalReplyAddress()
    {
        var incoming = new IncomingMailMessage
        {
            Addresses =
            [
                Address(IncomingMailAddressType.From, Sender),
                Address(IncomingMailAddressType.To, OwnEmail)
            ]
        };
        var message = new MailConversationMessage { IncomingMailMessage = incoming };
        Assert.AreEqual(
            Sender,
            MailReplyRecipients.Resolve(message, OwnEmail).Reply.Single().Email
        );

        incoming.Addresses = [Address(IncomingMailAddressType.To, Copy)];
        var options = MailReplyRecipients.Resolve(message, OwnEmail);
        Assert.HasCount(0, options.Reply);
        Assert.HasCount(0, options.ReplyAll);
    }

    [TestMethod]
    public void OutgoingFollowUpUsesTheOriginalToAndCcForEitherMode()
    {
        var message = new MailConversationMessage
        {
            SendingItem = new()
            {
                Recipients = [new() { Email = Sender }, new() { Email = OwnEmail }],
                CC = [new() { Email = Copy }, new() { Email = Sender.ToUpperInvariant() }],
                BCC = [new() { Email = "hidden@example.test" }]
            }
        };
        var options = MailReplyRecipients.Resolve(message, OwnEmail);
        CollectionAssert.AreEqual(
            new[] { Sender, Copy },
            options.Reply.Select(x => x.Email).ToArray()
        );
        CollectionAssert.AreEqual(
            new[] { Sender, Copy },
            options.ReplyAll.Select(x => x.Email).ToArray()
        );
    }

    [TestMethod]
    public async Task PreviewChecksBothOwnerAndConversation()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var user = SendCoreTestEntityFactory.CreateUser(42, 1);
        db.Users.Add(user);
        var group = new EmailGroup
        {
            UserId = user.Id,
            Category = EmailGroupCategory.EmailAccount,
            Name = "Inbox"
        };
        db.Add(group);
        var account = new EmailAccount
        {
            UserId = user.Id,
            Email = OwnEmail,
            EmailGroup = group
        };
        var source = new MailConversation
        {
            UserId = user.Id,
            EmailAccount = account,
            ParticipantSetKey = "source"
        };
        var other = new MailConversation
        {
            UserId = user.Id,
            EmailAccount = account,
            ParticipantSetKey = "other"
        };
        db.MailConversations.AddRange(source, other);
        var message = new MailConversationMessage
        {
            MailConversation = source,
            SourceKey = "incoming:1"
        };
        db.MailConversationMessages.Add(message);
        await db.SaveChangesAsync();
        var service = new MailConversationSendService(db, null!, null!);

        Assert.HasCount(
            0,
            (await service.GetReplyRecipientsAsync(user.Id, source.Id, message.Id)).Reply
        );
        await Assert.ThrowsExactlyAsync<KnownException>(
            () => service.GetReplyRecipientsAsync(99, source.Id, message.Id)
        );
        await Assert.ThrowsExactlyAsync<KnownException>(
            () => service.GetReplyRecipientsAsync(user.Id, other.Id, message.Id)
        );
    }

    [TestMethod]
    public void SendingRejectsSplitOrReducedRecipientLists()
    {
        var recipients = new HashSet<string>([Sender, Copy], StringComparer.OrdinalIgnoreCase);
        var first = new SendingItem { Recipients = [new() { Email = Sender }] };
        var second = new SendingItem { Recipients = [new() { Email = Copy }] };
        StringAssert.Contains(
            Assert
                .ThrowsExactly<KnownException>(
                    () =>
                        SendingGroupCreationService.ValidateConversationReplyItems(
                            recipients,
                            [first, second]
                        )
                )
                .Message,
            "合并发送上限"
        );
        Assert.ThrowsExactly<KnownException>(
            () => SendingGroupCreationService.ValidateConversationReplyItems(recipients, [first])
        );
        first.Recipients.Add(new() { Email = Copy });
        SendingGroupCreationService.ValidateConversationReplyItems(recipients, [first]);
    }

    private static IncomingMailAddress Address(
        IncomingMailAddressType type,
        string email,
        int position = 0
    ) =>
        new()
        {
            AddressType = type,
            Email = email,
            Position = position
        };
}
