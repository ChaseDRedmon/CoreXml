using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Compression.Tests;

[TestFixture]
public sealed class CompressionFailurePathTests
{
    [Test]
    public async Task ZstandardPipeWriter_UncompletedDisposeAndDisposeAsync_AbortsWithoutTrailerAndPropagatesError()
    {
        // 1. leaveOpen: true + SetSourceLength set + sync Dispose without Complete:
        //    Dispose() must NOT throw a masking InvalidDataException or write a valid trailer.
        var wire1 = new Pipe();
        using (var writer = new ZstandardPipeWriter(wire1.Writer, leaveOpen: true))
        {
            writer.SetSourceLength(100);
            writer.Write("<root><partial>"u8);
            await writer.FlushAsync();
        }
        await wire1.Writer.CompleteAsync();
        byte[] bytes1 = await DrainPipeAsync(wire1.Reader);
        await wire1.Reader.CompleteAsync();
        Should.Throw<InvalidDataException>(() => DecompressAll(bytes1));

        // 2. leaveOpen: false + async DisposeAsync without CompleteAsync:
        //    Destination pipe reader observes an IOException (abort), NOT clean EOF.
        var wire2 = new Pipe();
        await using (var writer = new ZstandardPipeWriter(wire2.Writer, leaveOpen: false))
        {
            writer.SetSourceLength(100);
            writer.Write("<root><partial>"u8);
            await writer.FlushAsync();
        }
        await Should.ThrowAsync<IOException>(() => DrainPipeAsync(wire2.Reader));
        await wire2.Reader.CompleteAsync();
    }

