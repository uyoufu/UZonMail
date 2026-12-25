using System.Collections.Concurrent;
using log4net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.CorePlugin.Services.SendCore.Reading;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Base;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.WaitList
{
    public partial class GroupTask
    {
        /// <summary>
        /// 获取发件项
        /// </summary>
        /// <returns></returns>
        public async Task<SendItemExecution?> GetEmailItem(SendingContext sendingContext)
        {
            // 保存当前组的开始日期
            sendingContext.GroupTaskStartDate = _startDate;
            sendingContext.GroupTask = this;

            if (_closed != 0)
                return null;
            var senderAccount = sendingContext.SenderAccountAddress;
            if (senderAccount == null)
                return null;

            // 判断是否为当前组对应的发件箱
            if (!senderAccount.ContainsSendingGroup(SendingGroupId))
                return null;

            // 从列表中移除发件项并转换成 sendItem
            var execution = await GetEmailItemFromDb(sendingContext);
            if (execution == null)
            {
                await LoadNextPage(sendingContext);
                execution = await GetEmailItemFromDb(sendingContext);
                if (execution == null)
                    return null;
            }

            // 当前租约进入回收站后预取下一页，避免最后一项提交时误判组已结束。
            if (_sendItemQueue.ReadyCount < 50)
                await LoadNextPage(sendingContext);

            sendingContext.CurrentAttempt = execution;
            // 推送开始发件
            await sendingContext
                .HubClient.GetUserClient(UserId)
                .SendingItemStatusChanged(
                    new SendingItemStatusChangedArg(execution.PreparedItem.SourceItem)
                    {
                        Status = SendingItemStatus.Sending
                    }
                );

            return execution;
        }

        /// <summary>
        /// 从数据库中获取发件项
        /// </summary>
        /// <param name="sendingContext"></param>
        /// <returns></returns>
        private async Task<SendItemExecution?> GetEmailItemFromDb(SendingContext sendingContext)
        {
            var senderAccount =
                sendingContext.SenderAccountAddress
                ?? throw new Exception("GetSendItem 调用失败, 请先获取发件箱");

            // 先发指定项
            SendItemDescriptor? descriptor = null;
            var bindingType = senderAccount.GetTypeForSendingGroup(SendingGroupId);
            if (bindingType.HasFlag(SenderEmailAddressType.Specific))
            {
                // 获取特定项
                descriptor = _sendItemQueue.AcquireSpecific(senderAccount.Id);
            }

            // 若特定项已经发完，则从共享项中获取
            if (descriptor == null && bindingType.HasFlag(SenderEmailAddressType.Shared))
            {
                descriptor = _sendItemQueue.AcquireShared();
            }
            if (descriptor == null)
                return null;

            var acquired = leaseStore.TryAcquire(
                descriptor,
                new SenderAccountKey(senderAccount.UserId, senderAccount.Id),
                timeProvider.GetUtcNow(),
                quotaOptions.Value.LeaseDuration,
                out var lease
            );
            if (!acquired)
            {
                _sendItemQueue.Release(descriptor);
                return null;
            }
            _activeLeases[descriptor.Id] = lease;
            if (_closed != 0)
            {
                ReleaseUnfinished(lease);
                return null;
            }
            sendingContext.AcquiredLease = lease;

            // 拉取发件项
            var payload = await payloadReader.ReadAsync(
                sendingContext.SqlContext,
                descriptor.Id,
                senderAccount.Id
            );
            if (payload == null)
            {
                sendingContext.AcquiredLease = null;
                CompleteAcquisition(descriptor, lease);
                return null;
            }

            var sendingItem = payload.Item;
            _templateResolver?.AddSendingItemTemplate(sendingItem.Id, sendingItem.EmailTemplateId);

            if (
                sendingItem.UserId != UserId
                || sendingItem.SendingGroupId != SendingGroupId
                || sendingItem.Status != SendingItemStatus.Pending
            )
            {
                CompleteAcquisition(descriptor, lease);
                sendingContext.AcquiredLease = null;
                return null;
            }
            var batch = sendingContext.Provider.GetRequiredService<RecipientBatch>();
            sendingContext.Batch = batch;
            await batch.PrepareAsync(sendingItem, _lifetime.Token);
            return new SendItemExecution(
                lease,
                await PrepareAsync(sendingContext, payload, senderAccount)
            );
        }

        private async Task<PreparedSendItem> PrepareAsync(
            SendingContext context,
            SendItemPayload payload,
            SenderEmailAddress sender
        )
        {
            var source = payload.Item;
            if (context.Batch!.Addresses.Length > 0)
            {
                try
                {
                    return await context
                        .Provider.GetRequiredService<ISendItemPreparer>()
                        .PrepareAsync(
                            context,
                            payload,
                            sender,
                            _sendingGroup,
                            _templateResolver!,
                            ProxyIds
                        );
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or UnauthorizedAccessException
                                or InvalidDataException
                                or FormatException
                                or ArgumentException
                    )
                {
                    var reason =
                        ex is InvalidDataException ? ex.Message : $"邮件或附件读取失败（{ex.GetType().Name}）";
                    context.TransportResult = TransportResult.Failure(
                        SendFailureKind.LocalData,
                        reason
                    );
                }
            }
            else
                context.TransportResult = TransportResult.Failure(
                    SendFailureKind.LocalData,
                    "没有可投递地址"
                );
            return new PreparedSendItem(
                source,
                sender,
                null,
                source.Subject ?? "",
                source.Content ?? "",
                [],
                [],
                ProxyIds,
                new SendingSetting()
            );
        }

        internal Task<PreparedSendItem> PrepareRemainingAsync(
            SendingContext context,
            PreparedSendItem item
        )
        {
            return PrepareAsync(
                context,
                new SendItemPayload(item.SourceItem, string.Join(",", item.ReplyToEmails)),
                item.SenderAccount
            );
        }

        internal void ReleaseUnfinished(SendLease lease)
        {
            if (!_activeLeases.TryRemove(new KeyValuePair<long, SendLease>(lease.Item.Id, lease)))
                return;
            leaseStore.TryRevoke(lease.LeaseId, timeProvider.GetUtcNow(), out _);
            if (_closed == 0)
                _sendItemQueue.Release(lease.Item);
            else
                _sendItemQueue.Complete(lease.Item);
        }

        internal bool HasLease(SendLease lease) =>
            _activeLeases.TryGetValue(lease.Item.Id, out var current)
            && current == lease
            && current.ExpiresAt > timeProvider.GetUtcNow()
            && _closed == 0;

        internal async Task WaitForAttemptsAsync()
        {
            while (!_activeLeases.IsEmpty)
                await Task.Delay(20);
        }

        /// <summary>
        /// 判断 senderAccount 能否匹配到发件项
        /// </summary>
        /// <param name="senderAccount"></param>
        /// <returns></returns>
        public bool MatchEmailItem(SenderEmailAddress senderAccount)
        {
            // 特定发件箱
            var bindingType = senderAccount.GetTypeForSendingGroup(SendingGroupId);
            if (bindingType.HasFlag(SenderEmailAddressType.Specific))
            {
                var matchSpecific = _sendItemQueue.Contains(senderAccount.Id, true);
                if (matchSpecific)
                    return true;
                if (_delayedItems.Values.Any(x => x.Descriptor.SenderAccountId == senderAccount.Id))
                    return true;
            }

            // 从当前组中获取
            if (bindingType.HasFlag(SenderEmailAddressType.Shared))
            {
                var matchShared = _sendItemQueue.Contains(senderAccount.Id, false);
                if (matchShared)
                    return true;
                if (_delayedItems.Values.Any(x => x.Descriptor.SenderAccountId <= 0))
                    return true;
            }

            if (_reader is { IsCompleted: false })
                return true;

            return false;
        }

        public bool MatchReadyEmailItem(SenderEmailAddress senderAccount)
        {
            if (
                senderAccount
                    .GetTypeForSendingGroup(SendingGroupId)
                    .HasFlag(SenderEmailAddressType.Specific)
                && _sendItemQueue.ContainsReady(senderAccount.Id, true)
            )
                return true;
            if (
                senderAccount
                    .GetTypeForSendingGroup(SendingGroupId)
                    .HasFlag(SenderEmailAddressType.Shared)
                && _sendItemQueue.ContainsReady(senderAccount.Id, false)
            )
                return true;
            return senderAccount.ContainsSendingGroup(SendingGroupId)
                && _sendItemQueue.ReadyCount == 0
                && _reader is { IsCompleted: false };
        }

        /// <summary>
        /// 移除指定发件箱的发件项
        /// </summary>
        /// <param name="senderAccountEmail"></param>
        /// <returns></returns>
        public void RemovePendingItems(List<long> sendingItemIds)
        {
            sendingItemIds.ForEach(x => _sendItemQueue.RemovePendingItem(x));
        }

        /// <summary>提交租约并从队列移除已结束的发件项。</summary>
        public bool CompleteEmailItem(SendItemExecution execution)
        {
            CompleteLease(execution.Lease);
            return _sendItemQueue.Complete(execution.Descriptor);
        }

        /// <summary>提交当前租约，并以递增后的重试次数延迟重新入队。</summary>
        public bool ScheduleRetryEmailItem(SendItemExecution execution, DateTimeOffset retryAt)
        {
            if (!_sendItemQueue.Complete(execution.Descriptor))
                return false;

            var retryDescriptor = execution.Descriptor with
            {
                TriedCount = execution.PreparedItem.SourceItem.TriedCount,
            };
            CompleteLease(execution.Lease);
            return ScheduleDelayed(retryDescriptor, retryAt);
        }

        private bool ScheduleDelayed(SendItemDescriptor descriptor, DateTimeOffset retryAt)
        {
            var delayed = new DelayedItem(descriptor);
            if (!_delayedItems.TryAdd(descriptor.Id, delayed))
                return false;
            delayed.Task = RequeueAfterDelayAsync(descriptor.Id, delayed, retryAt);
            return true;
        }

        /// <summary>撤销当前租约并原样释放回队列，不消耗重试次数。</summary>
        public bool ReleaseEmailItem(SendItemExecution execution)
        {
            _activeLeases.TryRemove(execution.Descriptor.Id, out _);
            leaseStore.TryRevoke(execution.Lease.LeaseId, timeProvider.GetUtcNow(), out _);
            return _sendItemQueue.Release(execution.Descriptor);
        }

        /// <summary>
        /// 关闭组任务并释放模板与发件项租约。
        /// 所有终止路径共用此入口，避免发件组移除后仍保留模板缓存引用。
        /// </summary>
        public async Task CloseAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;

            _lifetime.Cancel();
            await WaitForAttemptsAsync();
            if (_templateResolver != null)
                await _templateResolver.DisposeAsync();
            readerPool.Close(SendingGroupId);
            _reader = null;
        }

        private async Task RequeueAfterDelayAsync(
            long sendingItemId,
            DelayedItem delayed,
            DateTimeOffset retryAt
        )
        {
            try
            {
                var delay = retryAt - timeProvider.GetUtcNow();
                while (delay > TimeSpan.Zero)
                {
                    await Task.Delay(
                        delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay,
                        timeProvider,
                        _lifetime.Token
                    );
                    delay = retryAt - timeProvider.GetUtcNow();
                }
                if (Volatile.Read(ref _closed) != 0)
                    return;

                _sendItemQueue.Add(delayed.Descriptor);
                await workerCoordinator.StartSendingAsync(_lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception exception)
            {
                _logger.Error($"发件项 {sendingItemId} 重新入队失败", exception);
            }
            finally
            {
                _delayedItems.TryRemove(sendingItemId, out _);
            }
        }

        private void CompleteAcquisition(SendItemDescriptor descriptor, SendLease lease)
        {
            CompleteLease(lease);
            _sendItemQueue.Complete(descriptor);
        }

        private void CompleteLease(SendLease lease)
        {
            _activeLeases.TryRemove(new KeyValuePair<long, SendLease>(lease.Item.Id, lease));
            if (!leaseStore.TryComplete(lease.LeaseId, timeProvider.GetUtcNow(), out _))
                _logger.Warn($"发件项 {lease.Item.Id} 的租约已过期或完成");
        }
    }
}
