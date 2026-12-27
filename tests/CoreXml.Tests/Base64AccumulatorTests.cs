using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(0,1)]
    [TestCase(1,1)]
    [TestCase(8191,3)]
    [TestCase(8192,31)]
    [TestCase(8193,7)]
    [TestCase(16384,8192)]
    [TestCase(1048576,65535)]
    [TestCase(2097157,4096)]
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
                reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                (SegmentedBinaryContext.Default.TryDeserialize(typeof(SegmentedBinaryMessage), reader, out object? obj)).ShouldBeTrue();
                value = obj.ShouldBeOfType<SegmentedBinaryMessage>();
            }
            else if (string.Equals(mode, "reflection", StringComparison.Ordinal))
            {
                value = S.Deserialize<SegmentedBinaryMessage>(reader)!;
            }
            else
            {
                var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(SegmentedBinaryMessage))!;
                value = S.Deserialize(reader, new XmlSerializerOptions(), info).ShouldBeOfType<SegmentedBinaryMessage>();
            }
            value.Tail.ShouldBe(73);
            value.Text!.Id.ShouldBe("sample");
            expected.AsSpan().SequenceEqual(value.Data).ShouldBeTrue();
            expected.AsSpan().SequenceEqual(value.Text.Data).ShouldBeTrue();
            reader.ReadElementBase64Calls.ShouldBe(1);
            if (size == 0) continue;
            (reader.ReadContentBase64Calls >= 1).ShouldBeTrue();
            value.Text.Data.ShouldNotBeSameAs(value.Data);
            reader.Destinations.Any(a => ReferenceEquals(a, value.Data)).ShouldBeFalse();
            reader.Destinations.Any(a => ReferenceEquals(a, value.Text.Data)).ShouldBeFalse();
            reader.Largest.ShouldBeInRange(8192,Math.Min(1024 * 1024, Math.Max(8192, size)));
            if (size == 8192) reader.RentSizes.ShouldContain(4096);
        }
    }

    [Test]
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
        var model = S.Deserialize(reader, new XmlSerializerOptions(), info).ShouldBeOfType<BinaryElementAndTextModel>();
        reader.ReadElementBase64Calls.ShouldBe(4);
        model.ElemMem.Span.SequenceEqual(expected).ShouldBeTrue();
        model.ElemMem.Span[0] ^= 1;
        model.ElemRom.Span.SequenceEqual(expected).ShouldBeTrue();
        model.ElemBytes.ShouldBe(new byte[] { 1, 2, 3 });
        model.TextDoc!.Data.ShouldBe(new byte[] { 1, 2, 3, 4, 5, 6 });
        (model.EmptyElemBytes!).ShouldBeEmpty();
        model.EmptyTextDoc!.Data.ShouldBeEmpty();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Fast_binary_reads_preserve_reader_faults_and_reject_invalid_input(bool text)
    {
        string prefix = Convert.ToBase64String(Payload(49152));
        using (var raw = XmlReader.Create(new StringReader("<R>" + prefix + "#</R>")))
        using (var bad = new SegmentedReader(raw, 67))
        {
            bad.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => Read(bad, text));
        }

        foreach (int after in new[] { 0, 8192, 16384, 24576, 32768 })
        {
            using var raw = XmlReader.Create(new StringReader("<R>" + prefix + "</R>"));
            using var failure = new SegmentedReader(raw, 1024, after);
            failure.MoveToContent();
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => Read(failure, text)).ShouldBeSameAs(failure.Failure);
        }
        using var complete = XmlReader.Create(new StringReader("<R>" + prefix + "</R>"));
        using var next = new SegmentedReader(complete, 1024);
        next.MoveToContent();
        Read(next, text).AsSpan().SequenceEqual(Payload(49152)).ShouldBeTrue();
    }

    [Test]
    public void Text_helper_resumes_after_a_skipped_child_and_consumes_only_its_element()
    {
        using var raw = XmlReader.Create(new StringReader("<Root><R>AQID<x/>BAUG</R><After/></Root>"));
        using var reader = new SegmentedReader(raw, 1);
        reader.MoveToContent();
        reader.ReadStartElement();
        CoreXmlFastHelper.ReadTextElementBase64(reader).ShouldBe(new byte[] { 1, 2, 3, 4, 5, 6 });
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        reader.LocalName.ShouldBe("After");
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
