using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class SegmentedBinaryMessage
{
    public byte[]? Data { get; set; }
    public SegmentedBinaryText? Text { get; set; }
    public int Tail { get; set; }
}

public sealed class SegmentedBinaryText
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlText]
    public byte[] Data { get; set; } = [];
}

[XmlSerializable(typeof(SegmentedBinaryMessage))]
[XmlSerializable(typeof(SegmentedBinaryText))]
public sealed partial class SegmentedBinaryContext : XmlSerializerContext;

public sealed partial class WcfBclInteropContractsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(8191, 3)]
    [InlineData(8192, 31)]
    [InlineData(8193, 7)]
    [InlineData(16384, 8192)]
    [InlineData(1048576, 65535)]
    [InlineData(2097157, 4096)]
    public void Fragmented_binary_reads_preserve_owned_bytes_and_tail(int size, int fragment)
    {
        byte[] expected = Payload(size);
        string data = Convert.ToBase64String(expected);
        byte[] xml = Encoding.UTF8.GetBytes($"""
            <SegmentedBinaryMessage><Data>{data}</Data><Text id="sample">{data}</Text><Tail>73</Tail></SegmentedBinaryMessage>
            """);
        foreach (string mode in new[] { "generated", "reflection", "general" })
        {
            using var raw = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max);
            using var reader = new SegmentedReader(raw, fragment);
            SegmentedBinaryMessage value;
            if (string.Equals(mode, "generated", StringComparison.Ordinal))
            {
                Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
                Assert.True(SegmentedBinaryContext.Default.TryDeserialize(typeof(SegmentedBinaryMessage), reader, out object? obj));
                value = Assert.IsType<SegmentedBinaryMessage>(obj);
            }
            else if (string.Equals(mode, "reflection", StringComparison.Ordinal))
            {
                value = S.Deserialize<SegmentedBinaryMessage>(reader)!;
            }
            else
            {
                var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(SegmentedBinaryMessage))!;
                value = Assert.IsType<SegmentedBinaryMessage>(S.Deserialize(reader, new XmlSerializerOptions(), info));
            }
            Assert.Equal(73, value.Tail);
            Assert.Equal("sample", value.Text!.Id);
            Assert.True(expected.AsSpan().SequenceEqual(value.Data));
            Assert.True(expected.AsSpan().SequenceEqual(value.Text.Data));
            Assert.Equal(1, reader.ReadElementBase64Calls);
            if (size == 0) continue;
            Assert.True(reader.ReadContentBase64Calls >= 1);
            Assert.NotSame(value.Data, value.Text.Data);
            Assert.DoesNotContain(reader.Destinations, a => ReferenceEquals(a, value.Data));
            Assert.DoesNotContain(reader.Destinations, a => ReferenceEquals(a, value.Text.Data));
            Assert.InRange(reader.Largest, 8192, Math.Min(1024 * 1024, Math.Max(8192, size)));
            if (size == 8192) Assert.Contains(4096, reader.RentSizes);
        }
    }

    [Fact]
    public void General_binding_wraps_independent_byte_memory_and_handles_siblings()
    {
        byte[] expected = Payload(65537);
        string data = Convert.ToBase64String(expected);
        byte[] xml = Encoding.UTF8.GetBytes($"""
            <BinaryElementAndTextModel><ElemMem>{data}</ElemMem><ElemRom>{data}</ElemRom><ElemBytes>AQID</ElemBytes>
            <TextDoc id="mixed">AQID<Skip>unused</Skip>BAUG</TextDoc><EmptyTextDoc/><EmptyElemBytes/></BinaryElementAndTextModel>
            """);
        using var raw = XmlReader.Create(new MemoryStream(xml));
        using var reader = new SegmentedReader(raw, 13);
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(BinaryElementAndTextModel))!;
        var model = Assert.IsType<BinaryElementAndTextModel>(S.Deserialize(reader, new XmlSerializerOptions(), info));
        Assert.Equal(4, reader.ReadElementBase64Calls);
        Assert.True(model.ElemMem.Span.SequenceEqual(expected));
        model.ElemMem.Span[0] ^= 1;
        Assert.True(model.ElemRom.Span.SequenceEqual(expected));
        Assert.Equal(new byte[] { 1, 2, 3 }, model.ElemBytes);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, model.TextDoc!.Data);
        Assert.Empty(model.EmptyElemBytes!);
        Assert.Empty(model.EmptyTextDoc!.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fast_binary_reads_preserve_reader_faults_and_reject_invalid_input(bool text)
    {
        string prefix = Convert.ToBase64String(Payload(49152));
        using (var raw = XmlReader.Create(new StringReader("<R>" + prefix + "#</R>")))
        using (var bad = new SegmentedReader(raw, 67))
        {
            bad.MoveToContent();
            Assert.Throws<XmlException>(() => Read(bad, text));
        }

        foreach (int after in new[] { 0, 8192, 16384, 24576, 32768 })
        {
            using var raw = XmlReader.Create(new StringReader("<R>" + prefix + "</R>"));
            using var failure = new SegmentedReader(raw, 1024, after);
            failure.MoveToContent();
            Assert.Same(failure.Failure, Assert.Throws<IOException>(() => Read(failure, text)));
        }
        using var complete = XmlReader.Create(new StringReader("<R>" + prefix + "</R>"));
        using var next = new SegmentedReader(complete, 1024);
        next.MoveToContent();
        Assert.True(Read(next, text).AsSpan().SequenceEqual(Payload(49152)));
    }

    [Fact]
    public void Text_helper_resumes_after_a_skipped_child_and_consumes_only_its_element()
    {
        using var raw = XmlReader.Create(new StringReader("<Root><R>AQID<x/>BAUG</R><After/></Root>"));
        using var reader = new SegmentedReader(raw, 1);
        reader.MoveToContent();
        reader.ReadStartElement();
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, CoreXmlFastHelper.ReadTextElementBase64(reader));
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("After", reader.LocalName);
    }

    private static byte[] Read(CoreXmlReader reader, bool text) =>
        text ? CoreXmlFastHelper.ReadTextElementBase64(reader) : CoreXmlFastHelper.ReadElementBase64(reader);

    private static byte[] Payload(int size)
    {
        byte[] bytes = new byte[size];
        for (int i = 0; i < size; i++) bytes[i] = unchecked((byte)(i * 31 + 17));
        return bytes;
    }

    private sealed class SegmentedReader(XmlReader inner, int fragment, int failAt = -1)
        : BinaryCapableXmlReaderAdapter(inner)
    {
        private int _received;
        internal IOException Failure { get; } = new("injected read failure");
        internal HashSet<byte[]> Destinations { get; } = new(ReferenceEqualityComparer.Instance);
        internal HashSet<int> RentSizes { get; } = [];
        internal int Largest { get; private set; }

        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) =>
            ReadPart(buffer, index, count, element: true);

        public override int ReadContentAsBase64(byte[] buffer, int index, int count) =>
            ReadPart(buffer, index, count, element: false);

        private int ReadPart(byte[] buffer, int index, int count, bool element)
        {
            Destinations.Add(buffer);
            Largest = Math.Max(Largest, buffer.Length);
            RentSizes.Add(buffer.Length);
            if (_received == failAt) throw Failure;
            int n = element
                ? base.ReadElementContentAsBase64(buffer, index, Math.Min(count, fragment))
                : base.ReadContentAsBase64(buffer, index, Math.Min(count, fragment));
            _received += n;
            return n;
        }
    }
}
