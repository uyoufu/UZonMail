using MailKit.Net.Proxy;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.Sender.MsGraph;
using UzonMail.CorePlugin.Services.SendCore.Sender.Smtp;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Results;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore.Limits;

[TestClass]
public sealed class TransmissionRateTests
{
    [TestMethod]
    public async Task SmtpFailure_StillCoolsDown_AndDeferralDoesNotAcquireSession()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.PolicyAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 1700,
                ["maxSenderAccountCooldownSecond"] = 1700
            }
        );
        var sessions = new UnavailableSessions();
        var admission = new SendRateAdmission(
            context.Policies,
            new SendRateLimiter(context.Clock),
            context.Clock
        );
        var smtp = new SmtpSender(
            new SmtpTransportFailureClassifier(),
            new SmtpConnector(),
            sessions
        );
        using var services = new ServiceCollection()
            .AddSingleton<INetworkRouteResolver>(new DirectResolver())
            .BuildServiceProvider();
        var attempt = CreateContext(context, services);
        using var message = new MimeMessage();
        Assert.AreEqual(
            SendFailureKind.Network,
            (await SendAsync(smtp, admission, attempt, message)).FailureKind
        );
        var deferred = await SendAsync(smtp, admission, attempt, message);
        Assert.AreEqual(SendFailureKind.RateLimited, deferred.FailureKind);
        Assert.AreEqual(1, sessions.Acquisitions);
        Assert.AreEqual(context.Clock.GetUtcNow().AddSeconds(1700), deferred.RetryAtUtc);
        context.Clock.Advance(TimeSpan.FromSeconds(1700));
        await SendAsync(smtp, admission, attempt, message);
        Assert.AreEqual(2, sessions.Acquisitions);
    }

    [TestMethod]
    public async Task GraphAndSmtp_ShareOrganizationRate_AndGraphDoesNotAuthenticateWhileBlocked()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.PolicyAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject { ["maxCountPerIPDomainHour"] = 100 }
        );
        var admission = new SendRateAdmission(
            context.Policies,
            new SendRateLimiter(context.Clock),
            context.Clock
        );
        var factory = new GraphFactory();
        var graph = new MsGraphSender(factory);
        using var services = new ServiceCollection()
            .AddSingleton<INetworkRouteResolver>(new DirectResolver())
            .BuildServiceProvider();
        using var message = new MimeMessage();
        var graphContext = CreateContext(context, services, 1, SendingProtocol.MicrosoftGraph);
        Assert.IsTrue((await SendAsync(graph, admission, graphContext, message)).IsSuccess);
        var sessions = new UnavailableSessions();
        var smtp = new SmtpSender(
            new SmtpTransportFailureClassifier(),
            new SmtpConnector(),
            sessions
        );
        Assert.AreEqual(
            SendFailureKind.RateLimited,
            (
                await SendAsync(smtp, admission, CreateContext(context, services, 2), message)
            ).FailureKind
        );
        Assert.AreEqual(
            SendFailureKind.RateLimited,
            (
                await SendAsync(
                    graph,
                    admission,
                    CreateContext(context, services, 3, SendingProtocol.MicrosoftGraph),
                    message
                )
            ).FailureKind
        );
        Assert.AreEqual(0, sessions.Acquisitions);
        Assert.AreEqual(1, factory.Authentications);
        Assert.AreEqual(1, factory.Sends);
        context.Clock.Advance(TimeSpan.FromSeconds(36));
        Assert.IsTrue(
            (
                await SendAsync(
                    graph,
                    admission,
                    CreateContext(context, services, 3, SendingProtocol.MicrosoftGraph),
                    message
                )
            ).IsSuccess
        );
    }

    [TestMethod]
    public async Task CancelledBeforeAdmission_DoesNotConsumeIntervalOrAcquireSession()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.PolicyAsync();
        var sessions = new UnavailableSessions();
        var admission = new SendRateAdmission(
            context.Policies,
            new SendRateLimiter(context.Clock),
            context.Clock
        );
        var smtp = new SmtpSender(
            new SmtpTransportFailureClassifier(),
            new SmtpConnector(),
            sessions
        );
        using var services = new ServiceCollection()
            .AddSingleton<INetworkRouteResolver>(new DirectResolver())
            .BuildServiceProvider();
        using var message = new MimeMessage();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () =>
                SendAsync(
                    smtp,
                    admission,
                    CreateContext(context, services),
                    message,
                    new CancellationToken(true)
                )
        );
        Assert.AreEqual(0, sessions.Acquisitions);
        Assert.AreEqual(
            SendFailureKind.Network,
            (
                await SendAsync(smtp, admission, CreateContext(context, services), message)
            ).FailureKind
        );
    }

    private static SendingContext CreateContext(
        LimitTestContext context,
        IServiceProvider services,
        long senderId = 20,
        SendingProtocol protocol = SendingProtocol.Smtp
    )
    {
        var sender = SendCoreTestEntityFactory.CreateSenderAccountAddress(
            senderAccountId: senderId,
            configure: account => account.Protocol = protocol
        );
        var item = SendCoreTestEntityFactory.CreatePreparedItem(sender);
        var now = context.Clock.GetUtcNow();
        var sending = new SendingContext(
            services,
            new RecordingHubContext(),
            context.Database.Db
        ).SetSenderAccount(sender);
        sending.CurrentAttempt = new(
            new SendLease(
                Guid.NewGuid(),
                new(1, 10, senderId, 0),
                new(30, senderId),
                now,
                now.AddMinutes(5)
            ),
            item
        );
        return sending;
    }

    private sealed class DirectResolver : INetworkRouteResolver
    {
        public Task<NetworkRouteResolution> ResolveAsync(
            NetworkRouteRequest request,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(NetworkRouteResolution.Success(NetworkRoute.Direct));
    }

    private static async Task<TransportResult> SendAsync(
        IEmailTransport transport,
        SendRateAdmission admission,
        SendingContext context,
        MimeMessage message,
        CancellationToken token = default
    )
    {
        var blocked = await admission.AdmitAsync(context, "direct", token);
        return blocked
            ?? await transport.SendAsync(
                new(
                    context.SenderAccountAddress!,
                    NetworkRoute.Direct,
                    message,
                    context.SqlContext
                ),
                token
            );
    }

    private sealed class UnavailableSessions : ISmtpClientsManager
    {
        public int Acquisitions { get; private set; }
        public IReadOnlyCollection<SmtpClientKey> SmtpClientKeys => [];

        public Task<Result<ISmtpSessionLease>> AcquireSmtpSessionAsync(
            SenderEmailAddress senderAccount,
            NetworkRoute route,
            CancellationToken cancellationToken = default
        )
        {
            Acquisitions++;
            return Task.FromResult(Result<ISmtpSessionLease>.Fail("unavailable"));
        }

        public Task DisposeSmtpClientAsync(SmtpClientKey key) => Task.CompletedTask;

        public Task DisposeSmtpClientsAsync(SenderAccountKey sender) => Task.CompletedTask;
    }

    private sealed class GraphFactory : IMsGraphClientFactory, IMsGraphClient
    {
        public int Authentications { get; private set; }
        public int Sends { get; private set; }
        public IProxyClient? ProxyClient { get; set; }

        public IMsGraphClient GetClient(SenderEmailAddress sender) => this;

        public void SetParams(string email) { }

        public Task AuthenticateAsync(
            SenderEmailAddress sender,
            SqlContext db,
            CancellationToken cancellationToken = default
        )
        {
            Authentications++;
            return Task.CompletedTask;
        }

        public Task<string> SendAsync(MimeMessage message) => SendAsync(message, default);

        public Task<string> SendAsync(MimeMessage message, CancellationToken cancellationToken)
        {
            Sends++;
            return Task.FromResult("sent");
        }
    }
}
