using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography.Legacy;

/// <summary>
/// Legacy XMLDSig <c>RSA-SHA1</c> signature provider backed exclusively by BCL <see cref="RSA"/>.
/// Quarantined inside <c>CoreXml.Cryptography.Legacy</c>; tagged <see cref="XmlAlgorithmSecurityTier.LegacyCompat"/>.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted legacy RSA-SHA1 signature provider quarantined for explicit partner interoperability.")]
public sealed class XmlLegacyRsaSha1SignatureProvider : IXmlSignatureAlgorithmProvider
{
    private readonly ImmutableArray<XmlAlgorithmUri> _supported =
        [new XmlAlgorithmUri(XmlLegacyAlgorithmUris.RsaSha1, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Evicted)];

    private readonly int _minimumRsaKeySizeBits;

    /// <summary>Gets a singleton <c>RSA-SHA1</c> provider enforcing a minimum 2048-bit RSA key floor.</summary>
    public static XmlLegacyRsaSha1SignatureProvider Default { get; } = new(2048);

    /// <summary>Initializes a new <see cref="XmlLegacyRsaSha1SignatureProvider"/> with the specified minimum RSA key size (default 2048).</summary>
    public XmlLegacyRsaSha1SignatureProvider(int minimumRsaKeySizeBits = 2048)
    {
        if (minimumRsaKeySizeBits < 1024)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 1024 bits.");
        _minimumRsaKeySizeBits = minimumRsaKeySizeBits;
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        string.Equals(algorithmUri, XmlLegacyAlgorithmUris.RsaSha1, StringComparison.Ordinal);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);

    /// <inheritdoc/>
    public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints) =>
        Supports(algorithmUri) &&
        signatureByteLength >= ((Math.Max(_minimumRsaKeySizeBits, keyConstraints.MinimumRsaKeySizeBits) + 7) >> 3) &&
        signatureByteLength <= 2048;

    /// <inheritdoc/>
    public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (!Supports(algorithmUri))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG", "Unsupported legacy signature algorithm URI.");
        if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.RsaSha256))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with PKCS#1 v1.5 RSA signing.");
        int minBits = Math.Max(_minimumRsaKeySizeBits, keyConstraints.MinimumRsaKeySizeBits);
        RSA? rsa = AcquireRsaPrivateKey(credentials, out bool dispose) ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "RSA signing key is unavailable.");
        try
        {
            if (rsa.KeySize < minBits)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL", "RSA key size is below the required minimum.");
        }
        finally
        {
            if (dispose)
                rsa.Dispose();
        }
    }

    /// <inheritdoc/>
    public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!Supports(algorithmUri))
            return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
        if (!XmlSignatureCrypto.IsCertificateKeyCompatible(certificate, XmlSignatureAlgorithm.RsaSha256))
            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
        int minBits = Math.Max(_minimumRsaKeySizeBits, keyConstraints.MinimumRsaKeySizeBits);
        using RSA? rsa = certificate.GetRSAPublicKey();
        if (rsa is null)
            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
        if (rsa.KeySize < minBits)
            return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
        return XmlTrustDecision.Trusted(CreateVerifiedSigner(certificate));
    }

    /// <inheritdoc/>
    public byte[] Sign(
        ReadOnlySpan<byte> canonicalSignedInfo,
        string algorithmUri,
        XmlSigningCredentials credentials,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (!Supports(algorithmUri))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG", "Unsupported legacy signature algorithm URI.");
        if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.RsaSha256))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with PKCS#1 v1.5 RSA signing.");
        RSA? rsa = AcquireRsaPrivateKey(credentials, out bool dispose) ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "RSA signing key is unavailable.");
        try
        {
            if (rsa.KeySize < _minimumRsaKeySizeBits)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL", "RSA key size is below the required minimum.");
            return rsa.SignData(canonicalSignedInfo, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
        }
        finally
        {
            if (dispose)
                rsa.Dispose();
        }
    }

    /// <inheritdoc/>
    public bool Verify(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        string algorithmUri,
        X509Certificate2 signerCertificate,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);
        if (!Supports(algorithmUri))
            return false;
        if (!XmlSignatureCrypto.IsCertificateKeyCompatible(signerCertificate, XmlSignatureAlgorithm.RsaSha256))
            return false;
        using RSA? rsa = signerCertificate.GetRSAPublicKey();
        if (rsa is null || rsa.KeySize < _minimumRsaKeySizeBits)
            return false;
        if (signatureBytes.Length != (rsa.KeySize + 7) >> 3)
            return false;
        return rsa.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
    }

    internal static XmlVerifiedSigner CreateVerifiedSigner(X509Certificate2 certificate) =>
        new(
            certificate.Subject,
            certificate.GetCertHashString(HashAlgorithmName.SHA256),
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            subjectPublicKeyInfo: certificate.PublicKey.ExportSubjectPublicKeyInfo());

    private static RSA? AcquireRsaPrivateKey(XmlSigningCredentials credentials, out bool shouldDispose)
    {
        if (credentials.RsaPrivateKey is not null)
        {
            shouldDispose = false;
            return credentials.RsaPrivateKey;
        }
        if (credentials.Certificate is not null)
        {
            RSA? rsa = credentials.Certificate.GetRSAPrivateKey();
            if (rsa is not null)
            {
                shouldDispose = true;
                return rsa;
            }
        }
        shouldDispose = false;
        return null;
    }
}

