using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.Emails.Models;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore;

[TestClass]
public sealed class SendingGroupStatisticsTests
{
    [TestMethod]
    public void ReadQuery_TranslatesStatisticsSortingForPostgreSql()
    {
        using var db = new SqlContext(
            new DbContextOptionsBuilder<SqlContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .Options
        );
        var sql = SendingGroupReadQuery
            .Query(db, db.SendingGroups.AsNoTracking().Where(group => group.UserId == 30))
            .OrderByDescending(group => group.SentCount)
            .Take(10)
            .ToQueryString();
        StringAssert.Contains(sql, "LIMIT");
        StringAssert.Contains(sql, "SendingItems");
    }

    [TestMethod]
    public async Task StatusUpdate_RespectsCallerTransactionRollback()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        db.SendingGroups.Add(new SendingGroup { Id = 10, Status = SendingGroupStatus.Sending });
        db.SendingItems.Add(
            new SendingItem
            {
                Id = 1,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending
            }
        );
        await db.SaveChangesAsync();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await new SendingGroupStatusService(db).UpdateSendingGroupStatus(
                10,
                SendingGroupStatus.Cancel
            );
            await transaction.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        Assert.AreEqual(
            SendingGroupStatus.Sending,
            (await db.SendingGroups.AsNoTracking().SingleAsync()).Status
        );
        Assert.AreEqual(
            SendingItemStatus.Pending,
            (await db.SendingItems.AsNoTracking().SingleAsync()).Status
        );
    }

    [TestMethod]
    public async Task ReadQuery_UsesAllStatusesAndSortsActualCountsBeforePaging()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        db.SendingGroups.AddRange(
            new SendingGroup
            {
                Id = 10,
                UserId = 30,
                SentCount = 0
            },
            new SendingGroup
            {
                Id = 11,
                UserId = 30,
                SentCount = 999
            },
            new SendingGroup
            {
                Id = 12,
                UserId = 31,
                SentCount = 999
            }
        );
        var index = 1;
        foreach (var status in Enum.GetValues<SendingItemStatus>())
            db.SendingItems.Add(
                new SendingItem
                {
                    Id = index++,
                    UserId = 30,
                    SendingGroupId = 10,
                    Status = status
                }
            );
        db.SendingItems.Add(
            new SendingItem
            {
                Id = index,
                UserId = 30,
                SendingGroupId = 11,
                Status = SendingItemStatus.Success
            }
        );
        await db.SaveChangesAsync();
        var row = await SendingGroupReadQuery
            .Query(db, db.SendingGroups.AsNoTracking().Where(group => group.UserId == 30))
            .OrderByDescending(group => group.SentCount)
            .Take(1)
            .SingleAsync();
        Assert.AreEqual(10L, row.Id);
        Assert.AreEqual(12, row.TotalCount);
        Assert.AreEqual(8, row.SentCount);
        Assert.AreEqual(2, row.SuccessCount);
        Assert.AreEqual(1, row.PartialSuccessCount);
        Assert.AreEqual(1, row.AwaitingConfirmationCount);
    }

    [TestMethod]
    public async Task CancelAndResend_RefreshCountsFromCurrentStatuses()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        db.SendingGroups.Add(new SendingGroup { Id = 10, UserId = 30 });
        db.SendingItems.AddRange(
            new SendingItem
            {
                Id = 1,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending
            },
            new SendingItem
            {
                Id = 2,
                SendingGroupId = 10,
                Status = SendingItemStatus.Success
            }
        );
        await db.SaveChangesAsync();
        await new SendingGroupStatusService(db).UpdateSendingGroupStatus(
            10,
            SendingGroupStatus.Cancel
        );
        db.ChangeTracker.Clear();
        var cancelled = await db.SendingGroups.AsNoTracking().SingleAsync();
        Assert.AreEqual(2, cancelled.SentCount);
        Assert.AreEqual(1, cancelled.SuccessCount);
        await db
            .SendingItems.Where(item => item.Id == 1)
            .ExecuteUpdateAsync(setters =>
                setters.SetProperty(item => item.Status, SendingItemStatus.Pending)
            );
        var resumed = await SendingGroupUpdater.UpdateSendingGroupSentInfo(db, 10);
        Assert.AreEqual(1, resumed.SentCount);
        Assert.AreEqual(1, resumed.SuccessCount);
    }

    [TestMethod]
    public async Task ConcurrentPublish_WaitsForPreviousNotificationAndKeepsFinalCounts()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        db.SendingGroups.Add(
            new SendingGroup
            {
                Id = 10,
                UserId = 30,
                Status = SendingGroupStatus.Sending
            }
        );
        db.SendingItems.Add(
            new SendingItem
            {
                Id = 1,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending
            }
        );
        await db.SaveChangesAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hub = new RecordingHubContext();
        hub.Client.OnGroupProgress = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };
        var first = SendingGroupUpdater.UpdateAndNotifyAsync(db, 10, hub);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await db.SendingItems.ExecuteUpdateAsync(setters =>
                setters.SetProperty(item => item.Status, SendingItemStatus.Success)
            );
            await using var other = new SqlContext(
                new DbContextOptionsBuilder<SqlContext>()
                    .UseSqlite(db.Database.GetDbConnection())
                    .Options
            );
            var second = SendingGroupUpdater.UpdateAndNotifyAsync(
                other,
                10,
                hub,
                finalStatus: SendingGroupStatus.Finish
            );
            Assert.IsFalse(second.IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.TrySetResult();
            await first;
        }
        Assert.AreEqual(0, hub.Client.GroupProgressMessages[0].SentCount);
        Assert.AreEqual(1, hub.Client.GroupProgressMessages[1].SentCount);
        Assert.AreEqual(ProgressType.End, hub.Client.GroupProgressMessages[1].ProgressType);
    }
}
