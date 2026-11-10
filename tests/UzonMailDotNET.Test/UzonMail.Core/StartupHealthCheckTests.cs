using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using UzonMail.CorePlugin;
using UzonMail.CorePlugin.Services.HostedServices;

namespace UzonMailDotNET.Test.UzonMail.Core;

/// <summary>启动就绪必须同时满足宿主生命周期及初始化完成。</summary>
[TestClass]
public sealed class StartupHealthCheckTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedOrCanceledInitializationNeverBecomesHealthy(bool canceled)
    {
        using var lifetime = new TestLifetime();
        lifetime.Started.Cancel();
        var health = new StartupHealthCheck(lifetime);
        var services = new ServiceCollection();
        services.AddSingleton<IScopedServiceAfterStarting>(new FailedInitializer(canceled));
        using var provider = services.BuildServiceProvider();
        using var startup = new HostedServiceStartup(
            provider.GetRequiredService<IServiceScopeFactory>(),
            health
        );
        var failed = false;
        try
        {
            await startup.StartAsync(CancellationToken.None);
            Assert.IsNotNull(startup.ExecuteTask);
            await startup.ExecuteTask;
        }
        catch (InvalidOperationException)
        {
            failed = true;
        }
        catch (OperationCanceledException)
        {
            failed = true;
        }
        Assert.IsTrue(failed);
        Assert.AreEqual(HealthStatus.Unhealthy, (await health.CheckHealthAsync(new())).Status);
    }

    private sealed class FailedInitializer(bool canceled) : IScopedServiceAfterStarting
    {
        public int Order => 0;

        public Task ExecuteAsync(CancellationToken stoppingToken) =>
            canceled
                ? Task.FromCanceled(new CancellationToken(true))
                : Task.FromException(new InvalidOperationException("Initialization failed"));
    }

    [TestMethod]
    public async Task AnonymousEndpointReportsInitializationOverHttp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<StartupHealthCheck>();
        builder.Services.AddHealthChecks().AddCheck<StartupHealthCheck>("startup");
        await using var app = builder.Build();
        new PluginSetup().ConfigureApp(app);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new Uri(app.Urls.Single()),
                Timeout = TimeSpan.FromSeconds(3)
            };
            using var pending = await client.GetAsync("/api/v1/health");
            Assert.AreEqual(System.Net.HttpStatusCode.ServiceUnavailable, pending.StatusCode);
            Assert.AreEqual("Unhealthy", await pending.Content.ReadAsStringAsync());
            app.Services.GetRequiredService<StartupHealthCheck>().MarkInitialized();
            using var ready = await client.GetAsync("/api/v1/health");
            Assert.AreEqual(System.Net.HttpStatusCode.OK, ready.StatusCode);
            Assert.AreEqual("Healthy", await ready.Content.ReadAsStringAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [TestMethod]
    public async Task HealthRequiresInitializationAndRunningHost()
    {
        using var lifetime = new TestLifetime();
        var health = new StartupHealthCheck(lifetime);
        Assert.AreEqual(HealthStatus.Unhealthy, (await health.CheckHealthAsync(new())).Status);
        lifetime.Started.Cancel();
        Assert.AreEqual(HealthStatus.Unhealthy, (await health.CheckHealthAsync(new())).Status);
        health.MarkInitialized();
        Assert.AreEqual(HealthStatus.Healthy, (await health.CheckHealthAsync(new())).Status);
        lifetime.StopApplication();
        Assert.AreEqual(HealthStatus.Unhealthy, (await health.CheckHealthAsync(new())).Status);
    }

    [TestMethod]
    public async Task InitializationAloneDoesNotMeanHostStarted()
    {
        using var lifetime = new TestLifetime();
        var health = new StartupHealthCheck(lifetime);
        health.MarkInitialized();
        Assert.AreEqual(HealthStatus.Unhealthy, (await health.CheckHealthAsync(new())).Status);
    }

    private sealed class TestLifetime : IHostApplicationLifetime, IDisposable
    {
        public CancellationTokenSource Started { get; } = new();
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => Started.Token;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopping.Token;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose()
        {
            Started.Dispose();
            _stopping.Dispose();
        }
    }
}
