using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class P3PublicWriterRemainingTests
{
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(60);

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
            await sink.Entered.Task.WaitAsync(GateTimeout);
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

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public async Task Public_extended_attribute_namespace_text_and_space_are_awaited_and_bounded(Xml10Edition edition)
    {
        string attribute = new('a', 6000); // Ordinary legal value, above one slice and below the pending-tag cap.
        var calls = new List<string>();
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("id", typeof(string), _ => { calls.Add("id"); return attribute; }, null,
                XmlMemberKind.Attribute, "urn:id"),
            new XmlPropertyInfo("space", typeof(string), _ => { calls.Add("space"); return " preserve "; }, null,
                XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
            new XmlPropertyInfo("text", typeof(string), _ => { calls.Add("text"); return "é & <"; }, null, XmlMemberKind.Text)],
            "urn:root", _ => calls.Add("before"), _ => calls.Add("after"), null, null);
        var options = new XmlSerializerOptions { XmlEdition = edition, WriteIndented = true, NewLine = "\n" };
        using var sink = new Sink(asyncOnly: true);
        Task writing = S.SerializeAsync(sink, new Payload(), options, info);
        try
        {
            await sink.Entered.Task.WaitAsync(GateTimeout);
            Assert.False(writing.IsCompleted);
            Assert.Equal(new[] { "before", "id", "space", "text" }, calls, StringComparer.Ordinal);
            Assert.Equal(1, sink.Active);
            Assert.Empty(sink.Text);
        }
        finally
        {
            sink.Release.TrySetResult();
            await writing;
        }
        Assert.Equal("<root p1:id=\"" + attribute + "\" xml:space=\"preserve\" xmlns:p1=\"urn:id\" xmlns=\"urn:root\">é &amp; &lt;</root>", sink.Text);
        Assert.Equal(new[] { "before", "id", "space", "text", "after" }, calls, StringComparer.Ordinal);
        // The Text operation emits a pending tag in two physical slices, then End emits one.
        Assert.Equal(3, sink.AsyncWrites); Assert.Equal(4096, sink.MaxWrite);
        Assert.Equal(0, sink.SyncWrites); Assert.Equal(0, sink.SyncFlushes);
        Assert.Equal(1, sink.AsyncFlushes); Assert.Equal(0, sink.Active);
        Assert.Equal(0, sink.Disposals); Assert.True(sink.CanWrite);
        Assert.True(options.IsReadOnly); Assert.Equal(edition, options.XmlEdition);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public async Task Public_extended_ordinary_attribute_limit_rejects_before_affected_tag(Xml10Edition edition)
    {
        int attributes = 0, later = 0, before = 0, after = 0;
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("id", typeof(string), _ => { attributes++; return new string('a', 1024 * 1024 + 1); }, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("later", typeof(int), _ => { later++; return 1; }, null)], "",
            _ => before++, _ => after++, null, null);
        var options = new XmlSerializerOptions { XmlEdition = edition };
        using var sink = new Sink(asyncOnly: true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => S.SerializeAsync(sink, new Payload(), options, info));
        Assert.Equal("Attribute staging quota exceeded.", error.Message);
        Assert.Equal((1, 0, 1, 0), (attributes, later, before, after));
        Assert.Empty(sink.Text);
        Assert.Equal(0, sink.AsyncWrites); Assert.Equal(0, sink.AsyncFlushes);
        Assert.Equal(0, sink.SyncWrites); Assert.Equal(0, sink.SyncFlushes);
        Assert.Equal(0, sink.Active); Assert.Equal(0, sink.Disposals); Assert.True(sink.CanWrite);
        Assert.True(options.IsReadOnly); Assert.Equal(edition, options.XmlEdition);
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
                    await Release.Task.WaitAsync(GateTimeout, CancellationToken.None);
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
