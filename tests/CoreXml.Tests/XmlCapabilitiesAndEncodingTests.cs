using System.Collections.Concurrent;
using System.Collections.Immutable;
using CoreXml.Serialization;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlCapabilitiesAndEncodingTests
{
    public sealed class SimpleDto
    {
        public string? Name { get; set; }
    }

    public abstract class AbstractDto
    {
        public string? Name { get; set; }
    }

    public sealed class ObjectMemberDto
    {
        public object? Payload { get; set; }
    }

    private sealed class IntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => int.Parse(reader.ReadElementContentAsString(), System.Globalization.CultureInfo.InvariantCulture);
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
    public void XmlSerializer_CanSerializeAndCanDeserialize_ProbeScalarsCollectionsModelsConvertersAndOptions()
    {
        XmlSerializer.CanSerialize(typeof(int)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(string)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(SimpleDto)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(List<int>)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(ImmutableArray<string>)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(Dictionary<string, int>)).ShouldBeTrue();
        XmlSerializer.CanDeserialize(typeof(SimpleDto)).ShouldBeTrue();
        XmlSerializer.CanDeserializeAsync(typeof(SimpleDto)).ShouldBeTrue();

        // Unsupported types
        XmlSerializer.CanSerialize((Type?)null).ShouldBeFalse();
        XmlSerializer.CanSerialize(typeof(void)).ShouldBeFalse();
        XmlSerializer.CanSerialize(typeof(int[,])).ShouldBeFalse();
        XmlSerializer.CanSerialize(typeof(Dictionary<int, string>)).ShouldBeFalse();
        XmlSerializer.CanSerialize(typeof(ObjectMemberDto)).ShouldBeFalse();
        XmlSerializer.CanDeserialize(typeof(AbstractDto)).ShouldBeFalse();
        XmlSerializer.CanDeserializeAsync(typeof(AbstractDto)).ShouldBeFalse();

        // Runtime type mismatch
        XmlSerializer.CanSerialize(typeof(int?), typeof(int)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(IList<int>), typeof(List<int>)).ShouldBeTrue();
        XmlSerializer.CanSerialize(typeof(ConcurrentQueue<int>), typeof(List<int>)).ShouldBeFalse();
        XmlSerializer.CanSerialize(typeof(SimpleDto), typeof(string)).ShouldBeFalse();

        // Converter & AllowDtd distinction between sync CanDeserialize and streaming CanDeserializeAsync
        var convOpts = new XmlSerializerOptions();
        convOpts.Converters.Add(new IntConverter());
        XmlSerializer.CanSerialize(typeof(int), convOpts).ShouldBeTrue();
        XmlSerializer.CanDeserialize(typeof(int), convOpts).ShouldBeTrue();
        XmlSerializer.CanDeserializeAsync(typeof(int), convOpts).ShouldBeFalse();

        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        XmlSerializer.CanDeserialize(typeof(SimpleDto), dtdOpts).ShouldBeTrue();
        XmlSerializer.CanDeserializeAsync(typeof(SimpleDto), dtdOpts).ShouldBeFalse();
    }

    [Test]
    public void XmlName_IsValidNCName_DistinguishesFourthAndFifthEditions()
    {
        XmlName.IsValidNCName("Order").ShouldBeTrue();
        XmlName.IsValidNCName("_item.1-2").ShouldBeTrue();
        XmlName.IsValidNCName((string?)null).ShouldBeFalse();
        XmlName.IsValidNCName(string.Empty).ShouldBeFalse();
        XmlName.IsValidNCName("a:b").ShouldBeFalse();
        XmlName.IsValidNCName("1invalid").ShouldBeFalse();

        // U+037F is valid in XML 1.0 Fifth Edition but disallowed in Fourth Edition.
        XmlName.IsValidNCName("\u037F", Xml10Edition.Fifth).ShouldBeTrue();
        XmlName.IsValidNCName("\u037F", Xml10Edition.Fourth).ShouldBeFalse();
    }

    [Test]
    public void XmlEncoding_DetectAndStrictCodecs_HandleUtf8Utf16Utf32AndWindows1252()
    {
        XmlEncoding.DetectEncoding("<a/>"u8).ShouldBe(XmlDetectedEncoding.Utf8);
        XmlEncoding.DetectEncoding([0xEF, 0xBB, 0xBF, (byte)'<']).ShouldBe(XmlDetectedEncoding.Utf8WithBom);
        XmlEncoding.DetectEncoding([0xFF, 0xFE, 0x3C, 0x00]).ShouldBe(XmlDetectedEncoding.Utf16LittleEndianWithBom);
        XmlEncoding.DetectEncoding([0xFE, 0xFF, 0x00, 0x3C]).ShouldBe(XmlDetectedEncoding.Utf16BigEndianWithBom);
        XmlEncoding.DetectEncoding([0x3C, 0x00, 0x61, 0x00]).ShouldBe(XmlDetectedEncoding.Utf16LittleEndian);
        XmlEncoding.DetectEncoding([0x00, 0x3C, 0x00, 0x61]).ShouldBe(XmlDetectedEncoding.Utf16BigEndian);
        XmlEncoding.DetectEncoding([0xFF, 0xFE, 0x00, 0x00]).ShouldBe(XmlDetectedEncoding.Utf32LittleEndianWithBom);
        XmlEncoding.DetectEncoding([0x00, 0x00, 0xFE, 0xFF]).ShouldBe(XmlDetectedEncoding.Utf32BigEndianWithBom);

        XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf16LittleEndian).ShouldBeTrue();
        XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf16BigEndianWithBom).ShouldBeTrue();
        XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf8).ShouldBeFalse();
        XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf32LittleEndianWithBom).ShouldBeFalse();

        XmlEncoding.Windows1252.CodePage.ShouldBe(1252);
        XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).CodePage.ShouldBe(65001);
        XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16LittleEndian).CodePage.ShouldBe(1200);
        XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16BigEndian).CodePage.ShouldBe(1201);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf32LittleEndianWithBom));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf32BigEndianWithBom));
    }

    [Test]
    public async Task XmlEncoding_TranscodingStreams_RoundTripSyncAndAsync()
    {
        var dto = new SimpleDto { Name = "Café €" };
        using var wire = new MemoryStream();
        using (XmlTranscodingWriteStream writer = XmlEncoding.CreateTranscodingWriteStream(
                   wire, XmlEncoding.Windows1252, emitPreamble: false, synchronous: true))
        {
            XmlSerializer.Serialize(writer, dto);
            writer.Finish();
        }

        wire.Position = 0;
        using Stream reader = XmlEncoding.CreateTranscodingReadStream(wire, XmlEncoding.Windows1252, isTransportEncoding: true);
        SimpleDto? roundTripped = await XmlSerializer.DeserializeAsync<SimpleDto>(reader);
        roundTripped.ShouldNotBeNull();
        roundTripped.Name.ShouldBe("Café €");
    }

    [Test]
    public void XmlScalarElement_ReaderAndWriterFastPaths_RoundTripAndValidate()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlScalarElement(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlScalarElement("bad:name"));

        var item = new XmlScalarElement("Item");
        var code = new XmlScalarElement("Code");
        item.StartTagUtf8.ToArray().ShouldBe("<Item>"u8.ToArray());
        item.EndTagUtf8.ToArray().ShouldBe("</Item>"u8.ToArray());

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(buffer))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => writer.WriteScalarElement(null!, "x"u8));
            writer.StartElement("Root");
            writer.StartElement("Item");
            writer.WriteScalarElement(code, "A&1"u8);
            writer.EndElement();
            writer.StartElement("Item");
            writer.WriteScalarElement(code, "B2"u8);
            writer.EndElement();
            writer.EndElement();
            writer.Complete();
        }

        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldBe("<Root><Item><Code>A&amp;1</Code></Item><Item><Code>B2</Code></Item></Root>");

        var reader = new Utf8XmlReader(buffer.WrittenSpan);
        reader.Read().ShouldBeTrue(); // <Root>
        reader.InElementContent.ShouldBeTrue();
        reader.Read().ShouldBeTrue(); // <Item>
        reader.InElementContent.ShouldBeTrue();
        reader.TryReadScalarElement(code, out ReadOnlySpan<byte> first, out bool firstEscaped).ShouldBeTrue();
        firstEscaped.ShouldBeTrue();
        Encoding.UTF8.GetString(first).ShouldBe("A&amp;1");
        reader.TryMoveToSibling(item).ShouldBeTrue();
        reader.TryReadScalarElement(code, out ReadOnlySpan<byte> second, out bool secondEscaped).ShouldBeTrue();
        secondEscaped.ShouldBeFalse();
        Encoding.UTF8.GetString(second).ShouldBe("B2");
        reader.TryMoveToSibling(item).ShouldBeFalse();
        reader.Read().ShouldBeTrue(); // </Item>
        reader.Read().ShouldBeTrue(); // </Root>
        reader.InElementContent.ShouldBeFalse();
        reader.Read().ShouldBeFalse();

        var attrBuffer = new System.Buffers.ArrayBufferWriter<byte>();
        XmlEncodedText urlAttr = XmlEncodedText.EncodeName("url");
        XmlEncodedText statusElem = XmlEncodedText.EncodeName("status");
        XmlEncodedText valueAttr = XmlEncodedText.EncodeName("value");
        using (var writer = new Utf8XmlWriter(attrBuffer))
        {
            writer.StartElement("ext");
            writer.FinishStartAttributeUtf8(urlAttr, "http://example.org"u8);
            writer.WriteAttributeElement(statusElem, valueAttr, "a&b"u8);
            writer.EndElement();
            writer.Complete();
        }

        Encoding.UTF8.GetString(attrBuffer.WrittenSpan).ShouldBe("<ext url=\"http://example.org\"><status value=\"a&amp;b\"/></ext>");
    }

    [Test]
    public void XmlEncoding_RemoveXmlWhitespace_CompactsAllLengthsAndEnforcesOverlapContracts()
    {
        var rng = new Random(2202);
        byte[] ws = [(byte)' ', (byte)'\t', (byte)'\r', (byte)'\n'];

        for (int len = 0; len <= 195; len++)
        {
            byte[] src = new byte[len];
            var expected = new List<byte>(len);
            for (int i = 0; i < len; i++)
            {
                int pick = rng.Next(8);
                byte b = pick switch
                {
                    0 => ws[0],
                    1 => ws[1],
                    2 => ws[2],
                    3 => ws[3],
                    4 => (byte)'\v', // non-XML control: must NOT be stripped
                    5 => (byte)'\f', // non-XML control: must NOT be stripped
                    _ => (byte)('A' + (i % 26)),
                };
                src[i] = b;
                if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                    expected.Add(b);
            }

            // Separate buffer
            byte[] dst = new byte[len];
            int written = XmlEncoding.RemoveXmlWhitespace(src, dst);
            written.ShouldBe(expected.Count);
            dst[..written].ShouldBe(expected.ToArray());

            // In-place compaction (destination == source)
            byte[] inPlace = (byte[])src.Clone();
            int inPlaceWritten = XmlEncoding.RemoveXmlWhitespace(inPlace, inPlace);
            inPlaceWritten.ShouldBe(expected.Count);
            inPlace[..inPlaceWritten].ShouldBe(expected.ToArray());

            // Left-shifted overlap (destination starts before source)
            byte[] leftBuf = new byte[len + 7];
            src.CopyTo(leftBuf, 7);
            int leftWritten = XmlEncoding.RemoveXmlWhitespace(leftBuf.AsSpan(7, len), leftBuf.AsSpan(0, len + 7));
            leftWritten.ShouldBe(expected.Count);
            leftBuf[..leftWritten].ShouldBe(expected.ToArray());
        }

        // Undersized destination must fail closed.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            XmlEncoding.RemoveXmlWhitespace("ABCD"u8, new byte[3]));

        // Right-shifted overlap (destination starts after source) must fail closed.
        byte[] overlap = new byte[32];
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            XmlEncoding.RemoveXmlWhitespace(overlap.AsSpan(0, 16), overlap.AsSpan(1, 16)));
    }
}
