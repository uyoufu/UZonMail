using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using UzonMail.Utils.Database.Redis;
using UzonMail.Utils.Web.Configs;
using UzonMail.Utils.Web.Convention;
using UzonMail.Utils.Web.Service;

namespace UzonMail.Utils.Web
{
    /// <summary>
    /// DotNETCore 扩展类
    /// </summary>
    public static class Setup
    {
        /// <summary>
        /// 设置 slugify-case 形式的路由
        /// </summary>
        /// <param name="services"></param>
        public static IServiceCollection SetupSlugifyCaseRoute(this IServiceCollection services)
        {
            services.AddControllersWithViews(options =>
            {
                options.Conventions.Add(
                    new RouteTokenTransformerConvention(new SlugifyParameterTransformer())
                );
            });
            return services;
        }

        /// <summary>
        /// 批量注入调用程序集中的服务
        /// 该方法会自动扫描当前程序集中的所有服务，并注册到容器中, 服务包括实现了以下接口的类：
        /// 1. ITransientService
        /// 2. IScopedService
        /// 3. ISingletonService
        /// 4. IHostedService
        /// 其中，ITransientService、IScopedService、ISingletonService 可以是泛型接口
        /// IHostedService 是后台服务，会自动注册为单例
        /// </summary>
        /// <param name="services"></param>
        /// <returns></returns>
        public static IServiceCollection AddServices(this IServiceCollection services) =>
            services.AddServices([]);

        /// <summary>优先按插件执行顺序扫描服务，再按程序集名称扫描其余已加载的服务程序集。</summary>
        /// <param name="services">服务集合。</param>
        /// <param name="orderedPluginAssemblies">插件加载器排好序的程序集。</param>
        public static IServiceCollection AddServices(
            this IServiceCollection services,
            IEnumerable<Assembly> orderedPluginAssemblies
        )
        {
            var callingAssemblies = orderedPluginAssemblies.Union(GetCandidateAssemblies());
            foreach (var callingAssembly in callingAssemblies)
            {
                ServiceUtils.AddServices(services, callingAssembly);
            }
            return services;
        }

        private static IEnumerable<Assembly> GetCandidateAssemblies()
        {
            var markerAssembly = typeof(IService).Assembly;
            var markerAssemblyName = markerAssembly.GetName();

            return AppDomain
                .CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic)
                .Where(assembly =>
                    assembly == markerAssembly
                    || assembly
                        .GetReferencedAssemblies()
                        .Any(reference =>
                            AssemblyName.ReferenceMatchesDefinition(reference, markerAssemblyName)
                        )
                )
                .OrderBy(assembly => assembly.FullName, StringComparer.Ordinal);
        }

        /// <summary>
        /// 配置 jwt 验证
        /// 参考：https://learn.microsoft.com/zh-cn/aspnet/core/signalr/authn-and-authz?view=aspnetcore-8.0
        /// </summary>
        /// <param name="services"></param>
        /// <param name="secretKey"></param>
        /// <param name="redisConnection">若传递该参数，会进行 token 黑名单验证</param>
        /// <returns></returns>
        public static IServiceCollection AddJWTAuthentication(
            this IServiceCollection services,
            string secretKey,
            RedisConnectionConfig? redisConnection = null
        )
        {
            // reids 缓存
            RedisCacheAdapter? redisCache = null;
            if (redisConnection != null && redisConnection.Enable)
            {
                // 初始化 Redis
                redisCache = new RedisCacheAdapter(redisConnection);
            }

            services
                .AddAuthentication(x =>
                {
                    x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    x.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
                    x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(options =>
                {
                    options.RequireHttpsMetadata = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(secretKey)
                        ),
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        // 是否验证令牌有效期
                        ValidateLifetime = true,
                        // 每次颁发令牌，令牌有效时间
                        ClockSkew = TimeSpan.FromMinutes(1440)
                    };

                    // We have to hook the OnMessageReceived event in order to
                    // allow the JWT authentication handler to read the access
                    // token from the query string when a WebSocket or
                    // Server-Sent Events request comes in.

                    // Sending the access token in the query string is required when using WebSockets or ServerSentEvents
                    // due to a limitation in Browser APIs. We restrict it to only calls to the
                    // SignalR hub in this code.
                    // See https://docs.microsoft.com/aspnet/core/signalr/security#access-token-logging
                    // for more information about security considerations when using
                    // the query string to transmit the access token.
                    options.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            if (context.Token == null)
                            {
                                var accessToken = context.Request.Query["access_token"];
                                context.Token = accessToken;
                            }
                            return Task.CompletedTask;
                        },
                        OnTokenValidated = async context =>
                        {
                            if (redisCache == null || !redisCache.Enable)
                                return;
                            var jti = context
                                .Principal?.FindFirst(JwtRegisteredClaimNames.Jti)
                                ?.Value;
                            if (string.IsNullOrEmpty(jti))
                                return;

                            // 查询黑名单
                            var isBlacklisted = await redisCache.KeyExistsAsync(
                                $"jwt:blacklist:{jti}"
                            );
                            if (isBlacklisted)
                            {
                                context.Fail("Token has been deprecated!");
                            }
                        }
                    };
                });
            return services;
        }

        /// <summary>
        /// 判断是否有同类型的进程，若有，关闭
        /// </summary>
        /// <param name="services"></param>
        /// <returns></returns>
        public static IServiceCollection UseSingleApp(this IServiceCollection services)
        {
            // 这种方式可能导致数据库迁移失败，因此迁移时不使用
            bool isMigration = Environment.GetEnvironmentVariable("EF_MIGRATIONS") == "true";
            if (isMigration)
                return services;

            // 获取当前程序名称
            var currentProcess = Process.GetCurrentProcess();
            // 查找同名进程并关闭
            var processes = Process.GetProcessesByName(currentProcess.ProcessName);
            foreach (var process in processes)
            {
                if (process.Id != currentProcess.Id)
                {
                    process.Kill();
                }
            }
            return services;
        }

        /// <summary>
        /// 配置多语言支持
        /// 添加之后，请使用 app.UseRequestLocalization(); 配置
        /// </summary>
        /// <param name="services"></param>
        /// <returns></returns>
        public static IServiceCollection AddI18N(
            this IServiceCollection services,
            string[] supportedCultures
        )
        {
            // 创建资源目录
            // 可以通过 ResourcesPath 设置根目录
            services.AddLocalization();

            var supportedCultureInfos = supportedCultures.Select(c => new CultureInfo(c)).ToList();

            // 允许应用程序根据请求的文化信息（通过查询字符串 culture、Cookie、Accept-Language 头等提供商）自动选择合适的文化
            services.Configure<RequestLocalizationOptions>(options =>
            {
                options.DefaultRequestCulture = new RequestCulture("zh-CN");
                options.SupportedCultures = supportedCultureInfos;
                options.SupportedUICultures = supportedCultureInfos;
            });

            return services;
        }
    }
}
