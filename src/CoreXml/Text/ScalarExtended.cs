using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Bounded, canonical, privacy-safe XML wire codecs for modern BCL scalar types:
/// <see cref="BigInteger"/>, <see cref="Rune"/>, <see cref="IPAddress"/>, <see cref="IPNetwork"/>,
/// <see cref="IPEndPoint"/>, <see cref="TimeZoneInfo"/>, <see cref="CultureInfo"/>,
/// <see cref="Complex"/>, and <see cref="ArraySegment{T}"/> of <see cref="byte"/>.
/// </summary>
internal static class ScalarExtended
{
    internal const int MaxBigIntegerRawLength = 16_384;
    internal const int MaxBigIntegerSignificantDigits = 10_000;
    internal const int MaxIPAddressLength = 64;
    internal const int MaxIPv6ScopeLength = 16;
    internal const int MaxIPNetworkLength = 68;
    internal const int MaxIPEndPointLength = 72;
    internal const int MaxTimeZoneIdLength = 128;
    internal const int MaxCultureNameLength = 85;
    internal const int MaxCultureSubtagLength = 8;
    internal const int MaxCultureSubtagCount = 8;
    internal const int MaxComplexLength = 128;

    // ---- BigInteger ----

    internal static string FormatBigInteger(BigInteger value) =>
        value.ToString(NumberFormatInfo.InvariantInfo);

    internal static bool TryFormatBigIntegerAsciiUtf8(BigInteger value, Span<byte> destination, out int written)
    {
        if (destination.IsEmpty)
        {
            written = 0;
            return false;
        }
        StackBuffer64<char> charStorage = default;
        int limit = Math.Min(destination.Length, 64);
        Span<char> chars = charStorage.AsSpan(limit);
        if (!value.TryFormat(chars, out int charLen, default, NumberFormatInfo.InvariantInfo))
        {
            written = 0;
            return false;
        }
        if (Ascii.FromUtf16(chars[..charLen], destination, out written) != OperationStatus.Done)
        {
            written = 0;
            return false;
        }
        return true;
    }

    internal static BigInteger ParseBigInteger(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxBigIntegerRawLength)
            ThrowHelper.ThrowFormatException("The XML value exceeds the maximum supported BigInteger length.");

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
            ThrowHelper.ThrowFormatException("The XML value is not a valid BigInteger.");

        int pos = 0;
        bool negative = false;
        char first = trimmed[0];
        if (first == '-')
        {
            negative = true;
            pos = 1;
        }
        else if (first == '+')
        {
            pos = 1;
        }

        if (pos >= trimmed.Length)
            ThrowHelper.ThrowFormatException("The XML value is not a valid BigInteger.");

        int firstNonZero = -1;
        for (int i = pos; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if ((uint)(c - '0') > 9)
                ThrowHelper.ThrowFormatException("The XML value is not a valid BigInteger.");
            if (firstNonZero < 0 && c != '0')
                firstNonZero = i;
        }

        if (firstNonZero < 0)
            return BigInteger.Zero;

        int significantDigits = trimmed.Length - firstNonZero;
        if (significantDigits > MaxBigIntegerSignificantDigits)
            ThrowHelper.ThrowFormatException("The XML value exceeds the maximum supported BigInteger digit limit.");

        if (!BigInteger.TryParse(trimmed[firstNonZero..], NumberStyles.None, NumberFormatInfo.InvariantInfo, out BigInteger magnitude))
            ThrowHelper.ThrowFormatException("The XML value is not a valid BigInteger.");

