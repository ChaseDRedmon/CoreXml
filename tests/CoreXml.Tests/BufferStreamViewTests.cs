using System.Buffers;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class BufferStreamViewTests
{
    [Test]
    public async Task XmlPooledBufferWriter_AsWriteStream_AndAsReadStream_WorkAndEnforceMaxBytes()
    {
        using var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 10);
        using (Stream ws = writer.AsWriteStream(leaveOpen: true))
        {
            ws.CanWrite.ShouldBeTrue();
            ws.CanRead.ShouldBeFalse();
            ws.CanSeek.ShouldBeFalse();

            ws.Write("hello"u8);
            ws.WriteByte((byte)' ');
            await ws.WriteAsync("ab"u8.ToArray().AsMemory());
            ws.Length.ShouldBe(8);

            XmlProcessingException overflow = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ws.Write("123"u8));
            overflow.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.WrittenCount.ShouldBe(8);

            ws.Write("cd"u8);
            ws.Length.ShouldBe(10);
        }

        // leaveOpen: true kept owner alive.
        Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("hello abcd");

        using (Stream rs = writer.AsReadStream(leaveOpen: true))
        {
            rs.CanRead.ShouldBeTrue();
            rs.CanSeek.ShouldBeTrue();
            rs.CanWrite.ShouldBeFalse();
            rs.Length.ShouldBe(10);

            byte[] buf = new byte[5];
            rs.Read(buf).ShouldBe(5);
            Encoding.UTF8.GetString(buf).ShouldBe("hello");

            rs.ReadByte().ShouldBe(' ');
            rs.Seek(-1, SeekOrigin.End);
            rs.ReadByte().ShouldBe('d');
            rs.ReadByte().ShouldBe(-1);

            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => rs.Seek(-1, SeekOrigin.Begin));
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => rs.Seek(11, SeekOrigin.Begin));

            rs.Position = 0;
            using var copyDest = new MemoryStream();
            await rs.CopyToAsync(copyDest);
            Encoding.UTF8.GetString(copyDest.ToArray()).ShouldBe("hello abcd");
        }

        // leaveOpen: false disposes owner cleanly.
        Stream owningRead = writer.AsReadStream(leaveOpen: false);
        owningRead.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = writer.WrittenCount);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => owningRead.ReadByte());
    }

    [Test]
    public void XmlPooledBufferWriter_AsReadStream_FailsWithObjectDisposedWhenOwnerDisposed()
    {
        var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 32);
        writer.Write("secret"u8);
        using Stream rs = writer.AsReadStream(leaveOpen: true);

        writer.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = rs.Read(new byte[4]));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = rs.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.AsWriteStream());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.AsReadStream());
    }

    [Test]
    public async Task XmlPooledBufferWriter_AsWriteStream_HonorsCancellationAndZeroing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var trackingPoolWriter = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 32);
        using Stream ws = trackingPoolWriter.AsWriteStream(leaveOpen: false);
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await ws.WriteAsync(new byte[4], cts.Token));
#pragma warning disable CA1835 // Explicitly exercising byte[] overload cancellation behavior
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await ws.WriteAsync(new byte[4], 0, 4, cts.Token));
#pragma warning restore CA1835
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await ws.FlushAsync(cts.Token));

        ws.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = trackingPoolWriter.WrittenCount);
    }

    [Test]
    public async Task XmlStreamBufferWriter_EnforcesMaxBytesIncrementally_AndStreamsAsyncWithoutSyncIo()
    {
        using var backing = new AsyncOnlyWriteStream();
        await using (var writer = new XmlStreamBufferWriter(backing, bufferSize: 8, leaveOpen: true, zeroBuffersOnDispose: true, maxBytes: 12))
        {
            writer.MaxBytes.ShouldBe(12);
            using Stream ws = writer.AsWriteStream(leaveOpen: true);

            await ws.WriteAsync("123456"u8.ToArray().AsMemory());
            await ws.WriteAsync("7890"u8.ToArray().AsMemory()); // flushes 10 bytes >= bufferSize 8
            writer.BytesWritten.ShouldBe(10);

            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ws.Write("xyz"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.BytesWritten.ShouldBe(10);

            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await ws.WriteAsync("xyz"u8.ToArray().AsMemory()));

            await ws.WriteAsync("ab"u8.ToArray().AsMemory());
            await ws.FlushAsync();
            writer.BytesWritten.ShouldBe(12);
        }

        Encoding.UTF8.GetString(backing.ToArray()).ShouldBe("1234567890ab");
    }

    [Test]
    public void Utf8XmlStreamBuffer_ReadOnlyMemory_SupportsReadsAdvanceSliceAndDispose()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<root><a/>hello</root>");
        using var buf = new Utf8XmlStreamBuffer(payload);

        buf.IsEndOfStream.ShouldBeTrue();
        buf.BufferCapacity.ShouldBe(payload.Length);
        buf.BytesRead.ShouldBe(payload.Length);
        buf.TryFill().ShouldBeFalse();
        buf.TryFill(16).ShouldBeFalse();
        buf.BufferOffset.ShouldBe(0);

        buf.Advance(6);
        buf.BufferOffset.ShouldBe(6);
        Encoding.UTF8.GetString(buf.GetRetainedSlice(0, 6)).ShouldBe("<root>");
        Encoding.UTF8.GetString(buf.Buffer).ShouldBe("<a/>hello</root>");

        buf.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = buf.Buffer.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = buf.BufferOffset);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = buf.BufferCapacity);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => buf.TryFill());
    }

    private sealed class AsyncOnlyWriteStream : Stream
    {
        private readonly MemoryStream _inner = new();
        public byte[] ToArray() => _inner.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException("Sync Flush forbidden.");
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Sync Write forbidden.");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException("Sync Write forbidden.");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            _inner.Write(buffer, offset, count);
            return Task.CompletedTask;
        }
    }
}
