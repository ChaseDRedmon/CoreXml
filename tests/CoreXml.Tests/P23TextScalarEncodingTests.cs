using System.Text;
using Xunit;

namespace CoreXml.Tests;

public sealed class P23TextScalarEncodingTests
{
    [Fact]
    public void XmlWhitespace_TrimReplaceCollapseAndRemove_HandleXml10SpacesWithoutTouchingUnicodeSpace()
    {
        Assert.True(XmlWhitespace.IsXmlWhitespace(' '));
        Assert.True(XmlWhitespace.IsXmlWhitespace('\t'));
        Assert.True(XmlWhitespace.IsXmlWhitespace('\n'));
        Assert.True(XmlWhitespace.IsXmlWhitespace('\r'));
        Assert.False(XmlWhitespace.IsXmlWhitespace('\u00A0'));
        Assert.False(XmlWhitespace.IsXmlWhitespace('a'));

        Assert.True(XmlWhitespace.IsXmlWhitespace((byte)' '));
        Assert.True(XmlWhitespace.IsXmlWhitespace((byte)'\t'));
        Assert.True(XmlWhitespace.IsXmlWhitespace((byte)'\n'));
        Assert.True(XmlWhitespace.IsXmlWhitespace((byte)'\r'));
        Assert.False(XmlWhitespace.IsXmlWhitespace((byte)'x'));

        Assert.Equal("abc", XmlWhitespace.Trim(" \t\r\nabc\n\r\t ".AsSpan()).ToString());
        Assert.Equal("\u00A0abc\u00A0", XmlWhitespace.Trim(" \u00A0abc\u00A0 ".AsSpan()).ToString());
        Assert.Equal("abc"u8.ToArray(), XmlWhitespace.Trim(" \t\r\nabc\r\n "u8).ToArray());

        string alreadyReplaced = "hello world";
        Assert.Same(alreadyReplaced, XmlWhitespace.Replace(alreadyReplaced));
        Assert.Equal("a b c d", XmlWhitespace.Replace("a\tb\nc\rd"));

        string alreadyCollapsed = "hello world";
        Assert.Same(alreadyCollapsed, XmlWhitespace.Collapse(alreadyCollapsed));
        Assert.Equal(string.Empty, XmlWhitespace.Collapse(" \t\r\n "));
        Assert.Equal("a b c", XmlWhitespace.Collapse(" \t a \r\n\t  b\nc \t "));

        // Exercise pooled (>256 chars) collapse path and vectorized fast-path checks (>64 chars).
        string longAlreadyCollapsed = new string('a', 80) + " " + new string('b', 80);
        Assert.Same(longAlreadyCollapsed, XmlWhitespace.Collapse(longAlreadyCollapsed));
        Assert.Equal(longAlreadyCollapsed, XmlWhitespace.Collapse("  " + longAlreadyCollapsed + "\t\n"));
        Assert.Equal(longAlreadyCollapsed, XmlWhitespace.Collapse(new string('a', 80) + "  " + new string('b', 80)));
        Assert.Equal(longAlreadyCollapsed, XmlWhitespace.Collapse(new string('a', 80) + "\t" + new string('b', 80)));

        string longInput = "  " + new string('x', 200) + "\t\r\n  " + new string('y', 120) + "  ";
        string longExpected = new string('x', 200) + " " + new string('y', 120);
        Assert.Equal(longExpected, XmlWhitespace.Collapse(longInput));

        Span<char> charDest = stackalloc char[16];
        int charWritten = XmlWhitespace.Remove(" A \t B \r\n C ".AsSpan(), charDest);
        Assert.Equal("ABC", charDest[..charWritten].ToString());

        Span<byte> byteDest = stackalloc byte[16];
        int byteWritten = XmlWhitespace.Remove(" A \t B \r\n C "u8, byteDest);
        Assert.Equal("ABC"u8.ToArray(), byteDest[..byteWritten].ToArray());
    }

