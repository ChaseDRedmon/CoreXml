using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

[NonParallelizable]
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
    [TestCase(0,false,XmlIgnoreCondition.Never)]
    [TestCase(2,false,XmlIgnoreCondition.Never)]
    [TestCase(40,false,XmlIgnoreCondition.Never)] // > 512 bytes (forces FastUtf8Buffer.Grow + ArrayPool)
    [TestCase(40,true,XmlIgnoreCondition.Never)]
    [TestCase(2,false,XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(2,true,XmlIgnoreCondition.WhenWritingDefault)]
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
        ctx.TrySerialize(typeof(StreamingModel), model, abw).ShouldBeTrue();
        abw.WrittenSpan.ToArray().ShouldBe(expectedBytes);

        // 2. IBufferWriter<byte> (tiny 7-byte chunks to verify multi-chunk CopyTo loop)
        var chunked = new ChunkedBufferWriter(maxChunk: 7);
        ctx.TrySerialize(typeof(StreamingModel), model, chunked).ShouldBeTrue();
        chunked.ToArray().ShouldBe(expectedBytes);
        (chunked.GetSpanCalls > 1).ShouldBeTrue();

        // 3. Stream (direct TrySerialize)
        using var directStream = new TrackingStream();
        ctx.TrySerialize(typeof(StreamingModel), model, directStream).ShouldBeTrue();
        directStream.ToArray().ShouldBe(expectedBytes);
        directStream.Writes.ShouldBe(1);
        directStream.Closed.ShouldBeFalse();

        // 4. XmlSerializer.Serialize(Stream, ...) generic and runtime-type overloads (must flush and leave open)
        using var genericStream = new TrackingStream();
        S.Serialize(genericStream, model, ctx);
        genericStream.ToArray().ShouldBe(expectedBytes);
        genericStream.Writes.ShouldBe(1);
        genericStream.Flushes.ShouldBe(1);
        genericStream.Closed.ShouldBeFalse();

        using var runtimeStream = new TrackingStream();
        S.Serialize(runtimeStream, (object?)model, typeof(StreamingModel), ctx);
        runtimeStream.ToArray().ShouldBe(expectedBytes);
        runtimeStream.Writes.ShouldBe(1);
        runtimeStream.Flushes.ShouldBe(1);
        runtimeStream.Closed.ShouldBeFalse();

        // 5. TrySerializeToString + XmlSerializer.Serialize(..., context)
        ctx.TrySerializeToString(typeof(StreamingModel), model, out string? directXml).ShouldBeTrue();
        directXml.ShouldBe(expectedString);
        S.Serialize(model, ctx).ShouldBe(expectedString);
        S.Serialize((object?)model, typeof(StreamingModel), ctx).ShouldBe(expectedString);
    }

    [Test]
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
            (ctx.TrySerialize(typeof(StreamingModel), small, writer)).ShouldBeTrue();
            writer.ResetWrittenCount();
            (ctx.TrySerialize(typeof(StreamingModel), large, writer)).ShouldBeTrue();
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

        MeasureMin((stream, small, ctx), static s => { s.stream.Position = 0; s.stream.SetLength(0); S.Serialize(s.stream, s.small, s.ctx); }).ShouldBe(0);
        MeasureMin((stream, large, ctx), static s => { s.stream.Position = 0; s.stream.SetLength(0); S.Serialize(s.stream, s.large, s.ctx); }).ShouldBe(0);
        MeasureMin((writer, large, ctx), static s => { s.writer.ResetWrittenCount(); (s.ctx.TrySerialize(typeof(StreamingModel), s.large, s.writer)).ShouldBeTrue(); }).ShouldBe(0);
    }

    [Test]
    public void Null_and_empty_span_guards_and_declines_leave_destinations_untouched()
    {
        var ctx = StreamingModelContext.Default;
        var model = MakeModel(1);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ctx.TrySerialize(typeof(StreamingModel), model, (IBufferWriter<byte>)null!)).ParamName.ShouldBe("destination");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ctx.TrySerialize(typeof(StreamingModel), model, (Stream)null!)).ParamName.ShouldBe("destination");

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ctx.TrySerialize(typeof(StreamingModel), model, new EmptySpanBufferWriter()));

        // Declined cases: null value, derived type, unregistered type, custom MaxDepth
        var bw = new ArrayBufferWriter<byte>();
        using var stream = new TrackingStream();
        (ctx.TrySerialize(typeof(StreamingModel), null, bw)).ShouldBeFalse();
        (ctx.TrySerialize(typeof(StreamingModel), new StreamingDerivedModel(), bw)).ShouldBeFalse();
        (ctx.TrySerialize(typeof(string), "x", bw)).ShouldBeFalse();
        (ctx.TrySerialize(typeof(StreamingModel), null, stream)).ShouldBeFalse();
        (ctx.TrySerialize(typeof(StreamingModel), new StreamingDerivedModel(), stream)).ShouldBeFalse();
        (ctx.TrySerialize(typeof(string), "x", stream)).ShouldBeFalse();
        (ctx.TrySerializeToString(typeof(StreamingModel), null, out var xmlNull)).ShouldBeFalse();
        xmlNull.ShouldBeNull();
        (ctx.TrySerializeToString(typeof(StreamingModel), new StreamingDerivedModel(), out var xmlDerived)).ShouldBeFalse();
        xmlDerived.ShouldBeNull();
        bw.WrittenCount.ShouldBe(0);
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);

        // Declined options fall back transparently on public Serialize overloads
        var nonDefaultDepth = new StreamingModelContext(new XmlSerializerOptions { MaxDepth = 16 });
        nonDefaultDepth.TrySerialize(typeof(StreamingModel), model, bw).ShouldBeFalse();
        nonDefaultDepth.TrySerialize(typeof(StreamingModel), model, stream).ShouldBeFalse();
        nonDefaultDepth.TrySerializeToString(typeof(StreamingModel), model, out _).ShouldBeFalse();
        S.Serialize(model, nonDefaultDepth).ShouldBe(S.Serialize(model));
        S.Serialize(stream, model, nonDefaultDepth);
        stream.ToArray().ShouldBe(S.SerializeToUtf8Bytes(model));
    }

    [Test]
    public void Stream_failures_and_invalid_xml_chars_keep_stream_open()
    {
        var ctx = StreamingModelContext.Default;
        var model = MakeModel(1);

        using (var readOnly = new MemoryStream(new byte[1024], writable: false))
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(readOnly, model, ctx));
            readOnly.CanRead.ShouldBeTrue();
        }

        using (var failWrite = new TrackingStream { FailWrite = true })
        {
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(failWrite, model, ctx)).Message.ShouldBe("write fault");
            failWrite.Writes.ShouldBe(1);
            failWrite.Flushes.ShouldBe(0);
            failWrite.Closed.ShouldBeFalse();
        }

        using (var failFlush = new TrackingStream { FailFlush = true })
        {
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(failFlush, model, ctx)).Message.ShouldBe("flush fault");
            failFlush.Writes.ShouldBe(1);
            failFlush.Flushes.ShouldBe(1);
            failFlush.Closed.ShouldBeFalse();
        }

        using (var badCharStream = new TrackingStream())
        {
            var bad = new StreamingModel { Note = "\ud800" };
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(badCharStream, bad, ctx));
            badCharStream.Writes.ShouldBe(0);
            badCharStream.Closed.ShouldBeFalse();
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
