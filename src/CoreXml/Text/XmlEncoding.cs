using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;
using CoreXml.Internal.Reader;

namespace CoreXml;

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
    private static readonly UTF32Encoding s_strictUtf32LeWithBom = new(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true);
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

    /// <summary>
    /// Returns the byte length of the byte order mark (preamble) associated with <paramref name="encoding"/>.
    /// </summary>
    /// <param name="encoding">The detected XML character encoding.</param>
    /// <returns>
    /// <c>3</c> for <see cref="XmlDetectedEncoding.Utf8WithBom"/>, <c>2</c> for UTF-16 BOM variants,
    /// <c>4</c> for UTF-32 BOM variants, or <c>0</c> for BOM-less variants.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="encoding"/> is not a defined <see cref="XmlDetectedEncoding"/> value.</exception>
    public static int GetPreambleLength(XmlDetectedEncoding encoding) => encoding switch
    {
        XmlDetectedEncoding.Utf8 => 0,
        XmlDetectedEncoding.Utf8WithBom => 3,
        XmlDetectedEncoding.Utf16LittleEndian => 0,
        XmlDetectedEncoding.Utf16LittleEndianWithBom => 2,
        XmlDetectedEncoding.Utf16BigEndian => 0,
        XmlDetectedEncoding.Utf16BigEndianWithBom => 2,
        XmlDetectedEncoding.Utf32LittleEndianWithBom => 4,
        XmlDetectedEncoding.Utf32BigEndianWithBom => 4,
        XmlDetectedEncoding.Utf32LittleEndian => 0,
        XmlDetectedEncoding.Utf32BigEndian => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="xmlBytes"/> starts with the W3C XML 1.0 Appendix F.1
    /// EBCDIC <c>&lt;?xm</c> byte signature (<c>4C 6F A7 94</c>).
    /// </summary>
    public static bool IsEbcdicXmlDeclaration(ReadOnlySpan<byte> xmlBytes) =>
        xmlBytes.Length >= 4 &&
        xmlBytes[0] == 0x4C &&
        xmlBytes[1] == 0x6F &&
        xmlBytes[2] == 0xA7 &&
        xmlBytes[3] == 0x94;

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

        StackBuffer64<char> lowerStorage = default;
        Span<char> lowerBuf = lowerStorage.AsSpan();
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
    private static bool IsValidXmlEncName(ReadOnlySpan<char> name) =>
        Utf8XmlPrimitives.IsValidXmlEncodingName(name);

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
    /// Computes the exact UTF-16 <see cref="char"/> length of an already-validated UTF-8 span
    /// (<c>validUtf8.Length - count((b &amp; 0xC0) == 0x80) + count((b &amp; 0xF0) == 0xF0)</c>)
    /// using <see cref="Vector512{T}"/> / <see cref="Vector256{T}"/> / <see cref="Vector128{T}"/> / <see cref="Vector64{T}"/>
    /// SIMD width step-down and an ASCII fast-skip without re-validating UTF-8.
    /// </summary>
    public static int CountUtf16Chars(ReadOnlySpan<byte> validUtf8)
    {
        if (validUtf8.IsEmpty)
            return 0;

        int total = validUtf8.Length;
        if (total < Vector128<byte>.Count && Ascii.IsValid(validUtf8))
            return total;

        int delta = 0;

        if (Vector512.IsHardwareAccelerated && validUtf8.Length >= Vector512<byte>.Count)
        {
            Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
            Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);
            while (validUtf8.Length >= Vector512<byte>.Count)
            {
                Vector512<byte> block = Vector512.Create(validUtf8);
                if (block.ExtractMostSignificantBits() != 0)
                {
                    ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                    ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                    delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                }
                validUtf8 = validUtf8[Vector512<byte>.Count..];
            }
        }

        if (Vector256.IsHardwareAccelerated && validUtf8.Length >= Vector256<byte>.Count)
        {
            Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
            Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);
            while (validUtf8.Length >= Vector256<byte>.Count)
            {
                Vector256<byte> block = Vector256.Create(validUtf8);
                if (block.ExtractMostSignificantBits() != 0)
                {
                    uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                    uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                    delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                }
                validUtf8 = validUtf8[Vector256<byte>.Count..];
            }
        }

        if (Vector128.IsHardwareAccelerated && validUtf8.Length >= Vector128<byte>.Count)
        {
            Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
            Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);
            while (validUtf8.Length >= Vector128<byte>.Count)
            {
                Vector128<byte> block = Vector128.Create(validUtf8);
                if (block.ExtractMostSignificantBits() != 0)
                {
                    uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                    uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                    delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                }
                validUtf8 = validUtf8[Vector128<byte>.Count..];
            }
        }

        if (Vector64.IsHardwareAccelerated && validUtf8.Length >= Vector64<byte>.Count)
        {
            Vector64<sbyte> neg64 = Vector64.Create((sbyte)-64);
            Vector64<byte> maskF0 = Vector64.Create((byte)0xF0);
            while (validUtf8.Length >= Vector64<byte>.Count)
            {
                Vector64<byte> block = Vector64.Create(validUtf8);
                if (block.ExtractMostSignificantBits() != 0)
                {
                    uint cont = Vector64.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                    uint four = Vector64.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                    delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                }
                validUtf8 = validUtf8[Vector64<byte>.Count..];
            }
        }

        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
            {
                if ((b & 0xC0) == 0x80)
                    delta--;
                else if (b >= 0xF0)
                    delta++;
            }
        }

        return total + delta;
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
    /// Attempts to extract the declared <c>encoding="..."</c> attribute value from a leading UTF-8 XML declaration (<c>&lt;?xml ...?&gt;</c>)
    /// without transcoding to UTF-16.
    /// </summary>
    public static bool TryExtractXmlDeclarationEncoding(ReadOnlySpan<byte> xmlUtf8, out ReadOnlySpan<byte> encodingName)
    {
        if (TryLocateXmlDeclarationEncodingValue(xmlUtf8, out int start, out int length))
        {
            encodingName = xmlUtf8.Slice(start, length);
            return true;
        }
        encodingName = default;
        return false;
    }

    /// <summary>
    /// Attempts to extract the declared <c>version="..."</c> pseudo-attribute value from a leading UTF-8 XML declaration (<c>&lt;?xml ...?&gt;</c>).
    /// </summary>
    public static bool TryExtractXmlDeclarationVersion(ReadOnlySpan<byte> xmlUtf8, out ReadOnlySpan<byte> version)
    {
        if (TryLocateXmlDeclarationVersionValue(xmlUtf8, out int start, out int length))
        {
            version = xmlUtf8.Slice(start, length);
            return true;
        }
        version = default;
        return false;
    }

    /// <summary>
    /// Attempts to extract the declared <c>version="..."</c> pseudo-attribute value from a leading XML declaration (<c>&lt;?xml ...?&gt;</c>).
    /// </summary>
    public static bool TryExtractXmlDeclarationVersion(ReadOnlySpan<char> xml, out ReadOnlySpan<char> version)
    {
        if (TryLocateXmlDeclarationVersionValue(xml, out int start, out int length))
        {
            version = xml.Slice(start, length);
            return true;
        }
        version = default;
        return false;
    }

    /// <summary>
    /// Attempts to parse the XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>)
    /// from the <see cref="XmlTokenType.XmlDeclaration"/> payload exposed by <see cref="Utf8XmlReader.ValueSpan"/>.
    /// </summary>
    /// <remarks>
    /// Returns <see langword="false"/> for unrecognized version strings (such as XML 1.0 Fifth Edition <c>1.2</c>)
    /// or malformed declaration data.
    /// </remarks>
    public static bool TryParseXmlDeclarationVersion(ReadOnlySpan<byte> declarationData, out XmlVersion version)
    {
        version = default;
        int i = 0;
        while (i < declarationData.Length && IsAsciiXmlWhitespace(declarationData[i]))
            i++;
        if (!declarationData[i..].StartsWith("version"u8))
            return false;
        i += 7;
        while (i < declarationData.Length && IsAsciiXmlWhitespace(declarationData[i]))
            i++;
        if (i >= declarationData.Length || declarationData[i] != (byte)'=')
            return false;
        i++;
        while (i < declarationData.Length && IsAsciiXmlWhitespace(declarationData[i]))
            i++;
        if (i + 4 >= declarationData.Length)
            return false;
        byte quote = declarationData[i];
        if (quote is not ((byte)'"' or (byte)'\''))
            return false;
        if (declarationData[i + 1] != (byte)'1' || declarationData[i + 2] != (byte)'.' || declarationData[i + 4] != quote)
            return false;

        byte minor = declarationData[i + 3];
        if (minor == (byte)'0')
        {
            version = XmlVersion.Xml10;
            return true;
        }
        if (minor == (byte)'1')
        {
            version = XmlVersion.Xml11;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Attempts to parse the XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>)
    /// from a segmented <see cref="XmlTokenType.XmlDeclaration"/> payload exposed by <see cref="Utf8XmlReader.ValueSequence"/>
    /// without allocating.
    /// </summary>
    /// <remarks>
    /// Returns <see langword="false"/> for unrecognized version strings (such as XML 1.0 Fifth Edition <c>1.2</c>)
    /// or malformed declaration data.
    /// </remarks>
    public static bool TryParseXmlDeclarationVersion(ReadOnlySequence<byte> declarationData, out XmlVersion version)
    {
        if (declarationData.IsSingleSegment)
            return TryParseXmlDeclarationVersion(declarationData.FirstSpan, out version);

        version = default;
        var seqReader = new SequenceReader<byte>(declarationData);
        while (seqReader.TryPeek(out byte ws) && IsAsciiXmlWhitespace(ws))
            seqReader.Advance(1);
        if (!seqReader.IsNext("version"u8, advancePast: true))
            return false;
        while (seqReader.TryPeek(out byte ws) && IsAsciiXmlWhitespace(ws))
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte eq) || eq != (byte)'=')
            return false;
        while (seqReader.TryPeek(out byte ws) && IsAsciiXmlWhitespace(ws))
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte quote) || quote is not ((byte)'"' or (byte)'\''))
            return false;
        if (!seqReader.TryRead(out byte major) || major != (byte)'1' ||
            !seqReader.TryRead(out byte dot) || dot != (byte)'.' ||
            !seqReader.TryRead(out byte minor) ||
            !seqReader.TryRead(out byte endQuote) || endQuote != quote)
        {
            return false;
        }

        if (minor == (byte)'0')
        {
            version = XmlVersion.Xml10;
            return true;
        }
        if (minor == (byte)'1')
        {
            version = XmlVersion.Xml11;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Validates a transcoded UTF-16 XML document's byte-order mark and XML declaration encoding consistency
    /// after calling <see cref="TranscodeUtf16ToUtf8"/> with <c>rewriteOnlyUtf16Declaration: true</c>.
    /// </summary>
    /// <param name="detected">The detected UTF-16 encoding variant (LE/BE, with or without BOM).</param>
    /// <param name="originalDeclaredEncoding">
    /// The original UTF-16 encoding declaration reported by <see cref="TranscodeUtf16ToUtf8"/>, or empty if none was rewritten.
    /// </param>
    /// <param name="transcodedUtf8">The transcoded UTF-8 XML bytes produced by <see cref="TranscodeUtf16ToUtf8"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="detected"/> is not a UTF-16 encoding.</exception>
    /// <exception cref="FormatException">
    /// Thrown when a BOM-less UTF-16 stream lacks a required explicit encoding declaration, declares generic <c>utf-16</c>
    /// without a BOM, or contains an unterminated or oversized XML declaration.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// Thrown when the XML declaration specifies an encoding incompatible with <paramref name="detected"/>.
    /// </exception>
    public static void ValidateUtf16Declaration(
        XmlDetectedEncoding detected,
        ReadOnlySpan<char> originalDeclaredEncoding,
        ReadOnlySpan<byte> transcodedUtf8)
    {
        if (!IsUtf16(detected))
            throw new ArgumentException("A UTF-16 encoding is required.", nameof(detected));

        bool isBomless = detected is XmlDetectedEncoding.Utf16LittleEndian or XmlDetectedEncoding.Utf16BigEndian;
        bool isLe = detected is XmlDetectedEncoding.Utf16LittleEndian or XmlDetectedEncoding.Utf16LittleEndianWithBom;

        if (!originalDeclaredEncoding.IsEmpty)
        {
            if (originalDeclaredEncoding.Equals("utf-16", StringComparison.OrdinalIgnoreCase))
            {
                if (isBomless)
                    throw new FormatException("Generic UTF-16 requires a matching byte-order mark.");
                return;
            }
            if (isLe && originalDeclaredEncoding.Equals("utf-16le", StringComparison.OrdinalIgnoreCase))
                return;
            if (!isLe && originalDeclaredEncoding.Equals("utf-16be", StringComparison.OrdinalIgnoreCase))
                return;

            throw new NotSupportedException($"XML encoding declaration is incompatible with detected {detected} byte stream.");
        }

        if (transcodedUtf8.Length > 5 &&
            transcodedUtf8.StartsWith("<?xml"u8) &&
            IsAsciiXmlWhitespace(transcodedUtf8[5]))
        {
            int limit = Math.Min(transcodedUtf8.Length, 4096);
            int end = transcodedUtf8[..limit].IndexOf("?>"u8);
            if (end < 0)
                throw new FormatException("XML declaration is unterminated or exceeds the maximum supported length.");
            if (end > 5)
                ThrowIfMismatchedUtf16Declaration(transcodedUtf8, end + 2, detected);
        }

        if (isBomless)
            throw new FormatException("This byte signature requires an explicit encoding declaration.");
    }

    /// <summary>
    /// Strips at most one leading UTF-8 byte order mark (<c>EF BB BF</c>) and, if immediately followed by a complete
    /// XML declaration (<c>&lt;?xml ...?&gt;</c>), strips through the closing <c>?&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Never strips a second leading BOM (preserving double-BOM rejection downstream), never strips whitespace
    /// before or after the XML declaration, and leaves an unterminated <c>&lt;?xml</c> declaration intact so
    /// downstream parsers fail closed.
    /// </remarks>
    public static ReadOnlySpan<byte> TrimLeadingBomAndXmlDeclaration(ReadOnlySpan<byte> xmlUtf8)
    {
        ReadOnlySpan<byte> span = xmlUtf8;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            span = span[3..];

        if (span.Length > 5 &&
            span.StartsWith("<?xml"u8) &&
            IsAsciiXmlWhitespace(span[5]))
        {
            int end = span.IndexOf("?>"u8);
            if (end >= 0)
                span = span[(end + 2)..];
        }

        return span;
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
                    return TranscodeUtf8DeclaredEncodingIfNeeded(xmlBytes, end + 2, encodingProvider, allowUtf32);
            }
            return null;
        }

        if (IsUtf16(detected))
        {
            using var writer = new XmlPooledBufferWriter(Math.Min(Math.Max(xmlBytes.Length, 256), 64 * 1024));
            TranscodeUtf16ToUtf8(
                xmlBytes,
                detected,
                writer,
                maxDecodedChars: int.MaxValue,
                maxUtf8Bytes: int.MaxValue,
                out string? originalDeclaredEncoding,
                replacementDeclaredEncoding: "UTF-8",
                rewriteOnlyUtf16Declaration: true);

            ValidateUtf16Declaration(detected, originalDeclaredEncoding.AsSpan(), writer.WrittenSpan);

            return writer.ToArray();
        }

        if (IsUtf32(detected))
        {
            if (!allowUtf32)
                throw new NotSupportedException($"Detected XML encoding '{detected}' is not supported.");

            int bom = GetPreambleLength(detected);
            bool isBe = detected is XmlDetectedEncoding.Utf32BigEndian or XmlDetectedEncoding.Utf32BigEndianWithBom;
            Encoding enc = isBe ? StrictUtf32BeNoBom : StrictUtf32LeNoBom;
            string decoded = enc.GetString(xmlBytes[bom..]);
            if (bom > 0 && decoded.Length > 0 && decoded[0] == '\uFEFF')
                throw new FormatException("Duplicate UTF-32 byte order mark.");
            if (!TryExtractXmlDeclarationEncoding(decoded.AsSpan(), out ReadOnlySpan<char> declared32))
                throw new FormatException("This byte signature requires an explicit encoding declaration.");

            bool valid32 =
                declared32.Equals("utf-32", StringComparison.OrdinalIgnoreCase) ||
                declared32.Equals("utf32", StringComparison.OrdinalIgnoreCase) ||
                declared32.Equals("ucs-4", StringComparison.OrdinalIgnoreCase) ||
                declared32.Equals("ucs4", StringComparison.OrdinalIgnoreCase) ||
                declared32.Equals("iso-10646-ucs-4", StringComparison.OrdinalIgnoreCase) ||
                (isBe && declared32.Equals("utf-32be", StringComparison.OrdinalIgnoreCase)) ||
                (!isBe && declared32.Equals("utf-32le", StringComparison.OrdinalIgnoreCase));
            if (!valid32)
                throw new NotSupportedException($"XML encoding declaration '{declared32}' is incompatible with detected {detected} byte stream.");

            return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(decoded, "UTF-8", out _));
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[]? TranscodeUtf8DeclaredEncodingIfNeeded(
        ReadOnlySpan<byte> xmlBytes,
        int declLen,
        EncodingProvider? encodingProvider,
        bool allowUtf32)
    {
        ReadOnlySpan<byte> declBytes = xmlBytes[..declLen];
        if (TryExtractXmlDeclarationEncoding(declBytes, out ReadOnlySpan<byte> declared) &&
            !Ascii.EqualsIgnoreCase(declared, "utf-8"u8) &&
            !Ascii.EqualsIgnoreCase(declared, "utf8"u8))
        {
            if (Ascii.EqualsIgnoreCase(declared, "us-ascii"u8) ||
                Ascii.EqualsIgnoreCase(declared, "ascii"u8))
            {
                if (!Ascii.IsValid(xmlBytes))
                    throw new DecoderFallbackException("Invalid non-ASCII byte sequence in XML document declared as US-ASCII.");
                string asciiDecoded = Encoding.ASCII.GetString(xmlBytes);
                return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(asciiDecoded, "UTF-8", out _));
            }

            string declaredName = Encoding.UTF8.GetString(declared);
            Encoding? enc = ResolveXmlEncoding(declaredName, encodingProvider) ?? throw new NotSupportedException($"Unsupported XML encoding '{declaredName}'.");
            if (!allowUtf32 && (enc is UTF32Encoding || enc.CodePage is 12000 or 12001))
                throw new NotSupportedException($"Detected XML encoding '{declaredName}' is not supported.");
            if (!IsAsciiCompatibleForXmlDecl(enc))
                throw new NotSupportedException($"XML encoding declaration '{declaredName}' is incompatible with detected UTF-8/ASCII byte stream.");
            string decoded = enc.GetString(xmlBytes);
            return s_strictUtf8NoBom.GetBytes(RewriteXmlDeclarationEncoding(decoded, "UTF-8", out _));
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowIfMismatchedUtf16Declaration(
        ReadOnlySpan<byte> written,
        int declLen,
        XmlDetectedEncoding detected)
    {
        if (TryExtractXmlDeclarationEncoding(written[..declLen], out _))
            throw new NotSupportedException($"XML encoding declaration is incompatible with detected {detected} byte stream.");
    }

    /// <summary>
    /// Transcodes UTF-16 XML bytes into strict UTF-8 directly into <paramref name="destination"/> without
    /// allocating a full-document <see cref="string"/>, optionally rewriting a leading XML declaration
    /// <c>encoding</c> attribute while reporting the original declared encoding name.
    /// </summary>
    /// <param name="utf16Bytes">UTF-16 XML bytes (with or without a BOM matching <paramref name="detected"/>).</param>
    /// <param name="detected">Detected UTF-16 encoding variant (LE/BE, with or without BOM).</param>
    /// <param name="destination">Destination buffer writer receiving strict UTF-8 bytes.</param>
    /// <param name="maxDecodedChars">Maximum permitted UTF-16 code units after stripping any BOM.</param>
    /// <param name="maxUtf8Bytes">Maximum permitted emitted UTF-8 bytes.</param>
    /// <param name="originalDeclaredEncoding">Receives the original declared <c>encoding</c> attribute value when a declaration was rewritten; otherwise <see langword="null"/>.</param>
    /// <param name="replacementDeclaredEncoding">Replacement encoding name written into the XML declaration (defaults to <c>"utf-8"</c>).</param>
    /// <param name="rewriteOnlyUtf16Declaration">
    /// When <see langword="true"/> (default), rewrites the XML declaration only when it declares <c>utf-16</c>,
    /// <c>utf-16le</c>, or <c>utf-16be</c> (preserving mismatched declarations so downstream validators can reject them).
    /// When <see langword="false"/>, rewrites any declared <c>encoding</c> attribute.
    /// </param>
    /// <returns>The total number of UTF-8 bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="detected"/> is not a UTF-16 encoding.</exception>
    /// <exception cref="DecoderFallbackException">Thrown when <paramref name="utf16Bytes"/> has an odd byte length or invalid surrogate sequences.</exception>
    /// <exception cref="XmlProcessingException">Thrown with <see cref="XmlProcessingFailureKind.MaxSizeExceeded"/> when <paramref name="maxDecodedChars"/> or <paramref name="maxUtf8Bytes"/> is exceeded.</exception>
    public static int TranscodeUtf16ToUtf8(
        ReadOnlySpan<byte> utf16Bytes,
        XmlDetectedEncoding detected,
        IBufferWriter<byte> destination,
        int maxDecodedChars,
        int maxUtf8Bytes,
        out string? originalDeclaredEncoding,
        string replacementDeclaredEncoding = "utf-8",
        bool rewriteOnlyUtf16Declaration = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDecodedChars);
        ArgumentOutOfRangeException.ThrowIfNegative(maxUtf8Bytes);
        ArgumentException.ThrowIfNullOrEmpty(replacementDeclaredEncoding);
        if (!IsUtf16(detected))
            throw new ArgumentException("A UTF-16 encoding is required.", nameof(detected));

        originalDeclaredEncoding = null;

        int bomOffset = GetPreambleLength(detected);
        if (utf16Bytes.Length < bomOffset)
            throw new DecoderFallbackException("Incomplete UTF-16 byte order mark.");

        ReadOnlySpan<byte> payload = utf16Bytes[bomOffset..];
        if ((payload.Length & 1) != 0)
            throw new DecoderFallbackException("Odd byte count in UTF-16 input.");

        int totalChars = payload.Length >> 1;
        if (totalChars > maxDecodedChars)
            throw new XmlProcessingException("Decoded UTF-16 character limit exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

        if (totalChars == 0)
            return 0;

        bool bigEndian = detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom;
        bool swapBytes = bigEndian == BitConverter.IsLittleEndian;

        const int StackCharChunk = 512;
        const int MaxDeclInspectChars = 4096;
        StackBuffer512<char> stackCharsStorage = default;
        Span<char> stackChars = stackCharsStorage.AsSpan();
        char[]? rentedDeclChars = null;
        int totalWritten = 0;
        int byteOffset = 0;

        try
        {
            int firstChars = Math.Min(totalChars, StackCharChunk);
            CopyUtf16BytesToChars(payload[..(firstChars * 2)], stackChars[..firstChars], swapBytes);
            if (bomOffset > 0 && firstChars > 0 && stackChars[0] == '\uFEFF')
                throw new FormatException("Duplicate UTF-16 byte order mark.");
            bool reuseFirstChunk = true;

            if (firstChars >= 6 &&
                stackChars[..firstChars].StartsWith("<?xml", StringComparison.Ordinal) &&
                XmlWhitespace.IsXmlWhitespace(stackChars[5]))
            {
                ReadOnlySpan<char> declInspect = stackChars[..firstChars];
                int declEnd = declInspect.IndexOf("?>", StringComparison.Ordinal);
                if (declEnd < 0 && totalChars > StackCharChunk)
                {
                    int inspectChars = Math.Min(totalChars, MaxDeclInspectChars);
                    rentedDeclChars = ArrayPool<char>.Shared.Rent(inspectChars);
                    CopyUtf16BytesToChars(payload[..(inspectChars * 2)], rentedDeclChars.AsSpan(0, inspectChars), swapBytes);
                    declInspect = rentedDeclChars.AsSpan(0, inspectChars);
                    declEnd = declInspect.IndexOf("?>", StringComparison.Ordinal);
                }

                if (declEnd >= 0 &&
                    TryLocateXmlDeclarationEncodingValue(declInspect[..(declEnd + 2)], out int valStart, out int valLen))
                {
                    ReadOnlySpan<char> declared = declInspect.Slice(valStart, valLen);
                    bool shouldRewrite = !rewriteOnlyUtf16Declaration ||
                        declared.Equals("utf-16", StringComparison.OrdinalIgnoreCase) ||
                        declared.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) ||
                        declared.Equals("utf-16be", StringComparison.OrdinalIgnoreCase);

                    if (shouldRewrite)
                    {
                        if (!rewriteOnlyUtf16Declaration)
                            ValidateUtf16Scalars(declared);

                        originalDeclaredEncoding = declared.ToString();
                        EncodeUtf16ChunkToUtf8(declInspect[..valStart], destination, maxUtf8Bytes, ref totalWritten, isFinal: true, out _);
                        EncodeUtf16ChunkToUtf8(replacementDeclaredEncoding.AsSpan(), destination, maxUtf8Bytes, ref totalWritten, isFinal: true, out _);
                        EncodeUtf16ChunkToUtf8(declInspect[(valStart + valLen)..(declEnd + 2)], destination, maxUtf8Bytes, ref totalWritten, isFinal: true, out _);
                        byteOffset = (declEnd + 2) * 2;
                        reuseFirstChunk = false;
                    }
                }
            }

            if (reuseFirstChunk)
            {
                bool isFinalFirst = (firstChars * 2) == payload.Length;
                EncodeUtf16ChunkToUtf8(stackChars[..firstChars], destination, maxUtf8Bytes, ref totalWritten, isFinalFirst, out int consumedFirst);
                byteOffset = consumedFirst * 2;
            }

            while (byteOffset < payload.Length)
            {
                int remainingChars = (payload.Length - byteOffset) >> 1;
                int chunkChars = Math.Min(remainingChars, StackCharChunk);
                int chunkBytes = chunkChars * 2;
                bool isFinal = (byteOffset + chunkBytes) == payload.Length;

                CopyUtf16BytesToChars(payload.Slice(byteOffset, chunkBytes), stackChars[..chunkChars], swapBytes);
                EncodeUtf16ChunkToUtf8(stackChars[..chunkChars], destination, maxUtf8Bytes, ref totalWritten, isFinal, out int consumed);
                byteOffset += consumed * 2;
            }

            return totalWritten;
        }
        finally
        {
            XmlPooledBufferWriter.ZeroMemory(MemoryMarshal.AsBytes(stackChars));
            if (rentedDeclChars is not null)
                ZeroingArrayPool.Return(rentedDeclChars);
        }
    }

    private static void CopyUtf16BytesToChars(ReadOnlySpan<byte> sourceBytes, Span<char> destinationChars, bool swapBytes)
    {
        sourceBytes.CopyTo(MemoryMarshal.AsBytes(destinationChars));
        if (swapBytes)
        {
            Span<ushort> codeUnits = MemoryMarshal.Cast<char, ushort>(destinationChars);
            BinaryPrimitives.ReverseEndianness(codeUnits, codeUnits);
        }
    }

    private static void ValidateUtf16Scalars(ReadOnlySpan<char> chars)
    {
        int idx = chars.IndexOfAnyInRange('\uD800', '\uDFFF');
        if (idx < 0)
            return;

        ReadOnlySpan<char> remaining = chars[idx..];
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done)
            {
                throw new DecoderFallbackException(
                    char.IsHighSurrogate(remaining[0]) ? "Invalid UTF-16 high surrogate." : "Invalid UTF-16 low surrogate.");
            }
            remaining = remaining[consumed..];
        }
    }

    private static void EncodeUtf16ChunkToUtf8(
        ReadOnlySpan<char> chars,
        IBufferWriter<byte> destination,
        int maxUtf8Bytes,
        ref int totalWritten,
        bool isFinal,
        out int charsConsumed)
    {
        charsConsumed = 0;
        ReadOnlySpan<char> remaining = chars;
        int minHint = 0;

        while (!remaining.IsEmpty)
        {
            int budget = maxUtf8Bytes - totalWritten;
            if (budget <= 0)
                throw new XmlProcessingException("UTF-8 output byte limit exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);

            int hint = Math.Min(Math.Max(Math.Max(remaining.Length, 4), minHint), Math.Min(budget, 4096));
            Span<byte> dest = destination.GetSpan(hint);
            if (dest.Length < hint)
                ThrowHelper.ThrowInvalidOperationException("The destination buffer writer returned an undersized buffer.");
            bool reachedBudget = dest.Length >= budget;
            Span<byte> target = dest.Length > budget ? dest[..budget] : dest;

            OperationStatus status = Utf8.FromUtf16(
                remaining,
                target,
                out int read,
                out int written,
                replaceInvalidSequences: false,
                isFinalBlock: isFinal);

            if (written > 0)
            {
                destination.Advance(written);
                totalWritten += written;
            }

            charsConsumed += read;
            remaining = remaining[read..];

            switch (status)
            {
                case OperationStatus.Done:
                case OperationStatus.NeedMoreData:
                    return;

                case OperationStatus.InvalidData:
                    throw new DecoderFallbackException("Invalid UTF-16 surrogate sequence.");

                case OperationStatus.DestinationTooSmall:
                    if (totalWritten >= maxUtf8Bytes || reachedBudget)
                        throw new XmlProcessingException("UTF-8 output byte limit exceeded.", XmlProcessingFailureKind.MaxSizeExceeded);
                    minHint = Math.Max(target.Length + 4, (int)Math.Min((long)remaining.Length * 3, 4096));
                    break;
            }
        }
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

        if (!hasRewrite && detected is XmlDetectedEncoding.Utf16LittleEndian or XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom)
        {
            ReadOnlySpan<byte> utf8Payload = hasUtf8Bom ? utf8Bytes[3..] : utf8Bytes;
            int charCount = s_strictUtf8NoBom.GetCharCount(utf8Payload);
            bool withBom = detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom;
            bool bigEndian = detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom;
            int preambleLen = withBom ? 2 : 0;
            byte[] encoded = new byte[preambleLen + checked(charCount * 2)];
            if (withBom)
            {
                encoded[0] = bigEndian ? (byte)0xFE : (byte)0xFF;
                encoded[1] = bigEndian ? (byte)0xFF : (byte)0xFE;
            }
            if (charCount > 0)
            {
                Span<char> chars = MemoryMarshal.Cast<byte, char>(encoded.AsSpan(preambleLen));
                OperationStatus status = Utf8.ToUtf16(utf8Payload, chars, out _, out int charsWritten, replaceInvalidSequences: false);
                if (status != OperationStatus.Done || charsWritten != charCount)
                    throw new DecoderFallbackException("Invalid UTF-8 byte sequence.");
                if (bigEndian == BitConverter.IsLittleEndian)
                {
                    Span<ushort> units = MemoryMarshal.Cast<byte, ushort>(encoded.AsSpan(preambleLen));
                    BinaryPrimitives.ReverseEndianness(units, units);
                }
            }
            return encoded;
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
        out XmlTransportCharsetKind kind) =>
        TryResolveTransportCharset(charset.AsSpan(), out encoding, out kind);

    /// <summary>
    /// Resolves an external transport charset parameter span (such as an HTTP <c>Content-Type</c> <c>charset</c>)
    /// into a cached strict <see cref="Encoding"/> and <see cref="XmlTransportCharsetKind"/> without allocating
    /// for built-in encodings.
    /// Returns <see langword="true"/> with <paramref name="encoding"/> set to <see langword="null"/> and
    /// <paramref name="kind"/> set to <see cref="XmlTransportCharsetKind.Utf8"/> when <paramref name="charset"/> is empty or blank.
    /// </summary>
    public static bool TryResolveTransportCharset(
        ReadOnlySpan<char> charset,
        out Encoding? encoding,
        out XmlTransportCharsetKind kind)
    {
        ReadOnlySpan<char> trimmed = charset.Trim();
        if (trimmed.IsEmpty)
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return true;
        }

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

        if (trimmed.Equals("utf-32", StringComparison.OrdinalIgnoreCase))
        {
            encoding = s_strictUtf32LeWithBom;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        if (trimmed.Equals("utf-32le", StringComparison.OrdinalIgnoreCase))
        {
            encoding = StrictUtf32LeNoBom;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        if (trimmed.Equals("utf-32be", StringComparison.OrdinalIgnoreCase))
        {
            encoding = StrictUtf32BeNoBom;
            kind = XmlTransportCharsetKind.Other;
            return true;
        }

        // Reject non-standard BCL-only UTF-16 aliases (e.g. "unicode", "unicodeFFFE").
        if (trimmed.Equals("unicode", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("unicodefffe", StringComparison.OrdinalIgnoreCase))
        {
            encoding = null;
            kind = XmlTransportCharsetKind.Utf8;
            return false;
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
            // All standard IANA UTF-16 and UTF-32 charsets are handled explicitly above;
            // reject any non-standard BCL alias resolving to those code pages.
            if (resolved.CodePage is 1200 or 1201 or 12000 or 12001)
            {
                encoding = null;
                kind = XmlTransportCharsetKind.Utf8;
                return false;
            }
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

    /// <summary>
    /// Attempts to extract the <c>charset</c> parameter value from an HTTP <c>Content-Type</c> header value,
    /// handling quoted parameter values, backslash-escaped quotes inside quoted strings, and unquoted semicolons.
    /// </summary>
    public static bool TryExtractContentTypeCharset(ReadOnlySpan<char> contentType, out ReadOnlySpan<char> charset)
    {
        charset = default;
        if (contentType.IsEmpty)
            return false;

        int semi = contentType.IndexOf(';');
        if (semi < 0)
            return false;

        ReadOnlySpan<char> span = contentType[(semi + 1)..];
        while (!span.IsEmpty)
        {
            int next = IndexOfUnquotedSemicolon(span);
            ReadOnlySpan<char> part = next < 0 ? span : span[..next];
            span = next < 0 ? default : span[(next + 1)..];

            part = part.Trim();
            if (part.Length >= 8 && part[..7].Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = part[7..].TrimStart();
                if (!rest.IsEmpty && rest[0] == '=')
                {
                    ReadOnlySpan<char> val = rest[1..].Trim();
                    if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                        val = val[1..^1].Trim();
                    if (!val.IsEmpty)
                    {
                        charset = val;
                        return true;
                    }
                    return false;
                }
            }
        }

        return false;
    }

    private static int IndexOfUnquotedSemicolon(ReadOnlySpan<char> span)
    {
        bool inQuotes = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (inQuotes && c == '\\' && i + 1 < span.Length)
            {
                i++;
                continue;
            }
            if (c == '"')
                inQuotes = !inQuotes;
            else if (!inQuotes && c == ';')
                return i;
        }
        return -1;
    }

    private static bool TryLocateXmlDeclarationVersionValue(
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
        int i = 5;
        while (i < decl.Length && XmlWhitespace.IsXmlWhitespace(decl[i]))
            i++;
        if (!decl[i..].StartsWith("version", StringComparison.Ordinal))
            return false;
        i += 7;
        while (i < decl.Length && XmlWhitespace.IsXmlWhitespace(decl[i]))
            i++;
        if (i >= decl.Length || decl[i] != '=')
            return false;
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

    private static bool TryLocateXmlDeclarationVersionValue(
        ReadOnlySpan<byte> xmlUtf8,
        out int valueStart,
        out int valueLength)
    {
        valueStart = 0;
        valueLength = 0;
        if (xmlUtf8.Length <= 5 || !xmlUtf8.StartsWith("<?xml"u8) || !IsAsciiXmlWhitespace(xmlUtf8[5]))
            return false;

        int declEnd = xmlUtf8.IndexOf("?>"u8);
        if (declEnd < 0)
            return false;

        ReadOnlySpan<byte> decl = xmlUtf8[..declEnd];
        int i = 5;
        while (i < decl.Length && IsAsciiXmlWhitespace(decl[i]))
            i++;
        if (!decl[i..].StartsWith("version"u8))
            return false;
        i += 7;
        while (i < decl.Length && IsAsciiXmlWhitespace(decl[i]))
            i++;
        if (i >= decl.Length || decl[i] != (byte)'=')
            return false;
        i++;
        while (i < decl.Length && IsAsciiXmlWhitespace(decl[i]))
            i++;
        if (i >= decl.Length || decl[i] is not ((byte)'"' or (byte)'\''))
            return false;

        byte quote = decl[i];
        int start = i + 1;
        int relEnd = decl[start..].IndexOf(quote);
        if (relEnd <= 0)
            return false;

        valueStart = start;
        valueLength = relEnd;
        return true;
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

    private static bool TryLocateXmlDeclarationEncodingValue(
        ReadOnlySpan<byte> xmlUtf8,
        out int valueStart,
        out int valueLength)
    {
        valueStart = 0;
        valueLength = 0;
        if (xmlUtf8.Length <= 5 || !xmlUtf8.StartsWith("<?xml"u8) || !IsAsciiXmlWhitespace(xmlUtf8[5]))
            return false;

        int declEnd = xmlUtf8.IndexOf("?>"u8);
        if (declEnd < 0)
            return false;

        ReadOnlySpan<byte> decl = xmlUtf8[..declEnd];
        int searchPos = 5;
        while (searchPos < decl.Length)
        {
            int rel = decl[searchPos..].IndexOf("encoding"u8);
            if (rel < 0)
                return false;

            int encIdx = searchPos + rel;
            if (!IsAsciiXmlWhitespace(decl[encIdx - 1]))
            {
                searchPos = encIdx + 8;
                continue;
            }

            int i = encIdx + 8;
            while (i < decl.Length && IsAsciiXmlWhitespace(decl[i]))
                i++;
            if (i >= decl.Length || decl[i] != (byte)'=')
            {
                searchPos = encIdx + 8;
                continue;
            }
            i++;
            while (i < decl.Length && IsAsciiXmlWhitespace(decl[i]))
                i++;
            if (i >= decl.Length || decl[i] is not ((byte)'"' or (byte)'\''))
                return false;

            byte quote = decl[i];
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiXmlWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
