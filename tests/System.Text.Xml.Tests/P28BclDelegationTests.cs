using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Mtom;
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
    public void XmlScalar_TryParseDateTimeOffset_RejectsInvalidZones_AndAppliesDeterministicDefaultOffset()
    {
        foreach (string badZone in new[]
        {
            "2024-01-02T12:00:00+00:60",
            "2024-01-02T12:00:00-00:60",
            "2024-01-02T12:00:00+12:99",
            "2024-01-02T12:00:00-12:99",
            "2024-01-02T12:00:00+13:60",
            "2024-01-02T12:00:00-13:60",
            "2024-01-02T12:00:00+14:01",
            "2024-01-02T12:00:00-14:01",
            "2024-01-02T12:00:00+15:00",
            "2024-01-02T12:00:00-15:00",
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(badZone);
            Assert.False(XmlScalar.TryParseDateTimeOffset(utf8, out _), $"Expected UTF-8 reject: {badZone}");
            Assert.False(XmlScalar.TryParseDateTimeOffset(badZone.AsSpan(), out _), $"Expected char reject: {badZone}");
            Assert.False(XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out _), $"Expected UTF-8 defaultOffset reject: {badZone}");
            Assert.False(XmlScalar.TryParseDateTimeOffset(badZone.AsSpan(), TimeSpan.Zero, out _), $"Expected char defaultOffset reject: {badZone}");
            Assert.False(ScalarCalendar.TryParseDateTimeUtf8(utf8, out _), $"Expected UTF-8 DateTime reject: {badZone}");
        }

        // Valid extreme timezone boundaries (+14:00 / -14:00 / +13:59 / -13:59 / +00:00 / -00:00).
        foreach ((string lexical, TimeSpan expectedOffset) in new[]
        {
            ("2024-01-02T12:00:00+14:00", TimeSpan.FromHours(14)),
            ("2024-01-02T12:00:00-14:00", TimeSpan.FromHours(-14)),
            ("2024-01-02T12:00:00+13:59", new TimeSpan(13, 59, 0)),
            ("2024-01-02T12:00:00-13:59", new TimeSpan(-13, -59, 0)),
            ("2024-01-02T12:00:00+00:00", TimeSpan.Zero),
            ("2024-01-02T12:00:00-00:00", TimeSpan.Zero),
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            Assert.True(XmlScalar.TryParseDateTimeOffset(utf8, out DateTimeOffset dto8));
            Assert.True(XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), out DateTimeOffset dto16));
            Assert.True(XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.FromHours(2), out DateTimeOffset dtoDef8));
            Assert.True(XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), TimeSpan.FromHours(2), out DateTimeOffset dtoDef16));
            Assert.Equal(expectedOffset, dto8.Offset);
            Assert.Equal(expectedOffset, dto16.Offset);
            Assert.Equal(expectedOffset, dtoDef8.Offset);
            Assert.Equal(expectedOffset, dtoDef16.Offset);
        }

        // Deterministic zoneless boundary timestamps regardless of host timezone.
        foreach ((string lexical, DateTimeOffset expected) in new[]
        {
            ("0001-01-01T00:00:00", new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("9999-12-31T23:59:59", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
            ("9999-12-31T23:59:59.9999999", DateTimeOffset.MaxValue),
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            Assert.True(XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out DateTimeOffset v8));
            Assert.True(XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), TimeSpan.Zero, out DateTimeOffset v16));
            Assert.True(expected.EqualsExact(v8));
            Assert.True(expected.EqualsExact(v16));
        }

        // Non-zero defaultOffset applies only to zoneless inputs and enforces UTC tick bounds against defaultOffset.
        TimeSpan plusFiveThirty = new(5, 30, 0);
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56"u8, plusFiveThirty, out DateTimeOffset z8));
        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56".AsSpan(), plusFiveThirty, out DateTimeOffset z16));
        Assert.Equal(plusFiveThirty, z8.Offset);
        Assert.Equal(plusFiveThirty, z16.Offset);

        Assert.True(XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56Z"u8, plusFiveThirty, out DateTimeOffset explicitZ));
        Assert.Equal(TimeSpan.Zero, explicitZ.Offset);

        Assert.False(XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.FromHours(1), out _));
        Assert.False(XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.FromHours(-1), out _));
        Assert.True(XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.FromHours(-14), out DateTimeOffset minNeg14));
        Assert.Equal(TimeSpan.FromHours(-14), minNeg14.Offset);
        Assert.True(XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.FromHours(14), out DateTimeOffset maxPos14));
        Assert.Equal(TimeSpan.FromHours(14), maxPos14.Offset);

        // Long (> 128 chars) input exercises the pooled UTF-16 -> ASCII path.
        string longZoneless = "9999-12-31T23:59:59." + new string('0', 130);
        Assert.True(XmlScalar.TryParseDateTimeOffset(longZoneless.AsSpan(), TimeSpan.Zero, out DateTimeOffset longVal));
        Assert.True(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).EqualsExact(longVal));

        // Invalid defaultOffset fails fast with ArgumentOutOfRangeException for both UTF-8 and UTF-16.
        foreach (TimeSpan invalidDefault in new[]
        {
            TimeSpan.FromMinutes((14 * 60) + 1),
            TimeSpan.FromMinutes(-((14 * 60) + 1)),
            TimeSpan.FromHours(15),
            TimeSpan.FromHours(-15),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromTicks(1),
            TimeSpan.FromTicks(-1),
            TimeSpan.MinValue,
            TimeSpan.MaxValue,
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00"u8, invalidDefault, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00".AsSpan(), invalidDefault, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => XmlScalar.TryParseDateTimeOffset(""u8, invalidDefault, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => XmlScalar.TryParseDateTimeOffset(ReadOnlySpan<char>.Empty, invalidDefault, out _));
        }
    }

    [Fact]
    public void XmlScalar_TryParseDateOnly_EnforcesStrictFourDigitTimezoneFreeDates()
    {
        (string Lexical, DateOnly Expected)[] accepted =
        [
            ("0001-01-01", new DateOnly(1, 1, 1)),
            ("2024-02-29", new DateOnly(2024, 2, 29)),
            ("2026-03-15", new DateOnly(2026, 3, 15)),
            ("9999-12-31", new DateOnly(9999, 12, 31)),
        ];

        foreach ((string lexical, DateOnly expected) in accepted)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            Assert.True(XmlScalar.TryParseDateOnly(lexical.AsSpan(), out DateOnly cVal), $"Expected char accept: '{lexical}'");
            Assert.True(XmlScalar.TryParseDateOnly(utf8, out DateOnly bVal), $"Expected UTF-8 accept: '{lexical}'");
            Assert.Equal(expected, cVal);
            Assert.Equal(expected, bVal);
        }

        string[] rejected =
        [
            "",
            "0000-01-01",
            "2025-02-29",
            "2026-00-01",
            "2026-13-01",
            "2026-01-00",
            "2026-04-31",
            "2026-3-15",
            "2026/03/15",
            " 2026-03-15",
            "2026-03-15 ",
            "2026-03-15Z",
            "2026-03-15+02:00",
            "-0001-01-01",
            "10000-01-01",
            "+026-03-15",
            "2026-03-1\u00E9",
            "\u0662\u0660\u0662\u0666-03-15",
        ];

        foreach (string lexical in rejected)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            DateOnly cVal = new(2000, 1, 1);
            DateOnly bVal = new(2000, 1, 1);
            Assert.False(XmlScalar.TryParseDateOnly(lexical.AsSpan(), out cVal), $"Expected char reject: '{lexical}'");
            Assert.False(XmlScalar.TryParseDateOnly(utf8, out bVal), $"Expected UTF-8 reject: '{lexical}'");
            Assert.Equal(default, cVal);
            Assert.Equal(default, bVal);
        }
    }

    [Fact]
    public void XmlScalar_TryParseExactDecimal_EnforcesPrecisionScaleWhitespaceAndExponentRules()
    {
        static void AssertAccepted(string lexical, decimal expected, int? expectedScale = null, bool allowExponent = false)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            bool okUtf16 = allowExponent
                ? XmlScalar.TryParseExactDecimal(lexical.AsSpan(), allowExponent: true, out decimal v16)
                : XmlScalar.TryParseExactDecimal(lexical.AsSpan(), out v16);
            bool okUtf8 = allowExponent
                ? XmlScalar.TryParseExactDecimal(utf8, allowExponent: true, out decimal v8)
                : XmlScalar.TryParseExactDecimal(utf8, out v8);

            Assert.True(okUtf16, $"Expected UTF-16 accept (allowExponent={allowExponent}): '{lexical}'");
            Assert.True(okUtf8, $"Expected UTF-8 accept (allowExponent={allowExponent}): '{lexical}'");
            Assert.Equal(expected, v16);
            Assert.Equal(expected, v8);
            if (expectedScale is int scale)
            {
                Assert.Equal(scale, v16.Scale);
                Assert.Equal(scale, v8.Scale);
            }
        }

        static void AssertRejected(string lexical, bool allowExponent = false)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(lexical);
            decimal v16 = 99m;
            decimal v8 = 99m;
            bool okUtf16 = allowExponent
                ? XmlScalar.TryParseExactDecimal(lexical.AsSpan(), allowExponent: true, out v16)
                : XmlScalar.TryParseExactDecimal(lexical.AsSpan(), out v16);
            bool okUtf8 = allowExponent
                ? XmlScalar.TryParseExactDecimal(utf8, allowExponent: true, out v8)
                : XmlScalar.TryParseExactDecimal(utf8, out v8);

            Assert.False(okUtf16, $"Expected UTF-16 reject (allowExponent={allowExponent}): '{lexical}'");
            Assert.False(okUtf8, $"Expected UTF-8 reject (allowExponent={allowExponent}): '{lexical}'");
            Assert.Equal(0m, v16);
            Assert.Equal(0m, v8);
        }

        // 28 significant digit boundaries (accepted)
        AssertAccepted("9999999999999999999999999999", 9999999999999999999999999999m, 0);
        AssertAccepted("-9999999999999999999999999999", -9999999999999999999999999999m, 0);
        AssertAccepted("12345678901234567890.12345678", 12345678901234567890.12345678m, 8);
        AssertAccepted("0.1234567890123456789012345678", 0.1234567890123456789012345678m, 28);
        AssertAccepted("1234567890123456789012345678.00", 1234567890123456789012345678m, 1);

        // 29 significant digit boundaries (rejected, even when <= decimal.MaxValue)
        AssertRejected("12345678901234567890123456789");
        AssertRejected("79228162514264337593543950335");
        AssertRejected("12345678901234567890.123456789");
        AssertRejected("1.12345678901234567890123456789");
        AssertRejected("99999999999999999999999999999");

        // Scale-28 accepted vs scale-29 rounding-to-zero rejected
        AssertAccepted("0.0000000000000000000000000009", 0.0000000000000000000000000009m, 28);
        AssertAccepted("-0.0000000000000000000000000009", -0.0000000000000000000000000009m, 28);
        AssertRejected("0.00000000000000000000000000009");
        AssertRejected("0.00000000000000000000000000001");

        // Trailing and leading zeros (scale preserved when representable in System.Decimal)
        AssertAccepted("1.20", 1.20m, 2);
        AssertAccepted("0.000", 0.000m, 3);
        AssertAccepted("1.0000000000000000000000000000", 1m, 28);
        AssertAccepted("1.00000000000000000000000000000", 1m, 28);
        AssertAccepted("0.00000000000000000000000000000", 0m, 28);
        AssertAccepted("000000000000000000000000000000123.450", 123.450m, 3);
        AssertAccepted("10000000000000000000000000000", 10000000000000000000000000000m, 0);
        AssertAccepted("70000000000000000000000000000", 70000000000000000000000000000m, 0);
        AssertRejected("80000000000000000000000000000");

        // Signs, decimal point forms, and malformed tokens
        AssertAccepted("+42.5", 42.5m, 1);
        AssertAccepted("-42.5", -42.5m, 1);
        AssertAccepted(".5", 0.5m, 1);
        AssertAccepted("-.5", -0.5m, 1);
        AssertAccepted("+.5", 0.5m, 1);
        AssertAccepted("5.", 5m, 0);
        AssertAccepted("-5.", -5m, 0);
        AssertAccepted("-0", 0m, 0);
        AssertAccepted("+0", 0m, 0);
        AssertAccepted("-0.00", 0m, 2);

        foreach (string bad in new[]
        {
            "", "+", "-", ".", "+.", "-.", "++1", "--1", "1.2.3",
            "1,000.00", "1_000", "123abc",
            " 1.0", "1.0 ", "\t1.0", "1.0\r\n", "1 0",
            "1.5\0", "\01.5", "1\0.5",
            "\u0661", "\uFF11",
            "1e5", "1E5", "1e-2", "1.2e+3", "0e0",
        })
        {
            AssertRejected(bad);
        }

        // Opt-in scientific notation
        AssertAccepted("1e5", 100000m, allowExponent: true);
        AssertAccepted("1E-2", 0.01m, 2, allowExponent: true);
        AssertAccepted("1.20e-1", 0.12m, allowExponent: true);
        AssertAccepted("1.2e-27", 0.0000000000000000000000000012m, 28, allowExponent: true);
        AssertAccepted("1e-28", 0.0000000000000000000000000001m, 28, allowExponent: true);
        AssertAccepted("1e28", 10000000000000000000000000000m, 0, allowExponent: true);
        AssertAccepted("7e28", 70000000000000000000000000000m, 0, allowExponent: true);
        AssertAccepted("0.000000000000000000000000000001e30", 1m, allowExponent: true);
        AssertAccepted("0.000000000000000000000000000123e2", 0.0000000000000000000000000123m, 28, allowExponent: true);
        AssertAccepted("0e0", 0m, allowExponent: true);
        AssertAccepted("0e-5", 0m, allowExponent: true);
        AssertAccepted("0e500", 0m, allowExponent: true);
        AssertAccepted("-0.0e+2", 0m, allowExponent: true);

        foreach (string badExp in new[]
        {
            "1e-29", "1.2e-28", "8e28", "1e29",
            "1e", "1e+", "1e-", "1e1.5",
            "1e99999999999999999999", "0e99999999999999999999",
            "12345678901234567890123456789e0",
            " 1e2", "1e2 ", "1e2\0",
        })
        {
            AssertRejected(badExp, allowExponent: true);
        }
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

    [Fact]
    public void ReaderContentConversion_DecodeBase64List_CorrectnessAndBoundedAllocation()
    {
        var decoded = (byte[][])ReaderContentConversion.ChangeType("  AQ==\tAg==\r\nAw==  ", typeof(byte[][]));
        Assert.Equal(3, decoded.Length);
        Assert.Equal([1], decoded[0]);
        Assert.Equal([2], decoded[1]);
        Assert.Equal([3], decoded[2]);

        Assert.Empty((byte[][])ReaderContentConversion.ChangeType(" \t\r\n ", typeof(byte[][])));
        Assert.Throws<FormatException>(() => ReaderContentConversion.ChangeType("A", typeof(byte[][])));
        Assert.Throws<FormatException>(() => ReaderContentConversion.ChangeType("AQ== !!!", typeof(byte[][])));

        // Large (> 256 decoded bytes) item exercises ArrayPool path.
        byte[] largeExpected = new byte[400];
        for (int i = 0; i < largeExpected.Length; i++) largeExpected[i] = (byte)(i & 0xFF);
        string largeB64 = Convert.ToBase64String(largeExpected);
        var largeDecoded = (byte[][])ReaderContentConversion.ChangeType(largeB64 + " AQ==", typeof(byte[][]));
        Assert.Equal(2, largeDecoded.Length);
        Assert.Equal(largeExpected, largeDecoded[0]);
        Assert.Equal([1], largeDecoded[1]);

        // Warm up, then verify 20 items allocate only the outer array + 20 tiny byte[] items (no per-token strings).
        string twentyItems = string.Join(' ', Enumerable.Repeat("AQ==", 20));
        _ = ReaderContentConversion.ChangeType(twentyItems, typeof(byte[][]));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var list = (byte[][])ReaderContentConversion.ChangeType(twentyItems, typeof(byte[][]));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(20, list.Length);
        // 1 byte[20][] (~184 B) + 20 x byte[1] (~640 B) = ~824 B; allocating 20 temp strings would add ~640+ B.
        Assert.True(allocated <= 1024, $"Expected <= 1024 bytes for 20-item byte[][] decode, got {allocated}.");
    }

    [Fact]
    public void Utf8XmlReader_MultiSegmentReadOnlySequence_DecodesSplitEmojiAndLongText()
    {
        string longText = new string('x', 700) + "\U0001F600" + new string('y', 300);
        byte[] full = Encoding.UTF8.GetBytes($"<root>{longText}</root>");
        // Split right in the middle of the 4-byte UTF-8 sequence for U+1F600 (offset 6 + 700 + 2 = 708).
        var first = new ByteSegment(full.AsMemory(0, 708));
        var second = first.Append(full.AsMemory(708));
        var sequence = new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length);

        var reader = new Utf8XmlReader(sequence);
        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.Text, reader.TokenType);
        Assert.Equal(longText, reader.GetString());
    }

    [Fact]
    public async Task XmlTranscodingWriteStream_EmitsPreambleWithoutExtraAllocAndSkipsEmptyPreamble()
    {
        using var noBomTarget = new MemoryStream();
        await using (var noBom = new XmlTranscodingWriteStream(noBomTarget, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), emitPreamble: true))
        {
            await noBom.WriteAsync("<a/>"u8.ToArray());
            await noBom.FinishAsync();
        }
        Assert.Equal("<a/>"u8.ToArray(), noBomTarget.ToArray());

        using var bomTarget = new MemoryStream();
        await using (var withBom = new XmlTranscodingWriteStream(bomTarget, Encoding.UTF8, emitPreamble: true))
        {
            await withBom.WriteAsync("<a/>"u8.ToArray());
            await withBom.FinishAsync();
        }
        Assert.Equal([0xEF, 0xBB, 0xBF, (byte)'<', (byte)'a', (byte)'/', (byte)'>'], bomTarget.ToArray());
    }

    [Fact]
    public void Utf8XmlWriter_CharacterAndPredefinedEntityReferences_WriteDirectUtf8()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { LexicalMode = true }))
        {
            writer.StartElement("r");
            writer.CharacterReference(0x1F600);
            writer.PredefinedEntityReference("lt");
            writer.PredefinedEntityReference("gt");
            writer.PredefinedEntityReference("amp");
            writer.PredefinedEntityReference("apos");
            writer.PredefinedEntityReference("quot");
            writer.EndElement();
        }
        Assert.Equal("<r>&#x1F600;&lt;&gt;&amp;&apos;&quot;</r>", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void XmlDocument_NameCacheAndReflectionSafeNamespace_PreserveBehavior()
    {
        using var doc = XmlDocument.Parse("<root><item/><item/><item/></root>"u8);
        int count = 0;
        foreach (XmlElementView child in doc.RootElement.Elements())
        {
            Assert.Equal("item", child.LocalName);
            count++;
        }
        Assert.Equal(3, count);

        Assert.True(ReflectionFastCommon.IsSafeNamespace("urn:example:ns"));
        Assert.True(ReflectionFastCommon.IsSafeNamespace("urn:pua:\uE000:\uFFFD"));
        Assert.False(ReflectionFastCommon.IsSafeNamespace("urn:bad\x1F"));
        Assert.False(ReflectionFastCommon.IsSafeNamespace("urn:bad\uD800"));
        Assert.False(ReflectionFastCommon.IsSafeNamespace("urn:bad\uFFFE"));
        Assert.False(ReflectionFastCommon.IsSafeNamespace("urn:bad\uFFFF"));
    }

    [Fact]
    public void ReaderAtomTable_And_XmlByteReader_PrefixedNames_DeduplicateWithoutSubstringAllocations()
    {
        var table = new ReaderAtomTable();
        string first = table.Add("item");
        Assert.Same(first, table.Add("item".AsSpan()));
        Assert.Same(first, table.AddUtf8("item"u8));
        Assert.Same(first, table.Get("item"));
        Assert.Null(table.Get("missing"));

        // Verify repeat span Add allocates 0 bytes.
        ReadOnlySpan<char> spanKey = "item".AsSpan();
        long beforeAtom = GC.GetAllocatedBytesForCurrentThread();
        string second = table.Add(spanKey);
        long allocAtom = GC.GetAllocatedBytesForCurrentThread() - beforeAtom;
        Assert.Same(first, second);
        Assert.Equal(0, allocAtom);

        // Verify XmlByteReader prefixed element & attribute resolution works cleanly across repeated elements.
        var sb = new StringBuilder();
        sb.Append("<p:root xmlns:p=\"urn:test\" xml:lang=\"en\">");
        for (int i = 0; i < 32; i++)
            sb.Append("<p:item p:code=\"ok\"/>");
        sb.Append("</p:root>");
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());

        using var reader = new XmlByteReader(bytes);
        int itemCount = 0;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.LocalName, "item", StringComparison.Ordinal))
            {
                Assert.Equal("p", reader.Prefix);
                Assert.Equal("urn:test", reader.NamespaceURI);
                Assert.True(reader.MoveToFirstAttribute());
                Assert.Equal("code", reader.LocalName);
                Assert.Equal("p", reader.Prefix);
                Assert.Equal("urn:test", reader.NamespaceURI);
                Assert.Equal("ok", reader.Value);
                Assert.True(reader.MoveToElement());
                itemCount++;
            }
        }
        Assert.Equal(32, itemCount);
    }

    [Fact]
    public void StandardXmlReader_ParseQName_UsesSpanLookupAndPreservesExternalResolver()
    {
        const string xml = "<r xmlns:a=\"urn:alpha\" xmlns:b=\"urn:beta\">a:one b:two a:three</r>";
        var options = new XmlSerializerOptions();
        using CoreXmlReader reader = options.CreateReader(new StringReader(xml));
        Assert.True(reader.Read());
        var list = (XmlExpandedName[])reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!);
        Assert.Equal(3, list.Length);
        Assert.Equal(new XmlExpandedName("one", "urn:alpha"), list[0]);
        Assert.Equal(new XmlExpandedName("two", "urn:beta"), list[1]);
        Assert.Equal(new XmlExpandedName("three", "urn:alpha"), list[2]);

        // External custom resolver still receives the prefix string and wins over reader scope.
        using CoreXmlReader reader2 = options.CreateReader(new StringReader("<r>ext:val</r>"));
        Assert.True(reader2.Read());
        var custom = new SinglePrefixResolver("ext", "urn:custom");
        var qname = (XmlExpandedName)reader2.ReadElementContentAs(typeof(XmlExpandedName), custom);
        Assert.Equal(new XmlExpandedName("val", "urn:custom"), qname);
    }

    [Fact]
    public void Utf8XmlWriter_AttributeUtf8_NonNamespaceMode_RejectsDuplicatesAcrossSmallAndLargeSets()
    {
        // Small list (<= 8 attributes) duplicate rejection (ASCII + non-ASCII UTF-8)
        var buf1 = new ArrayBufferWriter<byte>();
        using (var w1 = new Utf8XmlWriter(buf1, new XmlWriterOptions { NamespaceMode = false }))
        {
            w1.StartElement("r");
            w1.AttributeUtf8("a"u8, "1"u8);
            w1.AttributeUtf8("caf\u00E9"u8, "ok"u8);
            Assert.Throws<ArgumentException>(() => w1.AttributeUtf8("a"u8, "2"u8));
        }
        var bufNonAscii = new ArrayBufferWriter<byte>();
        using (var wNonAscii = new Utf8XmlWriter(bufNonAscii, new XmlWriterOptions { NamespaceMode = false }))
        {
            wNonAscii.StartElement("r");
            wNonAscii.AttributeUtf8("caf\u00E9"u8, "1"u8);
            Assert.Throws<ArgumentException>(() => wNonAscii.AttributeUtf8("caf\u00E9"u8, "2"u8));
        }

        // Large HashSet (> 8 attributes) duplicate rejection via GetAlternateLookup
        var buf2 = new ArrayBufferWriter<byte>();
        using (var w2 = new Utf8XmlWriter(buf2, new XmlWriterOptions { NamespaceMode = false }))
        {
            w2.StartElement("r");
            for (int i = 0; i < 10; i++)
                w2.AttributeUtf8(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"a{i}")), "v"u8);
            Assert.Throws<ArgumentException>(() => w2.AttributeUtf8("a5"u8, "dup"u8));
        }
    }

    [Fact]
    public void XmlInMemoryXopResolver_TryOpenAttachment_DoesNotCopyPayloadAndHidesBackingBuffer()
    {
        byte[] payload = new byte[64 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);
        var resolver = new XmlInMemoryXopResolver();
        string cid = resolver.RegisterAttachment(payload, "application/octet-stream");

        // Warm up, then assert TryOpenAttachment does not allocate a 64 KiB copy.
        Assert.True(resolver.TryOpenAttachment(cid, out Stream? warm));
        warm.Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(resolver.TryOpenAttachment(cid, out Stream? stream));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        using (stream)
        {
            Assert.True(allocated < 1024, $"Expected < 1024 bytes for TryOpenAttachment, got {allocated}.");
            MemoryStream ms = Assert.IsType<MemoryStream>(stream);
            Assert.False(ms.TryGetBuffer(out _));
            Assert.Equal(payload.Length, ms.Length);
            byte[] readBack = new byte[payload.Length];
            ms.ReadExactly(readBack);
            Assert.Equal(payload, readBack);
        }
    }

    [Fact]
    public void XmlXopCid_StrictPercentDecodingAndFormatting_RejectsMalformedAndNonAscii()
    {
        Assert.Equal("part#1/a@example.com", XmlXopCid.ParseCidHref("cid:part%231%2Fa@example.com"));
        Assert.Equal("cid:part%231%2Fa@example.com", XmlXopCid.FormatCidHref("part#1/a@example.com"));
        Assert.Equal("cid:plain_id-1@example.com", XmlXopCid.FormatCidHref("plain_id-1@example.com"));

        // Pooled (> 256 chars) percent-encoded CID
        string longPrefix = new string('a', 300);
        Assert.Equal(longPrefix + "#1", XmlXopCid.ParseCidHref("cid:" + longPrefix + "%231"));

        string[] rejected = ["cid:bad%", "cid:bad%2", "cid:bad%ZZ", "cid:bad%80", "cid:bad%FF", "cid:bad%00", "cid:bad%20", "cid:a..b"];
        foreach (string href in rejected)
        {
            Assert.False(XmlXopCid.TryParseCidHref(href, out _), $"Expected reject: {href}");
            Assert.Throws<XmlProcessingException>(() => XmlXopCid.ParseCidHref(href));
        }
    }

    [Fact]
    public void XmlByteReader_NumericCharReferences_PreserveLeadingZerosAndRangeChecks()
    {
        byte[] ok = Encoding.UTF8.GetBytes("<r>&#0000000000000000000065;&#x00000000000000001f600;</r>");
        using var reader = new XmlByteReader(ok);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal("A\U0001F600", reader.Value);

        byte[] overflow = Encoding.UTF8.GetBytes("<r>&#999999999999999999999999;</r>");
        Assert.ThrowsAny<Exception>(() =>
        {
            using var r = new XmlByteReader(overflow);
            while (r.Read()) { }
        });

        byte[] zero = Encoding.UTF8.GetBytes("<r>&#0000;</r>");
        Assert.ThrowsAny<Exception>(() =>
        {
            using var r = new XmlByteReader(zero);
            while (r.Read()) { }
        });
    }

    private sealed class SinglePrefixResolver(string prefix, string uri) : ICoreXmlNamespaceResolver
    {
        public IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
            new Dictionary<string, string>(StringComparer.Ordinal) { [prefix] = uri };

        public string? LookupNamespace(string p) =>
            string.Equals(p, prefix, StringComparison.Ordinal) ? uri : null;

        public string? LookupPrefix(string namespaceName) =>
            string.Equals(namespaceName, uri, StringComparison.Ordinal) ? prefix : null;
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    public sealed class GuidModel
    {
        public Guid Id { get; set; }
    }
}