    [Test]
    public async Task ZstandardPipeWriter_SingleChunkWriteAsyncCanceled_AbortsFrameAndCannotBeCompletedAsValid()
    {
        var wire = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32));
        // Payload (4096 bytes) fits in a single chunk (< default flushThreshold 16384),
        // exercising the single-chunk TransferAsync IsCanceled abort path.
        await using var writer = new ZstandardPipeWriter(wire.Writer, leaveOpen: true, flushThreshold: 16384);
        byte[] payload = new byte[4096];
        new Random(1527).NextBytes(payload);

        Task<FlushResult> writeTask = writer.WriteAsync(payload).AsTask();
        writeTask.IsCompleted.ShouldBeFalse();
        writer.CancelPendingFlush();

        FlushResult res = await writeTask.WaitAsync(TimeSpan.FromSeconds(10));
        res.IsCanceled.ShouldBeTrue();

        // Writer must now be aborted; subsequent writes fail closed and CompleteAsync cannot emit a valid trailer.
        Should.Throw<InvalidOperationException>(() => writer.GetMemory());
        await writer.CompleteAsync();
        await wire.Writer.CompleteAsync();

        byte[] partial = await DrainPipeAsync(wire.Reader);
        await wire.Reader.CompleteAsync();
        Should.Throw<InvalidDataException>(() => DecompressAll(partial));
    }

    [Test]
    public async Task ZstdXmlDirectoryStore_FaultedOrCanceledDecode_DisposesDecoderInsteadOfPooling()
    {
        using var builder = new ZstdXmlDirectoryBuilder<int>("<Dir>"u8, "</Dir>"u8);
        var expected = new StringBuilder("<Dir>");
        for (int i = 0; i < 200; i++)
        {
            string entry = $"<E>{i}-{new string('A', 600)}</E>";
            builder.Add(i, Encoding.UTF8.GetBytes(entry));
            expected.Append(entry);
        }
        expected.Append("</Dir>");

        using var store = builder.Build(version: 1);

        // Cancel mid-decompression on first flush.
        using var cts = new CancellationTokenSource();
        var cancelingWriter = new CancelingOnFlushPipeWriter(cts);
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await store.WriteDecompressedAsync(cancelingWriter, cts.Token));

        // Faulted/canceled native decoder MUST have been disposed rather than returned to _idle.
        store.IdleDecoderCount.ShouldBe(0);

        // Subsequent decode must obtain a clean decoder, emit exact expected bytes, and pool the reset decoder.
        var okPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024 * 1024));
        await store.WriteDecompressedAsync(okPipe.Writer);
        await okPipe.Writer.CompleteAsync();
        byte[] actual = await DrainPipeAsync(okPipe.Reader);
        await okPipe.Reader.CompleteAsync();

        store.IdleDecoderCount.ShouldBe(1);
        Encoding.UTF8.GetString(actual).ShouldBe(expected.ToString());
    }

    [Test]
    public void ZstdXmlDirectoryBuilder_OversizedSerializedEntry_FailsAtDirectoryFrameLimitAndDropsOversizedBuffer()
    {
        using var builder = new ZstdXmlDirectoryBuilder<int>("<Dir>"u8, "</Dir>"u8);
        var huge = new DirectoryDocument
        {
            Entries = Enumerable.Range(0, 5000).Select(i => new string('X', 1024) + i).ToList(),
        };

        ArgumentOutOfRangeException ex = Should.Throw<ArgumentOutOfRangeException>(() => builder.Add(1, huge, DirectoryContext.Default));
        ex.Message.ShouldContain("maximum directory frame size");
        builder.HasRetainedXmlBuffer.ShouldBeFalse();

        // Valid entry larger than SlabSize (64 KiB) succeeds and drops the oversized buffer rather than pinning it.
        var mediumLarge = new DirectoryDocument
        {
            Entries = Enumerable.Range(0, 100).Select(i => new string('M', 1024) + i).ToList(),
        };
        builder.Add(1, mediumLarge, DirectoryContext.Default);
        builder.HasRetainedXmlBuffer.ShouldBeFalse();

        // Small valid entry retains reusable pooled buffer.
        builder.Add(2, new DirectoryDocument { Entries = ["small"] }, DirectoryContext.Default);
        builder.HasRetainedXmlBuffer.ShouldBeTrue();

        using var store = builder.Build(1);
        store.Count.ShouldBe(2);
    }

    [Test]
    public async Task ZstandardPipeReader_FaultOnCorruptFrame_PropagatesFailureOnDisposeWhenLeaveOpenFalse()
    {
        var spy = new FaultTrackingPipeReader([0x28, 0xB5, 0x2F, 0xFD, 0xFF, 0xFF, 0xFF, 0xFF]);
        using (var reader = new ZstandardPipeReader(spy, leaveOpen: false))
        {
            await Should.ThrowAsync<InvalidDataException>(async () => await DrainPipeAsync(reader));
            // Do NOT call reader.Complete(ex) manually — rely on Dispose().
        }

        spy.Completed.ShouldBeTrue();
        spy.CompletedException.ShouldBeOfType<InvalidDataException>();
    }

    private static async Task<byte[]> DrainPipeAsync(PipeReader reader)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult next = await reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in next.Buffer)
                ms.Write(seg.Span);
            reader.AdvanceTo(next.Buffer.End);
            if (next.IsCompleted)
                return ms.ToArray();
        }
    }

    private static byte[] DecompressAll(byte[] compressed)
    {
        using var z = new ZstandardStream(new MemoryStream(compressed), new ZstandardDecompressionOptions());
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class CancelingOnFlushPipeWriter(CancellationTokenSource cts) : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buf = new();
        public override void Advance(int bytes) => _buf.Advance(bytes);
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            cts.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new FlushResult(isCanceled: true, isCompleted: false));
        }
        public override Memory<byte> GetMemory(int sizeHint = 0) => _buf.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _buf.GetSpan(sizeHint);
    }

    private sealed class FaultTrackingPipeReader(byte[] data) : PipeReader
    {
        private bool _sent;
        public bool Completed { get; private set; }
        public Exception? CompletedException { get; private set; }

        public override void AdvanceTo(SequencePosition consumed) { }
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) { }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null)
        {
            Completed = true;
            CompletedException = exception;
        }
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            TryRead(out ReadResult result);
            return ValueTask.FromResult(result);
        }
        public override bool TryRead(out ReadResult result)
        {
            if (!_sent)
            {
                _sent = true;
                result = new ReadResult(new ReadOnlySequence<byte>(data), isCanceled: false, isCompleted: true);
                return true;
            }
            result = new ReadResult(ReadOnlySequence<byte>.Empty, isCanceled: false, isCompleted: true);
            return true;
        }
    }
}
