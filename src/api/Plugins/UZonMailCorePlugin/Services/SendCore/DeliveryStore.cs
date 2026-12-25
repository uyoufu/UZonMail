using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore;

using UzonMail.CorePlugin.Services.EmailVerification;
using UzonMail.CorePlugin.Services.SendCore.Contexts;

/// <summary>以提交编号为写入条件，防止迟到的结果覆盖新的尝试。</summary>
public sealed class DeliveryStore(
    SqlContext db,
    TimeProvider clock,
    RecipientContactFailureGroupService failures
) : IScopedService
{
    public async Task<bool> BeginAsync(
        SendingContext context,
        string messageId,
        CancellationToken token
    )
    {
        var attempt = context.CurrentAttempt!;
        var batch = context.Batch!;
        if (!context.GroupTask!.HasLease(attempt.Lease))
            return false;
        var id = Guid.CreateVersion7();
        var now = clock.GetUtcNow().UtcDateTime;
        var source = attempt.PreparedItem.SourceItem;
        var key = messageId.Trim().ToLowerInvariant();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var changed = await db
            .SendingItems.Where(x =>
                x.Id == source.Id
                && x.UserId == source.UserId
                && x.Status == SendingItemStatus.Pending
                && x.AttemptId == source.AttemptId
                && x.SendingGroup.Status == SendingGroupStatus.Sending
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.Status, SendingItemStatus.Sending)
                        .SetProperty(x => x.AttemptId, id)
                        .SetProperty(x => x.SubmittedAtUtc, now)
                        .SetProperty(
                            x => x.ActualSenderAccountId,
                            attempt.PreparedItem.SenderAccount.Id
                        )
                        .SetProperty(x => x.InternetMessageId, messageId)
                        .SetProperty(x => x.InternetMessageIdKey, key)
                        .SetProperty(x => x.RetryAtUtc, (DateTime?)null),
                token
            );
        if (changed != 1)
            return false;
        foreach (
            var row in batch.Rows.Where(x =>
                batch.Addresses.Contains(RecipientBatch.Normalize(x.RecipientEmail))
            )
        )
        {
            row.AttemptId = id;
            row.DeliveryStatus = RecipientDeliveryStatus.Submitting;
        }
        var submission = new SendingSubmission
        {
            ObjectId = source.UnsubscribeToken ?? Sigin.ObjectId.ObjectId.NewObjectId().ToString(),
            AttemptId = id,
            InternetMessageIdKey = key,
            SendingItemId = source.Id,
            Recipients = string.Join(",", batch.Addresses)
        };
        db.SendingSubmissions.Add(submission);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        source.AttemptId = id;
        source.Status = SendingItemStatus.Sending;
        context.Submission = submission;
        return true;
    }

    /// <summary>只重试数据库结算。提交结果无法持久化时保留原尝试并转人工核对。</summary>
    public async Task SaveAsync(
        SendingContext context,
        TransportResult result,
        SendAttemptDecision decision
    )
    {
        for (var retry = 0; ; retry++)
        {
            try
            {
                await SaveOnceAsync(context, result, decision);
                return;
            }
            catch (Exception ex)
                when (ex is DbUpdateException or System.Data.Common.DbException or TimeoutException)
            {
                if (retry < 2 && ex is not DbUpdateConcurrencyException)
                {
                    await Task.Delay(200 * (retry + 1));
                    continue;
                }
                if (context.Submission is not { } submission)
                    throw;
                await MarkUncertainAsync(context, submission.AttemptId, ex);
                throw;
            }
        }
    }

    private async Task MarkUncertainAsync(SendingContext context, Guid attemptId, Exception error)
    {
        var item = context.CurrentAttempt!.PreparedItem.SourceItem;
        var reason = $"发件结果写入失败（{error.GetType().Name}），等待确认";
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db
            .SendingItems.Where(x =>
                x.Id == item.Id
                && x.UserId == item.UserId
                && x.AttemptId == attemptId
                && x.Status == SendingItemStatus.Sending
            )
            .ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.Status, SendingItemStatus.AwaitingConfirmation)
                    .SetProperty(x => x.SendResult, reason)
            );
        if (changed != 1)
            return;
        await db
            .SendingSubmissions.Where(x => x.AttemptId == attemptId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Uncertain, true));
        await db
            .SendingItemRecipients.Where(x =>
                x.AttemptId == attemptId && x.DeliveryStatus == RecipientDeliveryStatus.Submitting
            )
            .ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.DeliveryStatus, RecipientDeliveryStatus.AwaitingConfirmation)
                    .SetProperty(x => x.Reason, reason)
            );
        await tx.CommitAsync();
        item.Status = SendingItemStatus.AwaitingConfirmation;
        context.GroupTask?.CompleteEmailItem(context.CurrentAttempt);
    }

    private async Task SaveOnceAsync(
        SendingContext context,
        TransportResult result,
        SendAttemptDecision decision
    )
    {
        var item = context.CurrentAttempt!.PreparedItem;
        var source = item.SourceItem;
        var batch = context.Batch!;
        var submission = context.Submission;
        var now = clock.GetUtcNow().UtcDateTime;
        var retryAt = decision.RetryAtUtc?.UtcDateTime;
        if (decision.Disposition == SendAttemptDisposition.Retry)
            retryAt = now.AddSeconds(
                Math.Min(60, 1 << Math.Min(6, source.TriedCount + 1)) + Random.Shared.NextDouble()
            );
        var affected = batch
            .Rows.Where(x => batch.Addresses.Contains(RecipientBatch.Normalize(x.RecipientEmail)))
            .ToList();
        foreach (
            var pending in batch.Rows.Where(x =>
                x.DeliveryStatus == RecipientDeliveryStatus.Submitting && !affected.Contains(x)
            )
        )
            pending.DeliveryStatus = RecipientDeliveryStatus.Pending;
        foreach (var row in affected)
            ApplyResult(row, decision, result, now, retryAt, item.SenderAccount.Email);
        if (submission != null)
        {
            submission.Accepted =
                result.IsSuccess && result.FailureKind != SendFailureKind.Simulated;
            submission.Uncertain = result.IsUncertain;
        }
        var status = RecipientBatch.Status(batch.Rows);
        var due = batch
            .Rows.Where(x =>
                x.DeliveryStatus
                    is RecipientDeliveryStatus.Pending
                        or RecipientDeliveryStatus.TemporaryFailure
            )
            .Select(x => x.RetryAtUtc ?? now)
            .DefaultIfEmpty()
            .Min();
        var next = status == SendingItemStatus.Pending ? (DateTime?)due : null;
        var tried = batch.Rows.Select(x => x.TriedCount).DefaultIfEmpty().Max();
        await using var tx = await db.Database.BeginTransactionAsync();
        var updated = await db
            .SendingItems.Where(x =>
                x.Id == source.Id
                && x.UserId == source.UserId
                && x.AttemptId == source.AttemptId
                && x.Status == source.Status
            )
            .ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.Status, status)
                    .SetProperty(x => x.RetryAtUtc, next)
                    .SetProperty(x => x.TriedCount, tried)
                    .SetProperty(x => x.ProtocolStatusCode, result.ProtocolStatusCode)
                    .SetProperty(x => x.FailureCategory, result.FailureKind.ToString())
                    .SetProperty(x => x.SendResult, result.Message)
                    .SetProperty(x => x.ReceiptId, result.ReceiptId)
                    .SetProperty(x => x.SenderEmail, item.SenderAccount.Email)
                    .SetProperty(x => x.SendDate, now)
                    .SetProperty(x => x.Subject, item.Subject)
                    .SetProperty(x => x.Content, item.HtmlBody)
                    .SetProperty(
                        x => x.IsHardBounce,
                        status == SendingItemStatus.Failed && batch.Rows.All(r => r.IsHardBounce)
                    )
            );
        if (updated != 1)
            throw new DbUpdateConcurrencyException("发件尝试已失效");
        await UpdateContactsAsync(item, affected, now, result);
        await db.SaveChangesAsync(acceptAllChangesOnSuccess: false);
        await tx.CommitAsync();
        db.ChangeTracker.AcceptAllChanges();
        source.Status = status;
        source.RetryAtUtc = next;
        source.TriedCount = tried;
        source.SendResult = result.Message;
        context.Submission = null;
        context.ResultPersisted = true;
        if (submission?.Accepted == true)
            item.SenderAccount.IncreaseSentCount();
    }

    private static void ApplyResult(
        SendingItemRecipient row,
        SendAttemptDecision decision,
        TransportResult result,
        DateTime now,
        DateTime? retryAt,
        string sender
    )
    {
        var alreadyCounted = row.DeliveryStatus == RecipientDeliveryStatus.TemporaryFailure;
        row.Reason = result.Message;
        row.RetryAtUtc = retryAt;
        row.SenderEmail = sender;
        row.SendDate = now;
        row.DeliveryStatus = decision.Disposition switch
        {
            SendAttemptDisposition.Succeeded when result.FailureKind == SendFailureKind.Simulated
                => RecipientDeliveryStatus.Simulated,
            SendAttemptDisposition.Succeeded => RecipientDeliveryStatus.Accepted,
            SendAttemptDisposition.AwaitingConfirmation
                => RecipientDeliveryStatus.AwaitingConfirmation,
            SendAttemptDisposition.Retry => RecipientDeliveryStatus.TemporaryFailure,
            SendAttemptDisposition.Release
            or SendAttemptDisposition.Deferred
                => RecipientDeliveryStatus.Pending,
            _
                when result.FailureKind
                    is SendFailureKind.HardBounce
                        or SendFailureKind.RecipientPermanent
                => RecipientDeliveryStatus.Rejected,
            _ => RecipientDeliveryStatus.Failed
        };
        if (decision.Disposition == SendAttemptDisposition.Retry && !alreadyCounted)
            row.TriedCount++;
        row.IsHardBounce = result.FailureKind == SendFailureKind.HardBounce;
    }

    private async Task UpdateContactsAsync(
        PreparedSendItem item,
        List<SendingItemRecipient> rows,
        DateTime now,
        TransportResult result
    )
    {
        var ids = rows.Where(x => x.RecipientContactId > 0)
            .Select(x => x.RecipientContactId)
            .Distinct()
            .ToArray();
        if (result.IsSuccess && result.FailureKind != SendFailureKind.Simulated)
        {
            if (ids.Length > 0)
                await db
                    .RecipientContacts.Where(x => x.UserId == item.UserId && ids.Contains(x.Id))
                    .ExecuteUpdateAsync(set =>
                        set.SetProperty(x => x.LastDeliveredAtUtc, now)
                            .SetProperty(x => x.LastSuccessDeliveryDate, now)
                    );
            var sender = item.SenderAccount;
            var today = DateOnly.FromDateTime(now);
            await db
                .SenderAccounts.Where(x =>
                    x.Id == sender.Id && x.EmailAccount.UserId == item.UserId
                )
                .ExecuteUpdateAsync(set =>
                    set.SetProperty(
                            x => x.SentTotalToday,
                            x => x.SentCountDateUtc == today ? x.SentTotalToday + 1 : 1
                        )
                        .SetProperty(x => x.SentCountDateUtc, today)
                );
        }
        if (result.FailureKind == SendFailureKind.HardBounce && ids.Length > 0)
            await failures.MarkInvalidAsync(
                item.UserId,
                ids.ToDictionary(id => id, _ => (string?)result.Message)
            );
    }
}
