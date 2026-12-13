using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.Internal.Reader;

namespace System.Net.Http.Xml;

internal enum CharsetKind
{
    Utf8,
    Utf16Ambiguous,
    Utf16Le,
    Utf16Be,
    Other,
}

internal static class XmlHttpHelpers
{
    internal const string DefaultMediaType = "application/xml";
    internal const string UnreferencedCodeMessage = "XML serialization and deserialization might require types that cannot be statically analyzed. Use the overload that takes an XmlSerializerContext, or make sure all of the required types are preserved.";
    internal const string DynamicCodeMessage = "XML serialization and deserialization might require runtime code generation. Use the overload that takes an XmlSerializerContext.";

    private static readonly UnicodeEncoding s_strictUtf16Le = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    internal static readonly UnicodeEncoding StrictUtf16Be = new(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);

    internal static MediaTypeHeaderValue GetDefaultMediaType() =>
        new(DefaultMediaType) { CharSet = "utf-8" };

    internal static (Encoding? Encoding, CharsetKind Kind) ResolveCharset(string? charset, bool forReading)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return (null, CharsetKind.Utf8);
        }

        string trimmed = charset.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        if (trimmed.Length == 0)
        {
            return (null, CharsetKind.Utf8);
        }

        if (string.Equals(trimmed, "utf-8", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "utf8", StringComparison.OrdinalIgnoreCase))
        {
            return (Encoding.UTF8, CharsetKind.Utf8);
        }

        if (string.Equals(trimmed, "utf-16", StringComparison.OrdinalIgnoreCase))
        {
            return (s_strictUtf16Le, CharsetKind.Utf16Ambiguous);
        }

        if (string.Equals(trimmed, "utf-16le", StringComparison.OrdinalIgnoreCase))
        {
            return (s_strictUtf16Le, CharsetKind.Utf16Le);
        }

        if (string.Equals(trimmed, "utf-16be", StringComparison.OrdinalIgnoreCase))
        {
            return (StrictUtf16Be, CharsetKind.Utf16Be);
        }

        // On input XmlTranscodingReadStream selects a strict decoder after
        // inspecting the BOM. Supply the code page without creating an encoder.
        // Output still needs strict encoder fallback for unrepresentable text.
        if (string.Equals(trimmed, "us-ascii", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ascii", StringComparison.OrdinalIgnoreCase))
        {
            if (forReading) return (Encoding.ASCII, CharsetKind.Other);
            return (Encoding.GetEncoding(Encoding.ASCII.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback), CharsetKind.Other);
        }

        if (string.Equals(trimmed, "iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "latin1", StringComparison.OrdinalIgnoreCase))
        {
            if (forReading) return (Encoding.Latin1, CharsetKind.Other);
            return (Encoding.GetEncoding(Encoding.Latin1.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback), CharsetKind.Other);
        }

        if (string.Equals(trimmed, "windows-1252", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "cp1252", StringComparison.OrdinalIgnoreCase))
        {
            return (XmlTranscodingReadStream.Windows1252, CharsetKind.Other);
        }

        try
        {
            Encoding resolved = Encoding.GetEncoding(trimmed);
            Encoding strict = Encoding.GetEncoding(resolved.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return (strict, strict.CodePage == Encoding.UTF8.CodePage ? CharsetKind.Utf8 : CharsetKind.Other);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"The character set '{charset}' provided in ContentType is invalid.", ex);
        }
    }
}
