using System.Buffers;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Reader;

namespace System.Text.Xml;

/// <summary>
/// Character encoding detected from an XML byte stream's BOM or initial markup pattern.
/// </summary>
public enum XmlDetectedEncoding
{
    /// <summary>UTF-8 without a byte order mark (or ASCII-compatible default).</summary>
    Utf8 = 0,
    /// <summary>UTF-8 preceded by the three-byte BOM (<c>EF BB BF</c>).</summary>
    Utf8WithBom = 1,
    /// <summary>UTF-16 little-endian without a BOM (detected from <c>3C 00</c>).</summary>
    Utf16LittleEndian = 2,
    /// <summary>UTF-16 little-endian preceded by the BOM (<c>FF FE</c>).</summary>
    Utf16LittleEndianWithBom = 3,
    /// <summary>UTF-16 big-endian without a BOM (detected from <c>00 3C</c>).</summary>
    Utf16BigEndian = 4,
    /// <summary>UTF-16 big-endian preceded by the BOM (<c>FE FF</c>).</summary>
    Utf16BigEndianWithBom = 5,
    /// <summary>UTF-32 little-endian preceded by the BOM (<c>FF FE 00 00</c>).</summary>
    Utf32LittleEndianWithBom = 6,
    /// <summary>UTF-32 big-endian preceded by the BOM (<c>00 00 FE FF</c>).</summary>
    Utf32BigEndianWithBom = 7,
    /// <summary>UTF-32 little-endian without a BOM (detected from <c>3C 00 00 00</c>).</summary>
    Utf32LittleEndian = 8,
    /// <summary>UTF-32 big-endian without a BOM (detected from <c>00 00 00 3C</c>).</summary>
    Utf32BigEndian = 9,
}

/// <summary>
/// Classification of an external transport charset (such as an HTTP <c>Content-Type</c> <c>charset</c> parameter)
/// resolved for XML streaming transcoding.
/// </summary>
public enum XmlTransportCharsetKind
{
    /// <summary>UTF-8 or omitted/default charset.</summary>
    Utf8 = 0,
    /// <summary>Ambiguous <c>utf-16</c> charset whose byte order is governed by a BOM.</summary>
    Utf16Ambiguous = 1,
    /// <summary>Explicit little-endian UTF-16 (<c>utf-16le</c>).</summary>
    Utf16LittleEndian = 2,
    /// <summary>Explicit big-endian UTF-16 (<c>utf-16be</c>).</summary>
    Utf16BigEndian = 3,
    /// <summary>Any non-UTF-8/non-UTF-16 single-byte or multi-byte character encoding.</summary>
    Other = 4,
}

/// <summary>
/// Shared XML encoding detection, strict character codecs, and bounded streaming transcoding adapters.
/// </summary>
public static class XmlEncoding
{
    private const int MaxEncodingNameLength = 64;

    private static readonly UTF8Encoding s_strictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding s_strictUtf8WithBom = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16LeNoBom = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16LeWithBom = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16BeNoBom = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16BeWithBom = new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
    internal static readonly UTF32Encoding StrictUtf32LeNoBom = new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
    internal static readonly UTF32Encoding StrictUtf32BeNoBom = new(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);
    internal static readonly Encoding StrictAscii = Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private static readonly Encoding s_strictLatin1 = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    /// <summary>Gets a strict Windows-1252 encoding that throws on unmapped bytes or characters without requiring global code-page registration.</summary>
    public static Encoding Windows1252 => XmlTranscodingReadStream.Windows1252;

