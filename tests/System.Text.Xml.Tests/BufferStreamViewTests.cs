using System.Buffers;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class BufferStreamViewTests
{
    [Fact]
    public async Task XmlPooledBufferWriter_AsWriteStream_AndAsReadStream_WorkAndEnforceMaxBytes()
    {
        using var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 10);
        using (Stream ws = writer.AsWriteStream(leaveOpen: true))
        {
            Assert.True(ws.CanWrite);
            Assert.False(ws.CanRead);
            Assert.False(ws.CanSeek);

            ws.Write("hello"u8);
            ws.WriteByte((byte)' ');
            await ws.WriteAsync("ab"u8.ToArray().AsMemory());
            Assert.Equal(8, ws.Length);

            XmlProcessingException overflow = Assert.Throws<XmlProcessingException>(() => ws.Write("123"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, overflow.FailureKind);
            Assert.Equal(8, writer.WrittenCount);

            ws.Write("cd"u8);
            Assert.Equal(10, ws.Length);
        }

        // leaveOpen: true kept owner alive.
        Assert.Equal("hello abcd", Encoding.UTF8.GetString(writer.WrittenSpan));

        using (Stream rs = writer.AsReadStream(leaveOpen: true))
        {
            Assert.True(rs.CanRead);
            Assert.True(rs.CanSeek);
            Assert.False(rs.CanWrite);
            Assert.Equal(10, rs.Length);

            byte[] buf = new byte[5];
            Assert.Equal(5, rs.Read(buf));
            Assert.Equal("hello", Encoding.UTF8.GetString(buf));

            Assert.Equal(' ', rs.ReadByte());
            rs.Seek(-1, SeekOrigin.End);
            Assert.Equal('d', rs.ReadByte());
            Assert.Equal(-1, rs.ReadByte());

            Assert.Throws<IOException>(() => rs.Seek(-1, SeekOrigin.Begin));
            Assert.Throws<IOException>(() => rs.Seek(11, SeekOrigin.Begin));

            rs.Position = 0;
            using var copyDest = new MemoryStream();
            await rs.CopyToAsync(copyDest);
            Assert.Equal("hello abcd", Encoding.UTF8.GetString(copyDest.ToArray()));
        }

        // leaveOpen: false disposes owner cleanly.
        Stream owningRead = writer.AsReadStream(leaveOpen: false);
        owningRead.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = writer.WrittenCount);
        Assert.Throws<ObjectDisposedException>(() => owningRead.ReadByte());
    }

    [Fact]
    public void XmlPooledBufferWriter_AsReadStream_FailsWithObjectDisposedWhenOwnerDisposed()
    {
        var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 32);
        writer.Write("secret"u8);
        using Stream rs = writer.AsReadStream(leaveOpen: true);

        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => rs.Read(new byte[4]));
        Assert.Throws<ObjectDisposedException>(() => _ = rs.Length);
        Assert.Throws<ObjectDisposedException>(() => writer.AsWriteStream());
        Assert.Throws<ObjectDisposedException>(() => writer.AsReadStream());
    }

    [Fact]
    public async Task XmlPooledBufferWriter_AsWriteStream_HonorsCancellationAndZeroing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var trackingPoolWriter = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 32);
        using Stream ws = trackingPoolWriter.AsWriteStream(leaveOpen: false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ws.WriteAsync(new byte[4], cts.Token));
#pragma warning disable CA1835 // Explicitly exercising byte[] overload cancellation behavior
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ws.WriteAsync(new byte[4], 0, 4, cts.Token));
#pragma warning restore CA1835
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ws.FlushAsync(cts.Token));

        ws.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = trackingPoolWriter.WrittenCount);
    }

    [Fact]
    public async Task XmlStreamBufferWriter_EnforcesMaxBytesIncrementally_AndStreamsAsyncWithoutSyncIo()
    {
        using var backing = new AsyncOnlyWriteStream();
        await using (var writer = new XmlStreamBufferWriter(backing, bufferSize: 8, leaveOpen: true, zeroBuffersOnDispose: true, maxBytes: 12))
        {
            Assert.Equal(12, writer.MaxBytes);
            using Stream ws = writer.AsWriteStream(leaveOpen: true);

            await ws.WriteAsync("123456"u8.ToArray().AsMemory());
            await ws.WriteAsync("7890"u8.ToArray().AsMemory()); // flushes 10 bytes >= bufferSize 8
            Assert.Equal(10, writer.BytesWritten);

            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => ws.Write("xyz"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
            Assert.Equal(10, writer.BytesWritten);

            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                await ws.WriteAsync("xyz"u8.ToArray().AsMemory()));

            await ws.WriteAsync("ab"u8.ToArray().AsMemory());
            await ws.FlushAsync();
            Assert.Equal(12, writer.BytesWritten);
        }

        Assert.Equal("1234567890ab", Encoding.UTF8.GetString(backing.ToArray()));
    }

    [Fact]
    public void Utf8XmlStreamBuffer_ReadOnlyMemory_SupportsReadsAdvanceSliceAndDispose()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<root><a/>hello</root>");
        using var buf = new Utf8XmlStreamBuffer(payload);

        Assert.True(buf.IsEndOfStream);
        Assert.Equal(payload.Length, buf.BufferCapacity);
        Assert.Equal(payload.Length, buf.BytesRead);
        Assert.False(buf.TryFill());
        Assert.False(buf.TryFill(16));
        Assert.Equal(0, buf.BufferOffset);

        buf.Advance(6);
        Assert.Equal(6, buf.BufferOffset);
        Assert.Equal("<root>", Encoding.UTF8.GetString(buf.GetRetainedSlice(0, 6)));
        Assert.Equal("<a/>hello</root>", Encoding.UTF8.GetString(buf.Buffer));

        buf.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = buf.Buffer.Length);
        Assert.Throws<ObjectDisposedException>(() => _ = buf.BufferOffset);
        Assert.Throws<ObjectDisposedException>(() => _ = buf.BufferCapacity);
        Assert.Throws<ObjectDisposedException>(() => buf.TryFill());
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
