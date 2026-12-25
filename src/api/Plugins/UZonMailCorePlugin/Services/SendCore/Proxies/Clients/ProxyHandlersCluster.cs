using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using log4net;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.Proxies.ProxyTesters;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Settings;

namespace UzonMail.CorePlugin.Services.SendCore.Proxies.Clients
{
    /// <summary>
    /// 动态代理池基类。
    /// </summary>
    public abstract class ProxyHandlersCluster : IProxyHandler, IProxyResourceCleaner
    {
        private static readonly ILog _logger = LogManager.GetLogger(typeof(ProxyHandlersCluster));
        private readonly ConcurrentDictionary<string, ProxyHandler> _handlers = [];
        private readonly SemaphoreSlim _refreshLock = new(1, 1);
        private readonly int _minimumCount = 1;
        private DateTime _retryAtUtc;
        public string Id => ProxyInfo.Id > 0 ? ProxyInfo.Id.ToString() : ProxyInfo.ObjectId;
        public bool IsDynamic => true;
        internal string ConfigurationUrl => ProxyInfo.Url;
        public int Priority => ProxyInfo.Priority;
        public long UserId { get; private set; }
        protected Proxy ProxyInfo { get; private set; } = null!;
        private volatile bool _disposed;

        protected abstract Task<List<ProxyHandler>> GetProxyHandlersAsync(
            IServiceProvider serviceProvider,
            CancellationToken cancellationToken
        );

        public async Task<ProxyClientAdapter?> GetProxyClientAsync(
            IServiceProvider serviceProvider,
            string email
        ) => (await SelectProxyClientAsync(serviceProvider, email, UserId)).Client;

        public async Task<ProxyClientSelection> SelectProxyClientAsync(
            IServiceProvider serviceProvider,
            string email,
            long userId,
            CancellationToken cancellationToken = default,
            string? previousEgress = null
        )
        {
            if (_disposed)
                return new(null);
            CleanupExpiredResources();
            if (_handlers.Count < _minimumCount)
                await UpdateProxyHandlers(serviceProvider, cancellationToken);
            var selected = await SelectMatchedHandler(
                serviceProvider,
                email,
                userId,
                cancellationToken,
                previousEgress
            );
            if (selected.Handler is null)
                return new(null, selected.RetryAtUtc);
            return new(await selected.Handler.GetProxyClientAsync(serviceProvider, email));
        }

        private async Task<(
            ProxyHandler? Handler,
            DateTimeOffset? RetryAtUtc
        )> SelectMatchedHandler(
            IServiceProvider services,
            string email,
            long userId,
            CancellationToken cancellationToken,
            string? previousEgress
        )
        {
            if (_handlers.IsEmpty)
                return (null, null);
            var limiter = services.GetRequiredService<ISendRateLimiter>();
            var policy = await services
                .GetRequiredService<SendingLimitPolicies>()
                .ReadAsync(services.GetRequiredService<SqlContext>(), userId, cancellationToken);
            DateTimeOffset? earliest = null;
            foreach (
                var handler in _handlers
                    .Values.Where(handler => handler.IsMatch(email) && handler.IsEnable())
                    .OrderBy(handler =>
                        NetworkRoute.NormalizeEgress(handler.Host) == previousEgress
                    )
                    .ThenByDescending(handler => handler.Priority)
            )
            {
                var decision = limiter.PeekRoute(
                    policy,
                    email,
                    NetworkRoute.NormalizeEgress(handler.Host)
                );
                if (decision.IsAllowed)
                    return (handler, null);
                if (earliest is null || decision.RetryAtUtc < earliest)
                    earliest = decision.RetryAtUtc;
            }
            return (null, earliest);
        }

