using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Bounded, untrusted representation of a WS-Security <c>wsse:SecurityTokenReference</c> element
/// parsed from XMLDSig <c>ds:KeyInfo</c>.
/// Callers and trust policies must never treat this reference or any embedded token as a trust anchor.
/// </summary>
public sealed class XmlSecurityTokenReference
{
    /// <summary>Gets the optional <c>URI</c> attribute from a child <c>wsse:Reference</c> element.</summary>
    public string? ReferenceUri { get; }

    /// <summary>Gets the optional <c>ValueType</c> attribute from a child <c>wsse:Reference</c> element.</summary>
    public string? ReferenceValueType { get; }

    /// <summary>Gets the optional <c>ValueType</c> attribute from a child <c>wsse:KeyIdentifier</c> element.</summary>
    public string? KeyIdentifierValueType { get; }

    /// <summary>Gets the optional <c>EncodingType</c> attribute from a child <c>wsse:KeyIdentifier</c> element.</summary>
    public string? KeyIdentifierEncodingType { get; }

    /// <summary>Gets the bounded decoded bytes (when Base64-encoded) or UTF-8 bytes of a child <c>wsse:KeyIdentifier</c> element.</summary>
    public ReadOnlyMemory<byte> KeyIdentifierBytes { get; }

    /// <summary>Gets the trimmed text value of a child <c>wsse:KeyIdentifier</c> element, if present.</summary>
    public string? KeyIdentifierValue { get; }

    /// <summary>Gets whether a child <c>wsse:Embedded</c> element carrying a security token was present.</summary>
    public bool HasEmbeddedToken { get; }

    /// <summary>Gets the raw DER bytes of an embedded X.509 certificate inside <c>wsse:Embedded</c>, if present.</summary>
    public ReadOnlyMemory<byte> EmbeddedCertificateDer { get; }

    /// <summary>Gets the DER bytes of any nested <c>ds:X509Data/ds:X509Certificate</c> elements directly inside this <c>wsse:SecurityTokenReference</c>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> NestedX509CertificatesDer { get; }

    /// <summary>Gets the optional <c>wsu:Id</c> attribute on the <c>wsse:SecurityTokenReference</c> element.</summary>
    public string? TokenReferenceId { get; }

    /// <summary>Initializes a new <see cref="XmlSecurityTokenReference"/> with defensive copies of all byte buffers.</summary>
    public XmlSecurityTokenReference(
        string? referenceUri = null,
        string? referenceValueType = null,
        string? keyIdentifierValueType = null,
        string? keyIdentifierEncodingType = null,
        ReadOnlyMemory<byte> keyIdentifierBytes = default,
        string? keyIdentifierValue = null,
        bool hasEmbeddedToken = false,
        ReadOnlyMemory<byte> embeddedCertificateDer = default,
        IReadOnlyList<ReadOnlyMemory<byte>>? nestedX509CertificatesDer = null,
        string? tokenReferenceId = null)
    {
        ReferenceUri = referenceUri;
        ReferenceValueType = referenceValueType;
        KeyIdentifierValueType = keyIdentifierValueType;
        KeyIdentifierEncodingType = keyIdentifierEncodingType;
        KeyIdentifierBytes = keyIdentifierBytes.IsEmpty ? ReadOnlyMemory<byte>.Empty : keyIdentifierBytes.ToArray();
        KeyIdentifierValue = keyIdentifierValue;
        HasEmbeddedToken = hasEmbeddedToken;
        EmbeddedCertificateDer = embeddedCertificateDer.IsEmpty ? ReadOnlyMemory<byte>.Empty : embeddedCertificateDer.ToArray();
        NestedX509CertificatesDer = CopyDerList(nestedX509CertificatesDer);
        TokenReferenceId = tokenReferenceId;
    }

    private static ReadOnlyMemory<byte>[] CopyDerList(IReadOnlyList<ReadOnlyMemory<byte>>? source)
    {
        if (source is null || source.Count == 0)
            return [];

        var copy = new ReadOnlyMemory<byte>[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i].IsEmpty ? ReadOnlyMemory<byte>.Empty : source[i].ToArray();
        return copy;
    }
}

