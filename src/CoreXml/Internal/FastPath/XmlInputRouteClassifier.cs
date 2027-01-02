using System.Runtime.CompilerServices;

namespace CoreXml.Internal;

/// <summary>
/// Upfront O(1) header classification for XML byte payloads so deserialization entry points
/// route straight to the right engine tier without redundant fast-path or byte-reader retries.
/// </summary>
internal enum XmlByteRouteKind : byte
{
    /// <summary>Header is compatible with Tier 1 (<see cref="FastXmlReader"/>).</summary>
    FastUtf8Eligible = 0,

    /// <summary>
    /// Header is UTF-8 XML 1.0 but intentionally declined by Tier 1 (e.g., leading prolog comment,
    /// non-xml processing instruction, or 5th-Edition non-1.0 version); skip Tier 1 and check Tier 2
    /// (<see cref="Reader.Utf8CoreXmlReader"/>).
    /// </summary>
    GeneralUtf8Only = 1,

    /// <summary>
    /// Header requires Tier 3 (<see cref="Reader.Utf16ConformanceXmlReader"/>) or will fail during prolog
    /// parsing (non-UTF-8 BOM/signature, XML 1.1, DTD, non-UTF-8/malformed XML declaration, double BOM,
    /// leading whitespace before XML declaration, or non-markup start); skip both Tier 1 and Tier 2.
    /// </summary>
    ConformanceFallback = 2,
}

/// <summary>
/// Shared O(1) header and XML 1.0 declaration classifier used across <see cref="FastXmlReader"/>,
/// <see cref="ReflectionFastRead"/>, <see cref="XmlSerializer"/>, and <see cref="Reader.Utf8CoreXmlReader"/> pre-screens.
/// </summary>
internal static class XmlInputRouteClassifier
{
    private const int MaxXmlDeclarationScanLength = 256;

