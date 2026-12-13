using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class ConversationRequestValidationTests
{
    [TestMethod]
    public void MvcAcceptsPartialUpdatesAndCategoryRemoval()
    {
        Validate(new ConversationPreferencesRequest(null, null, null, null, true, null));
        Validate(
            new ConversationPreferencesRequest(
                "Name",
                new string('x', 2000),
                null,
                null,
                null,
                null
            )
        );
        Validate(new ConversationCategoryRequest(null, new string('x', 100)));
        Validate(new ConversationCategoryRequest(null, null));
    }

    [TestMethod]
    public void MvcRejectsOverlongConversationFields()
    {
        Validate(
            new ConversationPreferencesRequest(
                new string('x', 201),
                new string('x', 2001),
                null,
                null,
                null,
                null
            ),
            nameof(ConversationPreferencesRequest.CustomTitle),
            nameof(ConversationPreferencesRequest.Remark)
        );
        Validate(
            new ConversationCategoryRequest(null, new string('x', 101)),
            nameof(ConversationCategoryRequest.Name)
        );
    }

    private static void Validate(object request, params string[] invalidFields)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var context = new ActionContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = provider }
        };
        provider
            .GetRequiredService<IObjectModelValidator>()
            .Validate(context, null, string.Empty, request);
        var errors = context
            .ModelState.Where(field => field.Value is { Errors.Count: > 0 })
            .Select(field => field.Key)
            .ToArray();
        CollectionAssert.AreEquivalent(invalidFields, errors);
    }
}
