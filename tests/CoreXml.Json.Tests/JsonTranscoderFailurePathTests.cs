using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

public sealed class JsonTranscoderFailurePathTests
{
    private const string SentinelPhi = "PHI-PATIENT-999-88-7777";

    [TestCase("{\"" + SentinelPhi + "\": [invalid}")]
    [TestCase("{\"r\": \"" + SentinelPhi + "\" trailing}")]
    [TestCase("{\"r\": {\"a\": \"" + SentinelPhi + "\\xZZ\"}}")]
    [TestCase("{\"123" + SentinelPhi + "\": \"x\"}")]
    [TestCase("{\"r\": \"" + SentinelPhi + "\\u0001\"}")]
    public async Task Convention_JsonToXml_NormalizesAllParserAndWriterFaultsWithoutLeakingWireData(string badJson)
    {
        var map = new XmlJsonTranscoder();
        byte[] bytes = Encoding.UTF8.GetBytes(badJson);

        InvalidDataException syncEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.JsonToXml(bytes, new ArrayBufferWriter<byte>()));
        AssertScrubbed(syncEx);

        InvalidDataException pipeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
            () => TranscodeOneBytePipeAsync(map, bytes, fromXml: false));
        AssertScrubbed(pipeEx);
    }

    [TestCase("{\"resourceType\":\"Organization\",\"name\":\"" + SentinelPhi + "\" invalid}")]
    [TestCase("{\"resourceType\":\"Organization\",\"name\":\"" + SentinelPhi + "\\u0001\"}")]
    [TestCase("{\"resourceType\":\"Organization\",\"text\":{\"status\":\"generated\",\"div\":\"<div xmlns='http://www.w3.org/1999/xhtml'>" + SentinelPhi + "<b>unclosed</div>\"}}")]
    [TestCase("{\"resourceType\":\"Organization\",\"text\":{\"status\":\"generated\",\"div\":\"<div xmlns='http://www.w3.org/1999/xhtml' xmlns:p='urn:" + SentinelPhi + "' p:a='1' p:a='2'>text</div>\"}}")]
    public async Task Fhir_JsonToXml_NormalizesJsonNarrativeAndWriterFaultsWithoutLeakingWireData(string badJson)
    {
        var map = XmlJsonTranscoder.ForFhirR4Directory();
        byte[] bytes = Encoding.UTF8.GetBytes(badJson);

        InvalidDataException syncEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.JsonToXml(bytes, new ArrayBufferWriter<byte>()));
        AssertScrubbed(syncEx);

        InvalidDataException pipeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
            () => TranscodeOneBytePipeAsync(map, bytes, fromXml: false));
        AssertScrubbed(pipeEx);
    }

    [TestCase("<r><" + SentinelPhi + ">unclosed</r>")]
    [TestCase("<r xmlns:p='urn:" + SentinelPhi + "' p:dup='1' p:dup='2'/>")]
    [TestCase("<r xmlns:p='urn:" + SentinelPhi + "'><u:" + SentinelPhi + "/></r>")]
    [TestCase("<r><![CDATA[" + SentinelPhi + "")]
    [TestCase("<!DOCTYPE " + SentinelPhi + "><r/>")]
    public async Task Convention_XmlToJson_NormalizesAllParserAndNamespaceFaultsWithoutLeakingWireData(string badXml)
    {
        var map = new XmlJsonTranscoder();
        byte[] bytes = Encoding.UTF8.GetBytes(badXml);

        InvalidDataException syncEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.XmlToJson(bytes, new ArrayBufferWriter<byte>()));
        AssertScrubbed(syncEx);

        InvalidDataException pipeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
            () => TranscodeOneBytePipeAsync(map, bytes, fromXml: true));
        AssertScrubbed(pipeEx);
    }

    [TestCase("<Organization xmlns='http://hl7.org/fhir'><name value='" + SentinelPhi + "'><broken")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir'><text><status value='generated'/><div xmlns='http://www.w3.org/1999/xhtml'>" + SentinelPhi + "<b>unclosed</div></text></Organization>")]
    [TestCase("<Organization xmlns='http://hl7.org/fhir' xmlns:p='urn:" + SentinelPhi + "' p:a='1' p:a='2'/>")]
    public async Task Fhir_XmlToJson_NormalizesAllParserAndNarrativeFaultsWithoutLeakingWireData(string badXml)
    {
        var map = XmlJsonTranscoder.ForFhirR4Directory();
        byte[] bytes = Encoding.UTF8.GetBytes(badXml);

        InvalidDataException syncEx = ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.XmlToJson(bytes, new ArrayBufferWriter<byte>()));
        AssertScrubbed(syncEx);

        InvalidDataException pipeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(
            () => TranscodeOneBytePipeAsync(map, bytes, fromXml: true));
        AssertScrubbed(pipeEx);
    }

    [Test]
    public void XmlToJson_And_JsonToXml_InvalidUtf8Bytes_NormalizeToScrubbedInvalidDataException()
    {
        var map = new XmlJsonTranscoder();
        byte[] badXmlUtf8 = [.. Encoding.UTF8.GetBytes("<r>" + SentinelPhi), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("</r>")];
        byte[] badJsonUtf8 = [.. Encoding.UTF8.GetBytes("{\"r\":\"" + SentinelPhi), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("\"}")];

        AssertScrubbed(ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.XmlToJson(badXmlUtf8, new ArrayBufferWriter<byte>())));
        AssertScrubbed(ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(
            () => map.JsonToXml(badJsonUtf8, new ArrayBufferWriter<byte>())));
    }

    [Test]
    public void SinkExceptions_AreNotMaskedAsInvalidDataException()
    {
        var map = new XmlJsonTranscoder();
        var fhir = XmlJsonTranscoder.ForFhirR4Directory();

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(
            () => map.JsonToXml("{\"r\":\"ok\"}"u8, new ThrowingSink(new InvalidOperationException("sink-boom"))));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(
            () => map.XmlToJson("<r>ok</r>"u8, new ThrowingSink(new InvalidOperationException("sink-boom"))));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(
            () => fhir.JsonToXml(
                "{\"resourceType\":\"Organization\",\"text\":{\"status\":\"generated\",\"div\":\"<div xmlns='http://www.w3.org/1999/xhtml'>ok</div>\"}}"u8,
                new ThrowingSink(new InvalidOperationException("sink-boom"))));
    }

    private static void AssertScrubbed(InvalidDataException ex)
    {
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotBeNullOrWhiteSpace();
        ex.Message.ShouldNotContain(SentinelPhi, Case.Insensitive);
        ex.Message.ShouldNotContain("(Parameter", Case.Sensitive);
    }

    private static async Task TranscodeOneBytePipeAsync(XmlJsonTranscoder map, byte[] bytes, bool fromXml)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipeOptions = new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1, useSynchronizationContext: false);
        var input = new Pipe(pipeOptions);
        var output = new Pipe(pipeOptions);
        await using var sink = new MemoryStream();
        Task drain = output.Reader.CopyToAsync(sink, timeout.Token);
        Task pump = fromXml
            ? map.XmlToJsonAsync(input.Reader, output.Writer, timeout.Token)
            : map.JsonToXmlAsync(input.Reader, output.Writer, timeout.Token);

        Task producer = Task.Run(async () =>
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                await input.Writer.WriteAsync(bytes.AsMemory(i, 1), timeout.Token);
                await Task.Yield();
            }
            await input.Writer.CompleteAsync();
        }, timeout.Token);

        try
        {
            await pump.WaitAsync(timeout.Token);
        }
        finally
        {
            await input.Reader.CompleteAsync();
            await output.Writer.CompleteAsync();
            await Task.WhenAll(drain, producer).WaitAsync(timeout.Token);
            await output.Reader.CompleteAsync();
        }
    }

    private sealed class ThrowingSink(Exception error) : IBufferWriter<byte>
    {
        public void Advance(int count) => throw error;
        public Memory<byte> GetMemory(int sizeHint = 0) => throw error;
        public Span<byte> GetSpan(int sizeHint = 0) => throw error;
    }
}
