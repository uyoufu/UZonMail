using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.DB.SQL;

namespace UzonMail.CorePlugin.Services.SendCore;

public sealed partial class SendingTasksManager
{
    private sealed class DispatchCandidates
    {
        public Dictionary<SenderAccountKey, SenderEmailAddress> Accounts { get; } = [];
        public List<SendingTaskCandidate> Candidates { get; } = [];
        public DateTimeOffset? EarliestWake { get; set; }
    }

    private async Task DispatchAvailableWorkers(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _limitStateDirty, 0) != 0)
            ResetLimitBlocks();
        var workers = _workers.ToArray();
        var availableSlots = _quotas.SystemHardLimit - workers.Length;
        if (availableSlots <= 0)
            return;
        var senders = _senderAccountsManager.Values;
        var policies = await ReadPoliciesAsync(senders, cancellationToken);
        var candidates = CollectCandidates(
            senders,
            policies,
            workers.Select(pair => pair.Key).ToHashSet()
        );
        await SynchronizeQuotaStatusAsync();
        if (
            candidates.Candidates.Count
            < _quotas.SystemHardLimit * _senderAccountSupply.ReadyLowWatermarkMultiplier
        )
            StartSenderAccountRefill(cancellationToken);
        var cycle = _taskSelector.CreateCycle(
            new SendingDispatchSnapshot(
                candidates.Candidates,
                workers
                    .Select(pair => new SendingWorkerAllocation(
                        pair.Value.OrganizationId,
                        pair.Value.UserId
                    ))
                    .ToArray(),
                availableSlots,
                _quotas.OrganizationFairShare,
                _quotas.UserFairShare
            )
        );
        StartSelectedWorkers(cycle, candidates.Accounts, cancellationToken);
        if (candidates.EarliestWake.HasValue)
            ScheduleWake(candidates.EarliestWake.Value, cancellationToken);
    }

    private async Task<Dictionary<long, SendingLimitPolicy>> ReadPoliciesAsync(
        IReadOnlyCollection<SenderEmailAddress> senders,
        CancellationToken cancellationToken
    )
    {
        await using var scope = _provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SqlContext>();
        var policies = new Dictionary<long, SendingLimitPolicy>();
        foreach (var userId in senders.Select(sender => sender.UserId).Distinct())
            policies[userId] = await _limitPolicies.ReadAsync(db, userId, cancellationToken);
        return policies;
    }

    private DispatchCandidates CollectCandidates(
        IReadOnlyCollection<SenderEmailAddress> senders,
        IReadOnlyDictionary<long, SendingLimitPolicy> policies,
        HashSet<SenderAccountKey> activeKeys
    )
    {
        var result = new DispatchCandidates();
        var now = _timeProvider.GetUtcNow();
        foreach (var sender in senders)
        {
            var key = new SenderAccountKey(sender.UserId, sender.Id);
            if (sender.ShouldDispose || activeKeys.Contains(key))
                continue;
            var policy = policies[sender.UserId];
            var quota = SendRateAdmission.CheckDailyQuota(policy, sender, now);
            if (quota is not null && !sender.IsQuotaBlocked(now))
            {
                sender.ScheduleDailyQuotaReset(now);
                Interlocked.Exchange(ref _quotaStateDirty, 1);
            }
            var decision = quota ?? _rateLimiter.PeekSender(policy, key);
            if (!decision.IsAllowed && decision.RetryAtUtc > sender.RateBlockedUntilUtc)
                sender.SetRateBlockedUntil(decision.RetryAtUtc, decision.Reason);
            if (!sender.IsEligible(now))
            {
                if (
                    sender.IsWorking
                    && sender.NextEligibleUtc > now
                    && (result.EarliestWake is null || sender.NextEligibleUtc < result.EarliestWake)
                )
                    result.EarliestWake = sender.NextEligibleUtc;
                continue;
            }
            if (
                !_userGroupTasksPools.TryGetValue(sender.UserId, out var tasks)
                || !tasks.MatchReadyEmailItem(sender)
            )
                continue;
            result.Accounts.Add(key, sender);
            result.Candidates.Add(
                new(
                    key,
                    policy.OrganizationId > 0
                        ? policy.OrganizationId
                        : GetOrganizationId(sender.UserId),
                    sender.UserId,
                    sender.CreateDate
                )
            );
        }
        return result;
    }

    private async Task SynchronizeQuotaStatusAsync()
    {
        if (Interlocked.Exchange(ref _quotaStateDirty, 0) == 0)
            return;
        await using var scope = _provider.CreateAsyncScope();
        var groups = _userGroupTasksPools
            .Values.SelectMany(pool => pool.GetTasks())
            .Select(group => group.SendingGroupId)
            .ToArray();
        await SendingQuotaStatus.SynchronizeAsync(
            scope.ServiceProvider.GetRequiredService<SqlContext>(),
            _senderAccountsManager,
            groups,
            _timeProvider.GetUtcNow()
        );
    }

    private void StartSelectedWorkers(
        FairSendingSelectionCycle cycle,
        IReadOnlyDictionary<SenderAccountKey, SenderEmailAddress> accounts,
        CancellationToken cancellationToken
    )
    {
        while (cycle.TryReserveNext(out var selected))
        {
            if (!accounts.TryGetValue(selected.Key, out var sender) || !sender.TryMarkTaskRunning())
            {
                cycle.Reject(selected.Key);
                continue;
            }
            var gate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var task = RunWorkerAsync(selected.Key, sender, gate.Task, cancellationToken);
            if (_workers.TryAdd(selected.Key, new(selected.OrganizationId, selected.UserId, task)))
            {
                try
                {
                    cycle.Commit(selected.Key);
                }
                finally
                {
                    gate.SetResult(true);
                }
                continue;
            }
            sender.MarkTaskStopped();
            cycle.Reject(selected.Key);
            gate.SetResult(false);
        }
    }
}