        return negative ? BigInteger.Negate(magnitude) : magnitude;
    }

    // ---- Rune ----

    internal static string FormatRune(Rune value)
    {
        if (!Utf8XmlPrimitives.IsXmlChar(value.Value))
            ThrowHelper.ThrowXmlProcessingException("The Rune value is not a valid XML 1.0 character.");
        return value.ToString();
    }

    internal static Rune ParseRune(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length is 0 or > 2)
            ThrowHelper.ThrowFormatException("The XML value is not a valid Rune.");

        if (Rune.DecodeFromUtf16(text.AsSpan(), out Rune rune, out int consumed) != OperationStatus.Done ||
            consumed != text.Length)
        {
            ThrowHelper.ThrowFormatException("The XML value is not a valid Rune.");
        }

        if (!Utf8XmlPrimitives.IsXmlChar(rune.Value))
            ThrowHelper.ThrowFormatException("The XML value is not a valid XML 1.0 Rune.");

        return rune;
    }

    // ---- IPAddress ----

    internal static string FormatIPAddress(IPAddress value) =>
        value.ToString();

    internal static bool TryFormatIPAddressAsciiUtf8(IPAddress value, Span<byte> destination, out int written) =>
        value.TryFormat(destination, out written);

    internal static IPAddress ParseIPAddress(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (!TryParseStrictIPAddress(trimmed, out IPAddress? result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid IPAddress.");
        return result;
    }

    internal static bool TryParseStrictIPAddress(ReadOnlySpan<char> span, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (span.IsEmpty || span.Length > MaxIPAddressLength)
            return false;

        if (!span.Contains(':'))
            return TryParseStrictIPv4(span, out address);

        return TryParseStrictIPv6(span, out address);
    }

    internal static bool TryParseStrictIPAddressUtf8(ReadOnlySpan<byte> span, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (span.IsEmpty || span.Length > MaxIPAddressLength)
            return false;

        if (!span.Contains((byte)':'))
            return TryParseStrictIPv4Utf8(span, out address);

        return TryParseStrictIPv6Utf8(span, out address);
    }

    private static bool TryParseStrictIPv4(ReadOnlySpan<char> span, [NotNullWhen(true)] out IPAddress? address)
    {
        StackBuffer4<byte> octetsStorage = default;
        Span<byte> octets = octetsStorage.AsSpan();
        if (!TryParseStrictIPv4Octets(span, octets))
        {
            address = null;
            return false;
        }
        address = new IPAddress(octets);
        return true;
    }

    private static bool TryParseStrictIPv4Utf8(ReadOnlySpan<byte> span, [NotNullWhen(true)] out IPAddress? address)
    {
        StackBuffer4<byte> octetsStorage = default;
        Span<byte> octets = octetsStorage.AsSpan();
        if (!TryParseStrictIPv4OctetsUtf8(span, octets))
        {
            address = null;
            return false;
        }
        address = new IPAddress(octets);
        return true;
    }

    private static bool TryParseStrictIPv4Octets(ReadOnlySpan<char> span, Span<byte> octets)
    {
        if (span.Length is < 7 or > 15)
            return false;

        int pos = 0;
        for (int octetIndex = 0; octetIndex < 4; octetIndex++)
        {
            if (octetIndex > 0)
            {
                if (pos >= span.Length || span[pos] != '.')
                    return false;
                pos++;
            }

            int start = pos;
            int val = 0;
            while (pos < span.Length && (uint)(span[pos] - '0') <= 9)
            {
                if (pos - start >= 3)
                    return false;
                val = val * 10 + (span[pos] - '0');
                pos++;
            }

            int len = pos - start;
            if (len == 0 || (len > 1 && span[start] == '0') || val > 255)
                return false;

            octets[octetIndex] = (byte)val;
        }

        return pos == span.Length;
    }

    private static bool TryParseStrictIPv4OctetsUtf8(ReadOnlySpan<byte> span, Span<byte> octets)
    {
        if (span.Length is < 7 or > 15)
            return false;

        int pos = 0;
        for (int octetIndex = 0; octetIndex < 4; octetIndex++)
        {
            if (octetIndex > 0)
            {
                if (pos >= span.Length || span[pos] != (byte)'.')
                    return false;
                pos++;
            }

            int start = pos;
            int val = 0;
            while (pos < span.Length && (uint)(span[pos] - (byte)'0') <= 9)
            {
                if (pos - start >= 3)
                    return false;
                val = val * 10 + (span[pos] - (byte)'0');
                pos++;
            }

            int len = pos - start;
            if (len == 0 || (len > 1 && span[start] == (byte)'0') || val > 255)
                return false;

            octets[octetIndex] = (byte)val;
        }

        return pos == span.Length;
    }

    private static bool TryParseStrictIPv6(ReadOnlySpan<char> span, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (span.Length is < 2 or > MaxIPAddressLength)
            return false;

        int pct = span.IndexOf('%');
        ReadOnlySpan<char> addrPart;
        bool requiresResolvedNonZeroScope = false;
        if (pct >= 0)
        {
            addrPart = span[..pct];
            ReadOnlySpan<char> scopePart = span[(pct + 1)..];
            if (addrPart.Length < 2 || scopePart.IsEmpty || scopePart.Length > MaxIPv6ScopeLength)
                return false;

            bool allDigits = true;
            for (int i = 0; i < scopePart.Length; i++)
            {
                char c = scopePart[i];
                if (char.IsAsciiDigit(c))
                    continue;
                allDigits = false;
                if (!char.IsAsciiLetter(c) && c is not ('.' or '_' or '-'))
                    return false;
            }

            if (allDigits)
            {
                if (scopePart.Length > 1 && scopePart[0] == '0')
                    return false;
                if (!uint.TryParse(scopePart, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    return false;
            }
            else
            {
                requiresResolvedNonZeroScope = true;
            }
        }
        else
        {
            addrPart = span;
        }

        bool hasDot = false;
        for (int i = 0; i < addrPart.Length; i++)
        {
            char c = addrPart[i];
            if (c == '.')
            {
                hasDot = true;
                continue;
            }
            if (c == ':' || char.IsAsciiHexDigit(c))
                continue;
            return false;
        }

        if (hasDot)
        {
            int lastColon = addrPart.LastIndexOf(':');
            if (lastColon < 0)
                return false;
            StackBuffer4<byte> embeddedOctets = default;
            if (!TryParseStrictIPv4Octets(addrPart[(lastColon + 1)..], embeddedOctets.AsSpan()))
                return false;
        }

        if (!IPAddress.TryParse(span, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
            return false;

        if (requiresResolvedNonZeroScope && parsed.ScopeId == 0)
            return false;

        address = parsed;
        return true;
    }

    private static bool TryParseStrictIPv6Utf8(ReadOnlySpan<byte> span, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (span.Length is < 2 or > MaxIPAddressLength)
            return false;

        int pct = span.IndexOf((byte)'%');
        ReadOnlySpan<byte> addrPart;
        bool requiresResolvedNonZeroScope = false;
        if (pct >= 0)
        {
            addrPart = span[..pct];
            ReadOnlySpan<byte> scopePart = span[(pct + 1)..];
            if (addrPart.Length < 2 || scopePart.IsEmpty || scopePart.Length > MaxIPv6ScopeLength)
                return false;

            bool allDigits = true;
            for (int i = 0; i < scopePart.Length; i++)
            {
                byte b = scopePart[i];
                if ((uint)(b - (byte)'0') <= 9)
                    continue;
                allDigits = false;
                if (!IsAsciiLetter(b) && b is not ((byte)'.' or (byte)'_' or (byte)'-'))
                    return false;
            }

            if (allDigits)
            {
                if (scopePart.Length > 1 && scopePart[0] == (byte)'0')
                    return false;
                if (!Utf8Parser.TryParse(scopePart, out uint _, out int consumed) || consumed != scopePart.Length)
                    return false;
            }
            else
            {
                requiresResolvedNonZeroScope = true;
            }
        }
        else
        {
            addrPart = span;
        }

        bool hasDot = false;
        for (int i = 0; i < addrPart.Length; i++)
        {
            byte b = addrPart[i];
            if (b == (byte)'.')
            {
                hasDot = true;
                continue;
            }
            if (b == (byte)':' || IsAsciiHexDigit(b))
                continue;
            return false;
        }

        if (hasDot)
        {
            int lastColon = addrPart.LastIndexOf((byte)':');
            if (lastColon < 0)
                return false;
            StackBuffer4<byte> embeddedOctets = default;
            if (!TryParseStrictIPv4OctetsUtf8(addrPart[(lastColon + 1)..], embeddedOctets.AsSpan()))
                return false;
        }

        if (!IPAddress.TryParse(span, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetworkV6)
            return false;

        if (requiresResolvedNonZeroScope && parsed.ScopeId == 0)
            return false;

        address = parsed;
        return true;
    }

    // ---- IPNetwork ----

    internal static string FormatIPNetwork(IPNetwork value) =>
        value.ToString();

    internal static bool TryFormatIPNetworkAsciiUtf8(IPNetwork value, Span<byte> destination, out int written) =>
        value.TryFormat(destination, out written);

    internal static IPNetwork ParseIPNetwork(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (!TryParseIPNetwork(trimmed, out IPNetwork result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid IPNetwork.");
        return result;
    }

    internal static bool TryParseIPNetwork(ReadOnlySpan<char> trimmed, out IPNetwork result)
    {
        result = default;
        if (trimmed.IsEmpty || trimmed.Length > MaxIPNetworkLength)
            return false;

        int slash = trimmed.IndexOf('/');
        if (slash <= 0 || slash == trimmed.Length - 1 || trimmed[(slash + 1)..].Contains('/'))
            return false;

        ReadOnlySpan<char> ipPart = trimmed[..slash];
        ReadOnlySpan<char> prefixPart = trimmed[(slash + 1)..];
        if (!TryParseCanonicalUIntInRange(prefixPart, 128, out int prefixLength))
            return false;

        if (!TryParseStrictIPAddress(ipPart, out IPAddress? addr))
            return false;

        int maxPrefix = addr.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength > maxPrefix)
            return false;

        result = new IPNetwork(addr, prefixLength);
        return true;
    }

    internal static bool TryParseIPNetworkUtf8(ReadOnlySpan<byte> trimmed, out IPNetwork result)
    {
        result = default;
        if (trimmed.IsEmpty || trimmed.Length > MaxIPNetworkLength)
            return false;

        int slash = trimmed.IndexOf((byte)'/');
        if (slash <= 0 || slash == trimmed.Length - 1 || trimmed[(slash + 1)..].Contains((byte)'/'))
            return false;

        ReadOnlySpan<byte> ipPart = trimmed[..slash];
        ReadOnlySpan<byte> prefixPart = trimmed[(slash + 1)..];
        if (!TryParseCanonicalUIntInRangeUtf8(prefixPart, 128, out int prefixLength))
            return false;

        if (!TryParseStrictIPAddressUtf8(ipPart, out IPAddress? addr))
            return false;

        int maxPrefix = addr.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength > maxPrefix)
            return false;

        result = new IPNetwork(addr, prefixLength);
        return true;
    }

    // ---- IPEndPoint ----

    internal static string FormatIPEndPoint(IPEndPoint value) =>
        value.ToString();

    internal static bool TryFormatIPEndPointAsciiUtf8(IPEndPoint value, Span<byte> destination, out int written)
    {
        if (value.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (destination.Length < 4)
            {
                written = 0;
                return false;
            }
            destination[0] = (byte)'[';
            if (!value.Address.TryFormat(destination[1..], out int addrLen))
            {
                written = 0;
                return false;
            }
            int pos = 1 + addrLen;
            if (pos + 2 >= destination.Length)
            {
                written = 0;
                return false;
            }
            destination[pos++] = (byte)']';
            destination[pos++] = (byte)':';
            if (!Utf8Formatter.TryFormat(value.Port, destination[pos..], out int portLen))
            {
                written = 0;
                return false;
            }
            written = pos + portLen;
            return true;
        }

        if (!value.Address.TryFormat(destination, out int ipv4Len))
        {
            written = 0;
            return false;
        }
        int ipv4Pos = ipv4Len;
        if (ipv4Pos + 1 >= destination.Length)
        {
            written = 0;
            return false;
        }
        destination[ipv4Pos++] = (byte)':';
        if (!Utf8Formatter.TryFormat(value.Port, destination[ipv4Pos..], out int ipv4PortLen))
        {
            written = 0;
            return false;
        }
        written = ipv4Pos + ipv4PortLen;
        return true;
    }

    internal static IPEndPoint ParseIPEndPoint(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (!TryParseIPEndPoint(trimmed, out IPEndPoint? result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid IPEndPoint.");
        return result;
    }

    internal static bool TryParseIPEndPoint(ReadOnlySpan<char> trimmed, [NotNullWhen(true)] out IPEndPoint? result)
    {
        result = null;
        if (trimmed.IsEmpty || trimmed.Length > MaxIPEndPointLength)
            return false;

        if (trimmed[0] == '[')
        {
            int close = trimmed.IndexOf(']');
            if (close <= 1 || close + 2 >= trimmed.Length || trimmed[close + 1] != ':')
                return false;

            ReadOnlySpan<char> ipPart = trimmed[1..close];
            ReadOnlySpan<char> portPart = trimmed[(close + 2)..];
            if (!TryParseCanonicalUIntInRange(portPart, IPEndPoint.MaxPort, out int port))
                return false;

            if (!ipPart.Contains(':') || !TryParseStrictIPv6(ipPart, out IPAddress? addr))
                return false;

            result = new IPEndPoint(addr, port);
            return true;
        }

        int colon = trimmed.IndexOf(':');
        if (colon <= 0 || colon == trimmed.Length - 1 || trimmed[(colon + 1)..].Contains(':'))
            return false;

        ReadOnlySpan<char> ipv4Part = trimmed[..colon];
        ReadOnlySpan<char> ipv4PortPart = trimmed[(colon + 1)..];
        if (!TryParseCanonicalUIntInRange(ipv4PortPart, IPEndPoint.MaxPort, out int ipv4Port))
            return false;

        if (!TryParseStrictIPv4(ipv4Part, out IPAddress? ipv4Addr))
            return false;

        result = new IPEndPoint(ipv4Addr, ipv4Port);
        return true;
    }

    // ---- TimeZoneInfo ----

    internal static string FormatTimeZoneInfo(TimeZoneInfo value) =>
        value.Id;

    internal static TimeZoneInfo ParseTimeZoneInfo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty || trimmed.Length > MaxTimeZoneIdLength)
            ThrowHelper.ThrowFormatException("The XML value is not a valid TimeZoneInfo identifier.");

        if (trimmed[0] == '/' || trimmed[^1] == '/')
            ThrowHelper.ThrowFormatException("The XML value is not a valid TimeZoneInfo identifier.");

        char prev = '\0';
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '-' or '+' or '.' or ' ' or '(' or ')' or ':'))
                ThrowHelper.ThrowFormatException("The XML value is not a valid TimeZoneInfo identifier.");
            if ((c == '.' && prev == '.') || (c == '/' && prev == '/'))
                ThrowHelper.ThrowFormatException("The XML value is not a valid TimeZoneInfo identifier.");
            prev = c;
        }

        string id = trimmed.Length == text.Length ? text : trimmed.ToString();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? tz))
            ThrowHelper.ThrowFormatException("The XML value is not a valid TimeZoneInfo identifier.");

        return tz;
    }

    // ---- CultureInfo ----

    internal static string FormatCultureInfo(CultureInfo value) =>
        value.Name;

    internal static CultureInfo ParseCultureInfo(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            return CultureInfo.InvariantCulture;

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty || trimmed.Length > MaxCultureNameLength)
            ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");

        if (trimmed[0] == '-' || trimmed[^1] == '-')
            ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");

        int subtagCount = 1;
        int subtagLen = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '-')
            {
                // Reject empty ("--") and 1-character BCP-47 singleton subtags (x-, -x-, -u-, -t-, i-)
                // which bypass ICU's predefinedOnly check and can allocate unbounded synthetic CultureData entries.
                if (subtagLen < 2)
                    ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
                subtagCount++;
                if (subtagCount > MaxCultureSubtagCount)
                    ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
                subtagLen = 0;
            }
            else if (subtagCount == 1 ? char.IsAsciiLetter(c) : char.IsAsciiLetterOrDigit(c))
            {
                subtagLen++;
                if (subtagLen > MaxCultureSubtagLength)
                    ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
            }
            else
            {
                ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
            }
        }

        if (subtagLen < 2)
            ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");

        string name = trimmed.Length == text.Length ? text : trimmed.ToString();
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            if (culture.Name.Length == 0)
                ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
            return culture;
        }
        catch (CultureNotFoundException)
        {
            ThrowHelper.ThrowFormatException("The XML value is not a valid CultureInfo name.");
            return null!;
        }
    }

    // ---- Complex ----

    internal static string FormatComplex(Complex value) =>
        string.Concat(Scalar.FormatDouble(value.Real), ",", Scalar.FormatDouble(value.Imaginary));

    internal static bool TryFormatComplexAsciiUtf8(Complex value, Span<byte> destination, out int written)
    {
        if (!TryFormatXsdDoubleUtf8(value.Real, destination, out int realLen) || realLen >= destination.Length)
        {
            written = 0;
            return false;
        }
        destination[realLen] = (byte)',';
        if (!TryFormatXsdDoubleUtf8(value.Imaginary, destination[(realLen + 1)..], out int imagLen))
        {
            written = 0;
            return false;
        }
        written = realLen + 1 + imagLen;
        return true;
    }

    internal static Complex ParseComplex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (!TryParseComplex(trimmed, out Complex result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid Complex.");
        return result;
    }

    internal static bool TryParseComplex(ReadOnlySpan<char> trimmed, out Complex result)
    {
        result = default;
        if (trimmed.IsEmpty || trimmed.Length > MaxComplexLength)
            return false;

        int comma = trimmed.IndexOf(',');
        if (comma <= 0 || comma == trimmed.Length - 1 || trimmed[(comma + 1)..].Contains(','))
            return false;

        ReadOnlySpan<char> realSpan = trimmed[..comma].Trim(" \t\r\n");
        ReadOnlySpan<char> imagSpan = trimmed[(comma + 1)..].Trim(" \t\r\n");
        if (!TryParseXsdDouble(realSpan, out double real) || !TryParseXsdDouble(imagSpan, out double imag))
            return false;

        result = new Complex(real, imag);
        return true;
    }

    internal static bool TryParseComplexUtf8(ReadOnlySpan<byte> trimmed, out Complex result)
    {
        result = default;
        if (trimmed.IsEmpty || trimmed.Length > MaxComplexLength)
            return false;

        int comma = trimmed.IndexOf((byte)',');
        if (comma <= 0 || comma == trimmed.Length - 1 || trimmed[(comma + 1)..].Contains((byte)','))
            return false;

        ReadOnlySpan<byte> realSpan = Utf8XmlPrimitives.TrimXmlSpace(trimmed[..comma]);
        ReadOnlySpan<byte> imagSpan = Utf8XmlPrimitives.TrimXmlSpace(trimmed[(comma + 1)..]);
        if (!TryParseXsdDoubleUtf8(realSpan, out double real) || !TryParseXsdDoubleUtf8(imagSpan, out double imag))
            return false;

        result = new Complex(real, imag);
        return true;
    }

    // ---- ArraySegment<byte> & Strict Canonical Base64 ----

    internal static string FormatArraySegmentByte(ArraySegment<byte> value) =>
        value.Count == 0 ? string.Empty : Convert.ToBase64String(value.Array!, value.Offset, value.Count);

    internal static ArraySegment<byte> ParseArraySegmentByte(string text) =>
        new(ParseBase64Strict(text));

    internal static byte[] ParseBase64Strict(string text)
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
                padCount++;
                if (padCount > 2)
                    ThrowHelper.ThrowInvalidBase64();
            }
            else
            {
                if (sawPadding || Base64CharValue(c) < 0)
                    ThrowHelper.ThrowInvalidBase64();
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
            return [];

        if ((nonWsCount & 3) != 0)
            ThrowHelper.ThrowInvalidBase64();

        // RFC 4648 §3.5: unused trailing bits before '=' padding must be zero.
        if (padCount == 2)
        {
            if (c2 != '=' || c3 != '=' || (Base64CharValue(c1) & 0x0F) != 0)
                ThrowHelper.ThrowInvalidBase64();
        }
        else if (padCount == 1)
        {
            if (c3 != '=' || (Base64CharValue(c2) & 0x03) != 0)
                ThrowHelper.ThrowInvalidBase64();
        }

        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            ThrowHelper.ThrowInvalidBase64();
            return [];
        }
    }

    // ---- Shared private helpers ----

    private static bool TryParseCanonicalUIntInRange(ReadOnlySpan<char> span, int maxInclusive, out int value)
    {
        value = 0;
        if (span.IsEmpty || span.Length > 5)
            return false;
        if (span.Length > 1 && span[0] == '0')
            return false;

        int acc = 0;
        for (int i = 0; i < span.Length; i++)
        {
            uint d = (uint)(span[i] - '0');
            if (d > 9)
                return false;
            acc = acc * 10 + (int)d;
        }

        if (acc > maxInclusive)
            return false;

        value = acc;
        return true;
    }

    private static bool TryParseCanonicalUIntInRangeUtf8(ReadOnlySpan<byte> span, int maxInclusive, out int value)
    {
        value = 0;
        if (span.IsEmpty || span.Length > 5)
            return false;
        if (span.Length > 1 && span[0] == (byte)'0')
            return false;

        int acc = 0;
        for (int i = 0; i < span.Length; i++)
        {
            uint d = (uint)(span[i] - (byte)'0');
            if (d > 9)
                return false;
            acc = acc * 10 + (int)d;
        }

        if (acc > maxInclusive)
            return false;

        value = acc;
        return true;
    }

    private static bool TryFormatXsdDoubleUtf8(double value, Span<byte> destination, out int written)
    {
        if (double.IsNegativeInfinity(value))
            return TryCopyBytes("-INF"u8, destination, out written);
        if (double.IsPositiveInfinity(value))
            return TryCopyBytes("INF"u8, destination, out written);
        if (double.IsNaN(value))
            return TryCopyBytes("NaN"u8, destination, out written);
        if (value == 0d && double.IsNegative(value))
            return TryCopyBytes("-0"u8, destination, out written);
        return value.TryFormat(destination, out written, "R", NumberFormatInfo.InvariantInfo);
    }

    private static bool TryParseXsdDouble(ReadOnlySpan<char> span, out double value)
    {
        if (!XmlScalar.TryParseDouble(span, out value))
            return false;
        if (value == 0d && span[0] == '-')
            value = -0d;
        return true;
    }

    private static bool TryParseXsdDoubleUtf8(ReadOnlySpan<byte> span, out double value)
    {
        if (!XmlScalar.TryParseDouble(span, out value))
            return false;
        if (value == 0d && span[0] == (byte)'-')
            value = -0d;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCopyBytes(ReadOnlySpan<byte> literal, Span<byte> destination, out int written)
    {
        if (!literal.TryCopyTo(destination))
        {
            written = 0;
            return false;
        }
        written = literal.Length;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiLetter(byte b) =>
        (uint)((b | 0x20) - (byte)'a') <= ('z' - 'a');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiHexDigit(byte b) =>
        (uint)(b - (byte)'0') <= 9 || (uint)((b | 0x20) - (byte)'a') <= 5;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Base64CharValue(char c)
    {
        if ((uint)(c - 'A') <= ('Z' - 'A')) return c - 'A';
        if ((uint)(c - 'a') <= ('z' - 'a')) return c - 'a' + 26;
        if ((uint)(c - '0') <= 9) return c - '0' + 52;
        if (c == '+') return 62;
        if (c == '/') return 63;
        return -1;
    }
}
