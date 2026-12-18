using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Text.Xml;

/// <summary>
/// Strict W3C XML Schema (XSD) lexical parsing helpers for primitive scalar values over UTF-8 bytes and UTF-16 characters.
/// Inputs are expected in their whitespace-collapsed (trimmed) lexical form; leading or trailing whitespace is rejected.
/// </summary>
public static class XmlScalar
{
    private const NumberStyles DecimalNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
    private const NumberStyles FloatNumberStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    /// <summary>Parses a strict XSD <c>xs:boolean</c> lexical value (<c>true</c>, <c>false</c>, <c>1</c>, or <c>0</c>) from UTF-8 bytes.</summary>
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

    /// <summary>Parses a strict XSD <c>xs:boolean</c> lexical value (<c>true</c>, <c>false</c>, <c>1</c>, or <c>0</c>) from characters.</summary>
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

    /// <summary>Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from UTF-8 bytes.</summary>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<byte> utf8Lexical, out DateTimeOffset value) =>
        ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8Lexical, out value);

    /// <summary>Parses an XSD calendar/timestamp lexical value into a <see cref="DateTimeOffset"/> from characters.</summary>
    public static bool TryParseDateTimeOffset(ReadOnlySpan<char> lexical, out DateTimeOffset value)
    {
        if (lexical.IsEmpty)
        {
            value = default;
            return false;
        }

        byte[]? rented = lexical.Length > 128 ? ArrayPool<byte>.Shared.Rent(lexical.Length) : null;
        Span<byte> utf8 = rented is not null ? rented.AsSpan(0, lexical.Length) : stackalloc byte[lexical.Length];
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
                ArrayPool<byte>.Shared.Return(rented);
        }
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