/// <summary>
/// Pre-mirrored Stage-2 classical XMLDSig provider (<c>RSA-SHA256</c> with <c>RSA &gt;= 2048</c> and <c>ECDSA-SHA256</c> with NIST <c>P-256</c>)
/// establishing the rolling eviction contract ahead of the <c>2.0</c> major release.
/// Tagged <see cref="XmlAlgorithmSecurityTier.LegacyCompat"/> and <see cref="XmlCryptoLifecycleStage.Deprecated"/>.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror provider for Stage-2 RSA-2048/P-256 signatures.")]
public sealed class XmlStage2ClassicalSignatureProvider : IXmlSignatureAlgorithmProvider
{
    private readonly ImmutableArray<XmlAlgorithmUri> _supported =
    [
        new XmlAlgorithmUri(XmlLegacyAlgorithmUris.Stage2RsaSha256, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Deprecated),
        new XmlAlgorithmUri(XmlLegacyAlgorithmUris.Stage2EcdsaSha256, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Deprecated),
    ];

    /// <summary>Gets the singleton Stage-2 classical mirror signature provider.</summary>
    public static XmlStage2ClassicalSignatureProvider Instance { get; } = new();

    private XmlStage2ClassicalSignatureProvider()
    {
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal) ||
        string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);

    /// <inheritdoc/>
    public bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints)
    {
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal))
        {
            int minBytes = (Math.Max(2048, keyConstraints.MinimumRsaKeySizeBits) + 7) >> 3;
            return signatureByteLength >= minBytes && signatureByteLength <= 2048;
        }
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal))
            return keyConstraints.IsEcCurveAllowed(ECCurve.NamedCurves.nistP256.Oid.Value) && signatureByteLength == 64;
        return false;
    }

    /// <inheritdoc/>
    public void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal))
        {
            if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.RsaSha256))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with PKCS#1 v1.5 RSA signing.");
            using RSA? owned = credentials.RsaPrivateKey is null ? credentials.Certificate?.GetRSAPrivateKey() : null;
            RSA rsa = credentials.RsaPrivateKey ?? owned ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "RSA signing key is unavailable.");
            int minBits = Math.Max(2048, keyConstraints.MinimumRsaKeySizeBits);
            if (rsa.KeySize < minBits)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL", "RSA key size is below the required minimum.");
            return;
        }
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal))
        {
            if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.EcdsaSha256))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with ECDSA signing.");
            using ECDsa? owned = credentials.EcdsaPrivateKey is null ? credentials.Certificate?.GetECDsaPrivateKey() : null;
            ECDsa ec = credentials.EcdsaPrivateKey ?? owned ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "ECDSA signing key is unavailable.");
            if (!IsNistP256(ec, out string? curveOid))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH", "Expected NIST P-256 ECDSA key.");
            if (!keyConstraints.IsEcCurveAllowed(curveOid))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH", "ECDSA curve is disallowed by key constraints.");
            return;
        }
        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG", "Unsupported Stage-2 signature algorithm URI.");
    }

    /// <inheritdoc/>
    public XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal))
        {
            if (!XmlSignatureCrypto.IsCertificateKeyCompatible(certificate, XmlSignatureAlgorithm.RsaSha256))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            using RSA? rsa = certificate.GetRSAPublicKey();
            if (rsa is null)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            int minBits = Math.Max(2048, keyConstraints.MinimumRsaKeySizeBits);
            if (rsa.KeySize < minBits)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
            return XmlTrustDecision.Trusted(XmlLegacyRsaSha1SignatureProvider.CreateVerifiedSigner(certificate));
        }
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal))
        {
            if (!XmlSignatureCrypto.IsCertificateKeyCompatible(certificate, XmlSignatureAlgorithm.EcdsaSha256))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            using ECDsa? ec = certificate.GetECDsaPublicKey();
            if (ec is null)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (!IsNistP256(ec, out string? curveOid) || !keyConstraints.IsEcCurveAllowed(curveOid))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_CURVE_MISMATCH");
            return XmlTrustDecision.Trusted(XmlLegacyRsaSha1SignatureProvider.CreateVerifiedSigner(certificate));
        }
        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }

    /// <inheritdoc/>
    public byte[] Sign(
        ReadOnlySpan<byte> canonicalSignedInfo,
        string algorithmUri,
        XmlSigningCredentials credentials,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal))
        {
            if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.RsaSha256))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with PKCS#1 v1.5 RSA signing.");
            using RSA? owned = credentials.RsaPrivateKey is null ? credentials.Certificate?.GetRSAPrivateKey() : null;
            RSA rsa = credentials.RsaPrivateKey ?? owned ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "RSA signing key is unavailable.");
            if (rsa.KeySize < 2048)
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL", "RSA key size is below 2048 bits.");
            return rsa.SignData(canonicalSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal))
        {
            if (credentials.Certificate is not null && !XmlSignatureCrypto.IsCertificateKeyCompatible(credentials.Certificate, XmlSignatureAlgorithm.EcdsaSha256))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_TYPE_MISMATCH", "Certificate public key OID is incompatible with ECDSA signing.");
            using ECDsa? owned = credentials.EcdsaPrivateKey is null ? credentials.Certificate?.GetECDsaPrivateKey() : null;
            ECDsa ec = credentials.EcdsaPrivateKey ?? owned ?? throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_SIGNING_KEY_UNAVAILABLE", "ECDSA signing key is unavailable.");
            if (!IsNistP256(ec, out _))
                throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH", "Expected NIST P-256 ECDSA key.");
            return ec.SignData(canonicalSignedInfo, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_SIGNATURE_ALG", "Unsupported Stage-2 signature algorithm URI.");
    }

    /// <inheritdoc/>
    public bool Verify(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        string algorithmUri,
        X509Certificate2 signerCertificate,
        XmlSignatureMethodParameters? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(signerCertificate);
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2RsaSha256, StringComparison.Ordinal))
        {
            if (!XmlSignatureCrypto.IsCertificateKeyCompatible(signerCertificate, XmlSignatureAlgorithm.RsaSha256))
                return false;
            using RSA? rsa = signerCertificate.GetRSAPublicKey();
            if (rsa is null || rsa.KeySize < 2048 || signatureBytes.Length != (rsa.KeySize + 7) >> 3)
                return false;
            return rsa.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        if (string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2EcdsaSha256, StringComparison.Ordinal))
        {
            if (!XmlSignatureCrypto.IsCertificateKeyCompatible(signerCertificate, XmlSignatureAlgorithm.EcdsaSha256))
                return false;
            using ECDsa? ec = signerCertificate.GetECDsaPublicKey();
            if (ec is null || !IsNistP256(ec, out _) || signatureBytes.Length != 64)
                return false;
            return ec.VerifyData(canonicalSignedInfo, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        return false;
    }

    private static bool IsNistP256(ECDsa ec, out string? curveOid)
    {
        if (ec.KeySize != 256)
        {
            curveOid = null;
            return false;
        }
        try
        {
            ECParameters parameters = ec.ExportParameters(includePrivateParameters: false);
            curveOid = parameters.Curve.IsNamed ? parameters.Curve.Oid?.Value : null;
            return string.Equals(curveOid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal);
        }
        catch (CryptographicException)
        {
            curveOid = null;
            return false;
        }
    }
}
