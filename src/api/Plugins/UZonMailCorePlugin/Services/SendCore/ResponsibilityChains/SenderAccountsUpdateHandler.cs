using log4net;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.ResponsibilityChains
{
    public class SenderAccountsUpdateHandler(
        UserGroupTasksPools userGroupTasksPools,
        SenderAccountsManager senderAccountManager,
        SendingLimitPolicies limitPolicies
    ) : AbstractSendingHandler
    {
        private static readonly ILog _logger = LogManager.GetLogger(
            typeof(SenderAccountsUpdateHandler)
        );

        protected override async Task<IHandlerResult> HandleCore(SendingContext context)
        {
            // 移除发件箱：
            // 1. 发件箱错误
            // 2. 发件数量达到上限
            // 3. 无件可发。特定发件箱,没有件可发; 非特定发件箱，发件组已清除

            // 若因为发件箱移除，需要同时移除发件组时，还要下发发件组状态变更通知

            var senderAccount = context.SenderAccountAddress;
            var currentAttempt = context.CurrentAttempt;

            if (senderAccount == null)
                return HandlerResult.Skiped();

            if (currentAttempt == null)
            {
                // 没有发件项时，可会存在所有发件正在发送中的情况，因此 senderAccount 不能立马释放, 需要进行判断
                if (!MatchEmailItem(senderAccount))
                {
                    var message = "未匹配到可发邮件,主动释放";
                    _logger.Info(message);
                    // 移除
                    senderAccountManager.RemoveSenderAccount(senderAccount, message);
                }

                return HandlerResult.Skiped();
            }

            if (context.SendAttemptDecision is { IsTerminal: true })
                senderAccount.RemoveSepecificSendingItem(
                    currentAttempt.Descriptor.SendingGroupId,
                    currentAttempt.Descriptor.Id
                );

            // 检查发件箱发件数量是否超限
            // 若超限，则标记为需要释放
            if (await CheckSenderAccountSentCountLimit(context.SqlContext, senderAccount))
            {
                await SendingQuotaStatus.SynchronizeAsync(
                    context.SqlContext,
                    senderAccountManager,
                    senderAccount.GetSendingGroupIds(),
                    DateTimeOffset.UtcNow
                );
            }

            return HandlerResult.Success();
        }

        /// <summary>
        /// 判断发件箱是否还有邮件需要发
        /// </summary>
        /// <param name="senderAccount"></param>
        /// <returns></returns>
        private bool MatchEmailItem(SenderEmailAddress senderAccount)
        {
            if (!userGroupTasksPools.TryGetValue(senderAccount.UserId, out var groupTasks))
                return false;
            return groupTasks.MatchEmailItem(senderAccount);
        }

        /// <summary>
        /// 检查发件箱的发件数量限制
        /// </summary>
        private async Task<bool> CheckSenderAccountSentCountLimit(
            SqlContext sqlContext,
            SenderEmailAddress senderAccount
        )
        {
            var policy = await limitPolicies.ReadAsync(sqlContext, senderAccount.UserId);
            var overflowLimit =
                SendRateAdmission.CheckDailyQuota(policy, senderAccount, DateTimeOffset.UtcNow)
                    is not null;
            if (overflowLimit)
            {
                var message =
                    $"发件箱 {senderAccount.Email} 已达当日最大发件量: {senderAccount.SentTotalToday}";
                _logger.Warn(message);
                senderAccount.ScheduleDailyQuotaReset(DateTimeOffset.UtcNow);
            }
            return overflowLimit;
        }
    }
}
