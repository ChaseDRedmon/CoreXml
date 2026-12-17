using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace System.Text.Xml.Cryptography;

internal static class XmlEncodingTranscoder
{
    internal static XmlDetectedEncoding DetectEncoding(ReadOnlySpan<byte> xmlBytes)
    {
        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(xmlBytes);
        if (detected is XmlDetectedEncoding.Utf32LittleEndianWithBom or XmlDetectedEncoding.Utf32BigEndianWithBom)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNSUPPORTED_ENCODING");
        return detected;
    }

    internal static Encoding GetOutputEncoding(XmlDetectedEncoding detected) => XmlEncoding.GetStrictEncoding(detected);

    internal static bool IsUtf16(XmlDetectedEncoding detected) => XmlEncoding.IsUtf16(detected);

    /// <summary>
    /// Converts bounded UTF-16 XML bytes into a temporary UTF-8 buffer strictly for UTF-8 preflight scanning,
    /// rewriting only an <c>encoding="utf-16..."</c> declaration attribute on the temporary buffer.
    /// </summary>
    internal static byte[] TranscodeUtf16ToPreflightUtf8(
        ReadOnlySpan<byte> xmlBytes,
        XmlDetectedEncoding detected,
        XmlSecurityLimits limits,
        out int length,
        out string? originalDeclaredEncoding)
    {
        int bomOffset = detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom ? 2 : 0;
        ReadOnlySpan<byte> payload = xmlBytes[bomOffset..];
        if ((payload.Length & 1) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_UTF16");

        bool bigEndian = detected is XmlDetectedEncoding.Utf16BigEndian or XmlDetectedEncoding.Utf16BigEndianWithBom;
        Encoding decoder = XmlEncoding.GetStrictEncoding(bigEndian ? XmlDetectedEncoding.Utf16BigEndian : XmlDetectedEncoding.Utf16LittleEndian);
        Encoding strictUtf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8);

        string decoded;
        try
        {
            int charCount = decoder.GetCharCount(payload);
            if (charCount > limits.MaxDecodedCharacters)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

            decoded = decoder.GetString(payload);
        }
        catch (DecoderFallbackException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_UTF16", ex);
        }

        string normalized = NormalizeXmlDeclEncodingForUtf8Preflight(decoded, out originalDeclaredEncoding);
        int utf8ByteCount = strictUtf8.GetByteCount(normalized);
        if (utf8ByteCount > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        byte[] rented = ArrayPool<byte>.Shared.Rent(utf8ByteCount);
        try
        {
            length = strictUtf8.GetBytes(normalized, rented);
            return rented;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(rented.AsSpan(0, Math.Min(utf8ByteCount, rented.Length)));
            ArrayPool<byte>.Shared.Return(rented);
            throw;
        }
    }

    internal static byte[] EncodeSignedUtf8ToDetectedEncoding(
        ReadOnlySpan<byte> signedUtf8,
        XmlDetectedEncoding detected,
        string? originalDeclaredEncoding)
    {
        if (detected == XmlDetectedEncoding.Utf8)
            return signedUtf8.ToArray();

        if (detected == XmlDetectedEncoding.Utf8WithBom)
        {
            // Utf8XmlReader leaves BOM in input; avoid duplicating if already present.
            if (signedUtf8.Length >= 3 && signedUtf8[0] == 0xEF && signedUtf8[1] == 0xBB && signedUtf8[2] == 0xBF)
                return signedUtf8.ToArray();
            byte[] withBom = new byte[3 + signedUtf8.Length];
            withBom[0] = 0xEF;
            withBom[1] = 0xBB;
            withBom[2] = 0xBF;
            signedUtf8.CopyTo(withBom.AsSpan(3));
            return withBom;
        }

        string text = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetString(signedUtf8);
        if (!string.IsNullOrEmpty(originalDeclaredEncoding))
            text = RestoreXmlDeclEncoding(text, originalDeclaredEncoding);

        Encoding outEncoding = GetOutputEncoding(detected);
        ReadOnlySpan<byte> preamble = outEncoding.Preamble;
        int payloadBytes = outEncoding.GetByteCount(text);
        byte[] result = new byte[preamble.Length + payloadBytes];
        preamble.CopyTo(result);
        outEncoding.GetBytes(text, result.AsSpan(preamble.Length));
        return result;
    }

    internal static byte[] ReadBoundedStream(
        Stream stream,
        int maxBytes,
        out int length,
        string limitFailureCode = "STX_SEC_LIMIT_INPUT_BYTES")
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(stream));

        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > maxBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, limitFailureCode);
        }

        int initialCapacity = Math.Min(maxBytes, 8192);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        int totalRead = 0;

        try
        {
            Span<byte> overflowProbe = stackalloc byte[1];
            while (true)
            {
                if (totalRead >= maxBytes)
                {
                    if (stream.Read(overflowProbe) > 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, limitFailureCode);
                    break;
                }

                if (totalRead == buffer.Length)
                {
                    int nextSize = (int)Math.Min((long)buffer.Length * 2, maxBytes);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, totalRead).CopyTo(grown);
                    CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = grown;
                }

                int space = Math.Min(buffer.Length - totalRead, maxBytes - totalRead);
                int read = stream.Read(buffer, totalRead, space);
                if (read == 0)
                    break;
                totalRead += read;
            }

            length = totalRead;
            return buffer;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, totalRead));
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    private static string NormalizeXmlDeclEncodingForUtf8Preflight(string xml, out string? originalDeclaredEncoding)
    {
        originalDeclaredEncoding = null;
        if (!xml.StartsWith("<?xml", StringComparison.Ordinal))
            return xml;

        int declEnd = xml.IndexOf("?>", StringComparison.Ordinal);
        if (declEnd < 0)
            return xml;

        ReadOnlySpan<char> decl = xml.AsSpan(0, declEnd + 2);
        int encIdx = decl.IndexOf("encoding", StringComparison.Ordinal);
        if (encIdx < 0)
            return xml;

        int quoteStart = -1;
        char quoteChar = '\0';
        for (int i = encIdx + 8; i < decl.Length; i++)
        {
            char c = decl[i];
            if (c is '"' or '\'')
            {
                quoteStart = i;
                quoteChar = c;
                break;
            }
        }
        if (quoteStart < 0)
            return xml;

        int quoteEnd = decl[(quoteStart + 1)..].IndexOf(quoteChar);
        if (quoteEnd < 0)
            return xml;
        quoteEnd += quoteStart + 1;

        ReadOnlySpan<char> declared = decl.Slice(quoteStart + 1, quoteEnd - quoteStart - 1);
        if (declared.Equals("utf-16", StringComparison.OrdinalIgnoreCase) ||
            declared.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) ||
            declared.Equals("utf-16be", StringComparison.OrdinalIgnoreCase))
        {
            originalDeclaredEncoding = declared.ToString();
            return string.Concat(xml.AsSpan(0, quoteStart + 1), "utf-8", xml.AsSpan(quoteEnd));
        }

        return xml;
    }

    private static string RestoreXmlDeclEncoding(string xml, string originalDeclaredEncoding)
    {
        if (!xml.StartsWith("<?xml", StringComparison.Ordinal))
            return xml;

        int declEnd = xml.IndexOf("?>", StringComparison.Ordinal);
        if (declEnd < 0)
            return xml;

        ReadOnlySpan<char> decl = xml.AsSpan(0, declEnd + 2);
        int encIdx = decl.IndexOf("encoding", StringComparison.Ordinal);
        if (encIdx < 0)
            return xml;

        int quoteStart = -1;
        char quoteChar = '\0';
        for (int i = encIdx + 8; i < decl.Length; i++)
        {
            char c = decl[i];
            if (c is '"' or '\'')
            {
                quoteStart = i;
                quoteChar = c;
                break;
            }
        }
        if (quoteStart < 0)
            return xml;

        int quoteEnd = decl[(quoteStart + 1)..].IndexOf(quoteChar);
        if (quoteEnd < 0)
            return xml;
        quoteEnd += quoteStart + 1;

        return string.Concat(xml.AsSpan(0, quoteStart + 1), originalDeclaredEncoding, xml.AsSpan(quoteEnd));
    }
}
