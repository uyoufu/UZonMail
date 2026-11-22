using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

public sealed class InboxAddressService(SqlContext db) : IScopedService
{
    public async Task<List<InboxAddressDto>> SearchAsync(
        long userId,
        string? text,
        int skip,
        CancellationToken ct
    )
    {
        var filter = (text ?? "").Trim().ToLowerInvariant();
        if (filter.Length is 0 or > 320)
            return [];

        var contacts = db.MailContacts.AsNoTracking().Where(x => x.UserId == userId);
        var accounts = db.EmailAccounts.AsNoTracking().Where(x => x.UserId == userId);
        var recipients = db.RecipientContacts.AsNoTracking().Where(x => x.UserId == userId);
        var matches = contacts
            .Where(x =>
                x.NormalizedEmail.Contains(filter)
                || (x.DisplayName != null && x.DisplayName.ToLower().Contains(filter))
                || x.Tags.Any(t => t.MailTag.NormalizedName.Contains(filter))
            )
            .Select(x => x.NormalizedEmail)
            .Union(
                accounts
                    .Where(x =>
                        x.NormalizedEmail.Contains(filter)
                        || (x.Name != null && x.Name.ToLower().Contains(filter))
                    )
                    .Select(x => x.NormalizedEmail)
            )
            .Union(
                recipients
                    .Where(x =>
                        x.NormalizedEmail.Contains(filter)
                        || (x.Name != null && x.Name.ToLower().Contains(filter))
                    )
                    .Select(x => x.NormalizedEmail)
            );

        var keys = await matches.OrderBy(x => x).Skip(Math.Max(0, skip)).Take(25).ToListAsync(ct);
        var details = await contacts
            .Where(x => keys.Contains(x.NormalizedEmail))
            .Select(x => new
            {
                x.Id,
                x.NormalizedEmail,
                x.DisplayName,
                Tags = x
                    .Tags.Select(t => new MailTagDto(
                        t.MailTag.Id,
                        t.MailTag.Name,
                        t.MailTag.Color,
                        t.MailTag.Icon,
                        t.MailTag.DisplayMode
                    ))
                    .ToList()
            })
            .ToDictionaryAsync(x => x.NormalizedEmail, ct);
        var accountNames = await accounts
            .Where(x => keys.Contains(x.NormalizedEmail))
            .ToDictionaryAsync(x => x.NormalizedEmail, x => x.Name, ct);
        var recipientNames = await recipients
            .Where(x => keys.Contains(x.NormalizedEmail))
            .ToDictionaryAsync(x => x.NormalizedEmail, x => x.Name, ct);
        return keys.Select(key =>
                details.TryGetValue(key, out var contact)
                    ? new InboxAddressDto(key, contact.DisplayName, contact.Id, contact.Tags)
                    : new InboxAddressDto(
                        key,
                        accountNames.GetValueOrDefault(key)
                            ?? recipientNames.GetValueOrDefault(key),
                        null,
                        []
                    )
            )
            .ToList();
    }

    public Task<List<InboxSenderDto>> GetSendersAsync(long userId, CancellationToken ct) =>
        db
            .EmailAccounts.AsNoTracking()
            .Where(x =>
                x.UserId == userId
                && x.SenderAccount != null
                && x.SenderAccount.Status == SenderAccountStatus.Valid
            )
            .OrderBy(x => x.Email)
            .Select(x => new InboxSenderDto(x.Id, x.Email, x.Name))
            .ToListAsync(ct);
}
