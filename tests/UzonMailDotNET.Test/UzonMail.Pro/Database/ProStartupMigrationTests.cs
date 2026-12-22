using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UzonMail.CorePlugin.Services.HostedServices;
using UzonMail.DB.SQL;
using UzonMail.DB.SqLite;
using UzonMail.ProPlugin;
using UzonMail.ProPlugin.SQL;
using UzonMail.Server.HostedServices;
using UzonMail.Utils.Plugin;
using UzonMail.Utils.Web.Service;

namespace UzonMailDotNET.Test.UzonMail.Pro.Database;

[TestClass]
public sealed class ProStartupMigrationTests
{
    private const string ProTable = "RecipientContactVerificationSnapshots";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StartupMigratesCoreAndProBeforeServingRequests(bool upgradeCoreOnlyDatabase)
    {
        var path = NewDatabasePath();
        try
        {
            if (upgradeCoreOnlyDatabase)
                await StartCoreOnlyAsync(path);

            await StartProAndReadSchemaAsync(path);
            await StartProAndReadSchemaAsync(path);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [TestMethod]
    public async Task ProMigrationFailurePreventsHostStartup()
    {
        var path = NewDatabasePath();
        try
        {
            await StartCoreOnlyAsync(path, createConflictingProTable: true);
            await using var app = BuildApplication(path, includePro: true);

            var exception = await Assert.ThrowsAsync<SqliteException>(() => app.StartAsync());

            Assert.Contains(ProTable, exception.Message);
            Assert.Contains("already exists", exception.Message);
            Assert.IsFalse(app.Lifetime.ApplicationStarted.IsCancellationRequested);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    private static async Task StartCoreOnlyAsync(
        string path,
        bool createConflictingProTable = false
    )
    {
        await using var app = BuildApplication(path, includePro: false);
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SqlContext>();
        Assert.IsFalse(await db.ReceivingAccounts.AsNoTracking().AnyAsync());
        if (createConflictingProTable)
        {
            await db.Database.ExecuteSqlRawAsync(
                """CREATE TABLE "RecipientContactVerificationSnapshots" ("Id" INTEGER PRIMARY KEY)"""
            );
        }
        await app.StopAsync();
    }

    private static async Task StartProAndReadSchemaAsync(string path)
    {
        await using var app = BuildApplication(path, includePro: true);
        await app.StartAsync();
        using var client = new HttpClient
        {
            BaseAddress = new Uri(app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(5)
        };

        var count = await client.GetFromJsonAsync<int>("/test/pro-snapshot-count");

        Assert.AreEqual(0, count);
        await app.StopAsync();
    }

    private static WebApplication BuildApplication(string path, bool includePro)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Database:SqLite:DataSource"] = path;
        builder.Configuration["Database:SqLite:Enable"] = "true";
        builder.Configuration["Database:PostgreSql:Enable"] = "false";
        var services = builder.Services;
        services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        services.AddScoped<SqlContext, SqLiteContext>();
        services.AddScoped<IStartupDatabaseMigration, SqlContextMigration>();
        services.AddHostedService<StartupDatabaseMigrationService>();
        if (includePro)
        {
            new PluginSetup().ConfigureServices(builder);
            ServiceUtils.AddServices(services, typeof(PluginSetup).Assembly);
            services.AddHostedService<ProSchemaProbe>();
        }

        var app = builder.Build();
        if (includePro)
        {
            app.MapGet(
                "/test/pro-snapshot-count",
                (SqlContextPro db, CancellationToken token) =>
                    db.RecipientContactVerificationSnapshots.AsNoTracking().CountAsync(token)
            );
        }
        return app;
    }

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"uzonmail-pro-migration-{Guid.NewGuid():N}.db");

    private static void DeleteTestDatabase(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        SqliteConnection.ClearPool(connection);
        File.Delete(path);
    }

    private sealed class ProSchemaProbe(IServiceScopeFactory scopeFactory) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SqlContextPro>();
            Assert.IsFalse(
                await db
                    .RecipientContactVerificationSnapshots.AsNoTracking()
                    .AnyAsync(cancellationToken)
            );
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