/// <summary>
/// Opt-in resolver invoked for untrusted <c>wsse:SecurityTokenReference</c> elements inside <c>ds:KeyInfo</c>.
/// Returned certificate DER payloads are treated strictly as untrusted candidate hints and must still pass
/// trust policy evaluation and cryptographic signature verification.
/// </summary>
public interface IXmlSecurityTokenReferenceResolver
{
    /// <summary>
    /// Resolves zero or more untrusted candidate certificate DER byte arrays referenced by <paramref name="reference"/>.
    /// </summary>
    IReadOnlyList<ReadOnlyMemory<byte>> ResolveCertificates(
        XmlSecurityTokenReference reference,
        ReadOnlyMemory<byte> documentUtf8,
        XmlSecurityLimits limits);
}

internal static class WsseSecurityTokenReferenceHelper
{
    internal const string WsseNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    internal const string WsuNamespace = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    internal const string Base64BinaryEncodingType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary";
    internal const string X509v3ValueType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-x509-token-profile-1.0#X509v3";
    internal const string X509SubjectKeyIdentifierValueType = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-x509-token-profile-1.0#X509SubjectKeyIdentifier";
    internal const string ThumbprintSha1ValueType = "http://docs.oasis-open.org/wss/oasis-wss-soap-message-security-1.1#ThumbprintSHA1";

    internal static ReadOnlySpan<byte> WsseNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    internal static ReadOnlySpan<byte> WsuNamespaceUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;
    internal static ReadOnlySpan<byte> Base64BinaryEncodingTypeUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary"u8;
    internal static ReadOnlySpan<byte> X509v3ValueTypeUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-x509-token-profile-1.0#X509v3"u8;

    internal static bool IsX509v3ValueType(string? valueType) =>
        string.Equals(valueType, X509v3ValueType, StringComparison.Ordinal);

    internal static bool IsX509v3ValueTypeUtf8(ReadOnlySpan<byte> valueTypeUtf8) =>
        valueTypeUtf8.SequenceEqual(X509v3ValueTypeUtf8);

    internal static bool IsSkiValueType(string? valueType) =>
        string.Equals(valueType, X509SubjectKeyIdentifierValueType, StringComparison.Ordinal);

    internal static bool IsThumbprintSha1ValueType(string? valueType) =>
        string.Equals(valueType, ThumbprintSha1ValueType, StringComparison.Ordinal);

    internal static bool IsBase64BinaryEncodingType(string? encodingType) =>
        string.Equals(encodingType, Base64BinaryEncodingType, StringComparison.Ordinal);

    internal static bool IsBase64BinaryEncodingTypeUtf8(ReadOnlySpan<byte> encodingTypeUtf8) =>
        encodingTypeUtf8.SequenceEqual(Base64BinaryEncodingTypeUtf8);

    internal static bool IsSameDocumentFragmentUri(string? uri, out string targetId)
    {
        if (!string.IsNullOrEmpty(uri) && uri.Length >= 2 && uri[0] == '#' && XmlName.IsValidNCName(uri.AsSpan(1)))
        {
            targetId = uri[1..];
            return true;
        }

        targetId = string.Empty;
        return false;
    }

    internal static bool IsSameDocumentFragmentUriUtf8(ReadOnlySpan<byte> uriUtf8) =>
        uriUtf8.Length >= 2 && uriUtf8[0] == (byte)'#' && XmlName.IsValidNCName(uriUtf8[1..]);

