using UzonMail.Utils.Plugin;

namespace UzonMail.Server.HostedServices;

/// <summary>在 HTTP 和后台服务启动前，按插件注册顺序执行数据库迁移。</summary>
public sealed class StartupDatabaseMigrationService(IServiceScopeFactory scopeFactory)
    : IHostedLifecycleService
{
    /// <inheritdoc />
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var migrations = scope.ServiceProvider.GetServices<IStartupDatabaseMigration>();
        foreach (var migration in migrations)
        {
            await migration.MigrateAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
