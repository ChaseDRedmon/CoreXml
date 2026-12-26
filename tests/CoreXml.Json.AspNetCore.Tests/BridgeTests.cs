using System.Text;
using System.Text.Json;
using CoreXml.Json.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.AspNetCore.Tests;

public sealed class BridgeTests
{
    private const string Xml = "application/fhir+xml";
    private const string Json = "application/fhir+json";
    private const string ResourceXml = "<Location xmlns='http://hl7.org/fhir'><id value='a'/></Location>";
    private const string ResourceJson = """{"resourceType":"Location","id":"a"}""";
    [TestCase(Xml,"",Json,ResourceXml)]
    [TestCase(Xml,"*/*",Json,ResourceXml)]
    [TestCase(Xml + "; fhirVersion=\"4.0\"; charset=UTF-8",Json + ";q=0.5, */*;q=0",Json,ResourceXml)]
    [TestCase(Json,"application/*",Xml,ResourceJson)]
    [TestCase(Json,Xml + ";fhirVersion=4.0; q=1, application/*;q=0",Xml,ResourceJson)]
    [TestCase(Json,Xml + ";fhirVersion=4.0, " + Xml + ";q=0",Xml,ResourceJson)]
    public async Task Negotiates_opposite_format_over_request_and_response_pipes(
        string source, string accept, string expected, string resource)
    {
        var context = Create(source, accept, resource);
        context.Response.Headers.Vary = "Origin";
        await new FhirDirectoryBridge().TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(200);
        context.Response.ContentType.ShouldBe(expected + "; charset=utf-8; fhirVersion=4.0");
        context.Response.Headers.Vary.ToArray().Contains("Origin", StringComparer.Ordinal).ShouldBeTrue();
        context.Response.Headers.Vary.ToArray().Contains("Accept", StringComparer.Ordinal).ShouldBeTrue();
        var response = (MemoryStream)context.Response.Body;
        string body = Encoding.UTF8.GetString(response.ToArray());
        if (string.Equals(expected, Xml, StringComparison.Ordinal))
        {
            XNode.DeepEquals(XElement.Parse(ResourceXml), XElement.Parse(body)).ShouldBeTrue();
        }
        else
        {
            body.ShouldBe(ResourceJson);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("resourceType").GetString().ShouldBe("Location");
        }
        context.Request.Body.CanRead.ShouldBeTrue();
        response.CanWrite.ShouldBeTrue();
    }
    [TestCase("",Json,415)]
    [TestCase("application/xml",Json,415)]
    [TestCase(Xml + "; charset=iso-8859-1",Json,415)]
    [TestCase(Xml + "; fhirVersion=5.0",Json,415)]
    [TestCase(Xml + "; q=0.9",Json,415)]
    [TestCase(Xml,"application/json",406)]
    [TestCase(Xml,Xml,406)]
    [TestCase(Xml,Json + ";fhirVersion=5.0",406)]
    [TestCase(Xml,"application/*;q=0, */*",406)]
    [TestCase(Xml,Json + ";q=0, application/*",406)]
    [TestCase(Xml,Json + ";charset=utf-8;q=0, " + Json,406)]
    [TestCase(Xml,Json + ";q=2, */*",400)]
    [TestCase(Xml,Json + ";q=0.1234, */*",400)]
    [TestCase(Xml,Json + ";q=abc",400)]
    [TestCase(Xml,Json + ";q=1;q=0",400)]
    [TestCase(Xml,"invalid",400)]
    public async Task Unacceptable_headers_return_without_consuming_input(string source, string accept, int status)
    {
        var context = Create(source, accept, ResourceXml);
        await new FhirDirectoryBridge().TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(status);
        context.Request.Body.Position.ShouldBe(0);
        context.Response.ContentLength.ShouldBe(0L);
        ((MemoryStream)context.Response.Body).ToArray().ShouldBeEmpty();
    }

    [Test]
    public async Task Request_limits_encoding_and_abort_apply_before_conversion()
    {
        var bridge = new FhirDirectoryBridge(new() { MaxDocumentBytes = 128 });
        var context = Create(Json, Xml, ResourceJson);
        context.Request.Headers.ContentEncoding = "gzip";
        await bridge.TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(415);
        context = Create(Json, Xml, ResourceJson);
        context.Request.ContentLength = 129;
        await bridge.TranscodeAsync(context);
        context.Response.StatusCode.ShouldBe(413);
        context = Create(Xml, Json, new string(' ', 150) + ResourceXml);
        context.Request.ContentLength = null;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => bridge.TranscodeAsync(context));
        context = Create(Xml, Json, ResourceXml);
        context.RequestAborted = new CancellationToken(canceled: true);
        await Should.ThrowAsync<OperationCanceledException>(() => bridge.TranscodeAsync(context));
        context.Request.Body.Position.ShouldBe(0);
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
