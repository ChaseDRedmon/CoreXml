using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class StreamingDeserializeAsyncTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(1024)]
    public async Task PipeReader_and_Stream_deserialize_complex_graph_across_arbitrary_chunk_sizes(int chunkSize)
    {
        var original = CreateComplexEnvelope(25);
        byte[] wire = S.SerializeToUtf8Bytes(original, StreamingReadContext.Default);

        // PipeReader chunked multi-segment delivery (reflection)
        var pipe = new Pipe();
        Task writeTask = WriteChunkedAsync(pipe.Writer, wire, chunkSize);
        var fromPipe = await S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader);
        await writeTask;
        AssertEnvelopeEqual(original, fromPipe);

        // PipeReader chunked multi-segment delivery (context)
        var pipeCtx = new Pipe();
        Task writeCtx = WriteChunkedAsync(pipeCtx.Writer, wire, chunkSize);
        var fromPipeCtx = await S.DeserializeAsync<StreamReadEnvelope>(pipeCtx.Reader, StreamingReadContext.Default);
        await writeCtx;
        AssertEnvelopeEqual(original, fromPipeCtx);

        // Stream chunked async delivery (generic + untyped)
        await using var chunkedStream = new ChunkedReadStream(wire, chunkSize);
        var fromStream = await S.DeserializeAsync<StreamReadEnvelope>(chunkedStream);
        AssertEnvelopeEqual(original, fromStream);
        Assert.True(chunkedStream.CanRead);
    }

    [Fact]
    public async Task All_six_PipeReader_and_all_six_Stream_overloads_roundtrip_consistently()
    {
        var original = CreateComplexEnvelope(8);
        byte[] wire = S.SerializeToUtf8Bytes(original, StreamingReadContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = StreamingReadContext.Default };
        XmlTypeInfo<StreamReadEnvelope> typedInfo = StreamingReadContext.Default.StreamReadEnvelope;
        XmlTypeInfo untypedInfo = typedInfo;

        // 1-6: PipeReader overloads (including single-segment completed PipeReader fast path!)
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire)));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), typeof(StreamReadEnvelope)));
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), StreamingReadContext.Default));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), typeof(StreamReadEnvelope), StreamingReadContext.Default));
        AssertEnvelopeEqual(original, await S.DeserializeAsync(CompletedPipe(wire), options, typedInfo));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), options, untypedInfo));

        // 7-12: Stream overloads (leaving stream open)
        using var s1 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(s1));
        Assert.True(s1.CanRead);

        using var s2 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s2, typeof(StreamReadEnvelope)));
        Assert.True(s2.CanRead);

        using var s3 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(s3, StreamingReadContext.Default));
        Assert.True(s3.CanRead);

        using var s4 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s4, typeof(StreamReadEnvelope), StreamingReadContext.Default));
        Assert.True(s4.CanRead);

        using var s5 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync(s5, options, typedInfo));
        Assert.True(s5.CanRead);

        using var s6 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s6, options, untypedInfo));
        Assert.True(s6.CanRead);
    }

    [Fact]
    public async Task Streaming_deserialize_handles_namespaces_nil_dictionaries_callbacks_and_unmapped_policies()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<ns:StreamReadNsRoot xmlns:ns=\"urn:test:ns\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" Code=\"k&amp;1\">" +
            "<ns:Title>Hello <![CDATA[<world>]]> &amp; Ω</ns:Title>" +
            "<ns:Optional xsi:nil=\"true\" />" +
            "<IgnoredExtra><Nested>skip me</Nested></IgnoredExtra>" +
            "<ns:Map><Entry key=\"a\"><Value>10</Value></Entry><Entry key=\"b\"><Value>20</Value></Entry></ns:Map>" +
            "</ns:StreamReadNsRoot>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var pipe = new Pipe();
        Task writer = WriteChunkedAsync(pipe.Writer, bytes, chunkSize: 5);
        var got = await S.DeserializeAsync<StreamReadNsRoot>(pipe.Reader);
        await writer;

        Assert.NotNull(got);
        Assert.Equal("k&1", got.Code);
        Assert.Equal("Hello <world> & Ω", got.Title);
        Assert.Null(got.Optional);
        Assert.Equal(2, got.Map.Count);
        Assert.Equal(10, got.Map["a"]);
        Assert.Equal(20, got.Map["b"]);
        Assert.Equal(["deserializing", "deserialized"], got.Events);

        // UnmappedMemberHandling.Disallow rejects <IgnoredExtra>
        var strictOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadNsRoot>(CompletedPipe(bytes), strictOpts).AsTask());
    }

    [Fact]
    public async Task Streaming_deserialize_handles_parameterized_ctor_case_insensitivity_and_populate()
    {
        byte[] recBytes = Encoding.UTF8.GetBytes("<StreamReadRecord><id>99</id><name>Ada</name><extra>hi</extra></StreamReadRecord>");
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var rec = await S.DeserializeAsync<StreamReadRecord>(CompletedPipe(recBytes), ciOpts);
        Assert.NotNull(rec);
        Assert.Equal((99, "Ada", "hi"), (rec.Id, rec.Name, rec.Extra));

        byte[] popBytes = Encoding.UTF8.GetBytes("<StreamReadPopulate><Numbers><Item>3</Item><Item>4</Item></Numbers></StreamReadPopulate>");
        var pop = await S.DeserializeAsync<StreamReadPopulate>(CompletedPipe(popBytes));
        Assert.NotNull(pop);
        Assert.Equal([1, 2, 3, 4], pop.Numbers);
    }

    [Fact]
    public async Task Streaming_deserialize_enforces_quotas_validation_and_cancellation()
    {
        byte[] wire = S.SerializeToUtf8Bytes(CreateComplexEnvelope(10), StreamingReadContext.Default);

        // MaxCharactersInDocument enforced (single-chunk AND multi-chunk AND unterminated comment!)
        var smallQuota = new XmlSerializerOptions { MaxCharactersInDocument = 64 };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), smallQuota).AsTask());

        var multiChunkPipe = new Pipe();
        Task multiWriter = WriteChunkedAsync(multiChunkPipe.Writer, wire, chunkSize: 16);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(multiChunkPipe.Reader, smallQuota).AsTask());
        await multiChunkPipe.Reader.CompleteAsync();
        await multiWriter;

        byte[] hugeComment = Encoding.UTF8.GetBytes("<!--" + new string('a', 512) + "-->");
        var commentPipe = new Pipe();
        Task commentWriter = WriteChunkedAsync(commentPipe.Writer, hugeComment, chunkSize: 32);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(commentPipe.Reader, smallQuota).AsTask());
        await commentPipe.Reader.CompleteAsync();
        await commentWriter;

        // Single-attribute unbound prefix inside unmapped/skipped element must be rejected
        byte[] unboundSkipped = Encoding.UTF8.GetBytes("<StreamReadItem><Unknown bad:a=\"1\"/><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(unboundSkipped)).AsTask());

        // Scalar.Parse FormatException propagates unwrapped (not wrapped in XmlProcessingException)
        byte[] badScalar = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>not-an-int</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<FormatException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(badScalar)).AsTask());

        // PipeReader fast-path exception safety: throwing context leaves PipeReader cleanly usable/completable
        var throwingPipe = CompletedPipe(Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            S.DeserializeAsync<StreamReadItem>(throwingPipe, new ThrowingTryDeserializeContext()).AsTask());
        await throwingPipe.CompleteAsync();

        // MaxDepth enforced
        var shallow = new XmlSerializerOptions { MaxDepth = 2 };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), shallow).AsTask());

        // XML 1.1 rejected
        byte[] v11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(v11)).AsTask());

        // AllowDtd rejected before touching transport
        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(wire), dtdOpts).AsTask());

        // Pre-canceled token rejects before touching transport
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), cancellationToken: cts.Token).AsTask());

        // Trailing content rejected
        byte[] trailing = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem><Extra/>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(trailing)).AsTask());

        // Truncated document rejected
        byte[] truncated = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(truncated)).AsTask());

        // UTF-16LE BOM with <?xml version="1.0" encoding="utf-16"?> accepted
        byte[] utf16Valid = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><StreamReadItem><Sku>5</Sku><Name>u16</Name><Price>1</Price></StreamReadItem>")];
        var utf16Item = await S.DeserializeAsync<StreamReadItem>(CompletedPipe(utf16Valid));
        Assert.NotNull(utf16Item);
        Assert.Equal((5, "u16"), (utf16Item.Sku, utf16Item.Name));

        // UTF-16LE BOM with mismatched encoding="utf-8" rejected
        byte[] utf16Mismatch = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><StreamReadItem><Sku>5</Sku><Name>bad</Name><Price>1</Price></StreamReadItem>")];
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(utf16Mismatch)).AsTask());

        // UTF-16LE BOM with lone surrogate rejected strictly (never silently replaced with U+FFFD)
        byte[] utf16BadSurrogate = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<String>"), 0x00, 0xD8, .. Encoding.Unicode.GetBytes("</String>")];
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<string>(CompletedPipe(utf16BadSurrogate)).AsTask());
    }

    [Fact]
    public async Task Streaming_deserialize_handles_polymorphism_xml_text_when_reading_and_nullable_annotations()
    {
        // Root polymorphism with default discriminator namespace
        byte[] defaultPolyXml = S.SerializeToUtf8Bytes<StreamPolyBase>(new StreamPolyDerived { Name = "d1", Extra = 42 });
        var polyDefault = await S.DeserializeAsync<StreamPolyBase>(CompletedPipe(defaultPolyXml));
        var derivedDefault = Assert.IsType<StreamPolyDerived>(polyDefault);
        Assert.Equal(("d1", 42), (derivedDefault.Name, derivedDefault.Extra));

        // Root + nested polymorphism with xsi:type discriminator
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        byte[] xsiPolyXml = S.SerializeToUtf8Bytes(new StreamPolyHolder { Item = new StreamPolyDerived { Name = "n1", Extra = 7 } }, xsiOpts);
        var holder = await S.DeserializeAsync<StreamPolyHolder>(CompletedPipe(xsiPolyXml), xsiOpts);
        Assert.NotNull(holder);
        var nestedDerived = Assert.IsType<StreamPolyDerived>(holder.Item);
        Assert.Equal(("n1", 7), (nestedDerived.Name, nestedDerived.Extra));

        // xsi:nil="true" with discriminator rejected
        byte[] nilDisc = Encoding.UTF8.GetBytes(
            "<StreamPolyBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" xsi:type=\"StreamPolyDerived\" />");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamPolyBase>(CompletedPipe(nilDisc), xsiOpts).AsTask());

        // [XmlText] + [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] + RespectNullableAnnotations
        byte[] textXml = Encoding.UTF8.GetBytes("<StreamTextModel Kind=\"k1\">body &amp; text</StreamTextModel>");
        var textGot = await S.DeserializeAsync<StreamTextModel>(CompletedPipe(textXml));
        Assert.NotNull(textGot);
        Assert.Equal(("k1", "body & text"), (textGot.Kind, textGot.Body));

        byte[] ignoreReadXml = Encoding.UTF8.GetBytes("<StreamWhenReadingModel><Secret>ignored</Secret><Visible>kept</Visible></StreamWhenReadingModel>");
        var wrGot = await S.DeserializeAsync<StreamWhenReadingModel>(CompletedPipe(ignoreReadXml));
        Assert.NotNull(wrGot);
        Assert.Equal(("initial", "kept"), (wrGot.Secret, wrGot.Visible));

        byte[] nilNonNull = Encoding.UTF8.GetBytes(
            "<StreamWhenReadingModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Visible xsi:nil=\"true\" /></StreamWhenReadingModel>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamWhenReadingModel>(CompletedPipe(nilNonNull), new XmlSerializerOptions { RespectNullableAnnotations = true }).AsTask());
    }

    [Fact]
    public async Task Large_multi_hundred_kilobyte_document_streams_incrementally_over_PipeReader()
    {
        var large = CreateComplexEnvelope(2000);
        byte[] wire = S.SerializeToUtf8Bytes(large, StreamingReadContext.Default);
        Assert.True(wire.Length > 100 * 1024);

        // Use a small Pipe pause threshold (8 KiB) so the writer MUST yield to the reader incrementally!
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 8 * 1024, resumeWriterThreshold: 4 * 1024));
        Task producer = Task.Run(async () =>
        {
            await S.SerializeAsync(pipe.Writer, large, StreamingReadContext.Default);
            await pipe.Writer.CompleteAsync();
        });

        var got = await S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, StreamingReadContext.Default);
        await producer;
        AssertEnvelopeEqual(large, got);
    }

    private static PipeReader CompletedPipe(byte[] bytes)
    {
        var pipe = new Pipe();
        pipe.Writer.Write(bytes);
        pipe.Writer.Complete();
        return pipe.Reader;
    }

    private static async Task WriteChunkedAsync(PipeWriter writer, byte[] bytes, int chunkSize)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            int take = Math.Min(chunkSize, bytes.Length - offset);
            Memory<byte> mem = writer.GetMemory(take);
            bytes.AsSpan(offset, take).CopyTo(mem.Span);
            writer.Advance(take);
            offset += take;
            await writer.FlushAsync();
        }
        await writer.CompleteAsync();
    }

    private static StreamReadEnvelope CreateComplexEnvelope(int itemCount)
    {
        var items = new List<StreamReadItem>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            items.Add(new StreamReadItem
            {
                Sku = i + 1,
                Name = string.Create(CultureInfo.InvariantCulture, $"Item-{i}&Ω"),
                Price = 1.5 + i
            });
        }
        return new StreamReadEnvelope
        {
            Id = 77,
            Label = "Batch & Co",
            Active = true,
            Tags = ["alpha", "beta"],
            Items = items
        };
    }

    private static void AssertEnvelopeEqual(StreamReadEnvelope expected, StreamReadEnvelope? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Label, actual.Label);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Items.Count, actual.Items.Count);
        for (int i = 0; i < expected.Items.Count; i++)
        {
            Assert.Equal(expected.Items[i].Sku, actual.Items[i].Sku);
            Assert.Equal(expected.Items[i].Name, actual.Items[i].Name);
            Assert.Equal(expected.Items[i].Price, actual.Items[i].Price);
        }
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunk) : MemoryStream(data, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int take = Math.Min(buffer.Length, maxChunk);
            return base.ReadAsync(buffer[..take], cancellationToken);
        }
    }
}

