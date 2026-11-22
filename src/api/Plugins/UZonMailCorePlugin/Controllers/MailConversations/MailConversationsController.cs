using Microsoft.AspNetCore.Mvc;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.Utils.Web.ResponseModel;

namespace UzonMail.CorePlugin.Controllers.MailConversations;

/// <summary>
/// 按自有邮箱账号组织的邮件会话。
/// </summary>
public sealed class MailConversationsController(
    TokenService tokenService,
    MailConversationQueryService queryService,
    MailConversationSendService sendService,
    IImapMessageContentService messageContentService,
    InboxAddressService addressService,
    InboxMessageService inboxMessages,
    InboxNewMessageService newMessages
) : ControllerBaseV1
{
    [HttpGet]
    public async Task<ResponseResult<List<MailConversationListItemDto>>> GetConversations(
        long? emailAccountId,
        long? tagId,
        bool unreadOnly,
        string? filter,
        DateTime? beforeAtUtc,
        long? beforeId,
        int limit = 50,
        CancellationToken cancellationToken = default,
        long? conversationId = null
    ) =>
        (
            await queryService.GetConversationsAsync(
                tokenService.GetUserSqlId(),
                emailAccountId,
                tagId,
                unreadOnly,
                filter,
                beforeAtUtc,
                beforeId,
                limit,
                cancellationToken,
                conversationId
            )
        ).ToSuccessResponse();

    [HttpGet("addresses")]
    public async Task<ResponseResult<List<InboxAddressDto>>> SearchAddresses(
        string? filter,
        int skip,
        CancellationToken cancellationToken
    ) =>
        (
            await addressService.SearchAsync(
                tokenService.GetUserSqlId(),
                filter,
                skip,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("senders")]
    public async Task<ResponseResult<List<InboxSenderDto>>> GetSenders(
        CancellationToken cancellationToken
    ) =>
        (
            await addressService.GetSendersAsync(tokenService.GetUserSqlId(), cancellationToken)
        ).ToSuccessResponse();

    [HttpPost("messages/new")]
    public async Task<ResponseResult<SendNewConversationResult>> SendNew(
        [FromBody] SendNewConversationRequest request,
        CancellationToken cancellationToken
    ) =>
        (
            await newMessages.SendAsync(tokenService.GetUserSqlId(), request, cancellationToken)
        ).ToSuccessResponse();

    [HttpPost("messages/{messageId:long}/opened")]
    public async Task<ResponseResult<bool>> MarkOpened(
        long messageId,
        CancellationToken cancellationToken
    ) =>
        (
            await inboxMessages.MarkOpenedAsync(
                tokenService.GetUserSqlId(),
                messageId,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpDelete("messages/{messageId:long}")]
    public async Task<ResponseResult<bool>> DeleteMessage(
        long messageId,
        bool deleteOnServer,
        CancellationToken cancellationToken
    ) =>
        (
            await inboxMessages.DeleteAsync(
                tokenService.GetUserSqlId(),
                messageId,
                deleteOnServer,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("{conversationId:long}/messages")]
    public async Task<ResponseResult<List<MailConversationMessageDto>>> GetMessages(
        long conversationId,
        DateTime? beforeAtUtc,
        long? beforeId,
        int limit = 50,
        CancellationToken cancellationToken = default
    ) =>
        (
            await queryService.GetMessagesAsync(
                tokenService.GetUserSqlId(),
                conversationId,
                beforeAtUtc,
                beforeId,
                limit,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("messages/{conversationMessageId:long}/content")]
    public async Task<ResponseResult<MailMessageContentDto>> GetContent(
        long conversationMessageId,
        CancellationToken cancellationToken
    ) =>
        (
            await queryService.GetMessageContentAsync(
                tokenService.GetUserSqlId(),
                conversationMessageId,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("messages/{conversationMessageId:long}/thread-neighbors")]
    public async Task<ResponseResult<MailThreadNeighborsDto>> GetThreadNeighbors(
        long conversationMessageId,
        CancellationToken cancellationToken
    ) =>
        (
            await queryService.GetThreadNeighborsAsync(
                tokenService.GetUserSqlId(),
                conversationMessageId,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("messages/{conversationMessageId:long}/metadata")]
    public async Task<ResponseResult<MailMessageMetadataDto>> GetMetadata(
        long conversationMessageId,
        CancellationToken cancellationToken
    ) =>
        (
            await queryService.GetMessageMetadataAsync(
                tokenService.GetUserSqlId(),
                conversationMessageId,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpGet("messages/{conversationMessageId:long}/attachments/{mimePartId:long}")]
    public async Task<IActionResult> DownloadAttachment(
        long conversationMessageId,
        long mimePartId,
        CancellationToken cancellationToken
    )
    {
        var userId = tokenService.GetUserSqlId();
        var incomingMessageId = await queryService.GetIncomingMessageIdAsync(
            userId,
            conversationMessageId,
            cancellationToken
        );
        var attachment = await messageContentService.GetAttachmentAsync(
            userId,
            incomingMessageId,
            mimePartId,
            cancellationToken
        );
        return File(attachment.Content, attachment.ContentType, attachment.FileName);
    }

    [HttpPost("{conversationId:long}/read")]
    public async Task<ResponseResult<bool>> MarkRead(
        long conversationId,
        CancellationToken cancellationToken
    )
    {
        await queryService.MarkConversationReadAsync(
            tokenService.GetUserSqlId(),
            conversationId,
            cancellationToken
        );
        return true.ToSuccessResponse();
    }

    /// <summary>Previews the addresses for replying to an owned inbox message.</summary>
    [HttpGet("{conversationId:long}/messages/{messageId:long}/reply-recipients")]
    public async Task<ResponseResult<MailReplyRecipientsDto>> GetReplyRecipients(
        long conversationId,
        long messageId,
        CancellationToken cancellationToken
    ) =>
        (
            await sendService.GetReplyRecipientsAsync(
                tokenService.GetUserSqlId(),
                conversationId,
                messageId,
                cancellationToken
            )
        ).ToSuccessResponse();

    [HttpPost("{conversationId:long}/messages")]
    public async Task<ResponseResult<SendConversationMessageResult>> Send(
        long conversationId,
        [FromBody] SendConversationMessageRequest request,
        CancellationToken cancellationToken
    ) =>
        (
            await sendService.SendAsync(
                tokenService.GetUserSqlId(),
                conversationId,
                request,
                cancellationToken
            )
        ).ToSuccessResponse();
}
