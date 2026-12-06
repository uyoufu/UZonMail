using Microsoft.AspNetCore.Mvc;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.Utils.Web.ResponseModel;

namespace UzonMail.CorePlugin.Controllers.MailConversations;

[Route("api/v1/mail-conversations")]
public sealed class MailConversationPreferencesController(
    TokenService tokenService,
    MailConversationPreferencesService preferences
) : ControllerBaseV1
{
    [HttpPatch("{id:long}/preferences")]
    public async Task<ActionResult<ResponseResult<bool>>> Update(
        long id,
        ConversationPreferencesRequest request,
        CancellationToken ct
    )
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);
        await preferences.UpdateAsync(tokenService.GetUserSqlId(), id, request, ct);
        return true.ToSuccessResponse();
    }

    [HttpPatch("categories/{id:long}/preferences")]
    public async Task<ActionResult<ResponseResult<bool>>> UpdateCategory(
        long id,
        ConversationCategoryPreferencesRequest request,
        CancellationToken ct
    )
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);
        await preferences.UpdateCategoryAsync(tokenService.GetUserSqlId(), id, request, ct);
        return true.ToSuccessResponse();
    }

    [HttpGet("categories")]
    public async Task<ResponseResult<List<ConversationCategoryDto>>> Categories(
        long? emailAccountId,
        bool unreadOnly,
        string? filter,
        CancellationToken ct
    ) =>
        (
            await preferences.GetCategoriesAsync(
                tokenService.GetUserSqlId(),
                emailAccountId,
                unreadOnly,
                filter,
                ct
            )
        ).ToSuccessResponse();

    [HttpGet("category-choices")]
    public async Task<ResponseResult<List<ConversationCategoryChoiceDto>>> Choices(
        CancellationToken ct
    ) => (await preferences.GetChoicesAsync(tokenService.GetUserSqlId(), ct)).ToSuccessResponse();

    [HttpPut("{id:long}/category")]
    public async Task<ActionResult<ResponseResult<bool>>> Move(
        long id,
        ConversationCategoryRequest request,
        CancellationToken ct
    )
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);
        await preferences.MoveAsync(tokenService.GetUserSqlId(), id, request, ct);
        return true.ToSuccessResponse();
    }
}
