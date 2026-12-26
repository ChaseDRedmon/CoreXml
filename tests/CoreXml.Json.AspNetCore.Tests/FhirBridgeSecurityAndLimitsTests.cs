using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Json;
using CoreXml.Json.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.AspNetCore.Tests;

public sealed class FhirBridgeSecurityAndLimitsTests
{
    private const string FhirXml = "application/fhir+xml";
    private const string FhirJson = "application/fhir+json";
    private const string SampleXml = "<Location xmlns='http://hl7.org/fhir'><id value='loc-1'/></Location>";
    private const string SampleJson = """{"resourceType":"Location","id":"loc-1"}""";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test]
    public async Task Payload_size_limits_enforce_exact_content_length_unknown_length_and_output_expansion()
    {
        // 1. Exact Content-Length == MaxDocumentBytes succeeds (XML -> JSON where XML is larger than JSON).
        byte[] xmlBytes = Encoding.UTF8.GetBytes(SampleXml);
        var exactBridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxDocumentBytes = xmlBytes.Length });
        DefaultHttpContext exactCtx = CreateContext(FhirXml, FhirJson, xmlBytes);
        exactCtx.Request.ContentLength = xmlBytes.Length;
        await exactBridge.TranscodeAsync(exactCtx);
        exactCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        Encoding.UTF8.GetString(((MemoryStream)exactCtx.Response.Body).ToArray()).ShouldBe(SampleJson);

        // 2. Content-Length == MaxDocumentBytes + 1 returns 413 without touching request body.
        var unreadBody = new ThrowingReadStream();
        var tooLargeCtx = new DefaultHttpContext();
        tooLargeCtx.Request.ContentType = FhirXml;
        tooLargeCtx.Request.Headers.Accept = FhirJson;
        tooLargeCtx.Request.ContentLength = xmlBytes.Length + 1;
        tooLargeCtx.Request.Body = unreadBody;
        tooLargeCtx.Response.Body = new MemoryStream();
        await exactBridge.TranscodeAsync(tooLargeCtx);
        tooLargeCtx.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        tooLargeCtx.Response.ContentLength.ShouldBe(0L);
        unreadBody.ReadAttempted.ShouldBeFalse();

        // 3. Unknown Content-Length (null) with oversized JSON body throws InvalidDataException.
        string oversizedJson = """{"resourceType":"Organization","name":""" + "\"" + new string('a', 200) + "\"}";
        DefaultHttpContext unknownLenCtx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(oversizedJson));
        unknownLenCtx.Request.ContentLength = null;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => exactBridge.TranscodeAsync(unknownLenCtx));

        // 4. Output expansion exceeding MaxDocumentBytes:
        //    (a) Small valid JSON expanding to larger XML > MaxDocumentBytes.
        const string ExpandingJson = """{"resourceType":"Organization","name":"A&&&&&&&&&&B"}""";
        byte[] expandingJsonBytes = Encoding.UTF8.GetBytes(ExpandingJson);
        var probeCtx = CreateContext(FhirJson, FhirXml, expandingJsonBytes);
        await new FhirDirectoryBridge().TranscodeAsync(probeCtx);
        int expandedXmlLen = ((MemoryStream)probeCtx.Response.Body).ToArray().Length;
        (expandedXmlLen > expandingJsonBytes.Length).ShouldBeTrue();

        var jsonExpandBridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxDocumentBytes = expandingJsonBytes.Length + 5 });
        DefaultHttpContext jsonExpandCtx = CreateContext(FhirJson, FhirXml, expandingJsonBytes);
        jsonExpandCtx.Request.ContentLength = expandingJsonBytes.Length;
        Exception? jsonExpandErr = await TestRecord.ExceptionAsync(() => jsonExpandBridge.TranscodeAsync(jsonExpandCtx));
        (jsonExpandErr is InvalidDataException or InvalidOperationException).ShouldBeTrue(jsonExpandErr?.ToString());

        //    (b) Small valid XML expanding to larger JSON > MaxDocumentBytes (&lt; is 4 bytes in XML, \u003C is 6 bytes in JSON).
        string expandingXml = "<Location xmlns='http://hl7.org/fhir'><name value='" + string.Concat(Enumerable.Repeat("&lt;", 30)) + "'/></Location>";
        byte[] expandingXmlBytes = Encoding.UTF8.GetBytes(expandingXml);
        var probeXmlCtx = CreateContext(FhirXml, FhirJson, expandingXmlBytes);
        await new FhirDirectoryBridge().TranscodeAsync(probeXmlCtx);
        int expandedJsonLen = ((MemoryStream)probeXmlCtx.Response.Body).ToArray().Length;
        (expandedJsonLen > expandingXmlBytes.Length).ShouldBeTrue();

        var xmlExpandBridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxDocumentBytes = expandingXmlBytes.Length + 5 });
        DefaultHttpContext xmlExpandCtx = CreateContext(FhirXml, FhirJson, expandingXmlBytes);
        xmlExpandCtx.Request.ContentLength = expandingXmlBytes.Length;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => xmlExpandBridge.TranscodeAsync(xmlExpandCtx));
    }
    [TestCase("identity",StatusCodes.Status200OK)]
    [TestCase("IDENTITY",StatusCodes.Status200OK)]
    [TestCase("Identity",StatusCodes.Status200OK)]
    [TestCase("br",StatusCodes.Status415UnsupportedMediaType)]
    [TestCase("identity, gzip",StatusCodes.Status415UnsupportedMediaType)]
    public async Task Content_encoding_negotiation_accepts_only_identity(string encoding, int expectedStatus)
    {
        DefaultHttpContext ctx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(SampleXml));
        ctx.Request.Headers.ContentEncoding = encoding;
        await new FhirDirectoryBridge().TranscodeAsync(ctx);
        ctx.Response.StatusCode.ShouldBe(expectedStatus);
    }
    // Duplicate / unknown Content-Type parameters -> 415.
    [TestCase(FhirXml + "; charset=utf-8; charset=utf-8",FhirJson,StatusCodes.Status415UnsupportedMediaType)]
    [TestCase(FhirXml + "; fhirVersion=4.0; fhirVersion=4.0",FhirJson,StatusCodes.Status415UnsupportedMediaType)]
    [TestCase(FhirXml + "; unknown=1",FhirJson,StatusCodes.Status415UnsupportedMediaType)]
    [TestCase(FhirJson + "; profile=\"urn:test\"",FhirXml,StatusCodes.Status415UnsupportedMediaType)]
    // Unknown / duplicate Accept parameters -> 406.
    [TestCase(FhirXml,FhirJson + "; custom=1",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + "; charset=utf-8; charset=utf-8",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + "; fhirVersion=4.0; fhirVersion=4.0",StatusCodes.Status406NotAcceptable)]
    // Equal-specificity lower q tie-breaking -> 406 when any equal-specificity entry has q=0.
    [TestCase(FhirXml,FhirJson + ";q=0.8, " + FhirJson + ";q=0",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + ";q=0, " + FhirJson + ";q=0.8",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + ";q=0.8, " + FhirJson + ";q=0.2",StatusCodes.Status200OK)]
    // RFC 9110 qvalue edges.
    [TestCase(FhirXml,FhirJson + ";q=1.000",StatusCodes.Status200OK)]
    [TestCase(FhirXml,FhirJson + ";q=1.",StatusCodes.Status200OK)]
    [TestCase(FhirXml,FhirJson + ";q=0.",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + ";q=0.000",StatusCodes.Status406NotAcceptable)]
    [TestCase(FhirXml,FhirJson + ";q=1.001",StatusCodes.Status400BadRequest)]
    [TestCase(FhirXml,FhirJson + ";q=.5",StatusCodes.Status400BadRequest)]
    [TestCase(FhirXml,FhirJson + ";q=1.0000",StatusCodes.Status400BadRequest)]
    public async Task Http_negotiation_handles_parameter_and_qvalue_edge_cases(string contentType, string accept, int expectedStatus)
    {
        byte[] body = contentType.StartsWith(FhirJson, StringComparison.OrdinalIgnoreCase)
            ? Encoding.UTF8.GetBytes(SampleJson)
            : Encoding.UTF8.GetBytes(SampleXml);
        DefaultHttpContext ctx = CreateContext(contentType, accept, body);
        await new FhirDirectoryBridge().TranscodeAsync(ctx);
        ctx.Response.StatusCode.ShouldBe(expectedStatus);
        if (expectedStatus != StatusCodes.Status200OK)
        {
            ctx.Request.Body.Position.ShouldBe(0);
            ctx.Response.ContentLength.ShouldBe(0L);
        }
    }

    [Test]
    public async Task Multiple_accept_header_lines_are_combined_for_negotiation()
    {
        var bridge = new FhirDirectoryBridge();

        DefaultHttpContext okCtx = CreateContext(FhirXml, "", Encoding.UTF8.GetBytes(SampleXml));
        okCtx.Request.Headers.Accept = new StringValues(["text/html;q=0.9", FhirJson + ";q=0.5"]);
        await bridge.TranscodeAsync(okCtx);
        okCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);

        DefaultHttpContext excludedCtx = CreateContext(FhirXml, "", Encoding.UTF8.GetBytes(SampleXml));
        excludedCtx.Request.Headers.Accept = new StringValues([FhirJson + ";q=0.8", FhirJson + ";q=0"]);
        await bridge.TranscodeAsync(excludedCtx);
        excludedCtx.Response.StatusCode.ShouldBe(StatusCodes.Status406NotAcceptable);
    }

    [Test]
    public async Task Lifecycle_guards_reject_null_context_and_already_started_response()
    {
        var bridge = new FhirDirectoryBridge();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentNullException>(() => bridge.TranscodeAsync(null!));

        var ctx = new DefaultHttpContext();
        ctx.Features.Set<IHttpResponseFeature>(new StartedResponseFeature());
        ctx.Request.ContentType = FhirXml;
        ctx.Request.Headers.Accept = FhirJson;
        ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(SampleXml));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => bridge.TranscodeAsync(ctx));
    }
    // Empty and truncated XML.
    [TestCase("")]
    [TestCase("   \r\n  ")]
    [TestCase("<Bundle xmlns='http://hl7.org/fhir'><type value='searchset'/><entry><resource><Organization>")]
    // Unknown XML root.
    [TestCase("<Patient xmlns='http://hl7.org/fhir'><id value='p1'/></Patient>")]
    // Invalid FHIR signed, unsigned, and decimal primitives.
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url='urn:i'><valueInteger value='2147483648'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url='urn:i'><valueInteger value='1.5'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url='urn:i'><valueInteger value='+1'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url='urn:u'><valueUnsignedInt value='-1'/></extension></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><extension url='urn:u'><valueUnsignedInt value='-0'/></extension></Organization>")]
    [TestCase("<Bundle xmlns='http://hl7.org/fhir'><total value='-1'/></Bundle>")]
    [TestCase("<Bundle xmlns='http://hl7.org/fhir'><total value='2147483648'/></Bundle>")]
    [TestCase("<Bundle xmlns='http://hl7.org/fhir'><total value='1.0'/></Bundle>")]
    [TestCase("<Location xmlns='http://hl7.org/fhir'><position><longitude value='NaN'/></position></Location>")]
    [TestCase("<Location xmlns='http://hl7.org/fhir'><position><longitude value='Infinity'/></position></Location>")]
    [TestCase("<Location xmlns='http://hl7.org/fhir'><position><longitude value='1.2.3'/></position></Location>")]
    // Malformed XHTML narrative.
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'><iframe/>text</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml' style='color:red'>text</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml' class=' '>text</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><p xmlns='http://www.w3.org/1999/xhtml'>wrong root</p></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'><b>unclosed</div></text></Organization>")]
    public async Task Malformed_fhir_xml_payloads_are_rejected(string badXml)
    {
        var bridge = new FhirDirectoryBridge();
        DefaultHttpContext ctx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(badXml));
        Exception? err = await TestRecord.ExceptionAsync(() => bridge.TranscodeAsync(ctx));
        (err is InvalidDataException or FormatException or XmlProcessingException).ShouldBeTrue(err?.ToString());
    }
    // Empty and truncated JSON.
    [TestCase("")]
    [TestCase("   \r\n  ")]
    [TestCase("""{"resourceType":"Bundle","entry":[{"resource":{"resourceType":"Organization""")]
    // Missing or wrong resourceType.
    [TestCase("""{"id":"a"}""")]
    [TestCase("""{"resourceType":"Patient","id":"a"}""")]
    [TestCase("""{"resourceType":123,"id":"a"}""")]
    // entry on non-Bundle Organization & duplicate entry.
    [TestCase("""{"resourceType":"Organization","entry":[{"resource":{"resourceType":"Location","id":"a"}}]}""")]
    [TestCase("""{"resourceType":"Bundle","entry":[{"fullUrl":"urn:1"}],"entry":[{"fullUrl":"urn:2"}]}""")]
    // Invalid FHIR signed, unsigned, and decimal primitives.
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:i","valueInteger":2147483648}]}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:i","valueInteger":1.5}]}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:i","valueInteger":"1"}]}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:u","valueUnsignedInt":-1}]}""")]
    [TestCase("""{"resourceType":"Organization","extension":[{"url":"urn:u","valueUnsignedInt":-0}]}""")]
    [TestCase("""{"resourceType":"Bundle","total":2147483648}""")]
    [TestCase("""{"resourceType":"Bundle","total":1.5}""")]
    [TestCase("""{"resourceType":"Location","position":{"longitude":"1.0"}}""")]
    [TestCase("""{"resourceType":"Location","position":{"longitude":true}}""")]
    // Malformed XHTML narrative.
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'><b>unclosed</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'><svg/>text</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml' style='x'>text</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml' id=' '>text</div>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<span xmlns='http://www.w3.org/1999/xhtml'>text</span>"}}""")]
    [TestCase("""{"resourceType":"Organization","text":{"status":"generated","div":"<div xmlns='http://www.w3.org/1999/xhtml'>a</div><div xmlns='http://www.w3.org/1999/xhtml'>b</div>"}}""")]
    public async Task Malformed_fhir_json_payloads_are_rejected(string badJson)
    {
        var bridge = new FhirDirectoryBridge();
        DefaultHttpContext ctx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(badJson));
        Exception? err = await TestRecord.ExceptionAsync(() => bridge.TranscodeAsync(ctx));
        (err is InvalidDataException or JsonException or FormatException or XmlProcessingException).ShouldBeTrue(err?.ToString());
    }

    [Test]
    public async Task Fhir_max_depth_128_vs_129_and_max_buffered_bytes_boundaries_are_enforced()
    {
        var bridge128 = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxDepth = 128 });

        // 1. Nested extensions inside Organization: depth 128 succeeds, depth 129 fails in both directions.
        string okExtXml = BuildNestedExtensionXml(totalDepth: 128);
        DefaultHttpContext okExtXmlCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(okExtXml));
        await bridge128.TranscodeAsync(okExtXmlCtx);
        okExtXmlCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        byte[] okExtJsonBytes = ((MemoryStream)okExtXmlCtx.Response.Body).ToArray();

        DefaultHttpContext okExtJsonCtx = CreateContext(FhirJson, FhirXml, okExtJsonBytes);
        await bridge128.TranscodeAsync(okExtJsonCtx);
        okExtJsonCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);

        string deepExtXml = BuildNestedExtensionXml(totalDepth: 129);
        DefaultHttpContext deepExtXmlCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(deepExtXml));
        Exception? deepXmlErr = await TestRecord.ExceptionAsync(() => bridge128.TranscodeAsync(deepExtXmlCtx));
        (deepXmlErr is XmlProcessingException or InvalidDataException).ShouldBeTrue(deepXmlErr?.ToString());

        string deepExtJson = BuildNestedExtensionJson(totalDepth: 129);
        DefaultHttpContext deepExtJsonCtx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(deepExtJson));
        Exception? deepJsonErr = await TestRecord.ExceptionAsync(() => bridge128.TranscodeAsync(deepExtJsonCtx));
        (deepJsonErr is InvalidOperationException or InvalidDataException).ShouldBeTrue(deepJsonErr?.ToString());

        // 2. Nested XHTML narrative inside Organization: depth 128 succeeds, depth 129 fails in both directions.
        string okNarrXml = BuildNestedNarrativeXml(totalDepth: 128);
        DefaultHttpContext okNarrXmlCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(okNarrXml));
        await bridge128.TranscodeAsync(okNarrXmlCtx);
        okNarrXmlCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        byte[] okNarrJsonBytes = ((MemoryStream)okNarrXmlCtx.Response.Body).ToArray();

        DefaultHttpContext okNarrJsonCtx = CreateContext(FhirJson, FhirXml, okNarrJsonBytes);
        await bridge128.TranscodeAsync(okNarrJsonCtx);
        okNarrJsonCtx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);

        string deepNarrXml = BuildNestedNarrativeXml(totalDepth: 129);
        DefaultHttpContext deepNarrXmlCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(deepNarrXml));
        Exception? deepNarrXmlErr = await TestRecord.ExceptionAsync(() => bridge128.TranscodeAsync(deepNarrXmlCtx));
        (deepNarrXmlErr is XmlProcessingException or InvalidDataException or InvalidOperationException).ShouldBeTrue(deepNarrXmlErr?.ToString());

        string deepNarrJson = BuildNestedNarrativeJson(totalDepth: 129);
        DefaultHttpContext deepNarrJsonCtx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(deepNarrJson));
        Exception? deepNarrJsonErr = await TestRecord.ExceptionAsync(() => bridge128.TranscodeAsync(deepNarrJsonCtx));
        (deepNarrJsonErr is XmlProcessingException or InvalidOperationException or InvalidDataException).ShouldBeTrue(deepNarrJsonErr?.ToString());

        // 3. MaxBufferedBytes enforced on FHIR narrative (XML -> JSON) and Bundle header/entry (JSON -> XML).
        var bufferedBridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxBufferedBytes = 128 });

        string bigNarrativeXml = "<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'>" +
            new string('x', 200) + "</div></text></Organization>";
        DefaultHttpContext bigNarrCtx = CreateContext(FhirXml, FhirJson, Encoding.UTF8.GetBytes(bigNarrativeXml));
        Exception? bigNarrErr = await TestRecord.ExceptionAsync(() => bufferedBridge.TranscodeAsync(bigNarrCtx));
        (bigNarrErr is InvalidDataException or InvalidOperationException).ShouldBeTrue(bigNarrErr?.ToString());

        string bigEntryJson = """{"resourceType":"Bundle","entry":[{"resource":{"resourceType":"Organization","name":""" +
            "\"" + new string('y', 200) + "\"}}]}";
        DefaultHttpContext bigEntryCtx = CreateContext(FhirJson, FhirXml, Encoding.UTF8.GetBytes(bigEntryJson));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => bufferedBridge.TranscodeAsync(bigEntryCtx));

        // 4. L-09: Valid RFC 8259 JSON with XML-illegal control char or writer quota overflow normalizes to InvalidDataException.
        var bridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxDocumentBytes = 128 });
        DefaultHttpContext ctrlCtx = CreateContext(FhirJson, FhirXml, "{\"resourceType\":\"Organization\",\"name\":\"a\\u0001b\"}"u8.ToArray());
        InvalidDataException ctrlEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => bridge.TranscodeAsync(ctrlCtx));
        ctrlEx.Message.ShouldNotContain("(Parameter",Case.Sensitive);
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task Mid_stream_request_aborted_cancels_live_pipe_transcode(bool fromXml)
    {
        var bridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions { MaxBufferedBytes = 128 });
        using var timeout = new CancellationTokenSource(Timeout);
        using var abortCts = new CancellationTokenSource();

        var requestPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
        var responsePipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));

        DefaultHttpContext ctx = CreatePipeContext(
            fromXml ? FhirXml : FhirJson,
            fromXml ? FhirJson : FhirXml,
            requestPipe.Reader,
            responsePipe.Writer,
            abortCts.Token);

        Task transcode = bridge.TranscodeAsync(ctx);

        byte[] partialPrefix = fromXml
            ? "<Bundle xmlns='http://hl7.org/fhir'><type value='searchset'/><entry><resource><Organization><id value='o1'/></Organization></resource></entry>"u8.ToArray()
            : """{"resourceType":"Bundle","type":"searchset","entry":[{"fullUrl":"urn:1","resource":{"resourceType":"Organization","name":"A"}},{"fullUrl":"urn:2","resource":{"resourceType":"Organization","name":"B"}}"""u8.ToArray();

        await requestPipe.Writer.WriteAsync(partialPrefix, timeout.Token);

        // Observe streamed output arriving before EOF, confirming live pipe progress.
        ReadResult streamed = await responsePipe.Reader.ReadAsync(timeout.Token);
        (streamed.Buffer.Length > 0).ShouldBeTrue();
        transcode.IsCompleted.ShouldBeFalse();

        abortCts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => transcode.WaitAsync(timeout.Token));

        responsePipe.Reader.AdvanceTo(streamed.Buffer.End);
        await requestPipe.Writer.CompleteAsync();
        await requestPipe.Reader.CompleteAsync();
        await responsePipe.Writer.CompleteAsync();
        await responsePipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task Concurrent_live_pipe_requests_share_one_bridge_instance_without_interference()
    {
        var bridge = new FhirDirectoryBridge();
        using var timeout = new CancellationTokenSource(Timeout);

        Task[] workers = Enumerable.Range(0, 16).Select(async i =>
        {
            bool fromXml = (i & 1) == 0;
            string id = string.Format(CultureInfo.InvariantCulture, "org-{0}", i);
            string xml = string.Format(CultureInfo.InvariantCulture,
                "<Organization xmlns='http://hl7.org/fhir'><id value='{0}'/><name value='Name {0}'/></Organization>", id);
            string json = string.Format(CultureInfo.InvariantCulture,
                "{{\"resourceType\":\"Organization\",\"id\":\"{0}\",\"name\":\"Name {0}\"}}", id);

            byte[] inputBytes = Encoding.UTF8.GetBytes(fromXml ? xml : json);
            var reqPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 32, resumeWriterThreshold: 16, useSynchronizationContext: false));
            var respPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 32, resumeWriterThreshold: 16, useSynchronizationContext: false));

            DefaultHttpContext ctx = CreatePipeContext(
                fromXml ? FhirXml : FhirJson,
                fromXml ? FhirJson : FhirXml,
                reqPipe.Reader,
                respPipe.Writer,
                timeout.Token);

            await using var captured = new MemoryStream();
            Task drain = respPipe.Reader.CopyToAsync(captured, timeout.Token);
            Task transcode = bridge.TranscodeAsync(ctx);

            for (int offset = 0; offset < inputBytes.Length; offset += 7)
            {
                await reqPipe.Writer.WriteAsync(inputBytes.AsMemory(offset, Math.Min(7, inputBytes.Length - offset)), timeout.Token);
                await Task.Yield();
            }
            await reqPipe.Writer.CompleteAsync();
            await transcode;
            await respPipe.Writer.CompleteAsync();
            await drain;
            await reqPipe.Reader.CompleteAsync();
            await respPipe.Reader.CompleteAsync();

            ctx.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
            string output = Encoding.UTF8.GetString(captured.ToArray());
            if (fromXml)
            {
                output.ShouldBe(json);
            }
            else
            {
                XNode.DeepEquals(XElement.Parse(xml), XElement.Parse(output)).ShouldBeTrue();
            }
        }).ToArray();

        await Task.WhenAll(workers).WaitAsync(timeout.Token);
    }

    [Test]
    public async Task Real_kestrel_http_pipe_round_trip_negotiates_and_streams_both_directions()
    {
        var bridge = new FhirDirectoryBridge();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");

        await using WebApplication app = builder.Build();
        app.MapPost("/fhir/transcode", context => bridge.TranscodeAsync(context));
        await app.StartAsync();

        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = Timeout };

        // XML -> JSON over Kestrel HTTP pipes.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/fhir/transcode"))
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirJson));
            request.Content = new StringContent(SampleXml, Encoding.UTF8, FhirXml);
            using HttpResponseMessage response = await client.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (response.Content.Headers.ContentType?.MediaType).ShouldBe(FhirJson);
            string body = await response.Content.ReadAsStringAsync();
            body.ShouldBe(SampleJson);
        }

        // JSON -> XML over Kestrel HTTP pipes.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/fhir/transcode"))
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirXml));
            request.Content = new StringContent(SampleJson, Encoding.UTF8, FhirJson);
            using HttpResponseMessage response = await client.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (response.Content.Headers.ContentType?.MediaType).ShouldBe(FhirXml);
            string body = await response.Content.ReadAsStringAsync();
            XNode.DeepEquals(XElement.Parse(SampleXml), XElement.Parse(body)).ShouldBeTrue();
        }

        // Unacceptable Accept -> 406 over Kestrel.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/fhir/transcode"))
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
            request.Content = new StringContent(SampleXml, Encoding.UTF8, FhirXml);
            using HttpResponseMessage response = await client.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.NotAcceptable);
        }

        await app.StopAsync();
    }

    private static DefaultHttpContext CreateContext(string contentType, string accept, byte[] body)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = contentType;
        if (!string.IsNullOrEmpty(accept))
            context.Request.Headers.Accept = accept;
        context.Request.Body = new MemoryStream(body);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static DefaultHttpContext CreatePipeContext(string contentType, string accept,
        PipeReader reader, PipeWriter writer, CancellationToken requestAborted)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = contentType;
        context.Request.Headers.Accept = accept;
        context.RequestAborted = requestAborted;
        context.Features.Set<IRequestBodyPipeFeature>(new PipeRequestBodyFeature(reader));
        context.Features.Set<IHttpResponseBodyFeature>(new PipeResponseBodyFeature(writer));
        return context;
    }

    private static string BuildNestedExtensionXml(int totalDepth)
    {
        // Level 1: <Organization>, Levels 2..(totalDepth-1): <extension>, Level totalDepth: <valueCode/>
        int extensions = totalDepth - 2;
        var sb = new StringBuilder("<Organization xmlns='http://hl7.org/fhir'>");
        for (int i = 0; i < extensions; i++) sb.Append("<extension url='urn:d'>");
        sb.Append("<valueCode value='ok'/>");
        for (int i = 0; i < extensions; i++) sb.Append("</extension>");
        sb.Append("</Organization>");
        return sb.ToString();
    }

    private static string BuildNestedExtensionJson(int totalDepth)
    {
        int extensions = totalDepth - 2;
        var sb = new StringBuilder("""{"resourceType":"Organization",""");
        for (int i = 0; i < extensions; i++)
        {
            sb.Append("\"extension\":[{\"url\":\"urn:d\",");
        }
        sb.Append("\"valueCode\":\"ok\"");
        for (int i = 0; i < extensions; i++) sb.Append("}]");
        sb.Append('}');
        return sb.ToString();
    }

    private static string BuildNestedNarrativeXml(int totalDepth)
    {
        // Level 1: Organization, Level 2: text, Level 3: div, Levels 4..totalDepth: span
        int spans = totalDepth - 3;
        var sb = new StringBuilder("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'>");
        for (int i = 0; i < spans; i++) sb.Append("<span>");
        sb.Append("ok");
        for (int i = 0; i < spans; i++) sb.Append("</span>");
        sb.Append("</div></text></Organization>");
        return sb.ToString();
    }

    private static string BuildNestedNarrativeJson(int totalDepth)
    {
        int spans = totalDepth - 3;
        var div = new StringBuilder("<div xmlns='http://www.w3.org/1999/xhtml'>");
        for (int i = 0; i < spans; i++) div.Append("<span>");
        div.Append("ok");
        for (int i = 0; i < spans; i++) div.Append("</span>");
        div.Append("</div>");
        return """{"resourceType":"Organization","text":{"status":"generated","div":""" + JsonSerializer.Serialize(div.ToString()) + "}}";
    }

    private sealed class ThrowingReadStream : Stream
    {
        internal bool ReadAttempted { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadAttempted = true;
            throw new InvalidOperationException("Request body should not have been read.");
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadAttempted = true;
            throw new InvalidOperationException("Request body should not have been read.");
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StartedResponseFeature : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    private sealed class PipeRequestBodyFeature(PipeReader reader) : IRequestBodyPipeFeature
    {
        public PipeReader Reader => reader;
    }

    private sealed class PipeResponseBodyFeature(PipeWriter writer) : IHttpResponseBodyFeature
    {
        public Stream Stream => throw new NotSupportedException();
        public PipeWriter Writer => writer;
        public Task CompleteAsync() => writer.CompleteAsync().AsTask();
        public void DisableBuffering() { }
        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
