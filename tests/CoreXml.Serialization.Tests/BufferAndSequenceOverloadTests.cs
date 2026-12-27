using System.Buffers;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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

    [Test]
    public void BufferWriterZeroCopy_PresizedFreshAndChunkedAndLargePayloads_ExactParity()
    {
        var opts = new XmlSerializerOptions();
        var small = new PlainDto { Key = 7, Name = "alpha & beta", Count = 42 };
        byte[] expectedSmall = XmlSerializer.SerializeToUtf8Bytes(small, opts);

        // 1. Fresh ArrayBufferWriter<byte> (zero-copy direct slab)
        var fresh = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(fresh, small, opts);
        fresh.WrittenSpan.ToArray().ShouldBe(expectedSmall);

        // 2. Pre-sized ArrayBufferWriter<byte> (zero-copy direct slab)
        var presized = new ArrayBufferWriter<byte>(8192);
        XmlSerializer.Serialize(presized, small, opts);
        presized.WrittenSpan.ToArray().ShouldBe(expectedSmall);

        // 3. Undersized fixed-chunk writer (16-byte chunks -> grows into pooled buffer and copies in chunks)
        var chunked = new ChunkedBufferWriter(16);
        XmlSerializer.Serialize(chunked, small, opts);
        chunked.ToArray().ShouldBe(expectedSmall);
        (chunked.AdvanceCount > 1).ShouldBeTrue();

        // 4. Large payload exceeding default 4096-byte slab
        var large = new PlainDto { Key = 99, Name = new string('x', 12000), Count = 100 };
        byte[] expectedLarge = XmlSerializer.SerializeToUtf8Bytes(large, opts);

        var freshLarge = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(freshLarge, large, opts);
        freshLarge.WrittenSpan.ToArray().ShouldBe(expectedLarge);

        var presizedLarge = new ArrayBufferWriter<byte>(32768);
        XmlSerializer.Serialize(presizedLarge, large, opts);
        presizedLarge.WrittenSpan.ToArray().ShouldBe(expectedLarge);

        // 5. Invalid XML character throws without advancing destination
        var bad = new PlainDto { Key = 1, Name = "bad\0char", Count = 2 };
        var untouched = new ArrayBufferWriter<byte>(4096);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(untouched, bad, opts));
        untouched.WrittenCount.ShouldBe(0);

        // 6. Empty-span destination throws InvalidOperationException cleanly
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new EmptySpanBufferWriter(), small, opts));
    }

    [Test]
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
            Encoding.UTF8.GetString(bw.WrittenSpan).ShouldBe(oracle);

            var bwObj = new ArrayBufferWriter<byte>();
            XmlSerializer.Serialize(bwObj, (object)sample, typeof(OrderPayload), soapOverride, dcOpts);
            Encoding.UTF8.GetString(bwObj.WrittenSpan).ShouldBe(oracle);
        }

        // Chunked writer with root override
        var chunked = new ChunkedBufferWriter(24);
        XmlSerializer.Serialize(chunked, sample, soapOverride, dcOpts);
        Encoding.UTF8.GetString(chunked.ToArray()).ShouldBe(oracle);

        // Empty root self-closing with override
        var emptyBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(emptyBw, new EmptyDto(), new XmlRootOverride("Ping", "urn:ping"));
        Encoding.UTF8.GetString(emptyBw.WrittenSpan).ShouldBe("<Ping xmlns=\"urn:ping\" />");

        // OmitRootElement rejected on IBufferWriter<byte>
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), sample, new XmlRootOverride(omitRootElement: true), dcOpts));

        // Deserialize from ReadOnlySpan<byte> with XmlRootOverride (generic & non-generic)
        byte[] wire = Encoding.UTF8.GetBytes(oracle);
        for (int iter = 0; iter < 4; iter++)
        {
            OrderPayload? rt = XmlSerializer.Deserialize<OrderPayload>(wire.AsSpan(), soapOverride, dcOpts);
            rt.ShouldNotBeNull();
            rt!.Id.ShouldBe(55);
            rt.Customer.ShouldBe("Contoso");
            rt.Total.ShouldBe(199.95m);
            (rt.Lines!).ShouldBe(["item-1", "item-2"]);

            object? rtObj = XmlSerializer.Deserialize(wire.AsSpan(), typeof(OrderPayload), soapOverride, dcOpts);
            var cast = rtObj.ShouldBeOfType<OrderPayload>();
            cast.Id.ShouldBe(55);
        }

        // DefaultElementNamespace override on span/buffer
        var defNsOverride = new XmlRootOverride("Wrapped", "urn:def", defaultElementNamespace: "urn:def");
        var plain = new PlainDto { Key = 3, Name = "ok", Count = 9 };
        var defBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(defBw, plain, defNsOverride);
        PlainDto? defRt = XmlSerializer.Deserialize<PlainDto>(defBw.WrittenSpan, defNsOverride);
        defRt.ShouldNotBeNull();
        defRt!.Key.ShouldBe(3);
        defRt.Name.ShouldBe("ok");
        defRt.Count.ShouldBe(9);
    }
    [TestCase(0)]     // Single segment (zero-copy)
    [TestCase(1)]     // 1-byte segments (<= 2KB stackalloc coalesce)
    [TestCase(7)]     // 7-byte segments (<= 2KB stackalloc coalesce)
    [TestCase(64)]    // 64-byte segments
    public void DeserializeReadOnlySequence_SingleAndMultiSegment_MatchesSpanDeserialization(int chunkSize)
    {
        var opts = new XmlSerializerOptions();
        var sample = new PlainDto { Key = 12, Name = "segmented-xml-payload", Count = 345 };
        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        ReadOnlySequence<byte> seq = chunkSize == 0 ? new ReadOnlySequence<byte>(utf8) : SplitIntoSegments(utf8, chunkSize);
        PlainDto? rt = XmlSerializer.Deserialize<PlainDto>(seq, opts);
        rt.ShouldNotBeNull();
        rt!.Key.ShouldBe(12);
        rt.Name.ShouldBe("segmented-xml-payload");
        rt.Count.ShouldBe(345);

        object? rtObj = XmlSerializer.Deserialize(seq, typeof(PlainDto), opts);
        rtObj.ShouldBeOfType<PlainDto>().Count.ShouldBe(345);
    }

    [Test]
    public void DeserializeReadOnlySequence_PooledMediumAndLargeStreamingAndRootOverrideAndBom()
    {
        var opts = new XmlSerializerOptions();

        // Medium multi-segment (between 2 KB and 64 KB -> pooled ArrayPool coalesce path)
        var med = new PlainDto { Key = 2, Name = new string('m', 5000), Count = 5000 };
        byte[] medBytes = XmlSerializer.SerializeToUtf8Bytes(med, opts);
        ReadOnlySequence<byte> medSeq = SplitIntoSegments(medBytes, 113);
        PlainDto? medRt = XmlSerializer.Deserialize<PlainDto>(medSeq, opts);
        medRt.ShouldNotBeNull();
        medRt!.Name.ShouldBe(med.Name);
        medRt.Count.ShouldBe(5000);

        // Large multi-segment (> 64 KB -> ReadOnlySequenceStream streaming path)
        var large = new PlainDto { Key = 3, Name = new string('L', 90_000), Count = 90_000 };
        byte[] largeBytes = XmlSerializer.SerializeToUtf8Bytes(large, opts);
        ReadOnlySequence<byte> largeSeq = SplitIntoSegments(largeBytes, 4093);
        PlainDto? largeRt = XmlSerializer.Deserialize<PlainDto>(largeSeq, opts);
        largeRt.ShouldNotBeNull();
        largeRt!.Name.ShouldBe(large.Name);
        largeRt.Count.ShouldBe(90_000);

        // RootOverride + multi-segment sequence (both medium and > 64 KB)
        var rootOverride = new XmlRootOverride("CustomRoot", "urn:seq");
        var bw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(bw, large, rootOverride, opts);
        ReadOnlySequence<byte> overrideSeq = SplitIntoSegments(bw.WrittenSpan.ToArray(), 3001);
        PlainDto? overrideRt = XmlSerializer.Deserialize<PlainDto>(overrideSeq, rootOverride, opts);
        overrideRt.ShouldNotBeNull();
        overrideRt!.Count.ShouldBe(90_000);
        overrideRt.Name.ShouldBe(large.Name);

        // UTF-8 BOM split across 1-byte segments
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<PlainDto k=\"4\"><Name>bom</Name><Count>8</Count></PlainDto>")];
        PlainDto? bomRt = XmlSerializer.Deserialize<PlainDto>(SplitIntoSegments(withBom, 1), opts);
        bomRt.ShouldNotBeNull();
        bomRt!.Key.ShouldBe(4);
        bomRt.Name.ShouldBe("bom");
        bomRt.Count.ShouldBe(8);
    }

    [Test]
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
        bw2.WrittenSpan.ToArray().ShouldBe(bw1.WrittenSpan.ToArray());

        XmlSerializer.Deserialize<BufferSeqModel>(bw1.WrittenSpan, ov, ctx)!.Code.ShouldBe(77);
        XmlSerializer.Deserialize(bw1.WrittenSpan, typeof(BufferSeqModel), ov, ctx).ShouldBeOfType<BufferSeqModel>().Code.ShouldBe(77);

        byte[] plainBytes = XmlSerializer.SerializeToUtf8Bytes(sample, ctx);
        var plainSeq = SplitIntoSegments(plainBytes, 5);
        XmlSerializer.Deserialize<BufferSeqModel>(plainSeq, ctx)!.Label.ShouldBe("ctx-ok");
        XmlSerializer.Deserialize(plainSeq, typeof(BufferSeqModel), ctx).ShouldBeOfType<BufferSeqModel>().Label.ShouldBe("ctx-ok");

        var ovSeq = SplitIntoSegments(bw1.WrittenSpan.ToArray(), 5);
        XmlSerializer.Deserialize<BufferSeqModel>(ovSeq, ov, ctx)!.Label.ShouldBe("ctx-ok");
        XmlSerializer.Deserialize(ovSeq, typeof(BufferSeqModel), ov, ctx).ShouldBeOfType<BufferSeqModel>().Label.ShouldBe("ctx-ok");

        // Large (> 64 KB) multi-segment sequence with context hits CoreXmlReader fast path
        var bigModel = new BufferSeqModel { Code = 9, Label = new string('z', 70_000) };
        byte[] bigBytes = XmlSerializer.SerializeToUtf8Bytes(bigModel, ctx);
        XmlSerializer.Deserialize<BufferSeqModel>(SplitIntoSegments(bigBytes, 4096), ctx)!.Label!.Length.ShouldBe(70_000);

        // 2. XmlPooledBufferWriter(zeroBuffersOnDispose: true) records scratch extent on growth and throwing writes
        using (var pooled = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true))
        {
            XmlSerializer.Serialize(pooled, new PlainDto { Key = 1, Name = new string('s', 256), Count = 2 }, new XmlSerializerOptions());
            Encoding.UTF8.GetString(pooled.WrittenSpan).ShouldContain("ssssss",Shouldly.Case.Sensitive);
        }
        using (var pooledErr = new XmlPooledBufferWriter(initialCapacity: 128, zeroBuffersOnDispose: true))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
                XmlSerializer.Serialize(pooledErr, new PlainDto { Key = 1, Name = "bad\0char", Count = 1 }, new XmlSerializerOptions()));
            pooledErr.WrittenCount.ShouldBe(0);
        }

        // 3. Empty sequence, zero-length interleaved segments, and MaxCharactersInDocument enforcement
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<PlainDto>(ReadOnlySequence<byte>.Empty));

        var withEmptySegs = BuildSequenceWithEmptySegments(bigBytes);
        XmlSerializer.Deserialize<BufferSeqModel>(withEmptySegs, ctx)!.Code.ShouldBe(9);

        var tinyQuota = new XmlSerializerOptions { MaxCharactersInDocument = 32 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BufferSeqModel>(new ReadOnlySequence<byte>(bigBytes), tinyQuota));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BufferSeqModel>(SplitIntoSegments(bigBytes, 4096), tinyQuota));

        // 4. Clearing default namespace with XmlRootOverride(rootNamespace: ""), [XmlText] root override, and XmlEdition.Fourth
        var clearNs = new XmlRootOverride("OrderCleared", "");
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var clearBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(clearBw, new OrderPayload { Id = 1, Customer = "A", Total = 1m }, clearNs, dcOpts);
        Encoding.UTF8.GetString(clearBw.WrittenSpan).ShouldStartWith("<OrderCleared>",Shouldly.Case.Sensitive);

        var textBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(textBw, new TextRootDto { Attr = "x", Body = "hello" }, new XmlRootOverride("Msg", "urn:t"));
        Encoding.UTF8.GetString(textBw.WrittenSpan).ShouldBe("<Msg a=\"x\" xmlns=\"urn:t\">hello</Msg>");

        var ed4Opts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        var ed4Bw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(ed4Bw, new PlainDto { Key = 1, Name = "ok", Count = 1 }, new XmlRootOverride("Valid4E", "urn:e4"), ed4Opts);
        XmlSerializer.Deserialize<PlainDto>(ed4Bw.WrittenSpan, new XmlRootOverride("Valid4E", "urn:e4"), ed4Opts)!.Key.ShouldBe(1);

        // 5. Null argument guards
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize<PlainDto>((IBufferWriter<byte>)null!, new PlainDto(), ov));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), new PlainDto(), (Type)null!, ov));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize(new ArrayBufferWriter<byte>(), sample, ov, (XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Deserialize(ReadOnlySpan<byte>.Empty, (Type)null!, ov));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Deserialize<BufferSeqModel>(ReadOnlySpan<byte>.Empty, ov, (XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Deserialize(ReadOnlySequence<byte>.Empty, (Type)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Deserialize<BufferSeqModel>(ReadOnlySequence<byte>.Empty, (XmlSerializerContext)null!));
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
