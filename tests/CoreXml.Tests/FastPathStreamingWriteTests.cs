using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public class StreamingModel
{
    [XmlAttribute("id")] public string? Id { get; set; }
    public int Count { get; set; }
    public decimal Total { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? Note { get; set; }
    public List<StreamingChild> Children { get; set; } = new();
}

public sealed class StreamingDerivedModel : StreamingModel
{
    public string Extra { get; set; } = "extra";
}

public class StreamingChild
{
    public int Sku { get; set; }
    public double Price { get; set; }
    public string Code { get; set; } = "";
}

[XmlSerializable(typeof(StreamingModel))]
[XmlSerializable(typeof(StreamingChild))]
public partial class StreamingModelContext : XmlSerializerContext;

[Collection(SequentialAllocationCollection.Name)]
public sealed class FastPathStreamingWriteTests
{
    private static StreamingModel MakeModel(int childCount)
    {
        var model = new StreamingModel
        {
            Id = "a&b\"<>\n\t",
            Count = 42,
            Total = 123.45m,
            CreatedAt = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc),
            Note = "Ω😀 & <xml>\r\n"
        };
        for (int i = 1; i <= childCount; i++)
            model.Children.Add(new StreamingChild { Sku = i, Price = i + 0.5, Code = $"item-{i:D4}&Ω" });
        return model;
    }

    [Theory]
    [InlineData(0, false, XmlIgnoreCondition.Never)]
    [InlineData(2, false, XmlIgnoreCondition.Never)]
    [InlineData(40, false, XmlIgnoreCondition.Never)] // > 512 bytes (forces FastUtf8Buffer.Grow + ArrayPool)
    [InlineData(40, true, XmlIgnoreCondition.Never)]
    [InlineData(2, false, XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(2, true, XmlIgnoreCondition.WhenWritingDefault)]
    public void BufferWriter_Stream_and_String_overloads_match_byte_and_reflection_oracles(
        int childCount, bool indented, XmlIgnoreCondition ignoreCondition)
    {
        var model = MakeModel(childCount);
        if (ignoreCondition != XmlIgnoreCondition.Never)
        {
            model.Note = null;
            model.Count = 0;
        }
        var opts = new XmlSerializerOptions { WriteIndented = indented, DefaultIgnoreCondition = ignoreCondition, NewLine = "\n" };
        var ctx = new StreamingModelContext(opts);
        var reflectionOpts = new XmlSerializerOptions { WriteIndented = indented, DefaultIgnoreCondition = ignoreCondition, NewLine = "\n" };

        byte[] expectedBytes = S.SerializeToUtf8Bytes(model, reflectionOpts);
        string expectedString = S.Serialize(model, reflectionOpts);

        // 1. IBufferWriter<byte> (standard ArrayBufferWriter)
        var abw = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(StreamingModel), model, abw));
        Assert.Equal(expectedBytes, abw.WrittenSpan.ToArray());

        // 2. IBufferWriter<byte> (tiny 7-byte chunks to verify multi-chunk CopyTo loop)
        var chunked = new ChunkedBufferWriter(maxChunk: 7);
        Assert.True(ctx.TrySerialize(typeof(StreamingModel), model, chunked));
        Assert.Equal(expectedBytes, chunked.ToArray());
        Assert.True(chunked.GetSpanCalls > 1);

        // 3. Stream (direct TrySerialize)
        using var directStream = new TrackingStream();
        Assert.True(ctx.TrySerialize(typeof(StreamingModel), model, directStream));
        Assert.Equal(expectedBytes, directStream.ToArray());
        Assert.Equal(1, directStream.Writes);
        Assert.False(directStream.Closed);

        // 4. XmlSerializer.Serialize(Stream, ...) generic and runtime-type overloads (must flush and leave open)
        using var genericStream = new TrackingStream();
        S.Serialize(genericStream, model, ctx);
        Assert.Equal(expectedBytes, genericStream.ToArray());
        Assert.Equal(1, genericStream.Writes);
        Assert.Equal(1, genericStream.Flushes);
        Assert.False(genericStream.Closed);

        using var runtimeStream = new TrackingStream();
        S.Serialize(runtimeStream, (object?)model, typeof(StreamingModel), ctx);
        Assert.Equal(expectedBytes, runtimeStream.ToArray());
        Assert.Equal(1, runtimeStream.Writes);
        Assert.Equal(1, runtimeStream.Flushes);
        Assert.False(runtimeStream.Closed);

        // 5. TrySerializeToString + XmlSerializer.Serialize(..., context)
        Assert.True(ctx.TrySerializeToString(typeof(StreamingModel), model, out string? directXml));
        Assert.Equal(expectedString, directXml);
        Assert.Equal(expectedString, S.Serialize(model, ctx));
        Assert.Equal(expectedString, S.Serialize((object?)model, typeof(StreamingModel), ctx));
    }

    [Fact]
    public void Streaming_overloads_allocate_zero_managed_bytes_for_small_and_pooled_large_payloads()
    {
        var ctx = StreamingModelContext.Default;
        var small = MakeModel(1);
        var large = MakeModel(64); // > 4 KB
        using var stream = new MemoryStream(16384);
        var writer = new ArrayBufferWriter<byte>(16384);

        // Warm up JIT and ArrayPool<byte>.Shared
        for (int i = 0; i < 4; i++)
        {
            stream.Position = 0; stream.SetLength(0);
            S.Serialize(stream, small, ctx);
            stream.Position = 0; stream.SetLength(0);
            S.Serialize(stream, large, ctx);
            writer.ResetWrittenCount();
            Assert.True(ctx.TrySerialize(typeof(StreamingModel), small, writer));
            writer.ResetWrittenCount();
            Assert.True(ctx.TrySerialize(typeof(StreamingModel), large, writer));
        }

        static long MeasureMin<TState>(TState state, Action<TState> action)
        {
            long min = long.MaxValue;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                action(state);
                long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                if (delta < min) min = delta;
                if (min == 0) break;
            }
            return min;
        }

        Assert.Equal(0, MeasureMin((stream, small, ctx), static s => { s.stream.Position = 0; s.stream.SetLength(0); S.Serialize(s.stream, s.small, s.ctx); }));
        Assert.Equal(0, MeasureMin((stream, large, ctx), static s => { s.stream.Position = 0; s.stream.SetLength(0); S.Serialize(s.stream, s.large, s.ctx); }));
        Assert.Equal(0, MeasureMin((writer, large, ctx), static s => { s.writer.ResetWrittenCount(); Assert.True(s.ctx.TrySerialize(typeof(StreamingModel), s.large, s.writer)); }));
    }

    [Fact]
    public void Null_and_empty_span_guards_and_declines_leave_destinations_untouched()
    {
        var ctx = StreamingModelContext.Default;
        var model = MakeModel(1);

        Assert.Equal("destination", Assert.Throws<ArgumentNullException>(() => ctx.TrySerialize(typeof(StreamingModel), model, (IBufferWriter<byte>)null!)).ParamName);
        Assert.Equal("destination", Assert.Throws<ArgumentNullException>(() => ctx.TrySerialize(typeof(StreamingModel), model, (Stream)null!)).ParamName);

        Assert.Throws<InvalidOperationException>(() => ctx.TrySerialize(typeof(StreamingModel), model, new EmptySpanBufferWriter()));

        // Declined cases: null value, derived type, unregistered type, custom MaxDepth
        var bw = new ArrayBufferWriter<byte>();
        using var stream = new TrackingStream();
        Assert.False(ctx.TrySerialize(typeof(StreamingModel), null, bw));
        Assert.False(ctx.TrySerialize(typeof(StreamingModel), new StreamingDerivedModel(), bw));
        Assert.False(ctx.TrySerialize(typeof(string), "x", bw));
        Assert.False(ctx.TrySerialize(typeof(StreamingModel), null, stream));
        Assert.False(ctx.TrySerialize(typeof(StreamingModel), new StreamingDerivedModel(), stream));
        Assert.False(ctx.TrySerialize(typeof(string), "x", stream));
        Assert.False(ctx.TrySerializeToString(typeof(StreamingModel), null, out var xmlNull));
        Assert.Null(xmlNull);
        Assert.False(ctx.TrySerializeToString(typeof(StreamingModel), new StreamingDerivedModel(), out var xmlDerived));
        Assert.Null(xmlDerived);
        Assert.Equal(0, bw.WrittenCount);
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);

        // Declined options fall back transparently on public Serialize overloads
        var nonDefaultDepth = new StreamingModelContext(new XmlSerializerOptions { MaxDepth = 16 });
        Assert.False(nonDefaultDepth.TrySerialize(typeof(StreamingModel), model, bw));
        Assert.False(nonDefaultDepth.TrySerialize(typeof(StreamingModel), model, stream));
        Assert.False(nonDefaultDepth.TrySerializeToString(typeof(StreamingModel), model, out _));
        Assert.Equal(S.Serialize(model), S.Serialize(model, nonDefaultDepth));
        S.Serialize(stream, model, nonDefaultDepth);
        Assert.Equal(S.SerializeToUtf8Bytes(model), stream.ToArray());
    }

    [Fact]
    public void Stream_failures_and_invalid_xml_chars_keep_stream_open()
    {
        var ctx = StreamingModelContext.Default;
        var model = MakeModel(1);

        using (var readOnly = new MemoryStream(new byte[1024], writable: false))
        {
            Assert.Throws<NotSupportedException>(() => S.Serialize(readOnly, model, ctx));
            Assert.True(readOnly.CanRead);
        }

        using (var failWrite = new TrackingStream { FailWrite = true })
        {
            Assert.Equal("write fault", Assert.Throws<IOException>(() => S.Serialize(failWrite, model, ctx)).Message);
            Assert.Equal(1, failWrite.Writes);
            Assert.Equal(0, failWrite.Flushes);
            Assert.False(failWrite.Closed);
        }

        using (var failFlush = new TrackingStream { FailFlush = true })
        {
            Assert.Equal("flush fault", Assert.Throws<IOException>(() => S.Serialize(failFlush, model, ctx)).Message);
            Assert.Equal(1, failFlush.Writes);
            Assert.Equal(1, failFlush.Flushes);
            Assert.False(failFlush.Closed);
        }

        using (var badCharStream = new TrackingStream())
        {
            var bad = new StreamingModel { Note = "\ud800" };
            Assert.Throws<ArgumentException>(() => S.Serialize(badCharStream, bad, ctx));
            Assert.Equal(0, badCharStream.Writes);
            Assert.False(badCharStream.Closed);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Test-only in-memory MemoryStream buffer.")]
    private sealed class ChunkedBufferWriter(int maxChunk) : IBufferWriter<byte>
    {
        private readonly MemoryStream _ms = new();
        private readonly byte[] _chunk = new byte[maxChunk];
        public int GetSpanCalls { get; private set; }
        public void Advance(int count) => _ms.Write(_chunk, 0, count);
        public Memory<byte> GetMemory(int sizeHint = 0) { GetSpanCalls++; return _chunk; }
        public Span<byte> GetSpan(int sizeHint = 0) { GetSpanCalls++; return _chunk; }
        public byte[] ToArray() => _ms.ToArray();
    }

    private sealed class EmptySpanBufferWriter : IBufferWriter<byte>
    {
        public void Advance(int count) { }
        public Memory<byte> GetMemory(int sizeHint = 0) => Memory<byte>.Empty;
        public Span<byte> GetSpan(int sizeHint = 0) => Span<byte>.Empty;
    }

    private sealed class TrackingStream : Stream
    {
        private readonly MemoryStream _ms = new();
        public int Writes, Flushes;
        public bool Closed, FailWrite, FailFlush;
        public byte[] ToArray() => _ms.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !Closed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { Flushes++; if (FailFlush) throw new IOException("flush fault"); _ms.Flush(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { Writes++; if (FailWrite) throw new IOException("write fault"); _ms.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; if (FailWrite) throw new IOException("write fault"); _ms.Write(buffer); }
        protected override void Dispose(bool disposing) { Closed = true; if (disposing) _ms.Dispose(); base.Dispose(disposing); }
    }
}
