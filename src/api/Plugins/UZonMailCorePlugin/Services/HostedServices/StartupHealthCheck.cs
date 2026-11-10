using Microsoft.Extensions.Diagnostics.HealthChecks;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.HostedServices;

/// <summary>报告宿主及启动初始化是否已完成，不探测外部依赖。</summary>
public sealed class StartupHealthCheck(IHostApplicationLifetime lifetime)
    : IHealthCheck,
        ISingletonService
{
    private volatile bool _initialized;

    /// <summary>仅在全部启动初始化成功完成后调用。</summary>
    public void MarkInitialized() => _initialized = true;

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    ) =>
        Task.FromResult(
            _initialized
            && lifetime.ApplicationStarted.IsCancellationRequested
            && !lifetime.ApplicationStopping.IsCancellationRequested
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy()
        );
}
