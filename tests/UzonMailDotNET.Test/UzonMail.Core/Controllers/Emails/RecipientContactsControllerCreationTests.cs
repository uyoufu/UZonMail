using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using UzonMail.CorePlugin.Controllers.Emails;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Exceptions;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.Controllers.Emails;

[TestClass]
public sealed class RecipientContactsControllerCreationTests
{
    private const long OwnerId = 10;
    private const long OrganizationId = 20;
    private static readonly DateTime DeliveredAt = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SucceededAt = DeliveredAt.AddHours(-1);

    [TestMethod]
    public async Task Create_AfterDelete_RestoresIdentityAndHistoryWithNewDetails()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, original) = await SeedAsync(database.Db);
        var targetGroup = CreateGroup(OwnerId, "New group");
        database.Db.Add(targetGroup);
        await database.Db.SaveChangesAsync();
        database.Db.ChangeTracker.Clear();
        var request = Request(targetGroup.Id, " HISTORY@Example.com ");
        request.Name = "Updated name";
        request.Description = "Updated description";
        request.Remark = "Updated remark";
        request.MinimumCooldownHours = 72;

        var response = await Controller(database.Db).Create(request);

        Assert.IsTrue(response.Ok);
        Assert.IsNotNull(response.Data);
        Assert.AreEqual(original.Id, response.Data.Id);
        Assert.AreEqual(targetGroup.Id, response.Data.EmailGroupId);
        Assert.AreEqual("HISTORY@Example.com", response.Data.Email);
        Assert.AreEqual(request.Name, response.Data.Name);
        Assert.AreEqual(request.Description, response.Data.Description);
        Assert.AreEqual(request.Remark, response.Data.Remark);
        Assert.AreEqual(72L, response.Data.MinimumCooldownHours);
        AssertHistory(response.Data);
        var restored = await database.Db.RecipientContacts.AsNoTracking().SingleAsync();
        Assert.AreEqual(original.ObjectId, restored.ObjectId);
        Assert.AreEqual(original.CreateDate, restored.CreateDate);
        Assert.AreEqual(1, await database.Db.RecipientContacts.IgnoreQueryFilters().CountAsync());
        Assert.HasCount(0, (await Controller(database.Db).GetAll(group.Id)).Data!);
    }

    [TestMethod]
    public async Task CreateBatch_MixesRestoredAndNewContacts()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, original) = await SeedAsync(database.Db);

        var response = await Controller(database.Db)
            .CreateBatch(
                [Request(group.Id, "HISTORY@example.com"), Request(group.Id, "new@example.com")]
            );

        Assert.IsTrue(response.Ok);
        Assert.IsNotNull(response.Data);
        Assert.HasCount(2, response.Data);
        var restored = response.Data.Single(x => x.Id == original.Id);
        AssertHistory(restored);
        var created = response.Data.Single(x => x.Id != original.Id);
        Assert.AreEqual(RecipientValidationStatus.Unverified, created.ValidationStatus);
        Assert.AreEqual(2, await database.Db.RecipientContacts.IgnoreQueryFilters().CountAsync());
    }

    [TestMethod]
    public async Task Create_SameEmailForAnotherUser_CreatesSeparateContact()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (_, otherGroup, original) = await SeedAsync(database.Db);

        var response = await Controller(database.Db, 11)
            .Create(Request(otherGroup.Id, "history@example.com"));

        Assert.IsNotNull(response.Data);
        Assert.AreNotEqual(original.Id, response.Data.Id);
        Assert.IsTrue(
            await database
                .Db.RecipientContacts.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(x => x.Id == original.Id)
                .Select(x => x.IsDeleted)
                .SingleAsync()
        );
        Assert.AreEqual(2, await database.Db.RecipientContacts.IgnoreQueryFilters().CountAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Create_ActiveDuplicate_ReturnsBusinessError(bool batch)
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, _) = await SeedAsync(database.Db, deleted: false);
        var request = Request(group.Id, " HISTORY@example.com ");

        var error = await Assert.ThrowsExactlyAsync<KnownException>(async () =>
        {
            if (batch)
                await Controller(database.Db).CreateBatch([request]);
            else
                await Controller(database.Db).Create(request);
        });

        StringAssert.Contains(error.Message, "已存在");
        Assert.AreEqual(1, await database.Db.RecipientContacts.IgnoreQueryFilters().CountAsync());
    }

    [TestMethod]
    public async Task CreateBatch_NormalizedDuplicates_LeavesDeletedContactUntouched()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, original) = await SeedAsync(database.Db);

        var error = await Assert.ThrowsExactlyAsync<KnownException>(
            () =>
                Controller(database.Db)
                    .CreateBatch(
                        [
                            Request(group.Id, "history@example.com"),
                            Request(group.Id, " HISTORY@Example.com ")
                        ]
                    )
        );

        StringAssert.Contains(error.Message, "重复收件人");
        await AssertUnchangedAsync(database.Db, original.Id);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CreateBatch_InvalidGroup_LeavesEntireBatchUntouched(bool otherUsersGroup)
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, otherGroup, original) = await SeedAsync(database.Db);
        var invalidGroupId = otherUsersGroup ? otherGroup.Id : long.MaxValue;

        var error = await Assert.ThrowsExactlyAsync<KnownException>(
            () =>
                Controller(database.Db)
                    .CreateBatch(
                        [
                            Request(group.Id, "history@example.com"),
                            Request(invalidGroupId, "new@example.com")
                        ]
                    )
        );

        StringAssert.Contains(error.Message, "分组不存在");
        await AssertUnchangedAsync(database.Db, original.Id);
    }

    [TestMethod]
    public async Task CreateBatch_ActiveConflict_LeavesEarlierRestorationAndCreationUntouched()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, original) = await SeedAsync(database.Db);
        await Controller(database.Db).Create(Request(group.Id, "active@example.com"));
        database.Db.ChangeTracker.Clear();

        await Assert.ThrowsExactlyAsync<KnownException>(
            () =>
                Controller(database.Db)
                    .CreateBatch(
                        [
                            Request(group.Id, "history@example.com"),
                            Request(group.Id, "new@example.com"),
                            Request(group.Id, "active@example.com")
                        ]
                    )
        );

        await AssertUnchangedAsync(database.Db, original.Id, expectedCount: 2);
    }

    [TestMethod]
    public async Task Create_InvalidEmail_DoesNotRestoreContact()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var (group, _, original) = await SeedAsync(database.Db);

        await Assert.ThrowsExactlyAsync<KnownException>(
            () => Controller(database.Db).Create(Request(group.Id, "invalid-address"))
        );

        await AssertUnchangedAsync(database.Db, original.Id);
    }

    private static void AssertHistory(RecipientContactDto contact)
    {
        Assert.AreEqual(RecipientValidationStatus.Invalid, contact.ValidationStatus);
        Assert.AreEqual("Historical verification failure", contact.ValidationFailureReason);
        Assert.AreEqual(DeliveredAt, contact.LastDeliveredAtUtc);
        Assert.AreEqual(SucceededAt, contact.LastSuccessDeliveryDate);
    }

    private static async Task AssertUnchangedAsync(
        SqlContext db,
        long originalId,
        int expectedCount = 1
    )
    {
        // 即使随后保存同一上下文，失败批次也不应留下待保存的恢复或新增操作。
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var original = await db
            .RecipientContacts.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(x => x.Id == originalId);
        Assert.IsTrue(original.IsDeleted);
        Assert.AreEqual("Original name", original.Name);
        Assert.AreEqual(
            expectedCount,
            await db.RecipientContacts.IgnoreQueryFilters().CountAsync()
        );
    }

    private static async Task<(
        EmailGroup Group,
        EmailGroup OtherGroup,
        RecipientContact Original
    )> SeedAsync(SqlContext db, bool deleted = true)
    {
        var group = CreateGroup(OwnerId, "Owner group");
        var otherGroup = CreateGroup(11, "Other user group");
        db.AddRange(
            SendCoreTestEntityFactory.CreateUser(OwnerId, OrganizationId),
            SendCoreTestEntityFactory.CreateUser(11, OrganizationId),
            group,
            otherGroup
        );
        await db.SaveChangesAsync();
        var response = await Controller(db).Create(Request(group.Id, "history@example.com"));
        var contact = await db.RecipientContacts.SingleAsync(x => x.Id == response.Data!.Id);
        contact.Name = "Original name";
        contact.ValidationStatus = RecipientValidationStatus.Invalid;
        contact.ValidationFailureReason = "Historical verification failure";
        contact.LastDeliveredAtUtc = DeliveredAt;
        contact.LastSuccessDeliveryDate = SucceededAt;
        await db.SaveChangesAsync();
        if (deleted)
            await Controller(db).Delete(contact.Id);
        // 模拟 HTTP 请求之间独立的跟踪状态，避免 ExecuteUpdate 后的旧跟踪值。
        db.ChangeTracker.Clear();
        return (group, otherGroup, contact);
    }

    private static CreateRecipientContactDto Request(long groupId, string email) =>
        new() { EmailGroupId = groupId, Email = email };

    private static EmailGroup CreateGroup(long userId, string name) =>
        new()
        {
            UserId = userId,
            Category = EmailGroupCategory.RecipientEmail,
            Name = name
        };

    private static RecipientContactsController Controller(SqlContext db, long userId = OwnerId)
    {
        var context = new DefaultHttpContext();
        var token = new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                claims:
                [
                    new Claim("userId", userId.ToString()),
                    new Claim("organizationId", OrganizationId.ToString())
                ]
            )
        );
        context.Request.Headers[HeaderNames.Authorization] = $"Bearer {token}";
        return new RecipientContactsController(
            db,
            new TokenService(new HttpContextAccessor { HttpContext = context })
        );
    }
}
