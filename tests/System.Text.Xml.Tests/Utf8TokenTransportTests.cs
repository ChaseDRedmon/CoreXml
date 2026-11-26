using System;
using System.IO;
using System.Text.Xml;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenTransportTests
{
    [Fact]
    public async Task Reader_async_only_nonseekable_owned_batches_and_idempotent_eof()
    {
        using var stream = new AsyncOnlyStream();
        var reader = new Utf8XmlStreamReader(stream, 16);
        stream.ReadResult = "<r/>"u8.ToArray();
        var batch = await reader.ReadAsync();
        Assert.Equal(new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.StartElement,"r",""), new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.EndElement,"r","") }, batch);
        stream.ReadResult = Array.Empty<byte>();
        Assert.Null(await reader.ReadAsync());
        Assert.Null(await reader.ReadAsync());
        Assert.Equal(2,stream.ReadCalls);
        reader.Dispose(); reader.Dispose();
        Assert.False(stream.Disposed);
        Assert.Equal("r",batch![0].Name);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync().AsTask());
    }

    [Fact]
    public async Task Returned_batch_remains_owned_after_nonempty_buffer_overwrite()
    {
        using var stream = new AsyncOnlyStream { ReadResult = "<r>"u8.ToArray() };
        using var reader = new Utf8XmlStreamReader(stream,16);
        var batch = await reader.ReadAsync();
        var expected = new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.StartElement,"r","") };
        Assert.Equal(expected, batch);
        stream.ReadResult = "text</r>"u8.ToArray();
        Assert.Equal(new[] { new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.Text,"","text"), new Utf8XmlReader.Token(Utf8XmlReader.TokenKind.EndElement,"r","") }, await reader.ReadAsync());
        Assert.Equal(expected, batch);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(17)]
    public async Task Invalid_read_counts_fault_adapter(int count)
    {
        using var stream = new AsyncOnlyStream { Count = count };
        using var reader = new Utf8XmlStreamReader(stream,16);
        await Assert.ThrowsAsync<IOException>(() => reader.ReadAsync().AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask());
        Assert.Equal(1,stream.ReadCalls);
    }

    [Fact]
    public async Task Precancel_touches_neither_transport_and_is_terminal()
    {
        using var stream = new AsyncOnlyStream();
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        using var reader = new Utf8XmlStreamReader(stream);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(canceled.Token).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask());
        var writer = Writer(stream);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.StartElementAsync("r",canceled.Token).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask());
        Assert.Equal(0,stream.ReadCalls); Assert.Equal(0,stream.WriteCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Read_cancellation_waits_for_settlement_and_late_fault_wins(bool fault)
    {
        using var stream = new AsyncOnlyStream { GateRead = true, ReadResult = "<r/>"u8.ToArray() };
        using var reader = new Utf8XmlStreamReader(stream,16);
        using var cancel = new CancellationTokenSource();
        Task pending = reader.ReadAsync(cancel.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => reader.Dispose());
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            var error = new IOException("late read");
            if (fault) stream.Release.SetException(error); else stream.Release.SetResult(true);
            if (fault) Assert.Same(error,await Assert.ThrowsAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10))));
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(0,stream.Active);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(stream.Disposed);
        }
        finally
        {
            stream.Release.TrySetResult(true);
            // Observe settlement even when an earlier assertion fails; preserve that failure.
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Write_retains_stage_until_settlement_and_rejects_overlap(bool fault)
    {
        using var stream = new AsyncOnlyStream { GateWrite = true };
        var writer = Writer(stream);
        using var cancel = new CancellationTokenSource();
        Task pending = writer.StartElementAsync("r",cancel.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal("<r"u8.ToArray(),stream.Pending.ToArray());
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.TextAsync("overwrite").AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.FlushAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("<r"u8.ToArray(),stream.Pending.ToArray());
            var error = new IOException("late write");
            if (fault) stream.Release.SetException(error); else stream.Release.SetResult(true);
            if (fault) Assert.Same(error,await Assert.ThrowsAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10))));
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(0,stream.Active);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(stream.Disposed);
        }
        finally
        {
            stream.Release.TrySetResult(true);
            // Observe settlement even when an earlier assertion fails; preserve that failure.
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { }
        }
    }

    [Fact]
    public async Task Writer_literal_bytes_explicit_flush_and_failed_operation_budget()
    {
        using var stream = new AsyncOnlyStream();
        var writer = Writer(stream,8);
        await writer.StartElementAsync("r"); await writer.TextAsync("&"); await writer.EndElementAsync(); await writer.CompleteAsync();
        Assert.Equal("<r>&amp;</r>"u8.ToArray(),stream.Output.ToArray());
        Assert.Equal(0,stream.FlushCalls);
        await writer.FlushAsync(); Assert.Equal(1,stream.FlushCalls); Assert.False(stream.Disposed);
        using var small = new AsyncOnlyStream();
        writer = Writer(small,4);
        await writer.StartElementAsync("r");
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.TextAsync("&").AsTask());
        Assert.Equal("<r"u8.ToArray(),small.Output.ToArray());
        Assert.Equal(1,small.WriteCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
    }

    [Fact]
    public async Task Namespace_pending_tag_is_bounded_before_any_transport_write()
    {
        using var stream = new AsyncOnlyStream();
        var writer = new Utf8XmlStreamWriter(stream,8,64,8,4096,8,namespaceMode:true);
        await writer.StartElementAsync("r");
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.AttributeAsync("a","&").AsTask());
        Assert.Equal(0,stream.WriteCalls); Assert.Empty(stream.Output.ToArray());
    }

    private static Utf8XmlStreamWriter Writer(Stream stream,int budget = 32) => new(stream,8,64,8,4096,budget);

    // Gates ignore cancellation deliberately. No synchronous I/O or capability/position
    // workaround can accidentally satisfy these tests.
    private sealed class AsyncOnlyStream : Stream
    {
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly MemoryStream Output = new();
        public byte[] ReadResult = Array.Empty<byte>();
        public int? Count;
        public bool GateRead, GateWrite, Disposed;
        public int ReadCalls, WriteCalls, FlushCalls, Active;
        public ReadOnlyMemory<byte> Pending { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count) => throw new InvalidOperationException("Synchronous read");
        public override void Write(byte[] buffer,int offset,int count) => throw new InvalidOperationException("Synchronous write");
        public override void Flush() => throw new InvalidOperationException("Synchronous flush");
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken = default)
        {
            ReadCalls++; Active++;
            try { Entered.TrySetResult(true); if (GateRead) await Release.Task; ReadResult.AsMemory().CopyTo(buffer); return Count ?? ReadResult.Length; }
            finally { Active--; }
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancellationToken = default)
        {
            WriteCalls++; Active++; Pending = buffer;
            try { Entered.TrySetResult(true); if (GateWrite) await Release.Task; Output.Write(buffer.Span); }
            finally { Active--; }
        }
        public override Task FlushAsync(CancellationToken cancellationToken) { FlushCalls++; return Task.CompletedTask; }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
