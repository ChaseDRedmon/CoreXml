using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace System.Text.Xml.Cryptography;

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

    /// <summary>Gets the uppercase hexadecimal SHA-256 thumbprint of the embedded <c>ds:X509Certificate</c>, if present.</summary>
    public string? CertificateThumbprintSha256 { get; }

    /// <summary>Gets the ASN.1 DER SubjectPublicKeyInfo (SPKI) derived from <c>ds:X509Certificate</c>, <c>ds:RSAKeyValue</c>, or <c>dsig11:ECKeyValue</c>, if present.</summary>
    public ReadOnlyMemory<byte> SubjectPublicKeyInfo { get; }

    /// <summary>Gets the raw bytes decoded from <c>ds:X509SKI</c>, if present.</summary>
    public ReadOnlyMemory<byte> SubjectKeyIdentifier { get; }

    /// <summary>Gets the untrusted <c>ds:KeyName</c> value, if present.</summary>
    public string? KeyName { get; }

    /// <summary>Gets whether any cryptographic key binding (<c>ds:X509Certificate</c>, <c>ds:X509SKI</c>, or <c>ds:KeyValue</c>) was parsed.</summary>
    public bool HasKeyMaterial =>
        !RawCertificateDer.IsEmpty || !SubjectPublicKeyInfo.IsEmpty || !SubjectKeyIdentifier.IsEmpty;

    internal XmlParsedKeyInfo(
        ReadOnlyMemory<byte> rawCertificateDer,
        string? certificateThumbprintSha256,
        ReadOnlyMemory<byte> subjectPublicKeyInfo,
        ReadOnlyMemory<byte> subjectKeyIdentifier,
        string? keyName)
    {
        RawCertificateDer = rawCertificateDer;
        CertificateThumbprintSha256 = certificateThumbprintSha256;
        SubjectPublicKeyInfo = subjectPublicKeyInfo;
        SubjectKeyIdentifier = subjectKeyIdentifier;
        KeyName = keyName;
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

    private const string NistP256Uri = "urn:oid:1.2.840.10045.3.1.7";
    private const string NistP384Uri = "urn:oid:1.3.132.0.34";
    private const string NistP521Uri = "urn:oid:1.3.132.0.35";

    /// <summary>Parses a bounded UTF-8 <c>ds:KeyInfo</c> XML element fail-closed.</summary>
    public static XmlParsedKeyInfo ParseKeyInfo(ReadOnlySpan<byte> keyInfoElementUtf8, XmlSecurityLimits? limits = null)
    {
        XmlSecurityLimits effectiveLimits = limits ?? XmlSecurityLimits.Default;
        if (keyInfoElementUtf8.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_EMPTY");
        if (keyInfoElementUtf8.Length > effectiveLimits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        var reader = new Utf8XmlReader(keyInfoElementUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = Math.Min(effectiveLimits.MaxDepth, 32),
            MaxAttributes = effectiveLimits.MaxAttributesPerElement,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = false,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver(effectiveLimits.MaxNamespaceBindings);
        var roleStack = new List<KeyInfoRole>(8);
        var textBuilder = new StringBuilder();
        byte[]? certDer = null;
        byte[]? certSpki = null;
        byte[]? certSki = null;
        string? certThumbprint = null;
        byte[]? skiBytes = null;
        byte[]? keyValueSpki = null;
        string? keyName = null;
        byte[]? rsaModulus = null;
        byte[]? rsaExponent = null;
        string? ecNamedCurveUri = null;
        byte[]? ecPublicKeyBytes = null;
        bool sawRootKeyInfo = false;
        long workUnits = 0;
        int totalDecodedBase64Bytes = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    string? uriAttr = null;

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > effectiveLimits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK");

                        string aPrefix = reader.GetPrefix();
                        string aLocal = reader.GetLocalName();
                        string aVal = reader.GetString();

                        if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                        {
                            DeclareNs(nsResolver, ReadOnlySpan<char>.Empty, aVal.AsSpan(), effectiveLimits.MaxNamespaceBindings);
                        }
                        else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                        {
                            DeclareNs(nsResolver, aLocal.AsSpan(), aVal.AsSpan(), effectiveLimits.MaxNamespaceBindings);
                        }
                        else if (aPrefix.Length == 0 && string.Equals(aLocal, "URI", StringComparison.Ordinal))
                        {
                            uriAttr = aVal;
                        }
                    }

                    if (!nsResolver.TryLookupNamespace(prefix.AsSpan(), isAttribute: false, out ReadOnlySpan<byte> nsSpan))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNBOUND_PREFIX");

                    KeyInfoRole parentRole = roleStack.Count > 0 ? roleStack[^1] : KeyInfoRole.None;
                    KeyInfoRole role = ClassifyRole(nsSpan, local, parentRole, roleStack.Count == 0);

                    if (role == KeyInfoRole.KeyInfo)
                    {
                        sawRootKeyInfo = true;
                    }
                    else if (role == KeyInfoRole.EcNamedCurve)
                    {
                        if (ecNamedCurveUri is not null)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_DUPLICATE_EC_CURVE");
                        ecNamedCurveUri = uriAttr ?? string.Empty;
                    }

                    if (IsLeafRole(role))
                        textBuilder.Clear();

                    roleStack.Add(role);
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    if (roleStack.Count > 0 && IsLeafRole(roleStack[^1]))
                    {
                        string text = reader.GetString();
                        if (textBuilder.Length + text.Length > effectiveLimits.MaxDecodedCharacters)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
                        textBuilder.Append(text);
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (roleStack.Count == 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");

                    KeyInfoRole closed = roleStack[^1];
                    roleStack.RemoveAt(roleStack.Count - 1);
                    nsResolver.PopScope();

                    switch (closed)
                    {
                        case KeyInfoRole.X509Certificate:
                        {
                            byte[] decoded = DecodeBoundedBase64(textBuilder.ToString(), ref totalDecodedBase64Bytes, effectiveLimits.MaxDecodedBase64Bytes);
                            using X509Certificate2 cert = LoadCertificateFailClosed(decoded);
                            byte[] spki = cert.PublicKey.ExportSubjectPublicKeyInfo();
                            byte[] extractedSki = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(cert);
                            string thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);

                            if (certDer is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_MULTIPLE_CERTS");

                            certDer = decoded;
                            certSpki = spki;
                            certSki = extractedSki.Length > 0 ? extractedSki : null;
                            certThumbprint = thumbprint;
                            break;
                        }
                        case KeyInfoRole.X509Ski:
                        {
                            byte[] decoded = DecodeBoundedBase64(textBuilder.ToString(), ref totalDecodedBase64Bytes, effectiveLimits.MaxDecodedBase64Bytes);
                            if (skiBytes is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_MULTIPLE_SKI");
                            skiBytes = decoded;
                            break;
                        }
                        case KeyInfoRole.KeyName:
                        {
                            if (keyName is null && textBuilder.Length > 0)
                                keyName = textBuilder.ToString();
                            break;
                        }
                        case KeyInfoRole.RsaModulus:
                            if (rsaModulus is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_DUPLICATE_RSA_MODULUS");
                            rsaModulus = DecodeBoundedBase64(textBuilder.ToString(), ref totalDecodedBase64Bytes, effectiveLimits.MaxDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.RsaExponent:
                            if (rsaExponent is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_DUPLICATE_RSA_EXPONENT");
                            rsaExponent = DecodeBoundedBase64(textBuilder.ToString(), ref totalDecodedBase64Bytes, effectiveLimits.MaxDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.RsaKeyValue:
                        {
                            if (rsaModulus is null || rsaExponent is null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_RSA_KEY_VALUE");
                            byte[] spki = BuildRsaSpki(rsaModulus, rsaExponent);
                            AssignOrVerifyConsistentSpki(ref keyValueSpki, spki);
                            rsaModulus = null;
                            rsaExponent = null;
                            break;
                        }
                        case KeyInfoRole.EcPublicKey:
                            if (ecPublicKeyBytes is not null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_DUPLICATE_EC_PUBLIC_KEY");
                            ecPublicKeyBytes = DecodeBoundedBase64(textBuilder.ToString(), ref totalDecodedBase64Bytes, effectiveLimits.MaxDecodedBase64Bytes);
                            break;
                        case KeyInfoRole.EcKeyValue:
                        {
                            if (string.IsNullOrEmpty(ecNamedCurveUri) || ecPublicKeyBytes is null)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_EC_KEY_VALUE");
                            byte[] spki = BuildEcSpki(ecNamedCurveUri, ecPublicKeyBytes);
                            AssignOrVerifyConsistentSpki(ref keyValueSpki, spki);
                            ecNamedCurveUri = null;
                            ecPublicKeyBytes = null;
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw XmlSecurityException.FromProcessingException(ex);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (!sawRootKeyInfo)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_INVALID_ROOT");

        // Fail closed when X509Certificate conflicts with KeyValue or X509SKI.
        if (certSpki is not null && keyValueSpki is not null &&
            !CryptographicOperations.FixedTimeEquals(certSpki, keyValueSpki))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_KEYINFO_CONFLICTING_KEYS");
        }

        if (certSki is not null && skiBytes is not null &&
            !CryptographicOperations.FixedTimeEquals(certSki, skiBytes))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_KEYINFO_CONFLICTING_KEYS");
        }

        byte[]? effectiveSpki = certSpki ?? keyValueSpki;
        return new XmlParsedKeyInfo(
            certDer is not null ? certDer : ReadOnlyMemory<byte>.Empty,
            certThumbprint,
            effectiveSpki is not null ? effectiveSpki : ReadOnlyMemory<byte>.Empty,
            skiBytes is not null ? skiBytes : ReadOnlyMemory<byte>.Empty,
            keyName);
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
            byte[] certSpki = certificate.PublicKey.ExportSubjectPublicKeyInfo();
            if (!CryptographicOperations.FixedTimeEquals(keyInfo.SubjectPublicKeyInfo.Span, certSpki))
                return false;
            matchedAny = true;
        }

        if (!keyInfo.SubjectKeyIdentifier.IsEmpty)
        {
            byte[] certSki = XmlVerifiedSigner.ExtractSubjectKeyIdentifier(certificate);
            if (certSki.Length == 0 || !CryptographicOperations.FixedTimeEquals(keyInfo.SubjectKeyIdentifier.Span, certSki))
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

    internal static bool FixedTimeEqualsHexThumbprint(string leftHex, string rightHex)
    {
        if (leftHex.Length == 0 || (leftHex.Length & 1) != 0 || leftHex.Length != rightHex.Length)
            return false;

        int byteLen = leftHex.Length >> 1;
        if (byteLen <= 64)
        {
            Span<byte> leftBuf = stackalloc byte[byteLen];
            Span<byte> rightBuf = stackalloc byte[byteLen];
            if (Convert.FromHexString(leftHex.AsSpan(), leftBuf, out _, out int leftWritten) != OperationStatus.Done ||
                Convert.FromHexString(rightHex.AsSpan(), rightBuf, out _, out int rightWritten) != OperationStatus.Done ||
                leftWritten != byteLen || rightWritten != byteLen)
            {
                return false;
            }
            return CryptographicOperations.FixedTimeEquals(leftBuf, rightBuf);
        }

        byte[] rentedLeft = ArrayPool<byte>.Shared.Rent(byteLen);
        byte[] rentedRight = ArrayPool<byte>.Shared.Rent(byteLen);
        try
        {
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
            CryptographicOperations.ZeroMemory(rentedLeft.AsSpan(0, byteLen));
            CryptographicOperations.ZeroMemory(rentedRight.AsSpan(0, byteLen));
            ArrayPool<byte>.Shared.Return(rentedLeft);
            ArrayPool<byte>.Shared.Return(rentedRight);
        }
    }

    private static KeyInfoRole ClassifyRole(ReadOnlySpan<byte> nsSpan, string local, KeyInfoRole parentRole, bool isRoot)
    {
        if (isRoot)
        {
            if (nsSpan.SequenceEqual(XmlDsigNamespaceUtf8) && string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                return KeyInfoRole.KeyInfo;
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_KEYINFO_INVALID_ROOT");
        }

        if (nsSpan.SequenceEqual(XmlDsigNamespaceUtf8))
        {
            if (string.Equals(local, "RetrievalMethod", StringComparison.Ordinal))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_EXTERNAL_KEY_REF");

            return (parentRole, local) switch
            {
                (KeyInfoRole.KeyInfo, "X509Data") => KeyInfoRole.X509Data,
                (KeyInfoRole.KeyInfo, "KeyValue") => KeyInfoRole.KeyValue,
                (KeyInfoRole.KeyInfo, "KeyName") => KeyInfoRole.KeyName,
                (KeyInfoRole.X509Data, "X509Certificate") => KeyInfoRole.X509Certificate,
                (KeyInfoRole.X509Data, "X509SKI") => KeyInfoRole.X509Ski,
                (KeyInfoRole.KeyValue, "RSAKeyValue") => KeyInfoRole.RsaKeyValue,
                (KeyInfoRole.RsaKeyValue, "Modulus") => KeyInfoRole.RsaModulus,
                (KeyInfoRole.RsaKeyValue, "Exponent") => KeyInfoRole.RsaExponent,
                _ => KeyInfoRole.Ignored,
            };
        }

        if (nsSpan.SequenceEqual(XmlDsig11NamespaceUtf8))
        {
            return (parentRole, local) switch
            {
                (KeyInfoRole.KeyValue, "ECKeyValue") => KeyInfoRole.EcKeyValue,
                (KeyInfoRole.EcKeyValue, "NamedCurve") => KeyInfoRole.EcNamedCurve,
                (KeyInfoRole.EcKeyValue, "PublicKey") => KeyInfoRole.EcPublicKey,
                _ => KeyInfoRole.Ignored,
            };
        }

        return KeyInfoRole.Ignored;
    }

    private static bool IsLeafRole(KeyInfoRole role) => role is
        KeyInfoRole.X509Certificate or
        KeyInfoRole.X509Ski or
        KeyInfoRole.KeyName or
        KeyInfoRole.RsaModulus or
        KeyInfoRole.RsaExponent or
        KeyInfoRole.EcPublicKey;

    private static void DeclareNs(Utf8XmlNamespaceResolver resolver, ReadOnlySpan<char> prefix, ReadOnlySpan<char> uri, int maxBindings)
    {
        if (resolver.BindingCount >= maxBindings)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES");
        try
        {
            resolver.Declare(prefix, uri);
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_NAMESPACE_DECL", ex);
        }
    }

    internal static byte[] DecodeBoundedBase64(string text, ref int totalDecodedBytes, int maxDecodedBytes)
    {
        if (text.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        // Strip strictly XML 1.0 whitespace (SP, HT, CR, LF) in-place before decoding.
        int maxUtf8Len = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[] utf8Buf = ArrayPool<byte>.Shared.Rent(maxUtf8Len);
        int utf8Len = 0;
        try
        {
            utf8Len = Encoding.UTF8.GetBytes(text, utf8Buf);
            int compactLen = XmlEncoding.RemoveXmlWhitespace(utf8Buf.AsSpan(0, utf8Len), utf8Buf);
            if (compactLen == 0 || (compactLen & 3) != 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

            int padding = 0;
            if (utf8Buf[compactLen - 1] == (byte)'=') padding++;
            if (compactLen >= 2 && utf8Buf[compactLen - 2] == (byte)'=') padding++;
            int expectedLen = (compactLen / 4) * 3 - padding;
            if (expectedLen <= 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
            if (expectedLen > maxDecodedBytes - totalDecodedBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64");

            byte[] output = new byte[expectedLen];
            OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(
                utf8Buf.AsSpan(0, compactLen), output, out int consumed, out int written, isFinalBlock: true);
            if (status != OperationStatus.Done || consumed != compactLen || written != expectedLen)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

            totalDecodedBytes += written;
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8Buf.AsSpan(0, utf8Len));
            ArrayPool<byte>.Shared.Return(utf8Buf);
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_CERTIFICATE", ex);
        }
    }

    private static byte[] BuildRsaSpki(byte[] modulus, byte[] exponent)
    {
        byte[] normalizedModulus = StripLeadingZeroBytes(modulus);
        byte[] normalizedExponent = StripLeadingZeroBytes(exponent);
        if (normalizedModulus.Length == 0 || normalizedExponent.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_RSA_KEY_VALUE");

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = normalizedModulus,
                Exponent = normalizedExponent,
            });
            if (rsa.KeySize < MinimumRsaKeySizeBits)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_KEYINFO_RSA_KEY_TOO_SMALL");
            return rsa.ExportSubjectPublicKeyInfo();
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (CryptographicException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_RSA_KEY_VALUE", ex);
        }
    }

    private static byte[] BuildEcSpki(string namedCurveUri, byte[] publicKeyBytes)
    {
        (ECCurve curve, int coordLen) = namedCurveUri switch
        {
            NistP256Uri => (ECCurve.NamedCurves.nistP256, 32),
            NistP384Uri => (ECCurve.NamedCurves.nistP384, 48),
            NistP521Uri => (ECCurve.NamedCurves.nistP521, 66),
            _ => throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_KEYINFO_UNSUPPORTED_EC_CURVE"),
        };

        // SEC1 uncompressed point: 0x04 || X (coordLen) || Y (coordLen)
        if (publicKeyBytes.Length != 1 + (coordLen * 2) || publicKeyBytes[0] != 0x04)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_EC_KEY_VALUE");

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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_KEYINFO_INVALID_EC_KEY_VALUE", ex);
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_KEYINFO_CONFLICTING_KEYS");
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
    }
}
