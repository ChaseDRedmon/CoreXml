using System.Buffers;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Compression.Tests;

[TestFixture]
public sealed class CompressionFaultInjectionTests
{
    [Test]
    public async Task ZstandardPipeWriter_FaultingSink_AbortsCleanlyWithoutValidFrame()
    {
        var faultingPipe = new FaultingPipeWriter(failOnFlushCall: 1);
        await using (var writer = new ZstandardPipeWriter(faultingPipe, leaveOpen: true))
        {
            writer.Write(Encoding.UTF8.GetBytes("<payload>" + new string('Z', 4096) + "</payload>"));
            await Should.ThrowAsync<IOException>(() => writer.FlushAsync().AsTask());
        }
    }

    [Test]
    public async Task ZstandardPipeWriter_PreCanceledFlush_ThrowsOperationCanceled()
    {
        var pipe = new FaultingPipeWriter();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await using var writer = new ZstandardPipeWriter(pipe, leaveOpen: true);
        writer.Write("<root>data</root>"u8);
        await Should.ThrowAsync<OperationCanceledException>(() => writer.FlushAsync(cts.Token).AsTask());
    }
}
