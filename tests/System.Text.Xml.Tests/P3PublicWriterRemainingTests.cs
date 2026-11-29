using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P3PublicWriterRemainingTests
{
    [Fact]
    public async Task Public_awaited_ordinary_string_uses_bounded_escaped_staging()
    {
        // A small ordinary string spans several 512-unit text operations and exceeds one stage on wire.
        string value = string.Concat(Enumerable.Repeat("a&<\r😀", 300));
        string escaped = string.Concat(Enumerable.Repeat("a&amp;&lt;&#xD;😀", 300));
        int getters = 0;
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("value", typeof(string), _ => { getters++; return value; }, null)]);
        var options = new XmlSerializerOptions();
        using var sink = new Sink(asyncOnly: true);
        Task writing = S.SerializeAsync(sink, new Payload(), options, info);
        try
        {
            await sink.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(writing.IsCompleted);
            Assert.Equal(1, sink.Active);
            Assert.Empty(sink.Text);
        }
        finally
        {
            sink.Release.TrySetResult();
            await writing;
        }
        Assert.True(options.IsReadOnly); Assert.Empty(options.Converters);
        Assert.Equal(1, getters);
        Assert.Equal("<root><value>" + escaped + "</value></root>", sink.Text);
        Assert.True(Encoding.UTF8.GetByteCount(sink.Text) > 4096);
        Assert.True(sink.AsyncWrites > 1); Assert.InRange(sink.MaxWrite, 1, 4096);
        Assert.Equal(0, sink.SyncWrites); Assert.Equal(0, sink.SyncFlushes);
        Assert.Equal(1, sink.AsyncFlushes); Assert.Equal(0, sink.Active);
        Assert.Equal(0, sink.Disposals); Assert.True(sink.CanWrite);
    }

    [Fact]
    public void Public_candidate_character_validation_error_stops_sink_effects_and_leaves_it_borrowed()
    {
        // Separate from WriterPrimaryFailureTests' unchanged exact native character-error oracle.
        using var sink = new Sink();
        int writesBefore = -1, flushesBefore = -1, badGets = 0;
        string? prefix = null;
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("first", typeof(string), _ => "ok", null),
            new XmlPropertyInfo("bad", typeof(string), _ =>
            {
                badGets++;
                writesBefore = sink.SyncWrites; flushesBefore = sink.SyncFlushes; prefix = sink.Text;
                return "\ud800";
            }, null)]);
        var options = new XmlSerializerOptions();
        Assert.Throws<ArgumentException>(() => S.Serialize(sink, new Payload(), options, info));
        Assert.True(options.IsReadOnly); Assert.Empty(options.Converters);
        Assert.Equal(1, badGets); Assert.True(writesBefore > 0);
        // The public route has already attempted its owned-writer cleanup when it returns.
        Assert.Equal(writesBefore, sink.SyncWrites); Assert.Equal(flushesBefore, sink.SyncFlushes);
        Assert.Equal(prefix, sink.Text);
        Assert.Equal("<root><first>ok</first>", sink.Text);
        Assert.Equal(0, sink.AsyncWrites); Assert.Equal(0, sink.AsyncFlushes);
        Assert.Equal(0, sink.Disposals); Assert.True(sink.CanWrite);
    }

    private sealed class Payload;

    private sealed class Sink(bool asyncOnly = false) : Stream
    {
        private readonly MemoryStream output = new();
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int SyncWrites, AsyncWrites, SyncFlushes, AsyncFlushes, MaxWrite, Active, Disposals;
        internal string Text => Encoding.UTF8.GetString(output.ToArray());
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => Disposals == 0;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            SyncWrites++;
            if (asyncOnly) throw new InvalidOperationException("Synchronous write is excluded.");
            output.Write(buffer);
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Active++; AsyncWrites++; MaxWrite = Math.Max(MaxWrite, buffer.Length);
            try
            {
                if (AsyncWrites == 1)
                {
                    Entered.TrySetResult();
                    await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                }
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer.Span);
            }
            finally { Active--; }
        }
        public override void Flush()
        {
            SyncFlushes++;
            if (asyncOnly) throw new InvalidOperationException("Synchronous flush is excluded.");
        }
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); AsyncFlushes++; return Task.CompletedTask;
        }
        protected override void Dispose(bool disposing) { Disposals++; base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
