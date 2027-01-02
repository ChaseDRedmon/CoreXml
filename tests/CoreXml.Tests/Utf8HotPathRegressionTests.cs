using System.Buffers;
using System.Text;
using CoreXml.Internal;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class Utf8HotPathRegressionTests
{
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    private sealed class RecordingBufferWriter : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _inner = new();
        public List<int> RequestedSizes { get; } = [];
        public int CallCount { get; private set; }
        public ReadOnlyMemory<byte> WrittenMemory => _inner.WrittenMemory;

        public void Advance(int count) => _inner.Advance(count);

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            RequestedSizes.Add(sizeHint);
            CallCount++;
            return _inner.GetMemory(sizeHint);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            RequestedSizes.Add(sizeHint);
            CallCount++;
            return _inner.GetSpan(sizeHint);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TextUtf8_FastAndSlowPaths_MatchXml10AndXml11Semantics(bool bufferedOutput)
    {
        // Plain ASCII, valid non-ASCII unescaped UTF-8, escaped chars, CR, and > 1024-byte multibyte boundary
        var sink = new RecordingBufferWriter();
        var opts = new XmlWriterOptions { BufferedOutput = bufferedOutput };
        using var writer = new Utf8XmlWriter(sink, opts);
        writer.StartElement("root");
        writer.TextUtf8("plain \t\n ascii"u8);
        writer.TextUtf8("Ω😀"u8);
        writer.TextUtf8("a&b<c>d\re"u8);

        // Build > 1024-byte unescaped UTF-8 with a 4-byte emoji straddling byte index 1024
        byte[] longUtf8 = [.. new byte[1022], .. "😀"u8, .. new byte[30]];
        longUtf8.AsSpan(0, 1022).Fill((byte)'x');
        longUtf8.AsSpan(1026, 30).Fill((byte)'y');
        writer.TextUtf8(longUtf8);

        writer.EndElement();
        writer.Complete();

        string xml = s_utf8.GetString(sink.WrittenMemory.Span);
        string expectedLong = new string('x', 1022) + "😀" + new string('y', 30);
        xml.ShouldBe($"<root>plain \t\n asciiΩ😀a&amp;b&lt;c&gt;d&#xD;e{expectedLong}</root>");

        if (!bufferedOutput)
        {
            // Verify unescaped >1024-byte TextUtf8 stayed bounded to <= 1024 byte GetSpan requests
            foreach (int req in sink.RequestedSizes)
                req.ShouldBeLessThanOrEqualTo(1024);
        }

        // ']]' followed by WriteRawUtf8(">") must still reject ']]>' breakout
        var breakoutSink = new ArrayBufferWriter<byte>();
        using var breakoutWriter = new Utf8XmlWriter(breakoutSink, opts);
        breakoutWriter.StartElement("root");
        breakoutWriter.TextUtf8("abc]]"u8);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => breakoutWriter.WriteRawUtf8(">"u8));

        // MaxDocumentBytes quota rejects before CloseStart() seals a pending start tag
        var quotaSink = new ArrayBufferWriter<byte>();
        var quotaOpts = new XmlWriterOptions { MaxDocumentBytes = 8, BufferedOutput = bufferedOutput };
        using var quotaWriter = new Utf8XmlWriter(quotaSink, quotaOpts);
        quotaWriter.StartElement("root");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => quotaWriter.TextUtf8("12345678"u8))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        if (bufferedOutput)
            quotaSink.WrittenSpan.IsEmpty.ShouldBeTrue();
        else
            s_utf8.GetString(quotaSink.WrittenSpan).ShouldBe("<root");

        // Invalid XML 1.0 controls and invalid UTF-8 rejected
        byte[][] invalidSamples =
        [
            [0x00],
            [0x08],
            [0x0B],
            [0x1F],
            s_utf8.GetBytes("\uFFFE"),
            s_utf8.GetBytes("\uFFFF"),
            [0xC0, 0xAF],
            [0xE2, 0x82]
        ];
        foreach (byte[] bad in invalidSamples)
        {
            var errSink = new ArrayBufferWriter<byte>();
            using var errWriter = new Utf8XmlWriter(errSink, opts);
            errWriter.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => errWriter.TextUtf8(bad));
        }

        // XML 1.1 restricted chars + NEL (U+0085) + LS (U+2028) use numeric character references
        var v11Sink = new ArrayBufferWriter<byte>();
        var v11Opts = new XmlWriterOptions { XmlVersion = XmlVersion.Xml11, BufferedOutput = bufferedOutput };
        using var v11Writer = new Utf8XmlWriter(v11Sink, v11Opts);
        v11Writer.StartElement("r");
        v11Writer.TextUtf8([0x01, 0x1F, 0xC2, 0x85, 0xE2, 0x80, 0xA8]);
        v11Writer.EndElement();
        v11Writer.Complete();
        s_utf8.GetString(v11Sink.WrittenSpan).ShouldBe("<r>&#x1;&#x1F;&#x85;&#x2028;</r>");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Attributes_PlainAsciiFastPathEscapedFallbackDuplicatesAndPrecedence(bool bufferedOutput)
    {
        var opts = new XmlWriterOptions { BufferedOutput = bufferedOutput };
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, opts);
        writer.StartElement("r");
        writer.Attribute("a0", "plain");
        writer.Attribute("a1", "");
        writer.Attribute("a2", "esc&<>\r\n\t\"");
        writer.Attribute(XmlEncodedText.EncodeName("a3"), "pre");
        writer.Attribute(XmlEncodedText.EncodeName("a4"), "pre&esc");
        writer.AttributeUtf8("a5", "utf8plain"u8);
        writer.AttributeUtf8("a6", "utf8Ω&esc"u8);
        writer.Attribute("a7", "spill-7");
        writer.Attribute("a8", "spill-8");
        writer.Attribute("a9", "spill-9");
        writer.EndElement();
        writer.Complete();
        s_utf8.GetString(sink.WrittenSpan).ShouldBe(
            "<r a0=\"plain\" a1=\"\" a2=\"esc&amp;&lt;&gt;&#xD;&#xA;&#x9;&quot;\" a3=\"pre\" a4=\"pre&amp;esc\" " +
            "a5=\"utf8plain\" a6=\"utf8Ω&amp;esc\" a7=\"spill-7\" a8=\"spill-8\" a9=\"spill-9\"/>");

        // Duplicate detection at count == 10 (after small->HashSet spill at 8)
        var dup10Sink = new ArrayBufferWriter<byte>();
        using var dup10Writer = new Utf8XmlWriter(dup10Sink, opts);
        dup10Writer.StartElement("r");
        for (int i = 0; i < 10; i++)
            dup10Writer.Attribute($"a{i}", $"v{i}");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => dup10Writer.Attribute("a0", "dup"));

        // Duplicate detection at count == 1
        var dupSink = new ArrayBufferWriter<byte>();
        using var dupWriter = new Utf8XmlWriter(dupSink, opts);
        dupWriter.StartElement("r");
        dupWriter.Attribute("id", "1");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => dupWriter.Attribute("id", "2"));

        // MaxAttributes quota enforcement
        var maxAttrSink = new ArrayBufferWriter<byte>();
        using var maxAttrWriter = new Utf8XmlWriter(maxAttrSink, new XmlWriterOptions { MaxAttributes = 1, BufferedOutput = bufferedOutput });
        maxAttrWriter.StartElement("r");
        maxAttrWriter.Attribute("id", "1");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => maxAttrWriter.Attribute("other", "2"))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Invalid character error MUST precede duplicate & quota errors
        var precSink = new ArrayBufferWriter<byte>();
        using var precWriter = new Utf8XmlWriter(precSink, new XmlWriterOptions { MaxAttributes = 1, BufferedOutput = bufferedOutput });
        precWriter.StartElement("r");
        precWriter.Attribute("id", "1");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => precWriter.Attribute("id", "bad\0val"));
    }

    [Test]
    public void RvaAsciiTables_MatchReferenceLogicByteForByte()
    {
        for (int c = 0; c < 128; c++)
        {
            // FastXmlEscape.KindFor
            byte expectedEscapeKind = c switch
            {
                '&' => 1,
                '<' => 2,
                '>' => 3,
                '\r' => 4,
                '"' => 5,
                '\n' => 6,
                '\t' => 7,
                _ => 0
            };
            FastXmlEscape.KindFor((char)c).ShouldBe(expectedEscapeKind, $"FastXmlEscape.KindFor({c})");

            // XmlNameCharacters ASCII start & character tables
            bool expectedStart = (c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || c is ':' or '_';
            bool expectedChar = expectedStart || (c is >= '0' and <= '9') || c is '-' or '.';
            XmlNameCharacters.IsAsciiStartByte((byte)c).ShouldBe(expectedStart, $"IsAsciiStartByte({c})");
            XmlNameCharacters.IsAsciiCharacterByte((byte)c).ShouldBe(expectedChar, $"IsAsciiCharacterByte({c})");
            XmlNameCharacters.IsAsciiNcNameStartByte((byte)c).ShouldBe(expectedStart && c != ':', $"IsAsciiNcNameStartByte({c})");
            XmlNameCharacters.IsAsciiNcNameCharacterByte((byte)c).ShouldBe(expectedChar && c != ':', $"IsAsciiNcNameCharacterByte({c})");
            XmlNameCharacters.IsStart(c, fourthEdition: false).ShouldBe(expectedStart, $"IsStart({c}, 5e)");
            XmlNameCharacters.IsStart(c, fourthEdition: true).ShouldBe(expectedStart, $"IsStart({c}, 4e)");
            XmlNameCharacters.IsCharacter(c, fourthEdition: false).ShouldBe(expectedChar, $"IsCharacter({c}, 5e)");
            XmlNameCharacters.IsCharacter(c, fourthEdition: true).ShouldBe(expectedChar, $"IsCharacter({c}, 4e)");

            // Utf8XmlWriter.AsciiCharKind exercised through Attribute / Text character validation & escaping
            bool expectedValidXml10 = c is '\t' or '\n' or '\r' || c >= 0x20;
            var sink = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink);
            writer.StartElement("r");
            if (expectedValidXml10)
            {
                writer.Attribute("a", ((char)c).ToString());
                writer.EndElement();
                writer.Complete();
                string expectedAttr = c switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '\r' => "&#xD;",
                    '"' => "&quot;",
                    '\n' => "&#xA;",
                    '\t' => "&#x9;",
                    _ => ((char)c).ToString()
                };
                s_utf8.GetString(sink.WrittenSpan).ShouldBe($"<r a=\"{expectedAttr}\"/>", $"Attribute char {c}");
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.Attribute("a", ((char)c).ToString()));
            }
        }
    }
}
