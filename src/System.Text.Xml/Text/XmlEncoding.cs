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
}

/// <summary>
/// Shared XML encoding detection, strict character codecs, and bounded streaming transcoding adapters.
/// </summary>
public static class XmlEncoding
{
    private static readonly UTF8Encoding s_strictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding s_strictUtf8WithBom = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16LeNoBom = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16LeWithBom = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16BeNoBom = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding s_strictUtf16BeWithBom = new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);

    /// <summary>Gets a strict Windows-1252 encoding that throws on unmapped bytes or characters without requiring global code-page registration.</summary>
    public static Encoding Windows1252 => XmlTranscodingReadStream.Windows1252;

    /// <summary>
    /// Detects the XML character encoding from a byte order mark or initial UTF-16 <c>'&lt;'</c> pattern.
    /// Explicitly distinguishes UTF-32 BOMs rather than misclassifying them as UTF-16 with NUL bytes.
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
        XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom =>
            throw new NotSupportedException($"Detected XML encoding '{encoding}' is not supported."),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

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
}
