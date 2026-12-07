using System.Reflection;
using MailKit;
using MailKit.Security;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.Organization;
using UzonMail.Utils.Web.Exceptions;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class ImapMessageLookupTests
{
    private const string MessageId = "mail@example.test";

    [TestMethod]
    public async Task ValidCachedBodyNeedsNoRemoteLocationOrCredential()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var owner = new User
        {
            UserId = "imap-cache-owner",
            Password = "test-only",
            OrganizationId = 1,
            DepartmentId = 1,
        };
        fixture.Db.Users.Add(owner);
        await fixture.Db.SaveChangesAsync();
        var userId = owner.Id;
        var message = new IncomingMailMessage
        {
            InternetMessageId = MessageId,
            CachedTextBody = "cached body",
            BodyContentStatus = IncomingMailBodyContentStatus.Available,
            BodyExpiresAtUtc = DateTime.UtcNow.AddDays(1),
            ReceivingAccount = new ReceivingAccount
            {
                EmailAccount = new EmailAccount
                {
                    UserId = userId,
                    OrganizationId = owner.OrganizationId,
                    Email = "reader@example.test",
                    EmailGroup = new EmailGroup { UserId = userId, Name = "Cache test" },
                },
            },
        };
        fixture.Db.IncomingMailMessages.Add(message);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var service = new ImapMessageContentService(fixture.Db, null!);

        await service.EnsureBodyAsync(userId, message.Id);
        var stored = await fixture.Db.IncomingMailMessages.FindAsync(message.Id);
        Assert.IsNotNull(stored);
        Assert.AreEqual("cached body", stored.CachedTextBody);
        await Assert.ThrowsExactlyAsync<KnownException>(
            () => service.EnsureBodyAsync(userId + 1, message.Id)
        );
    }

    [TestMethod]
    public async Task ReadsNextKnownCopyWithoutReadingUidFromAnOldValidity()
    {
        var store = Store(name => Folder(name, 7));
        var locations = new[]
        {
            Location("Older generation", 6, 3),
            Location("Inbox", 7, 2),
            Location("Sent", 7, 1)
        };
        var reads = new List<string>();
        Task<string?> Read(
            IMailFolder folder,
            UniqueId uid,
            IncomingMailLocation? location,
            CancellationToken ct
        )
        {
            reads.Add(folder.FullName);
            Assert.AreEqual(7u, uid.Validity);
            if (folder.FullName == "Inbox")
                throw new MessageNotFoundException("UID expunged");
            return Task.FromResult<string?>("correct copy");
        }

        var result = await ImapMessageLookup.ReadKnownAsync(
            store,
            locations,
            FolderAccess.ReadOnly,
            Read,
            default
        );

        Assert.AreEqual("correct copy", result);
        CollectionAssert.AreEqual(new[] { "Inbox", "Sent" }, reads);
    }

    [TestMethod]
    [DataRow(SpecialFolder.Archive)]
    [DataRow(SpecialFolder.All)]
    public async Task RecoversExactMessageFromSpecialFolder(SpecialFolder special)
    {
        var archive = Folder("Archived", 8, "prefix-mail@example.test", MessageId);
        var store = Store(
            name => Folder(name, 7, "prefix-mail@example.test"),
            kind => kind == special ? archive : null
        );

        var result = await ImapMessageLookup.RecoverAsync<string>(
            store,
            ["Inbox"],
            MessageId,
            FolderAccess.ReadOnly,
            (folder, uid, location, _) =>
            {
                Assert.IsNull(location);
                return Task.FromResult<string?>($"{folder.FullName}/{uid.Validity}/{uid.Id}");
            },
            default
        );

        Assert.AreEqual("Archived/8/2", result);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingOrAmbiguousMatchesDoNotReadUnverifiedContent(bool ambiguous)
    {
        var store = Store(name =>
            ambiguous ? Folder(name, 7, MessageId, MessageId) : Folder(name, 7)
        );

        var result = await ImapMessageLookup.RecoverAsync<string>(
            store,
            ["Inbox"],
            MessageId,
            FolderAccess.ReadOnly,
            (_, _, _, _) => throw new AssertFailedException("Unexpected read"),
            default
        );

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task PreservesAuthenticationFailureAndCancellation()
    {
        var error = new AuthenticationException("Account rejected");
        var store = Store(_ => throw error);
        var locations = new[] { Location("Inbox", 7, 1) };
        var failure = await Assert.ThrowsExactlyAsync<AuthenticationException>(
            () =>
                ImapMessageLookup.ReadKnownAsync<string>(
                    store,
                    locations,
                    FolderAccess.ReadOnly,
                    (_, _, _, _) => throw new AssertFailedException("Unexpected read"),
                    default
                )
        );
        Assert.AreSame(error, failure);

        using var ct = new CancellationTokenSource();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () =>
                ImapMessageLookup.ReadKnownAsync<string>(
                    Store(name => Folder(name, 7)),
                    locations,
                    FolderAccess.ReadOnly,
                    (_, _, _, _) =>
                    {
                        ct.Cancel();
                        throw new MessageNotFoundException("UID expunged during cancellation");
                    },
                    ct.Token
                )
        );
    }

    private static IncomingMailLocation Location(string folder, uint validity, long id) =>
        new()
        {
            Id = id,
            ImapMailbox = new ImapMailbox { RemoteFullName = folder },
            Uid = 1,
            UidValidity = validity,
        };

    private static IMailStore Store(
        Func<string, IMailFolder> getFolder,
        Func<SpecialFolder, IMailFolder?>? special = null
    ) =>
        Stub<IMailStore>(
            (method, args) =>
                method switch
                {
                    nameof(IMailStore.GetFolderAsync) when args is [string name, _]
                        => Task.FromResult(getFolder(name)),
                    nameof(IMailStore.GetFolder) when args is [SpecialFolder kind]
                        => special?.Invoke(kind),
                    _ => throw new NotSupportedException(method),
                }
        );

    private static IMailFolder Folder(string name, uint validity, params string[] messageIds)
    {
        var uids = messageIds
            .Select((_, index) => new UniqueId(validity, (uint)index + 1))
            .ToList();
        IList<IMessageSummary> summaries = messageIds
            .Select(
                (id, index) =>
                    (IMessageSummary)
                        new MessageSummary(index)
                        {
                            UniqueId = uids[index],
                            Envelope = new Envelope { MessageId = id },
                        }
            )
            .ToList();
        return Stub<IMailFolder>(
            (method, args) =>
                method switch
                {
                    "get_FullName" => name,
                    "get_IsOpen" => false,
                    "get_UidValidity" => validity,
                    nameof(IMailFolder.OpenAsync) when args is [FolderAccess access, _]
                        => Task.FromResult(access),
                    nameof(IMailFolder.SearchAsync) => Task.FromResult<IList<UniqueId>>(uids),
                    nameof(IMailFolder.FetchAsync) => Task.FromResult(summaries),
                    _ => throw new NotSupportedException(method),
                }
        );
    }

    private static T Stub<T>(Func<string, object?[]?, object?> invoke)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, ImapStub>();
        ((ImapStub)(object)proxy).Handle = invoke;
        return proxy;
    }

    public class ImapStub : DispatchProxy
    {
        internal Func<string, object?[]?, object?> Handle { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handle(targetMethod!.Name, args);
    }
}
