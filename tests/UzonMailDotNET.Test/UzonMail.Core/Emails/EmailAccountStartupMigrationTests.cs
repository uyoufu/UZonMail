using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UzonMail.CorePlugin.Controllers.Emails;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.CorePlugin.Services.Emails;
using UzonMail.CorePlugin.Services.HostedServices;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SqLite;
using UzonMail.Server.HostedServices;
using UzonMail.Utils.Plugin;
using UzonMail.Utils.Web;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.Emails;

[TestClass]
public sealed class EmailAccountStartupMigrationTests
{
    private const long UserId = 10;
    private const long OrganizationId = 20;

    [TestMethod]
    public async Task ColdStartupAndRestartAllowDiscoveryAndAccountImport()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uzonmail-migration-{Guid.NewGuid():N}.db");
        try
        {
            await using (var first = BuildApplication(path))
            {
                await first.StartAsync();
                var groupId = await CreateGroupAsync(first);
                await ImportAccountAsync(first, groupId);
                await first.StopAsync();
            }

            await using var restarted = BuildApplication(path);
            await restarted.StartAsync();
            await using var scope = restarted.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SqlContext>();
            Assert.AreEqual(1, await db.SenderAccountSmtpCredentials.CountAsync());
            Assert.AreEqual(1, await db.ReceivingAccountImapCredentials.CountAsync());
            await restarted.StopAsync();
        }
        finally
        {
            using var connection = new SqliteConnection($"Data Source={path}");
            SqliteConnection.ClearPool(connection);
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task FailedMigrationPreventsHostStartup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uzonmail-migration-{Guid.NewGuid():N}.db");
        await using var app = BuildApplication(path, readOnly: true);
        await Assert.ThrowsAsync<SqliteException>(() => app.StartAsync());
        Assert.IsFalse(app.Lifetime.ApplicationStarted.IsCancellationRequested);
    }

    private static WebApplication BuildApplication(string path, bool readOnly = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Database:SqLite:DataSource"] = path;
        if (readOnly)
            builder.Configuration["Database:SqLite:Mode"] = "ReadOnly";

        var services = builder.Services;
        services.AddScoped<SqlContext, SqLiteContext>();
        // The discovery probe is registered first, just like the IMAP worker in the application.
        services.AddHostedService<ReceivingSchemaProbe>();
        services.AddScoped<IStartupDatabaseMigration, SqlContextMigration>();
        services.AddHostedService<StartupDatabaseMigrationService>();
        var mvc = services
            .AddControllers()
            .AddApplicationPart(typeof(EmailAccountsController).Assembly);
        services.SetupSlugifyCaseRoute();
        services.AddHttpContextAccessor();
        services.AddScoped<TokenService>();
        services.AddScoped<EmailAccountService>();
        services.AddScoped<EmailAccountManagementService>();
        services.AddScoped<MailServerRecommendationService>();
        services.AddScoped<AccountCredentialService>();
        services.AddSingleton<ICredentialProtector, TestCredentialProtector>();
        services.AddScoped(sp => new EmailAccountsController(
            sp.GetRequiredService<TokenService>(),
            sp.GetRequiredService<EmailAccountManagementService>(),
            null!,
            null!
        ));
        mvc.AddControllersAsServices();

        var app = builder.Build();
        app.MapControllers().AllowAnonymous();
        return app;
    }

    private static async Task<long> CreateGroupAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SqlContext>();
        var group = new EmailGroup
        {
            UserId = UserId,
            Category = EmailGroupCategory.EmailAccount,
            Name = "Import group"
        };
        db.AddRange(SendCoreTestEntityFactory.CreateUser(UserId, OrganizationId), group);
        await db.SaveChangesAsync();
        return group.Id;
    }

    private static async Task ImportAccountAsync(WebApplication app, long groupId)
    {
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var token = new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                claims:
                [
                    new Claim("userId", UserId.ToString()),
                    new Claim("organizationId", OrganizationId.ToString())
                ]
            )
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var request = new EmailAccountWriteDto
        {
            Email = "imported@example.com",
            EmailGroupId = groupId,
            ConfigurationKind = EmailAccountConfigurationKind.Basic,
            Sender = new()
            {
                IsEnabled = true,
                SmtpCredential = new() { Host = "smtp.example.com", Password = "test-password" }
            },
            Receiving = new()
            {
                IsEnabled = true,
                ImapCredential = new() { Host = "imap.example.com", Password = "test-password" }
            }
        };
        using var response = await client.PostAsJsonAsync("/api/v1/email-accounts/basic", request);
        response.EnsureSuccessStatusCode();
    }

    private sealed class ReceivingSchemaProbe(IServiceScopeFactory scopeFactory) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SqlContext>();
            await db.ReceivingAccounts.AsNoTracking().AnyAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestCredentialProtector : ICredentialProtector
    {
        public string ActiveKeyVersion => "test";

        public ProtectedCredential Protect(string plaintext) => new(plaintext, ActiveKeyVersion);

        public string Unprotect(string ciphertext, string keyVersion) => ciphertext;
    }
}
