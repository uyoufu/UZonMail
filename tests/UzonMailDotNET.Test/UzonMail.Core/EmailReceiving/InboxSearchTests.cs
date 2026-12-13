using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.DB.SQL.Core.Organization;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class InboxSearchTests
{
    [TestMethod]
    public async Task SearchMatchesRenamedTagsAndDeduplicatesAddresses()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var owner = new User
        {
            UserId = "inbox-owner",
            Password = "test-only",
            OrganizationId = 1,
            DepartmentId = 1
        };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var group = new EmailGroup { UserId = owner.Id, Name = "Inbox test" };
        var contact = new MailContact
        {
            UserId = owner.Id,
            OrganizationId = 1,
            Email = "saved@example.test",
            DisplayName = "Saved Contact"
        };
        db.AddRange(
            contact,
            new EmailAccount
            {
                EmailGroup = group,
                UserId = owner.Id,
                OrganizationId = 1,
                Email = "same@example.test"
            },
            new RecipientContact
            {
                EmailGroup = group,
                UserId = owner.Id,
                OrganizationId = 1,
                Email = "SAME@example.test"
            },
            new MailContact
            {
                UserId = owner.Id + 1,
                OrganizationId = 1,
                Email = "private@example.test"
            }
        );
        await db.SaveChangesAsync();
        var tags = new MailTagService(db);
        var created = await tags.SaveSelectionAsync(
            owner.Id,
            1,
            contact.Id,
            new SaveContactTagSelection(
                [new SaveContactTagItem(null, new UpsertMailTagRequest { Name = "Old Label" })]
            ),
            default
        );
        await tags.SaveSelectionAsync(
            owner.Id,
            1,
            contact.Id,
            new SaveContactTagSelection(
                [
                    new SaveContactTagItem(
                        created.Single().Id,
                        new UpsertMailTagRequest
                        {
                            Name = "New Label",
                            Icon = "matStar",
                            DisplayMode = MailTagDisplayMode.Icon
                        }
                    )
                ]
            ),
            default
        );

        var service = new InboxAddressService(db);
        var found = await service.SearchAsync(owner.Id, "NEW LABEL", 0, default);
        Assert.AreEqual("saved@example.test", found.Single().Email);
        Assert.AreEqual("matStar", found.Single().Tags.Single().Icon);
        Assert.IsEmpty(await service.SearchAsync(owner.Id, "old label", 0, default));
        var addresses = await service.SearchAsync(owner.Id, "EXAMPLE.TEST", 0, default);
        CollectionAssert.AreEqual(
            new[] { "same@example.test", "saved@example.test" },
            addresses.Select(x => x.Email).ToArray()
        );
    }
}
