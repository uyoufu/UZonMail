using System.Collections.Concurrent;
using System.Threading.Channels;
using log4net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore;

public sealed partial class SendingTasksManager
    : ISendingWorkerCoordinator,
        ISingletonService<ISendingWorkerCoordinator>,
        IAsyncDisposable
{
    private sealed record WorkerInfo(long OrganizationId, long UserId, Task Task);

    private static readonly ILog _logger = LogManager.GetLogger(typeof(SendingTasksManager));
    private readonly IServiceProvider _provider;
    private readonly SenderAccountsManager _senderAccountsManager;
    private readonly UserGroupTasksPools _userGroupTasksPools;
    private readonly SendingQuotaOptions _quotas;
    private readonly SenderAccountSupplyOptions _senderAccountSupply;
    private readonly TimeProvider _timeProvider;
    private readonly SendingLimitPolicies _limitPolicies;
    private readonly ISendRateLimiter _rateLimiter;
    private readonly FairSendingTaskSelector _taskSelector = new();
    private readonly ConcurrentDictionary<SenderAccountKey, WorkerInfo> _workers = [];
    private readonly ConcurrentDictionary<long, long> _userOrganizations = [];
    private readonly Channel<bool> _wakeUps = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        }
    );
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _scheduledWakeLock = new();
    private CancellationTokenSource? _scheduledWake;
    private long _scheduledWakeAtUtcTicks;
    private int _isRefillingSenderAccounts;
    private int _refillStartOffset;
    private int _limitStateDirty;
    private int _quotaStateDirty = 1;
    private int _disposed;
    private readonly Task _dispatcher;
    private Task _refillTask = Task.CompletedTask;

    public SendingTasksManager(
        IServiceProvider provider,
        SenderAccountsManager senderAccountsManager,
        UserGroupTasksPools userGroupTasksPools,
        IOptions<SendingQuotaOptions> quotas,
        IOptions<SenderAccountSupplyOptions> senderAccountSupply,
        TimeProvider timeProvider,
        SendingLimitPolicies limitPolicies,
        ISendRateLimiter rateLimiter
    )
    {
        _provider = provider;
        _senderAccountsManager = senderAccountsManager;
        _userGroupTasksPools = userGroupTasksPools;
        _quotas = quotas.Value;
        _senderAccountSupply = senderAccountSupply.Value;
        _timeProvider = timeProvider;
        _limitPolicies = limitPolicies;
        _rateLimiter = rateLimiter;
        _limitPolicies.Changed += OnLimitPolicyChanged;
        _quotas.Validate();
        _senderAccountSupply.Validate();
        _dispatcher = DispatchLoopAsync(_shutdown.Token);
    }

    public int RunningTasksCount => _workers.Count;

    public void RegisterTenant(long userId, long organizationId)
    {
        _userOrganizations[userId] = organizationId;
        Interlocked.Exchange(ref _quotaStateDirty, 1);
    }

    public Task StartSendingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _wakeUps.Writer.TryWrite(true);
        return Task.CompletedTask;
    }

    private async Task DispatchLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _wakeUps.Reader.WaitToReadAsync(cancellationToken))
            {
                while (_wakeUps.Reader.TryRead(out _)) { }
                try
                {
                    await DispatchAvailableWorkers(cancellationToken);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger.Error("发件调度失败，将重新调度", exception);
                    Interlocked.Exchange(ref _quotaStateDirty, 1);
                    await Task.Delay(TimeSpan.FromSeconds(2), _timeProvider, cancellationToken);
                    _wakeUps.Writer.TryWrite(true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.Error("发件调度器异常退出", exception);
        }
    }

    private async Task RunWorkerAsync(
        SenderAccountKey key,
        SenderEmailAddress senderAccount,
        Task<bool> startGate,
        CancellationToken cancellationToken
    )
    {
        if (!await startGate)
            return;
        _logger.Info($"开始执行发件任务: {key} {senderAccount.Email}");
        try
        {
            // 一个工作槽只执行一次发送尝试，结束后重新参加组织、用户和组公平调度。
            // 冷却资格由调度器管理，因此这里不会因单个发件箱的冷却长期占住槽位。
            await using var scope = _provider.CreateAsyncScope();
            var sendingContext = scope
                .ServiceProvider.GetRequiredService<Contexts.SendingContext>()
                .SetSenderAccount(senderAccount);
            var pipeline = scope.ServiceProvider.GetRequiredService<ISendingPipeline>();
            sendingContext.CancellationToken = cancellationToken;
            await pipeline.Handle(sendingContext);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.Error($"发件箱 {key} 发件任务异常终止", exception);
        }
        finally
        {
            senderAccount.MarkTaskStopped();
            _workers.TryRemove(key, out _);
            _wakeUps.Writer.TryWrite(true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _limitPolicies.Changed -= OnLimitPolicyChanged;
        _wakeUps.Writer.TryComplete();
        await _shutdown.CancelAsync();
        lock (_scheduledWakeLock)
        {
            _scheduledWake?.Cancel();
            _scheduledWake?.Dispose();
            _scheduledWake = null;
        }
        try
        {
            await _dispatcher;
            await _refillTask;
            await Task.WhenAll(_workers.Values.Select(x => x.Task));
        }
        catch (OperationCanceledException) { }
        _shutdown.Dispose();
    }

    private void OnLimitPolicyChanged()
    {
        Interlocked.Exchange(ref _limitStateDirty, 1);
        Interlocked.Exchange(ref _quotaStateDirty, 1);
        _wakeUps.Writer.TryWrite(true);
    }

    private void ResetLimitBlocks()
    {
        foreach (var sender in _senderAccountsManager.Values)
        {
            sender.SetRateBlockedUntil(DateTimeOffset.MinValue, string.Empty);
            sender.ClearQuotaBlock();
        }
    }

    private long GetOrganizationId(long userId) =>
        _userOrganizations.TryGetValue(userId, out var organizationId) ? organizationId : 0;

    private void StartSenderAccountRefill(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _isRefillingSenderAccounts, 1, 0) != 0)
            return;
        _refillTask = RefillSenderAccountsAsync(cancellationToken);
    }

    private async Task RefillSenderAccountsAsync(CancellationToken cancellationToken)
    {
        var addedAny = false;
        try
        {
            var readyTarget = _quotas.SystemHardLimit * _senderAccountSupply.ReadyTargetMultiplier;
            while (
                _senderAccountsManager.Count < _senderAccountSupply.MaxTrackedSenderAccounts
                && GetReadyCandidateCount(_timeProvider.GetUtcNow()) < readyTarget
            )
            {
                var addedInRound = await RefillSenderAccountRoundAsync(
                    readyTarget,
                    cancellationToken
                );
                if (addedInRound == 0)
                    break;
                addedAny = true;
                Interlocked.Exchange(ref _quotaStateDirty, 1);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.Error("补充发件箱目录失败", exception);
            await Task.Delay(TimeSpan.FromSeconds(2), _timeProvider, cancellationToken);
            _wakeUps.Writer.TryWrite(true);
        }
        finally
        {
            Interlocked.Exchange(ref _isRefillingSenderAccounts, 0);
            if (addedAny)
                _wakeUps.Writer.TryWrite(true);
        }
    }

    private async Task<int> RefillSenderAccountRoundAsync(
        int readyTarget,
        CancellationToken cancellationToken
    )
    {
        var addedInRound = 0;
        await using var scope = _provider.CreateAsyncScope();
        var sendingContext = scope.ServiceProvider.GetRequiredService<Contexts.SendingContext>();
        var groupTasks = _userGroupTasksPools
            .Values.SelectMany(userPool => userPool.GetTasks())
            .OrderBy(groupTask => groupTask.UserId)
            .ThenBy(groupTask => groupTask.SendingGroupId)
            .ToList();
        if (groupTasks.Count == 0)
            return 0;

        var startOffset =
            (uint)Interlocked.Increment(ref _refillStartOffset) % (uint)groupTasks.Count;
        var readyShortage = Math.Max(
            1,
            readyTarget - GetReadyCandidateCount(_timeProvider.GetUtcNow())
        );
        var fairBatchSize = Math.Max(
            1,
            Math.Min(
                _senderAccountSupply.CatalogPageSize,
                (readyShortage + groupTasks.Count - 1) / groupTasks.Count
            )
        );
        for (var offset = 0; offset < groupTasks.Count; offset++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var groupTask = groupTasks[
                (int)((startOffset + (uint)offset) % (uint)groupTasks.Count)
            ];
            var remainingCapacity =
                _senderAccountSupply.MaxTrackedSenderAccounts - _senderAccountsManager.Count;
            if (remainingCapacity <= 0)
                break;
            addedInRound += await groupTask.LoadNextSharedSenderAccountPage(
                sendingContext,
                Math.Min(remainingCapacity, fairBatchSize)
            );
            if (GetReadyCandidateCount(_timeProvider.GetUtcNow()) >= readyTarget)
                break;
        }

        return addedInRound;
    }

    private int GetReadyCandidateCount(DateTimeOffset utcNow)
    {
        var readyCount = 0;
        foreach (var senderAccount in _senderAccountsManager.Values)
        {
            if (
                senderAccount.IsEligible(utcNow)
                && _userGroupTasksPools.TryGetValue(senderAccount.UserId, out var userTasksPool)
                && userTasksPool.MatchReadyEmailItem(senderAccount)
            )
                readyCount++;
        }
        return readyCount;
    }

    private void ScheduleWake(DateTimeOffset wakeAtUtc, CancellationToken cancellationToken)
    {
        CancellationTokenSource scheduledWake;
        lock (_scheduledWakeLock)
        {
            if (
                _scheduledWake is { IsCancellationRequested: false }
                && _scheduledWakeAtUtcTicks <= wakeAtUtc.UtcTicks
            )
                return;
            _scheduledWake?.Cancel();
            _scheduledWake?.Dispose();
            scheduledWake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _scheduledWake = scheduledWake;
            _scheduledWakeAtUtcTicks = wakeAtUtc.UtcTicks;
        }

        _ = WakeAtAsync(wakeAtUtc, scheduledWake);
    }

    private async Task WakeAtAsync(DateTimeOffset wakeAtUtc, CancellationTokenSource scheduledWake)
    {
        try
        {
            var delay = wakeAtUtc - _timeProvider.GetUtcNow();
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _timeProvider, scheduledWake.Token);
            if (wakeAtUtc.UtcDateTime.TimeOfDay == TimeSpan.Zero)
                await ResumeQuotaWaitingGroupsAsync(scheduledWake.Token);
            _wakeUps.Writer.TryWrite(true);
        }
        catch (OperationCanceledException) when (scheduledWake.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.Error("发件唤醒失败", exception);
            Interlocked.Exchange(ref _quotaStateDirty, 1);
            _wakeUps.Writer.TryWrite(true);
        }
        finally
        {
            lock (_scheduledWakeLock)
            {
                if (ReferenceEquals(_scheduledWake, scheduledWake))
                {
                    _scheduledWake.Dispose();
                    _scheduledWake = null;
                    _scheduledWakeAtUtcTicks = 0;
                }
            }
        }
    }

    private async Task ResumeQuotaWaitingGroupsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _provider.CreateAsyncScope();
        var sqlContext = scope.ServiceProvider.GetRequiredService<SqlContext>();
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        await sqlContext
            .SendingGroups.Where(group =>
                group.Status == SendingGroupStatus.WaitingForQuotaReset
                && group.ResumeAtUtc <= utcNow
            )
            .ExecuteUpdateAsync(
                setters =>
                    setters
                        .SetProperty(group => group.Status, SendingGroupStatus.Sending)
                        .SetProperty(group => group.StatusReason, (string?)null)
                        .SetProperty(group => group.ResumeAtUtc, (DateTime?)null),
                cancellationToken
            );
    }
}
