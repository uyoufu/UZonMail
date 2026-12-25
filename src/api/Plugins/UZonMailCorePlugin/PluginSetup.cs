using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.CorePlugin.Services.HostedServices;
using UzonMail.CorePlugin.SignalRHubs;
using UzonMail.DB.PostgreSql;
using UzonMail.DB.SQL;
using UzonMail.DB.SqLite;
using UzonMail.Utils.Extensions;
using UzonMail.Utils.Plugin;

namespace UzonMail.CorePlugin
{
    public class PluginSetup : IPlugin
    {
        public int Priority => 0;

        public void ConfigureServices(IHostApplicationBuilder hostBuilder)
        {
            var services = hostBuilder.Services;

            // SendCore 的租约、重试与限流必须共享同一时间源，测试环境可替换为可控时间。
            services.TryAddSingleton(TimeProvider.System);
            services
                .AddHttpClient(
                    nameof(Services.SendCore.Sender.MsGraph.MsGraphClient),
                    client => client.Timeout = TimeSpan.FromSeconds(60)
                )
                .ConfigurePrimaryHttpMessageHandler(
                    () => new HttpClientHandler { AllowAutoRedirect = false }
                );
            services.AddHostedService<ImapIdleCoordinator>();
            services.TryAddSingleton<StartupHealthCheck>();
            services.AddHealthChecks().AddCheck<StartupHealthCheck>("startup");

            // 添加数据库上下文
            services.AddSqlContext<SqlContext, PostgreSqlContext, SqLiteContext>(
                hostBuilder.Configuration
            );
        }

        public void ConfigureApp(IApplicationBuilder app)
        {
            if (app is not WebApplication webApp)
                throw new InvalidOperationException("CorePlugin requires WebApplication.");
            // 添加健康检查端点
            webApp.MapHealthChecks("/api/v1/health").AllowAnonymous();
            // 运行时监听地址包含配置覆盖后的实际端口，供调试启动脚本探测。
            webApp.Lifetime.ApplicationStarted.Register(
                () =>
                    Console.WriteLine(
                        "[BACKEND_LISTENING] "
                            + JsonSerializer.Serialize(
                                new { processId = Environment.ProcessId, addresses = webApp.Urls }
                            )
                    )
            );
            webApp.MapHub<UzonMailHub>($"/hubs/{nameof(UzonMailHub).ToCamelCase()}");
        }
    }
}
