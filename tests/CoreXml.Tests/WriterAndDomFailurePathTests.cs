using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class WriterAndDomFailurePathTests
{
    [Test]
    public async Task XmlStreamBufferWriter_Abort_DiscardsBufferedBytes_ZeroesPool_AndBlocksFurtherWrites()
    {
        var pool = new RecordingPool();
        using var dest = new MemoryStream();
        using (var writer = new XmlStreamBufferWriter(dest, pool, bufferSize: 64, leaveOpen: true, zeroBuffersOnDispose: true))
        {
            writer.IsAborted.ShouldBeFalse();
            Span<byte> first = writer.GetSpan(16);
            "SECRET-BUFFERED"u8.CopyTo(first);
            writer.Advance(15);

            // Also write uncommitted scratch bytes beyond Written/Buffered.
            Span<byte> uncommitted = writer.GetSpan(16);
            "UNCOMMITTED-PHI!"u8.CopyTo(uncommitted);

            writer.Abort();
            writer.IsAborted.ShouldBeTrue();
            writer.BufferedBytes.ShouldBe(0);

            Should.Throw<InvalidOperationException>(() => writer.Advance(1));
            Should.Throw<InvalidOperationException>(() => writer.GetSpan(1));
            Should.Throw<InvalidOperationException>(() => writer.Flush());
            await Should.ThrowAsync<InvalidOperationException>(async () => await writer.FlushAsync());
            Should.Throw<InvalidOperationException>(() => writer.AsWriteStream());

            // Idempotent
            writer.Abort();
        }

        dest.Length.ShouldBe(0);
        pool.ReturnedBuffers.ShouldHaveSingleItem();
        pool.ReturnedBuffers[0].ShouldAllBe(b => b == 0);

        // Async dispose path after Abort
        var asyncPool = new RecordingPool();
        using var asyncDest = new MemoryStream();
        var asyncWriter = new XmlStreamBufferWriter(asyncDest, asyncPool, bufferSize: 64, leaveOpen: true, zeroBuffersOnDispose: true);
        Span<byte> s = asyncWriter.GetSpan(12);
        "ASYNC-SECRET"u8.CopyTo(s);
        asyncWriter.Advance(12);
        asyncWriter.Abort();
        await asyncWriter.DisposeAsync();
        asyncDest.Length.ShouldBe(0);
        asyncPool.ReturnedBuffers.ShouldHaveSingleItem();
        asyncPool.ReturnedBuffers[0].ShouldAllBe(b => b == 0);
    }

    [Test]
    public void XmlPooledBufferWriter_GetSpanAndGetMemory_UncommittedScratchBytesZeroedOnReset()
    {
        var pool = new RecordingPool();
        using var writer = new XmlPooledBufferWriter(pool, initialCapacity: 64, zeroBuffersOnDispose: true);

        Span<byte> span = writer.GetSpan(16);
        "PHI-SCRATCH-SPAN"u8.CopyTo(span);
        byte[] backing = pool.LastRented!;
        backing.AsSpan(0, 16).IndexOf("PHI"u8).ShouldBe(0);

        writer.Reset();
        backing.AsSpan(0, 16).ToArray().ShouldAllBe(b => b == 0);

        Memory<byte> mem = writer.GetMemory(16);
        "PHI-SCRATCH-MEM!"u8.CopyTo(mem.Span);
        backing.AsSpan(0, 16).IndexOf("PHI"u8).ShouldBe(0);

        writer.Reset();
        backing.AsSpan(0, 16).ToArray().ShouldAllBe(b => b == 0);
    }

    [Test]
    public void Utf8XmlWriter_BufferedOutput_FaultZeroesActiveChunk_AndWriteNamespaceDeclarationsLatchesFault()
    {
        var sink = new CapturingBufferWriter();
        using (var writer = new Utf8XmlWriter(sink, new XmlWriterOptions { NamespaceMode = true, BufferedOutput = true }))
        {
            writer.StartElement("root");
            writer.Attribute("secret", "PHI-ACTIVE-CHUNK");
            writer.Text("ok");
            // Uncommitted bytes reside in sink.Backing right now (buffered mode has not called Advance).
            sink.Advanced.ShouldBe(0);
            sink.Backing.AsSpan().IndexOf("PHI-ACTIVE-CHUNK"u8).ShouldBeGreaterThanOrEqualTo(0);

            // Force fault via invalid character in WriteNamespaceDeclarations.
            var ns = new XmlSerializerNamespaces();
            ns.Add("p", "urn:ok");
            Should.Throw<Exception>(() => writer.Text("\u0001"));

            // Active chunk MUST be zeroed immediately upon fault (before Reset/Dispose)!
            sink.Backing.AsSpan().IndexOf("PHI-ACTIVE-CHUNK"u8).ShouldBe(-1);
        }

        // WriteNamespaceDeclarations throwing mid-loop latches _faulted = true.
        var sink2 = new CapturingBufferWriter();
        using (var writer2 = new Utf8XmlWriter(sink2, new XmlWriterOptions { NamespaceMode = true, MaxNamespaceDeclarations = 1, BufferedOutput = true }))
        {
            writer2.StartElement("root");
            var ns = new XmlSerializerNamespaces();
            ns.Add("a", "urn:a");
            ns.Add("b", "urn:b");
            Should.Throw<XmlProcessingException>(() => writer2.WriteNamespaceDeclarations(ns));
            // Subsequent write must fail because writer is latched faulted.
            Should.Throw<InvalidOperationException>(() => writer2.EndElement());
        }
    }

    [Test]
    public async Task Utf8XmlStreamWriter_AddInheritedNamespaceAfterComplete_DoesNotPoisonWriter()
    {
        using var dest = new MemoryStream();
        await using var writer = new Utf8XmlStreamWriter(dest, new XmlWriterOptions { NamespaceMode = true });
        await writer.StartElementAsync("root");
        await writer.EndElementAsync();
        await writer.CompleteAsync();

        InvalidOperationException ex = Should.Throw<InvalidOperationException>(() => writer.AddInheritedNamespace("p", "urn:p"));
        ex.Message.ShouldContain("completed");

        // Reset should still work cleanly because writer was not faulted/disposed.
        writer.Reset();
        await writer.StartElementAsync("next");
        await writer.EndElementAsync();
        await writer.CompleteAsync();
    }

    [Test]
    public async Task XmlTranscodingWriteStream_RespectsConstructorToken_AndLatchesFault()
    {
        // 1. Constructor CancellationToken is forwarded to destination.WriteAsync even when caller passes default token.
        using var cts = new CancellationTokenSource();
        using var capturing = new TokenCapturingStream();
        using (var tokenStream = new XmlTranscodingWriteStream(capturing, Encoding.UTF8, synchronous: false, cancellationToken: cts.Token))
        {
            await tokenStream.WriteAsync("<a/>"u8.ToArray());
            capturing.ObservedToken.ShouldBe(cts.Token);
            capturing.ObservedToken.CanBeCanceled.ShouldBeTrue();
        }

        // 2. Destination write failure latches _faulted = true so subsequent calls throw InvalidOperationException.
        using var throwing = new ThrowingWriteStream();
        using var faultStream = new XmlTranscodingWriteStream(throwing, Encoding.UTF8, synchronous: false);
        await Should.ThrowAsync<IOException>(async () => await faultStream.WriteAsync("<a/>"u8.ToArray()));
        Should.Throw<InvalidOperationException>(() => faultStream.Write("<b/>"u8));
    }

    [Test]
    public async Task XmlDocument_ParseAsyncPipeReader_LimitExceeded_DoesNotDiscardUnreadBytes()
    {
        byte[] payload = "<root>0123456789ABCDEF</root>"u8.ToArray();
        var pipe = new Pipe();
        payload.CopyTo(pipe.Writer.GetSpan(payload.Length));
        pipe.Writer.Advance(payload.Length);
        await pipe.Writer.CompleteAsync();

        await Should.ThrowAsync<XmlProcessingException>(async () =>
            await XmlDocument.ParseAsync(pipe.Reader, maxDocumentBytes: 8));

        // Caller bytes MUST still be readable because unwind called AdvanceTo(buffer.Start).
        ReadResult after = await pipe.Reader.ReadAsync();
        after.Buffer.ToArray().ShouldBe(payload);
        pipe.Reader.AdvanceTo(after.Buffer.End);
        await pipe.Reader.CompleteAsync();
    }

    [Test]
    public void FastUtf8Buffer_ZeroesStackSpan_AndAbortAndDisposeZeroesDestinationSpan()
    {
        // Stack-backed with zeroInitialBufferOnDispose: true
        byte[] stackLike = new byte[16];
        var sb = new FastUtf8Buffer(stackLike, zeroInitialBufferOnDispose: true);
        sb.Write("SECRET-DATA"u8);
        stackLike.AsSpan(0, 11).SequenceEqual("SECRET-DATA"u8).ShouldBeTrue();
        sb.Dispose();
        stackLike.ShouldAllBe(b => b == 0);

        // Destination-wrapping: Dispose preserves bytes, AbortAndDispose zeroes uncommitted bytes.
        byte[] dstPreserve = new byte[32];
        var sbPreserve = new FastUtf8Buffer(dstPreserve);
        sbPreserve.Write("KEEP-ME"u8);
        sbPreserve.Dispose();
        dstPreserve.AsSpan(0, 7).SequenceEqual("KEEP-ME"u8).ShouldBeTrue();

        byte[] dstAbort = new byte[32];
        var sbAbort = new FastUtf8Buffer(dstAbort);
        sbAbort.Write("ABORT-PHI"u8);
        sbAbort.AbortAndDispose();
        dstAbort.ShouldAllBe(b => b == 0);

        // Grow ALWAYS zeroes abandoned initial buffer even when zeroInitialBufferOnDispose is false.
        byte[] dstGrow = new byte[8];
        var sbGrow = new FastUtf8Buffer(dstGrow);
        sbGrow.Write("1234"u8);
        sbGrow.Write("567890ABCD"u8);
        dstGrow.ShouldAllBe(b => b == 0);
        sbGrow.Dispose();
    }

    private sealed class RecordingPool : ArrayPool<byte>
    {
        public List<byte[]> ReturnedBuffers { get; } = [];
        public byte[]? LastRented { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            byte[] arr = new byte[Math.Max(64, minimumLength)];
            LastRented = arr;
            return arr;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            if (clearArray) Array.Clear(array);
            ReturnedBuffers.Add(array);
        }
    }

    private sealed class CapturingBufferWriter : IBufferWriter<byte>
    {
        public byte[] Backing { get; } = new byte[1024];
        public int Advanced { get; private set; }

        public void Advance(int count) => Advanced += count;
        public Memory<byte> GetMemory(int sizeHint = 0) => Backing.AsMemory(Advanced);
        public Span<byte> GetSpan(int sizeHint = 0) => Backing.AsSpan(Advanced);
    }

    private sealed class TokenCapturingStream : Stream
    {
        public CancellationToken ObservedToken { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObservedToken = cancellationToken;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingWriteStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("simulated write failure");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException(new IOException("simulated async write failure"));
    }
}
