using log4net;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using UzonMail.CorePlugin.Services.Config;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Proxies.Clients;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Sender.Smtp
{
    /// <summary>
    /// SMTP 传输会话，代理与客户端绑定。业务限速由发送入口统一执行。
    /// </summary>
    public class ThrottlingSmtpClient(DebugConfig debugConfig)
        : SmtpClient,
            ITransientService,
            ISmtpSession
    {
        private static readonly ILog _logger = LogManager.GetLogger(typeof(ThrottlingSmtpClient));

        private string _email = string.Empty;
        private SmtpClientKey _clientKey;

        /// <summary>
        /// 设置参数
        /// </summary>
        /// <param name="email"></param>
        public void SetParams(string email)
        {
            _email = email.Trim();
            _clientKey = new SmtpClientKey(
                new SenderAccountKey(0, 0),
                string.Empty,
                "direct",
                _email
            );
        }

        public void SetParams(SmtpClientKey clientKey)
        {
            _clientKey = clientKey;
            _email = clientKey.Email.Trim();
        }

        /// <summary>
        /// 发送的数量
        /// </summary>
        public int SentCount { get; private set; } = 0;

        private static SecureSocketOptions GuessSecureSocketOptions(int port, bool enableSSL)
        {
            if (port == 587)
                return SecureSocketOptions.StartTls;
            return enableSSL ? SecureSocketOptions.StartTlsWhenAvailable : SecureSocketOptions.Auto;
        }

        /// <summary>
        /// 发送邮件接口
        /// </summary>
        /// <param name="message"></param>
        /// <returns></returns>
        public async Task<string> SendAsync(MimeMessage message)
        {
            return await SendAsync(message, default, null);
        }

        /// <summary>
        /// 发送邮件
        /// </summary>
        /// <param name="message"></param>
        /// <param name="cancellationToken"></param>
        /// <param name="progress"></param>
        /// <returns></returns>
        public override async Task<string> SendAsync(
            MimeMessage message,
            CancellationToken cancellationToken,
            ITransferProgress? progress = null
        )
        {
            string? sentMessage;
            if (debugConfig.PreventSending)
            {
                sentMessage = "调试模式中已阻止真实发件";
            }
            else
            {
                sentMessage = await base.SendAsync(message, cancellationToken, progress);
            }

            // 增加本身计数
            SentCount++;

            return sentMessage;
        }

        public SmtpClientKey GetClientKey()
        {
            return _clientKey;
        }

        /// <inheritdoc />
        public Task<string> SendMessageAsync(
            MimeMessage message,
            CancellationToken cancellationToken = default
        ) => SendAsync(message, cancellationToken);

        /// <summary>
        /// 验证邮箱
        /// </summary>
        /// <param name="email"></param>
        /// <param name="username"></param>
        /// <param name="password"></param>
        /// <returns></returns>
        public async Task AuthenticateAsync(string email, string username, string password)
        {
            await base.AuthenticateAsync(username, password);
        }
    }
}
