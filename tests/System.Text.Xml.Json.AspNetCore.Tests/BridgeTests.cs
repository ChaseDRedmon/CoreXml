using System.Text;
using System.Text.Json;
using System.Text.Xml.Json.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace SystemTextXml.Json.AspNetCore.Tests;

public sealed class BridgeTests
{
    private const string Xml = "application/fhir+xml";
    private const string Json = "application/fhir+json";
    private const string ResourceXml = "<Location xmlns='http://hl7.org/fhir'><id value='a'/></Location>";
    private const string ResourceJson = """{"resourceType":"Location","id":"a"}""";

    [Theory]
    [InlineData(Xml, "", Json, ResourceXml)]
    [InlineData(Xml, "*/*", Json, ResourceXml)]
    [InlineData(Xml + "; fhirVersion=\"4.0\"; charset=UTF-8", Json + ";q=0.5, */*;q=0", Json, ResourceXml)]
    [InlineData(Json, "application/*", Xml, ResourceJson)]
    [InlineData(Json, Xml + ";fhirVersion=4.0; q=1, application/*;q=0", Xml, ResourceJson)]
    [InlineData(Json, Xml + ";fhirVersion=4.0, " + Xml + ";q=0", Xml, ResourceJson)]
    public async Task Negotiates_opposite_format_over_request_and_response_pipes(
        string source, string accept, string expected, string resource)
    {
        var context = Create(source, accept, resource);
        context.Response.Headers.Vary = "Origin";
        await new FhirDirectoryBridge().TranscodeAsync(context);
        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal(expected + "; charset=utf-8; fhirVersion=4.0", context.Response.ContentType);
        Assert.Contains("Origin", context.Response.Headers.Vary.ToArray(), StringComparer.Ordinal);
        Assert.Contains("Accept", context.Response.Headers.Vary.ToArray(), StringComparer.Ordinal);
        var response = (MemoryStream)context.Response.Body;
        string body = Encoding.UTF8.GetString(response.ToArray());
        if (string.Equals(expected, Xml, StringComparison.Ordinal))
        {
            Assert.True(XNode.DeepEquals(XElement.Parse(ResourceXml), XElement.Parse(body)));
        }
        else
        {
            Assert.Equal(ResourceJson, body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal("Location", json.RootElement.GetProperty("resourceType").GetString());
        }
        Assert.True(context.Request.Body.CanRead);
        Assert.True(response.CanWrite);
    }

    [Theory]
    [InlineData("", Json, 415)]
    [InlineData("application/xml", Json, 415)]
    [InlineData(Xml + "; charset=iso-8859-1", Json, 415)]
    [InlineData(Xml + "; fhirVersion=5.0", Json, 415)]
    [InlineData(Xml + "; q=0.9", Json, 415)]
    [InlineData(Xml, "application/json", 406)]
    [InlineData(Xml, Xml, 406)]
    [InlineData(Xml, Json + ";fhirVersion=5.0", 406)]
    [InlineData(Xml, "application/*;q=0, */*", 406)]
    [InlineData(Xml, Json + ";q=0, application/*", 406)]
    [InlineData(Xml, Json + ";charset=utf-8;q=0, " + Json, 406)]
    [InlineData(Xml, Json + ";q=2, */*", 400)]
    [InlineData(Xml, Json + ";q=0.1234, */*", 400)]
    [InlineData(Xml, Json + ";q=abc", 400)]
    [InlineData(Xml, Json + ";q=1;q=0", 400)]
    [InlineData(Xml, "invalid", 400)]
    public async Task Unacceptable_headers_return_without_consuming_input(string source, string accept, int status)
    {
        var context = Create(source, accept, ResourceXml);
        await new FhirDirectoryBridge().TranscodeAsync(context);
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(0, context.Request.Body.Position);
        Assert.Equal(0L, context.Response.ContentLength);
        Assert.Empty(((MemoryStream)context.Response.Body).ToArray());
    }

    [Fact]
    public async Task Request_limits_encoding_and_abort_apply_before_conversion()
    {
        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 128 });
        var context = Create(Json, Xml, ResourceJson);
        context.Request.Headers.ContentEncoding = "gzip";
        await bridge.TranscodeAsync(context);
        Assert.Equal(415, context.Response.StatusCode);
        context = Create(Json, Xml, ResourceJson);
        context.Request.ContentLength = 129;
        await bridge.TranscodeAsync(context);
        Assert.Equal(413, context.Response.StatusCode);
        context = Create(Xml, Json, new string(' ', 150) + ResourceXml);
        context.Request.ContentLength = null;
        await Assert.ThrowsAsync<InvalidDataException>(() => bridge.TranscodeAsync(context));
        context = Create(Xml, Json, ResourceXml);
        context.RequestAborted = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bridge.TranscodeAsync(context));
        Assert.Equal(0, context.Request.Body.Position);
    }

    private static DefaultHttpContext Create(string source, string accept, string body)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = source;
        context.Request.Headers.Accept = accept;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Response.Body = new MemoryStream();
        return context;
    }
}
