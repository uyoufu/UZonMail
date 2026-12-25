using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.CorePlugin.Controllers.Emails.Models;
using UzonMail.CorePlugin.Database.SQL.EmailSending;
using UzonMail.CorePlugin.Services.EmailDecorator;
using UzonMail.CorePlugin.Services.EmailDecorator.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Json;
using UzonMail.Utils.Web.ResponseModel;

namespace UzonMail.CorePlugin.Controllers.Emails
{
    /// <summary>
    /// 发件相关接口
    /// </summary>
    public class EmailSendingController(
        SqlContext db,
        ISendingGroupCommandService sendingService,
        ISendingGroupStatusService sendingGroupStatusService,
        TokenService tokenService,
        EmailContentDecorateService decorateService
    ) : ControllerBaseV1
    {
        /// <summary>
        /// 预览发件项
        /// </summary>
        /// <returns></returns>
        [HttpPost("preview")]
        public async Task<ResponseResult<SendingItemPreview>> PreviewSendingItem(
            [FromBody] SendingItemPreview data
        )
        {
            // 对数据进行替换
            var userId = tokenService.GetUserSqlId();

            var recipient =
                await db
                    .RecipientContacts.Where(x =>
                        x.UserId == userId && x.Email == data.RecipientContact
                    )
                    .Select(x => new EmailAddress() { Email = x.Email, Name = x.Name })
                    .FirstOrDefaultAsync()
                ?? new EmailAddress()
                {
                    Email = data.RecipientContact,
                    Name = "recipient-name-preview"
                };

            // 预览变量与 Excel 公开字段保持一致。
            var senderEmail = data.Data.SelectTokenOrDefault("senderEmail", data.SenderAccount);
            var senderAccount =
                await db
                    .SenderAccounts.Include(x => x.EmailAccount)
                    .Where(x =>
                        x.EmailAccount.UserId == userId && x.EmailAccount.Email == senderEmail
                    )
                    .FirstOrDefaultAsync()
                ?? new SenderAccount
                {
                    EmailAccount = new EmailAccount
                    {
                        Email = "sender-preview@test.com",
                        Name = "sender-name",
                    },
                };

            var senderName = data.Data.SelectTokenOrDefault("senderName", string.Empty);
            if (!string.IsNullOrEmpty(senderName))
                senderAccount.EmailAccount.Name = senderName;
            var recipientName = data.Data.SelectTokenOrDefault("recipientName", string.Empty);
            if (!string.IsNullOrEmpty(recipientName))
                recipient.Name = recipientName;

            var sendingItem = new SendingItem()
            {
                UserId = userId,
                Subject = data.Subject,
                Content = data.Body,
                Data = data.Data,
                Recipients = [recipient]
            };

            var decoratorParams = new EmailDecoratorParams(
                new SendingSetting(),
                sendingItem,
                new SendingItemExcelData(sendingItem.Data),
                senderAccount,
                data.Subject,
                data.Body
            );
            data.Subject = await decorateService.ResolveVariables(decoratorParams, data.Subject);
            data.Body = await decorateService.ResolveVariables(decoratorParams, data.Body);
            return data.ToSuccessResponse();
        }

        /// <summary>
        /// 立即发件
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("now")]
        public async Task<ResponseResult<SendingGroup>> SendNow([FromBody] SendEmailNowDto request)
        {
            var sendingData = request.ToEntity();
            return await sendingService.StartSending(sendingData);
        }