        private async Task UpdateProxyHandlers(
            IServiceProvider serviceProvider,
            CancellationToken cancellationToken
        )
        {
            await _refreshLock.WaitAsync(cancellationToken);
            try
            {
                if (_disposed || !_handlers.IsEmpty || DateTime.UtcNow < _retryAtUtc)
                    return;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken
                );
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var handlers = await GetProxyHandlersAsync(serviceProvider, timeout.Token);
                await Parallel.ForEachAsync(
                    handlers,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = 4,
                        CancellationToken = timeout.Token
                    },
                    async (handler, _) => await handler.HealthCheck()
                );
                foreach (var handler in handlers)
                {
                    if (_disposed || !handler.IsEnable())
                    {
                        handler.DisposeHandler();
                        continue;
                    }

                    if (_handlers.TryGetValue(handler.Id, out var existOne))
                    {
                        if (_handlers.TryUpdate(handler.Id, handler, existOne))
                            existOne.DisposeHandler();
                        else
                            handler.DisposeHandler();
                    }
                    else if (!_handlers.TryAdd(handler.Id, handler))
                    {
                        handler.DisposeHandler();
                    }
                }

                if (_handlers.IsEmpty)
                    MarkHealthless();
                else
                    _retryAtUtc = default;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                MarkHealthless();
                _logger.Warn($"动态代理 {Id} 更新失败");
                _logger.Warn(ex.GetType().Name);
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        public bool IsMatch(string email)
        {
            if (ProxyInfo == null)
                return false;

            if (string.IsNullOrEmpty(ProxyInfo.MatchRegex))
                return true;

            try
            {
                return Regex.IsMatch(
                    email,
                    ProxyInfo.MatchRegex,
                    RegexOptions.None,
                    TimeSpan.FromMilliseconds(100)
                );
            }
            catch
            {
                return false;
            }
        }

        public bool IsEnable()
        {
            return !_disposed && ProxyInfo?.IsActive == true;
        }

        public void Update(
            Proxy proxy,
            ProxyZoneType proxyZoneType = ProxyZoneType.Default,
            int expireSeconds = int.MaxValue,
            int maxUsedCountPerDomain = -1,
            long userId = 0
        )
        {
            ProxyInfo = proxy;
            if (userId > 0)
                UserId = userId;

            _disposed = false;
            _retryAtUtc = default;
        }

        public void MarkHealthless()
        {
            _retryAtUtc = DateTime.UtcNow.AddSeconds(5);
        }

        public void CleanupExpiredResources()
        {
            foreach (
                var handler in _handlers.Values.Where(x => !x.IsEnable() || x.IsExpired).ToList()
            )
            {
                if (
                    _handlers.TryRemove(new KeyValuePair<string, ProxyHandler>(handler.Id, handler))
                )
                    handler.DisposeHandler();
            }
        }

        public void DisposeHandler()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var handler in _handlers.Values)
                handler.DisposeHandler();
            _handlers.Clear();
        }

        protected ProxyHandler CreateProxyHandler(
            IServiceProvider serviceProvider,
            Proxy proxy,
            ProxyZoneType proxyZoneType,
            int expireSeconds
        )
        {
            var handler = serviceProvider.GetRequiredService<ProxyHandler>();
            handler.Update(proxy, proxyZoneType, expireSeconds, userId: UserId);
            return handler;
        }

        protected int GetExpireMinutes(string url)
        {
            var match = Regex.Match(url, "expireMinutes=(\\d+)");
            if (!match.Success && ProxyInfo != null)
                match = Regex.Match(ProxyInfo.Url, "expireMinutes=(\\d+)");

            return match.Success && int.TryParse(match.Groups[1].Value, out var minutes)
                ? Math.Clamp(minutes, 1, 1440)
                : 5;
        }

        protected string GetProtocol(string url)
        {
            var match = Regex.Match(url, "protocol=(socks4|socks5|http|https)");
            if (!match.Success && ProxyInfo != null)
                match = Regex.Match(ProxyInfo.Url, "protocol=(socks4|socks5|http|https)");

            return match.Success ? match.Groups[1].Value : "socks5";
        }
    }
}
