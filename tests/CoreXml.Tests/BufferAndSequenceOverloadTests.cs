using System.Buffers;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed class BufferAndSequenceOverloadTests
{
    [DataContract(Name = "OrderPayload", Namespace = "http://schemas.example.com/orders")]
    public sealed class OrderPayload
    {
        [DataMember(Order = 1)] public int Id { get; set; }
        [DataMember(Order = 2)] public string? Customer { get; set; }
        [DataMember(Order = 3)] public decimal Total { get; set; }
        [DataMember(Order = 4)] public string[]? Lines { get; set; }
    }

    public sealed class PlainDto
    {
        [XmlAttribute("k")] public int Key { get; set; }
        public string? Name { get; set; }
        public int Count { get; set; }
    }

    public sealed class EmptyDto { }

    private sealed class ChunkedBufferWriter(int maxChunkSize) : IBufferWriter<byte>
    {
        private readonly List<byte> _written = [];
        private byte[] _current = new byte[maxChunkSize];
        public int AdvanceCount { get; private set; }

        public void Advance(int count)
        {
            if (count < 0 || count > _current.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            _written.AddRange(_current.AsSpan(0, count));
            AdvanceCount++;
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => _current;
        public Span<byte> GetSpan(int sizeHint = 0) => _current;
        public byte[] ToArray() => [.. _written];
    }

    private sealed class EmptySpanBufferWriter : IBufferWriter<byte>
    {
        public void Advance(int count) => throw new InvalidOperationException("Should not advance.");
        public Memory<byte> GetMemory(int sizeHint = 0) => Memory<byte>.Empty;
        public Span<byte> GetSpan(int sizeHint = 0) => Span<byte>.Empty;
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> SplitIntoSegments(byte[] data, int chunkSize)
    {
        if (data.Length == 0) return ReadOnlySequence<byte>.Empty;
        int offset = 0;
        int take = Math.Min(chunkSize, data.Length);
        var first = new Segment(data.AsMemory(offset, take));
        var last = first;
        offset += take;
        while (offset < data.Length)
        {
            take = Math.Min(chunkSize, data.Length - offset);
            last = last.Append(data.AsMemory(offset, take));
            offset += take;
        }
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    [Fact]
    public void BufferWriterZeroCopy_PresizedFreshAndChunkedAndLargePayloads_ExactParity()
    {
        var opts = new XmlSerializerOptions();
        var small = new PlainDto { Key = 7, Name = "alpha & beta", Count = 42 };
        byte[] expectedSmall = XmlSerializer.SerializeToUtf8Bytes(small, opts);

        // 1. Fresh ArrayBufferWriter<byte> (zero-copy direct slab)
        var fresh = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(fresh, small, opts);
        Assert.Equal(expectedSmall, fresh.WrittenSpan.ToArray());

        // 2. Pre-sized ArrayBufferWriter<byte> (zero-copy direct slab)
        var presized = new ArrayBufferWriter<byte>(8192);
        XmlSerializer.Serialize(presized, small, opts);
        Assert.Equal(expectedSmall, presized.WrittenSpan.ToArray());

        // 3. Undersized fixed-chunk writer (16-byte chunks -> grows into pooled buffer and copies in chunks)
        var chunked = new ChunkedBufferWriter(16);
        XmlSerializer.Serialize(chunked, small, opts);
        Assert.Equal(expectedSmall, chunked.ToArray());
        Assert.True(chunked.AdvanceCount > 1);

        // 4. Large payload exceeding default 4096-byte slab
        var large = new PlainDto { Key = 99, Name = new string('x', 12000), Count = 100 };
        byte[] expectedLarge = XmlSerializer.SerializeToUtf8Bytes(large, opts);

        var freshLarge = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(freshLarge, large, opts);
        Assert.Equal(expectedLarge, freshLarge.WrittenSpan.ToArray());

        var presizedLarge = new ArrayBufferWriter<byte>(32768);
        XmlSerializer.Serialize(presizedLarge, large, opts);
        Assert.Equal(expectedLarge, presizedLarge.WrittenSpan.ToArray());

        // 5. Invalid XML character throws without advancing destination
        var bad = new PlainDto { Key = 1, Name = "bad\0char", Count = 2 };
        var untouched = new ArrayBufferWriter<byte>(4096);
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(untouched, bad, opts));
        Assert.Equal(0, untouched.WrittenCount);

        // 6. Empty-span destination throws InvalidOperationException cleanly
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new EmptySpanBufferWriter(), small, opts));
    }

    [Fact]
    public void RootOverride_BufferWriterAndSpanOverloads_MatchCoreWriterAndRoundTrip()
    {
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var sample = new OrderPayload
        {
            Id = 55,
            Customer = "Contoso",
            Total = 199.95m,
            Lines = ["item-1", "item-2"]
        };
        var soapOverride = new XmlRootOverride("SubmitOrderRequest", "http://tempuri.org/");

        // Oracle via CoreXmlWriter
        string oracle;
        using (var ms = new MemoryStream())
        {
            using (var w = dcOpts.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, sample, soapOverride, dcOpts);
            oracle = Encoding.UTF8.GetString(ms.ToArray());
        }

        // Generic & non-generic IBufferWriter<byte> overloads (multiple iterations to warm compiled body)
        for (int iter = 0; iter < 4; iter++)
        {
            var bw = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(bw, sample, soapOverride, dcOpts);
            Assert.Equal(oracle, Encoding.UTF8.GetString(bw.WrittenSpan));

            var bwObj = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(bwObj, (object)sample, typeof(OrderPayload), soapOverride, dcOpts);
            Assert.Equal(oracle, Encoding.UTF8.GetString(bwObj.WrittenSpan));
        }

        // Chunked writer with root override
        var chunked = new ChunkedBufferWriter(24);
        XmlSerializer.Serialize(chunked, sample, soapOverride, dcOpts);
        Assert.Equal(oracle, Encoding.UTF8.GetString(chunked.ToArray()));

        // Empty root self-closing with override
        var emptyBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(emptyBw, new EmptyDto(), new XmlRootOverride("Ping", "urn:ping"));
        Assert.Equal("<Ping xmlns=\"urn:ping\" />", Encoding.UTF8.GetString(emptyBw.WrittenSpan));

        // OmitRootElement rejected on IBufferWriter<byte>
        Assert.Throws<ArgumentException>(() =>
            XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), sample, new XmlRootOverride(omitRootElement: true), dcOpts));

        // Deserialize from ReadOnlySpan<byte> with XmlRootOverride (generic & non-generic)
        byte[] wire = Encoding.UTF8.GetBytes(oracle);
        for (int iter = 0; iter < 4; iter++)
        {
            OrderPayload? rt = XmlSerializer.Deserialize<OrderPayload>(wire.AsSpan(), soapOverride, dcOpts);
            Assert.NotNull(rt);
            Assert.Equal(55, rt!.Id);
            Assert.Equal("Contoso", rt.Customer);
            Assert.Equal(199.95m, rt.Total);
            Assert.Equal(["item-1", "item-2"], rt.Lines!);

            object? rtObj = XmlSerializer.Deserialize(wire.AsSpan(), typeof(OrderPayload), soapOverride, dcOpts);
            var cast = Assert.IsType<OrderPayload>(rtObj);
            Assert.Equal(55, cast.Id);
        }

        // DefaultElementNamespace override on span/buffer
        var defNsOverride = new XmlRootOverride("Wrapped", "urn:def", defaultElementNamespace: "urn:def");
        var plain = new PlainDto { Key = 3, Name = "ok", Count = 9 };
        var defBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(defBw, plain, defNsOverride);
        PlainDto? defRt = XmlSerializer.Deserialize<PlainDto>(defBw.WrittenSpan, defNsOverride);
        Assert.NotNull(defRt);
        Assert.Equal(3, defRt!.Key);
        Assert.Equal("ok", defRt.Name);
        Assert.Equal(9, defRt.Count);
    }

    [Theory]
    [InlineData(0)]     // Single segment (zero-copy)
    [InlineData(1)]     // 1-byte segments (<= 2KB stackalloc coalesce)
    [InlineData(7)]     // 7-byte segments (<= 2KB stackalloc coalesce)
    [InlineData(64)]    // 64-byte segments
    public void DeserializeReadOnlySequence_SingleAndMultiSegment_MatchesSpanDeserialization(int chunkSize)
    {
        var opts = new XmlSerializerOptions();
        var sample = new PlainDto { Key = 12, Name = "segmented-xml-payload", Count = 345 };
        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        ReadOnlySequence<byte> seq = chunkSize == 0 ? new ReadOnlySequence<byte>(utf8) : SplitIntoSegments(utf8, chunkSize);
        PlainDto? rt = XmlSerializer.Deserialize<PlainDto>(seq, opts);
        Assert.NotNull(rt);
        Assert.Equal(12, rt!.Key);
        Assert.Equal("segmented-xml-payload", rt.Name);
        Assert.Equal(345, rt.Count);

        object? rtObj = XmlSerializer.Deserialize(seq, typeof(PlainDto), opts);
        Assert.Equal(345, Assert.IsType<PlainDto>(rtObj).Count);
    }

    [Fact]
    public void DeserializeReadOnlySequence_PooledMediumAndLargeStreamingAndRootOverrideAndBom()
    {
        var opts = new XmlSerializerOptions();

        // Medium multi-segment (between 2 KB and 64 KB -> pooled ArrayPool coalesce path)
        var med = new PlainDto { Key = 2, Name = new string('m', 5000), Count = 5000 };
        byte[] medBytes = XmlSerializer.SerializeToUtf8Bytes(med, opts);
        ReadOnlySequence<byte> medSeq = SplitIntoSegments(medBytes, 113);
        PlainDto? medRt = XmlSerializer.Deserialize<PlainDto>(medSeq, opts);
        Assert.NotNull(medRt);
        Assert.Equal(med.Name, medRt!.Name);
        Assert.Equal(5000, medRt.Count);

        // Large multi-segment (> 64 KB -> ReadOnlySequenceStream streaming path)
        var large = new PlainDto { Key = 3, Name = new string('L', 90_000), Count = 90_000 };
        byte[] largeBytes = XmlSerializer.SerializeToUtf8Bytes(large, opts);
        ReadOnlySequence<byte> largeSeq = SplitIntoSegments(largeBytes, 4093);
        PlainDto? largeRt = XmlSerializer.Deserialize<PlainDto>(largeSeq, opts);
        Assert.NotNull(largeRt);
        Assert.Equal(large.Name, largeRt!.Name);
        Assert.Equal(90_000, largeRt.Count);

        // RootOverride + multi-segment sequence (both medium and > 64 KB)
        var rootOverride = new XmlRootOverride("CustomRoot", "urn:seq");
        var bw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(bw, large, rootOverride, opts);
        ReadOnlySequence<byte> overrideSeq = SplitIntoSegments(bw.WrittenSpan.ToArray(), 3001);
        PlainDto? overrideRt = XmlSerializer.Deserialize<PlainDto>(overrideSeq, rootOverride, opts);
        Assert.NotNull(overrideRt);
        Assert.Equal(90_000, overrideRt!.Count);
        Assert.Equal(large.Name, overrideRt.Name);

        // UTF-8 BOM split across 1-byte segments
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<PlainDto k=\"4\"><Name>bom</Name><Count>8</Count></PlainDto>")];
        PlainDto? bomRt = XmlSerializer.Deserialize<PlainDto>(SplitIntoSegments(withBom, 1), opts);
        Assert.NotNull(bomRt);
        Assert.Equal(4, bomRt!.Key);
        Assert.Equal("bom", bomRt.Name);
        Assert.Equal(8, bomRt.Count);
    }

    [Fact]
    public void ContextOverloads_PooledZeroing_EmptySegments_Quota_TextRoot_AndNullGuards()
    {
        var ctx = BufferSeqTestContext.Default;
        var sample = new BufferSeqModel { Code = 77, Label = "ctx-ok" };
        var ov = new XmlRootOverride("CustomCtx", "urn:ctx");

        // 1. All 8 new XmlSerializerContext overloads (IBufferWriter+override, Span+override, Sequence, Sequence+override)
        var bw1 = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(bw1, sample, ov, ctx);
        var bw2 = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(bw2, (object)sample, typeof(BufferSeqModel), ov, ctx);
        Assert.Equal(bw1.WrittenSpan.ToArray(), bw2.WrittenSpan.ToArray());

        Assert.Equal(77, XmlSerializer.Deserialize<BufferSeqModel>(bw1.WrittenSpan, ov, ctx)!.Code);
        Assert.Equal(77, Assert.IsType<BufferSeqModel>(XmlSerializer.Deserialize(bw1.WrittenSpan, typeof(BufferSeqModel), ov, ctx)).Code);

        byte[] plainBytes = XmlSerializer.SerializeToUtf8Bytes(sample, ctx);
        var plainSeq = SplitIntoSegments(plainBytes, 5);
        Assert.Equal("ctx-ok", XmlSerializer.Deserialize<BufferSeqModel>(plainSeq, ctx)!.Label);
        Assert.Equal("ctx-ok", Assert.IsType<BufferSeqModel>(XmlSerializer.Deserialize(plainSeq, typeof(BufferSeqModel), ctx)).Label);

        var ovSeq = SplitIntoSegments(bw1.WrittenSpan.ToArray(), 5);
        Assert.Equal("ctx-ok", XmlSerializer.Deserialize<BufferSeqModel>(ovSeq, ov, ctx)!.Label);
        Assert.Equal("ctx-ok", Assert.IsType<BufferSeqModel>(XmlSerializer.Deserialize(ovSeq, typeof(BufferSeqModel), ov, ctx)).Label);

        // Large (> 64 KB) multi-segment sequence with context hits CoreXmlReader fast path
        var bigModel = new BufferSeqModel { Code = 9, Label = new string('z', 70_000) };
        byte[] bigBytes = XmlSerializer.SerializeToUtf8Bytes(bigModel, ctx);
        Assert.Equal(70_000, XmlSerializer.Deserialize<BufferSeqModel>(SplitIntoSegments(bigBytes, 4096), ctx)!.Label!.Length);

        // 2. XmlPooledBufferWriter(zeroBuffersOnDispose: true) records scratch extent on growth and throwing writes
        using (var pooled = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true))
        {
            XmlSerializer.Serialize(pooled, new PlainDto { Key = 1, Name = new string('s', 256), Count = 2 }, new XmlSerializerOptions());
            Assert.Contains("ssssss", Encoding.UTF8.GetString(pooled.WrittenSpan), StringComparison.Ordinal);
        }
        using (var pooledErr = new XmlPooledBufferWriter(initialCapacity: 128, zeroBuffersOnDispose: true))
        {
            Assert.Throws<ArgumentException>(() =>
                XmlSerializer.Serialize(pooledErr, new PlainDto { Key = 1, Name = "bad\0char", Count = 1 }, new XmlSerializerOptions()));
            Assert.Equal(0, pooledErr.WrittenCount);
        }

        // 3. Empty sequence, zero-length interleaved segments, and MaxCharactersInDocument enforcement
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<PlainDto>(ReadOnlySequence<byte>.Empty));

        var withEmptySegs = BuildSequenceWithEmptySegments(bigBytes);
        Assert.Equal(9, XmlSerializer.Deserialize<BufferSeqModel>(withEmptySegs, ctx)!.Code);

        var tinyQuota = new XmlSerializerOptions { MaxCharactersInDocument = 32 };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<BufferSeqModel>(new ReadOnlySequence<byte>(bigBytes), tinyQuota));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<BufferSeqModel>(SplitIntoSegments(bigBytes, 4096), tinyQuota));

        // 4. Clearing default namespace with XmlRootOverride(rootNamespace: ""), [XmlText] root override, and XmlEdition.Fourth
        var clearNs = new XmlRootOverride("OrderCleared", "");
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var clearBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(clearBw, new OrderPayload { Id = 1, Customer = "A", Total = 1m }, clearNs, dcOpts);
        Assert.StartsWith("<OrderCleared>", Encoding.UTF8.GetString(clearBw.WrittenSpan), StringComparison.Ordinal);

        var textBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(textBw, new TextRootDto { Attr = "x", Body = "hello" }, new XmlRootOverride("Msg", "urn:t"));
        Assert.Equal("<Msg a=\"x\" xmlns=\"urn:t\">hello</Msg>", Encoding.UTF8.GetString(textBw.WrittenSpan));

        var ed4Opts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var ed4Bw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(ed4Bw, new PlainDto { Key = 1, Name = "ok", Count = 1 }, new XmlRootOverride("Valid4E", "urn:e4"), ed4Opts);
        Assert.Equal(1, XmlSerializer.Deserialize<PlainDto>(ed4Bw.WrittenSpan, new XmlRootOverride("Valid4E", "urn:e4"), ed4Opts)!.Key);

        // 5. Null argument guards
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize<PlainDto>((IBufferWriter<byte>)null!, new PlainDto(), ov));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), new PlainDto(), (Type)null!, ov));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), sample, ov, (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Deserialize(ReadOnlySpan<byte>.Empty, (Type)null!, ov));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Deserialize<BufferSeqModel>(ReadOnlySpan<byte>.Empty, ov, (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Deserialize(ReadOnlySequence<byte>.Empty, (Type)null!));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Deserialize<BufferSeqModel>(ReadOnlySequence<byte>.Empty, (XmlSerializerContext)null!));
    }

    private static ReadOnlySequence<byte> BuildSequenceWithEmptySegments(byte[] data)
    {
        var first = new Segment(ReadOnlyMemory<byte>.Empty);
        var cur = first.Append(data.AsMemory(0, 1024))
                       .Append(ReadOnlyMemory<byte>.Empty)
                       .Append(data.AsMemory(1024))
                       .Append(ReadOnlyMemory<byte>.Empty);
        return new ReadOnlySequence<byte>(first, 0, cur, cur.Memory.Length);
    }

    public sealed class TextRootDto
    {
        [XmlAttribute("a")] public string? Attr { get; set; }
        [XmlText] public string? Body { get; set; }
    }
}

public sealed class BufferSeqModel
{
    public int Code { get; set; }
    public string? Label { get; set; }
}

[XmlSerializable(typeof(BufferSeqModel))]
public partial class BufferSeqTestContext : XmlSerializerContext
{
}
