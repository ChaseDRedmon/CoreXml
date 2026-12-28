using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.AspNetCore.Tests;

public sealed class CoreXmlInputFormatterErrorScrubbingTests
{
    private const string SentinelPhi = "PHI-SSN-999-88-7777";

    [Test]
    public async Task InputFormatter_DefaultsToScrubbedModelStateError_AndAllowsExplicitDetailedOptIn()
    {
        var defaultOptions = new CoreXmlOptions();
        defaultOptions.IncludeDetailedErrorMessages.ShouldBeFalse();

        byte[] payload = Encoding.UTF8.GetBytes($"<Int32>{SentinelPhi}</Int32>");

        var scrubbedFormatter = new CoreXmlInputFormatter(defaultOptions);
        InputFormatterContext scrubbedCtx = CreateContext(typeof(int), payload);
        InputFormatterResult scrubbedResult = await scrubbedFormatter.ReadRequestBodyAsync(scrubbedCtx, Encoding.UTF8);
        scrubbedResult.HasError.ShouldBeTrue();
        var scrubbedError = scrubbedCtx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
        scrubbedError.Exception.ShouldBeNull();
        scrubbedError.ErrorMessage.ShouldBe("The XML request body could not be parsed or deserialized.");
        scrubbedError.ErrorMessage.ShouldNotContain(SentinelPhi);

        var detailedFormatter = new CoreXmlInputFormatter(new CoreXmlOptions { IncludeDetailedErrorMessages = true });
        InputFormatterContext detailedCtx = CreateContext(typeof(int), payload);
        InputFormatterResult detailedResult = await detailedFormatter.ReadRequestBodyAsync(detailedCtx, Encoding.UTF8);
        detailedResult.HasError.ShouldBeTrue();
        var detailedError = detailedCtx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
        (detailedError.Exception is not null ||
            !string.Equals(detailedError.ErrorMessage, "The XML request body could not be parsed or deserialized.", StringComparison.Ordinal))
            .ShouldBeTrue();

        byte[] malformedPayload = Encoding.UTF8.GetBytes($"<Int32>{SentinelPhi}");

        InputFormatterContext malformedScrubbedCtx = CreateContext(typeof(int), malformedPayload);
        InputFormatterResult malformedScrubbedResult = await scrubbedFormatter.ReadRequestBodyAsync(malformedScrubbedCtx, Encoding.UTF8);
        malformedScrubbedResult.HasError.ShouldBeTrue();
        var malformedScrubbedError = malformedScrubbedCtx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
        malformedScrubbedError.Exception.ShouldBeNull();
        malformedScrubbedError.ErrorMessage.ShouldBe("The XML request body could not be parsed or deserialized.");
        malformedScrubbedError.ErrorMessage.ShouldNotContain(SentinelPhi);

        InputFormatterContext malformedDetailedCtx = CreateContext(typeof(int), malformedPayload);
        InputFormatterResult malformedDetailedResult = await detailedFormatter.ReadRequestBodyAsync(malformedDetailedCtx, Encoding.UTF8);
        malformedDetailedResult.HasError.ShouldBeTrue();
        var malformedDetailedError = malformedDetailedCtx.ModelState[string.Empty]!.Errors.ShouldHaveSingleItem();
        malformedDetailedError.Exception.ShouldBeOfType<XmlProcessingException>();
    }

    private static InputFormatterContext CreateContext(Type modelType, byte[] payload)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.ContentType = "application/xml";
        httpContext.Request.Body = new MemoryStream(payload);
        httpContext.Request.ContentLength = payload.Length;
        var provider = new EmptyModelMetadataProvider();
        return new InputFormatterContext(
            httpContext,
            "value",
            new ModelStateDictionary(),
            provider.GetMetadataForType(modelType),
            (s, e) => new StreamReader(s, e));
    }
}
