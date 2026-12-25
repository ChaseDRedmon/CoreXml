using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class BufferedReadFastPathTests
{
    [Fact]
    public void MemoryStream_public_and_nonpublic_buffers_take_fast_path_and_advance_position()
    {
        var original = CreateSampleOrder(32);
        byte[] wire = S.SerializeToUtf8Bytes(original, BufferedFastContext.Default);

        // Publicly visible buffer (TryGetBuffer == true) with non-zero starting offset.
        byte[] prefixed = new byte[wire.Length + 7];
        wire.CopyTo(prefixed, 7);
        using (var visible = new MemoryStream(prefixed, 0, prefixed.Length, writable: false, publiclyVisible: true))
        {
            visible.Position = 7;
            var got = S.Deserialize<BufOrder>(visible, BufferedFastContext.Default);
            AssertOrderEqual(original, got);
            Assert.Equal(visible.Length, visible.Position);
            Assert.True(visible.CanRead);
        }

        // Non-publicly-visible buffer (TryGetBuffer == false, seeks & reads via stackalloc/ArrayPool).
        using (var hidden = new MemoryStream(wire, writable: false))
        {
            var got = (BufOrder?)S.Deserialize(hidden, typeof(BufOrder), BufferedFastContext.Default);
            AssertOrderEqual(original, got);
            Assert.Equal(hidden.Length, hidden.Position);
            Assert.True(hidden.CanRead);
        }
    }

    [Fact]
    public void Seekable_stream_restores_position_when_fast_path_declines_and_falls_back()
    {
        byte[] wire = Encoding.UTF8.GetBytes("<BufFlat><Id>7</Id><Name>hello</Name><Flag>true</Flag></BufFlat>");
        // PropertyNameCaseInsensitive disables fast path -> TryDeserializeStream must restore Position before fallback.
        var ctx = new BufferedFastContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        using var hidden = new MemoryStream(wire, writable: false);
        var got = S.Deserialize<BufFlat>(hidden, ctx);
        Assert.NotNull(got);
        Assert.Equal((7, "hello", true), (got.Id, got.Name, got.Flag));
        Assert.Equal(hidden.Length, hidden.Position);
    }

    [Fact]
    public void Seekable_partial_read_stream_reads_complete_document()
    {
        var original = CreateSampleOrder(12);
        byte[] wire = S.SerializeToUtf8Bytes(original, BufferedFastContext.Default);
        using var partial = new PartialSeekableStream(wire, maxChunk: 19);
        var got = S.Deserialize<BufOrder>(partial, BufferedFastContext.Default);
        AssertOrderEqual(original, got);
        Assert.Equal(wire.Length, partial.Position);
        Assert.True(partial.ReadCalls > 1);
    }

    [Fact]
    public void String_and_char_span_fast_paths_handle_small_and_large_documents_and_unicode()
    {
        var small = new BufFlat { Id = -42, Name = "Ω & <Co> 🙂", Flag = false };
        string smallXml = S.Serialize(small, BufferedFastContext.Default);

        var fromString = S.Deserialize<BufFlat>(smallXml, BufferedFastContext.Default);
        Assert.NotNull(fromString);
        Assert.Equal((small.Id, small.Name, small.Flag), (fromString.Id, fromString.Name, fromString.Flag));

        var fromSpan = S.Deserialize<BufFlat>(smallXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(fromSpan);
        Assert.Equal((small.Id, small.Name, small.Flag), (fromSpan.Id, fromSpan.Name, fromSpan.Flag));

        var untypedSpan = (BufFlat?)S.Deserialize(smallXml.AsSpan(), typeof(BufFlat), BufferedFastContext.Default);
        Assert.NotNull(untypedSpan);
        Assert.Equal((small.Id, small.Name, small.Flag), (untypedSpan.Id, untypedSpan.Name, untypedSpan.Flag));

        // Large (> 680 chars -> ArrayPool<byte>.Shared path)
        var large = CreateSampleOrder(40);
        string largeXml = S.Serialize(large, BufferedFastContext.Default);
        Assert.True(largeXml.Length > 2048);
        AssertOrderEqual(large, S.Deserialize<BufOrder>(largeXml, BufferedFastContext.Default));
        AssertOrderEqual(large, S.Deserialize<BufOrder>(largeXml.AsSpan(), BufferedFastContext.Default));
    }

    [Fact]
    public void String_fast_path_does_not_strip_leading_bom_or_replace_unpaired_surrogate()
    {
        const string bomXml = "\uFEFF<BufFlat><Id>1</Id><Name>a</Name><Flag>true</Flag></BufFlat>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<BufFlat>(bomXml, BufferedFastContext.Default));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<BufFlat>(bomXml.AsSpan(), BufferedFastContext.Default));

        string badSurrogate = "<BufFlat><Id>1</Id><Name>\uD800</Name><Flag>true</Flag></BufFlat>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<BufFlat>(badSurrogate, BufferedFastContext.Default));
    }

    [Fact]
    public void Fast_scalar_readers_handle_all_supported_primitives_and_edge_values()
    {
        var sample = new BufScalars
        {
            I32 = int.MinValue,
            I64 = long.MaxValue,
            Flag = true,
            FlagNum = false,
            Dbl = -1234.5625,
            Flt = 3.5f,
            Dec = 9876543210.12345m,
            Id = new Guid("12345678-9abc-def0-1234-56789abcdef0"),
            Utc = new DateTime(2026, 6, 15, 14, 30, 45, DateTimeKind.Utc),
            Dto = new DateTimeOffset(2026, 6, 15, 14, 30, 45, TimeSpan.FromHours(-5))
        };
        byte[] wire = S.SerializeToUtf8Bytes(sample, BufferedFastContext.Default);
        var got = S.Deserialize<BufScalars>(wire.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(got);
        Assert.Equal(sample.I32, got.I32);
        Assert.Equal(sample.I64, got.I64);
        Assert.Equal(sample.Flag, got.Flag);
        Assert.Equal(sample.FlagNum, got.FlagNum);
        Assert.Equal(sample.Dbl, got.Dbl);
        Assert.Equal(sample.Flt, got.Flt);
        Assert.Equal(sample.Dec, got.Dec);
        Assert.Equal(sample.Id, got.Id);
        Assert.Equal(sample.Utc, got.Utc);
        Assert.Equal(sample.Dto, got.Dto);

        // XSD lexical forms ("1"/"0", "INF", "-INF", "NaN")
        byte[] lexical = Encoding.UTF8.GetBytes(
            "<BufScalars><I32>42</I32><I64>-99</I64><Flag>1</Flag><FlagNum>0</FlagNum><Dbl>INF</Dbl><Flt>-INF</Flt><Dec>0.01</Dec><Id>12345678-9abc-def0-1234-56789abcdef0</Id><Utc>2026-06-15T14:30:45Z</Utc><Dto>2026-06-15T14:30:45-05:00</Dto></BufScalars>");
        var lexGot = S.Deserialize<BufScalars>(lexical.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(lexGot);
        Assert.True(lexGot.Flag);
        Assert.False(lexGot.FlagNum);
        Assert.True(double.IsPositiveInfinity(lexGot.Dbl));
        Assert.True(float.IsNegativeInfinity(lexGot.Flt));
    }

    [Fact]
    public void PendingBuffer_handles_arrays_nil_collections_empty_collections_and_fallback_cleanup()
    {
        // Array + nil list + self-closing list
        byte[] nilXml = Encoding.UTF8.GetBytes(
            "<BufNullableBag xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Items xsi:nil=\"true\" /><Arr /><Note>ok</Note></BufNullableBag>");
        var nilGot = S.Deserialize<BufNullableBag>(nilXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(nilGot);
        Assert.Null(nilGot.Items);
        Assert.NotNull(nilGot.Arr);
        Assert.Empty(nilGot.Arr);
        Assert.Equal("ok", nilGot.Note);

        // Populated array
        byte[] arrXml = Encoding.UTF8.GetBytes(
            "<BufNullableBag><Items><Item><Sku>1</Sku><Name>a</Name><Price>1.5</Price></Item></Items><Arr><Item><Sku>2</Sku><Name>b</Name><Price>2.5</Price></Item><Item><Sku>3</Sku><Name>c</Name><Price>3.5</Price></Item></Arr><Note>n</Note></BufNullableBag>");
        var arrGot = S.Deserialize<BufNullableBag>(arrXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(arrGot);
        Assert.NotNull(arrGot.Items);
        Assert.Single(arrGot.Items);
        Assert.NotNull(arrGot.Arr);
        Assert.Equal(2, arrGot.Arr.Length);
        Assert.Equal((2, "b", 2.5), (arrGot.Arr[0].Sku, arrGot.Arr[0].Name, arrGot.Arr[0].Price));
        Assert.Equal((3, "c", 3.5), (arrGot.Arr[1].Sku, arrGot.Arr[1].Name, arrGot.Arr[1].Price));

        // Mid-collection unsupported attribute triggers fallback cleanly without leaking or corrupting subsequent reads.
        byte[] fallbackXml = Encoding.UTF8.GetBytes(
            "<BufOrder><Id>9</Id><Items><Item><Sku>1</Sku><Name>ok</Name><Price>1</Price></Item><Item extra=\"1\"><Sku>2</Sku><Name>fb</Name><Price>2</Price></Item></Items></BufOrder>");
        var fbGot = S.Deserialize<BufOrder>(fallbackXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(fbGot);
        Assert.Equal(2, fbGot.Items.Count);
        Assert.Equal("fb", fbGot.Items[1].Name);

        // Self-recursive model stays class Pending* and deserializes cleanly.
        byte[] chainXml = Encoding.UTF8.GetBytes("<BufChainNode><Value>1</Value><Next><Value>2</Value><Next><Value>3</Value></Next></Next></BufChainNode>");
        var chain = S.Deserialize<BufChainNode>(chainXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(chain);
        Assert.Equal(1, chain.Value);
        Assert.Equal(2, chain.Next?.Value);
        Assert.Equal(3, chain.Next?.Next?.Value);
        Assert.Null(chain.Next?.Next?.Next);
    }

    [Fact]
    public void Reflection_span_deserialize_routes_match_on_xml_space_and_xmlns_edge_cases()
    {
        byte[] preserveXml = Encoding.UTF8.GetBytes("<BufFlat xml:space=\"preserve\"><Id>5</Id><Name>  hi  </Name><Flag>true</Flag></BufFlat>");
        var got = S.Deserialize<BufFlat>(preserveXml.AsSpan());
        Assert.NotNull(got);
        Assert.Equal((5, "  hi  ", true), (got.Id, got.Name, got.Flag));

        byte[] defaultSpaceXml = Encoding.UTF8.GetBytes("<BufFlat xml:space=\"default\"><Id>6</Id><Name>ok</Name><Flag>false</Flag></BufFlat>");
        var gotDefault = (BufFlat?)S.Deserialize(defaultSpaceXml.AsSpan(), typeof(BufFlat));
        Assert.NotNull(gotDefault);
        Assert.Equal((6, "ok", false), (gotDefault.Id, gotDefault.Name, gotDefault.Flag));

        // encoding="utf8" (without hyphen) is rejected by XmlByteReader; ByteReaderEligible must defer to StandardXmlReader (throwing XmlProcessingException, never internal XmlByteReaderFallbackException).
        byte[] utf8NoHyphen = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf8\"?><BufFlat><Id>11</Id><Name>utf8</Name><Flag>true</Flag></BufFlat>");
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<BufFlat>(utf8NoHyphen.AsSpan()));
    }

    [Fact]
    public void Plus_inf_is_rejected_consistently_with_reflection_and_recursive_collections_roundtrip()
    {
        byte[] plusInfDbl = Encoding.UTF8.GetBytes("<BufScalars><Dbl>+INF</Dbl></BufScalars>");
        Assert.Throws<FormatException>(() => S.Deserialize<BufScalars>(plusInfDbl.AsSpan(), BufferedFastContext.Default));
        Assert.Throws<FormatException>(() => S.Deserialize<BufScalars>(plusInfDbl.AsSpan()));

        byte[] plusInfFlt = Encoding.UTF8.GetBytes("<BufScalars><Flt>+INF</Flt></BufScalars>");
        Assert.Throws<FormatException>(() => S.Deserialize<BufScalars>(plusInfFlt.AsSpan(), BufferedFastContext.Default));
        Assert.Throws<FormatException>(() => S.Deserialize<BufScalars>(plusInfFlt.AsSpan()));

        // Self-recursive collection model must remain a class Pending* (no CoreCLR TypeLoadException).
        byte[] treeXml = Encoding.UTF8.GetBytes(
            "<BufTreeNode><Value>1</Value><Children><Item><Value>2</Value><Children /></Item><Item><Value>3</Value><Children><Item><Value>4</Value></Item></Children></Item></Children></BufTreeNode>");
        var tree = S.Deserialize<BufTreeNode>(treeXml.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(tree);
        Assert.Equal(1, tree.Value);
        Assert.Equal(2, tree.Children.Count);
        Assert.Equal(4, tree.Children[1].Children[0].Value);

        // > 16-element class Pending* owning a PendingBuffer disposes cleanly on parse exception and fallback.
        byte[] wideBad = Encoding.UTF8.GetBytes(
            "<BufWideWithItems><Items><Item><Sku>1</Sku><Name>a</Name><Price>1</Price></Item></Items><P17>not-a-byte</P17></BufWideWithItems>");
        Assert.Throws<FormatException>(() => S.Deserialize<BufWideWithItems>(wideBad.AsSpan(), BufferedFastContext.Default));

        byte[] wideGood = Encoding.UTF8.GetBytes(
            "<BufWideWithItems><Items><Item><Sku>7</Sku><Name>ok</Name><Price>2.5</Price></Item></Items><P17>9</P17></BufWideWithItems>");
        var wide = S.Deserialize<BufWideWithItems>(wideGood.AsSpan(), BufferedFastContext.Default);
        Assert.NotNull(wide);
        Assert.Single(wide.Items);
        Assert.Equal((byte)9, wide.P17);
    }

    [Fact]
    public void Nested_order_fast_read_keeps_steady_state_allocations_near_model_size()
    {
        var sample = CreateSampleOrder(256);
        byte[] wire = S.SerializeToUtf8Bytes(sample, BufferedFastContext.Default);
        string wireText = Encoding.UTF8.GetString(wire);

        // Warm up JIT and ArrayPool buckets.
        for (int i = 0; i < 4; i++)
        {
            _ = S.Deserialize<BufOrder>(wire.AsSpan(), BufferedFastContext.Default);
            _ = S.Deserialize<BufOrder>(wireText, BufferedFastContext.Default);
        }

        long beforeSpan = GC.GetAllocatedBytesForCurrentThread();
        var spanGot = S.Deserialize<BufOrder>(wire.AsSpan(), BufferedFastContext.Default);
        long spanAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeSpan;
        AssertOrderEqual(sample, spanGot);

        // Model itself is ~256 * (40 B Item + ~40 B Name string) + ~2 KiB List<Item> ~= 23 KiB.
        // Previously this allocated ~105 KiB due to per-item PendingItem, int[3] Ord, and scalar strings.
        Assert.True(spanAlloc < 36 * 1024, $"Expected steady-state span allocation < 36 KiB, got {spanAlloc} B.");

        long beforeString = GC.GetAllocatedBytesForCurrentThread();
        var stringGot = S.Deserialize<BufOrder>(wireText, BufferedFastContext.Default);
        long stringAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeString;
        AssertOrderEqual(sample, stringGot);
        Assert.True(stringAlloc < 36 * 1024, $"Expected steady-state string allocation < 36 KiB, got {stringAlloc} B.");
    }

    private static BufOrder CreateSampleOrder(int count)
    {
        var items = new List<BufItem>(count);
        for (int i = 0; i < count; i++)
        {
            items.Add(new BufItem
            {
                Sku = 1000 + i,
                Name = string.Create(CultureInfo.InvariantCulture, $"Item-{i}"),
                Price = 10.25 + i
            });
        }
        return new BufOrder { Id = 42, Items = items };
    }

    private static void AssertOrderEqual(BufOrder expected, BufOrder? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Items.Count, actual.Items.Count);
        for (int i = 0; i < expected.Items.Count; i++)
        {
            Assert.Equal(expected.Items[i].Sku, actual.Items[i].Sku);
            Assert.Equal(expected.Items[i].Name, actual.Items[i].Name);
            Assert.Equal(expected.Items[i].Price, actual.Items[i].Price);
        }
    }

    private sealed class PartialSeekableStream(byte[] data, int maxChunk) : MemoryStream(data, writable: false)
    {
        internal int ReadCalls { get; private set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            return base.Read(buffer, offset, Math.Min(count, maxChunk));
        }
        public override int Read(Span<byte> buffer)
        {
            ReadCalls++;
            return base.Read(buffer[..Math.Min(buffer.Length, maxChunk)]);
        }
    }
}

public sealed class BufFlat
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Flag { get; set; }
}

public sealed class BufItem
{
    public int Sku { get; set; }
    public string Name { get; set; } = "";
    public double Price { get; set; }
}

public sealed class BufOrder
{
    public int Id { get; set; }
    public List<BufItem> Items { get; set; } = [];
}

public sealed class BufNullableBag
{
    public List<BufItem>? Items { get; set; }
    public BufItem[]? Arr { get; set; }
    public string? Note { get; set; }
}

public sealed class BufScalars
{
    public int I32 { get; set; }
    public long I64 { get; set; }
    public bool Flag { get; set; }
    public bool FlagNum { get; set; }
    public double Dbl { get; set; }
    public float Flt { get; set; }
    public decimal Dec { get; set; }
    public Guid Id { get; set; }
    public DateTime Utc { get; set; }
    public DateTimeOffset Dto { get; set; }
}

public sealed class BufChainNode
{
    public int Value { get; set; }
    public BufChainNode? Next { get; set; }
}

public sealed class BufTreeNode
{
    public int Value { get; set; }
    public List<BufTreeNode> Children { get; set; } = [];
}

public sealed class BufWideWithItems
{
    public List<BufItem> Items { get; set; } = [];
    public int P01 { get; set; }
    public int P02 { get; set; }
    public int P03 { get; set; }
    public int P04 { get; set; }
    public int P05 { get; set; }
    public int P06 { get; set; }
    public int P07 { get; set; }
    public int P08 { get; set; }
    public int P09 { get; set; }
    public int P10 { get; set; }
    public int P11 { get; set; }
    public int P12 { get; set; }
    public int P13 { get; set; }
    public int P14 { get; set; }
    public int P15 { get; set; }
    public int P16 { get; set; }
    public byte P17 { get; set; }
}

[XmlSerializable(typeof(BufFlat))]
[XmlSerializable(typeof(BufOrder))]
[XmlSerializable(typeof(BufNullableBag))]
[XmlSerializable(typeof(BufScalars))]
[XmlSerializable(typeof(BufChainNode))]
[XmlSerializable(typeof(BufTreeNode))]
[XmlSerializable(typeof(BufWideWithItems))]
public partial class BufferedFastContext : XmlSerializerContext;
