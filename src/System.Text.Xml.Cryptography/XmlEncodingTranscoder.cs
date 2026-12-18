using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace System.Text.Xml.Cryptography;

internal static class XmlEncodingTranscoder
{
    internal static XmlDetectedEncoding DetectEncoding(ReadOnlySpan<byte> xmlBytes)
    {
        XmlDetectedEncoding detected = XmlEncoding.DetectEncoding(xmlBytes);
        if (XmlEncoding.IsUtf32(detected))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNSUPPORTED_ENCODING");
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_UTF16");
        if ((payload.Length >> 1) > limits.MaxDecodedCharacters)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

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
            return writer;
        }
        catch (DecoderFallbackException ex)
        {
            writer.Dispose();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_UTF16", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            writer.Dispose();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES", ex);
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
}