    [Fact]
    public void XmlScalar_TryParseHelpers_EnforceStrictXsdLexicalRulesForUtf8AndChars()
    {
        Assert.True(XmlScalar.TryParseBoolean("true"u8, out bool b) && b);
        Assert.True(XmlScalar.TryParseBoolean("1"u8, out b) && b);
        Assert.True(XmlScalar.TryParseBoolean("false"u8, out b) && !b);
        Assert.True(XmlScalar.TryParseBoolean("0"u8, out b) && !b);
        Assert.False(XmlScalar.TryParseBoolean("TRUE"u8, out _));
        Assert.False(XmlScalar.TryParseBoolean(" true "u8, out _));

        Assert.True(XmlScalar.TryParseBoolean("true".AsSpan(), out b) && b);
        Assert.True(XmlScalar.TryParseBoolean("0".AsSpan(), out b) && !b);
        Assert.False(XmlScalar.TryParseBoolean("True".AsSpan(), out _));

        Assert.True(XmlScalar.TryParseDecimal("-123.45"u8, out decimal d) && d == -123.45m);
        Assert.False(XmlScalar.TryParseDecimal("123abc"u8, out d));
        Assert.Equal(0m, d);
        Assert.False(XmlScalar.TryParseDecimal("1e5"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal("1E5"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal(" 1.0 "u8, out _));

        Assert.True(XmlScalar.TryParseDecimal("+42.5".AsSpan(), out d) && d == 42.5m);
        Assert.False(XmlScalar.TryParseDecimal("1e2".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseDecimal(" 42 ".AsSpan(), out _));

        Assert.True(XmlScalar.TryParseDouble("INF"u8, out double dbl) && double.IsPositiveInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("-INF"u8, out dbl) && double.IsNegativeInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("NaN"u8, out dbl) && double.IsNaN(dbl));
        Assert.True(XmlScalar.TryParseDouble("1.5e2"u8, out dbl) && dbl == 150.0);
        Assert.False(XmlScalar.TryParseDouble("1.5abc"u8, out dbl));
        Assert.Equal(0.0, dbl);
        Assert.False(XmlScalar.TryParseDouble("+INF"u8, out _));
        Assert.False(XmlScalar.TryParseDouble("inf"u8, out _));
        Assert.False(XmlScalar.TryParseDouble("Infinity"u8, out _));
        Assert.False(XmlScalar.TryParseDouble("nan"u8, out _));

        Assert.True(XmlScalar.TryParseDouble("INF".AsSpan(), out dbl) && double.IsPositiveInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("-INF".AsSpan(), out dbl) && double.IsNegativeInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("NaN".AsSpan(), out dbl) && double.IsNaN(dbl));
        Assert.True(XmlScalar.TryParseDouble("-2.5e-1".AsSpan(), out dbl) && dbl == -0.25);
        Assert.False(XmlScalar.TryParseDouble("Infinity".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseDouble("+INF".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseDouble(" 1.0 ".AsSpan(), out _));

        Assert.True(XmlScalar.TryParseSingle("INF"u8, out float flt) && float.IsPositiveInfinity(flt));
        Assert.True(XmlScalar.TryParseSingle("-INF"u8, out flt) && float.IsNegativeInfinity(flt));
        Assert.True(XmlScalar.TryParseSingle("NaN"u8, out flt) && float.IsNaN(flt));
        Assert.False(XmlScalar.TryParseSingle("2.5xyz"u8, out flt));
        Assert.Equal(0f, flt);
        Assert.False(XmlScalar.TryParseSingle("infinity"u8, out _));

        Assert.True(XmlScalar.TryParseSingle("INF".AsSpan(), out flt) && float.IsPositiveInfinity(flt));
        Assert.True(XmlScalar.TryParseSingle("3.25".AsSpan(), out flt) && flt == 3.25f);
        Assert.False(XmlScalar.TryParseSingle("nan".AsSpan(), out _));

        // Int64 / UInt64
        Assert.True(XmlScalar.TryParseInt64("-9223372036854775808"u8, out long i64) && i64 == long.MinValue);
        Assert.True(XmlScalar.TryParseInt64("+42"u8, out i64) && i64 == 42);
        Assert.False(XmlScalar.TryParseInt64(" 42 "u8, out _));
        Assert.False(XmlScalar.TryParseInt64("42x"u8, out _));
        Assert.True(XmlScalar.TryParseInt64("+9223372036854775807".AsSpan(), out i64) && i64 == long.MaxValue);
        Assert.False(XmlScalar.TryParseInt64("".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseInt64("-".AsSpan(), out _));

        Assert.True(XmlScalar.TryParseUInt64("18446744073709551615"u8, out ulong u64) && u64 == ulong.MaxValue);
        Assert.True(XmlScalar.TryParseUInt64("+123"u8, out u64) && u64 == 123);
        Assert.False(XmlScalar.TryParseUInt64("-1"u8, out _));
        Assert.False(XmlScalar.TryParseUInt64("+"u8, out _));
        Assert.False(XmlScalar.TryParseUInt64("++1"u8, out _));
        Assert.True(XmlScalar.TryParseUInt64("+99".AsSpan(), out u64) && u64 == 99);
        Assert.False(XmlScalar.TryParseUInt64("-0".AsSpan(), out _));

        // DateTimeOffset
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56.789Z"u8, out DateTimeOffset dto));
        Assert.Equal(TimeSpan.Zero, dto.Offset);
        Assert.Equal(2026, dto.Year);
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T14:34:56+02:00".AsSpan(), out DateTimeOffset dto2));
        Assert.Equal(dto.UtcDateTime.Date, dto2.UtcDateTime.Date);
        Assert.Equal(TimeSpan.FromHours(2), dto2.Offset);
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00+14:00"u8, out DateTimeOffset dtoPos14));
        Assert.Equal(TimeSpan.FromHours(14), dtoPos14.Offset);
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00-14:00".AsSpan(), out DateTimeOffset dtoNeg14));
        Assert.Equal(TimeSpan.FromHours(-14), dtoNeg14.Offset);
        Assert.False(XmlScalar.TryParseDateTimeOffset("not-a-date".AsSpan(), out _));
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
            Assert.False(XmlScalar.TryParseDateTimeOffset(Encoding.UTF8.GetBytes(badOffset), out _));
            Assert.False(XmlScalar.TryParseDateTimeOffset(badOffset.AsSpan(), out _));
            Assert.False(XmlScalar.TryParseDateTimeOffset(Encoding.UTF8.GetBytes(badOffset), TimeSpan.Zero, out _));
            Assert.False(XmlScalar.TryParseDateTimeOffset(badOffset.AsSpan(), TimeSpan.Zero, out _));
        }

        Assert.True(XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.Zero, out DateTimeOffset minBound8));
        Assert.True(XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00".AsSpan(), TimeSpan.Zero, out DateTimeOffset minBound16));
        Assert.Equal(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero), minBound8);
        Assert.Equal(minBound8, minBound16);
        Assert.True(XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.Zero, out DateTimeOffset maxBound8));
        Assert.True(XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59".AsSpan(), TimeSpan.Zero, out DateTimeOffset maxBound16));
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero), maxBound8);
        Assert.Equal(maxBound8, maxBound16);

        // XmlName.IsValidXmlChars
        Assert.True(XmlName.IsValidXmlChars("hello\t\r\n world \U0001F600"));
        Assert.True(XmlName.IsValidXmlChars(""));
        Assert.False(XmlName.IsValidXmlChars((string?)null));
        Assert.False(XmlName.IsValidXmlChars("bad\0char"));
        Assert.False(XmlName.IsValidXmlChars("bad\u000Bchar"));
        Assert.True(XmlName.IsValidXmlChars("xml11\u000Bchar", XmlVersion.Xml11));
        Assert.False(XmlName.IsValidXmlChars("bad\u0000char", XmlVersion.Xml11));
        Assert.False(XmlName.IsValidXmlChars("bad\uFFFEchar"));
        Assert.False(XmlName.IsValidXmlChars("bad\uD800lone"));
    }

    [Fact]
    public void XmlEncoding_DeclExtractionRewriteTranscodingAndTransportCharset_WorkAsSpecified()
    {
        const string xmlDouble = "<?xml version=\"1.0\" encoding = \"ISO-8859-1\"?><root/>";
        Assert.True(XmlEncoding.TryExtractXmlDeclarationEncoding(xmlDouble.AsSpan(), out ReadOnlySpan<char> extracted));
        Assert.Equal("ISO-8859-1", extracted.ToString());

        const string xmlSingle = "<?xml version='1.0' encoding='utf-16'?><root/>";
        Assert.True(XmlEncoding.TryExtractXmlDeclarationEncoding(xmlSingle.AsSpan(), out extracted));
        Assert.Equal("utf-16", extracted.ToString());

        // Processing instruction <?xml-stylesheet ...?> must not be mistaken for an XML declaration.
        Assert.False(XmlEncoding.TryExtractXmlDeclarationEncoding("<?xml-stylesheet encoding=\"utf-16\"?><root/>".AsSpan(), out _));

        string rewritten = XmlEncoding.RewriteXmlDeclarationEncoding(xmlSingle, "UTF-8", out string? prev);
        Assert.Equal("utf-16", prev);
        Assert.Equal("<?xml version='1.0' encoding='UTF-8'?><root/>", rewritten);
        Assert.Same(rewritten, XmlEncoding.RewriteXmlDeclarationEncoding(rewritten, "UTF-8", out _));

        // UTF-8 buffer requires no transcoding (returns null).
        Assert.Null(XmlEncoding.TranscodeXmlBufferToUtf8("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>"u8));

        // UTF-16 LE with BOM transcodes to UTF-8 and rewrites decl.
        byte[] utf16Bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><r>é</r>")];
        byte[]? transcoded = XmlEncoding.TranscodeXmlBufferToUtf8(utf16Bytes);
        Assert.NotNull(transcoded);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>é</r>", Encoding.UTF8.GetString(transcoded!));

        // BOM-less UTF-32 LE with explicit declaration transcodes when allowUtf32=true, throws NotSupportedException when allowUtf32=false.
        byte[] utf32LeNoBom = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"utf-32le\"?><r>ok</r>");
        byte[]? utf32Transcoded = XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeNoBom, allowUtf32: true);
        Assert.NotNull(utf32Transcoded);
        Assert.Equal("<?xml version=\"1.0\" encoding=\"UTF-8\"?><r>ok</r>", Encoding.UTF8.GetString(utf32Transcoded!));
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeNoBom, allowUtf32: false));

        // EncodeUtf8ToDetectedEncoding restores UTF-16 BOM and declared encoding, without double-BOM when input has UTF-8 BOM.
        byte[] restoredUtf16 = XmlEncoding.EncodeUtf8ToDetectedEncoding(transcoded!, XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16");
        Assert.Equal(utf16Bytes, restoredUtf16);

        byte[] utf8WithBomInput = [0xEF, 0xBB, 0xBF, .. transcoded!];
        byte[] restoredFromBomUtf16 = XmlEncoding.EncodeUtf8ToDetectedEncoding(utf8WithBomInput, XmlDetectedEncoding.Utf16LittleEndianWithBom, "utf-16");
        Assert.Equal(utf16Bytes, restoredFromBomUtf16);

        byte[] rewrittenUtf8 = XmlEncoding.EncodeUtf8ToDetectedEncoding(transcoded!, XmlDetectedEncoding.Utf8, "utf-8");
        Assert.Equal("<?xml version=\"1.0\" encoding=\"utf-8\"?><r>é</r>", Encoding.UTF8.GetString(rewrittenUtf8));

        // Transport charset resolution caches strict ASCII and Latin-1 encodings.
        Assert.True(XmlEncoding.TryResolveTransportCharset(null, out Encoding? encNull, out XmlTransportCharsetKind kindNull));
        Assert.Null(encNull);
        Assert.Equal(XmlTransportCharsetKind.Utf8, kindNull);

        Assert.True(XmlEncoding.TryResolveTransportCharset("\"us-ascii\"", out Encoding? ascii1, out XmlTransportCharsetKind asciiKind));
        Assert.True(XmlEncoding.TryResolveTransportCharset("ASCII", out Encoding? ascii2, out _));
        Assert.Equal(XmlTransportCharsetKind.Other, asciiKind);
        Assert.Same(ascii1, ascii2);
        Assert.IsType<EncoderExceptionFallback>(ascii1!.EncoderFallback);

        Assert.True(XmlEncoding.TryResolveTransportCharset("iso-8859-1", out Encoding? latin1A, out _));
        Assert.True(XmlEncoding.TryResolveTransportCharset("latin1", out Encoding? latin1B, out _));
        Assert.Same(latin1A, latin1B);

        Assert.True(XmlEncoding.TryResolveTransportCharset("utf-16", out _, out XmlTransportCharsetKind utf16Amb));
        Assert.Equal(XmlTransportCharsetKind.Utf16Ambiguous, utf16Amb);
        Assert.True(XmlEncoding.TryResolveTransportCharset("utf-16le", out _, out XmlTransportCharsetKind utf16Le));
        Assert.Equal(XmlTransportCharsetKind.Utf16LittleEndian, utf16Le);
        Assert.True(XmlEncoding.TryResolveTransportCharset("utf-16be", out _, out XmlTransportCharsetKind utf16Be));
        Assert.Equal(XmlTransportCharsetKind.Utf16BigEndian, utf16Be);

        Assert.False(XmlEncoding.TryResolveTransportCharset("not-a-real-charset-xyz", out _, out _));
    }

    [Theory]
    [InlineData("utf-32", false)]
    [InlineData("utf-32", true)]
    [InlineData("utf-16", false)]
    [InlineData("utf-16", true)]
    public void L05_TranscodeXmlBufferToUtf8_AsciiBytesWithNonAsciiCompatibleDecl_ThrowNotSupported(string declared, bool allowUtf32)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"<?xml version=\"1.0\" encoding=\"{declared}\"?><r/>");
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(bytes, allowUtf32: allowUtf32));
    }

    [Fact]
    public void L05_TranscodeXmlBufferToUtf8_Utf16AndUtf32MismatchedDeclarations_ThrowNotSupported()
    {
        byte[] utf16DeclLatin1 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><r/>")];
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16DeclLatin1));

        byte[] utf16DeclUtf8 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><r/>")];
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16DeclUtf8));

        byte[] utf16LeDeclBe = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16be\"?><r/>")];
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf16LeDeclBe));

        byte[] utf32LeDeclLatin1 = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><r/>");
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeDeclLatin1, allowUtf32: true));

        byte[] utf32LeDeclBe = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("<?xml version=\"1.0\" encoding=\"utf-32be\"?><r/>");
        Assert.Throws<NotSupportedException>(() => XmlEncoding.TranscodeXmlBufferToUtf8(utf32LeDeclBe, allowUtf32: true));
    }
}
