using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.Tests;

[TestFixture]
public sealed class JsonBridgeFaultInjectionTests
{
    [Test]
    public async Task XmlJsonTranscoder_FaultingPipeReaderAndWriter_PropagatesIoFaultAndAdvancesCleanly()
    {
        var transcoder = new XmlJsonTranscoder();
        byte[] xml = Encoding.UTF8.GetBytes("<root><item>" + new string('X', 512) + "</item></root>");

        var failReader = new FaultingPipeReader(xml, chunkSize: 32, failOnReadCall: 3);
        var sinkWriter = new FaultingPipeWriter();
        await Should.ThrowAsync<IOException>(() =>
            transcoder.XmlToJsonAsync(failReader, sinkWriter));
        failReader.IsReadingActive.ShouldBeFalse();

        byte[] json = Encoding.UTF8.GetBytes("{\"root\":{\"item\":\"" + new string('Y', 512) + "\"}}");
        var failJsonReader = new FaultingPipeReader(json, chunkSize: 32, failOnReadCall: 3);
        await Should.ThrowAsync<IOException>(() =>
            transcoder.JsonToXmlAsync(failJsonReader, new FaultingPipeWriter()));
        failJsonReader.IsReadingActive.ShouldBeFalse();
    }

    [Test]
    public async Task XmlJsonTranscoder_PreCanceledToken_ThrowsOperationCanceled()
    {
        var transcoder = new XmlJsonTranscoder();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var reader = new FaultingPipeReader("<root/>"u8.ToArray(), chunkSize: 8);
        var writer = new FaultingPipeWriter();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            transcoder.XmlToJsonAsync(reader, writer, cts.Token));
        writer.WrittenSpan.Length.ShouldBe(0);
    }
}
