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
using UzonMail.CorePlugin.Services.SendCore.Utils;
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
    /// <summary>
    /// 一次发件任务
    /// 不同的发件任务包含不同的数据库上下文，保证上下文不重复使用
    /// 包含发件组和收件内容
    /// 请调用 <seealso cref="Create(SendingContext, long)"/> 方法创建实例
    /// </summary>
    /// <remarks>
    /// </remarks>
    public partial class GroupTask(
        SenderAccountRuntimeFactory senderAccountRuntimeFactory,
        ISendItemReaderPool readerPool,
        ISendPayloadReader payloadReader,
        ISendLeaseStore leaseStore,
        ISendingWorkerCoordinator workerCoordinator,
        EmailTemplateCacheLeaseManager templateCacheLeaseManager,
        IOptions<SendingQuotaOptions> quotaOptions,
        IOptions<SenderAccountSupplyOptions> senderAccountSupplyOptions,
        TimeProvider timeProvider
    ) : ITransientService
    {
        private static readonly ILog _logger = LogManager.GetLogger(typeof(GroupTask));
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private SendItemReaderSession? _reader;
        private bool _startNotified;
        private long _lastProgress;

        internal bool ShouldPublishProgress()
        {
            var now = Environment.TickCount64;
            var previous = Interlocked.Read(ref _lastProgress);
            return now - previous >= 250
                && Interlocked.CompareExchange(ref _lastProgress, now, previous) == previous;
        }

        private readonly ConcurrentDictionary<long, DelayedItem> _delayedItems = [];
        private readonly ConcurrentDictionary<long, SendLease> _activeLeases = [];
        private readonly CancellationTokenSource _lifetime = new();
        private int _closed;
        private readonly SemaphoreSlim _senderAccountCatalogLock = new(1, 1);
        private List<long> _senderAccountGroupIds = [];
        private long _sharedSenderAccountCursor;
        private bool _isSharedSenderAccountCatalogCompleted;

        private sealed class DelayedItem(SendItemDescriptor descriptor)
        {
            public SendItemDescriptor Descriptor { get; } = descriptor;
            public Task Task { get; set; } = Task.CompletedTask;
        }

        /// <summary>
        /// 创建一个发件任务
        /// </summary>
        /// <param name="ctx"></param>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        public static async Task<GroupTask?> Create(SendingContext ctx, long sendingGroupId)
        {
            var groupTask = ctx.Provider.GetRequiredService<GroupTask>();
            // 初始化基本参数
            groupTask.SetSendingGroupId(sendingGroupId);
            try
            {
                // 初始化组
                if (await groupTask.InitSendingGroup(ctx))
                    return groupTask;

                await groupTask.CloseAsync();
                return null;
            }
            catch
            {
                await groupTask.CloseAsync();
                throw;
            }
        }

        #region 属性
        /// <summary>
        /// 组 id
        /// </summary>
        public long SendingGroupId { get; private set; }

        /// <summary>
        /// 通过组 id 获取的组
        /// </summary>
        private SendingGroup _sendingGroup = null!;

        /// <summary>
        /// 所属用户
        /// </summary>
        public long UserId { get; private set; }

        /// <summary>
        /// 发件项数据
        /// 此处只保存自由发件的项
        /// 若指定发件箱，数据 id 会保存在 senderAccount 中
        /// </summary>
        private readonly SendItemQueue _sendItemQueue = new();

        /// <summary>
        /// 可用的代理
        /// </summary>
        private List<long> ProxyIds { get; set; } = [];

        /// <summary>
        /// 发件组模板解析器
        /// </summary>
        private SendingGroupTemplateResolver? _templateResolver;

        /// <summary>
        /// 是否应该释放
        /// </summary>
        public bool ShouldDispose =>
            _sendItemQueue.Count == 0
            && _delayedItems.IsEmpty
            && _reader is not { IsCompleted: false };

        public CancellationToken CancellationToken => _lifetime.Token;

        public int ReadyCount => _sendItemQueue.ReadyCount;

        public int ActiveCount => _sendItemQueue.ActiveCount;

        public int DelayedCount => _delayedItems.Count;

        /// <summary>
        /// 任务开始日期
        /// </summary>
        private readonly DateTime _startDate = DateTime.UtcNow;
        #endregion

        #region 初始化
        public void SetSendingGroupId(long sendingGroupId)
        {
            SendingGroupId = sendingGroupId;
        }
        #endregion

        /// <summary>
        /// 初始化发件组信息
        /// 只能被调用一次
        /// </summary>
        /// <param name="sendingContext"></param>
        /// <returns></returns>
        private async Task<bool> InitSendingGroup(SendingContext sendingContext)
        {
            var sqlContext = sendingContext.Provider.GetRequiredService<SqlContext>();

            // 获取完整的邮件组
            var sendingGroup = await sqlContext
                .SendingGroups.AsNoTracking()
                .Where(x => x.Id == SendingGroupId)
                .Include(x => x.Templates)
                .FirstOrDefaultAsync();

            if (sendingGroup == null)
            {
                _logger.Error($"发件组 {SendingGroupId} 不存在");
                return false;
            }
            // 保存发件组
            _sendingGroup = sendingGroup;

            // 将收件箱重置为空，方便垃圾回收
            sendingGroup.Recipients = [];

            // 更新用户 id
            UserId = sendingGroup.UserId;

            // 将公共的发件箱添加到发件池中
            // 邮件级别的发件箱在初始化发送项时，再添加
            _senderAccountGroupIds =
                sendingGroup.SenderAccountGroups?.Select(group => group.Id).ToList() ?? [];
            ProxyIds = sendingGroup.ProxyIds ?? [];
            await LoadNextSharedSenderAccountPage(sendingContext);

            // 更新代理缓存
            var proxyManager = sendingContext.Provider.GetRequiredService<IProxiesManager>();
            await proxyManager.UpdateUserProxies(sendingContext.Provider, UserId);

            // 模板内容由全局缓存管理，当前任务只保存选择规则和租约。
            _templateResolver = new SendingGroupTemplateResolver(UserId, templateCacheLeaseManager);
            // 添加组的通用模板
            _templateResolver.AddSendingGroupTemplates(
                _sendingGroup.Templates!.ConvertAll(x => x.Id)
            );

            return true;
        }

        /// <summary>
        /// 将新的发件箱添加到发件池中
        /// 会自动去重
        /// </summary>
        /// <param name="sendingContext"></param>
        /// <param name="senderAccounts"></param>
        /// <param name="senderAccountGroup"></param>
        /// <returns></returns>
        /// <summary>
        /// 从共享发件箱目录继续读取一页，并返回实际注册数量。
        /// </summary>
        public async Task<int> LoadNextSharedSenderAccountPage(
            SendingContext sendingContext,
            int maxCount = int.MaxValue
        )
        {
            if (_isSharedSenderAccountCatalogCompleted)
                return 0;

            await _senderAccountCatalogLock.WaitAsync(_lifetime.Token);
            try
            {
                if (_isSharedSenderAccountCatalogCompleted)
                    return 0;

                var sqlContext = sendingContext.Provider.GetRequiredService<SqlContext>();
                var directlyLinkedSenderAccounts = sqlContext
                    .SendingGroups.AsNoTracking()
                    .Where(group => group.Id == SendingGroupId)
                    .SelectMany(group => group.SenderAccounts);
                var groupedSenderAccounts = sqlContext
                    .SenderAccounts.AsNoTracking()
                    .Where(senderAccount =>
                        _senderAccountGroupIds.Contains(senderAccount.EmailAccount.EmailGroupId)
                    );
                var pageSize = Math.Min(senderAccountSupplyOptions.Value.CatalogPageSize, maxCount);
                if (pageSize <= 0)
                    return 0;
                var senderAccounts = await directlyLinkedSenderAccounts
                    .Union(groupedSenderAccounts)
                    .Where(senderAccount =>
                        senderAccount.Id > _sharedSenderAccountCursor
                        && senderAccount.EmailAccount.UserId == UserId
                        && (ProxyIds.Count == 0 || senderAccount.Protocol == SendingProtocol.Smtp)
                        && senderAccount.Status == SenderAccountStatus.Valid
                    )
                    .OrderBy(senderAccount => senderAccount.Id)
                    .Take(pageSize)
                    .Include(senderAccount => senderAccount.EmailAccount)
                    .ThenInclude(emailAccount => emailAccount.OAuthCredential)
                    .Include(senderAccount => senderAccount.SmtpCredential)
                    .ToListAsync(_lifetime.Token);

                if (senderAccounts.Count > 0)
                    _sharedSenderAccountCursor = senderAccounts[^1].Id;
                _isSharedSenderAccountCatalogCompleted = senderAccounts.Count < pageSize;

                var container = sendingContext.Provider.GetRequiredService<SenderAccountsManager>();
                foreach (var senderAccount in senderAccounts)
                {
                    container.AddSenderAccount(
                        senderAccountRuntimeFactory.Create(
                            senderAccount,
                            SendingGroupId,
                            SenderEmailAddressType.Shared
                        )
                    );
                }

                return senderAccounts.Count;
            }
            finally
            {
                _senderAccountCatalogLock.Release();
            }
        }

        /// <summary>
        /// 初始化发件组的发件项
        /// 允许被被多次调用，该接口会查找 SendingItemStatus.CanSend 的项
        /// 多次调用的场景: 重发部分发件项
        /// </summary>
        /// <param name="sendingContext"></param>
        /// <param name="sendingItemIds">只发送特定的发件项</param>
        /// <returns></returns>
        public async Task<bool> InitSendingItems(
            SendingContext sendingContext,
            List<long>? sendingItemIds
        )
        {
            await _initLock.WaitAsync();
            try
            {
                var sqlContext = sendingContext.Provider.GetRequiredService<SqlContext>();
                if (_reader == null)
                {
                    _reader = readerPool.Open(SendingGroupId, sendingItemIds, includePending: true);
                    await LoadNextPage(sendingContext);
                }
                else if (sendingItemIds is { Count: > 0 })
                {
                    // 运行中的部分重发来自显式 ID，本身已在请求内存中，按页读取即可。
                    foreach (var ids in sendingItemIds.Distinct().Chunk(100))
                    {
                        var descriptors = await sqlContext
                            .SendingItems.AsNoTracking()
                            .Where(x => x.SendingGroupId == SendingGroupId && ids.Contains(x.Id))
                            .ExcludeHardBounceItems()
                            .Where(x =>
                                x.Status == SendingItemStatus.Created
                                || x.Status == SendingItemStatus.Pending
                            )
                            .OrderBy(x => x.SenderAccountId)
                            .ThenBy(x => x.Id)
                            .Select(x => new SendItemDescriptor(
                                x.Id,
                                x.SendingGroupId,
                                x.SenderAccountId,
                                x.TriedCount,
                                x.RetryAtUtc
                            ))
                            .ToListAsync();
                        await RegisterDescriptors(sendingContext, descriptors);
                    }
                }

                // 更新当前发件组的数据
                await UpdateSendingGroupInfo(sqlContext, SendingGroupId);
                if (_sendingGroup.Status != SendingGroupStatus.Sending)
                    return false;

                // 通知用户，任务已开始
                if (!_startNotified)
                {
                    _startNotified = true;
                    await sendingContext
                        .HubClient.GetUserClient(UserId)
                        .SendingGroupProgressChanged(
                            new SendingGroupProgressArg(_sendingGroup, _startDate)
                            {
                                ProgressType = ProgressType.Start
                            }
                        );
                }

                return true;
            }
            finally
            {
                _initLock.Release();
            }
        }

        /// <summary>
        /// 更新发件组信息，并保存到数据库中
        /// </summary>
        /// <param name="sqlContext"></param>
        /// <param name="sendingGroupId"></param>
        /// <returns></returns>
        private async Task UpdateSendingGroupInfo(SqlContext sqlContext, long sendingGroupId)
        {
            // 获取成功数、失败数、总数
            var sendingGroup = await SendingGroupUpdater.UpdateSendingGroupSentInfo(
                sqlContext,
                sendingGroupId
            );
            // 组状态由任务池在注册时写入。这里仅同步最新进度。
            _sendingGroup.Status = sendingGroup.Status;
            _sendingGroup.TotalCount = sendingGroup.TotalCount;
            _sendingGroup.SuccessCount = sendingGroup.SuccessCount;
            _sendingGroup.SentCount = sendingGroup.SentCount;
            _sendingGroup.PartialSuccessCount = sendingGroup.PartialSuccessCount;
            _sendingGroup.AwaitingConfirmationCount = sendingGroup.AwaitingConfirmationCount;
            _sendingGroup.SendStartDate = sendingGroup.SendStartDate;
        }
    }
}
