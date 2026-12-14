using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.CorePlugin.Services.Emails;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.Emails;

[TestClass]
public sealed class MailServerRecommendationTests
{
    [TestMethod]
    public async Task Confirm_ConcurrentWritersKeepLastCommittedConfiguration()
    {
        var path = Path.GetTempFileName();
        var options = new DbContextOptionsBuilder<SqlContext>()
            .UseSqlite($"Data Source={path};Pooling=False;Default Timeout=5")
            .Options;
        try
        {
            await using var first = new SqlContext(options);
            await first.Database.EnsureCreatedAsync();
            await using var transaction = await first.Database.BeginTransactionAsync();
            var input = new ProtocolCredentialInput(
                "first.test",
                465,
                ConnectionSecurity.SSL,
                null,
                null
            );
            await new MailServerRecommendationService(first).ConfirmSmtpAsync("example.com", input);
            var started = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var secondWrite = Task.Run(async () =>
            {
                await using var second = new SqlContext(options);
                started.SetResult();
                await new MailServerRecommendationService(second).ConfirmSmtpAsync(
                    "example.com",
                    input with
                    {
                        Host = "last.test"
                    }
                );
            });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await transaction.CommitAsync();
            await secondWrite.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual("last.test", (await first.SmtpInfos.AsNoTracking().SingleAsync()).Host);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Authentication_ResolvesBlankNamesWithoutChangingExplicitNames()
    {
        Assert.AreEqual(
            "owner@example.com",
            ProtocolAuthentication.ResolveLoginName(" ", "owner@example.com")
        );
        Assert.AreEqual(
            "custom",
            ProtocolAuthentication.ResolveLoginName(" custom ", "owner@example.com")
        );
        Assert.AreEqual(
            "owner@example.com",
            ProtocolAuthentication.ResolveLoginName(null, "owner@example.com")
        );
    }

    [TestMethod]
    public async Task Confirm_ReplacesEachProtocolAndRollsBackWithTransaction()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var service = new MailServerRecommendationService(database.Db);
        var first = new ProtocolCredentialInput(
            "mail.custom.test",
            587,
            ConnectionSecurity.StartTLS,
            null,
            null
        );
        var second = first with
        {
            Host = "mail.latest.test",
            Port = 465,
            ConnectionSecurity = ConnectionSecurity.SSL
        };
        await service.ConfirmSmtpAsync("Owner@EXAMPLE.COM", first);
        await service.ConfirmImapAsync("example.com", first with { Port = 993 });
        await service.ConfirmSmtpAsync("another@example.com", second);
        Assert.AreEqual(
            second.Host,
            (await new SmtpInfoService(database.Db, service).GuessSmtpInfos(["next@example.com"]))[
                "next@example.com"
            ].Host
        );
        Assert.AreEqual(
            first.Host,
            (await new ImapInfoService(database.Db).GuessImapInfos(["next@example.com"]))[
                "next@example.com"
            ].Host
        );
        await using (var transaction = await database.Db.Database.BeginTransactionAsync())
        {
            await service.ConfirmSmtpAsync("example.com", first);
            await service.ConfirmImapAsync("example.com", second);
            await transaction.RollbackAsync();
        }
        Assert.AreEqual(
            second.Host,
            (await database.Db.SmtpInfos.AsNoTracking().SingleAsync()).Host
        );
        Assert.AreEqual(
            first.Host,
            (await database.Db.ImapInfos.AsNoTracking().SingleAsync()).Host
        );
    }

    [TestMethod]
    public async Task Migration_NormalizesDuplicatesAndKeepsLatestRecommendation()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        await database.Db.Database.ExecuteSqlRawAsync("DROP INDEX \"IX_SmtpInfos_Domain\"");
        database.Db.SmtpInfos.AddRange(
            new SmtpInfo { Domain = " EXAMPLE.COM ", Host = "old.test" },
            new SmtpInfo { Domain = "example.com", Host = "latest.test" }
        );
        await database.Db.SaveChangesAsync();
        var migration = new global::UzonMail.DB.Migrations.SqLite.PreserveConfirmedMailServers();
        foreach (var operation in migration.UpOperations.OfType<SqlOperation>())
            await database.Db.Database.ExecuteSqlRawAsync(operation.Sql);
        await database.Db.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX \"IX_SmtpInfos_Domain\" ON \"SmtpInfos\" (\"Domain\")"
        );
        var recommendation = await database.Db.SmtpInfos.AsNoTracking().SingleAsync();
        Assert.AreEqual("example.com", recommendation.Domain);
        Assert.AreEqual("latest.test", recommendation.Host);
    }
}
