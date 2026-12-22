using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UzonMail.CorePlugin.Controllers.Emails;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.Utils.Resources.Langs;

namespace UzonMailDotNET.Test.UzonMail.Core.Emails;

[TestClass]
public sealed class EmailAccountWriteRequestTests
{
    [TestMethod]
    public async Task CreateBasicRejectsBodyThatCannotBindToAccount()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddNewtonsoftJson();
        using var provider = services.BuildServiceProvider();
        var controller = CreateController();
        var httpContext = new DefaultHttpContext { RequestServices = provider };
        httpContext.Request.ContentType = "application/json";
        await using var body = new MemoryStream(
            Encoding.UTF8.GetBytes("""{"sender":{"maxSendCountPerDay":2147483648}}""")
        );
        httpContext.Request.Body = body;
        var formatter = provider
            .GetRequiredService<IOptions<MvcOptions>>()
            .Value.InputFormatters.OfType<NewtonsoftJsonInputFormatter>()
            .Single(x => x.GetType() == typeof(NewtonsoftJsonInputFormatter));
        var metadata = provider
            .GetRequiredService<IModelMetadataProvider>()
            .GetMetadataForType(typeof(EmailAccountWriteDto));
        var binding = await formatter.ReadAsync(
            new InputFormatterContext(
                httpContext,
                string.Empty,
                controller.ModelState,
                metadata,
                (stream, encoding) => new StreamReader(stream, encoding, leaveOpen: true)
            )
        );

        Assert.IsTrue(binding.HasError);
        Assert.IsNull(binding.Model);
        var result = await controller.CreateBasic((EmailAccountWriteDto?)binding.Model);
        Assert.AreEqual((int)HttpStatusCode.BadRequest, result.Code);
        Assert.AreEqual(ApiErrorKey.InvalidRequest, result.LocalizedError?.Key);
    }

    [TestMethod]
    public async Task CreateBasicAndGraphRejectMissingBody()
    {
        var controller = CreateController();
        Assert.AreEqual((int)HttpStatusCode.BadRequest, (await controller.CreateBasic(null)).Code);
        Assert.AreEqual(
            (int)HttpStatusCode.BadRequest,
            (await controller.CreateMicrosoftGraph(null)).Code
        );
    }

    [TestMethod]
    public async Task UpdateRejectsInvalidModelStateEvenWhenRequestIsPresent()
    {
        var controller = CreateController();
        controller.ModelState.AddModelError("request", "Invalid input");

        var result = await controller.Update(1, new EmailAccountWriteDto());

        Assert.AreEqual((int)HttpStatusCode.BadRequest, result.Code);
    }

    private static EmailAccountsController CreateController() =>
        new(null!, null!, null!, null!) { ControllerContext = new ControllerContext() };
}
