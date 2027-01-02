using System.Text;

namespace CoreXml.Cryptography;

internal static class XmlEncodingTranscoder
{
    internal static XmlDetectedEncoding DetectEncoding(ReadOnlySpan<byte> xmlBytes)
    {
        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(xmlBytes);
        if (XmlEncoding.IsUtf32(detected))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNSUPPORTED_ENCODING");
        return detected;
    }

    internal static Encoding GetOutputEncoding(XmlDetectedEncoding detected) => XmlEncoding.GetStrictEncoding(detected);

    internal static bool IsUtf16(XmlDetectedEncoding detected) => XmlEncoding.IsUtf16(detected);

    /// <summary>
    /// Converts bounded UTF-16 XML bytes into a temporary zeroing pooled UTF-8 buffer strictly for UTF-8 preflight
    /// scanning without allocating a full-document <see cref="string"/>, rewriting only an
    /// <c>encoding="utf-16..."</c> declaration attribute on the temporary buffer.
    /// </summary>
    internal static XmlPooledBufferWriter TranscodeUtf16ToPreflightUtf8(
        ReadOnlySpan<byte> xmlBytes,
        XmlDetectedEncoding detected,
        XmlSecurityLimits limits,
        out string? originalDeclaredEncoding)
    {
        int bomOffset = detected is XmlDetectedEncoding.Utf16LittleEndianWithBom or XmlDetectedEncoding.Utf16BigEndianWithBom ? 2 : 0;
        ReadOnlySpan<byte> payload = xmlBytes.Length >= bomOffset ? xmlBytes[bomOffset..] : default;
        if (xmlBytes.Length < bomOffset || (payload.Length & 1) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_UTF16");
        if ((payload.Length >> 1) > limits.MaxDecodedCharacters)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

        int initialCapacity = Math.Min(Math.Max(payload.Length, 256), Math.Max(limits.MaxInputBytes, 256));
        var writer = new XmlPooledBufferWriter(initialCapacity, zeroBuffersOnDispose: true);
        try
        {
            _ = XmlEncoding.TranscodeUtf16ToUtf8(
                xmlBytes,
                detected,
                writer,
                limits.MaxDecodedCharacters,
                limits.MaxInputBytes,
                out originalDeclaredEncoding,
                replacementDeclaredEncoding: "utf-8",
                rewriteOnlyUtf16Declaration: true);

            XmlEncoding.ValidateUtf16Declaration(detected, originalDeclaredEncoding.AsSpan(), writer.WrittenSpan);
            return writer;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or FormatException or NotSupportedException)
        {
            writer.Dispose();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_UTF16", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            writer.Dispose();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES", ex);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    internal static byte[] EncodeSignedUtf8ToDetectedEncoding(
        ReadOnlySpan<byte> signedUtf8,
        XmlDetectedEncoding detected,
        string? originalDeclaredEncoding) =>
        XmlEncoding.EncodeUtf8ToDetectedEncoding(signedUtf8, detected, originalDeclaredEncoding);

    internal static XmlPooledBufferWriter ReadBoundedStream(
        Stream stream,
        int maxBytes,
        string limitFailureCode = "CXML_SEC_LIMIT_INPUT_BYTES")
    {
        var writer = new XmlPooledBufferWriter(Math.Min(maxBytes, 8192), zeroBuffersOnDispose: true, maxBytes);
        try
        {
            if (!writer.TryReadFrom(stream))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, limitFailureCode);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }
}
