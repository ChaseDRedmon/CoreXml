using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Dom;
using CoreXml.Internal;
using StxXmlDocument = CoreXml.Dom.XmlDocument;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Shared internal XML security parsing, timestamp validation, and native UTF-8 DOM serialization helpers
/// used across WS-Security, SOAP attachments, WS-Trust, and XUA SAML validation.
/// </summary>
internal static class WsSecurityXmlHelpers
{
    private static readonly SearchValues<char> s_mimeControlChars = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x7F");
    private static readonly SearchValues<char> s_mimeControlOrQuoteChars = SearchValues.Create(
        "\x00\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\"\x7F");

    private static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct ByteEdit(int Start, int End, int ArenaOffset, int ArenaLength);

    internal static bool IsAllXmlWhitespace(ReadOnlySpan<byte> span) =>
        XmlWhitespace.IsAllXmlWhitespace(span);

    internal static bool IsPrintableAscii(string value) =>
        !value.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E');

    internal static bool ContainsMimeControl(string value) =>
        value.AsSpan().ContainsAny(s_mimeControlChars);

    internal static bool ContainsMimeControlOrQuote(string value) =>
        value.AsSpan().ContainsAny(s_mimeControlOrQuoteChars);

    internal static DateTimeOffset AddSkewClamped(DateTimeOffset valueUtc, TimeSpan skew) =>
        DateTimeOffset.MaxValue - valueUtc <= skew ? DateTimeOffset.MaxValue : valueUtc + skew;

    internal static byte[] ApplyByteEdits(
        ReadOnlySpan<byte> source,
        Span<ByteEdit> edits,
        ReadOnlySpan<byte> arena)
    {
        if (edits.IsEmpty)
            return source.ToArray();

        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int totalLen = source.Length;
        for (int i = 0; i < edits.Length; i++)
            totalLen += edits[i].ArenaLength - (edits[i].End - edits[i].Start);

        byte[] output = new byte[totalLen];
        int srcPos = 0;
        int dstPos = 0;
        for (int i = 0; i < edits.Length; i++)
        {
            ByteEdit e = edits[i];
            int chunk = e.Start - srcPos;
            if (chunk > 0)
            {
                source.Slice(srcPos, chunk).CopyTo(output.AsSpan(dstPos));
                dstPos += chunk;
            }
            if (e.ArenaLength > 0)
            {
                arena.Slice(e.ArenaOffset, e.ArenaLength).CopyTo(output.AsSpan(dstPos));
                dstPos += e.ArenaLength;
            }
            srcPos = e.End;
        }
        int tail = source.Length - srcPos;
        if (tail > 0)
            source.Slice(srcPos, tail).CopyTo(output.AsSpan(dstPos));
        return output;
    }

    internal static byte[] RemoveByteRange(ReadOnlySpan<byte> source, int start, int end)
    {
        byte[] result = new byte[source.Length - (end - start)];
        source[..start].CopyTo(result);
        source[end..].CopyTo(result.AsSpan(start));
        return result;
    }

    internal static byte[] InsertBytesAt(ReadOnlySpan<byte> source, int offset, ReadOnlySpan<byte> insertion)
    {
        byte[] result = new byte[source.Length + insertion.Length];
        source[..offset].CopyTo(result);
        insertion.CopyTo(result.AsSpan(offset));
        source[offset..].CopyTo(result.AsSpan(offset + insertion.Length));
        return result;
    }

    internal static ReadOnlySpan<byte> CopySelectionUtf8(
        VerifiedXmlSelection selection,
        Span<byte> stackBuffer,
        out byte[]? rentedBuffer)
    {
        int len = selection.VerifiedUtf8Length;
        rentedBuffer = null;
        byte[]? localRented = len > stackBuffer.Length ? ArrayPool<byte>.Shared.Rent(len) : null;
        bool committed = false;
        try
        {
            Span<byte> dest = localRented is not null ? localRented.AsSpan(0, len) : stackBuffer[..len];
            if (!selection.TryCopyVerifiedUtf8(dest, out int written) || written != len)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            rentedBuffer = localRented;
            committed = true;
            return dest;
        }
        finally
        {
            if (!committed)
            {
                if (localRented is not null)
                {
                    CryptographicOperations.ZeroMemory(localRented.AsSpan(0, len));
                    ArrayPool<byte>.Shared.Return(localRented, clearArray: true);
                }
                else if (len > 0 && len <= stackBuffer.Length)
                {
                    CryptographicOperations.ZeroMemory(stackBuffer[..len]);
                }
            }
        }
    }

