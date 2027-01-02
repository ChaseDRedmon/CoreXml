using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>Controls how <see cref="XmlKeyInfoMatcher"/> compares parsed <c>ds:KeyInfo</c> key material against a verified certificate or signer.</summary>
public enum XmlKeyInfoMatchMode
{
    /// <summary>Requires an exact constant-time match of the full X.509 certificate SHA-256 thumbprint (<c>ds:X509Certificate</c>).</summary>
    CertificateThumbprint = 0,

    /// <summary>Requires a constant-time match of the public key (SPKI DER) or Subject Key Identifier (SKI) across <c>ds:X509Certificate</c>, <c>ds:X509SKI</c>, <c>ds:RSAKeyValue</c>, and <c>dsig11:ECKeyValue</c>.</summary>
    PublicKey = 1,
}

/// <summary>Immutable, bounded representation of key material parsed from a <c>ds:KeyInfo</c> element.</summary>
public sealed class XmlParsedKeyInfo
{
    /// <summary>Gets the raw DER bytes of the embedded <c>ds:X509Certificate</c>, if present.</summary>
    public ReadOnlyMemory<byte> RawCertificateDer { get; }

    /// <summary>Gets the leaf-first X.509 certificate DER chain parsed from <c>ds:X509Data/ds:X509Certificate</c> elements.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> CertificateChainDer { get; }

    /// <summary>Gets the uppercase hexadecimal SHA-256 thumbprint of the embedded <c>ds:X509Certificate</c>, if present.</summary>
    public string? CertificateThumbprintSha256 { get; }

    /// <summary>Gets the ASN.1 DER SubjectPublicKeyInfo (SPKI) derived from <c>ds:X509Certificate</c>, <c>ds:RSAKeyValue</c>, or <c>dsig11:ECKeyValue</c>, if present.</summary>
    public ReadOnlyMemory<byte> SubjectPublicKeyInfo { get; }

    /// <summary>Gets the raw bytes decoded from <c>ds:X509SKI</c>, if present.</summary>
    public ReadOnlyMemory<byte> SubjectKeyIdentifier { get; }

    /// <summary>Gets the untrusted <c>ds:KeyName</c> value, if present.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the parsed untrusted <c>wsse:SecurityTokenReference</c> inside <c>ds:KeyInfo</c>, if present.</summary>
    public XmlSecurityTokenReference? SecurityTokenReference { get; }

    /// <summary>Gets whether any cryptographic key binding (<c>ds:X509Certificate</c>, <c>ds:X509SKI</c>, <c>ds:KeyValue</c>, or embedded/nested token certificate) was parsed.</summary>
    public bool HasKeyMaterial =>
        !RawCertificateDer.IsEmpty ||
        CertificateChainDer.Count > 0 ||
        !SubjectPublicKeyInfo.IsEmpty ||
        !SubjectKeyIdentifier.IsEmpty ||
        SecurityTokenReference is { HasEmbeddedToken: true } or { NestedX509CertificatesDer.Count: > 0 };

    internal XmlParsedKeyInfo(
        ReadOnlyMemory<byte> rawCertificateDer,
        string? certificateThumbprintSha256,
        ReadOnlyMemory<byte> subjectPublicKeyInfo,
        ReadOnlyMemory<byte> subjectKeyIdentifier,
        string? keyName,
        IReadOnlyList<ReadOnlyMemory<byte>>? certificateChainDer = null,
        XmlSecurityTokenReference? securityTokenReference = null)
    {
        RawCertificateDer = rawCertificateDer;
        CertificateChainDer = certificateChainDer is { Count: > 0 }
            ? certificateChainDer
            : (rawCertificateDer.IsEmpty ? [] : [rawCertificateDer]);
        CertificateThumbprintSha256 = certificateThumbprintSha256;
        SubjectPublicKeyInfo = subjectPublicKeyInfo;
        SubjectKeyIdentifier = subjectKeyIdentifier;
        KeyName = keyName;
        SecurityTokenReference = securityTokenReference;
    }
}

/// <summary>
/// Bounded, fail-closed parser and constant-time matcher for XMLDSig <c>ds:KeyInfo</c> elements
/// supporting <c>ds:X509Certificate</c>, <c>ds:X509SKI</c>, <c>ds:RSAKeyValue</c>, and <c>dsig11:ECKeyValue</c>.
/// Rejects <c>ds:RetrievalMethod</c> and conflicting key bindings fail-closed.
/// </summary>
public static class XmlKeyInfoMatcher
{
    private const int MinimumRsaKeySizeBits = 2048;

    private static ReadOnlySpan<byte> XmlDsigNamespaceUtf8 => "http://www.w3.org/2000/09/xmldsig#"u8;
    private static ReadOnlySpan<byte> XmlDsig11NamespaceUtf8 => "http://www.w3.org/2009/xmldsig11#"u8;

    private static ReadOnlySpan<byte> NistP256UriUtf8 => "urn:oid:1.2.840.10045.3.1.7"u8;
    private static ReadOnlySpan<byte> NistP384UriUtf8 => "urn:oid:1.3.132.0.34"u8;
    private static ReadOnlySpan<byte> NistP521UriUtf8 => "urn:oid:1.3.132.0.35"u8;

    /// <summary>Parses a bounded UTF-8 <c>ds:KeyInfo</c> XML element fail-closed.</summary>
    public static XmlParsedKeyInfo ParseKeyInfo(ReadOnlySpan<byte> keyInfoElementUtf8, XmlSecurityLimits? limits = null) =>
        ParseKeyInfo(keyInfoElementUtf8, limits, keyConstraints: null, providers: null);

