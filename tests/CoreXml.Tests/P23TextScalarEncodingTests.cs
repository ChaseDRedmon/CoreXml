using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P23TextScalarEncodingTests
{
    [Test]
    public void XmlWhitespace_TrimReplaceCollapseAndRemove_HandleXml10SpacesWithoutTouchingUnicodeSpace()
    {
        XmlWhitespace.IsXmlWhitespace(' ').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace('\t').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace('\n').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace('\r').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace('\u00A0').ShouldBeFalse();
        XmlWhitespace.IsXmlWhitespace('a').ShouldBeFalse();

        XmlWhitespace.IsXmlWhitespace((byte)' ').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace((byte)'\t').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace((byte)'\n').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace((byte)'\r').ShouldBeTrue();
        XmlWhitespace.IsXmlWhitespace((byte)'x').ShouldBeFalse();

        XmlWhitespace.Trim(" \t\r\nabc\n\r\t ".AsSpan()).ToString().ShouldBe("abc");
        XmlWhitespace.Trim(" \u00A0abc\u00A0 ".AsSpan()).ToString().ShouldBe("\u00A0abc\u00A0");
        XmlWhitespace.Trim(" \t\r\nabc\r\n "u8).ToArray().ShouldBe("abc"u8.ToArray());

        string alreadyReplaced = "hello world";
        XmlWhitespace.Replace(alreadyReplaced).ShouldBeSameAs(alreadyReplaced);
        XmlWhitespace.Replace("a\tb\nc\rd").ShouldBe("a b c d");

        string alreadyCollapsed = "hello world";
        XmlWhitespace.Collapse(alreadyCollapsed).ShouldBeSameAs(alreadyCollapsed);
        XmlWhitespace.Collapse(" \t\r\n ").ShouldBe(string.Empty);
        XmlWhitespace.Collapse(" \t a \r\n\t  b\nc \t ").ShouldBe("a b c");

        // Exercise pooled (>256 chars) collapse path and vectorized fast-path checks (>64 chars).
        string longAlreadyCollapsed = new string('a', 80) + " " + new string('b', 80);
        XmlWhitespace.Collapse(longAlreadyCollapsed).ShouldBeSameAs(longAlreadyCollapsed);
        XmlWhitespace.Collapse("  " + longAlreadyCollapsed + "\t\n").ShouldBe(longAlreadyCollapsed);
        XmlWhitespace.Collapse(new string('a', 80) + "  " + new string('b', 80)).ShouldBe(longAlreadyCollapsed);
        XmlWhitespace.Collapse(new string('a', 80) + "\t" + new string('b', 80)).ShouldBe(longAlreadyCollapsed);

        string longInput = "  " + new string('x', 200) + "\t\r\n  " + new string('y', 120) + "  ";
        string longExpected = new string('x', 200) + " " + new string('y', 120);
        XmlWhitespace.Collapse(longInput).ShouldBe(longExpected);

        Span<char> charDest = stackalloc char[16];
        int charWritten = XmlWhitespace.Remove(" A \t B \r\n C ".AsSpan(), charDest);
        charDest[..charWritten].ToString().ShouldBe("ABC");

        Span<byte> byteDest = stackalloc byte[16];
        int byteWritten = XmlWhitespace.Remove(" A \t B \r\n C "u8, byteDest);
        byteDest[..byteWritten].ToArray().ShouldBe("ABC"u8.ToArray());
    }

    [Test]
    public void XmlScalar_TryParseHelpers_EnforceStrictXsdLexicalRulesForUtf8AndChars()
    {
        (XmlScalar.TryParseBoolean("true"u8, out bool b) && b).ShouldBeTrue();
        (XmlScalar.TryParseBoolean("1"u8, out b) && b).ShouldBeTrue();
        (XmlScalar.TryParseBoolean("false"u8, out b) && !b).ShouldBeTrue();
        (XmlScalar.TryParseBoolean("0"u8, out b) && !b).ShouldBeTrue();
        XmlScalar.TryParseBoolean("TRUE"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseBoolean(" true "u8, out _).ShouldBeFalse();

        (XmlScalar.TryParseBoolean("true".AsSpan(), out b) && b).ShouldBeTrue();
        (XmlScalar.TryParseBoolean("0".AsSpan(), out b) && !b).ShouldBeTrue();
        XmlScalar.TryParseBoolean("True".AsSpan(), out _).ShouldBeFalse();

        (XmlScalar.TryParseDecimal("-123.45"u8, out decimal d) && d == -123.45m).ShouldBeTrue();
        XmlScalar.TryParseDecimal("123abc"u8, out d).ShouldBeFalse();
        d.ShouldBe(0m);
        XmlScalar.TryParseDecimal("1e5"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("1E5"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal(" 1.0 "u8, out _).ShouldBeFalse();

        (XmlScalar.TryParseDecimal("+42.5".AsSpan(), out d) && d == 42.5m).ShouldBeTrue();
        XmlScalar.TryParseDecimal("1e2".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal(" 42 ".AsSpan(), out _).ShouldBeFalse();

        (XmlScalar.TryParseDouble("INF"u8, out double dbl) && double.IsPositiveInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("-INF"u8, out dbl) && double.IsNegativeInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("NaN"u8, out dbl) && double.IsNaN(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("1.5e2"u8, out dbl) && dbl == 150.0).ShouldBeTrue();
        XmlScalar.TryParseDouble("1.5abc"u8, out dbl).ShouldBeFalse();
        dbl.ShouldBe(0.0);
        XmlScalar.TryParseDouble("+INF"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDouble("inf"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDouble("Infinity"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDouble("nan"u8, out _).ShouldBeFalse();

        (XmlScalar.TryParseDouble("INF".AsSpan(), out dbl) && double.IsPositiveInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("-INF".AsSpan(), out dbl) && double.IsNegativeInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("NaN".AsSpan(), out dbl) && double.IsNaN(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("-2.5e-1".AsSpan(), out dbl) && dbl == -0.25).ShouldBeTrue();
        XmlScalar.TryParseDouble("Infinity".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseDouble("+INF".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseDouble(" 1.0 ".AsSpan(), out _).ShouldBeFalse();

        (XmlScalar.TryParseSingle("INF"u8, out float flt) && float.IsPositiveInfinity(flt)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("-INF"u8, out flt) && float.IsNegativeInfinity(flt)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("NaN"u8, out flt) && float.IsNaN(flt)).ShouldBeTrue();
        XmlScalar.TryParseSingle("2.5xyz"u8, out flt).ShouldBeFalse();
        flt.ShouldBe(0f);
        XmlScalar.TryParseSingle("infinity"u8, out _).ShouldBeFalse();

        (XmlScalar.TryParseSingle("INF".AsSpan(), out flt) && float.IsPositiveInfinity(flt)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("3.25".AsSpan(), out flt) && flt == 3.25f).ShouldBeTrue();
        XmlScalar.TryParseSingle("nan".AsSpan(), out _).ShouldBeFalse();

        // Int64 / UInt64
        (XmlScalar.TryParseInt64("-9223372036854775808"u8, out long i64) && i64 == long.MinValue).ShouldBeTrue();
        (XmlScalar.TryParseInt64("+42"u8, out i64) && i64 == 42).ShouldBeTrue();
        XmlScalar.TryParseInt64(" 42 "u8, out _).ShouldBeFalse();
        XmlScalar.TryParseInt64("42x"u8, out _).ShouldBeFalse();
        (XmlScalar.TryParseInt64("+9223372036854775807".AsSpan(), out i64) && i64 == long.MaxValue).ShouldBeTrue();
        XmlScalar.TryParseInt64("".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseInt64("-".AsSpan(), out _).ShouldBeFalse();

        (XmlScalar.TryParseUInt64("18446744073709551615"u8, out ulong u64) && u64 == ulong.MaxValue).ShouldBeTrue();
        (XmlScalar.TryParseUInt64("+123"u8, out u64) && u64 == 123).ShouldBeTrue();
        XmlScalar.TryParseUInt64("-1"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("+"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("++1"u8, out _).ShouldBeFalse();
        (XmlScalar.TryParseUInt64("+99".AsSpan(), out u64) && u64 == 99).ShouldBeTrue();
        XmlScalar.TryParseUInt64("-0".AsSpan(), out _).ShouldBeFalse();

        // DateTimeOffset
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56.789Z"u8, out DateTimeOffset dto).ShouldBeTrue();
        dto.Offset.ShouldBe(TimeSpan.Zero);
        dto.Year.ShouldBe(2026);
        XmlScalar.TryParseDateTimeOffset("2026-05-01T14:34:56+02:00".AsSpan(), out DateTimeOffset dto2).ShouldBeTrue();
        dto2.UtcDateTime.Date.ShouldBe(dto.UtcDateTime.Date);
        dto2.Offset.ShouldBe(TimeSpan.FromHours(2));
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00+14:00"u8, out DateTimeOffset dtoPos14).ShouldBeTrue();
        dtoPos14.Offset.ShouldBe(TimeSpan.FromHours(14));
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00-14:00".AsSpan(), out DateTimeOffset dtoNeg14).ShouldBeTrue();
        dtoNeg14.Offset.ShouldBe(TimeSpan.FromHours(-14));
        XmlScalar.TryParseDateTimeOffset("not-a-date".AsSpan(), out _).ShouldBeFalse();
        foreach (string badOffset in new[]
        {
            "2026-05-01T12:00:00+00:60",
            "2026-05-01T12:00:00-00:60",
            "2026-05-01T12:00:00+12:99",
            "2026-05-01T12:00:00+14:01",
            "2026-05-01T12:00:00-14:01",
            "2026-05-01T12:00:00+15:00",
        })
        {
            XmlScalar.TryParseDateTimeOffset(Encoding.UTF8.GetBytes(badOffset), out _).ShouldBeFalse();
            XmlScalar.TryParseDateTimeOffset(badOffset.AsSpan(), out _).ShouldBeFalse();
            XmlScalar.TryParseDateTimeOffset(Encoding.UTF8.GetBytes(badOffset), TimeSpan.Zero, out _).ShouldBeFalse();
            XmlScalar.TryParseDateTimeOffset(badOffset.AsSpan(), TimeSpan.Zero, out _).ShouldBeFalse();
        }

        XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.Zero, out DateTimeOffset minBound8).ShouldBeTrue();
        XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00".AsSpan(), TimeSpan.Zero, out DateTimeOffset minBound16).ShouldBeTrue();
        minBound8.ShouldBe(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero));
        minBound16.ShouldBe(minBound8);
        XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.Zero, out DateTimeOffset maxBound8).ShouldBeTrue();
        XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59".AsSpan(), TimeSpan.Zero, out DateTimeOffset maxBound16).ShouldBeTrue();
        maxBound8.ShouldBe(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero));
        maxBound16.ShouldBe(maxBound8);

        // XmlName.IsValidXmlChars
        XmlName.IsValidXmlChars("hello\t\r\n world \U0001F600").ShouldBeTrue();
        XmlName.IsValidXmlChars("").ShouldBeTrue();
        XmlName.IsValidXmlChars((string?)null).ShouldBeFalse();
        XmlName.IsValidXmlChars("bad\0char").ShouldBeFalse();
        XmlName.IsValidXmlChars("bad\u000Bchar").ShouldBeFalse();
        XmlName.IsValidXmlChars("xml11\u000Bchar", XmlVersion.Xml11).ShouldBeTrue();
        XmlName.IsValidXmlChars("bad\u0000char", XmlVersion.Xml11).ShouldBeFalse();
        XmlName.IsValidXmlChars("bad\uFFFEchar").ShouldBeFalse();
        XmlName.IsValidXmlChars("bad\uD800lone").ShouldBeFalse();
    }

    [Test]
    public void XmlEncoding_DeclExtractionRewriteTranscodingAndTransportCharset_WorkAsSpecified()
    {
        const string xmlDouble = "<?xml version=\"1.0\" encoding = \"ISO-8859-1\"?><root/>";
        XmlEncoding.TryExtractXmlDeclarationEncoding(xmlDouble.AsSpan(), out ReadOnlySpan<char> extracted).ShouldBeTrue();
        extracted.ToString().ShouldBe("ISO-8859-1");

        const string xmlSingle = "<?xml version='1.0' encoding='utf-16'?><root/>";
        XmlEncoding.TryExtractXmlDeclarationEncoding(xmlSingle.AsSpan(), out extracted).ShouldBeTrue();
        extracted.ToString().ShouldBe("utf-16");

        // Processing instruction <?xml-stylesheet ...?> must not be mistaken for an XML declaration.
        XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml-stylesheet encoding=\"utf-16\"?><root/>".AsSpan(), out _).ShouldBeFalse();

        string rewritten = XmlEncoding.RewriteXmlDeclarationEncoding(xmlSingle, "UTF-8", out string? prev);
        prev.ShouldBe("utf-16");
        rewritten.ShouldBe("<?xml version='1.0' encoding='UTF-8'?><root/>");
        XmlEncoding.RewriteXmlDeclarationEncoding(rewritten, "UTF-8", out _).ShouldBeSameAs(rewritten);

        // UTF-8 buffer requires no transcoding (returns null).
        XmlEncoding.TranscodeXmlBufferToUtf8("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>"u8).ShouldBeNull();

        // UTF-16 LE with BOM transcodes to UTF-8 and rewrites decl.
        byte[] utf16Bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><r>é</r>")];
        byte[]? transcoded = XmlEncoding.TranscodeXmlBufferToUtf8(utf16Bytes);
        transcoded.ShouldNotBeNull();
        Encoding.UTF8.GetString(transcoded!).ShouldBe("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>é</r>");

        // BOM-less UTF-32 LE with explicit declaration transcodes when allowUtf32=true, throws NotSupportedException when allowUtf32=false.
        byte[] utf32LeNoBom = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"utf-32le\"?><r>ok</r>");
        byte[]? utf32Transcoded = XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeNoBom, allowUtf32: true);
        utf32Transcoded.ShouldNotBeNull();
        Encoding.UTF8.GetString(utf32Transcoded!).ShouldBe("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeNoBom, allowUtf32: false));

        // EncodeUtf8ToDetectedEncoding restores UTF-16 BOM and declared encoding, without double-BOM when input has UTF-8 BOM.
        byte[] restoredUtf16 = XmlEncoding.EncodeUtf8ToDetectedEncoding(transcoded!, XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16");
        restoredUtf16.ShouldBe(utf16Bytes);

        byte[] utf8WithBomInput = [0xEF, 0xBB, 0xBF, .. transcoded!];
        byte[] restoredFromBomUtf16 = XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8WithBomInput, XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16");
        restoredFromBomUtf16.ShouldBe(utf16Bytes);

        byte[] rewrittenUtf8 = XmlEncoding.EncodeUtf8ToDetectedEncoding(transcoded!, XmlDetectedEncoding.Utf8, "utf-8");
        Encoding.UTF8.GetString(rewrittenUtf8).ShouldBe("<?xml version=\"1.0\" encoding=\"utf-8\"?><r>é</r>");

        // Transport charset resolution caches strict ASCII and Latin-1 encodings.
        XmlEncoding.TryResolveTransportCharset(null, out Encoding? encNull, out XmlTransportCharsetKind kindNull).ShouldBeTrue();
        encNull.ShouldBeNull();
        kindNull.ShouldBe(XmlTransportCharsetKind.Utf8);

        XmlEncoding.TryResolveTransportCharset("\"us-ascii\"", out Encoding? ascii1, out XmlTransportCharsetKind asciiKind).ShouldBeTrue();
        XmlEncoding.TryResolveTransportCharset("ASCII", out Encoding? ascii2, out _).ShouldBeTrue();
        asciiKind.ShouldBe(XmlTransportCharsetKind.Other);
        ascii2.ShouldBeSameAs(ascii1);
        ascii1!.EncoderFallback.ShouldBeOfType<EncoderExceptionFallback>();

        XmlEncoding.TryResolveTransportCharset("iso-8859-1", out Encoding? latin1A, out _).ShouldBeTrue();
        XmlEncoding.TryResolveTransportCharset("latin1", out Encoding? latin1B, out _).ShouldBeTrue();
        latin1B.ShouldBeSameAs(latin1A);

        XmlEncoding.TryResolveTransportCharset("utf-16", out _, out XmlTransportCharsetKind utf16Amb).ShouldBeTrue();
        utf16Amb.ShouldBe(XmlTransportCharsetKind.Utf16Ambiguous);
        XmlEncoding.TryResolveTransportCharset("utf-16le", out _, out XmlTransportCharsetKind utf16Le).ShouldBeTrue();
        utf16Le.ShouldBe(XmlTransportCharsetKind.Utf16LittleEndian);
        XmlEncoding.TryResolveTransportCharset("utf-16be", out _, out XmlTransportCharsetKind utf16Be).ShouldBeTrue();
        utf16Be.ShouldBe(XmlTransportCharsetKind.Utf16BigEndian);

        XmlEncoding.TryResolveTransportCharset("not-a-real-charset-xyz", out _, out _).ShouldBeFalse();
    }
    [TestCase("utf-32",false)]
    [TestCase("utf-32",true)]
    [TestCase("utf-16",false)]
    [TestCase("utf-16",true)]
    public void L05_TranscodeXmlBufferToUtf8_AsciiBytesWithNonAsciiCompatibleDecl_ThrowNotSupported(string declared, bool allowUtf32)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"<?xml version=\"1.0\" encoding=\"{declared}\"?><r/>");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(bytes, allowUtf32: allowUtf32));
    }

    [Test]
    public void L05_TranscodeXmlBufferToUtf8_Utf16AndUtf32MismatchedDeclarations_ThrowNotSupported()
    {
        byte[] utf16DeclLatin1 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><r/>")];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16DeclLatin1));

        byte[] utf16DeclUtf8 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>")];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16DeclUtf8));

        byte[] utf16LeDeclBe = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?><r/>")];
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16LeDeclBe));

        byte[] utf32LeDeclLatin1 = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><r/>");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeDeclLatin1, allowUtf32: true));

        byte[] utf32LeDeclBe = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"utf-32be\"?><r/>");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeDeclBe, allowUtf32: true));
    }
}
