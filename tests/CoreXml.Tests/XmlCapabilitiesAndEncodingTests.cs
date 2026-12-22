using System.Collections.Concurrent;
using System.Collections.Immutable;
using CoreXml.Serialization;
using System.Text;
using Xunit;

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

    [Fact]
    public void XmlSerializer_CanSerializeAndCanDeserialize_ProbeScalarsCollectionsModelsConvertersAndOptions()
    {
        Assert.True(XmlSerializer.CanSerialize(typeof(int)));
        Assert.True(XmlSerializer.CanSerialize(typeof(string)));
        Assert.True(XmlSerializer.CanSerialize(typeof(SimpleDto)));
        Assert.True(XmlSerializer.CanSerialize(typeof(List<int>)));
        Assert.True(XmlSerializer.CanSerialize(typeof(ImmutableArray<string>)));
        Assert.True(XmlSerializer.CanSerialize(typeof(Dictionary<string, int>)));
        Assert.True(XmlSerializer.CanDeserialize(typeof(SimpleDto)));
        Assert.True(XmlSerializer.CanDeserializeAsync(typeof(SimpleDto)));

        // Unsupported types
        Assert.False(XmlSerializer.CanSerialize((Type?)null));
        Assert.False(XmlSerializer.CanSerialize(typeof(void)));
        Assert.False(XmlSerializer.CanSerialize(typeof(int[,])));
        Assert.False(XmlSerializer.CanSerialize(typeof(Dictionary<int, string>)));
        Assert.False(XmlSerializer.CanSerialize(typeof(ObjectMemberDto)));
        Assert.False(XmlSerializer.CanDeserialize(typeof(AbstractDto)));
        Assert.False(XmlSerializer.CanDeserializeAsync(typeof(AbstractDto)));

        // Runtime type mismatch
        Assert.True(XmlSerializer.CanSerialize(typeof(int?), typeof(int)));
        Assert.True(XmlSerializer.CanSerialize(typeof(IList<int>), typeof(List<int>)));
        Assert.False(XmlSerializer.CanSerialize(typeof(ConcurrentQueue<int>), typeof(List<int>)));
        Assert.False(XmlSerializer.CanSerialize(typeof(SimpleDto), typeof(string)));

        // Converter & AllowDtd distinction between sync CanDeserialize and streaming CanDeserializeAsync
        var convOpts = new XmlSerializerOptions();
        convOpts.Converters.Add(new IntConverter());
        Assert.True(XmlSerializer.CanSerialize(typeof(int), convOpts));
        Assert.True(XmlSerializer.CanDeserialize(typeof(int), convOpts));
        Assert.False(XmlSerializer.CanDeserializeAsync(typeof(int), convOpts));

        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        Assert.True(XmlSerializer.CanDeserialize(typeof(SimpleDto), dtdOpts));
        Assert.False(XmlSerializer.CanDeserializeAsync(typeof(SimpleDto), dtdOpts));
    }

    [Fact]
    public void XmlName_IsValidNCName_DistinguishesFourthAndFifthEditions()
    {
        Assert.True(XmlName.IsValidNCName("Order"));
        Assert.True(XmlName.IsValidNCName("_item.1-2"));
        Assert.False(XmlName.IsValidNCName((string?)null));
        Assert.False(XmlName.IsValidNCName(string.Empty));
        Assert.False(XmlName.IsValidNCName("a:b"));
        Assert.False(XmlName.IsValidNCName("1invalid"));

        // U+037F is valid in XML 1.0 Fifth Edition but disallowed in Fourth Edition.
        Assert.True(XmlName.IsValidNCName("\u037F", Xml10Edition.Fifth));
        Assert.False(XmlName.IsValidNCName("\u037F", Xml10Edition.Fourth));
    }

    [Fact]
    public void XmlEncoding_DetectAndStrictCodecs_HandleUtf8Utf16Utf32AndWindows1252()
    {
        Assert.Equal(XmlDetectedEncoding.Utf8, XmlEncoding.DetectEncoding("<a/>"u8));
        Assert.Equal(XmlDetectedEncoding.Utf8WithBom, XmlEncoding.DetectEncoding([0xEF, 0xBB, 0xBF, (byte)'<']));
        Assert.Equal(XmlDetectedEncoding.Utf16LittleEndianWithBom, XmlEncoding.DetectEncoding([0xFF, 0xFE, 0x3C, 0x00]));
        Assert.Equal(XmlDetectedEncoding.Utf16BigEndianWithBom, XmlEncoding.DetectEncoding([0xFE, 0xFF, 0x00, 0x3C]));
        Assert.Equal(XmlDetectedEncoding.Utf16LittleEndian, XmlEncoding.DetectEncoding([0x3C, 0x00, 0x61, 0x00]));
        Assert.Equal(XmlDetectedEncoding.Utf16BigEndian, XmlEncoding.DetectEncoding([0x00, 0x3C, 0x00, 0x61]));
        Assert.Equal(XmlDetectedEncoding.Utf32LittleEndianWithBom, XmlEncoding.DetectEncoding([0xFF, 0xFE, 0x00, 0x00]));
        Assert.Equal(XmlDetectedEncoding.Utf32BigEndianWithBom, XmlEncoding.DetectEncoding([0x00, 0x00, 0xFE, 0xFF]));

        Assert.True(XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf16LittleEndian));
        Assert.True(XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf16BigEndianWithBom));
        Assert.False(XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf8));
        Assert.False(XmlEncoding.IsUtf16(XmlDetectedEncoding.Utf32LittleEndianWithBom));

        Assert.Equal(1252, XmlEncoding.Windows1252.CodePage);
        Assert.Equal(65001, XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).CodePage);
        Assert.Equal(1200, XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16LittleEndian).CodePage);
        Assert.Equal(1201, XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf16BigEndian).CodePage);
        Assert.Throws<NotSupportedException>(() => XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf32LittleEndianWithBom));
        Assert.Throws<NotSupportedException>(() => XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf32BigEndianWithBom));
    }

    [Fact]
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
        Assert.NotNull(roundTripped);
        Assert.Equal("Café €", roundTripped.Name);
    }

    [Fact]
    public void XmlScalarElement_ReaderAndWriterFastPaths_RoundTripAndValidate()
    {
        Assert.Throws<ArgumentNullException>(() => new XmlScalarElement(null!));
        Assert.Throws<ArgumentException>(() => new XmlScalarElement("bad:name"));

        var item = new XmlScalarElement("Item");
        var code = new XmlScalarElement("Code");
        Assert.Equal("<Item>"u8.ToArray(), item.StartTagUtf8.ToArray());
        Assert.Equal("</Item>"u8.ToArray(), item.EndTagUtf8.ToArray());

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(buffer))
        {
            Assert.Throws<ArgumentNullException>(() => writer.WriteScalarElement(null!, "x"u8));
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

        Assert.Equal("<Root><Item><Code>A&amp;1</Code></Item><Item><Code>B2</Code></Item></Root>",
            Encoding.UTF8.GetString(buffer.WrittenSpan));

        var reader = new Utf8XmlReader(buffer.WrittenSpan);
        Assert.True(reader.Read()); // <Root>
        Assert.True(reader.InElementContent);
        Assert.True(reader.Read()); // <Item>
        Assert.True(reader.InElementContent);
        Assert.True(reader.TryReadScalarElement(code, out ReadOnlySpan<byte> first, out bool firstEscaped));
        Assert.True(firstEscaped);
        Assert.Equal("A&amp;1", Encoding.UTF8.GetString(first));
        Assert.True(reader.TryMoveToSibling(item));
        Assert.True(reader.TryReadScalarElement(code, out ReadOnlySpan<byte> second, out bool secondEscaped));
        Assert.False(secondEscaped);
        Assert.Equal("B2", Encoding.UTF8.GetString(second));
        Assert.False(reader.TryMoveToSibling(item));
        Assert.True(reader.Read()); // </Item>
        Assert.True(reader.Read()); // </Root>
        Assert.False(reader.InElementContent);
        Assert.False(reader.Read());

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

        Assert.Equal("<ext url=\"http://example.org\"><status value=\"a&amp;b\"/></ext>",
            Encoding.UTF8.GetString(attrBuffer.WrittenSpan));
    }

    [Fact]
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
            Assert.Equal(expected.Count, written);
            Assert.Equal(expected.ToArray(), dst[..written]);

            // In-place compaction (destination == source)
            byte[] inPlace = (byte[])src.Clone();
            int inPlaceWritten = XmlEncoding.RemoveXmlWhitespace(inPlace, inPlace);
            Assert.Equal(expected.Count, inPlaceWritten);
            Assert.Equal(expected.ToArray(), inPlace[..inPlaceWritten]);

            // Left-shifted overlap (destination starts before source)
            byte[] leftBuf = new byte[len + 7];
            src.CopyTo(leftBuf, 7);
            int leftWritten = XmlEncoding.RemoveXmlWhitespace(leftBuf.AsSpan(7, len), leftBuf.AsSpan(0, len + 7));
            Assert.Equal(expected.Count, leftWritten);
            Assert.Equal(expected.ToArray(), leftBuf[..leftWritten]);
        }

        // Undersized destination must fail closed.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            XmlEncoding.RemoveXmlWhitespace("ABCD"u8, new byte[3]));

        // Right-shifted overlap (destination starts after source) must fail closed.
        byte[] overlap = new byte[32];
        Assert.Throws<ArgumentException>(() =>
            XmlEncoding.RemoveXmlWhitespace(overlap.AsSpan(0, 16), overlap.AsSpan(1, 16)));
    }
}