        /// <summary>
        /// 计划发送
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("schedule")]
        public async Task<ResponseResult<SendingGroup>> SendSchedule(
            [FromBody] ScheduleEmailDto request
        )
        {
            var sendingData = request.ToEntity();
            return await sendingService.StartSending(sendingData);
        }

        /// <summary>
        /// 暂停发件
        /// </summary>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        [HttpPost("sending-groups/{sendingGroupId:long}/pause")]
        public async Task<ResponseResult<bool>> PauseSending(long sendingGroupId)
        {
            // 查找发件组
            var sendingGroup = await db
                .SendingGroups.AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    x.Id == sendingGroupId && x.UserId == tokenService.GetUserSqlId()
                );
            if (sendingGroup == null)
            {
                return false.ToFailResponse("发件组不存在");
            }

            // 移除发件组任务
            var message = "手动暂停";
            await sendingService.RemoveSendingGroupTask(sendingGroup, message);
            await sendingGroupStatusService.UpdateSendingGroupStatus(
                sendingGroup.Id,
                SendingGroupStatus.Pause,
                message
            );

            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 重新开始发件
        /// 该接口同时支持取消的重新发件
        /// </summary>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        [HttpPost("sending-groups/{sendingGroupId:long}/restart")]
        public async Task<ResponseResult<bool>> RestartSending(long sendingGroupId)
        {
            // 查找发件组
            var sendingGroup = await db
                .SendingGroups.AsNoTracking()
                .Where(x => x.Id == sendingGroupId && x.UserId == tokenService.GetUserSqlId())
                .FirstOrDefaultAsync();
            if (sendingGroup == null)
            {
                return false.ToFailResponse("发件组不存在");
            }

            if (sendingGroup.Status is not (SendingGroupStatus.Pause or SendingGroupStatus.Cancel))
                return false.ToFailResponse("仅可恢复暂停或已取消的任务");
            if (sendingGroup.Status == SendingGroupStatus.Cancel)
            {
                var cancelled = db.SendingItems.Where(x =>
                    x.SendingGroupId == sendingGroupId && x.Status == SendingItemStatus.Cancel
                );
                await db
                    .SendingItemRecipients.Where(x =>
                        cancelled.Select(i => i.Id).Contains(x.SendingItemId)
                        && x.DeliveryStatus == RecipientDeliveryStatus.Cancelled
                    )
                    .ExecuteUpdateAsync(s =>
                        s.SetProperty(x => x.DeliveryStatus, RecipientDeliveryStatus.Pending)
                    );
                await cancelled.ExecuteUpdateAsync(s =>
                    s.SetProperty(x => x.Status, SendingItemStatus.Pending)
                );
            }
            await sendingService.SendNow(sendingGroup);

            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 取消发件
        /// </summary>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        [HttpPost("sending-groups/{sendingGroupId:long}/cancel")]
        public async Task<ResponseResult<bool>> CancelSending(long sendingGroupId)
        {
            // 查找发件组
            var sendingGroup = await db.SendingGroups.FirstOrDefaultAsync(x =>
                x.Id == sendingGroupId && x.UserId == tokenService.GetUserSqlId()
            );
            if (sendingGroup == null)
            {
                return false.ToFailResponse("发件组不存在");
            }

            var message = "手动取消";
            await sendingService.RemoveSendingGroupTask(sendingGroup, message);
            await sendingGroupStatusService.UpdateSendingGroupStatus(
                sendingGroup.Id,
                SendingGroupStatus.Cancel,
                message
            );

            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 重新发送某一封邮件
        /// </summary>
        /// <param name="sendingItemId"></param>
        /// <returns></returns>
        [HttpPost("sending-items/{sendingItemId:long}/resend")]
        public async Task<ResponseResult<bool>> ResendSendingItem(long sendingItemId)
        {
            var sendingItem = await db
                .SendingItems.Where(x =>
                    x.Id == sendingItemId && x.UserId == tokenService.GetUserSqlId()
                )
                .Include(x => x.SendingGroup)
                .FirstOrDefaultAsync();
            if (sendingItem == null)
            {
                return false.ToFailResponse("发件项不存在");
            }

            // 查找发件项
            var sendingGroup = sendingItem.SendingGroup;
            if (sendingGroup == null)
            {
                return false.ToFailResponse("发件组不存在");
            }
            if (sendingGroup.SuccessCount == sendingGroup.TotalCount)
            {
                return false.ToFailResponse("发件组已全部成功，不支持重发");
            }

            if (
                sendingItem.Status
                    is not (SendingItemStatus.PartialSuccess or SendingItemStatus.Failed)
                || sendingItem.IsHardBounce
            )
                return false.ToFailResponse("该邮件没有可重发的地址");
            await PrepareResendAsync(sendingGroup.Id, sendingItem.Id);
            await sendingService.SendNow(sendingGroup, [sendingItem.Id]);

            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 重新发送整个发件组
        /// </summary>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        [HttpPost("sending-groups/{sendingGroupId:long}/resend")]
        public async Task<ResponseResult<bool>> ResendSendingGroup(long sendingGroupId)
        {
            // 查找发件项
            var sendingGroup = await db.SendingGroups.FirstOrDefaultAsync(x =>
                x.Id == sendingGroupId && x.UserId == tokenService.GetUserSqlId()
            );
            if (sendingGroup == null)
            {
                return false.ToFailResponse("发件组不存在");
            }
            if (sendingGroup.Status != SendingGroupStatus.Finish)
            {
                return false.ToFailResponse("发件组未结束，不支持重发");
            }
            if (sendingGroup.SuccessCount == sendingGroup.TotalCount)
            {
                return false.ToFailResponse("发件组已全部成功，不支持重发");
            }

            await PrepareResendAsync(sendingGroup.Id, null);
            await sendingService.SendNow(sendingGroup);
            return true.ToSuccessResponse();
        }

        private async Task PrepareResendAsync(long groupId, long? itemId)
        {
            var userId = tokenService.GetUserSqlId();
            var items = db.SendingItems.Where(x =>
                x.SendingGroupId == groupId
                && x.UserId == userId
                && (!itemId.HasValue || x.Id == itemId)
                && !x.IsHardBounce
                && (
                    x.Status == SendingItemStatus.Failed
                    || x.Status == SendingItemStatus.PartialSuccess
                )
            );
            var retryIds = items
                .Where(i =>
                    i.Status == SendingItemStatus.Failed
                    || db.SendingItemRecipients.Any(r =>
                        r.SendingItemId == i.Id
                        && r.DeliveryStatus == RecipientDeliveryStatus.Failed
                    )
                )
                .Select(i => i.Id);
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db
                .SendingItemRecipients.Where(x =>
                    retryIds.Contains(x.SendingItemId)
                    && x.DeliveryStatus == RecipientDeliveryStatus.Failed
                )
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(x => x.DeliveryStatus, RecipientDeliveryStatus.Pending)
                        .SetProperty(x => x.TriedCount, 0)
                        .SetProperty(x => x.RetryAtUtc, (DateTime?)null)
                );
            await items
                .Where(i =>
                    i.Status == SendingItemStatus.Failed
                    || db.SendingItemRecipients.Any(r =>
                        r.SendingItemId == i.Id
                        && r.DeliveryStatus == RecipientDeliveryStatus.Pending
                    )
                )
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(i => i.Status, SendingItemStatus.Pending)
                        .SetProperty(i => i.TriedCount, 0)
                );
            await transaction.CommitAsync();
        }

        [HttpPost("sending-items/{id:long}/resolve")]
        public async Task<ResponseResult<bool>> ResolveDelivery(long id, ResolveDeliveryDto request)
        {
            var userId = tokenService.GetUserSqlId();
            if (
                request.Action is not ("accept" or "resend")
                || request.Addresses is not { Length: > 0 }
            )
                return false.ToFailResponse("确认参数无效");
            await using var tx = await db.Database.BeginTransactionAsync();
            var item = await db
                .SendingItems.Include(x => x.SendingGroup)
                .FirstOrDefaultAsync(x =>
                    x.UserId == userId
                    && x.Id == id
                    && x.Status == SendingItemStatus.AwaitingConfirmation
                );
            if (item == null)
                return false.ToFailResponse("邮件不存在或已处理");
            var rows = await db
                .SendingItemRecipients.Where(x => x.SendingItemId == id)
                .ToListAsync();
            var target = rows.Where(x =>
                    x.AttemptId == request.AttemptId
                    && x.DeliveryStatus == RecipientDeliveryStatus.AwaitingConfirmation
                )
                .ToList();
            if (
                target.Count == 0
                || !target
                    .Select(x => x.RecipientEmail?.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(request.Addresses)
            )
                return false.ToFailResponse("待确认范围已变更");
            var accepted = request.Action == "accept";
            var changed = await db
                .SendingSubmissions.Where(x =>
                    x.AttemptId == request.AttemptId && x.SendingItemId == id && x.Uncertain
                )
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(x => x.Uncertain, false).SetProperty(x => x.Accepted, accepted)
                );
            if (changed != 1)
                return false.ToFailResponse("本次投递已处理");
            foreach (var row in target)
            {
                row.DeliveryStatus = accepted
                    ? RecipientDeliveryStatus.Accepted
                    : RecipientDeliveryStatus.Pending;
                row.Reason = accepted ? "人工确认已受理" : "人工确认重发";
                row.RetryAtUtc = null;
            }
            item.Status = Services.SendCore.RecipientBatch.Status(rows);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            if (
                item.Status == SendingItemStatus.Pending
                && item.SendingGroup.Status
                    is SendingGroupStatus.Finish
                        or SendingGroupStatus.Sending
            )
                await sendingService.SendNow(item.SendingGroup, [id]);
            else
                await Services.SendCore.Utils.SendingGroupUpdater.UpdateSendingGroupSentInfo(
                    db,
                    item.SendingGroupId
                );
            return true.ToSuccessResponse();
        }
    }
}