    /// <summary>
    /// Returns <see langword="true"/> when the leading bytes match a non-UTF-8 wire encoding signature
    /// (UTF-16/UTF-32 BOM, NUL-padded UTF-16/UTF-32 without BOM, or EBCDIC).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool HasNonUtf8ByteSignature(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return false;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return false;
        return bytes[0] is 0x00 or 0x4C ||
            (bytes.Length >= 2 &&
             ((bytes[0] == 0xFF && bytes[1] == 0xFE) ||
              (bytes[0] == 0xFE && bytes[1] == 0xFF) ||
              bytes[1] == 0x00));
    }

    /// <summary>
    /// Classifies an incoming byte payload in O(1) (inspecting only the optional BOM, optional XML
    /// declaration up to 256 bytes, leading whitespace, and first two bytes of the opening construct).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static XmlByteRouteKind ClassifyUtf8ByteHeader(ReadOnlySpan<byte> bytes, XmlSerializerOptions options)
    {
        // Fast path for bare UTF-8 XML 1.0 payloads starting directly with '<' followed by an ASCII
        // letter/'_' or UTF-8 lead byte (all > '?'): guarantees no BOM, no UTF-16/UTF-32/EBCDIC,
        // no XMLDecl, no DTD, no comment/PI, and no leading whitespace.
        if (!options.IsXml11 && options.HasDefaultReadSecurityOptions && bytes.Length >= 2 && bytes[0] == (byte)'<' && bytes[1] > (byte)'?')
            return XmlByteRouteKind.FastUtf8Eligible;
        return ClassifyUtf8ByteHeaderSlow(bytes, options);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static XmlByteRouteKind ClassifyUtf8ByteHeaderSlow(ReadOnlySpan<byte> bytes, XmlSerializerOptions options)
    {
        if (options.IsXml11 || bytes.IsEmpty)
            return XmlByteRouteKind.ConformanceFallback;

        if (!options.HasDefaultReadSecurityOptions)
        {
            bool nonUtf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return !nonUtf8Bom && HasNonUtf8ByteSignature(bytes)
                ? XmlByteRouteKind.ConformanceFallback
                : XmlByteRouteKind.GeneralUtf8Only;
        }

        bool utf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        if (!utf8Bom && HasNonUtf8ByteSignature(bytes))
            return XmlByteRouteKind.ConformanceFallback;

        ReadOnlySpan<byte> payload = utf8Bom ? bytes[3..] : bytes;
        if (payload.IsEmpty)
            return XmlByteRouteKind.ConformanceFallback;

        // XML 1.0 §2.8: XMLDecl is only legal at byte 0 of the document entity (immediately after optional BOM).
        if (StartsWithXmlDeclMarker(payload))
        {
            bool fourthEdition = options.XmlEdition == Xml10Edition.Fourth;
            if (TrySkipLeadingUtf8Xml10Declaration(payload, fourthEdition: true, requireVersion10Only: true, out int afterDecl))
            {
                payload = payload[afterDecl..];
            }
            else if (!fourthEdition &&
                     TrySkipLeadingUtf8Xml10Declaration(payload, fourthEdition: false, requireVersion10Only: false, out _))
            {
                // Valid Fifth-Edition 1.x (x != 0, x != 1) declaration: eligible for Tier 2, not Tier 1.
                return XmlByteRouteKind.GeneralUtf8Only;
            }
            else
            {
                return XmlByteRouteKind.ConformanceFallback;
            }
        }

        int ws = 0;
        while (ws < payload.Length && Utf8XmlPrimitives.IsXmlSpace(payload[ws]))
            ws++;
        payload = payload[ws..];

        if (payload.Length < 2 || payload[0] != (byte)'<')
            return XmlByteRouteKind.ConformanceFallback;

        byte next = payload[1];
        if (next == (byte)'!')
        {
            if (payload.Length >= 3 && payload[2] == (byte)'D')
                return XmlByteRouteKind.ConformanceFallback;
            return payload.Length >= 4 && payload[2] == (byte)'-' && payload[3] == (byte)'-'
                ? XmlByteRouteKind.GeneralUtf8Only
                : XmlByteRouteKind.ConformanceFallback;
        }

        if (next == (byte)'?')
        {
            // An <?xml ...?> after leading whitespace or after a first XMLDecl is a W3C fatal error.
            if (StartsWithXmlDeclMarker(payload))
                return XmlByteRouteKind.ConformanceFallback;
            return XmlByteRouteKind.GeneralUtf8Only;
        }

        return XmlByteRouteKind.FastUtf8Eligible;
    }

    /// <summary>
    /// O(1) upfront check for decoded <see cref="ReadOnlySpan{T}"/> (<see cref="char"/>) inputs so
    /// <c>TryDeserializeChars</c> skips UTF-16→UTF-8 buffer rental and transcoding when the header
    /// cannot run on Tier 1 (<see cref="FastXmlReader"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsFastCharHeaderEligible(ReadOnlySpan<char> xml, XmlSerializerOptions options)
    {
        if (!options.IsXml11 && options.HasDefaultReadSecurityOptions && xml.Length >= 2 && xml[0] == '<' && xml[1] > '?' && xml.Length <= options.MaxCharactersInDocument)
            return true;
        return IsFastCharHeaderEligibleSlow(xml, options);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsFastCharHeaderEligibleSlow(ReadOnlySpan<char> xml, XmlSerializerOptions options)
    {
        if (!options.HasDefaultReadSecurityOptions || options.IsXml11 || xml.IsEmpty || xml[0] == '\uFEFF' || xml.Length > options.MaxCharactersInDocument)
            return false;

        ReadOnlySpan<char> payload = xml;
        if (StartsWithXmlDeclMarker(payload))
        {
            if (!TrySkipLeadingCharXml10Declaration(payload, out int afterDecl))
                return false;
            payload = payload[afterDecl..];
        }

        int ws = 0;
        while (ws < payload.Length && IsXmlSpaceChar(payload[ws]))
            ws++;
        payload = payload[ws..];

        if (payload.Length < 2 || payload[0] != '<')
            return false;

        char next = payload[1];
        return next is not ('?' or '!');
    }

    /// <summary>
    /// Strictly validates a leading UTF-8 XML 1.0 declaration (<c>&lt;?xml ...?&gt;</c>) at byte 0 of
    /// <paramref name="payload"/> and returns the byte index immediately past <c>?&gt;</c>.
    /// </summary>
    internal static bool TrySkipLeadingUtf8Xml10Declaration(
        ReadOnlySpan<byte> payload,
        bool fourthEdition,
        bool requireVersion10Only,
        out int afterDecl)
    {
        afterDecl = 0;
        if (payload.Length < 5 ||
            payload[0] != (byte)'<' || payload[1] != (byte)'?' ||
            payload[2] != (byte)'x' || payload[3] != (byte)'m' || payload[4] != (byte)'l')
            return false;

        int searchLen = Math.Min(payload.Length, MaxXmlDeclarationScanLength);
        int closeIdx = payload[..searchLen].IndexOf("?>"u8);
        if (closeIdx < 5)
            return false;

        ReadOnlySpan<byte> s = payload[5..closeIdx];
        if (!SkipDeclWs(ref s))
            return false;
        if (!TryReadDeclPseudoAttr(ref s, "version"u8, out ReadOnlySpan<byte> version))
            return false;

        if (requireVersion10Only || fourthEdition)
        {
            if (!version.SequenceEqual("1.0"u8))
                return false;
        }
        else
        {
            if (version.Length < 3 || version[0] != (byte)'1' || version[1] != (byte)'.' ||
                version[2..].ContainsAnyExceptInRange((byte)'0', (byte)'9') ||
                version.SequenceEqual("1.1"u8))
                return false;
        }

        bool hadWs = SkipDeclWs(ref s);
        if (!s.IsEmpty && s[0] == (byte)'e')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "encoding"u8, out ReadOnlySpan<byte> enc))
                return false;
            if (enc.Length != 5 ||
                (enc[0] | 0x20) != (byte)'u' || (enc[1] | 0x20) != (byte)'t' ||
                (enc[2] | 0x20) != (byte)'f' || enc[3] != (byte)'-' || enc[4] != (byte)'8')
                return false;
            hadWs = SkipDeclWs(ref s);
        }

        if (!s.IsEmpty && s[0] == (byte)'s')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "standalone"u8, out ReadOnlySpan<byte> sd))
                return false;
            if (!sd.SequenceEqual("yes"u8) && !sd.SequenceEqual("no"u8))
                return false;
            SkipDeclWs(ref s);
        }

        if (!s.IsEmpty)
            return false;

        afterDecl = closeIdx + 2;
        return true;

        static bool SkipDeclWs(ref ReadOnlySpan<byte> span)
        {
            int i = 0;
            while (i < span.Length && Utf8XmlPrimitives.IsXmlSpace(span[i]))
                i++;
            if (i == 0)
                return false;
            span = span[i..];
            return true;
        }

        static bool TryReadDeclPseudoAttr(ref ReadOnlySpan<byte> span, ReadOnlySpan<byte> name, out ReadOnlySpan<byte> value)
        {
            value = default;
            if (!span.StartsWith(name))
                return false;
            span = span[name.Length..];
            SkipDeclWs(ref span);
            if (span.IsEmpty || span[0] != (byte)'=')
                return false;
            span = span[1..];
            SkipDeclWs(ref span);
            if (span.IsEmpty)
                return false;
            byte quote = span[0];
            if (quote is not ((byte)'"' or (byte)'\''))
                return false;
            span = span[1..];
            int close = span.IndexOf(quote);
            if (close < 0)
                return false;
            value = span[..close];
            span = span[(close + 1)..];
            return true;
        }
    }

    private static bool TrySkipLeadingCharXml10Declaration(ReadOnlySpan<char> payload, out int afterDecl)
    {
        afterDecl = 0;
        if (payload.Length < 5 ||
            payload[0] != '<' || payload[1] != '?' ||
            payload[2] != 'x' || payload[3] != 'm' || payload[4] != 'l')
            return false;

        int searchLen = Math.Min(payload.Length, MaxXmlDeclarationScanLength);
        int closeIdx = payload[..searchLen].IndexOf("?>", StringComparison.Ordinal);
        if (closeIdx < 5)
            return false;

        ReadOnlySpan<char> s = payload[5..closeIdx];
        if (!SkipDeclWs(ref s))
            return false;
        if (!TryReadDeclPseudoAttr(ref s, "version", out ReadOnlySpan<char> version) ||
            version is not "1.0")
            return false;

        bool hadWs = SkipDeclWs(ref s);
        if (!s.IsEmpty && s[0] == 'e')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "encoding", out ReadOnlySpan<char> enc))
                return false;
            if (enc.Length != 5 ||
                (enc[0] | 0x20) != 'u' || (enc[1] | 0x20) != 't' ||
                (enc[2] | 0x20) != 'f' || enc[3] != '-' || enc[4] != '8')
                return false;
            hadWs = SkipDeclWs(ref s);
        }

        if (!s.IsEmpty && s[0] == 's')
        {
            if (!hadWs || !TryReadDeclPseudoAttr(ref s, "standalone", out ReadOnlySpan<char> sd))
                return false;
            if (sd is not ("yes" or "no"))
                return false;
            SkipDeclWs(ref s);
        }

        if (!s.IsEmpty)
            return false;

        afterDecl = closeIdx + 2;
        return true;

        static bool SkipDeclWs(ref ReadOnlySpan<char> span)
        {
            int i = 0;
            while (i < span.Length && IsXmlSpaceChar(span[i]))
                i++;
            if (i == 0)
                return false;
            span = span[i..];
            return true;
        }

        static bool TryReadDeclPseudoAttr(ref ReadOnlySpan<char> span, ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
        {
            value = default;
            if (!span.StartsWith(name))
                return false;
            span = span[name.Length..];
            SkipDeclWs(ref span);
            if (span.IsEmpty || span[0] != '=')
                return false;
            span = span[1..];
            SkipDeclWs(ref span);
            if (span.IsEmpty)
                return false;
            char quote = span[0];
            if (quote is not ('"' or '\''))
                return false;
            span = span[1..];
            int close = span.IndexOf(quote);
            if (close < 0)
                return false;
            value = span[..close];
            span = span[(close + 1)..];
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool StartsWithXmlDeclMarker(ReadOnlySpan<byte> payload) =>
        payload.Length >= 5 &&
        payload[0] == (byte)'<' && payload[1] == (byte)'?' &&
        (payload[2] | 0x20) == (byte)'x' &&
        (payload[3] | 0x20) == (byte)'m' &&
        (payload[4] | 0x20) == (byte)'l' &&
        (payload.Length == 5 || Utf8XmlPrimitives.IsXmlSpace(payload[5]) || payload[5] == (byte)'?');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StartsWithXmlDeclMarker(ReadOnlySpan<char> payload) =>
        payload.Length >= 5 &&
        payload[0] == '<' && payload[1] == '?' &&
        (payload[2] | 0x20) == 'x' &&
        (payload[3] | 0x20) == 'm' &&
        (payload[4] | 0x20) == 'l' &&
        (payload.Length == 5 || IsXmlSpaceChar(payload[5]) || payload[5] == '?');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsXmlSpaceChar(char c) => c is ' ' or '\t' or '\r' or '\n';
}