public sealed class StreamReadItem
{
    public int Sku { get; set; }
    public string Name { get; set; } = "";
    public double Price { get; set; }
}

public sealed class StreamReadEnvelope
{
    [XmlAttribute("id")]
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public bool Active { get; set; }
    public string[] Tags { get; set; } = [];
    public List<StreamReadItem> Items { get; set; } = [];
}

[XmlRoot("StreamReadNsRoot", Namespace = "urn:test:ns")]
public sealed class StreamReadNsRoot : IXmlOnDeserializing, IXmlOnDeserialized
{
    [XmlAttribute("Code")]
    public string Code { get; set; } = "";
    [XmlElement("Title", Namespace = "urn:test:ns")]
    public string Title { get; set; } = "";
    [XmlElement("Optional", Namespace = "urn:test:ns")]
    public string? Optional { get; set; } = "default";
    [XmlElement("Map", Namespace = "urn:test:ns")]
    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal);
    [XmlIgnore]
    public List<string> Events { get; } = [];

    public void OnDeserializing() => Events.Add("deserializing");
    public void OnDeserialized() => Events.Add("deserialized");
}

public sealed class StreamReadRecord
{
    public StreamReadRecord(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public int Id { get; }
    public string Name { get; }
    public string? Extra { get; set; }
}

public sealed class StreamReadPopulate
{
    [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; } = [1, 2];
}

[XmlSerializable(typeof(StreamReadEnvelope))]
[XmlSerializable(typeof(StreamReadItem))]
public partial class StreamingReadContext : XmlSerializerContext;

[XmlInclude(typeof(StreamPolyDerived))]
public abstract class StreamPolyBase
{
    public string Name { get; set; } = "";
}

public sealed class StreamPolyDerived : StreamPolyBase
{
    public int Extra { get; set; }
}

public sealed class StreamPolyHolder
{
    public StreamPolyBase? Item { get; set; }
}

public sealed class StreamTextModel
{
    [XmlAttribute("Kind")]
    public string Kind { get; set; } = "";
    [XmlText]
    public string Body { get; set; } = "";
}

public sealed class StreamWhenReadingModel
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public string Secret { get; set; } = "initial";
    public string Visible { get; set; } = "";
}

internal sealed class ThrowingTryDeserializeContext : XmlSerializerContext
{
    public override XmlTypeInfo? GetTypeInfo(Type type) => StreamingReadContext.Default.GetTypeInfo(type);
    public override bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value) =>
        throw new InvalidOperationException("Simulated fast-path throw.");
}
