using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Nodes;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P28BclDelegationTests
{
    [Fact]
    public void ScalarCalendar_FormatDateTime_UsesStandardKSpecifierAcrossKinds()
    {
        var utc = new DateTime(2026, 5, 1, 12, 34, 56, 700, DateTimeKind.Utc);
        Assert.Equal("2026-05-01T12:34:56.7Z", ScalarCalendar.Format(utc));

        var unspec = new DateTime(2026, 5, 1, 12, 34, 56, DateTimeKind.Unspecified);
        Assert.Equal("2026-05-01T12:34:56", ScalarCalendar.Format(unspec));

        var local = new DateTime(2026, 5, 1, 12, 34, 56, DateTimeKind.Local);
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(local);
        string expectedOffset = (offset < TimeSpan.Zero ? "-" : "+")
            + offset.Duration().Hours.ToString("D2", CultureInfo.InvariantCulture) + ":"
            + offset.Duration().Minutes.ToString("D2", CultureInfo.InvariantCulture);
        Assert.Equal("2026-05-01T12:34:56" + expectedOffset, ScalarCalendar.Format(local));
    }

    [Fact]
    public void XmlScalar_StrictLexicalBoundaries_MatchXsdForUtf8AndChars()
    {
        // Int64 / UInt64
        Assert.True(XmlScalar.TryParseInt64("-42".AsSpan(), out long i64) && i64 == -42);
        Assert.True(XmlScalar.TryParseInt64("+42".AsSpan(), out i64) && i64 == 42);
        Assert.False(XmlScalar.TryParseInt64(" 42".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseInt64("+".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseInt64("".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseInt64("42\0".AsSpan(), out _));

        Assert.True(XmlScalar.TryParseUInt64("+42".AsSpan(), out ulong u64) && u64 == 42);
        Assert.True(XmlScalar.TryParseUInt64("0".AsSpan(), out u64) && u64 == 0);
        Assert.False(XmlScalar.TryParseUInt64("-0".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("-1".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("++1".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("+".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64(" 42".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("42\0".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("+42\0".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseUInt64("-0"u8, out _));

        // Decimal
        Assert.True(XmlScalar.TryParseDecimal(".5"u8, out decimal d) && d == 0.5m);
        Assert.True(XmlScalar.TryParseDecimal("5."u8, out d) && d == 5m);
        Assert.True(XmlScalar.TryParseDecimal(".5".AsSpan(), out d) && d == 0.5m);
        Assert.True(XmlScalar.TryParseDecimal("5.".AsSpan(), out d) && d == 5m);
        Assert.False(XmlScalar.TryParseDecimal("1e5"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal("1E5"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal("1e5".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseDecimal("."u8, out _));
        Assert.False(XmlScalar.TryParseDecimal(".".AsSpan(), out _));
        Assert.False(XmlScalar.TryParseDecimal(" 1.0"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal("1.5\0"u8, out _));
        Assert.False(XmlScalar.TryParseDecimal("1.5\0".AsSpan(), out _));

        // Double / Single non-finite & whitespace boundaries
        string[] rejectedFloats = ["", "Infinity", "-Infinity", "+Infinity", "+INF", "inf", "nan", "-NaN", "+NaN", "\u221E", "-\u221E", "+\u221E", " 1.0", "1.0 ", "1e", ".", "1.5\0"];
        foreach (string token in rejectedFloats)
        {
            Assert.False(XmlScalar.TryParseDouble(token.AsSpan(), out _), $"Expected double reject: '{token}'");
            Assert.False(XmlScalar.TryParseSingle(token.AsSpan(), out _), $"Expected single reject: '{token}'");
            byte[] utf8 = Encoding.UTF8.GetBytes(token);
            Assert.False(XmlScalar.TryParseDouble(utf8, out _), $"Expected UTF-8 double reject: '{token}'");
            Assert.False(XmlScalar.TryParseSingle(utf8, out _), $"Expected UTF-8 single reject: '{token}'");
        }

        Assert.True(XmlScalar.TryParseDouble("INF".AsSpan(), out double dbl) && double.IsPositiveInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("-INF".AsSpan(), out dbl) && double.IsNegativeInfinity(dbl));
        Assert.True(XmlScalar.TryParseDouble("NaN".AsSpan(), out dbl) && double.IsNaN(dbl));
        Assert.True(XmlScalar.TryParseSingle("INF".AsSpan(), out float flt) && float.IsPositiveInfinity(flt));
        Assert.True(XmlScalar.TryParseSingle("-INF".AsSpan(), out flt) && float.IsNegativeInfinity(flt));
        Assert.True(XmlScalar.TryParseSingle("NaN".AsSpan(), out flt) && float.IsNaN(flt));

        // DateTimeOffset ASCII narrowing + non-ASCII rejection
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56Z".AsSpan(), out DateTimeOffset dto));
        Assert.Equal(2026, dto.Year);
        Assert.False(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56\u00E9".AsSpan(), out _));
    }

    [Fact]
    public void Scalar_TryFormatAsciiUtf8_ReturnsFalseSafelyOnShortBuffers()
    {
        Span<byte> tiny = stackalloc byte[2];
        Assert.False(Scalar.TryFormatAsciiUtf8(double.NegativeInfinity, typeof(double), tiny, out int written));
        Assert.Equal(0, written);
        Assert.False(Scalar.TryFormatAsciiUtf8(float.PositiveInfinity, typeof(float), tiny, out written));
        Assert.Equal(0, written);
        Assert.False(Scalar.TryFormatAsciiUtf8(Half.NegativeInfinity, typeof(Half), tiny, out written));
        Assert.Equal(0, written);
        Assert.False(Scalar.TryFormatAsciiUtf8(Half.NaN, typeof(Half), tiny, out written));
        Assert.Equal(0, written);
        Assert.False(Scalar.TryFormatAsciiUtf8(true, typeof(bool), tiny, out written));
        Assert.Equal(0, written);

        Span<byte> oneByte = stackalloc byte[1];
        Assert.False(Scalar.TryFormatAsciiUtf8(Half.NegativeZero, typeof(Half), oneByte, out written));
        Assert.Equal(0, written);

        Span<byte> buf = stackalloc byte[32];
        Assert.True(Scalar.TryFormatAsciiUtf8((Half)0.1, typeof(Half), buf, out written));
        Assert.Equal("0.1", Encoding.ASCII.GetString(buf[..written]));
        Assert.Equal("0.1", Scalar.Format((Half)0.1, typeof(Half)));
        Assert.True(Scalar.TryFormatAsciiUtf8(Half.MaxValue, typeof(Half), buf, out written));
        Assert.Equal("65500", Encoding.ASCII.GetString(buf[..written]));
        Assert.Equal("65500", Scalar.Format(Half.MaxValue, typeof(Half)));
    }

    [Theory]
    [InlineData("D")]
    [InlineData("N")]
    [InlineData("B")]
    [InlineData("P")]
    [InlineData("X")]
    public void FastXmlReader_TryReadGuid_ParsesAllStandardFormatsViaUtf8(string format)
    {
        Guid expected = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0");
        byte[] xml = Encoding.UTF8.GetBytes($"<GuidModel><Id>{expected.ToString(format)}</Id></GuidModel>");
        GuidModel parsed = Serializer.Deserialize<GuidModel>(xml)!;
        Assert.Equal(expected, parsed.Id);
    }

    [Fact]
    public void Utf8XmlPrimitives_TryAppendEntity_EncodesSupplementarySurrogatePair()
    {
        Span<char> dest = stackalloc char[4];
        int written = 0;
        Assert.True(Utf8XmlPrimitives.TryAppendEntity("#x1F600"u8, dest, ref written));
        Assert.Equal(2, written);
        Assert.Equal("\U0001F600", new string(dest[..written]));
    }

    [Fact]
    public void EncName_And_XmlId_And_XmlWhitespace_Boundaries()
    {
        Assert.True(Utf8XmlPrimitives.IsValidXmlEncodingName("UTF-8"));
        Assert.True(Utf8XmlPrimitives.IsValidXmlEncodingName("ISO_8859-1.test"u8));
        Assert.False(Utf8XmlPrimitives.IsValidXmlEncodingName("1UTF-8"));
        Assert.False(Utf8XmlPrimitives.IsValidXmlEncodingName("UTF 8"u8));
        Assert.Throws<ArgumentException>(() => new XmlDeclarationNode("1.0", "1bad"));
        Assert.Equal("UTF-8", new XmlDeclarationNode("1.0", "UTF-8").Encoding);

        Assert.Equal("abc", XmlWhitespace.Trim(" \t\r\nabc\r\n\t ".AsSpan()).ToString());
        Assert.True(XmlId.TryNormalizeAndValidate(" \t valid_id \n".AsSpan(), out string? id));
        Assert.Equal("valid_id", id);
        Assert.False(XmlId.TryNormalizeAndValidate("a b".AsSpan(), out _));
        Assert.Equal("a b", XmlId.NormalizePostCdata("  a   b  "));
        Assert.Same("already_clean", XmlId.NormalizePostCdata("already_clean"));
    }

    public sealed class GuidModel
    {
        public Guid Id { get; set; }
    }
}
