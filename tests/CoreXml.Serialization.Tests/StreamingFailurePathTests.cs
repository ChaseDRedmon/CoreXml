using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Serialization.Tests;

public sealed class StreamingFailurePathTests
{
    public sealed class SimpleDto
    {
        public string? Name { get; set; }
    }

    [Test]
    public async Task SerializeAsync_SynchronousOperationCanceledInFastWrite_ReturnsCanceledTaskRatherThanFaulted()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var dto = new SimpleDto { Name = "Alice" };
        var pipeWriter = new CancelingPipeWriter(cts.Token);
        Task pipeTask = XmlSerializer.SerializeAsync(pipeWriter, dto);
        pipeTask.IsCanceled.ShouldBeTrue();
        await Should.ThrowAsync<OperationCanceledException>(async () => await pipeTask);
    }

    [Test]
    public async Task DeserializeAsync_PipeReader_MalformedInput_DoesNotStickReader()
    {
        byte[] bad = "<SimpleDto><Name>broken"u8.ToArray();
        var pipe = new Pipe();
        bad.CopyTo(pipe.Writer.GetSpan(bad.Length));
        pipe.Writer.Advance(bad.Length);
        await pipe.Writer.CompleteAsync();

        await Should.ThrowAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<SimpleDto>(pipe.Reader));

        // Reader must NOT be stuck in an active read operation.
        ReadResult after = await pipe.Reader.ReadAsync();
        pipe.Reader.AdvanceTo(after.Buffer.End);
        await pipe.Reader.CompleteAsync();
    }

    [Test]
    public async Task EbcdicUnsupportedEncoding_DoesNotEchoRawWireName()
    {
        const string sentinel = "SECRET-WIRE-ENC-XYZ";
        Encoding? ebcdic = CodePagesEncodingProvider.Instance.GetEncoding(500);
        if (ebcdic is null)
            Assert.Ignore("Code page 500 is not available in this runtime.");

        byte[] ebcdicHeader = ebcdic.GetBytes($"<?xml version=\"1.0\" encoding=\"{sentinel}\"?><SimpleDto/>");
        using var ms = new MemoryStream(ebcdicHeader);

        XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<SimpleDto>(ms));
        ex.Message.ShouldNotContain(sentinel);
    }

    private sealed class CancelingPipeWriter(CancellationToken canceledToken) : PipeWriter
    {
        private readonly byte[] _buf = new byte[512];
        public override void Advance(int bytes) => throw new OperationCanceledException(canceledToken);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buf;
        public override Span<byte> GetSpan(int sizeHint = 0) => _buf;
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromCanceled<FlushResult>(canceledToken);
    }
}
