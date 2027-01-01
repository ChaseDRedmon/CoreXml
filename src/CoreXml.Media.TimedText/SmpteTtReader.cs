using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Media.TimedText;

/// <summary>
/// Streaming SMPTE-TT reader supporting bounded Base64 decoding of <c>&lt;smpte:image&gt;</c> elements.
/// Note: exact SMPTE ST 2052-1 reaffirmation year suffixes remain unverified against licensed specifications.
/// </summary>
public static class SmpteTtReader
{
    /// <summary>Reads a SMPTE-TT document from UTF-8 XML bytes with bounded Base64 image decoding.</summary>
    public static SmpteTtDocument Read(ReadOnlySpan<byte> utf8Xml, TtmlOptions? options = null)
    {
        TtmlOptions opts = options ?? TtmlOptions.Default;
        if (utf8Xml.Length > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"SMPTE-TT document length {utf8Xml.Length} exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));

        TtmlDocument ttml = TtmlDocument.ParseInternal(utf8Xml, opts, out List<SmpteImage>? images, out int totalBytes, decodeSmpteImages: true);
        return new SmpteTtDocument(ttml, images ?? [], totalBytes);
    }

    /// <summary>Reads a SMPTE-TT document from a .NET string with bounded Base64 image decoding.</summary>
    public static SmpteTtDocument Read(string xml, TtmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        TtmlOptions opts = options ?? TtmlOptions.Default;
        if (xml.Length > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"SMPTE-TT document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new TtmlFormatException("TTML_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"SMPTE-TT document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, exactBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new TtmlFormatException("TTML_MALFORMED_XML", "Malformed TTML XML: Invalid UTF-16 surrogate in XML input.");
            return Read(rented.AsSpan(0, len), opts);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }
}
