using log4net;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.HostedServices;

/// <summary>
/// 恢复进程停止前尚未完成的发送组。
/// </summary>
public sealed class SendCoreRecoveryService(
    SqlContext db,
    ISendingGroupCommandService commandService
) : IScopedServiceAfterStarting
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(SendCoreRecoveryService));

    public int Order => 10_000;

    public async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var tx = await db.Database.BeginTransactionAsync(stoppingToken))
        {
            var interrupted = db.SendingItems.Where(x =>
                x.Status == SendingItemStatus.Sending && x.AttemptId != null
            );
            var attempts = interrupted.Select(x => x.AttemptId);
            await db
                .SendingSubmissions.Where(x => attempts.Contains(x.AttemptId))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Uncertain, true), stoppingToken);
            await db
                .SendingItemRecipients.Where(x =>
                    x.DeliveryStatus == RecipientDeliveryStatus.Submitting
                    && attempts.Contains(x.AttemptId)
                )
                .ExecuteUpdateAsync(
                    s =>
                        s.SetProperty(
                                x => x.DeliveryStatus,
                                RecipientDeliveryStatus.AwaitingConfirmation
                            )
                            .SetProperty(x => x.Reason, "进程中断，等待确认"),
                    stoppingToken
                );
            await interrupted.ExecuteUpdateAsync(
                s =>
                    s.SetProperty(x => x.Status, SendingItemStatus.AwaitingConfirmation)
                        .SetProperty(x => x.SendResult, "进程中断，等待确认"),
                stoppingToken
            );
            await tx.CommitAsync(stoppingToken);
        }
        var groups = await db
            .SendingGroups.AsNoTracking()
            .Where(x =>
                x.Status == SendingGroupStatus.Sending
                || (
                    x.Status == SendingGroupStatus.WaitingForQuotaReset
                    && x.ResumeAtUtc <= DateTime.UtcNow
                )
            )
            .OrderBy(x => x.Id)
            .ToListAsync(stoppingToken);

        var restoredCount = 0;
        foreach (var group in groups)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                await commandService.SendNow(group);
                restoredCount++;
            }
            catch (Exception exception)
            {
                Logger.Error($"恢复发件组 {group.Id} 失败", exception);
            }
        }

        if (restoredCount > 0)
            Logger.Info($"已恢复 {restoredCount} 个发送中的发件组");
    }
}