    internal static int CopyReaderValueUtf8(ref readonly Utf8XmlReader reader, Span<byte> destination)
    {
        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            ReadOnlySpan<byte> valueSpan = reader.ValueSpan;
            if (valueSpan.Length <= destination.Length)
            {
                valueSpan.CopyTo(destination);
                return valueSpan.Length;
            }
            return -1;
        }

        return reader.TryCopyValueTo(destination, out int written) ? written : -1;
    }

    internal static void AppendReaderValueUtf8(ref readonly Utf8XmlReader reader, XmlPooledBufferWriter writer)
    {
        if (!reader.HasValueSequence && !reader.ValueIsEscaped)
        {
            ReadOnlySpan<byte> valueSpan = reader.ValueSpan;
            if (!valueSpan.IsEmpty)
            {
                valueSpan.CopyTo(writer.GetSpan(valueSpan.Length));
                writer.Advance(valueSpan.Length);
            }
            return;
        }

        int needed = Math.Max(reader.ValueSpan.Length, 256);
        while (true)
        {
            Span<byte> dest = writer.GetSpan(needed);
            if (reader.TryCopyValueTo(dest, out int written))
            {
                writer.Advance(written);
                return;
            }
            if (needed > 16 * 1024 * 1024)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            needed *= 2;
        }
    }

    internal static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseAndValidateTimestamp(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits,
        bool requireStrictBsp11Utc = false)
    {
        using var tag = new Utf8XmlStartTag(256, 8, zeroBuffersOnDispose: true);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        XmlPooledBufferWriter? overflowText = null;
        StackBuffer512<byte> stackBytesStorage = default;
        Span<byte> stackBytes = stackBytesStorage.AsSpan();
        byte[]? rentedBytes = null;
        ReadOnlySpan<byte> tsSpan = CopySelectionUtf8(selection, stackBytes, out rentedBytes);
        try
        {
            var reader = new Utf8XmlReader(tsSpan, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            int depth = 0;
            DateTimeOffset createdUtc = default;
            DateTimeOffset expiresUtc = default;
            bool hasCreated = false;
            bool hasExpires = false;
            int createdCount = 0;
            int expiresCount = 0;
            int activeKind = 0; // 1 = Created, 2 = Expires

            StackBuffer64<byte> activeBufStorage = default;
            Span<byte> activeBuf = activeBufStorage.AsSpan();
            int activeLen = 0;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!tag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false))
                        break;

                    depth++;
                    ReadOnlySpan<byte> elemLocal = tag.ElementLocalNameUtf8;
                    ReadOnlySpan<byte> ns = tag.ElementNamespaceUriUtf8;

                    if (depth == 1)
                    {
                        if (!elemLocal.SequenceEqual("Timestamp"u8) || !ns.SequenceEqual(WsuNamespaceUtf8))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                    }
                    else if (depth == 2 && ns.SequenceEqual(WsuNamespaceUtf8))
                    {
                        if (elemLocal.SequenceEqual("Created"u8))
                        {
                            if (++createdCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 1;
                            activeLen = 0;
                            overflowText?.Reset();
                        }
                        else if (elemLocal.SequenceEqual("Expires"u8))
                        {
                            if (++expiresCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                            activeKind = 2;
                            activeLen = 0;
                            overflowText?.Reset();
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                    }

                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && activeKind != 0)
                {
                    if (overflowText is null)
                    {
                        int copied = CopyReaderValueUtf8(in reader, activeBuf[activeLen..]);
                        if (copied >= 0)
                        {
                            activeLen += copied;
                        }
                        else
                        {
                            overflowText = new XmlPooledBufferWriter(128, zeroBuffersOnDispose: true);
                            if (activeLen > 0)
                                overflowText.Write(activeBuf[..activeLen]);
                            activeLen = 0;
                            AppendReaderValueUtf8(in reader, overflowText);
                        }
                    }
                    else
                    {
                        AppendReaderValueUtf8(in reader, overflowText);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && activeKind != 0)
                    {
                        ReadOnlySpan<byte> rawText = overflowText is not null && overflowText.WrittenCount > 0
                            ? overflowText.WrittenSpan
                            : activeBuf[..activeLen];
                        ReadOnlySpan<byte> trimmed = XmlWhitespace.Trim(rawText);
                        if (trimmed.IsEmpty)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");

                        DateTimeOffset parsed;
                        if (requireStrictBsp11Utc)
                        {
                            if (!TryParseBsp11UtcTimestamp(trimmed, out parsed))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_BSP11_TIMESTAMP_NOT_UTC");
                        }
                        else if (!TryParseStrictUtcTimestamp(trimmed, out parsed))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");
                        }

                        if (activeKind == 1)
                        {
                            createdUtc = parsed;
                            hasCreated = true;
                        }
                        else
                        {
                            expiresUtc = parsed;
                            hasExpires = true;
                        }

                        activeKind = 0;
                        activeLen = 0;
                        overflowText?.Reset();
                    }
                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || !hasCreated || !hasExpires)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_INVALID_TIMESTAMP");

            if (expiresUtc < createdUtc || (expiresUtc - createdUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (createdUtc > AddSkewClamped(nowUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= AddSkewClamped(expiresUtc, clockSkew))
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_TIMESTAMP_EXPIRED");

            return (createdUtc, expiresUtc);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded && nsResolver.BindingCount >= limits.MaxNamespaceBindings)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex);
        }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            overflowText?.Dispose();
            if (rentedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(rentedBytes.AsSpan(0, tsSpan.Length));
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
            else
            {
                CryptographicOperations.ZeroMemory(stackBytes[..tsSpan.Length]);
            }
        }
    }

    internal static bool TryParseStrictUtcTimestamp(ReadOnlySpan<byte> utf8Trimmed, out DateTimeOffset valueUtc)
    {
        // Require explicit timezone indicator ('Z' or +/-HH:MM) per WS-Security 1.1.1 §10.
        bool hasZone = (utf8Trimmed.Length > 0 && utf8Trimmed[^1] is (byte)'Z' or (byte)'z') ||
            (utf8Trimmed.Length >= 6 && (utf8Trimmed[^6] is (byte)'+' or (byte)'-') && utf8Trimmed[^3] == (byte)':');
        if (!hasZone || !XmlScalar.TryParseDateTimeOffset(utf8Trimmed, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        valueUtc = parsed.ToUniversalTime();
        return true;
    }

    internal static bool TryParseBsp11UtcTimestamp(ReadOnlySpan<byte> utf8Trimmed, out DateTimeOffset valueUtc)
    {
        // OASIS WS-I BSP 1.1 R3203/R3220/R3221/R3224:
        // - MUST specify UTC using uppercase 'Z' (reject lowercase 'z' and +/-HH:MM offsets).
        // - MUST NOT include fractional seconds beyond millisecond precision (1..3 digits after '.').
        if (utf8Trimmed.Length < 20 || utf8Trimmed[^1] != (byte)'Z')
        {
            valueUtc = default;
            return false;
        }

        int dotIdx = utf8Trimmed.IndexOf((byte)'.');
        if (dotIdx >= 0)
        {
            int fracDigits = utf8Trimmed.Length - 1 - (dotIdx + 1);
            if (fracDigits < 1 || fracDigits > 3)
            {
                valueUtc = default;
                return false;
            }
            for (int i = dotIdx + 1; i < utf8Trimmed.Length - 1; i++)
            {
                if ((uint)(utf8Trimmed[i] - (byte)'0') > 9)
                {
                    valueUtc = default;
                    return false;
                }
            }
        }

        if (!XmlScalar.TryParseDateTimeOffset(utf8Trimmed, out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        valueUtc = parsed.ToUniversalTime();
        return true;
    }

    internal static bool TryParseStrictUtcTimestamp(string text, out DateTimeOffset valueUtc)
    {
        // Require explicit timezone indicator ('Z' or +/-HH:MM) per WS-Security 1.1.1 §10.
        bool hasZone = (text.Length > 0 && text[^1] is 'Z' or 'z') ||
            (text.Length >= 6 && (text[^6] is '+' or '-') && text[^3] == ':');
        if (!hasZone || !XmlScalar.TryParseDateTimeOffset(text.AsSpan(), out DateTimeOffset parsed))
        {
            valueUtc = default;
            return false;
        }

        valueUtc = parsed.ToUniversalTime();
        return true;
    }

    internal static string ReadVerifiedLeafElementText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string errorCode)
    {
        XmlPooledBufferWriter? overflowText = null;
        char[]? rentedChars = null;
        StackBuffer512<byte> stackBytesStorage = default;
        Span<byte> stackBytes = stackBytesStorage.AsSpan();
        byte[]? rentedBytes = null;
        ReadOnlySpan<byte> bytes = CopySelectionUtf8(selection, stackBytes, out rentedBytes);
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = 4,
                MaxAttributes = Math.Min(limits.MaxAttributesPerElement, 32),
                MaxNamespaceDeclarations = Math.Min(limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = false,
            }));

            int depth = 0;
            StackBuffer256<byte> textBufStorage = default;
            Span<byte> textBuf = textBufStorage.AsSpan();
            int textLen = 0;

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (++depth > 1)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (overflowText is null)
                    {
                        int copied = CopyReaderValueUtf8(in reader, textBuf[textLen..]);
                        if (copied >= 0)
                        {
                            textLen += copied;
                        }
                        else
                        {
                            overflowText = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
                            if (textLen > 0)
                                overflowText.Write(textBuf[..textLen]);
                            textLen = 0;
                            AppendReaderValueUtf8(in reader, overflowText);
                        }
                    }
                    else
                    {
                        AppendReaderValueUtf8(in reader, overflowText);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    depth--;
                }
                more = reader.Read();
            }

            ReadOnlySpan<byte> utf8Text = overflowText is not null && overflowText.WrittenCount > 0
                ? overflowText.WrittenSpan
                : textBuf[..textLen];

            if (utf8Text.IsEmpty)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);

            int charCount = XmlEncoding.CountUtf16Chars(utf8Text);
            StackBuffer256<char> stackCharsStorage = default;
            Span<char> stackChars = stackCharsStorage.AsSpan();
            Span<char> charDest = charCount > stackChars.Length
                ? (rentedChars = ArrayPool<char>.Shared.Rent(charCount)).AsSpan(0, charCount)
                : stackChars[..charCount];

            int actualChars = Encoding.UTF8.GetChars(utf8Text, charDest);
            ReadOnlySpan<char> trimmed = charDest[..actualChars].Trim();
            if (trimmed.IsEmpty)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, errorCode);
            return new string(trimmed);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        finally
        {
            if (rentedChars is not null)
                ArrayPool<char>.Shared.Return(rentedChars, clearArray: true);
            overflowText?.Dispose();
            if (rentedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(rentedBytes.AsSpan(0, bytes.Length));
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
            else
            {
                CryptographicOperations.ZeroMemory(stackBytes[..bytes.Length]);
            }
        }
    }

    internal static StxXmlDocument LoadBoundedDomDocument(ReadOnlySpan<byte> utf8Xml, XmlSecurityLimits limits)
    {
        try
        {
            return StxXmlDocument.Parse(
                utf8Xml,
                new Utf8XmlReaderOptions
                {
                    MaxDepth = limits.MaxDepth,
                    MaxAttributes = limits.MaxAttributesPerElement,
                    MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                    SkipComments = false,
                    SkipProcessingInstructions = false,
                    SkipWhitespace = false,
                },
                limits.MaxInputBytes);
        }
        catch (XmlSecurityException) { throw; }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (InvalidOperationException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
    }

    internal static byte[] SerializeElementWithInScopeNamespaces(XmlElementView element, XmlSecurityLimits limits)
    {
        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        long maxDocumentBytes = Math.Max(limits.MaxInputBytes, limits.MaxExpandedCanonicalBytes);
        using (var writer = new Utf8XmlWriter(
            buffer,
            new XmlWriterOptions
            {
                MaxDepth = limits.MaxDepth,
                MaxNameLength = 1024,
                MaxAttributes = limits.MaxAttributesPerElement,
                MaxNamespaceDeclarations = limits.MaxNamespaceBindings,
                MaxDocumentBytes = maxDocumentBytes,
                NamespaceMode = true,
                LexicalMode = true,
            }))
        {
            element.WriteTo(writer);
            writer.Complete();
        }
        return buffer.ToArray();
    }
}