    /// <summary>
    /// Detects the XML character encoding from a byte order mark or initial UTF-16/UTF-32 <c>'&lt;'</c> pattern.
    /// Explicitly distinguishes UTF-32 signatures rather than misclassifying them as UTF-16 with NUL bytes.
    /// </summary>
    public static XmlDetectedEncoding DetectEncoding(ReadOnlySpan<byte> xmlBytes)
    {
        if (xmlBytes.Length >= 3 && xmlBytes[0] == 0xEF && xmlBytes[1] == 0xBB && xmlBytes[2] == 0xBF)
            return XmlDetectedEncoding.Utf8WithBom;

        if (xmlBytes.Length >= 4)
        {
            if (xmlBytes[0] == 0xFF && xmlBytes[1] == 0xFE && xmlBytes[2] == 0x00 && xmlBytes[3] == 0x00)
                return XmlDetectedEncoding.Utf32LittleEndianWithBom;
            if (xmlBytes[0] == 0x00 && xmlBytes[1] == 0x00 && xmlBytes[2] == 0xFE && xmlBytes[3] == 0xFF)
                return XmlDetectedEncoding.Utf32BigEndianWithBom;
            if (xmlBytes[0] == 0x3C && xmlBytes[1] == 0x00 && xmlBytes[2] == 0x00 && xmlBytes[3] == 0x00)
                return XmlDetectedEncoding.Utf32LittleEndian;
            if (xmlBytes[0] == 0x00 && xmlBytes[1] == 0x00 && xmlBytes[2] == 0x00 && xmlBytes[3] == 0x3C)
                return XmlDetectedEncoding.Utf32BigEndian;
        }

        if (xmlBytes.Length >= 2)
        {
            if (xmlBytes[0] == 0xFF && xmlBytes[1] == 0xFE)
                return XmlDetectedEncoding.Utf16LittleEndianWithBom;
            if (xmlBytes[0] == 0xFE && xmlBytes[1] == 0xFF)
                return XmlDetectedEncoding.Utf16BigEndianWithBom;
            if (xmlBytes[0] == 0x3C && xmlBytes[1] == 0x00)
                return XmlDetectedEncoding.Utf16LittleEndian;
            if (xmlBytes[0] == 0x00 && xmlBytes[1] == 0x3C)
                return XmlDetectedEncoding.Utf16BigEndian;
        }

        return XmlDetectedEncoding.Utf8;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="encoding"/> represents any UTF-16 variant.</summary>
    public static bool IsUtf16(XmlDetectedEncoding encoding) => encoding is
        XmlDetectedEncoding.Utf16LittleEndian or
        XmlDetectedEncoding.Utf16LittleEndianWithBom or
        XmlDetectedEncoding.Utf16BigEndian or
        XmlDetectedEncoding.Utf16BigEndianWithBom;

    /// <summary>Returns <see langword="true"/> if <paramref name="encoding"/> represents any UTF-32 variant.</summary>
    public static bool IsUtf32(XmlDetectedEncoding encoding) => encoding is
        XmlDetectedEncoding.Utf32LittleEndian or
        XmlDetectedEncoding.Utf32LittleEndianWithBom or
        XmlDetectedEncoding.Utf32BigEndian or
        XmlDetectedEncoding.Utf32BigEndianWithBom;

    /// <summary>Returns a strict (<c>throwOnInvalidBytes: true</c>) <see cref="Encoding"/> matching <paramref name="encoding"/>.</summary>
    /// <exception cref="NotSupportedException">Thrown for unsupported UTF-32 encodings.</exception>
    public static Encoding GetStrictEncoding(XmlDetectedEncoding encoding) => encoding switch
    {
        XmlDetectedEncoding.Utf8 => s_strictUtf8NoBom,
        XmlDetectedEncoding.Utf8WithBom => s_strictUtf8WithBom,
        XmlDetectedEncoding.Utf16LittleEndian => s_strictUtf16LeNoBom,
        XmlDetectedEncoding.Utf16LittleEndianWithBom => s_strictUtf16LeWithBom,
        XmlDetectedEncoding.Utf16BigEndian => s_strictUtf16BeNoBom,
        XmlDetectedEncoding.Utf16BigEndianWithBom => s_strictUtf16BeWithBom,
        XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom or
        XmlDetectedEncoding.Utf32LittleEndian or XmlDetectedEncoding.Utf32BigEndian =>
            throw new NotSupportedException($"Detected XML encoding '{encoding}' is not supported."),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    /// <summary>
    /// Resolves an XML encoding name (built-in, caller-supplied <paramref name="encodingProvider"/>, or globally registered .NET providers)
    /// into a strict (<see cref="DecoderFallback.ExceptionFallback"/> / <see cref="EncoderFallback.ExceptionFallback"/>) <see cref="Encoding"/>,
    /// or returns <see langword="null"/> if the name is invalid or unavailable.
    /// </summary>
    public static Encoding? ResolveXmlEncoding(string encodingName, EncodingProvider? encodingProvider = null)
    {
        if (string.IsNullOrEmpty(encodingName))
            return null;

        return ResolveXmlEncodingCore(encodingName.AsSpan(), encodingName, encodingProvider);
    }

    internal static Encoding? ResolveXmlEncoding(ReadOnlySpan<char> encodingName, EncodingProvider? encodingProvider = null)
    {
        if (encodingName.IsEmpty)
            return null;

        return ResolveXmlEncodingCore(encodingName, encodingNameString: null, encodingProvider);
    }

    private static Encoding? ResolveXmlEncodingCore(ReadOnlySpan<char> encodingName, string? encodingNameString, EncodingProvider? encodingProvider)
    {
        if (encodingName.Length > MaxEncodingNameLength || !IsValidXmlEncName(encodingName))
            return null;

        Span<char> lowerBuf = stackalloc char[MaxEncodingNameLength];
        if (Ascii.ToLower(encodingName, lowerBuf, out int written) != OperationStatus.Done)
            return null;

        // Fast built-in strict codecs.
        switch (lowerBuf[..written])
        {
            case "utf-8":
            case "unicode-1-1-utf-8":
            case "unicode-2-0-utf-8":
            case "x-unicode-1-1-utf-8":
            case "x-unicode-2-0-utf-8":
                return s_strictUtf8NoBom;
            case "utf-16":
            case "utf-16le":
            case "unicode":
            case "ucs-2":
            case "iso-10646-ucs-2":
                return s_strictUtf16LeNoBom;
            case "utf-16be":
            case "unicodefffe":
                return s_strictUtf16BeNoBom;
            case "utf-32":
            case "utf-32le":
            case "ucs-4":
            case "iso-10646-ucs-4":
                return StrictUtf32LeNoBom;
            case "utf-32be":
                return StrictUtf32BeNoBom;
            case "us-ascii":
            case "ascii":
            case "ansi_x3.4-1968":
            case "ansi_x3.4-1986":
            case "cp367":
            case "csascii":
            case "ibm367":
            case "iso-ir-6":
            case "iso646-us":
            case "us":
                return StrictAscii;
            case "iso-8859-1":
            case "iso_8859-1":
            case "iso8859-1":
            case "iso-ir-100":
            case "latin1":
            case "l1":
            case "ibm819":
            case "cp819":
            case "csisolatin1":
                return s_strictLatin1;
            case "windows-1252":
            case "cp1252":
                return Windows1252;
        }

        string resolvedName = encodingNameString ?? encodingName.ToString();

        // Caller-supplied EncodingProvider takes precedence over global providers.
        if (encodingProvider is not null)
        {
            Encoding? fromProvider = TryResolveFromProvider(encodingProvider, resolvedName);
            if (fromProvider is not null)
                return EnsureStrictEncoding(fromProvider);
        }

        // Fall back to globally registered .NET EncodingProviders (e.g. CodePagesEncodingProvider).
        try
        {
            Encoding resolved = Encoding.GetEncoding(resolvedName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return EnsureStrictEncoding(resolved);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    internal static Encoding EnsureStrictEncoding(Encoding encoding)
    {
        if (encoding.DecoderFallback is DecoderExceptionFallback && encoding.EncoderFallback is EncoderExceptionFallback)
            return encoding;
        var clone = (Encoding)encoding.Clone();
        clone.EncoderFallback = EncoderFallback.ExceptionFallback;
        clone.DecoderFallback = DecoderFallback.ExceptionFallback;
        return clone;
    }

    private static Encoding? TryResolveFromProvider(EncodingProvider provider, string encodingName)
    {
        try
        {
            Encoding? strict = provider.GetEncoding(encodingName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (strict is not null)
                return strict;
            return provider.GetEncoding(encodingName);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    // XML 1.0 [81] EncName ::= [A-Za-z] ([A-Za-z0-9._] | '-')*
    private static bool IsValidXmlEncName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty) return false;
        char first = name[0];
        if (!((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z')))
            return false;
        for (int i = 1; i < name.Length; i++)
        {
            char c = name[i];
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '.' or '_' or '-'))
                return false;
        }
        return true;
    }

    internal static bool IsAsciiCompatibleForXmlDecl(Encoding encoding)
    {
        try
        {
            byte[] encoded = encoding.GetBytes("<?xml");
            if (encoded.Length != 5 || !encoded.AsSpan().SequenceEqual("<?xml"u8))
                return false;
            string decoded = encoding.GetString(encoded);
            return string.Equals(decoded, "<?xml", StringComparison.Ordinal);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    internal static bool IsEbcdicCompatibleForXmlDecl(Encoding encoding)
    {
        try
        {
            ReadOnlySpan<byte> ebcdicDecl = [0x4C, 0x6F, 0xA7, 0x94, 0x93]; // "<?xml" in EBCDIC
            string decoded = encoding.GetString(ebcdicDecl);
            return string.Equals(decoded, "<?xml", StringComparison.Ordinal);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a bounded streaming read adapter that decodes <paramref name="source"/> using <paramref name="encoding"/>
    /// into strict UTF-8 for <see cref="XmlSerializer"/> consumption. Disposing releases pooled scratch without closing <paramref name="source"/>.
    /// </summary>
    public static Stream CreateTranscodingReadStream(
        Stream source,
        Encoding encoding,
        bool isTransportEncoding = false,
        bool explicitEndian = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encoding);
        // Non-pooled Stream wrapper so double-dispose or retained references cannot hijack another caller's stream.
        return new XmlTranscodingReadStream(source, encoding, isTransportEncoding, explicitEndian);
    }

    /// <summary>
    /// Wraps <paramref name="source"/> to mark an explicit UTF-8 transport charset (such as HTTP <c>charset=utf-8</c>),
    /// where an XML declaration alone cannot override the transport codec while an authoritative UTF-16 BOM still applies.
    /// Disposing detaches from <paramref name="source"/> without closing it.
    /// </summary>
    public static Stream CreateUtf8TransportStream(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new XmlUtf8TransportStream(source);
    }

    /// <summary>
    /// Creates a bounded streaming write adapter that transcodes UTF-8 XML emitted by <see cref="XmlSerializer"/>
    /// into <paramref name="encoding"/> and writes it to <paramref name="destination"/>.
    /// Call <see cref="XmlTranscodingWriteStream.Finish"/> or <see cref="XmlTranscodingWriteStream.FinishAsync"/>
    /// after serialization succeeds to commit any trailing codec state.
    /// </summary>
    public static XmlTranscodingWriteStream CreateTranscodingWriteStream(
        Stream destination,
        Encoding encoding,
        bool emitPreamble = false,
        bool synchronous = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(encoding);
        return new XmlTranscodingWriteStream(destination, encoding, emitPreamble, synchronous, cancellationToken);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/>, removing XML 1.0 whitespace bytes
    /// (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>) in a single SIMD pass.
    /// </summary>
    /// <remarks>
    /// <paramref name="destination"/> must be at least as long as <paramref name="source"/>. Vectorized compaction
    /// may write temporary scratch bytes past the returned length within <c>destination[..source.Length]</c>;
    /// callers must read only <c>destination[..returnedCount]</c>. Overlapping buffers are supported only when
    /// <paramref name="destination"/> starts at or before <paramref name="source"/> (including in-place compaction).
    /// </remarks>
    /// <returns>The number of non-whitespace bytes written to <paramref name="destination"/>.</returns>
    public static int RemoveXmlWhitespace(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, source.Length, nameof(destination));
        if (source.Overlaps(destination, out int elementOffset) && elementOffset > 0)
            throw new ArgumentException("Destination cannot overlap source at a higher offset.", nameof(destination));
        return XmlBase64Whitespace.RemoveSpacing(source, destination);
    }

    /// <summary>
    /// Attempts to extract the declared <c>encoding="..."</c> attribute value from a leading XML declaration (<c>&lt;?xml ...?&gt;</c>).
    /// </summary>
    public static bool TryExtractXmlDeclarationEncoding(ReadOnlySpan<char> xml, out ReadOnlySpan<char> encodingName)
    {
        if (TryLocateXmlDeclarationEncodingValue(xml, out int start, out int length))
        {
            encodingName = xml.Slice(start, length);
            return true;
        }
        encodingName = default;
        return false;
    }

    /// <summary>
    /// Rewrites the declared <c>encoding="..."</c> attribute value in a leading XML declaration (<c>&lt;?xml ...?&gt;</c>)
    /// to <paramref name="newEncodingName"/>, returning the previous declared value in <paramref name="previousEncodingName"/>.
    /// Returns <paramref name="xml"/> unchanged if no XML declaration or <c>encoding</c> attribute is present.
    /// </summary>
    public static string RewriteXmlDeclarationEncoding(string xml, string newEncodingName, out string? previousEncodingName)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentException.ThrowIfNullOrEmpty(newEncodingName);

        if (!TryLocateXmlDeclarationEncodingValue(xml.AsSpan(), out int start, out int length))
        {
            previousEncodingName = null;
            return xml;
        }

        previousEncodingName = xml.Substring(start, length);
        if (string.Equals(previousEncodingName, newEncodingName, StringComparison.Ordinal))
            return xml;

        return string.Concat(xml.AsSpan(0, start), newEncodingName, xml.AsSpan(start + length));
    }

    /// <summary>
    /// Transcodes an in-memory XML byte buffer to strict UTF-8 (rewriting any leading XML declaration <c>encoding</c>
    /// attribute to <c>UTF-8</c>) when the input is UTF-16, UTF-32, or declares a non-UTF-8/non-ASCII encoding.
    /// Returns <see langword="null"/> when <paramref name="xmlBytes"/> is already UTF-8 and requires no transcoding.
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown when an unsupported encoding (or UTF-32 with <paramref name="allowUtf32"/> set to <see langword="false"/>) is encountered.</exception>
    /// <exception cref="DecoderFallbackException">Thrown when the input contains invalid byte sequences for its encoding.</exception>
    public static byte[]? TranscodeXmlBufferToUtf8(
        ReadOnlySpan<byte> xmlBytes,
        EncodingProvider? encodingProvider = null,
        bool allowUtf32 = true)
    {
        XmlDetectedEncoding detected = DetectEncoding(xmlBytes);
        if (detected == XmlDetectedEncoding.Utf8WithBom)
            return null;

        if (detected == XmlDetectedEncoding.Utf8)
        {
            if (xmlBytes.Length >= 20 && xmlBytes.StartsWith("<?xml"u8))
            {
                int limit = Math.Min(xmlBytes.Length, 256);
                int end = xmlBytes[..limit].IndexOf("?>"u8);
                if (end > 5)
                {
                    Span<char> declBuf = stackalloc char[258];
                    int declLen = end + 2;
                    for (int i = 0; i < declLen; i++)
                    {
                        byte b = xmlBytes[i];
                        declBuf[i] = b < 0x80 ? (char)b : '\uFFFD';
                    }

                    if (TryExtractXmlDeclarationEncoding(declBuf[..declLen], out ReadOnlySpan<char> declared) &&
                        !declared.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
                        !declared.Equals("utf8", StringComparison.OrdinalIgnoreCase) &&
                        !declared.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) &&
                        !declared.Equals("ascii", StringComparison.OrdinalIgnoreCase))
                    {
                        string declaredName = declared.ToString();
                        Encoding? enc = ResolveXmlEncoding(declaredName, encodingProvider);
                        if (enc is null)
                            throw new NotSupportedException($"Unsupported XML encoding '{declaredName}'.");
                        string decoded = enc.GetString(xmlBytes);
                        return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(decoded, "UTF-8", out _));
                    }
                }
            }
            return null;
        }

        if (IsUtf16(detected))
        {
            int bom = detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom ? 2 : 0;
            Encoding enc = GetStrictEncoding(detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom
                ? XmlDetectedEncoding.Utf16BigEndian
                : XmlDetectedEncoding.Utf16LittleEndian);
            string decoded = enc.GetString(xmlBytes[bom..]);
            return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(decoded, "UTF-8", out _));
        }

        if (IsUtf32(detected))
        {
            if (!allowUtf32)
                throw new NotSupportedException($"Detected XML encoding '{detected}' is not supported.");

            int bom = detected is XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom ? 4 : 0;
            Encoding enc = detected is XmlDetectedEncoding.Utf32BigEndian or XmlDetectedEncoding.Utf32BigEndianWithBom
                ? StrictUtf32BeNoBom
                : StrictUtf32LeNoBom;
            string decoded = enc.GetString(xmlBytes[bom..]);
            return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(decoded, "UTF-8", out _));
        }

        return null;
    }

    /// <summary>
    /// Encodes a strict UTF-8 XML payload back into <paramref name="detected"/> (emitting its BOM when applicable
    /// and optionally restoring a leading XML declaration <c>encoding</c> attribute to <paramref name="declaredEncodingName"/>).
    /// </summary>
    /// <exception cref="NotSupportedException">Thrown for unsupported UTF-32 targets.</exception>
    public static byte[] EncodeUtf8ToDetectedEncoding(
        ReadOnlySpan<byte> utf8Bytes,
        XmlDetectedEncoding detected,
        string? declaredEncodingName = null)
    {
        bool hasUtf8Bom = utf8Bytes.Length >= 3 && utf8Bytes[0] == 0xEF && utf8Bytes[1] == 0xBB && utf8Bytes[2] == 0xBF;
        bool hasRewrite = !string.IsNullOrEmpty(declaredEncodingName);

        if (detected == XmlDetectedEncoding.Utf8 && !hasRewrite)
            return utf8Bytes.ToArray();

        if (detected == XmlDetectedEncoding.Utf8WithBom && !hasRewrite)
        {
            if (hasUtf8Bom)
                return utf8Bytes.ToArray();

            byte[] withBom = new byte[3 + utf8Bytes.Length];
            withBom[0] = 0xEF;
            withBom[1] = 0xBB;
            withBom[2] = 0xBF;
            utf8Bytes.CopyTo(withBom.AsSpan(3));
            return withBom;
        }

        Encoding outEncoding = GetStrictEncoding(detected);
        ReadOnlySpan<byte> payloadUtf8 = hasUtf8Bom ? utf8Bytes[3..] : utf8Bytes;
        string text = s_strictUtf8NoBom.GetString(payloadUtf8);
        if (hasRewrite)
            text = RewriteXmlDeclarationEncoding(text, declaredEncodingName!, out _);

        ReadOnlySpan<byte> preamble = outEncoding.Preamble;
        int payloadBytes = outEncoding.GetByteCount(text);
        byte[] result = new byte[preamble.Length + payloadBytes];
        preamble.CopyTo(result);
        outEncoding.GetBytes(text, result.AsSpan(preamble.Length));
        return result;
    }

    /// <summary>
    /// Resolves an external transport charset parameter (such as an HTTP <c>Content-Type</c> <c>charset</c>)
    /// into a cached strict <see cref="Encoding"/> and <see cref="XmlTransportCharsetKind"/>.
    /// Returns <see langword="true"/> with <paramref name="encoding"/> set to <see langword="null"/> and
    /// <paramref name="kind"/> set to <see cref="XmlTransportCharsetKind.Utf8"/> when <paramref name="charset"/> is absent or blank.
    /// </summary>
    public static bool TryResolveTransportCharset(
        string? charset,
        out Encoding? encoding,
        out XmlTransportCharsetKind kind)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return true;
        }

        ReadOnlySpan<char> trimmed = charset.AsSpan().Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
            trimmed = trimmed[1..^1].Trim();

        if (trimmed.IsEmpty)
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return true;
        }

        if (trimmed.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("utf8", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictUtf8NoBom;
            kind = XmlTransportCharsetKind.Utf8;
            return true;
        }

        if (trimmed.Equals("utf-16", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictUtf16LeWithBom;
            kind = XmlTransportCharsetKind.Utf16Ambiguous;
            return true;
        }

        if (trimmed.Equals("utf-16le", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictUtf16LeWithBom;
            kind = XmlTransportCharsetKind.Utf16LittleEndian;
            return true;
        }

        if (trimmed.Equals("utf-16be", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictUtf16BeWithBom;
            kind = XmlTransportCharsetKind.Utf16BigEndian;
            return true;
        }

        if (trimmed.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ascii", StringComparison.OrdinalIgnoreCase))
        {
            encoding = StrictAscii;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        if (trimmed.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("latin1", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictLatin1;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        if (trimmed.Equals("windows-1252", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("cp1252", StringComparison.OrdinalIgnoreCase))
        {
            encoding = Windows1252;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        try
        {
            Encoding resolved = Encoding.GetEncoding(trimmed.ToString());
            Encoding strict = EnsureStrictEncoding(resolved);
            encoding = strict;
            kind = strict.CodePage == Encoding.UTF8.CodePage
                ? XmlTransportCharsetKind.Utf8
                : XmlTransportCharsetKind.Other;
            return true;
        }
        catch (ArgumentException)
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return false;
        }
        catch (NotSupportedException)
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return false;
        }
    }

    private static bool TryLocateXmlDeclarationEncodingValue(
        ReadOnlySpan<char> xml,
        out int valueStart,
        out int valueLength)
    {
        valueStart = 0;
        valueLength = 0;
        if (xml.Length <= 5 || !xml.StartsWith("<?xml", StringComparison.Ordinal) || !XmlWhitespace.IsXmlWhitespace(xml[5]))
            return false;

        int declEnd = xml.IndexOf("?>", StringComparison.Ordinal);
        if (declEnd < 0)
            return false;

        ReadOnlySpan<char> decl = xml[..declEnd];
        int searchPos = 5;
        while (searchPos < decl.Length)
        {
            int rel = decl[searchPos..].IndexOf("encoding", StringComparison.Ordinal);
            if (rel < 0)
                return false;

            int encIdx = searchPos + rel;
            if (!XmlWhitespace.IsXmlWhitespace(decl[encIdx - 1]))
            {
                searchPos = encIdx + 8;
                continue;
            }

            int i = encIdx + 8;
            while (i < decl.Length && XmlWhitespace.IsXmlWhitespace(decl[i]))
                i++;
            if (i >= decl.Length || decl[i] != '=')
            {
                searchPos = encIdx + 8;
                continue;
            }
            i++;
            while (i < decl.Length && XmlWhitespace.IsXmlWhitespace(decl[i]))
                i++;
            if (i >= decl.Length || decl[i] is not ('"' or '\''))
                return false;

            char quote = decl[i];
            int start = i + 1;
            int relEnd = decl[start..].IndexOf(quote);
            if (relEnd <= 0)
                return false;

            valueStart = start;
            valueLength = relEnd;
            return true;
        }

        return false;
    }
}
