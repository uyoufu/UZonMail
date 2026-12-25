using Microsoft.EntityFrameworkCore;
using MimeKit;
using UzonMail.CorePlugin.Services.EmailVerification;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>仅处理当前用户已受理批次中同时匹配原始消息 ID 和失败地址的 DSN。</summary>
internal sealed class DeliveryReportProcessor(SqlContext db)
{
    internal async Task ApplyAsync(long userId, MimeMessage message, CancellationToken token)
    {
        if (message.Body is not MultipartReport report || report.ReportType != "delivery-status")
            return;
        var status = report.OfType<MessageDeliveryStatus>().FirstOrDefault();
        if (status == null || status.StatusGroups.Count < 2)
            return;
        var messageId =
            status.StatusGroups[0]["Original-Message-ID"]
            ?? report.OfType<MessagePart>().FirstOrDefault()?.Message?.MessageId;
        var key = messageId?.Trim().Trim('<', '>').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(key))
            return;
        var failures = status.StatusGroups.Skip(1).Select(ExtractFailure).ToLookup(x => x.Email);
        if (failures.Count == 0)
            return;
        var submission = await db
            .SendingSubmissions.AsNoTracking()
            .Where(x => x.Accepted && x.InternetMessageIdKey == key)
            .Join(
                db.SendingItems.Where(x => x.UserId == userId),
                s => s.SendingItemId,
                i => i.Id,
                (s, i) =>
                    new
                    {
                        s.SendingItemId,
                        s.AttemptId,
                        i.SendingGroupId
                    }
            )
            .SingleOrDefaultAsync(token);
        if (submission == null)
            return;
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var rows = await db
            .SendingItemRecipients.Where(x => x.SendingItemId == submission.SendingItemId)
            .ToListAsync(token);
        var rejected = rows.Where(x =>
                x.AttemptId == submission.AttemptId
                && x.DeliveryStatus == RecipientDeliveryStatus.Accepted
                && failures.Contains(RecipientBatch.Normalize(x.RecipientEmail))
            )
            .ToList();
        if (rejected.Count == 0)
            return;
        foreach (var row in rejected)
        {
            row.DeliveryStatus = RecipientDeliveryStatus.Rejected;
            row.Reason = "异步退信";
            row.IsHardBounce = failures[RecipientBatch.Normalize(row.RecipientEmail)]
                .Any(x => x.Hard);
        }
        await SaveAsync(userId, submission.SendingItemId, rows, rejected, token);
        await tx.CommitAsync(token);
        await SendingGroupUpdater.UpdateSendingGroupSentInfo(db, submission.SendingGroupId);
    }

    private async Task SaveAsync(
        long userId,
        long itemId,
        List<SendingItemRecipient> rows,
        List<SendingItemRecipient> rejected,
        CancellationToken token
    )
    {
        var status = RecipientBatch.Status(rows);
        var hardBounce = rows.All(x => x.IsHardBounce);
        await db
            .SendingItems.Where(x =>
                x.Id == itemId
                && x.UserId == userId
                && (
                    x.Status == SendingItemStatus.Success
                    || x.Status == SendingItemStatus.Read
                    || x.Status == SendingItemStatus.PartialSuccess
                )
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(x => x.Status, status)
                        .SetProperty(x => x.IsHardBounce, hardBounce),
                token
            );
        var contacts = rejected
            .Where(x => x.IsHardBounce && x.RecipientContactId > 0)
            .Select(x => x.RecipientContactId)
            .Distinct()
            .ToDictionary(id => id, _ => (string?)"异步退信");
        if (contacts.Count > 0)
            await new RecipientContactFailureGroupService(db).MarkInvalidAsync(
                userId,
                contacts,
                token
            );
        await db.SaveChangesAsync(token);
    }

    private static (string Email, bool Hard) ExtractFailure(HeaderList group)
    {
        var status = group["Status"]?.Trim();
        var address = group["Final-Recipient"]?.Split(';', 2);
        if (
            group["Action"]?.Trim().Equals("failed", StringComparison.OrdinalIgnoreCase) != true
            || status?.StartsWith("5.", StringComparison.Ordinal) != true
            || address is not { Length: 2 }
            || !address[0].Trim().Equals("rfc822", StringComparison.OrdinalIgnoreCase)
        )
            return (string.Empty, false);
        return (RecipientBatch.Normalize(address[1]), status is "5.1.1" or "5.1.3" or "5.1.6");
    }
}
