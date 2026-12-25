using System.Net;
using MailKit.Net.Proxy;

namespace UzonMail.CorePlugin.Services.SendCore.Proxies.Clients
{
    /// <summary>
    /// IProxyClient 适配器
    /// </summary>
    /// <param name="proxyHandler"></param>
    /// <param name="proxyClient"></param>
    public class ProxyClientAdapter(IProxyHandler proxyHandler, IProxyClient proxyClient)
        : IProxyClient
    {
        #region 接口实现
        public NetworkCredential? ProxyCredentials => proxyClient.ProxyCredentials;

        public string ProxyHost => proxyClient.ProxyHost;

        public int ProxyPort => proxyClient.ProxyPort;

        public IPEndPoint? LocalEndPoint
        {
            get => proxyClient.LocalEndPoint;
            set => proxyClient.LocalEndPoint = value;
        }

        public Stream Connect(string host, int port, CancellationToken cancellationToken = default)
        {
            return proxyClient.Connect(host, port, cancellationToken);
        }

        public Stream Connect(
            string host,
            int port,
            int timeout,
            CancellationToken cancellationToken = default
        )
        {
            return proxyClient.Connect(host, port, timeout, cancellationToken);
        }

        public Task<Stream> ConnectAsync(
            string host,
            int port,
            CancellationToken cancellationToken = default
        )
        {
            return proxyClient.ConnectAsync(host, port, cancellationToken);
        }

        public Task<Stream> ConnectAsync(
            string host,
            int port,
            int timeout,
            CancellationToken cancellationToken = default
        )
        {
            return proxyClient.ConnectAsync(host, port, timeout, cancellationToken);
        }
        #endregion

        #region 额外的接口
        public void MarkHealthless()
        {
            proxyHandler.MarkHealthless();
        }

        /// <summary>
        /// 是否可用
        /// </summary>
        public bool IsEnable => proxyHandler.IsEnable();

        /// <summary>登记已放行的实际传输尝试，选择或等待出口不会消耗使用次数。</summary>
        public void RecordUsage(string email) => proxyHandler.RecordUsage(email);
        #endregion
    }
}