    /// <summary>Parses a bounded UTF-8 <c>ds:KeyInfo</c> XML element fail-closed under explicit <see cref="XmlKeyConstraintPolicy"/> and optional pluggable parsers.</summary>
    public static XmlParsedKeyInfo ParseKeyInfo(
        ReadOnlySpan<byte> keyInfoElementUtf8,
        XmlSecurityLimits? limits,
        XmlKeyConstraintPolicy? keyConstraints,
        XmlCryptoProviderSet? providers = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        XmlKeyConstraintPolicy effectiveConstraints = keyConstraints ?? XmlKeyConstraintPolicy.Default;
        if (keyInfoElementUtf8.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_EMPTY");
        if (keyInfoElementUtf8.Length > effectiveLimits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        var reader = new Utf8XmlReader(keyInfoElementUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = Math.Min(effectiveLimits.MaxDepth, 32),
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        using var startTag = new Utf8XmlStartTag(
            initialByteCapacity: 512,
            initialAttributeCapacity: 8,
            zeroBuffersOnDispose: true,
            maxBytes: Math.Max(effectiveLimits.MaxInputBytes, 512));
        using var leafWriter = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        StackBuffer32<KeyInfoRole> roleStackStorage = default;
        Span<KeyInfoRole> roleStack = roleStackStorage.AsSpan();
        int roleDepth = 0;

        byte[]? certDer = null;
        byte[]? certSpki = null;
        byte[]? certSki = null;
        string? certThumbprint = null;
        List<ReadOnlyMemory<byte>>? certChainDer = null;
        int totalKeyInfoCertCount = 0;
        byte[]? skiBytes = null;
        byte[]? keyValueSpki = null;
        string? keyName = null;
        byte[]? rsaModulus = null;
        byte[]? rsaExponent = null;
        EcCurveKind ecNamedCurve = EcCurveKind.None;
        byte[]? ecPublicKeyBytes = null;
        int wsseStrCount = 0;
        int wsseStrDepth = -1;
        int wsseEmbeddedDepth = -1;
        string? strTokenReferenceId = null;
        string? strReferenceUri = null;
        string? strReferenceValueType = null;
        string? strKeyIdentifierValueType = null;
        string? strKeyIdentifierEncodingType = null;
        string? strKeyIdentifierValue = null;
        byte[]? strKeyIdentifierBytes = null;
        bool strHasReference = false;
        bool strHasKeyIdentifier = false;
        bool strHasEmbeddedToken = false;
        byte[]? strEmbeddedCertDer = null;
        List<ReadOnlyMemory<byte>>? strNestedX509CertsDer = null;
        IXmlKeyInfoParser? activeCustomParser = null;
        int customParserDepth = -1;
        int customParserStart = -1;
        bool sawRootKeyInfo = false;
        long workUnits = 0;
        int totalDecodedChars = 0;
        int totalDecodedBase64Bytes = 0;
        Utf8XmlBase64Decoder? base64Decoder = null;
        StackBuffer512<byte> textScratchStorage = default;
        Span<byte> textScratch = textScratchStorage.AsSpan();

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");

                if (reader.TokenType == XmlTokenType.XmlDeclaration)
                {
                    XmlSecurityPreflight.ValidateXmlDeclarationVersion(ref reader);
                    more = reader.Read();
                    continue;
                }

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int elemStartOffset = checked((int)reader.TokenStartIndex);
                    if (!startTag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: false))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");

                    workUnits += startTag.AttributeCount;
                    if (workUnits > effectiveLimits.MaxAggregateWorkUnits)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK");

                    KeyInfoRole parentRole = roleDepth > 0 ? roleStack[roleDepth - 1] : KeyInfoRole.None;
                    KeyInfoRole role = ClassifyRole(
                        startTag.ElementNamespaceUriUtf8,
                        startTag.ElementLocalNameUtf8,
                        parentRole,
                        roleDepth == 0);

                    if (activeCustomParser is null &&
                        providers is { KeyInfoParsers.Count: > 0 } &&
                        role == KeyInfoRole.Ignored &&
                        parentRole is KeyInfoRole.KeyInfo or KeyInfoRole.KeyValue)
                    {
                        IReadOnlyList<IXmlKeyInfoParser> parsers = providers.KeyInfoParsers;
                        for (int p = 0; p < parsers.Count; p++)
                        {
                            IXmlKeyInfoParser candidateParser = parsers[p];
                            if (candidateParser.CanParse(startTag.ElementNamespaceUriUtf8, startTag.ElementLocalNameUtf8))
                            {
                                activeCustomParser = candidateParser;
                                customParserDepth = roleDepth + 1;
                                customParserStart = elemStartOffset;
                                break;
                            }
                        }
                    }

                    if (role == KeyInfoRole.KeyInfo)
                    {
                        sawRootKeyInfo = true;
                    }
                    else if (role == KeyInfoRole.EcNamedCurve)
                    {
                        if (ecNamedCurve != EcCurveKind.None)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_DUPLICATE_EC_CURVE");
                        if (!startTag.TryGetAttributeValue([], "URI"u8, out ReadOnlySpan<byte> uriUtf8) || uriUtf8.IsEmpty)
                            ecNamedCurve = EcCurveKind.Missing;
                        else
                            ecNamedCurve = ClassifyEcCurve(uriUtf8);
                    }
                    else if (role == KeyInfoRole.WsseSecurityTokenReference)
                    {
                        wsseStrCount++;
                        if (wsseStrCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_MULTIPLE_STR");
                        wsseStrDepth = roleDepth + 1;
                        if (startTag.TryGetAttributeValue(WsseSecurityTokenReferenceHelper.WsuNamespaceUtf8, "Id"u8, out ReadOnlySpan<byte> wsuIdUtf8) && !wsuIdUtf8.IsEmpty)
                            strTokenReferenceId = Encoding.UTF8.GetString(wsuIdUtf8);
                    }
                    else if (role == KeyInfoRole.WsseReference)
                    {
                        if (strHasReference)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_STR_CHILD");
                        strHasReference = true;
                        if (startTag.TryGetAttributeValue([], "URI"u8, out ReadOnlySpan<byte> refUriUtf8) && !refUriUtf8.IsEmpty)
                            strReferenceUri = Encoding.UTF8.GetString(refUriUtf8);
                        if (startTag.TryGetAttributeValue([], "ValueType"u8, out ReadOnlySpan<byte> refVtUtf8) && !refVtUtf8.IsEmpty)
                            strReferenceValueType = Encoding.UTF8.GetString(refVtUtf8);
                    }
                    else if (role == KeyInfoRole.WsseKeyIdentifier)
                    {
                        if (strHasKeyIdentifier)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_DUPLICATE_STR_CHILD");
                        strHasKeyIdentifier = true;
                        if (startTag.TryGetAttributeValue([], "ValueType"u8, out ReadOnlySpan<byte> kiVtUtf8) && !kiVtUtf8.IsEmpty)
                            strKeyIdentifierValueType = Encoding.UTF8.GetString(kiVtUtf8);
                        if (startTag.TryGetAttributeValue([], "EncodingType"u8, out ReadOnlySpan<byte> kiEtUtf8) && !kiEtUtf8.IsEmpty)
                            strKeyIdentifierEncodingType = Encoding.UTF8.GetString(kiEtUtf8);
                    }
                    else if (role == KeyInfoRole.WsseEmbedded)
                    {
                        wsseEmbeddedDepth = roleDepth + 1;
                    }
                    else if (role == KeyInfoRole.WsseBinarySecurityToken)
                    {
                        if (!startTag.TryGetAttributeValue([], "ValueType"u8, out ReadOnlySpan<byte> bstVtUtf8) ||
                            !WsseSecurityTokenReferenceHelper.IsX509v3ValueTypeUtf8(bstVtUtf8))
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_VALUE_TYPE");
                        }
                        if (!startTag.TryGetAttributeValue([], "EncodingType"u8, out ReadOnlySpan<byte> bstEtUtf8) ||
                            !WsseSecurityTokenReferenceHelper.IsBase64BinaryEncodingTypeUtf8(bstEtUtf8))
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_STR_INVALID_ENCODING_TYPE");
                        }
                        totalKeyInfoCertCount++;
                        if (totalKeyInfoCertCount > effectiveLimits.MaxKeyInfoCertificates)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");
                    }

                    if (IsBase64LeafRole(role))
                    {
                        leafWriter.Reset();
                        int remaining = Math.Max(0, effectiveLimits.MaxDecodedBase64Bytes - totalDecodedBase64Bytes);
                        if (base64Decoder is null)
                            base64Decoder = new Utf8XmlBase64Decoder(remaining, zeroBuffersOnDispose: true);
                        else
                            base64Decoder.Reset(remaining);
                    }
                    else if (role is KeyInfoRole.KeyName or KeyInfoRole.WsseKeyIdentifier)
                    {
                        leafWriter.Reset();
                    }

                    if (roleDepth >= roleStack.Length)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DEPTH");
                    roleStack[roleDepth++] = role;
                    more = true;
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (roleDepth > 0)
                    {
                        KeyInfoRole activeRole = roleStack[roleDepth - 1];
                        if (IsBase64LeafRole(activeRole))
                        {
                            AppendLeafBase64(ref reader, base64Decoder!, leafWriter, ref totalDecodedChars, effectiveLimits.MaxDecodedCharacters, textScratch);
                        }
                        else if (activeRole is KeyInfoRole.KeyName or KeyInfoRole.WsseKeyIdentifier)
                        {
                            AppendLeafText(ref reader, leafWriter, ref totalDecodedChars, effectiveLimits.MaxDecodedCharacters, textScratch);
                        }
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (roleDepth == 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");

                    KeyInfoRole closed = roleStack[--roleDepth];
                    nsResolver.PopScope();

                    if (activeCustomParser is not null && roleDepth == customParserDepth - 1)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        IXmlKeyInfoParser parser = activeCustomParser;
                        int startOff = customParserStart;
                        activeCustomParser = null;
                        customParserDepth = -1;
                        customParserStart = -1;

                        if (!parser.TryParsePublicKeySpki(keyInfoElementUtf8[startOff..endOff], effectiveConstraints, out byte[]? customSpki) ||
                            customSpki is null ||
                            customSpki.Length == 0)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_KEY_VALUE");
                        }
                        AssignOrVerifyConsistentSpki(ref keyValueSpki, customSpki);
                        more = reader.Read();
                        continue;
                    }

                    switch (closed)
                    {
                        case KeyInfoRole.X509Certificate:
                        {
                            totalKeyInfoCertCount++;
                            if (totalKeyInfoCertCount > effectiveLimits.MaxKeyInfoCertificates)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_CERTIFICATES");

                            byte[] decoded = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            using X509Certificate2 cert = LoadCertificateFailClosed(decoded);
                            byte[] spki = cert.PublicKey.ExportSubjectPublicKeyInfo();
                            byte[] extractedSki = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(cert);
                            string thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);

                            if (wsseEmbeddedDepth >= 0)
                            {
                                strHasEmbeddedToken = true;
                                strEmbeddedCertDer ??= decoded;
                            }
                            else if (wsseStrDepth >= 0)
                            {
                                (strNestedX509CertsDer ??= []).Add(decoded);
                                if (certDer is null)
                                {
                                    certDer = decoded;
                                    certSpki = spki;
                                    certSki = extractedSki.Length > 0 ? extractedSki : null;
                                    certThumbprint = thumbprint;
                                }
                            }
                            else
                            {
                                (certChainDer ??= []).Add(decoded);
                                if (certDer is null)
                                {
                                    certDer = decoded;
                                    certSpki = spki;
                                    certSki = extractedSki.Length > 0 ? extractedSki : null;
                                    certThumbprint = thumbprint;
                                }
                            }
                            break;
                        }
                        case KeyInfoRole.WsseBinarySecurityToken:
                        {
                            byte[] decoded = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            using (LoadCertificateFailClosed(decoded)) { }
                            strHasEmbeddedToken = true;
                            strEmbeddedCertDer ??= decoded;
                            break;
                        }
                        case KeyInfoRole.WsseKeyIdentifier:
                        {
                            if (leafWriter.WrittenCount > 0)
                            {
                                string trimmed = Encoding.UTF8.GetString(leafWriter.WrittenSpan).Trim();
                                strKeyIdentifierValue = trimmed;
                                int maxKiBytes = Math.Min(effectiveLimits.MaxDecodedBase64Bytes, effectiveLimits.MaxInputBytes);
                                strKeyIdentifierBytes = WsseSecurityTokenReferenceHelper.DecodeKeyIdentifierBytes(
                                    trimmed,
                                    strKeyIdentifierValueType,
                                    strKeyIdentifierEncodingType,
                                    maxKiBytes);
                            }
                            leafWriter.Reset();
                            break;
                        }
                        case KeyInfoRole.WsseEmbedded:
                            if (roleDepth == wsseEmbeddedDepth - 1)
                                wsseEmbeddedDepth = -1;
                            break;
                        case KeyInfoRole.WsseSecurityTokenReference:
                            if (roleDepth == wsseStrDepth - 1)
                                wsseStrDepth = -1;
                            break;
                        case KeyInfoRole.X509Ski:
                        {
                            byte[] decoded = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            if (skiBytes is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_MULTIPLE_SKI");
                            skiBytes = decoded;
                            break;
                        }
                        case KeyInfoRole.KeyName:
                        {
                            if (keyName is null && leafWriter.WrittenCount > 0)
                                keyName = Encoding.UTF8.GetString(leafWriter.WrittenSpan);
                            leafWriter.Reset();
                            break;
                        }
                        case KeyInfoRole.RsaModulus:
                            if (rsaModulus is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_DUPLICATE_RSA_MODULUS");
                            rsaModulus = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.RsaExponent:
                            if (rsaExponent is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_DUPLICATE_RSA_EXPONENT");
                            rsaExponent = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.RsaKeyValue:
                        {
                            if (rsaModulus is null || rsaExponent is null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_RSA_KEY_VALUE");
                            byte[] spki = BuildRsaSpki(rsaModulus, rsaExponent, effectiveConstraints);
                            AssignOrVerifyConsistentSpki(ref keyValueSpki, spki);
                            rsaModulus = null;
                            rsaExponent = null;
                            break;
                        }
                        case KeyInfoRole.EcPublicKey:
                            if (ecPublicKeyBytes is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_DUPLICATE_EC_PUBLIC_KEY");
                            ecPublicKeyBytes = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.EcKeyValue:
                        {
                            if (ecNamedCurve is EcCurveKind.None or EcCurveKind.Missing || ecPublicKeyBytes is null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_EC_KEY_VALUE");
                            byte[] spki = BuildEcSpki(ecNamedCurve, ecPublicKeyBytes, effectiveConstraints);
                            AssignOrVerifyConsistentSpki(ref keyValueSpki, spki);
                            ecNamedCurve = EcCurveKind.None;
                            ecPublicKeyBytes = null;
                            break;
                        }
                        case KeyInfoRole.DerEncodedKeyValue:
                        {
                            byte[] decoded = CompleteBase64Leaf(base64Decoder!, leafWriter, ref totalDecodedBase64Bytes);
                            byte[] spki = ValidateDerEncodedSpki(decoded, effectiveConstraints);
                            AssignOrVerifyConsistentSpki(ref keyValueSpki, spki);
                            break;
                        }
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (NotSupportedException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            base64Decoder?.Dispose();
        }

        if (!sawRootKeyInfo)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_INVALID_ROOT");

        // Fail closed when X509Certificate conflicts with KeyValue or X509SKI.
        if (certSpki is not null && keyValueSpki is not null &&
            !CryptographicOperations.FixedTimeEquals(certSpki, keyValueSpki))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_KEYINFO_CONFLICTING_KEYS");
        }

        if (certSki is not null && skiBytes is not null &&
            !CryptographicOperations.FixedTimeEquals(certSki, skiBytes))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_KEYINFO_CONFLICTING_KEYS");
        }

        XmlSecurityTokenReference? parsedStr = null;
        if (wsseStrCount == 1 &&
            (strReferenceUri is not null ||
             strReferenceValueType is not null ||
             strKeyIdentifierValue is not null ||
             strKeyIdentifierValueType is not null ||
             strHasEmbeddedToken ||
             strNestedX509CertsDer is not null ||
             strTokenReferenceId is not null))
        {
            parsedStr = new XmlSecurityTokenReference(
                referenceUri: strReferenceUri,
                referenceValueType: strReferenceValueType,
                keyIdentifierValueType: strKeyIdentifierValueType,
                keyIdentifierEncodingType: strKeyIdentifierEncodingType,
                keyIdentifierBytes: strKeyIdentifierBytes is not null ? strKeyIdentifierBytes : ReadOnlyMemory<byte>.Empty,
                keyIdentifierValue: strKeyIdentifierValue,
                hasEmbeddedToken: strHasEmbeddedToken,
                embeddedCertificateDer: strEmbeddedCertDer is not null ? strEmbeddedCertDer : ReadOnlyMemory<byte>.Empty,
                nestedX509CertificatesDer: strNestedX509CertsDer,
                tokenReferenceId: strTokenReferenceId);
        }

        IReadOnlyList<ReadOnlyMemory<byte>> effectiveChainDer =
            certChainDer is { Count: > 0 }
                ? certChainDer
                : (strNestedX509CertsDer is { Count: > 0 }
                    ? strNestedX509CertsDer
                    : (certDer is not null ? [certDer] : []));

        byte[]? effectiveSpki = certSpki ?? keyValueSpki;
        return new XmlParsedKeyInfo(
            certDer is not null ? certDer : ReadOnlyMemory<byte>.Empty,
            certThumbprint,
            effectiveSpki is not null ? effectiveSpki : ReadOnlyMemory<byte>.Empty,
            skiBytes is not null ? skiBytes : ReadOnlyMemory<byte>.Empty,
            keyName,
            effectiveChainDer,
            parsedStr);
    }

    /// <summary>
    /// Verifies in constant time whether <paramref name="certificate"/> matches <paramref name="keyInfo"/>
    /// according to <paramref name="mode"/>.
    /// </summary>
    public static bool MatchesCertificate(
        XmlParsedKeyInfo keyInfo,
        X509Certificate2 certificate,
        XmlKeyInfoMatchMode mode = XmlKeyInfoMatchMode.PublicKey)
    {
        ArgumentNullException.ThrowIfNull(keyInfo);
        ArgumentNullException.ThrowIfNull(certificate);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (!keyInfo.HasKeyMaterial)
            return false;

        if (mode == XmlKeyInfoMatchMode.CertificateThumbprint)
        {
            if (keyInfo.RawCertificateDer.IsEmpty)
                return false;
            return CryptographicOperations.FixedTimeEquals(keyInfo.RawCertificateDer.Span, certificate.RawDataMemory.Span);
        }

        bool matchedAny = false;
        if (!keyInfo.SubjectPublicKeyInfo.IsEmpty)
        {
            StackBuffer512<byte> spkiStackStorage = default;
            Span<byte> spkiStack = spkiStackStorage.AsSpan();
            if (certificate.PublicKey.TryExportSubjectPublicKeyInfo(spkiStack, out int spkiWritten))
            {
                if (!CryptographicOperations.FixedTimeEquals(keyInfo.SubjectPublicKeyInfo.Span, spkiStack[..spkiWritten]))
                    return false;
            }
            else
            {
                byte[] certSpki = certificate.PublicKey.ExportSubjectPublicKeyInfo();
                if (!CryptographicOperations.FixedTimeEquals(keyInfo.SubjectPublicKeyInfo.Span, certSpki))
                    return false;
            }
            matchedAny = true;
        }

        if (!keyInfo.SubjectKeyIdentifier.IsEmpty)
        {
            ReadOnlySpan<byte> certSki = default;
            foreach (X509Extension ext in certificate.Extensions)
            {
                if (ext is X509SubjectKeyIdentifierExtension skiExt)
                {
                    certSki = skiExt.SubjectKeyIdentifierBytes.Span;
                    break;
                }
            }
            if (certSki.IsEmpty || !CryptographicOperations.FixedTimeEquals(keyInfo.SubjectKeyIdentifier.Span, certSki))
                return false;
            matchedAny = true;
        }

        return matchedAny;
    }

    /// <summary>
    /// Verifies in constant time whether <paramref name="signer"/> matches <paramref name="keyInfo"/>
    /// according to <paramref name="mode"/>.
    /// </summary>
    public static bool MatchesSigner(
        XmlParsedKeyInfo keyInfo,
        XmlVerifiedSigner signer,
        XmlKeyInfoMatchMode mode = XmlKeyInfoMatchMode.PublicKey)
    {
        ArgumentNullException.ThrowIfNull(keyInfo);
        ArgumentNullException.ThrowIfNull(signer);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (!keyInfo.HasKeyMaterial)
            return false;

        if (mode == XmlKeyInfoMatchMode.CertificateThumbprint)
        {
            if (string.IsNullOrEmpty(keyInfo.CertificateThumbprintSha256))
                return false;
            return FixedTimeEqualsHexThumbprint(keyInfo.CertificateThumbprintSha256, signer.ThumbprintSha256);
        }

        bool matchedAny = false;
        if (!keyInfo.SubjectPublicKeyInfo.IsEmpty)
        {
            if (signer.SubjectPublicKeyInfo.IsEmpty ||
                !CryptographicOperations.FixedTimeEquals(keyInfo.SubjectPublicKeyInfo.Span, signer.SubjectPublicKeyInfo.Span))
            {
                return false;
            }
            matchedAny = true;
        }

        if (!keyInfo.SubjectKeyIdentifier.IsEmpty)
        {
            if (signer.SubjectKeyIdentifier.IsEmpty ||
                !CryptographicOperations.FixedTimeEquals(keyInfo.SubjectKeyIdentifier.Span, signer.SubjectKeyIdentifier.Span))
            {
                return false;
            }
            matchedAny = true;
        }

        return matchedAny;
    }

    internal static bool MatchesSubjectKeyIdentifier(X509Certificate2 certificate, ReadOnlySpan<byte> expectedSki)
    {
        if (expectedSki.IsEmpty)
            return false;

        foreach (X509Extension ext in certificate.Extensions)
        {
            if (ext is X509SubjectKeyIdentifierExtension skiExt)
            {
                ReadOnlySpan<byte> actualSki = skiExt.SubjectKeyIdentifierBytes.Span;
                return !actualSki.IsEmpty && CryptographicOperations.FixedTimeEquals(expectedSki, actualSki);
            }
        }
        return false;
    }

    internal static bool MatchesSha1Thumbprint(X509Certificate2 certificate, ReadOnlySpan<byte> expectedThumbprintSha1)
    {
        if (expectedThumbprintSha1.Length != 20)
            return false;

        StackBuffer32<byte> hashStorage = default;
        Span<byte> actualHash = hashStorage.AsSpan(20);
        if (!certificate.TryGetCertHash(HashAlgorithmName.SHA1, actualHash, out int written) || written != 20)
            return false;

        return CryptographicOperations.FixedTimeEquals(expectedThumbprintSha1, actualHash);
    }

    internal static bool FixedTimeEqualsHexThumbprint(string leftHex, string rightHex)
    {
        if (leftHex.Length == 0 || (leftHex.Length & 1) != 0 || leftHex.Length != rightHex.Length)
            return false;

        int byteLen = leftHex.Length >> 1;
        if (byteLen <= 64)
        {
            StackBuffer64<byte> leftBufStorage = default;
            Span<byte> leftBuf = leftBufStorage.AsSpan(byteLen);
            StackBuffer64<byte> rightBufStorage = default;
            Span<byte> rightBuf = rightBufStorage.AsSpan(byteLen);
            if (Convert.FromHexString(leftHex.AsSpan(), leftBuf, out _, out int leftWritten) != OperationStatus.Done ||
                Convert.FromHexString(rightHex.AsSpan(), rightBuf, out _, out int rightWritten) != OperationStatus.Done ||
                leftWritten != byteLen || rightWritten != byteLen)
            {
                return false;
            }
            return CryptographicOperations.FixedTimeEquals(leftBuf, rightBuf);
        }

        byte[] rentedLeft = ArrayPool<byte>.Shared.Rent(byteLen);
        byte[]? rentedRight = null;
        try
        {
            rentedRight = ArrayPool<byte>.Shared.Rent(byteLen);
            Span<byte> leftSpan = rentedLeft.AsSpan(0, byteLen);
            Span<byte> rightSpan = rentedRight.AsSpan(0, byteLen);
            if (Convert.FromHexString(leftHex.AsSpan(), leftSpan, out _, out int leftWritten) != OperationStatus.Done ||
                Convert.FromHexString(rightHex.AsSpan(), rightSpan, out _, out int rightWritten) != OperationStatus.Done ||
                leftWritten != byteLen || rightWritten != byteLen)
            {
                return false;
            }
            return CryptographicOperations.FixedTimeEquals(leftSpan, rightSpan);
        }
        finally
        {
            try
            {
                ZeroingArrayPool.Return(rentedLeft);
            }
            finally
            {
                if (rentedRight is not null)
                    ZeroingArrayPool.Return(rentedRight);
            }
        }
    }

    private static KeyInfoRole ClassifyRole(ReadOnlySpan<byte> nsSpan, ReadOnlySpan<byte> localSpan, KeyInfoRole parentRole, bool isRoot)
    {
        if (isRoot)
        {
            if (nsSpan.SequenceEqual(XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyInfo"u8))
                return KeyInfoRole.KeyInfo;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_KEYINFO_INVALID_ROOT");
        }

        if (nsSpan.SequenceEqual(XmlDsigNamespaceUtf8))
        {
            if (localSpan.SequenceEqual("RetrievalMethod"u8))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_EXTERNAL_KEY_REF");

            return parentRole switch
            {
                KeyInfoRole.KeyInfo when localSpan.SequenceEqual("X509Data"u8) => KeyInfoRole.X509Data,
                KeyInfoRole.WsseSecurityTokenReference when localSpan.SequenceEqual("X509Data"u8) => KeyInfoRole.X509Data,
                KeyInfoRole.WsseEmbedded when localSpan.SequenceEqual("X509Data"u8) => KeyInfoRole.X509Data,
                KeyInfoRole.KeyInfo when localSpan.SequenceEqual("KeyValue"u8) => KeyInfoRole.KeyValue,
                KeyInfoRole.KeyInfo when localSpan.SequenceEqual("KeyName"u8) => KeyInfoRole.KeyName,
                KeyInfoRole.X509Data when localSpan.SequenceEqual("X509Certificate"u8) => KeyInfoRole.X509Certificate,
                KeyInfoRole.X509Data when localSpan.SequenceEqual("X509SKI"u8) => KeyInfoRole.X509Ski,
                KeyInfoRole.KeyValue when localSpan.SequenceEqual("RSAKeyValue"u8) => KeyInfoRole.RsaKeyValue,
                KeyInfoRole.RsaKeyValue when localSpan.SequenceEqual("Modulus"u8) => KeyInfoRole.RsaModulus,
                KeyInfoRole.RsaKeyValue when localSpan.SequenceEqual("Exponent"u8) => KeyInfoRole.RsaExponent,
                _ => KeyInfoRole.Ignored,
            };
        }

        if (nsSpan.SequenceEqual(WsseSecurityTokenReferenceHelper.WsseNamespaceUtf8))
        {
            return parentRole switch
            {
                KeyInfoRole.KeyInfo when localSpan.SequenceEqual("SecurityTokenReference"u8) => KeyInfoRole.WsseSecurityTokenReference,
                KeyInfoRole.WsseSecurityTokenReference when localSpan.SequenceEqual("Reference"u8) => KeyInfoRole.WsseReference,
                KeyInfoRole.WsseSecurityTokenReference when localSpan.SequenceEqual("KeyIdentifier"u8) => KeyInfoRole.WsseKeyIdentifier,
                KeyInfoRole.WsseSecurityTokenReference when localSpan.SequenceEqual("Embedded"u8) => KeyInfoRole.WsseEmbedded,
                KeyInfoRole.WsseEmbedded when localSpan.SequenceEqual("BinarySecurityToken"u8) => KeyInfoRole.WsseBinarySecurityToken,
                _ => KeyInfoRole.Ignored,
            };
        }

        if (nsSpan.SequenceEqual(XmlDsig11NamespaceUtf8))
        {
            return parentRole switch
            {
                KeyInfoRole.KeyValue when localSpan.SequenceEqual("ECKeyValue"u8) => KeyInfoRole.EcKeyValue,
                KeyInfoRole.KeyValue when localSpan.SequenceEqual("DEREncodedKeyValue"u8) => KeyInfoRole.DerEncodedKeyValue,
                KeyInfoRole.EcKeyValue when localSpan.SequenceEqual("NamedCurve"u8) => KeyInfoRole.EcNamedCurve,
                KeyInfoRole.EcKeyValue when localSpan.SequenceEqual("PublicKey"u8) => KeyInfoRole.EcPublicKey,
                _ => KeyInfoRole.Ignored,
            };
        }

        return KeyInfoRole.Ignored;
    }

    private static bool IsBase64LeafRole(KeyInfoRole role) => role is
        KeyInfoRole.X509Certificate or
        KeyInfoRole.X509Ski or
        KeyInfoRole.RsaModulus or
        KeyInfoRole.RsaExponent or
        KeyInfoRole.EcPublicKey or
        KeyInfoRole.DerEncodedKeyValue or
        KeyInfoRole.WsseBinarySecurityToken;

    private static EcCurveKind ClassifyEcCurve(ReadOnlySpan<byte> uriUtf8)
    {
        if (uriUtf8.SequenceEqual(NistP256UriUtf8)) return EcCurveKind.NistP256;
        if (uriUtf8.SequenceEqual(NistP384UriUtf8)) return EcCurveKind.NistP384;
        if (uriUtf8.SequenceEqual(NistP521UriUtf8)) return EcCurveKind.NistP521;
        return EcCurveKind.Unsupported;
    }

    private static void AppendLeafBase64(
        ref Utf8XmlReader reader,
        Utf8XmlBase64Decoder decoder,
        XmlPooledBufferWriter output,
        ref int totalDecodedChars,
        int maxDecodedChars,
        scoped Span<byte> textScratch)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ProcessLeafBase64Chunk(reader.ValueSpan, decoder, output, ref totalDecodedChars, maxDecodedChars);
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
            ProcessLeafBase64Chunk(buf[..written], decoder, output, ref totalDecodedChars, maxDecodedChars);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(textScratch[..len]);
        }
    }

    private static void ProcessLeafBase64Chunk(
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

    private static void AppendLeafText(
        ref Utf8XmlReader reader,
        XmlPooledBufferWriter output,
        ref int totalDecodedChars,
        int maxDecodedChars,
        scoped Span<byte> textScratch)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> span = reader.ValueSpan;
            int charCount = XmlEncoding.CountUtf16Chars(span);
            if (charCount > maxDecodedChars - totalDecodedChars)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");
            totalDecodedChars += charCount;
            output.Write(span);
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
            ReadOnlySpan<byte> unescaped = buf[..written];
            int charCount = XmlEncoding.CountUtf16Chars(unescaped);
            if (charCount > maxDecodedChars - totalDecodedChars)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");
            totalDecodedChars += charCount;
            output.Write(unescaped);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private static byte[] CompleteBase64Leaf(
        Utf8XmlBase64Decoder decoder,
        XmlPooledBufferWriter output,
        ref int totalDecodedBytes)
    {
        try
        {
            decoder.Complete(requireNonEmpty: true);
            byte[] decoded = output.ToArray();
            totalDecodedBytes = checked(totalDecodedBytes + decoded.Length);
            output.Reset();
            return decoded;
        }
        catch (FormatException ex)
        {
            output.Reset();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64", ex);
        }
    }

    internal static byte[] DecodeBoundedBase64(string text, ref int totalDecodedBytes, int maxDecodedBytes)
    {
        if (text.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");

        // Strip strictly XML 1.0 whitespace (SP, HT, CR, LF) in-place before decoding.
        int maxUtf8Len = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[] utf8Buf = ArrayPool<byte>.Shared.Rent(maxUtf8Len);
        try
        {
            int utf8Len = Encoding.UTF8.GetBytes(text, utf8Buf);
            int compactLen = XmlEncoding.RemoveXmlWhitespace(utf8Buf.AsSpan(0, utf8Len), utf8Buf);
            if (compactLen == 0 || (compactLen & 3) != 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");

            int padding = 0;
            if (utf8Buf[compactLen - 1] == (byte)'=') padding++;
            if (compactLen >= 2 && utf8Buf[compactLen - 2] == (byte)'=') padding++;
            int expectedLen = (compactLen / 4) * 3 - padding;
            if (expectedLen <= 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");
            if (expectedLen > maxDecodedBytes - totalDecodedBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64");

            ReadOnlySpan<byte> compactSpan = utf8Buf.AsSpan(0, compactLen);
            byte[] output = new byte[expectedLen];
            OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(
                compactSpan, output, out int consumed, out int written, isFinalBlock: true);
            if (status != OperationStatus.Done || consumed != compactLen || written != expectedLen ||
                !Utf8XmlBase64Decoder.HasCanonicalPaddingBits(compactSpan))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");

            totalDecodedBytes += written;
            return output;
        }
        finally
        {
            ZeroingArrayPool.Return(utf8Buf);
        }
    }

    private static X509Certificate2 LoadCertificateFailClosed(byte[] der)
    {
        try
        {
            return X509CertificateLoader.LoadCertificate(der);
        }
        catch (CryptographicException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_CERTIFICATE", ex);
        }
    }

    private static byte[] BuildRsaSpki(byte[] modulus, byte[] exponent, XmlKeyConstraintPolicy keyConstraints)
    {
        byte[] normalizedModulus = StripLeadingZeroBytes(modulus);
        byte[] normalizedExponent = StripLeadingZeroBytes(exponent);
        if (normalizedModulus.Length == 0 || normalizedExponent.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_RSA_KEY_VALUE");

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = normalizedModulus,
                Exponent = normalizedExponent,
            });
            if (rsa.KeySize < Math.Max(MinimumRsaKeySizeBits, keyConstraints.MinimumRsaKeySizeBits))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_KEYINFO_RSA_KEY_TOO_SMALL");
            return rsa.ExportSubjectPublicKeyInfo();
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (CryptographicException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_RSA_KEY_VALUE", ex);
        }
    }

    private static byte[] BuildEcSpki(EcCurveKind curveKind, byte[] publicKeyBytes, XmlKeyConstraintPolicy keyConstraints)
    {
        (ECCurve curve, int coordLen, XmlEcCurve ecCurve) = curveKind switch
        {
            EcCurveKind.NistP256 => (ECCurve.NamedCurves.nistP256, 32, XmlEcCurve.NistP256),
            EcCurveKind.NistP384 => (ECCurve.NamedCurves.nistP384, 48, XmlEcCurve.NistP384),
            EcCurveKind.NistP521 => (ECCurve.NamedCurves.nistP521, 66, XmlEcCurve.NistP521),
            _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_KEYINFO_UNSUPPORTED_EC_CURVE"),
        };

        if (!keyConstraints.IsEcCurveAllowed(ecCurve))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_KEYINFO_UNSUPPORTED_EC_CURVE");

        // SEC1 uncompressed point: 0x04 || X (coordLen) || Y (coordLen)
        if (publicKeyBytes.Length != 1 + (coordLen * 2) || publicKeyBytes[0] != 0x04)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_EC_KEY_VALUE");

        var parameters = new ECParameters
        {
            Curve = curve,
            Q = new ECPoint
            {
                X = publicKeyBytes.AsSpan(1, coordLen).ToArray(),
                Y = publicKeyBytes.AsSpan(1 + coordLen, coordLen).ToArray(),
            },
        };

        try
        {
            using var ecdsa = ECDsa.Create(parameters);
            return ecdsa.ExportSubjectPublicKeyInfo();
        }
        catch (CryptographicException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_EC_KEY_VALUE", ex);
        }
    }

    private static byte[] ValidateDerEncodedSpki(byte[] spkiDer, XmlKeyConstraintPolicy keyConstraints)
    {
        try
        {
            var reader = new System.Formats.Asn1.AsnReader(spkiDer, System.Formats.Asn1.AsnEncodingRules.DER);
            System.Formats.Asn1.AsnReader spkiSeq = reader.ReadSequence();
            if (reader.HasData)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");

            System.Formats.Asn1.AsnReader algSeq = spkiSeq.ReadSequence();
            string algOid = algSeq.ReadObjectIdentifier();
            string? paramOid = null;
            bool hasAlgParams = algSeq.HasData;
            if (hasAlgParams)
            {
                System.Formats.Asn1.Asn1Tag tag = algSeq.PeekTag();
                if (tag == System.Formats.Asn1.Asn1Tag.ObjectIdentifier)
                    paramOid = algSeq.ReadObjectIdentifier();
                else
                    _ = algSeq.ReadEncodedValue();
            }
            if (algSeq.HasData)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");

            byte[] keyBitString = spkiSeq.ReadBitString(out int unusedBitCount);
            if (spkiSeq.HasData)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");

            if (string.Equals(algOid, "1.2.840.113549.1.1.1", StringComparison.Ordinal))
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(spkiDer, out int read);
                if (read != spkiDer.Length)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
                if (rsa.KeySize < Math.Max(MinimumRsaKeySizeBits, keyConstraints.MinimumRsaKeySizeBits))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_KEYINFO_RSA_KEY_TOO_SMALL");
            }
            else if (string.Equals(algOid, "1.2.840.10045.2.1", StringComparison.Ordinal))
            {
                if (!keyConstraints.IsEcCurveAllowed(paramOid))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_KEYINFO_UNSUPPORTED_EC_CURVE");
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(spkiDer, out int read);
                if (read != spkiDer.Length)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
            }
            else if (TryGetMlDsaSpkiSpec(algOid, out MLDsaAlgorithm mlDsaAlg, out int expectedMlDsaKeyLen))
            {
                if (hasAlgParams || unusedBitCount != 0 || keyBitString.Length != expectedMlDsaKeyLen)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
                if (PqBclInterop.IsMlDsaSupported && !PqBclInterop.TryValidateMlDsaSpki(spkiDer, mlDsaAlg))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
            }
            else if (TryGetMlKemSpkiSpec(algOid, out MLKemAlgorithm mlKemAlg, out int expectedMlKemKeyLen))
            {
                if (hasAlgParams || unusedBitCount != 0 || keyBitString.Length != expectedMlKemKeyLen)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
                if (PqBclInterop.IsMlKemSupported && !PqBclInterop.TryValidateMlKemSpki(spkiDer, mlKemAlg))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI");
            }

            return spkiDer;
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.Formats.Asn1.AsnContentException or CryptographicException)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_KEYINFO_INVALID_DER_SPKI", ex);
        }
    }

    private static bool TryGetMlDsaSpkiSpec(string oid, out MLDsaAlgorithm algorithm, out int expectedPublicKeyBytes)
    {
        switch (oid)
        {
            case "2.16.840.1.101.3.4.3.17":
                algorithm = MLDsaAlgorithm.MLDsa44;
                expectedPublicKeyBytes = 1312;
                return true;
            case "2.16.840.1.101.3.4.3.18":
                algorithm = MLDsaAlgorithm.MLDsa65;
                expectedPublicKeyBytes = 1952;
                return true;
            case "2.16.840.1.101.3.4.3.19":
                algorithm = MLDsaAlgorithm.MLDsa87;
                expectedPublicKeyBytes = 2592;
                return true;
            default:
                algorithm = default!;
                expectedPublicKeyBytes = 0;
                return false;
        }
    }

    private static bool TryGetMlKemSpkiSpec(string oid, out MLKemAlgorithm algorithm, out int expectedPublicKeyBytes)
    {
        switch (oid)
        {
            case "2.16.840.1.101.3.4.4.1":
                algorithm = MLKemAlgorithm.MLKem512;
                expectedPublicKeyBytes = 800;
                return true;
            case "2.16.840.1.101.3.4.4.2":
                algorithm = MLKemAlgorithm.MLKem768;
                expectedPublicKeyBytes = 1184;
                return true;
            case "2.16.840.1.101.3.4.4.3":
                algorithm = MLKemAlgorithm.MLKem1024;
                expectedPublicKeyBytes = 1568;
                return true;
            default:
                algorithm = default!;
                expectedPublicKeyBytes = 0;
                return false;
        }
    }

    private static byte[] StripLeadingZeroBytes(byte[] bytes)
    {
        ReadOnlySpan<byte> trimmed = bytes.AsSpan().TrimStart((byte)0);
        return trimmed.Length == bytes.Length ? bytes : trimmed.ToArray();
    }

    private static void AssignOrVerifyConsistentSpki(ref byte[]? target, byte[] candidate)
    {
        if (target is null)
        {
            target = candidate;
            return;
        }
        if (!CryptographicOperations.FixedTimeEquals(target, candidate))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_KEYINFO_CONFLICTING_KEYS");
    }

    private enum EcCurveKind : byte
    {
        None = 0,
        Missing = 1,
        NistP256 = 2,
        NistP384 = 3,
        NistP521 = 4,
        Unsupported = 5,
    }

    private enum KeyInfoRole
    {
        None = 0,
        Ignored,
        KeyInfo,
        X509Data,
        X509Certificate,
        X509Ski,
        KeyName,
        KeyValue,
        RsaKeyValue,
        RsaModulus,
        RsaExponent,
        EcKeyValue,
        EcNamedCurve,
        EcPublicKey,
        DerEncodedKeyValue,
        WsseSecurityTokenReference,
        WsseReference,
        WsseKeyIdentifier,
        WsseEmbedded,
        WsseBinarySecurityToken,
    }
}
