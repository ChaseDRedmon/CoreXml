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
        if (utf8Lexical.IsEmpty || utf8Lexical.IndexOfAny((byte)'e', (byte)'E') >= 0)
        {
            value = 0;
            return false;
        }
        if (Utf8Parser.TryParse(utf8Lexical, out value, out int consumed) && consumed == utf8Lexical.Length)
            return true;
        value = 0;
        return false;
    }

    /// <summary>Parses a strict XSD <c>xs:decimal</c> lexical value (forbidding scientific notation <c>'e'</c>/<c>'E'</c>) from characters.</summary>
    public static bool TryParseDecimal(ReadOnlySpan<char> lexical, out decimal value)
    {
        if (lexical.IsEmpty || lexical.IndexOfAny('e', 'E') >= 0)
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
        if (!IsValidFloatLexical(lexical))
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
        if (!IsValidFloatLexical(lexical))
        {
            value = 0;
            return false;
        }
        return float.TryParse(lexical, FloatNumberStyles, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFiniteTokenPrefix(ReadOnlySpan<byte> trimmed) =>
        trimmed[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
        (trimmed.Length > 1 && trimmed[0] is (byte)'+' or (byte)'-' && trimmed[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n');

    private static bool IsValidFloatLexical(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty)
            return false;
        int i = 0;
        if (s[i] is '+' or '-')
            i++;
        int digits = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9')
        {
            digits++;
            i++;
        }
        if (i < s.Length && s[i] == '.')
        {
            i++;
            while (i < s.Length && s[i] is >= '0' and <= '9')
            {
                digits++;
                i++;
            }
        }
        if (digits == 0)
            return false;
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-')
                i++;
            int expDigits = 0;
            while (i < s.Length && s[i] is >= '0' and <= '9')
            {
                expDigits++;
                i++;
            }
            if (expDigits == 0)
                return false;
        }
        return i == s.Length;
    }
}
