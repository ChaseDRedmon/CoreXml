using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Json;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

public sealed class Med1JsonXml11Tests
{
    [Test]
    public async Task XmlToJson_RejectsXml11Declaration_AcrossConventionAndFhirModes()
    {
        byte[] xml11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><r>ok</r>");
        var conv = new XmlJsonTranscoder();

        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => conv.XmlToJson(xml11, new ArrayBufferWriter<byte>()));

        using (var src = new MemoryStream(xml11))
        using (var dst = new MemoryStream())
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => conv.XmlToJsonAsync(src, dst));

        var pipeIn = new Pipe();
        var pipeOut = new Pipe();
        await pipeIn.Writer.WriteAsync(xml11);
        await pipeIn.Writer.CompleteAsync();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => conv.XmlToJsonAsync(pipeIn.Reader, pipeOut.Writer));
        await pipeIn.Reader.CompleteAsync();
        await pipeOut.Writer.CompleteAsync();
        await pipeOut.Reader.CompleteAsync();

        var fhir = XmlJsonTranscoder.ForFhirR4Directory();
        byte[] fhirXml11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><Organization xmlns=\"http://hl7.org/fhir\"><name value=\"Org\"/></Organization>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => fhir.XmlToJson(fhirXml11, new ArrayBufferWriter<byte>()));

        // XML 1.0 declaration continues to succeed.
        var output = new ArrayBufferWriter<byte>();
        conv.XmlToJson("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>"u8, output);
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe("{\"r\":\"ok\"}");
    }
}
