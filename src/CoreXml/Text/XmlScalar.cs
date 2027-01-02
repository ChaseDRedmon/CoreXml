using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Strict W3C XML Schema (XSD) lexical parsing helpers for primitive scalar values over UTF-8 bytes and UTF-16 characters.
/// Numeric and boolean helpers expect whitespace-collapsed (trimmed) input and reject leading or trailing whitespace;
/// <c>TryParseXsdDateTime</c> trims XML 1.0 whitespace before validation.
/// </summary>
public static class XmlScalar
{
    private const int MaxExactDecimalDigits = 28;
    private const long MaxExactDecimalExponentMagnitude = (long)int.MaxValue + MaxExactDecimalDigits + 1;
    private const NumberStyles DecimalNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
    private const NumberStyles DecimalExponentNumberStyles = DecimalNumberStyles | NumberStyles.AllowExponent;
    private const NumberStyles FloatNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    /// <summary>Parses a strict XSD <c>xs:boolean</c> lexical value (<see langword="true"/>, <see langword="false"/>, <c>1</c>, or <c>0</c>) from UTF-8 bytes.</summary>
    public static bool TryParseBoolean(ReadOnlySpan<byte> utf8Lexical, out bool value)
    {
        if (utf8Lexical.SequenceEqual("true"u8) || utf8Lexical.SequenceEqual("1"u8))
        {
            value = true;
            return true;
        }
        if (utf8Lexical.SequenceEqual("false"u8) || utf8Lexical.SequenceEqual("0"u8))
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    /// <summary>Parses a strict XSD <c>xs:boolean</c> lexical value (<see langword="true"/>, <see langword="false"/>, <c>1</c>, or <c>0</c>) from characters.</summary>
    public static bool TryParseBoolean(ReadOnlySpan<char> lexical, out bool value)
    {
        if (lexical is "true" or "1")
        {
            value = true;
            return true;
        }
        if (lexical is "false" or "0")
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    /// <summary>Parses a strict XSD <c>xs:decimal</c> lexical value (forbidding scientific notation <c>'e'</c>/<c>'E'</c>) from UTF-8 bytes.</summary>
    public static bool TryParseDecimal(ReadOnlySpan<byte> utf8Lexical, out decimal value)
    {
        if (utf8Lexical.IsEmpty || utf8Lexical[^1] == 0)
        {
            value = 0;
            return false;
        }
        return decimal.TryParse(utf8Lexical, DecimalNumberStyles, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD <c>xs:decimal</c> lexical value (forbidding scientific notation <c>'e'</c>/<c>'E'</c>) from characters.</summary>
    public static bool TryParseDecimal(ReadOnlySpan<char> lexical, out decimal value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        return decimal.TryParse(lexical, DecimalNumberStyles, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Parses a strict XSD <c>xs:decimal</c> lexical value from UTF-8 bytes, rejecting scientific notation
    /// and any silent rounding beyond 28 significant digits or fractional scale 28.
    /// Trailing fractional zeros are preserved in <see cref="decimal"/>'s scale when representable.
    /// </summary>
    public static bool TryParseExactDecimal(ReadOnlySpan<byte> utf8Lexical, out decimal value) =>
        TryParseExactDecimal(utf8Lexical, allowExponent: false, out value);

    /// <summary>
    /// Parses a strict XSD <c>xs:decimal</c> lexical value from characters, rejecting scientific notation
    /// and any silent rounding beyond 28 significant digits or fractional scale 28.
    /// Trailing fractional zeros are preserved in <see cref="decimal"/>'s scale when representable.
    /// </summary>
    public static bool TryParseExactDecimal(ReadOnlySpan<char> lexical, out decimal value) =>
        TryParseExactDecimal(lexical, allowExponent: false, out value);

    /// <summary>
    /// Parses a strict decimal lexical value from UTF-8 bytes, optionally permitting scientific notation
    /// (<c>'e'</c>/<c>'E'</c>) and rejecting any silent rounding beyond 28 significant digits or effective scale 28.
    /// Trailing fractional zeros are preserved in <see cref="decimal"/>'s scale when representable.
    /// </summary>
    public static bool TryParseExactDecimal(ReadOnlySpan<byte> utf8Lexical, bool allowExponent, out decimal value)
    {
        value = 0m;
        if (utf8Lexical.IsEmpty)
            return false;

        int i = utf8Lexical[0] is (byte)'+' or (byte)'-' ? 1 : 0;
        if (i >= utf8Lexical.Length)
            return false;

        bool sawDot = false;
        int totalDigits = 0;
        int fracDigits = 0;
        int firstNonZero = -1;
        int lastNonZero = -1;
        while (i < utf8Lexical.Length)
        {
            byte b = utf8Lexical[i];
            if (b == (byte)'.')
            {
                if (sawDot)
                    return false;
                sawDot = true;
                i++;
                continue;
            }

            if (b is < (byte)'0' or > (byte)'9')
                break;

            if (b != (byte)'0')
            {
                if (firstNonZero < 0)
                    firstNonZero = totalDigits;
                lastNonZero = totalDigits;
            }

            totalDigits++;
            if (sawDot)
                fracDigits++;
            i++;
        }

        if (totalDigits == 0)
            return false;

        long exponent = 0;
        bool expOutOfRange = false;
        if (i < utf8Lexical.Length)
        {
            if (!allowExponent || utf8Lexical[i] is not ((byte)'e' or (byte)'E'))
                return false;
            i++;
            bool expNegative = false;
            if (i < utf8Lexical.Length && utf8Lexical[i] is (byte)'+' or (byte)'-')
            {
                expNegative = utf8Lexical[i] == (byte)'-';
                i++;
            }

            bool sawExpDigit = false;
            while (i < utf8Lexical.Length)
            {
                byte b = utf8Lexical[i];
                if (b is < (byte)'0' or > (byte)'9')
                    return false;
                sawExpDigit = true;
                if (!expOutOfRange)
                {
                    long next = exponent * 10 + (b - (byte)'0');
                    if (next > MaxExactDecimalExponentMagnitude)
                        expOutOfRange = true;
                    else
                        exponent = next;
                }
                i++;
            }

            if (!sawExpDigit)
                return false;
            if (expNegative)
                exponent = -exponent;
        }

        if (!IsWithinExactDecimalBounds(totalDigits, fracDigits, firstNonZero, lastNonZero, exponent, expOutOfRange))
            return false;

        NumberStyles styles = allowExponent ? DecimalExponentNumberStyles : DecimalNumberStyles;
        if (!decimal.TryParse(utf8Lexical, styles, CultureInfo.InvariantCulture, out decimal candidate))
            return false;

        if (firstNonZero >= 0 && candidate == 0m)
            return false;

        value = candidate;
        return true;
    }

    /// <summary>
    /// Parses a strict decimal lexical value from characters, optionally permitting scientific notation
    /// (<c>'e'</c>/<c>'E'</c>) and rejecting any silent rounding beyond 28 significant digits or effective scale 28.
    /// Trailing fractional zeros are preserved in <see cref="decimal"/>'s scale when representable.
    /// </summary>
    public static bool TryParseExactDecimal(ReadOnlySpan<char> lexical, bool allowExponent, out decimal value)
    {
        value = 0m;
        if (lexical.IsEmpty)
            return false;

        int i = lexical[0] is '+' or '-' ? 1 : 0;
        if (i >= lexical.Length)
            return false;

        bool sawDot = false;
        int totalDigits = 0;
        int fracDigits = 0;
        int firstNonZero = -1;
        int lastNonZero = -1;
        while (i < lexical.Length)
        {
            char c = lexical[i];
            if (c == '.')
            {
                if (sawDot)
                    return false;
                sawDot = true;
                i++;
                continue;
            }

            if (c is < '0' or > '9')
                break;

            if (c != '0')
            {
                if (firstNonZero < 0)
                    firstNonZero = totalDigits;
                lastNonZero = totalDigits;
            }

            totalDigits++;
            if (sawDot)
                fracDigits++;
            i++;
        }

        if (totalDigits == 0)
            return false;

        long exponent = 0;
        bool expOutOfRange = false;
        if (i < lexical.Length)
        {
            if (!allowExponent || lexical[i] is not ('e' or 'E'))
                return false;
            i++;
            bool expNegative = false;
            if (i < lexical.Length && lexical[i] is '+' or '-')
            {
                expNegative = lexical[i] == '-';
                i++;
            }

            bool sawExpDigit = false;
            while (i < lexical.Length)
            {
                char c = lexical[i];
                if (c is < '0' or > '9')
                    return false;
                sawExpDigit = true;
                if (!expOutOfRange)
                {
                    long next = exponent * 10 + (c - '0');
                    if (next > MaxExactDecimalExponentMagnitude)
                        expOutOfRange = true;
                    else
                        exponent = next;
                }
                i++;
            }

            if (!sawExpDigit)
                return false;
            if (expNegative)
                exponent = -exponent;
        }

        if (!IsWithinExactDecimalBounds(totalDigits, fracDigits, firstNonZero, lastNonZero, exponent, expOutOfRange))
            return false;

        NumberStyles styles = allowExponent ? DecimalExponentNumberStyles : DecimalNumberStyles;
        if (!decimal.TryParse(lexical, styles, CultureInfo.InvariantCulture, out decimal candidate))
            return false;

        if (firstNonZero >= 0 && candidate == 0m)
            return false;

        value = candidate;
        return true;
    }

    private static bool IsWithinExactDecimalBounds(
        int totalDigits,
        int fracDigits,
        int firstNonZero,
        int lastNonZero,
        long exponent,
        bool expOutOfRange)
    {
        if (expOutOfRange)
            return false;

        if (firstNonZero < 0)
            return true;

        int sigDigits = lastNonZero - firstNonZero + 1;
        if (sigDigits > MaxExactDecimalDigits)
            return false;

        long digitsAfterLastNonZero = totalDigits - 1 - lastNonZero;
        long effectiveScale = fracDigits - digitsAfterLastNonZero - exponent;
        return effectiveScale is >= -MaxExactDecimalDigits and <= MaxExactDecimalDigits;
    }

    /// <summary>Parses a strict XSD <c>xs:double</c> lexical value (accepting <c>INF</c>, <c>-INF</c>, and <c>NaN</c> case-sensitively) from UTF-8 bytes.</summary>
    public static bool TryParseDouble(ReadOnlySpan<byte> utf8Lexical, out double value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (utf8Lexical.SequenceEqual("INF"u8))
        {
            value = double.PositiveInfinity;
            return true;
        }
        if (utf8Lexical.SequenceEqual("-INF"u8))
        {
            value = double.NegativeInfinity;
            return true;
        }
        if (utf8Lexical.SequenceEqual("NaN"u8))
        {
            value = double.NaN;
            return true;
        }
        // Reject non-XSD case-insensitive "infinity"/"inf"/"nan" accepted by Utf8Parser.
        if (IsNonFiniteTokenPrefix(utf8Lexical))
        {
            value = 0;
            return false;
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD <c>xs:double</c> lexical value (accepting <c>INF</c>, <c>-INF</c>, and <c>NaN</c> case-sensitively) from characters.</summary>
    public static bool TryParseDouble(ReadOnlySpan<char> lexical, out double value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        if (lexical is "INF")
        {
            value = double.PositiveInfinity;
            return true;
        }
        if (lexical is "-INF")
        {
            value = double.NegativeInfinity;
            return true;
        }
        if (lexical is "NaN")
        {
            value = double.NaN;
            return true;
        }
        if (IsNonFiniteTokenPrefix(lexical))
        {
            value = 0;
            return false;
        }
        return double.TryParse(lexical, FloatNumberStyles, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD <c>xs:float</c> lexical value (accepting <c>INF</c>, <c>-INF</c>, and <c>NaN</c> case-sensitively) from UTF-8 bytes.</summary>
    public static bool TryParseSingle(ReadOnlySpan<byte> utf8Lexical, out float value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (utf8Lexical.SequenceEqual("INF"u8))
        {
            value = float.PositiveInfinity;
            return true;
        }
        if (utf8Lexical.SequenceEqual("-INF"u8))
        {
            value = float.NegativeInfinity;
            return true;
        }
        if (utf8Lexical.SequenceEqual("NaN"u8))
        {
            value = float.NaN;
            return true;
        }
        // Reject non-XSD case-insensitive "infinity"/"inf"/"nan" accepted by Utf8Parser.
        if (IsNonFiniteTokenPrefix(utf8Lexical))
        {
            value = 0;
            return false;
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD <c>xs:float</c> lexical value (accepting <c>INF</c>, <c>-INF</c>, and <c>NaN</c> case-sensitively) from characters.</summary>
    public static bool TryParseSingle(ReadOnlySpan<char> lexical, out float value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        if (lexical is "INF")
        {
            value = float.PositiveInfinity;
            return true;
        }
        if (lexical is "-INF")
        {
            value = float.NegativeInfinity;
            return true;
        }
        if (lexical is "NaN")
        {
            value = float.NaN;
            return true;
        }
        if (IsNonFiniteTokenPrefix(lexical))
        {
            value = 0;
            return false;
        }
        return float.TryParse(lexical, FloatNumberStyles, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD signed 32-bit integer (<c>xs:int</c>) lexical value from UTF-8 bytes.</summary>
    public static bool TryParseInt32(ReadOnlySpan<byte> utf8Lexical, out int value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD signed 32-bit integer (<c>xs:int</c>) lexical value from characters.</summary>
    public static bool TryParseInt32(ReadOnlySpan<char> lexical, out int value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        return int.TryParse(lexical, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD unsigned 32-bit integer (<c>xs:unsignedInt</c>, accepting optional leading <c>'+'</c>) lexical value from UTF-8 bytes.</summary>
    public static bool TryParseUInt32(ReadOnlySpan<byte> utf8Lexical, out uint value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (utf8Lexical[0] == (byte)'+')
        {
            utf8Lexical = utf8Lexical[1..];
            if (utf8Lexical.IsEmpty || utf8Lexical[0] is < (byte)'0' or > (byte)'9')
            {
                value = 0;
                return false;
            }
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD unsigned 32-bit integer (<c>xs:unsignedInt</c>, accepting optional leading <c>'+'</c>) lexical value from characters.</summary>
    public static bool TryParseUInt32(ReadOnlySpan<char> lexical, out uint value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        // Strip optional '+' manually so NumberStyles.None keeps rejecting "-0".
        if (lexical[0] == '+')
            lexical = lexical[1..];
        return uint.TryParse(lexical, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD signed integer (<c>xs:long</c>) lexical value from UTF-8 bytes.</summary>
    public static bool TryParseInt64(ReadOnlySpan<byte> utf8Lexical, out long value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD signed integer (<c>xs:long</c>) lexical value from characters.</summary>
    public static bool TryParseInt64(ReadOnlySpan<char> lexical, out long value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        return long.TryParse(lexical, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a strict XSD unsigned integer (<c>xs:unsignedLong</c>, accepting optional leading <c>'+'</c>) lexical value from UTF-8 bytes.</summary>
    public static bool TryParseUInt64(ReadOnlySpan<byte> utf8Lexical, out ulong value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = 0;
            return false;
        }
        if (utf8Lexical[0] == (byte)'+')
        {
            utf8Lexical = utf8Lexical[1..];
            if (utf8Lexical.IsEmpty || utf8Lexical[0] is < (byte)'0' or > (byte)'9')
            {
                value = 0;
                return false;
            }
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD unsigned integer (<c>xs:unsignedLong</c>, accepting optional leading <c>'+'</c>) lexical value from characters.</summary>
    public static bool TryParseUInt64(ReadOnlySpan<char> lexical, out ulong value)
    {
        if (lexical.IsEmpty || lexical[^1] == '\0')
        {
            value = 0;
            return false;
        }
        // Strip optional '+' manually so NumberStyles.None keeps rejecting "-0".
        if (lexical[0] == '+')
            lexical = lexical[1..];
        return ulong.TryParse(lexical, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Parses a strict, timezone-free four-digit Gregorian XSD <c>xs:date</c> lexical value
    /// (<c>YYYY-MM-DD</c>, years <c>0001</c> through <c>9999</c>) into a <see cref="DateOnly"/> from UTF-8 bytes.
    /// Negative years, years with more than four digits, and timezone suffixes are rejected.
    /// </summary>
    public static bool TryParseDateOnly(ReadOnlySpan<byte> utf8Lexical, out DateOnly value)
    {
        if (utf8Lexical.Length != 10 || utf8Lexical[4] != (byte)'-' || utf8Lexical[7] != (byte)'-')
        {
            value = default;
            return false;
        }

        int year = ParseAsciiDigits(utf8Lexical, 0, 4);
        int month = ParseAsciiDigits(utf8Lexical, 5, 2);
        int day = ParseAsciiDigits(utf8Lexical, 8, 2);
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            value = default;
            return false;
        }

        value = new DateOnly(year, month, day);
        return true;
    }

    /// <summary>
    /// Parses a strict, timezone-free four-digit Gregorian XSD <c>xs:date</c> lexical value
    /// (<c>YYYY-MM-DD</c>, years <c>0001</c> through <c>9999</c>) into a <see cref="DateOnly"/> from characters.
    /// Negative years, years with more than four digits, and timezone suffixes are rejected.
    /// </summary>
    public static bool TryParseDateOnly(ReadOnlySpan<char> lexical, out DateOnly value)
    {
        if (lexical.Length != 10 || lexical[4] != '-' || lexical[7] != '-')
        {
            value = default;
            return false;
        }

        int year = ParseAsciiDigits(lexical, 0, 4);
        int month = ParseAsciiDigits(lexical, 5, 2);
        int day = ParseAsciiDigits(lexical, 8, 2);
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            value = default;
            return false;
        }

        value = new DateOnly(year, month, day);
        return true;
    }

    /// <summary>Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from UTF-8 bytes.</summary>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<byte> utf8Lexical, out DateTimeOffset value) =>
        ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8Lexical, out value);

    /// <summary>
    /// Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from UTF-8 bytes,
    /// applying <paramref name="defaultOffset"/> when the lexical value omits an explicit timezone suffix instead of consulting <see cref="TimeZoneInfo.Local"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="defaultOffset"/> is outside <c>[-14:00, +14:00]</c> or is not specified in whole minutes.
    /// </exception>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<byte> utf8Lexical, TimeSpan defaultOffset, out DateTimeOffset value) =>
        ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8Lexical, defaultOffset, out value);

    /// <summary>Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from characters.</summary>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<char> lexical, out DateTimeOffset value)
    {
        if (lexical.IsEmpty)
        {
            value = default;
            return false;
        }

        byte[]? rented = lexical.Length > 128 ? ArrayPool<byte>.Shared.Rent(lexical.Length) : null;
        StackBuffer128<byte> utf8Storage = default;
        Span<byte> utf8 = rented is not null ? rented.AsSpan(0, lexical.Length) : utf8Storage.AsSpan(lexical.Length);
        try
        {
            if (Ascii.FromUtf16(lexical, utf8, out _) != OperationStatus.Done)
            {
                value = default;
                return false;
            }
            return ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8, out value);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>
    /// Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from characters,
    /// applying <paramref name="defaultOffset"/> when the lexical value omits an explicit timezone suffix instead of consulting <see cref="TimeZoneInfo.Local"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="defaultOffset"/> is outside <c>[-14:00, +14:00]</c> or is not specified in whole minutes.
    /// </exception>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<char> lexical, TimeSpan defaultOffset, out DateTimeOffset value)
    {
        ScalarCalendar.ValidateDefaultOffset(defaultOffset);
        if (lexical.IsEmpty)
        {
            value = default;
            return false;
        }

        byte[]? rented = lexical.Length > 128 ? ArrayPool<byte>.Shared.Rent(lexical.Length) : null;
        StackBuffer128<byte> utf8Storage = default;
        Span<byte> utf8 = rented is not null ? rented.AsSpan(0, lexical.Length) : utf8Storage.AsSpan(lexical.Length);
        try
        {
            if (Ascii.FromUtf16(lexical, utf8, out _) != OperationStatus.Done)
            {
                value = default;
                return false;
            }
            return ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8, defaultOffset, out value);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>
    /// Parses a strict W3C XSD 1.0 <c>xs:dateTime</c> lexical value representable in <see cref="DateTimeOffset"/>
    /// (4-digit year <c>0001..9999</c>, uppercase <c>'T'</c>, <c>YYYY-MM-DD'T'HH:mm:ss(.frac)?(Z|[+-]HH:MM)?</c>,
    /// rejecting <c>xs:date</c>/<c>xs:time</c>/<c>g*</c>, lowercase <c>'z'</c>, and trailing dots; truncating
    /// fractional digits beyond 7 digits / 100ns ticks). Trims only XML 1.0 whitespace (<c>#x20</c>, <c>#x9</c>,
    /// <c>#xA</c>, <c>#xD</c>). Validates that the UTC-normalized instant fits within <see cref="DateTimeOffset"/> bounds.
    /// </summary>
    /// <param name="utf8Lexical">UTF-8 lexical <c>xs:dateTime</c> bytes.</param>
    /// <param name="value">The parsed <see cref="DateTimeOffset"/> preserving its explicit offset (or <see cref="TimeSpan.Zero"/> when unzoned).</param>
    /// <param name="requireTimezone">When <see langword="true"/>, requires an explicit uppercase <c>'Z'</c> or <c>[+-]HH:MM</c> offset.</param>
    /// <param name="requireUtcZ">When <see langword="true"/>, requires an explicit uppercase <c>'Z'</c> UTC suffix (takes precedence over <paramref name="requireTimezone"/>).</param>
    public static bool TryParseXsdDateTime(
        ReadOnlySpan<byte> utf8Lexical,
        out DateTimeOffset value,
        bool requireTimezone = false,
        bool requireUtcZ = false)
    {
        value = default;
        ReadOnlySpan<byte> s = TrimXmlSpace(utf8Lexical);
        if (s.Length < 19 || s[4] != (byte)'-' || s[7] != (byte)'-' || s[10] != (byte)'T' || s[13] != (byte)':' || s[16] != (byte)':')
            return false;

        int year = ParseAsciiDigits(s, 0, 4);
        int month = ParseAsciiDigits(s, 5, 2);
        int day = ParseAsciiDigits(s, 8, 2);
        int hour = ParseAsciiDigits(s, 11, 2);
        int minute = ParseAsciiDigits(s, 14, 2);
        int second = ParseAsciiDigits(s, 17, 2);
        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour < 0 || minute < 0 || second < 0)
        {
            return false;
        }

        int fracEnd;
        TimeSpan offset = TimeSpan.Zero;
        byte last = s[^1];
        if (last == (byte)'Z')
        {
            fracEnd = s.Length - 1;
        }
        else if (last == (byte)'z')
        {
            return false;
        }
        else if (!requireUtcZ && s.Length >= 25 && (s[^6] is (byte)'+' or (byte)'-') && s[^3] == (byte)':')
        {
            int zh = ParseAsciiDigits(s, s.Length - 5, 2);
            int zm = ParseAsciiDigits(s, s.Length - 2, 2);
            if (zh < 0 || zm < 0 || zh > 14 || zm > 59 || (zh == 14 && zm != 0))
                return false;
            int sign = s[^6] == (byte)'-' ? -1 : 1;
            offset = new TimeSpan(sign * zh, sign * zm, 0);
            fracEnd = s.Length - 6;
        }
        else if (requireUtcZ || requireTimezone)
        {
            return false;
        }
        else
        {
            fracEnd = s.Length;
        }

        long fracTicks = 0;
        bool allFracZero = true;
        if (fracEnd != 19)
        {
            if (fracEnd < 21 || s[19] != (byte)'.')
                return false;

            long scale = TimeSpan.TicksPerSecond / 10;
            for (int i = 20; i < fracEnd; i++)
            {
                uint d = (uint)(s[i] - (byte)'0');
                if (d > 9)
                    return false;
                if (d != 0)
                    allFracZero = false;
                if (scale > 0)
                {
                    fracTicks += d * scale;
                    scale /= 10;
                }
            }
        }

        return TryBuildDateTimeOffset(year, month, day, hour, minute, second, fracTicks, allFracZero, offset, out value);
    }

    /// <summary>
    /// Parses a strict W3C XSD 1.0 <c>xs:dateTime</c> lexical value representable in <see cref="DateTimeOffset"/>
    /// (4-digit year <c>0001..9999</c>, uppercase <c>'T'</c>, <c>YYYY-MM-DD'T'HH:mm:ss(.frac)?(Z|[+-]HH:MM)?</c>,
    /// rejecting <c>xs:date</c>/<c>xs:time</c>/<c>g*</c>, lowercase <c>'z'</c>, and trailing dots; truncating
    /// fractional digits beyond 7 digits / 100ns ticks). Trims only XML 1.0 whitespace (<c>#x20</c>, <c>#x9</c>,
    /// <c>#xA</c>, <c>#xD</c>). Validates that the UTC-normalized instant fits within <see cref="DateTimeOffset"/> bounds.
    /// </summary>
    /// <param name="lexical">UTF-16 lexical <c>xs:dateTime</c> characters.</param>
    /// <param name="value">The parsed <see cref="DateTimeOffset"/> preserving its explicit offset (or <see cref="TimeSpan.Zero"/> when unzoned).</param>
    /// <param name="requireTimezone">When <see langword="true"/>, requires an explicit uppercase <c>'Z'</c> or <c>[+-]HH:MM</c> offset.</param>
    /// <param name="requireUtcZ">When <see langword="true"/>, requires an explicit uppercase <c>'Z'</c> UTC suffix (takes precedence over <paramref name="requireTimezone"/>).</param>
    public static bool TryParseXsdDateTime(
        ReadOnlySpan<char> lexical,
        out DateTimeOffset value,
        bool requireTimezone = false,
        bool requireUtcZ = false)
    {
        value = default;
        ReadOnlySpan<char> s = TrimXmlSpace(lexical);
        if (s.Length < 19 || s[4] != '-' || s[7] != '-' || s[10] != 'T' || s[13] != ':' || s[16] != ':')
            return false;

        int year = ParseAsciiDigits(s, 0, 4);
        int month = ParseAsciiDigits(s, 5, 2);
        int day = ParseAsciiDigits(s, 8, 2);
        int hour = ParseAsciiDigits(s, 11, 2);
        int minute = ParseAsciiDigits(s, 14, 2);
        int second = ParseAsciiDigits(s, 17, 2);
        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) ||
            hour < 0 || minute < 0 || second < 0)
        {
            return false;
        }

        int fracEnd;
        TimeSpan offset = TimeSpan.Zero;
        char last = s[^1];
        if (last == 'Z')
        {
            fracEnd = s.Length - 1;
        }
        else if (last == 'z')
        {
            return false;
        }
        else if (!requireUtcZ && s.Length >= 25 && (s[^6] is '+' or '-') && s[^3] == ':')
        {
            int zh = ParseAsciiDigits(s, s.Length - 5, 2);
            int zm = ParseAsciiDigits(s, s.Length - 2, 2);
            if (zh < 0 || zm < 0 || zh > 14 || zm > 59 || (zh == 14 && zm != 0))
                return false;
            int sign = s[^6] == '-' ? -1 : 1;
            offset = new TimeSpan(sign * zh, sign * zm, 0);
            fracEnd = s.Length - 6;
        }
        else if (requireUtcZ || requireTimezone)
        {
            return false;
        }
        else
        {
            fracEnd = s.Length;
        }

        long fracTicks = 0;
        bool allFracZero = true;
        if (fracEnd != 19)
        {
            if (fracEnd < 21 || s[19] != '.')
                return false;

            long scale = TimeSpan.TicksPerSecond / 10;
            for (int i = 20; i < fracEnd; i++)
            {
                uint d = (uint)(s[i] - '0');
                if (d > 9)
                    return false;
                if (d != 0)
                    allFracZero = false;
                if (scale > 0)
                {
                    fracTicks += d * scale;
                    scale /= 10;
                }
            }
        }

        return TryBuildDateTimeOffset(year, month, day, hour, minute, second, fracTicks, allFracZero, offset, out value);
    }

    private static bool TryBuildDateTimeOffset(
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second,
        long fracTicks,
        bool allFracZero,
        TimeSpan offset,
        out DateTimeOffset value)
    {
        long baseTicks;
        if (hour == 24)
        {
            if (minute != 0 || second != 0 || !allFracZero || (year == 9999 && month == 12 && day == 31))
            {
                value = default;
                return false;
            }
            baseTicks = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified).AddDays(1).Ticks;
        }
        else
        {
            if (hour > 23 || minute > 59 || second > 59)
            {
                value = default;
                return false;
            }
            baseTicks = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).Ticks + fracTicks;
        }

        long utcTicks = baseTicks - offset.Ticks;
        if (utcTicks < DateTimeOffset.MinValue.Ticks || utcTicks > DateTimeOffset.MaxValue.Ticks)
        {
            value = default;
            return false;
        }

        value = new DateTimeOffset(baseTicks, offset);
        return true;
    }

    private static ReadOnlySpan<byte> TrimXmlSpace(ReadOnlySpan<byte> span)
    {
        int start = 0;
        while (start < span.Length && span[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            start++;
        int end = span.Length;
        while (end > start && span[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            end--;
        return span[start..end];
    }

    private static ReadOnlySpan<char> TrimXmlSpace(ReadOnlySpan<char> span)
    {
        int start = 0;
        while (start < span.Length && span[start] is ' ' or '\t' or '\r' or '\n')
            start++;
        int end = span.Length;
        while (end > start && span[end - 1] is ' ' or '\t' or '\r' or '\n')
            end--;
        return span[start..end];
    }

    private static int ParseAsciiDigits(ReadOnlySpan<byte> span, int start, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            uint digit = (uint)(span[start + i] - (byte)'0');
            if (digit > 9)
                return -1;
            value = value * 10 + (int)digit;
        }
        return value;
    }

    private static int ParseAsciiDigits(ReadOnlySpan<char> span, int start, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            uint digit = (uint)(span[start + i] - '0');
            if (digit > 9)
                return -1;
            value = value * 10 + (int)digit;
        }
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFiniteTokenPrefix(ReadOnlySpan<byte> trimmed) =>
        trimmed[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
        (trimmed.Length > 1 && trimmed[0] is (byte)'+' or (byte)'-' && trimmed[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFiniteTokenPrefix(ReadOnlySpan<char> trimmed) =>
        trimmed[0] is 'I' or 'i' or 'N' or 'n' or '\u221E' ||
        (trimmed.Length > 1 && trimmed[0] is '+' or '-' && trimmed[1] is 'I' or 'i' or 'N' or 'n' or '\u221E');
}
