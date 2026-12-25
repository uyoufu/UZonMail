using Microsoft.EntityFrameworkCore;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Database.Validators;
using UzonMail.CorePlugin.Services.Config;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Sender.Smtp;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Utils.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.ResponseModel;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore
{
    public class SendingGroupCommandService(
        SqlContext db,
        DebugConfig debugConfig,
        ISendingGroupCreationService creationService,
        ISendingScheduleService scheduleService,
        ISendingWorkerCoordinator workerCoordinator,
        GroupTasksManager waitList,
        SenderAccountsManager senderAccountsManager,
        ISmtpClientsManager clientFactory,
        IServiceProvider serviceProvider
    ) : ISendingGroupCommandService, IScopedService<ISendingGroupCommandService>
    {
        public async Task<ResponseResult<SendingGroup>> StartSending(SendingGroup sendingData)
        {
            var sendingGroupValidator = new SendingGroupValidator();
            var vdResult = sendingGroupValidator.Validate(sendingData);
            if (!vdResult.IsValid)
            {
                return vdResult.ToErrorResponse<SendingGroup>();
            }

            var scheduleDate =
                sendingData.ScheduleDate.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(sendingData.ScheduleDate, DateTimeKind.Local)
                    : sendingData.ScheduleDate;
            var isSchedule = scheduleDate.ToUniversalTime() > DateTime.UtcNow.AddMinutes(1);

            sendingData.SendingType = isSchedule
                ? SendingGroupType.Scheduled
                : SendingGroupType.Instant;
            var sendingGroup = await creationService.CreateSendingGroup(sendingData);

            if (isSchedule)
            {
                await scheduleService.ScheduleSending(sendingGroup);
            }
            else
            {
                await SendNow(sendingGroup);
            }

            return new SendingGroup()
            {
                Id = sendingGroup.Id,
                ObjectId = sendingGroup.ObjectId,
                TotalCount = sendingGroup.TotalCount
            }.ToSuccessResponse();
        }

        public async Task SendNow(SendingGroup sendingGroup, List<long>? sendItemIds = null)
        {
            if (debugConfig.IsDemo)
            {
                var sendingItemsCount = await db.SendingItems.CountAsync(x =>
                    x.SendingGroupId == sendingGroup.Id
                );
                if (sendingItemsCount > 5)
                {
                    throw new KnownException("示例环境最多群发 5 条");
                }
            }

            var sendingContext = serviceProvider.GetRequiredService<SendingContext>();
            if (!await waitList.AddSendingGroup(sendingContext, sendingGroup, sendItemIds))
                throw new KnownException("发件组状态已变更或初始化失败");
            if (
                waitList.TryGetUserTasksPool(sendingGroup.UserId, out var pool)
                && pool!.TryGetValue(sendingGroup.Id, out var task)
                && (
                    task.ShouldDispose
                    || !senderAccountsManager.ExistValidSenderAccount(sendingGroup.Id)
                )
            )
            {
                var status = task.ShouldDispose
                    ? SendingGroupStatus.Finish
                    : SendingGroupStatus.Pause;
                await waitList.RemoveSendingGroupTaskAsync(sendingGroup.UserId, sendingGroup.Id);
                senderAccountsManager.RemoveSenderAccount(sendingGroup.Id, "无可发送任务或发件箱");
                await serviceProvider
                    .GetRequiredService<Utils.SendingGroupFinisher>()
                    .SetSendingGroupStatusAndNotify(sendingGroup.Id, status, DateTime.UtcNow);
                return;
            }

            // TODO: 今后可以从缓存中获取
            var organizationId = await db
                .Users.AsNoTracking()
                .Where(x => x.Id == sendingGroup.UserId)
                .Select(x => x.OrganizationId)
                .FirstOrDefaultAsync();

            workerCoordinator.RegisterTenant(sendingGroup.UserId, organizationId);
            await workerCoordinator.StartSendingAsync();
        }

        public async Task RemoveSendingGroupTask(SendingGroup sendingGroup, string removeReason)
        {
            if (
                sendingGroup.Status
                is SendingGroupStatus.Sending
                    or SendingGroupStatus.WaitingForQuotaReset
            )
            {
                // 注册中的任务尚未进入字典，移除也要通过任务池的注册锁。
                await waitList.RemoveSendingGroupTaskAsync(sendingGroup.UserId, sendingGroup.Id);
                var removedSenderAccounts = senderAccountsManager.RemoveSenderAccount(
                    sendingGroup.Id,
                    removeReason
                );

                foreach (var senderAccount in removedSenderAccounts)
                {
                    await clientFactory.DisposeSmtpClientsAsync(
                        new SenderAccountKey(senderAccount.UserId, senderAccount.Id)
                    );
                }
            }

            if (sendingGroup.SendingType == SendingGroupType.Scheduled)
            {
                await scheduleService.RemoveSendSchedule(sendingGroup.Id);
            }
        }
    }
}
