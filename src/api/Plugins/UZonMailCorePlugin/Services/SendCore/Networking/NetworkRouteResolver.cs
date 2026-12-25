using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Networking;

public sealed class NetworkRouteResolver(
    IServiceProvider serviceProvider,
    IProxiesManager proxiesManager
) : INetworkRouteResolver, IScopedService<INetworkRouteResolver>
{
    public async Task<NetworkRouteResolution> ResolveAsync(
        NetworkRouteRequest request,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hasProxy = request.ExplicitProxyId > 0 || request.AvailableProxyIds.Count > 0;
        if (request.SendingProtocol == SendingProtocol.MicrosoftGraph)
        {
            return hasProxy
                ? NetworkRouteResolution.Failure("Outlook Graph 发件不支持代理配置")
                : NetworkRouteResolution.Success(NetworkRoute.Direct);
        }

        if (!hasProxy)
            return NetworkRouteResolution.Success(NetworkRoute.Direct);

        var handler = await proxiesManager.GetProxyHandler(
            serviceProvider,
            request.SenderAccount.UserId,
            request.MatchAddress,
            request.ExplicitProxyId,
            [.. request.AvailableProxyIds]
        );
        if (handler is null)
            return NetworkRouteResolution.Failure("已配置代理，但没有匹配到可用代理");

        cancellationToken.ThrowIfCancellationRequested();
        if (
            request.PreviousEgress != null
            && request.ExplicitProxyId <= 0
            && request.AvailableProxyIds.Count > 1
        )
        {
            var alternative = await proxiesManager.GetAlternativeAsync(
                serviceProvider,
                request.SenderAccount.UserId,
                request.MatchAddress,
                request.AvailableProxyIds,
                request.PreviousEgress
            );
            if (alternative != null)
                handler = alternative;
        }
        var selected = handler is Proxies.Clients.ProxyHandlersCluster pool
            ? await pool.SelectProxyClientAsync(
                serviceProvider,
                request.MatchAddress,
                request.SenderAccount.UserId,
                cancellationToken,
                request.PreviousEgress
            )
            : await handler.SelectProxyClientAsync(
                serviceProvider,
                request.MatchAddress,
                request.SenderAccount.UserId,
                cancellationToken
            );
        if (selected.RetryAtUtc is { } retryAt)
            return new(false, null, SendFailureKind.RateLimited, "代理出口发送速率限制", retryAt);
        var client = selected.Client;
        if (client is null)
            return NetworkRouteResolution.Failure($"代理 {handler.Id} 当前没有可用端点");

        var kind = handler.IsDynamic ? NetworkRouteKind.DynamicProxy : NetworkRouteKind.StaticProxy;
        var identity = $"{handler.Id}:{client.ProxyHost}:{client.ProxyPort}";
        return NetworkRouteResolution.Success(new NetworkRoute(kind, identity, client));
    }
}
