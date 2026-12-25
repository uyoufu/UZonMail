using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.WaitList
{
    /// <summary>
    /// 单个用户的发件任务池
    /// 先添加的任务先发送
    /// </summary>
    /// <param name="userId"></param>
    /// <param name="groupFairShare">单组公平份额，不是硬上限。</param>
    public class UserGroupTasksPool(long userId, int groupFairShare)
    {
        private readonly ConcurrentDictionary<long, GroupTask> _tasks = [];
        private readonly ConcurrentDictionary<long, long> _taskOrder = [];
        private readonly SemaphoreSlim _activationLock = new(1, 1);
        private long _nextTaskOrder;

        /// <summary>
        /// 用户 id
        /// </summary>
        public long UserId { get; } = userId;

        /// <summary>在用户任务池的注册锁内核对发件组快照，过期的恢复请求返回 false。</summary>
        public async Task<bool> AddSendingGroup(
            SendingContext context,
            SendingGroup group,
            List<long>? sendingItemIds = null
        )
        {
            await _activationLock.WaitAsync(context.CancellationToken);
            try
            {
                if (!await TryActivateAsync(context, group))
                    return false;

                if (TryGetValue(group.Id, out var existing))
                    return await existing.InitSendingItems(context, sendingItemIds);

                GroupTask? task = null;
                var registered = false;
                try
                {
                    task = await GroupTask.Create(context, group.Id);
                    if (task == null)
                        return false;
                    registered =
                        await task.InitSendingItems(context, sendingItemIds)
                        && TryAdd(group.Id, task);
                    return registered;
                }
                finally
                {
                    if (!registered)
                    {
                        if (task != null)
                            await task.CloseAsync();
                        context
                            .Provider.GetRequiredService<SenderAccountsManager>()
                            .RemoveSenderAccount(group.Id, "发件组注册已终止");
                    }
                }
            }
            finally
            {
                _activationLock.Release();
            }
        }

        private async Task<bool> TryActivateAsync(SendingContext context, SendingGroup group)
        {
            var now = DateTime.UtcNow;
            // 自动恢复持有发送中或额度等待的快照，手动重启持有暂停或取消的快照。
            var changed = await context
                .SqlContext.SendingGroups.Where(x =>
                    x.Id == group.Id
                    && x.UserId == UserId
                    && x.Status == group.Status
                    && (x.Status != SendingGroupStatus.WaitingForQuotaReset || x.ResumeAtUtc <= now)
                )
                .ExecuteUpdateAsync(
                    set =>
                        set.SetProperty(x => x.Status, SendingGroupStatus.Sending)
                            .SetProperty(x => x.StatusReason, (string?)null)
                            .SetProperty(x => x.ResumeAtUtc, (DateTime?)null)
                            .SetProperty(
                                x => x.SendStartDate,
                                x => x.SendStartDate == DateTime.MinValue ? now : x.SendStartDate
                            ),
                    context.CancellationToken
                );
            return changed == 1;
        }

        /// <summary>
        /// 获取组中可被 senderAccountId 发送的邮件项
        /// </summary>
        /// <returns></returns>
        public async Task<SendItemExecution?> GetEmailItem(SendingContext context)
        {
            var candidates = _taskOrder
                .Select(x => new { GroupId = x.Key, Order = x.Value })
                .Select(x =>
                    _tasks.TryGetValue(x.GroupId, out var task)
                        ? new
                        {
                            x.GroupId,
                            x.Order,
                            Task = task
                        }
                        : null
                )
                .Where(x => x is not null)
                .Select(x => x!)
                .OrderBy(x => x.Task.ActiveCount >= groupFairShare)
                .ThenBy(x => x.Task.ActiveCount)
                .ThenBy(x => x.Order)
                .ToList();

            foreach (var candidate in candidates)
            {
                var result = await candidate.Task.GetEmailItem(context);
                if (result != null)
                    return result;
            }

            return null;
        }

        public bool MatchEmailItem(SenderEmailAddress senderAccount)
        {
            if (senderAccount.UserId != UserId)
                return false;

            // 依次获取发件项
            foreach (var sendingGroupId in _taskOrder.OrderBy(x => x.Value).Select(x => x.Key))
            {
                if (!_tasks.TryGetValue(sendingGroupId, out var groupTask))
                    continue;
                var match = groupTask.MatchEmailItem(senderAccount);
                if (match)
                    return true;
            }

            return false;
        }

        public bool MatchReadyEmailItem(SenderEmailAddress senderAccount)
        {
            return senderAccount.UserId == UserId
                && _tasks.Values.Any(task => task.MatchReadyEmailItem(senderAccount));
        }

        #region 实现 ConcurrentDictionary 需要的接口
        public bool IsEmpty => _tasks.IsEmpty;

        public int Count => _tasks.Count;

        public IReadOnlyList<GroupTask> GetTasks() => [.. _tasks.Values];

        public bool TryAdd(long key, GroupTask value)
        {
            if (!_tasks.TryAdd(key, value))
                return false;

            _taskOrder[key] = Interlocked.Increment(ref _nextTaskOrder);
            return true;
        }

        public bool TryGetValue(long key, [MaybeNullWhen(false)] out GroupTask value)
        {
            return _tasks.TryGetValue(key, out value);
        }

        /// <summary>
        /// 从任务池移除发件组，并等待其异步资源释放完成。
        /// </summary>
        public async Task<bool> TryRemoveAsync(long key)
        {
            await _activationLock.WaitAsync();
            try
            {
                if (!_tasks.TryRemove(key, out var groupTask))
                    return false;
                _taskOrder.TryRemove(key, out _);
                await groupTask.CloseAsync();
                return true;
            }
            finally
            {
                _activationLock.Release();
            }
        }
        #endregion
    }
}
