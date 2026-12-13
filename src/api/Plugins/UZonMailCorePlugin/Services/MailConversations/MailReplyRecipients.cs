using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.MailConversations;

namespace UzonMail.CorePlugin.Services.MailConversations;

/// <summary>Resolves both inbox reply options from the source message's public addresses.</summary>
internal static class MailReplyRecipients
{
    public static MailReplyRecipientsDto Resolve(MailConversationMessage? message, string ownEmail)
    {
        if (message?.IncomingMailMessage is { } incoming)
        {
            var addresses = incoming.Addresses.OrderBy(x => x.Position).ToList();
            var reply = PublicAddresses(addresses, IncomingMailAddressType.ReplyTo, ownEmail)
                .Concat(PublicAddresses(addresses, IncomingMailAddressType.From, ownEmail))
                .FirstOrDefault();
            if (reply is null)
                return new([], []);

            var replyAll = new[] { reply }
                .Concat(PublicAddresses(addresses, IncomingMailAddressType.To, ownEmail))
                .Concat(PublicAddresses(addresses, IncomingMailAddressType.Cc, ownEmail));
            return new([reply], DistinctAddresses(replyAll));
        }

        var sending = message?.SendingItem;
        var outgoing = DistinctAddresses(
            (sending?.Recipients ?? [])
                .Concat(sending?.CC ?? [])
                .Where(x => IsExternal(x.Email, ownEmail))
                .Select(x => new MailAddressDto(x.Email.Trim(), x.Name))
        );
        return new(outgoing, outgoing);
    }

    private static IEnumerable<MailAddressDto> PublicAddresses(
        IEnumerable<IncomingMailAddress> addresses,
        IncomingMailAddressType type,
        string ownEmail
    ) =>
        addresses
            .Where(x => x.AddressType == type && IsExternal(x.Email, ownEmail))
            .Select(x => new MailAddressDto(x.Email.Trim(), x.DisplayName));

    private static bool IsExternal(string email, string ownEmail) =>
        !string.IsNullOrWhiteSpace(email)
        && !string.Equals(email.Trim(), ownEmail.Trim(), StringComparison.OrdinalIgnoreCase);

    private static MailAddressDto[] DistinctAddresses(IEnumerable<MailAddressDto> addresses) =>
        addresses.DistinctBy(x => x.Email, StringComparer.OrdinalIgnoreCase).ToArray();
}