    internal static byte[] DecodeKeyIdentifierBytes(string trimmedValue, string? valueType, string? encodingType, int maxBytes)
    {
        if (trimmedValue.Length == 0)
            return [];

        bool isSkiOrThumbprint = IsSkiValueType(valueType) || IsThumbprintSha1ValueType(valueType);
        if (isSkiOrThumbprint && encodingType is not null && !IsBase64BinaryEncodingType(encodingType))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_ENCODING_TYPE");

        bool decodeAsBase64 = IsBase64BinaryEncodingType(encodingType) ||
            (encodingType is null && isSkiOrThumbprint);

        if (decodeAsBase64)
        {
            int decodedTotal = 0;
            return XmlKeyInfoMatcher.DecodeBoundedBase64(trimmedValue, ref decodedTotal, maxBytes);
        }

        int utf8ByteCount = Encoding.UTF8.GetByteCount(trimmedValue);
        if (utf8ByteCount > maxBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64");

        byte[] utf8 = new byte[utf8ByteCount];
        _ = Encoding.UTF8.GetBytes(trimmedValue, utf8);
        return utf8;
    }

    internal static byte[]? ResolveSameDocumentBinarySecurityTokenDer(
        ReadOnlySpan<byte> documentUtf8,
        string referenceUri,
        XmlSecurityLimits limits)
    {
        if (!IsSameDocumentFragmentUri(referenceUri, out string targetId))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");

        if (documentUtf8.IsEmpty)
            return null;

        int targetIdByteCount = Encoding.UTF8.GetByteCount(targetId);
        byte[]? rentedTargetId = targetIdByteCount > 256 ? ArrayPool<byte>.Shared.Rent(targetIdByteCount) : null;
        StackBuffer256<byte> targetIdStack = default;
        var reader = new Utf8XmlReader(documentUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        using var startTag = new Utf8XmlStartTag(
            initialByteCapacity: 512,
            initialAttributeCapacity: 8,
            zeroBuffersOnDispose: true,
            maxBytes: Math.Max(limits.MaxInputBytes, 512));
        using var certWriter = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        var seenIds = new PooledUtf8IdSet();
        Utf8XmlBase64Decoder? base64Decoder = null;
        StackBuffer512<byte> textScratchStorage = default;
        Span<byte> textScratch = textScratchStorage.AsSpan();

        int depth = 0;
        int targetBstDepth = -1;
        long workUnits = 0;
        int decodedChars = 0;
        int decodedBase64Bytes = 0;
        byte[]? matchedDer = null;

        try
        {
            Span<byte> targetIdBuf = rentedTargetId is not null
                ? rentedTargetId.AsSpan(0, targetIdByteCount)
                : targetIdStack.AsSpan(targetIdByteCount);
            _ = Encoding.UTF8.GetBytes(targetId, targetIdBuf);
            ReadOnlySpan<byte> targetIdUtf8 = targetIdBuf;
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");

                if (reader.TokenType == XmlTokenType.XmlDeclaration)
                {
                    XmlSecurityPreflight.ValidateXmlDeclarationVersion(ref reader);
                    more = reader.Read();
                    continue;
                }

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (targetBstDepth >= 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    if (!startTag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");

                    workUnits += startTag.AttributeCount;
                    if (workUnits > limits.MaxAggregateWorkUnits)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");

                    depth++;
                    if (startTag.TryGetAttributeValue([], "Id"u8, out ReadOnlySpan<byte> plainIdUtf8))
                    {
                        workUnits += 2;
                        if (workUnits > limits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");
                        if (!XmlName.IsValidNCName(plainIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                        if (!seenIds.TryAdd(plainIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                        if (seenIds.Count > limits.MaxIdsInDocument)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                    }
                    if (startTag.TryGetAttributeValue("http://www.w3.org/XML/1998/namespace"u8, "id"u8, out ReadOnlySpan<byte> xmlIdUtf8))
                    {
                        workUnits += 2;
                        if (workUnits > limits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");
                        if (!XmlName.IsValidNCName(xmlIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                        if (!seenIds.TryAdd(xmlIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                        if (seenIds.Count > limits.MaxIdsInDocument)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");
                    }
                    if (startTag.TryGetAttributeValue(WsuNamespaceUtf8, "Id"u8, out ReadOnlySpan<byte> wsuIdUtf8))
                    {
                        workUnits += 2;
                        if (workUnits > limits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");
                        if (!XmlName.IsValidNCName(wsuIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_ID");
                        if (!seenIds.TryAdd(wsuIdUtf8))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_SEC_DUPLICATE_ID");
                        if (seenIds.Count > limits.MaxIdsInDocument)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_IDS");

                        if (startTag.ElementNamespaceUriUtf8.SequenceEqual(WsseNamespaceUtf8) &&
                            startTag.ElementLocalNameUtf8.SequenceEqual("BinarySecurityToken"u8) &&
                            wsuIdUtf8.SequenceEqual(targetIdUtf8))
                        {
                            if (!startTag.TryGetAttributeValue([], "ValueType"u8, out ReadOnlySpan<byte> valueTypeUtf8) ||
                                !IsX509v3ValueTypeUtf8(valueTypeUtf8))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_VALUE_TYPE");
                            }

                            if (!startTag.TryGetAttributeValue([], "EncodingType"u8, out ReadOnlySpan<byte> encodingTypeUtf8) ||
                                !IsBase64BinaryEncodingTypeUtf8(encodingTypeUtf8))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_ENCODING_TYPE");
                            }

                            certWriter.Reset();
                            int remaining = Math.Max(0, limits.MaxDecodedBase64Bytes - decodedBase64Bytes);
                            if (base64Decoder is null)
                                base64Decoder = new Utf8XmlBase64Decoder(remaining, zeroBuffersOnDispose: true);
                            else
                                base64Decoder.Reset(remaining);
                            targetBstDepth = depth;
                        }
                    }

                    more = true;
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (targetBstDepth == depth)
                    {
                        DecodeBstChunk(ref reader, base64Decoder!, certWriter, ref decodedChars, limits.MaxDecodedCharacters, textScratch);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (targetBstDepth == depth)
                    {
                        try
                        {
                            base64Decoder!.Complete(requireNonEmpty: true);
                            byte[] decoded = certWriter.ToArray();
                            decodedBase64Bytes = checked(decodedBase64Bytes + decoded.Length);
                            matchedDer = decoded;
                        }
                        catch (FormatException ex)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
                        }
                        finally
                        {
                            certWriter.Reset();
                            targetBstDepth = -1;
                        }
                    }

                    if (depth > 0)
                    {
                        depth--;
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }

            return matchedDer;
        }
        catch (XmlSecurityException)
        {
            if (matchedDer is not null)
                CryptographicOperations.ZeroMemory(matchedDer);
            throw;
        }
        catch (NotSupportedException ex)
        {
            if (matchedDer is not null)
                CryptographicOperations.ZeroMemory(matchedDer);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            if (matchedDer is not null)
                CryptographicOperations.ZeroMemory(matchedDer);
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            if (matchedDer is not null)
                CryptographicOperations.ZeroMemory(matchedDer);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            base64Decoder?.Dispose();
            seenIds.Dispose();
            if (rentedTargetId is not null)
                ZeroingArrayPool.Return(rentedTargetId);
            else
                CryptographicOperations.ZeroMemory(targetIdStack.AsSpan(targetIdByteCount));
        }
    }

    private static void DecodeBstChunk(
        ref Utf8XmlReader reader,
        Utf8XmlBase64Decoder decoder,
        XmlPooledBufferWriter output,
        ref int totalDecodedChars,
        int maxDecodedChars,
        scoped Span<byte> textScratch)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ProcessBstBase64Chunk(reader.ValueSpan, decoder, output, ref totalDecodedChars, maxDecodedChars);
            return;
        }

        long rawLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (rawLen == 0)
            return;

        int len = checked((int)rawLen);
        byte[]? rented = len > textScratch.Length ? ArrayPool<byte>.Shared.Rent(len) : null;
        Span<byte> buf = rented is not null ? rented.AsSpan(0, len) : textScratch[..len];
        try
        {
            if (!reader.TryCopyValueTo(buf, out int written))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            ProcessBstBase64Chunk(buf[..written], decoder, output, ref totalDecodedChars, maxDecodedChars);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(textScratch[..len]);
        }
    }

    private static void ProcessBstBase64Chunk(
        scoped ReadOnlySpan<byte> chunk,
        Utf8XmlBase64Decoder decoder,
        XmlPooledBufferWriter output,
        ref int totalDecodedChars,
        int maxDecodedChars)
    {
        int charCount = XmlEncoding.CountUtf16Chars(chunk);
        if (charCount > maxDecodedChars - totalDecodedChars)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");
        totalDecodedChars += charCount;

        try
        {
            decoder.Decode(chunk, output);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64", ex);
        }
    }
}
