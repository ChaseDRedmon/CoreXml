using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.Internal.Reader;
using CoreXml.Mtom;
using CoreXml.Nodes;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class P28BclDelegationTests
{
    [Test]
    public void ScalarCalendar_FormatDateTime_UsesStandardKSpecifierAcrossKinds()
    {
        var utc = new DateTime(2026, 5, 1, 12, 34, 56, 700, DateTimeKind.Utc);
        ScalarCalendar.Format(utc).ShouldBe("2026-05-01T12:34:56.7Z");

        var unspec = new DateTime(2026, 5, 1, 12, 34, 56, DateTimeKind.Unspecified);
        ScalarCalendar.Format(unspec).ShouldBe("2026-05-01T12:34:56");

        var local = new DateTime(2026, 5, 1, 12, 34, 56, DateTimeKind.Local);
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(local);
        string expectedOffset = (offset < TimeSpan.Zero ? "-" : "+")
            + offset.Duration().Hours.ToString("D2", CultureInfo.InvariantCulture) + ":"
            + offset.Duration().Minutes.ToString("D2", CultureInfo.InvariantCulture);
        ScalarCalendar.Format(local).ShouldBe("2026-05-01T12:34:56" + expectedOffset);
    }

    [Test]
    public void XmlScalar_StrictLexicalBoundaries_MatchXsdForUtf8AndChars()
    {
        // Int64 / UInt64
        (XmlScalar.TryParseInt64("-42".AsSpan(), out long i64) && i64 == -42).ShouldBeTrue();
        (XmlScalar.TryParseInt64("+42".AsSpan(), out i64) && i64 == 42).ShouldBeTrue();
        XmlScalar.TryParseInt64(" 42".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseInt64("+".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseInt64("".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseInt64("42\0".AsSpan(), out _).ShouldBeFalse();

        (XmlScalar.TryParseUInt64("+42".AsSpan(), out ulong u64) && u64 == 42).ShouldBeTrue();
        (XmlScalar.TryParseUInt64("0".AsSpan(), out u64) && u64 == 0).ShouldBeTrue();
        XmlScalar.TryParseUInt64("-0".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("-1".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("++1".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("+".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64(" 42".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("42\0".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("+42\0".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseUInt64("-0"u8, out _).ShouldBeFalse();

        // Decimal
        (XmlScalar.TryParseDecimal(".5"u8, out decimal d) && d == 0.5m).ShouldBeTrue();
        (XmlScalar.TryParseDecimal("5."u8, out d) && d == 5m).ShouldBeTrue();
        (XmlScalar.TryParseDecimal(".5".AsSpan(), out d) && d == 0.5m).ShouldBeTrue();
        (XmlScalar.TryParseDecimal("5.".AsSpan(), out d) && d == 5m).ShouldBeTrue();
        XmlScalar.TryParseDecimal("1e5"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("1E5"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("1e5".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("."u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal(".".AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal(" 1.0"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("1.5\0"u8, out _).ShouldBeFalse();
        XmlScalar.TryParseDecimal("1.5\0".AsSpan(), out _).ShouldBeFalse();

        // Double / Single non-finite & whitespace boundaries
        string[] rejectedFloats = ["", "Infinity", "-Infinity", "+Infinity", "+INF", "inf", "nan", "-NaN", "+NaN", "\u221E", "-\u221E", "+\u221E", " 1.0", "1.0 ", "1e", ".", "1.5\0"];
        foreach (string token in rejectedFloats)
        {
            XmlScalar.TryParseDouble(token.AsSpan(), out _).ShouldBeFalse($"Expected double reject: '{token}'");
            XmlScalar.TryParseSingle(token.AsSpan(), out _).ShouldBeFalse($"Expected single reject: '{token}'");
            byte[] utf8 = Encoding.UTF8.GetBytes(token);
            XmlScalar.TryParseDouble(utf8, out _).ShouldBeFalse($"Expected UTF-8 double reject: '{token}'");
            XmlScalar.TryParseSingle(utf8, out _).ShouldBeFalse($"Expected UTF-8 single reject: '{token}'");
        }

        (XmlScalar.TryParseDouble("INF".AsSpan(), out double dbl) && double.IsPositiveInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("-INF".AsSpan(), out dbl) && double.IsNegativeInfinity(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseDouble("NaN".AsSpan(), out dbl) && double.IsNaN(dbl)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("INF".AsSpan(), out float flt) && float.IsPositiveInfinity(flt)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("-INF".AsSpan(), out flt) && float.IsNegativeInfinity(flt)).ShouldBeTrue();
        (XmlScalar.TryParseSingle("NaN".AsSpan(), out flt) && float.IsNaN(flt)).ShouldBeTrue();

        // DateTimeOffset ASCII narrowing + non-ASCII rejection
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56Z".AsSpan(), out DateTimeOffset dto).ShouldBeTrue();
        dto.Year.ShouldBe(2026);
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56\u00E9".AsSpan(), out _).ShouldBeFalse();
    }

    [Test]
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
            XmlScalar.TryParseDateTimeOffset(utf8, out _).ShouldBeFalse($"Expected UTF-8 reject: {badZone}");
            XmlScalar.TryParseDateTimeOffset(badZone.AsSpan(), out _).ShouldBeFalse($"Expected char reject: {badZone}");
            XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out _).ShouldBeFalse($"Expected UTF-8 defaultOffset reject: {badZone}");
            XmlScalar.TryParseDateTimeOffset(badZone.AsSpan(), TimeSpan.Zero, out _).ShouldBeFalse($"Expected char defaultOffset reject: {badZone}");
            ScalarCalendar.TryParseDateTimeUtf8(utf8, out _).ShouldBeFalse($"Expected UTF-8 DateTime reject: {badZone}");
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
            XmlScalar.TryParseDateTimeOffset(utf8, out DateTimeOffset dto8).ShouldBeTrue();
            XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), out DateTimeOffset dto16).ShouldBeTrue();
            XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.FromHours(2), out DateTimeOffset dtoDef8).ShouldBeTrue();
            XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), TimeSpan.FromHours(2), out DateTimeOffset dtoDef16).ShouldBeTrue();
            dto8.Offset.ShouldBe(expectedOffset);
            dto16.Offset.ShouldBe(expectedOffset);
            dtoDef8.Offset.ShouldBe(expectedOffset);
            dtoDef16.Offset.ShouldBe(expectedOffset);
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
            XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out DateTimeOffset v8).ShouldBeTrue();
            XmlScalar.TryParseDateTimeOffset(lexical.AsSpan(), TimeSpan.Zero, out DateTimeOffset v16).ShouldBeTrue();
            expected.EqualsExact(v8).ShouldBeTrue();
            expected.EqualsExact(v16).ShouldBeTrue();
        }

        // Non-zero defaultOffset applies only to zoneless inputs and enforces UTC tick bounds against defaultOffset.
        TimeSpan plusFiveThirty = new(5, 30, 0);
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56"u8, plusFiveThirty, out DateTimeOffset z8).ShouldBeTrue();
        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56".AsSpan(), plusFiveThirty, out DateTimeOffset z16).ShouldBeTrue();
        z8.Offset.ShouldBe(plusFiveThirty);
        z16.Offset.ShouldBe(plusFiveThirty);

        XmlScalar.TryParseDateTimeOffset("2026-05-01T12:34:56Z"u8, plusFiveThirty, out DateTimeOffset explicitZ).ShouldBeTrue();
        explicitZ.Offset.ShouldBe(TimeSpan.Zero);

        XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.FromHours(1), out _).ShouldBeFalse();
        XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.FromHours(-1), out _).ShouldBeFalse();
        XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.FromHours(-14), out DateTimeOffset minNeg14).ShouldBeTrue();
        minNeg14.Offset.ShouldBe(TimeSpan.FromHours(-14));
        XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.FromHours(14), out DateTimeOffset maxPos14).ShouldBeTrue();
        maxPos14.Offset.ShouldBe(TimeSpan.FromHours(14));

        // Long (> 128 chars) input exercises the pooled UTF-16 -> ASCII path.
        string longZoneless = "9999-12-31T23:59:59." + new string('0', 130);
        XmlScalar.TryParseDateTimeOffset(longZoneless.AsSpan(), TimeSpan.Zero, out DateTimeOffset longVal).ShouldBeTrue();
        new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).EqualsExact(longVal).ShouldBeTrue();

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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => _ = XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00"u8, invalidDefault, out _));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => _ = XmlScalar.TryParseDateTimeOffset("2026-05-01T12:00:00".AsSpan(), invalidDefault, out _));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => _ = XmlScalar.TryParseDateTimeOffset(""u8, invalidDefault, out _));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => _ = XmlScalar.TryParseDateTimeOffset(ReadOnlySpan<char>.Empty, invalidDefault, out _));
        }
    }

    [Test]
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
            XmlScalar.TryParseDateOnly(lexical.AsSpan(), out DateOnly cVal).ShouldBeTrue($"Expected char accept: '{lexical}'");
            XmlScalar.TryParseDateOnly(utf8, out DateOnly bVal).ShouldBeTrue($"Expected UTF-8 accept: '{lexical}'");
            cVal.ShouldBe(expected);
            bVal.ShouldBe(expected);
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
            XmlScalar.TryParseDateOnly(lexical.AsSpan(), out cVal).ShouldBeFalse($"Expected char reject: '{lexical}'");
            XmlScalar.TryParseDateOnly(utf8, out bVal).ShouldBeFalse($"Expected UTF-8 reject: '{lexical}'");
            cVal.ShouldBe(default);
            bVal.ShouldBe(default);
        }
    }

    [Test]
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

            okUtf16.ShouldBeTrue($"Expected UTF-16 accept (allowExponent={allowExponent}): '{lexical}'");
            okUtf8.ShouldBeTrue($"Expected UTF-8 accept (allowExponent={allowExponent}): '{lexical}'");
            v16.ShouldBe(expected);
            v8.ShouldBe(expected);
            if (expectedScale is int scale)
            {
                v16.Scale.ShouldBe((byte)scale);
                v8.Scale.ShouldBe((byte)scale);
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

            okUtf16.ShouldBeFalse($"Expected UTF-16 reject (allowExponent={allowExponent}): '{lexical}'");
            okUtf8.ShouldBeFalse($"Expected UTF-8 reject (allowExponent={allowExponent}): '{lexical}'");
            v16.ShouldBe(0m);
            v8.ShouldBe(0m);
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

    [Test]
    public void Scalar_TryFormatAsciiUtf8_ReturnsFalseSafelyOnShortBuffers()
    {
        Span<byte> tiny = stackalloc byte[2];
        Scalar.TryFormatAsciiUtf8(double.NegativeInfinity, typeof(double), tiny, out int written).ShouldBeFalse();
        written.ShouldBe(0);
        Scalar.TryFormatAsciiUtf8(float.PositiveInfinity, typeof(float), tiny, out written).ShouldBeFalse();
        written.ShouldBe(0);
        Scalar.TryFormatAsciiUtf8(Half.NegativeInfinity, typeof(Half), tiny, out written).ShouldBeFalse();
        written.ShouldBe(0);
        Scalar.TryFormatAsciiUtf8(Half.NaN, typeof(Half), tiny, out written).ShouldBeFalse();
        written.ShouldBe(0);
        Scalar.TryFormatAsciiUtf8(true, typeof(bool), tiny, out written).ShouldBeFalse();
        written.ShouldBe(0);

        Span<byte> oneByte = stackalloc byte[1];
        Scalar.TryFormatAsciiUtf8(Half.NegativeZero, typeof(Half), oneByte, out written).ShouldBeFalse();
        written.ShouldBe(0);

        Span<byte> buf = stackalloc byte[32];
        Scalar.TryFormatAsciiUtf8((Half)0.1, typeof(Half), buf, out written).ShouldBeTrue();
        Encoding.ASCII.GetString(buf[..written]).ShouldBe("0.1");
        Scalar.Format((Half)0.1, typeof(Half)).ShouldBe("0.1");
        Scalar.TryFormatAsciiUtf8(Half.MaxValue, typeof(Half), buf, out written).ShouldBeTrue();
        Encoding.ASCII.GetString(buf[..written]).ShouldBe("65500");
        Scalar.Format(Half.MaxValue, typeof(Half)).ShouldBe("65500");
    }
    [TestCase("D")]
    [TestCase("N")]
    [TestCase("B")]
    [TestCase("P")]
    [TestCase("X")]
    public void FastXmlReader_TryReadGuid_ParsesAllStandardFormatsViaUtf8(string format)
    {
        Guid expected = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0");
        byte[] xml = Encoding.UTF8.GetBytes($"<GuidModel><Id>{expected.ToString(format)}</Id></GuidModel>");
        GuidModel parsed = Serializer.Deserialize<GuidModel>(xml)!;
        parsed.Id.ShouldBe(expected);
    }

    [Test]
    public void Utf8XmlPrimitives_TryAppendEntity_EncodesSupplementarySurrogatePair()
    {
        Span<char> dest = stackalloc char[4];
        int written = 0;
        Utf8XmlPrimitives.TryAppendEntity("#x1F600"u8, dest, ref written).ShouldBeTrue();
        written.ShouldBe(2);
        new string(dest[..written]).ShouldBe("\U0001F600");
    }

    [Test]
    public void EncName_And_XmlId_And_XmlWhitespace_Boundaries()
    {
        Utf8XmlPrimitives.IsValidXmlEncodingName("UTF-8").ShouldBeTrue();
        Utf8XmlPrimitives.IsValidXmlEncodingName("ISO_8859-1.test"u8).ShouldBeTrue();
        Utf8XmlPrimitives.IsValidXmlEncodingName("1UTF-8").ShouldBeFalse();
        Utf8XmlPrimitives.IsValidXmlEncodingName("UTF 8"u8).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlDeclarationNode("1.0", "1bad"));
        new XmlDeclarationNode("1.0", "UTF-8").Encoding.ShouldBe("UTF-8");

        XmlWhitespace.Trim(" \t\r\nabc\r\n\t ".AsSpan()).ToString().ShouldBe("abc");
        XmlId.TryNormalizeAndValidate(" \t valid_id \n".AsSpan(), out string? id).ShouldBeTrue();
        id.ShouldBe("valid_id");
        XmlId.TryNormalizeAndValidate("a b".AsSpan(), out _).ShouldBeFalse();
        XmlId.NormalizePostCdata("  a   b  ").ShouldBe("a b");
        XmlId.NormalizePostCdata("already_clean").ShouldBeSameAs("already_clean");
    }

    [Test]
    public void ReaderContentConversion_DecodeBase64List_CorrectnessAndBoundedAllocation()
    {
        var decoded = (byte[][])ReaderContentConversion.ChangeType("  AQ==\tAg==\r\nAw==  ", typeof(byte[][]));
        decoded.Length.ShouldBe(3);
        decoded[0].ShouldBe([1]);
        decoded[1].ShouldBe([2]);
        decoded[2].ShouldBe([3]);

        ((byte[][])ReaderContentConversion.ChangeType(" \t\r\n ", typeof(byte[][]))).ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReaderContentConversion.ChangeType("A", typeof(byte[][])));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReaderContentConversion.ChangeType("AQ== !!!", typeof(byte[][])));

        // Large (> 256 decoded bytes) item exercises ArrayPool path.
        byte[] largeExpected = new byte[400];
        for (int i = 0; i < largeExpected.Length; i++) largeExpected[i] = (byte)(i & 0xFF);
        string largeB64 = Convert.ToBase64String(largeExpected);
        var largeDecoded = (byte[][])ReaderContentConversion.ChangeType(largeB64 + " AQ==", typeof(byte[][]));
        largeDecoded.Length.ShouldBe(2);
        largeDecoded[0].ShouldBe(largeExpected);
        largeDecoded[1].ShouldBe([1]);

        // Warm up, then verify 20 items allocate only the outer array + 20 tiny byte[] items (no per-token strings).
        string twentyItems = string.Join(' ', Enumerable.Repeat("AQ==", 20));
        _ = ReaderContentConversion.ChangeType(twentyItems, typeof(byte[][]));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var list = (byte[][])ReaderContentConversion.ChangeType(twentyItems, typeof(byte[][]));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        list.Length.ShouldBe(20);
        // 1 byte[20][] (~184 B) + 20 x byte[1] (~640 B) = ~824 B; allocating 20 temp strings would add ~640+ B.
        (allocated <= 1024).ShouldBeTrue($"Expected <= 1024 bytes for 20-item byte[][] decode, got {allocated}.");
    }

    [Test]
    public void Utf8XmlReader_MultiSegmentReadOnlySequence_DecodesSplitEmojiAndLongText()
    {
        string longText = new string('x', 700) + "\U0001F600" + new string('y', 300);
        byte[] full = Encoding.UTF8.GetBytes($"<root>{longText}</root>");
        // Split right in the middle of the 4-byte UTF-8 sequence for U+1F600 (offset 6 + 700 + 2 = 708).
        var first = new ByteSegment(full.AsMemory(0, 708));
        var second = first.Append(full.AsMemory(708));
        var sequence = new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length);

        var reader = new Utf8XmlReader(sequence);
        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.Text);
        reader.GetString().ShouldBe(longText);
    }

    [Test]
    public async Task XmlTranscodingWriteStream_EmitsPreambleWithoutExtraAllocAndSkipsEmptyPreamble()
    {
        using var noBomTarget = new MemoryStream();
        await using (var noBom = new XmlTranscodingWriteStream(noBomTarget, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), emitPreamble: true))
        {
            await noBom.WriteAsync("<a/>"u8.ToArray());
            await noBom.FinishAsync();
        }
        noBomTarget.ToArray().ShouldBe("<a/>"u8.ToArray());

        using var bomTarget = new MemoryStream();
        await using (var withBom = new XmlTranscodingWriteStream(bomTarget, Encoding.UTF8, emitPreamble: true))
        {
            await withBom.WriteAsync("<a/>"u8.ToArray());
            await withBom.FinishAsync();
        }
        bomTarget.ToArray().ShouldBe([0xEF, 0xBB, 0xBF, (byte)'<', (byte)'a', (byte)'/', (byte)'>']);
    }

    [Test]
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
        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldBe("<r>&#x1F600;&lt;&gt;&amp;&apos;&quot;</r>");
    }

    [Test]
    public void XmlDocument_NameCacheAndReflectionSafeNamespace_PreserveBehavior()
    {
        using var doc = XmlDocument.Parse("<root><item/><item/><item/></root>"u8);
        int count = 0;
        foreach (XmlElementView child in doc.RootElement.Elements())
        {
            child.LocalName.ShouldBe("item");
            count++;
        }
        count.ShouldBe(3);

        ReflectionFastCommon.IsSafeNamespace("urn:example:ns").ShouldBeTrue();
        ReflectionFastCommon.IsSafeNamespace("urn:pua:\uE000:\uFFFD").ShouldBeTrue();
        ReflectionFastCommon.IsSafeNamespace("urn:bad\x1F").ShouldBeFalse();
        ReflectionFastCommon.IsSafeNamespace("urn:bad\uD800").ShouldBeFalse();
        ReflectionFastCommon.IsSafeNamespace("urn:bad\uFFFE").ShouldBeFalse();
        ReflectionFastCommon.IsSafeNamespace("urn:bad\uFFFF").ShouldBeFalse();
    }

    [Test]
    public void ReaderAtomTable_And_XmlByteReader_PrefixedNames_DeduplicateWithoutSubstringAllocations()
    {
        var table = new ReaderAtomTable();
        string first = table.Add("item");
        table.Add("item".AsSpan()).ShouldBeSameAs(first);
        table.AddUtf8("item"u8).ShouldBeSameAs(first);
        table.Get("item").ShouldBeSameAs(first);
        table.Get("missing").ShouldBeNull();

        // Verify repeat span Add allocates 0 bytes.
        ReadOnlySpan<char> spanKey = "item".AsSpan();
        long beforeAtom = GC.GetAllocatedBytesForCurrentThread();
        string second = table.Add(spanKey);
        long allocAtom = GC.GetAllocatedBytesForCurrentThread() - beforeAtom;
        second.ShouldBeSameAs(first);
        allocAtom.ShouldBe(0);

        // Verify Utf8CoreXmlReader prefixed element & attribute resolution works cleanly across repeated elements.
        var sb = new StringBuilder();
        sb.Append("<p:root xmlns:p=\"urn:test\" xml:lang=\"en\">");
        for (int i = 0; i < 32; i++)
            sb.Append("<p:item p:code=\"ok\"/>");
        sb.Append("</p:root>");
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());

        using var reader = new Utf8CoreXmlReader(bytes);
        int itemCount = 0;
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.Element && string.Equals(reader.LocalName, "item", StringComparison.Ordinal))
            {
                reader.Prefix.ShouldBe("p");
                reader.NamespaceURI.ShouldBe("urn:test");
                reader.MoveToFirstAttribute().ShouldBeTrue();
                reader.LocalName.ShouldBe("code");
                reader.Prefix.ShouldBe("p");
                reader.NamespaceURI.ShouldBe("urn:test");
                reader.Value.ShouldBe("ok");
                reader.MoveToElement().ShouldBeTrue();
                itemCount++;
            }
        }
        itemCount.ShouldBe(32);
    }

    [Test]
    public void StandardXmlReader_ParseQName_UsesSpanLookupAndPreservesExternalResolver()
    {
        const string xml = "<r xmlns:a=\"urn:alpha\" xmlns:b=\"urn:beta\">a:one b:two a:three</r>";
        var options = new XmlSerializerOptions();
        using CoreXmlReader reader = options.CreateReader(new StringReader(xml));
        reader.Read().ShouldBeTrue();
        var list = (XmlExpandedName[])reader.ReadElementContentAs(typeof(XmlExpandedName[]), null!);
        list.Length.ShouldBe(3);
        list[0].ShouldBe(new XmlExpandedName("one", "urn:alpha"));
        list[1].ShouldBe(new XmlExpandedName("two", "urn:beta"));
        list[2].ShouldBe(new XmlExpandedName("three", "urn:alpha"));

        // External custom resolver still receives the prefix string and wins over reader scope.
        using CoreXmlReader reader2 = options.CreateReader(new StringReader("<r>ext:val</r>"));
        reader2.Read().ShouldBeTrue();
        var custom = new SinglePrefixResolver("ext", "urn:custom");
        var qname = (XmlExpandedName)reader2.ReadElementContentAs(typeof(XmlExpandedName), custom);
        qname.ShouldBe(new XmlExpandedName("val", "urn:custom"));
    }

    [Test]
    public void Utf8XmlWriter_AttributeUtf8_NonNamespaceMode_RejectsDuplicatesAcrossSmallAndLargeSets()
    {
        // Small list (<= 8 attributes) duplicate rejection (ASCII + non-ASCII UTF-8)
        var buf1 = new ArrayBufferWriter<byte>();
        using (var w1 = new Utf8XmlWriter(buf1, new XmlWriterOptions { NamespaceMode = false }))
        {
            w1.StartElement("r");
            w1.AttributeUtf8("a"u8, "1"u8);
            w1.AttributeUtf8("caf\u00E9"u8, "ok"u8);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w1.AttributeUtf8("a"u8, "2"u8));
        }
        var bufNonAscii = new ArrayBufferWriter<byte>();
        using (var wNonAscii = new Utf8XmlWriter(bufNonAscii, new XmlWriterOptions { NamespaceMode = false }))
        {
            wNonAscii.StartElement("r");
            wNonAscii.AttributeUtf8("caf\u00E9"u8, "1"u8);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wNonAscii.AttributeUtf8("caf\u00E9"u8, "2"u8));
        }

        // Large HashSet (> 8 attributes) duplicate rejection via GetAlternateLookup
        var buf2 = new ArrayBufferWriter<byte>();
        using (var w2 = new Utf8XmlWriter(buf2, new XmlWriterOptions { NamespaceMode = false }))
        {
            w2.StartElement("r");
            for (int i = 0; i < 10; i++)
                w2.AttributeUtf8(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"a{i}")), "v"u8);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w2.AttributeUtf8("a5"u8, "dup"u8));
        }
    }

    [Test]
    public void XmlInMemoryXopResolver_TryOpenAttachment_DoesNotCopyPayloadAndHidesBackingBuffer()
    {
        byte[] payload = new byte[64 * 1024];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);
        var resolver = new XmlInMemoryXopResolver();
        string cid = resolver.RegisterAttachment(payload, "application/octet-stream");

        // Warm up, then assert TryOpenAttachment does not allocate a 64 KiB copy.
        resolver.TryOpenAttachment(cid, out Stream? warm).ShouldBeTrue();
        warm.Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        resolver.TryOpenAttachment(cid, out Stream? stream).ShouldBeTrue();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        using (stream)
        {
            (allocated < 1024).ShouldBeTrue($"Expected < 1024 bytes for TryOpenAttachment, got {allocated}.");
            MemoryStream ms = stream.ShouldBeOfType<MemoryStream>();
            ms.TryGetBuffer(out _).ShouldBeFalse();
            ms.Length.ShouldBe(payload.Length);
            byte[] readBack = new byte[payload.Length];
            ms.ReadExactly(readBack);
            readBack.ShouldBe(payload);
        }
    }

    [Test]
    public void XmlXopCid_StrictPercentDecodingAndFormatting_RejectsMalformedAndNonAscii()
    {
        XmlXopCid.ParseCidHref("cid:part%231%2Fa@example.com").ShouldBe("part#1/a@example.com");
        XmlXopCid.FormatCidHref("part#1/a@example.com").ShouldBe("cid:part%231%2Fa@example.com");
        XmlXopCid.FormatCidHref("plain_id-1@example.com").ShouldBe("cid:plain_id-1@example.com");

        // Pooled (> 256 chars) percent-encoded CID
        string longPrefix = new string('a', 300);
        XmlXopCid.ParseCidHref("cid:" + longPrefix + "%231").ShouldBe(longPrefix + "#1");

        string[] rejected = ["cid:bad%", "cid:bad%2", "cid:bad%ZZ", "cid:bad%80", "cid:bad%FF", "cid:bad%00", "cid:bad%20", "cid:a..b"];
        foreach (string href in rejected)
        {
            XmlXopCid.TryParseCidHref(href, out _).ShouldBeFalse($"Expected reject: {href}");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlXopCid.ParseCidHref(href));
        }
    }

    [Test]
    public void XmlByteReader_NumericCharReferences_PreserveLeadingZerosAndRangeChecks()
    {
        byte[] ok = Encoding.UTF8.GetBytes("<r>&#0000000000000000000065;&#x00000000000000001f600;</r>");
        using var reader = new Utf8CoreXmlReader(ok);
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.Value.ShouldBe("A\U0001F600");

        byte[] overflow = Encoding.UTF8.GetBytes("<r>&#999999999999999999999999;</r>");
        Should.Throw<Exception>(() =>
        {
            using var r = new Utf8CoreXmlReader(overflow);
            while (r.Read()) { }
        });

        byte[] zero = Encoding.UTF8.GetBytes("<r>&#0000;</r>");
        Should.Throw<Exception>(() =>
        {
            using var r = new Utf8CoreXmlReader(zero);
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
