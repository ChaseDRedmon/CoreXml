using System.Buffers;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlEncodingSharedHelpersTests
{
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        private Segment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public static ReadOnlySequence<byte> Create(params byte[][] chunks)
        {
            if (chunks.Length == 0)
                return ReadOnlySequence<byte>.Empty;

            Segment first = new(chunks[0]);
            Segment current = first;
            for (int i = 1; i < chunks.Length; i++)
            {
                var next = new Segment(chunks[i]);
                current.SetNext(next, current.RunningIndex + current.Memory.Length);
                current = next;
            }

            return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
        }

        private void SetNext(Segment next, long runningIndex)
        {
            Next = next;
            next.RunningIndex = runningIndex;
        }
    }

    [TestCase(XmlDetectedEncoding.Utf8, 0)]
    [TestCase(XmlDetectedEncoding.Utf8WithBom, 3)]
    [TestCase(XmlDetectedEncoding.Utf16LittleEndian, 0)]
    [TestCase(XmlDetectedEncoding.Utf16LittleEndianWithBom, 2)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndian, 0)]
    [TestCase(XmlDetectedEncoding.Utf16BigEndianWithBom, 2)]
    [TestCase(XmlDetectedEncoding.Utf32LittleEndianWithBom, 4)]
    [TestCase(XmlDetectedEncoding.Utf32BigEndianWithBom, 4)]
    [TestCase(XmlDetectedEncoding.Utf32LittleEndian, 0)]
    [TestCase(XmlDetectedEncoding.Utf32BigEndian, 0)]
    public void GetPreambleLength_ReturnsExpectedLengthForAllValues(XmlDetectedEncoding encoding, int expected)
    {
        XmlEncoding.GetPreambleLength(encoding).ShouldBe(expected);
    }

    [Test]
    public void GetPreambleLength_ThrowsForUndefinedEnumValue()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            _ = XmlEncoding.GetPreambleLength((XmlDetectedEncoding)999));
    }

    [Test]
    public void IsEbcdicXmlDeclaration_DetectsSignatureAccurately()
    {
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C, 0x6F, 0xA7, 0x94]).ShouldBeTrue();
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C, 0x6F, 0xA7, 0x94, 0x93, 0x40]).ShouldBeTrue();

        XmlEncoding.IsEbcdicXmlDeclaration([]).ShouldBeFalse();
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C]).ShouldBeFalse();
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C, 0x6F]).ShouldBeFalse();
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C, 0x6F, 0xA7]).ShouldBeFalse();
        XmlEncoding.IsEbcdicXmlDeclaration([0x4C, 0x6F, 0xA7, 0x95]).ShouldBeFalse();
        XmlEncoding.IsEbcdicXmlDeclaration("<?xml version=\"1.0\"?>"u8).ShouldBeFalse();
    }

    [Test]
    public void ValidateUtf16Declaration_ValidatesBomEndiannessAndMismatchedDeclarations()
    {
        // Valid BOM and BOM-less combinations.
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16", "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16le", "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndianWithBom, [], "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndianWithBom, "UTF-16", "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndianWithBom, "UTF-16BE", "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndianWithBom, [], "<?xml version=\"1.0\"?><r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndian, "utf-16le", "<r/>"u8);
        XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndian, "utf-16be", "<r/>"u8);

        // Non-UTF-16 detected encoding throws ArgumentException.
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf8, [], "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf32LittleEndianWithBom, [], "<r/>"u8));

        // Generic UTF-16 without BOM throws FormatException.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndian, "utf-16", "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndian, "UTF-16", "<r/>"u8));

        // Endianness mismatch throws NotSupportedException.
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16be", "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndian, "UTF-16BE", "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndianWithBom, "utf-16le", "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndian, "UTF-16LE", "<r/>"u8));

        // Non-UTF-16 originalDeclaredEncoding values fail closed (allowlist) without echoing the wire token.
        foreach (XmlDetectedEncoding variant in new[]
        {
            XmlDetectedEncoding.Utf16LittleEndianWithBom,
            XmlDetectedEncoding.Utf16LittleEndian,
            XmlDetectedEncoding.Utf16BigEndianWithBom,
            XmlDetectedEncoding.Utf16BigEndian,
        })
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                XmlEncoding.ValidateUtf16Declaration(variant, "utf-8", "<r/>"u8));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                XmlEncoding.ValidateUtf16Declaration(variant, "iso-8859-1", "<r/>"u8));
            NotSupportedException canaryEx = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                XmlEncoding.ValidateUtf16Declaration(variant, "PHI-CANARY-ORIG-999", "<r/>"u8));
            canaryEx.Message.ShouldNotContain("PHI-CANARY-ORIG-999");
        }

        // Unrewritten non-UTF-16 encoding declaration throws NotSupportedException without echoing the wire token.
        NotSupportedException mismatchedEx = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            XmlEncoding.ValidateUtf16Declaration(
                XmlDetectedEncoding.Utf16LittleEndianWithBom,
                [],
                "<?xml version=\"1.0\" encoding=\"PHI-CANARY-ENCODING-999\"?><r/>"u8));
        mismatchedEx.Message.ShouldNotContain("PHI-CANARY-ENCODING-999");

        // Unterminated or >4096-byte XML declaration throws FormatException.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(
                XmlDetectedEncoding.Utf16LittleEndianWithBom,
                [],
                "<?xml version=\"1.0\" encoding=\"utf-8\""u8));
        byte[] oversizedDecl = Encoding.ASCII.GetBytes("<?xml " + new string(' ', 4100) + "version=\"1.0\"?><r/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndianWithBom, [], oversizedDecl));

        // BOM-less without explicit encoding declaration throws FormatException.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16LittleEndian, [], "<r/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlEncoding.ValidateUtf16Declaration(XmlDetectedEncoding.Utf16BigEndian, [], "<?xml version=\"1.0\"?><r/>"u8));
    }

    [TestCase("<?xml version=\"1.0\"?><r/>", true, "1.0")]
    [TestCase("<?xml version='1.1' encoding='utf-8'?><r/>", true, "1.1")]
    [TestCase("<?xml  \t\r\n version \t = \n \"1.2\" standalone=\"yes\" ?>", true, "1.2")]
    [TestCase(" <?xml version=\"1.0\"?>", false, "")]
    [TestCase("<?xmlversion=\"1.0\"?>", false, "")]
    [TestCase("<?xml encoding=\"utf-8\"?>", false, "")]
    [TestCase("<?xml versions=\"1.0\"?>", false, "")]
    [TestCase("<?xml version=\"\"?>", false, "")]
    [TestCase("<?xml version=\"1.0'?>", false, "")]
    [TestCase("<?xml version=\"1.0\"", false, "")]
    [TestCase("<root/>", false, "")]
    [TestCase("", false, "")]
    public void TryExtractXmlDeclarationVersion_CharAndByteOverloads_Match(string xml, bool expectedSuccess, string expectedVersion)
    {
        bool charOk = XmlEncoding.TryExtractXmlDeclarationVersion(xml.AsSpan(), out ReadOnlySpan<char> charVer);
        charOk.ShouldBe(expectedSuccess);
        new string(charVer).ShouldBe(expectedVersion);

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        bool byteOk = XmlEncoding.TryExtractXmlDeclarationVersion(utf8, out ReadOnlySpan<byte> byteVer);
        byteOk.ShouldBe(expectedSuccess);
        Encoding.UTF8.GetString(byteVer).ShouldBe(expectedVersion);
    }

    [TestCase("version=\"1.0\"", true, XmlVersion.Xml10)]
    [TestCase("version='1.0' encoding='utf-8'", true, XmlVersion.Xml10)]
    [TestCase("version = \"1.1\" encoding=\"UTF-8\" standalone=\"yes\"", true, XmlVersion.Xml11)]
    [TestCase("  \tversion\r\n=\t'1.1'", true, XmlVersion.Xml11)]
    [TestCase("version=\"1.2\"", false, XmlVersion.Xml10)]
    [TestCase("version=\"1.00\"", false, XmlVersion.Xml10)]
    [TestCase("version=\"2.0\"", false, XmlVersion.Xml10)]
    [TestCase("version=\"\"", false, XmlVersion.Xml10)]
    [TestCase("version=\"1.1'", false, XmlVersion.Xml10)]
    [TestCase("version=\"1.1", false, XmlVersion.Xml10)]
    [TestCase("encoding=\"utf-8\"", false, XmlVersion.Xml10)]
    [TestCase("", false, XmlVersion.Xml10)]
    public void TryParseXmlDeclarationVersion_SpanAndMultiSegmentSequence_Match(string declData, bool expectedSuccess, XmlVersion expectedVersion)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(declData);

        bool spanOk = XmlEncoding.TryParseXmlDeclarationVersion(bytes, out XmlVersion spanVersion);
        spanOk.ShouldBe(expectedSuccess);
        spanVersion.ShouldBe(expectedVersion);

        var singleSeq = new ReadOnlySequence<byte>(bytes);
        bool singleOk = XmlEncoding.TryParseXmlDeclarationVersion(singleSeq, out XmlVersion singleVersion);
        singleOk.ShouldBe(expectedSuccess);
        singleVersion.ShouldBe(expectedVersion);

        // Split into 1-byte segments to exercise every SequenceReader boundary.
        if (bytes.Length >= 2)
        {
            byte[][] chunks = new byte[bytes.Length][];
            for (int i = 0; i < bytes.Length; i++)
                chunks[i] = [bytes[i]];

            ReadOnlySequence<byte> multiSeq = Segment.Create(chunks);
            bool multiOk = XmlEncoding.TryParseXmlDeclarationVersion(multiSeq, out XmlVersion multiVersion);
            multiOk.ShouldBe(expectedSuccess);
            multiVersion.ShouldBe(expectedVersion);
        }
    }

    [Test]
    public void TryParseXmlDeclarationVersion_WorksDirectlyOnUtf8XmlReaderValueSpanAndValueSequence()
    {
        byte[] xml11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\" encoding=\"utf-8\"?><root/>");
        var xml11Opts = new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 };
        var spanReader = new Utf8XmlReader(xml11, isFinalBlock: true, new Utf8XmlReaderState(xml11Opts));
        spanReader.Read().ShouldBeTrue();
        spanReader.TokenType.ShouldBe(XmlTokenType.XmlDeclaration);
        XmlEncoding.TryParseXmlDeclarationVersion(spanReader.ValueSpan, out XmlVersion ver).ShouldBeTrue();
        ver.ShouldBe(XmlVersion.Xml11);

        ReadOnlySequence<byte> multiSeq = Segment.Create(xml11[..11], xml11[11..18], xml11[18..]);
        var seqReader = new Utf8XmlReader(multiSeq, isFinalBlock: true, new Utf8XmlReaderState(xml11Opts));
        seqReader.Read().ShouldBeTrue();
        seqReader.TokenType.ShouldBe(XmlTokenType.XmlDeclaration);
        bool ok = seqReader.HasValueSequence
            ? XmlEncoding.TryParseXmlDeclarationVersion(seqReader.ValueSequence, out XmlVersion seqVer)
            : XmlEncoding.TryParseXmlDeclarationVersion(seqReader.ValueSpan, out seqVer);
        ok.ShouldBeTrue();
        seqVer.ShouldBe(XmlVersion.Xml11);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("\"\"")]
    [TestCase("utf-8")]
    [TestCase("UTF8")]
    [TestCase(" \"utf-8\" ")]
    [TestCase("utf-16")]
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
    [TestCase("utf-32")]
    [TestCase("utf-32le")]
    [TestCase("utf-32be")]
    [TestCase("us-ascii")]
    [TestCase("ascii")]
    [TestCase("iso-8859-1")]
    [TestCase("latin1")]
    [TestCase("windows-1252")]
    [TestCase("cp1252")]
    [TestCase("unicode")]
    [TestCase("unicodeFFFE")]
    [TestCase("nonexistent-charset-xyz")]
    public void TryResolveTransportCharset_SpanOverloadMatchesStringOverload(string charset)
    {
        bool strOk = XmlEncoding.TryResolveTransportCharset(charset, out Encoding? strEnc, out XmlTransportCharsetKind strKind);
        bool spanOk = XmlEncoding.TryResolveTransportCharset(charset.AsSpan(), out Encoding? spanEnc, out XmlTransportCharsetKind spanKind);

        spanOk.ShouldBe(strOk);
        spanKind.ShouldBe(strKind);
        spanEnc.ShouldBe(strEnc);
    }

    [TestCase("application/xml; charset=utf-8", true, "utf-8")]
    [TestCase("application/xml; charset=\"utf-16le\"", true, "utf-16le")]
    [TestCase("text/xml; version=1; CHARSET = \"ISO-8859-1\" ; foo=bar", true, "ISO-8859-1")]
    [TestCase("application/xml; profile=\"a;b;charset=wrong\"; charset=\"utf-16be\"", true, "utf-16be")]
    [TestCase("application/xml; note=\"foo\\\";charset=wrong\"; charset=windows-1252", true, "windows-1252")]
    [TestCase("application/xml; charset=\"\"; charset=utf-8", false, "")]
    [TestCase("application/xml; charset=", false, "")]
    [TestCase("application/xml", false, "")]
    [TestCase("", false, "")]
    public void TryExtractContentTypeCharset_HandlesQuotesEscapesAndEmptyCharset(string contentType, bool expectedSuccess, string expectedCharset)
    {
        bool ok = XmlEncoding.TryExtractContentTypeCharset(contentType.AsSpan(), out ReadOnlySpan<char> charset);
        ok.ShouldBe(expectedSuccess);
        new string(charset).ShouldBe(expectedCharset);
    }
}
