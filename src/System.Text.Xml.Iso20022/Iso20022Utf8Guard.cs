using System.Text;

namespace System.Text.Xml.Iso20022;

/// <summary>
/// Enforces strict UTF-8 without byte-order mark (BOM) and rejects non-UTF-8 XML encoding declarations fail-closed.
/// </summary>
internal static class Iso20022Utf8Guard
{
    internal static Iso20022ValidationDiagnostic? ValidatePreamble(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
            return new(Iso20022ErrorCode.MalformedEnvelope, "ISO 20022 XML payload cannot be empty.");

        // Reject UTF-8 BOM (EF BB BF)
        if (utf8Bytes.Length >= 3 && utf8Bytes[0] == 0xEF && utf8Bytes[1] == 0xBB && utf8Bytes[2] == 0xBF)
            return new(Iso20022ErrorCode.BomNotAllowed, "UTF-8 byte-order mark (EF BB BF) is prohibited for ISO 20022 messages.", position: 0);

        // Reject UTF-32 LE/BE BOM
        if (utf8Bytes.Length >= 4 &&
            ((utf8Bytes[0] == 0xFF && utf8Bytes[1] == 0xFE && utf8Bytes[2] == 0x00 && utf8Bytes[3] == 0x00) ||
             (utf8Bytes[0] == 0x00 && utf8Bytes[1] == 0x00 && utf8Bytes[2] == 0xFE && utf8Bytes[3] == 0xFF)))
        {
            return new(Iso20022ErrorCode.BomNotAllowed, "UTF-32 byte-order mark is prohibited for ISO 20022 messages.", position: 0);
        }

        // Reject UTF-16 LE/BE BOM
        if (utf8Bytes.Length >= 2 &&
            ((utf8Bytes[0] == 0xFF && utf8Bytes[1] == 0xFE) ||
             (utf8Bytes[0] == 0xFE && utf8Bytes[1] == 0xFF)))
        {
            return new(Iso20022ErrorCode.BomNotAllowed, "UTF-16 byte-order mark is prohibited for ISO 20022 messages.", position: 0);
        }

        // Reject BOM-less UTF-32 LE/BE starting with '<' padded with three 0x00 bytes
        if (utf8Bytes.Length >= 4 &&
            ((utf8Bytes[0] == (byte)'<' && utf8Bytes[1] == 0x00 && utf8Bytes[2] == 0x00 && utf8Bytes[3] == 0x00) ||
             (utf8Bytes[0] == 0x00 && utf8Bytes[1] == 0x00 && utf8Bytes[2] == 0x00 && utf8Bytes[3] == (byte)'<')))
        {
            return new(Iso20022ErrorCode.InvalidEncoding, "UTF-32 encoded XML is prohibited; strict UTF-8 without BOM is required.", position: 0);
        }

        // Reject BOM-less UTF-16 starting with '<' interleaved with 0x00
        if (utf8Bytes.Length >= 2 &&
            ((utf8Bytes[0] == 0x00 && utf8Bytes[1] == (byte)'<') ||
             (utf8Bytes[0] == (byte)'<' && utf8Bytes[1] == 0x00)))
        {
            return new(Iso20022ErrorCode.InvalidEncoding, "UTF-16 encoded XML is prohibited; strict UTF-8 without BOM is required.", position: 0);
        }

        // Check XML declaration encoding attribute if present
        if (utf8Bytes.Length >= 5 && utf8Bytes.StartsWith("<?xml"u8) && IsXmlWhitespaceOrEnd(utf8Bytes[5]))
        {
            int declEnd = FindXmlDeclEnd(utf8Bytes);
            if (declEnd < 0)
                return new(Iso20022ErrorCode.MalformedEnvelope, "Unterminated XML declaration.", position: 0);

            ReadOnlySpan<byte> decl = utf8Bytes.Slice(5, declEnd - 5);
            if (TryExtractEncoding(decl, out ReadOnlySpan<byte> enc) && !enc.SequenceEqual("UTF-8"u8) && !AsciiEqualsIgnoreCase(enc, "UTF-8"u8))
                return new(Iso20022ErrorCode.InvalidEncoding, "XML declaration must specify UTF-8 encoding (non-UTF-8 encodings are prohibited).", position: 0);
        }

        return null;
    }

    internal static void EnsureValidPreamble(ReadOnlySpan<byte> utf8Bytes)
    {
        Iso20022ValidationDiagnostic? error = ValidatePreamble(utf8Bytes);
        if (error is not null)
            throw Iso20022ValidationException.FromDiagnostic(error);
    }

    private static bool IsXmlWhitespaceOrEnd(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'?';

    private static int FindXmlDeclEnd(ReadOnlySpan<byte> data)
    {
        int limit = Math.Min(data.Length - 1, 256);
        for (int i = 5; i < limit; i++)
        {
            if (data[i] == (byte)'?' && data[i + 1] == (byte)'>')
                return i;
        }
        return -1;
    }

    private static bool TryExtractEncoding(ReadOnlySpan<byte> decl, out ReadOnlySpan<byte> encoding)
    {
        encoding = default;
        ReadOnlySpan<byte> key = "encoding"u8;
        int pos = 0;
        while (pos < decl.Length)
        {
            while (pos < decl.Length && IsXmlWhitespace(decl[pos])) pos++;
            int nameStart = pos;
            while (pos < decl.Length && decl[pos] != (byte)'=' && !IsXmlWhitespace(decl[pos])) pos++;
            ReadOnlySpan<byte> name = decl[nameStart..pos];
            while (pos < decl.Length && IsXmlWhitespace(decl[pos])) pos++;
            if (pos >= decl.Length || decl[pos] != (byte)'=')
                break;
            pos++;
            while (pos < decl.Length && IsXmlWhitespace(decl[pos])) pos++;
            if (pos >= decl.Length)
                break;
            byte quote = decl[pos++];
            if (quote is not ((byte)'"' or (byte)'\''))
                break;
            int valStart = pos;
            while (pos < decl.Length && decl[pos] != quote) pos++;
            if (pos >= decl.Length)
                break;
            ReadOnlySpan<byte> val = decl[valStart..pos];
            pos++;

            if (name.SequenceEqual(key))
            {
                encoding = val;
                return true;
            }
        }
        return false;
    }

    private static bool IsXmlWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
        {
            byte a = left[i];
            byte b = right[i];
            if (a >= 'A' && a <= 'Z') a = (byte)(a + 32);
            if (b >= 'A' && b <= 'Z') b = (byte)(b + 32);
            if (a != b) return false;
        }
        return true;
    }
}
