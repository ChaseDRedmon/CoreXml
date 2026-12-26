using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

/// <summary>
/// Owned XML scalar parsing helpers for source-generated one-pass deserializers and <see cref="FastXmlReader"/>.
/// Delegates to the exact <see cref="Scalar"/> lexical contracts without any <c>System.Xml.XmlConvert</c> dependency.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastScalar
{
    public static bool TryParseBoolean(string text, out bool value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return XmlScalar.TryParseBoolean(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    public static bool ParseBoolean(string text) => Scalar.ParseBoolean(text);
    public static byte ParseByte(string text) => Scalar.ParseByte(text);
    public static sbyte ParseSByte(string text) => Scalar.ParseSByte(text);
    public static short ParseInt16(string text) => Scalar.ParseInt16(text);
    public static ushort ParseUInt16(string text) => Scalar.ParseUInt16(text);
    public static int ParseInt32(string text) => Scalar.ParseInt32(text);
    public static uint ParseUInt32(string text) => Scalar.ParseUInt32(text);
    public static long ParseInt64(string text) => Scalar.ParseInt64(text);
    public static ulong ParseUInt64(string text) => Scalar.ParseUInt64(text);
    public static float ParseSingle(string text) => Scalar.ParseSingle(text);
    public static double ParseDouble(string text) => Scalar.ParseDouble(text);
    public static decimal ParseDecimal(string text) => Scalar.ParseDecimal(text);
    public static DateTime ParseDateTime(string text) => ScalarCalendar.ParseDateTime(text);
    public static DateTimeOffset ParseDateTimeOffset(string text) => ScalarCalendar.ParseDateTimeOffset(text);
    public static TimeSpan ParseTimeSpan(string text) => ScalarDuration.Parse(text);
    public static Guid ParseGuid(string text) => Scalar.ParseGuid(text);

    public static char ParseChar(string text) => (char)Scalar.ParseUInt16(text);
    public static Half ParseHalf(string text) => Scalar.ParseHalf(text);
    public static Int128 ParseInt128(string text) => Scalar.ParseInt128(text);
    public static UInt128 ParseUInt128(string text) => Scalar.ParseUInt128(text);
    public static DateOnly ParseDateOnly(string text) => Scalar.ParseDateOnly(text);
    public static TimeOnly ParseTimeOnly(string text) => ScalarCalendar.ParseTimeOnly(text);
    public static Uri ParseUri(string text) => Scalar.ParseUri(text);

    public static bool TryParseUri(string text, [NotNullWhen(true)] out Uri? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out value);
    }

    public static Version ParseVersion(string text) => Scalar.ParseVersion(text);

    public static bool TryParseVersion(string text, [NotNullWhen(true)] out Version? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Version.TryParse(text, out value);
    }

    public static XmlHexBinary ParseHexBinary(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new XmlHexBinary(Convert.FromHexString(text.AsSpan().Trim(" \t\r\n")));
    }

    public static Memory<byte> ParseMemoryByte(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new Memory<byte>(Convert.FromBase64String(text));
    }

    public static ReadOnlyMemory<byte> ParseReadOnlyMemoryByte(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
    }

    public static bool TryParseExtendedNumeric<T>(string text, out T value) where T : struct
    {
        ArgumentNullException.ThrowIfNull(text);
        return NumericCompat.TryParseValue(text, out value);
    }

    public static T ParseExtendedNumeric<T>(string text) where T : struct =>
        NumericCompat.ParseValue<T>(text);

    // ---- Modern BCL Scalars (BigInteger, Rune, IPAddress, IPNetwork, IPEndPoint, TimeZoneInfo, CultureInfo, Complex, ArraySegment<byte>) ----

    public static BigInteger ParseBigInteger(string text) => ScalarExtended.ParseBigInteger(text);

    public static bool TryParseBigInteger(string text, out BigInteger value)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > ScalarExtended.MaxBigIntegerRawLength)
        {
            value = default;
            return false;
        }
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
        {
            value = default;
            return false;
        }
        int pos = 0;
        bool negative = false;
        char first = trimmed[0];
        if (first == '-') { negative = true; pos = 1; }
        else if (first == '+') { pos = 1; }
        if (pos >= trimmed.Length)
        {
            value = default;
            return false;
        }
        int firstNonZero = -1;
        for (int i = pos; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if ((uint)(c - '0') > 9)
            {
                value = default;
                return false;
            }
            if (firstNonZero < 0 && c != '0')
                firstNonZero = i;
        }
        if (firstNonZero < 0)
        {
            value = BigInteger.Zero;
            return true;
        }
        int significantDigits = trimmed.Length - firstNonZero;
        if (significantDigits > ScalarExtended.MaxBigIntegerSignificantDigits)
        {
            value = default;
            return false;
        }
        if (significantDigits <= 18)
        {
            ulong acc = 0;
            for (int i = firstNonZero; i < trimmed.Length; i++)
                acc = acc * 10UL + (uint)(trimmed[i] - '0');
            value = negative ? -new BigInteger(acc) : new BigInteger(acc);
            return true;
        }
        if (!BigInteger.TryParse(trimmed[firstNonZero..], NumberStyles.None, NumberFormatInfo.InvariantInfo, out BigInteger magnitude))
        {
            value = default;
            return false;
        }
        value = negative ? BigInteger.Negate(magnitude) : magnitude;
        return true;
    }

    internal static bool TryParseBigIntegerUtf8(ReadOnlySpan<byte> raw, out BigInteger value)
    {
        if (raw.Length > ScalarExtended.MaxBigIntegerRawLength)
        {
            value = default;
            return false;
        }
        ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
        if (trimmed.IsEmpty)
        {
            value = default;
            return false;
        }
        int pos = 0;
        bool negative = false;
        byte first = trimmed[0];
        if (first == (byte)'-') { negative = true; pos = 1; }
        else if (first == (byte)'+') { pos = 1; }
        if (pos >= trimmed.Length)
        {
            value = default;
            return false;
        }
        int firstNonZero = -1;
        for (int i = pos; i < trimmed.Length; i++)
        {
            byte b = trimmed[i];
            if ((uint)(b - (byte)'0') > 9)
            {
                value = default;
                return false;
            }
            if (firstNonZero < 0 && b != (byte)'0')
                firstNonZero = i;
        }
        if (firstNonZero < 0)
        {
            value = BigInteger.Zero;
            return true;
        }
        int significantDigits = trimmed.Length - firstNonZero;
        if (significantDigits > ScalarExtended.MaxBigIntegerSignificantDigits)
        {
            value = default;
            return false;
        }
        if (significantDigits <= 18)
        {
            ulong acc = 0;
            for (int i = firstNonZero; i < trimmed.Length; i++)
                acc = acc * 10UL + (uint)(trimmed[i] - (byte)'0');
            value = negative ? -new BigInteger(acc) : new BigInteger(acc);
            return true;
        }

        char[]? rented = significantDigits > 256 ? ArrayPool<char>.Shared.Rent(significantDigits) : null;
        StackBuffer256<char> stackChars = default;
        Span<char> chars = rented is not null ? rented.AsSpan(0, significantDigits) : stackChars.AsSpan(significantDigits);
        try
        {
            if (Ascii.ToUtf16(trimmed[firstNonZero..], chars, out int written) != OperationStatus.Done ||
                !BigInteger.TryParse(chars[..written], NumberStyles.None, NumberFormatInfo.InvariantInfo, out BigInteger magnitude))
            {
                value = default;
                return false;
            }
            value = negative ? BigInteger.Negate(magnitude) : magnitude;
            return true;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    public static Rune ParseRune(string text) => ScalarExtended.ParseRune(text);

    public static bool TryParseRune(string text, out Rune value)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length is 0 or > 2 ||
            Rune.DecodeFromUtf16(text.AsSpan(), out Rune rune, out int consumed) != OperationStatus.Done ||
            consumed != text.Length ||
            !Utf8XmlPrimitives.IsXmlChar(rune.Value))
        {
            value = default;
            return false;
        }
        value = rune;
        return true;
    }

    public static IPAddress ParseIPAddress(string text) => ScalarExtended.ParseIPAddress(text);

    public static bool TryParseIPAddress(string text, [NotNullWhen(true)] out IPAddress? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ScalarExtended.TryParseStrictIPAddress(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    public static IPNetwork ParseIPNetwork(string text) => ScalarExtended.ParseIPNetwork(text);

    public static bool TryParseIPNetwork(string text, out IPNetwork value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ScalarExtended.TryParseIPNetwork(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    public static IPEndPoint ParseIPEndPoint(string text) => ScalarExtended.ParseIPEndPoint(text);

    public static bool TryParseIPEndPoint(string text, [NotNullWhen(true)] out IPEndPoint? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ScalarExtended.TryParseIPEndPoint(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    internal static bool TryParseIPEndPointUtf8(ReadOnlySpan<byte> trimmed, [NotNullWhen(true)] out IPEndPoint? value)
    {
        if (trimmed.IsEmpty || trimmed.Length > ScalarExtended.MaxIPEndPointLength || !Ascii.IsValid(trimmed))
        {
            value = null;
            return false;
        }
        StackBuffer128<char> charStorage = default;
        Span<char> chars = charStorage.AsSpan(trimmed.Length);
        if (Ascii.ToUtf16(trimmed, chars, out int written) != OperationStatus.Done)
        {
            value = null;
            return false;
        }
        return ScalarExtended.TryParseIPEndPoint(chars[..written], out value);
    }

    public static TimeZoneInfo ParseTimeZoneInfo(string text) => ScalarExtended.ParseTimeZoneInfo(text);

    public static bool TryParseTimeZoneInfo(string text, [NotNullWhen(true)] out TimeZoneInfo? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty || trimmed.Length > ScalarExtended.MaxTimeZoneIdLength ||
            trimmed[0] == '/' || trimmed[^1] == '/')
        {
            value = null;
            return false;
        }
        char prev = '\0';
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '-' or '+' or '.' or ' ' or '(' or ')' or ':'))
            {
                value = null;
                return false;
            }
            if ((c == '.' && prev == '.') || (c == '/' && prev == '/'))
            {
                value = null;
                return false;
            }
            prev = c;
        }
        string id = trimmed.Length == text.Length ? text : trimmed.ToString();
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out value);
    }

    internal static bool TryParseTimeZoneInfoUtf8(ReadOnlySpan<byte> trimmed, [NotNullWhen(true)] out TimeZoneInfo? value)
    {
        if (trimmed.IsEmpty || trimmed.Length > ScalarExtended.MaxTimeZoneIdLength ||
            trimmed[0] == (byte)'/' || trimmed[^1] == (byte)'/')
        {
            value = null;
            return false;
        }
        if (trimmed.SequenceEqual("UTC"u8))
        {
            value = TimeZoneInfo.Utc;
            return true;
        }
        byte prev = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            byte b = trimmed[i];
            if (!IsAsciiLetterOrDigit(b) && b is not ((byte)'/' or (byte)'_' or (byte)'-' or (byte)'+' or (byte)'.' or (byte)' ' or (byte)'(' or (byte)')' or (byte)':'))
            {
                value = null;
                return false;
            }
            if ((b == (byte)'.' && prev == (byte)'.') || (b == (byte)'/' && prev == (byte)'/'))
            {
                value = null;
                return false;
            }
            prev = b;
        }
        string id = Encoding.Latin1.GetString(trimmed);
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out value);
    }

    public static CultureInfo ParseCultureInfo(string text) => ScalarExtended.ParseCultureInfo(text);

    public static bool TryParseCultureInfo(string text, [NotNullWhen(true)] out CultureInfo? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            value = CultureInfo.InvariantCulture;
            return true;
        }
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty || trimmed.Length > ScalarExtended.MaxCultureNameLength ||
            trimmed[0] == '-' || trimmed[^1] == '-')
        {
            value = null;
            return false;
        }
        int subtagCount = 1;
        int subtagLen = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '-')
            {
                if (subtagLen < 2 || ++subtagCount > ScalarExtended.MaxCultureSubtagCount)
                {
                    value = null;
                    return false;
                }
                subtagLen = 0;
            }
            else if (subtagCount == 1 ? char.IsAsciiLetter(c) : char.IsAsciiLetterOrDigit(c))
            {
                if (++subtagLen > ScalarExtended.MaxCultureSubtagLength)
                {
                    value = null;
                    return false;
                }
            }
            else
            {
                value = null;
                return false;
            }
        }
        if (subtagLen < 2)
        {
            value = null;
            return false;
        }
        string name = trimmed.Length == text.Length ? text : trimmed.ToString();
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            if (culture.Name.Length == 0)
            {
                value = null;
                return false;
            }
            value = culture;
            return true;
        }
        catch (CultureNotFoundException)
        {
            value = null;
            return false;
        }
    }

    internal static bool TryParseCultureInfoUtf8(ReadOnlySpan<byte> trimmed, [NotNullWhen(true)] out CultureInfo? value)
    {
        if (trimmed.IsEmpty || trimmed.Length > ScalarExtended.MaxCultureNameLength ||
            trimmed[0] == (byte)'-' || trimmed[^1] == (byte)'-')
        {
            value = null;
            return false;
        }
        int subtagCount = 1;
        int subtagLen = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            byte b = trimmed[i];
            if (b == (byte)'-')
            {
                if (subtagLen < 2 || ++subtagCount > ScalarExtended.MaxCultureSubtagCount)
                {
                    value = null;
                    return false;
                }
                subtagLen = 0;
            }
            else if (subtagCount == 1 ? IsAsciiLetter(b) : IsAsciiLetterOrDigit(b))
            {
                if (++subtagLen > ScalarExtended.MaxCultureSubtagLength)
                {
                    value = null;
                    return false;
                }
            }
            else
            {
                value = null;
                return false;
            }
        }
        if (subtagLen < 2)
        {
            value = null;
            return false;
        }
        string name = Encoding.Latin1.GetString(trimmed);
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            if (culture.Name.Length == 0)
            {
                value = null;
                return false;
            }
            value = culture;
            return true;
        }
        catch (CultureNotFoundException)
        {
            value = null;
            return false;
        }
    }

    public static Complex ParseComplex(string text) => ScalarExtended.ParseComplex(text);

    public static bool TryParseComplex(string text, out Complex value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ScalarExtended.TryParseComplex(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    public static ArraySegment<byte> ParseArraySegmentByte(string text) => ScalarExtended.ParseArraySegmentByte(text);

    public static bool TryParseArraySegmentByte(string text, out ArraySegment<byte> value)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> chars = text.AsSpan();
        int nonWsCount = 0;
        int padCount = 0;
        bool sawPadding = false;
        char c1 = '\0';
        char c2 = '\0';
        char c3 = '\0';

        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c is ' ' or '\t' or '\r' or '\n')
                continue;

            if (c == '=')
            {
                sawPadding = true;
                if (++padCount > 2)
                {
                    value = default;
                    return false;
                }
            }
            else
            {
                if (sawPadding || Base64CharValue(c) < 0)
                {
                    value = default;
                    return false;
                }
            }

            switch (nonWsCount & 3)
            {
                case 0:
                    c1 = '\0';
                    c2 = '\0';
                    c3 = '\0';
                    break;
                case 1:
                    c1 = c;
                    break;
                case 2:
                    c2 = c;
                    break;
                default:
                    c3 = c;
                    break;
            }
            nonWsCount++;
        }

        if (nonWsCount == 0)
        {
            value = new ArraySegment<byte>([]);
            return true;
        }

        if ((nonWsCount & 3) != 0)
        {
            value = default;
            return false;
        }

        // RFC 4648 §3.5: unused trailing bits before '=' padding must be zero.
        if (padCount == 2)
        {
            if (c2 != '=' || c3 != '=' || (Base64CharValue(c1) & 0x0F) != 0)
            {
                value = default;
                return false;
            }
        }
        else if (padCount == 1)
        {
            if (c3 != '=' || (Base64CharValue(c2) & 0x03) != 0)
            {
                value = default;
                return false;
            }
        }

        int decodedLen = (nonWsCount / 4) * 3 - padCount;
        byte[] result = new byte[decodedLen];
        if (!Convert.TryFromBase64Chars(chars, result, out int written) || written != decodedLen)
        {
            value = default;
            return false;
        }
        value = new ArraySegment<byte>(result);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiLetter(byte b) =>
        (uint)((b | 0x20) - (byte)'a') <= ('z' - 'a');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiLetterOrDigit(byte b) =>
        (uint)(b - (byte)'0') <= 9 || (uint)((b | 0x20) - (byte)'a') <= ('z' - 'a');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Base64CharValue(char c)
    {
        if ((uint)(c - 'A') <= ('Z' - 'A')) return c - 'A';
        if ((uint)(c - 'a') <= ('z' - 'a')) return c - 'a' + 26;
        if ((uint)(c - '0') <= 9) return c - '0' + 52;
        if (c == '+') return 62;
        if (c == '/') return 63;
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Base64ByteValue(byte b)
    {
        if ((uint)(b - (byte)'A') <= ('Z' - 'A')) return b - 'A';
        if ((uint)(b - (byte)'a') <= ('z' - 'a')) return b - 'a' + 26;
        if ((uint)(b - (byte)'0') <= 9) return b - '0' + 52;
        if (b == (byte)'+') return 62;
        if (b == (byte)'/') return 63;
        return -1;
    }
}
