using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace System.Text.Xml.Cryptography;

/// <summary>Immutable, non-sensitive summary of a verified XML signer.</summary>
public sealed class XmlVerifiedSigner
{
    /// <summary>Gets the optional caller-assigned key identifier.</summary>
    public string? KeyId { get; }

    /// <summary>Gets the X.509 subject distinguished name.</summary>
    public string Subject { get; }

    /// <summary>Gets the uppercase hexadecimal SHA-256 thumbprint of the trusted certificate.</summary>
    public string ThumbprintSha256 { get; }

    /// <summary>Gets the certificate validity start timestamp in UTC.</summary>
    public DateTimeOffset NotBeforeUtc { get; }

    /// <summary>Gets the certificate validity end timestamp in UTC.</summary>
    public DateTimeOffset NotAfterUtc { get; }

    /// <summary>Gets the ASN.1 DER-encoded SubjectPublicKeyInfo (SPKI) bytes of the verified signer's public key, if available.</summary>
    public ReadOnlyMemory<byte> SubjectPublicKeyInfo { get; }

    /// <summary>Gets the X.509 Subject Key Identifier (SKI) extension bytes of the verified signer's certificate, if present.</summary>
    public ReadOnlyMemory<byte> SubjectKeyIdentifier { get; }

    /// <summary>Initializes a new <see cref="XmlVerifiedSigner"/> summary.</summary>
    public XmlVerifiedSigner(
        string subject,
        string thumbprintSha256,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notAfterUtc,
        string? keyId = null)
        : this(subject, thumbprintSha256, notBeforeUtc, notAfterUtc, keyId, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty)
    {
    }

    /// <summary>Initializes a new <see cref="XmlVerifiedSigner"/> summary with public key and Subject Key Identifier metadata.</summary>
    public XmlVerifiedSigner(
        string subject,
        string thumbprintSha256,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notAfterUtc,
        string? keyId,
        ReadOnlyMemory<byte> subjectPublicKeyInfo,
        ReadOnlyMemory<byte> subjectKeyIdentifier)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprintSha256);
        Subject = subject;
        ThumbprintSha256 = thumbprintSha256;
        NotBeforeUtc = notBeforeUtc;
        NotAfterUtc = notAfterUtc;
        KeyId = keyId;
        SubjectPublicKeyInfo = subjectPublicKeyInfo.IsEmpty ? ReadOnlyMemory<byte>.Empty : subjectPublicKeyInfo.ToArray();
        SubjectKeyIdentifier = subjectKeyIdentifier.IsEmpty ? ReadOnlyMemory<byte>.Empty : subjectKeyIdentifier.ToArray();
    }

    internal static XmlVerifiedSigner FromCertificate(X509Certificate2 certificate, string? keyId = null)
    {
        byte[] spki = certificate.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] ski = ExtractSubjectKeyIdentifier(certificate);
        return new(
            certificate.Subject,
            certificate.GetCertHashString(HashAlgorithmName.SHA256),
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            keyId,
            spki,
            ski);
    }

    internal static byte[] ExtractSubjectKeyIdentifier(X509Certificate2 certificate)
    {
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509SubjectKeyIdentifierExtension skiExt)
                return skiExt.SubjectKeyIdentifierBytes.ToArray();
        }
        return [];
    }
}

/// <summary>
/// Untrusted signer hint extracted from message <c>ds:KeyInfo</c>.
/// Trust policies must never treat this hint as authoritative without validating against caller-supplied trust anchors.
/// </summary>
public sealed class XmlSignerHint
{
    /// <summary>Gets an empty untrusted hint (no <c>ds:KeyInfo</c> supplied).</summary>
    public static XmlSignerHint Empty { get; } = new(ReadOnlyMemory<byte>.Empty, null);

    /// <summary>Gets the raw DER bytes declared in <c>ds:X509Certificate</c>, if present.</summary>
    public ReadOnlyMemory<byte> RawCertificateDer { get; }

    /// <summary>Gets the untrusted <c>ds:KeyName</c> string, if present.</summary>
    public string? KeyName { get; }

    /// <summary>Gets whether any hint data was supplied.</summary>
    public bool IsEmpty => RawCertificateDer.IsEmpty && string.IsNullOrEmpty(KeyName);

    /// <summary>Initializes a new untrusted signer hint with a defensive copy of any certificate DER bytes.</summary>
    public XmlSignerHint(ReadOnlyMemory<byte> rawCertificateDer, string? keyName = null)
    {
        RawCertificateDer = rawCertificateDer.IsEmpty ? ReadOnlyMemory<byte>.Empty : rawCertificateDer.ToArray();
        KeyName = keyName;
    }
}

/// <summary>Result of evaluating a caller-supplied signer trust policy.</summary>
public sealed class XmlTrustDecision
{
    /// <summary>Gets whether the signer satisfied the trust policy.</summary>
    public bool IsTrusted { get; }

    /// <summary>Gets a constant internal diagnostic code describing the trust outcome.</summary>
    public string DiagnosticCode { get; }

    /// <summary>Gets the verified signer metadata when <see cref="IsTrusted"/> is <see langword="true"/>.</summary>
    public XmlVerifiedSigner? Signer { get; }

    private XmlTrustDecision(bool isTrusted, string diagnosticCode, XmlVerifiedSigner? signer)
    {
        IsTrusted = isTrusted;
        DiagnosticCode = diagnosticCode;
        Signer = signer;
    }

    /// <summary>Creates a trusted decision.</summary>
    public static XmlTrustDecision Trusted(XmlVerifiedSigner signer, string diagnosticCode = "STX_TRUST_OK")
    {
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticCode);
        return new(true, diagnosticCode, signer);
    }

    /// <summary>Creates an untrusted decision with a constant diagnostic code.</summary>
    public static XmlTrustDecision Untrusted(string diagnosticCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticCode);
        return new(false, diagnosticCode, null);
    }
}

/// <summary>Caller-supplied trust policy separating cryptographic verification from signer trust and key rotation.</summary>
public interface IXmlSignerTrustPolicy
{
    /// <summary>Returns caller-trusted candidate certificates matching an untrusted message hint (without trusting unpinned certificates).</summary>
    IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint);

    /// <summary>Evaluates whether a cryptographically verified certificate satisfies trust, rotation, validity window, and key-usage rules.</summary>
    XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits);
}

/// <summary>
/// Trust policy pinned to an explicit, caller-owned set of X.509 certificates supporting seamless key rotation.
/// Certificates are borrowed and never disposed by this policy.
/// </summary>
public sealed class PinnedCertificateTrustPolicy : IXmlSignerTrustPolicy
{
    private readonly ImmutableArray<X509Certificate2> _trustedCertificates;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _clockSkew;
    private readonly bool _enforceValidityWindow;
    private readonly bool _requireDigitalSignatureKeyUsage;

    /// <summary>Gets the caller-configured trusted certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> TrustedCertificates => _trustedCertificates;

    /// <summary>Gets the configured clock skew tolerance.</summary>
    public TimeSpan ClockSkew => _clockSkew;

    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromHours(24);

    /// <summary>Initializes a pinned-certificate trust policy supporting one or more active/rotated certificates.</summary>
    public PinnedCertificateTrustPolicy(
        IEnumerable<X509Certificate2> trustedCertificates,
        TimeProvider? timeProvider = null,
        TimeSpan? clockSkew = null,
        bool enforceValidityWindow = true,
        bool requireDigitalSignatureKeyUsage = false)
    {
        ArgumentNullException.ThrowIfNull(trustedCertificates);
        TimeSpan skew = clockSkew ?? TimeSpan.Zero;
        if (skew < TimeSpan.Zero || skew > MaxClockSkew)
            throw new ArgumentOutOfRangeException(nameof(clockSkew), "Clock skew must be between TimeSpan.Zero and 24 hours.");

        var builder = ImmutableArray.CreateBuilder<X509Certificate2>();
        foreach (X509Certificate2 cert in trustedCertificates)
        {
            if (cert is null)
                throw new ArgumentException("Trusted certificates cannot contain null entries.", nameof(trustedCertificates));
            builder.Add(cert);
        }
        if (builder.Count == 0)
            throw new ArgumentException("At least one trusted certificate is required.", nameof(trustedCertificates));

        _trustedCertificates = builder.ToImmutable();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _clockSkew = skew;
        _enforceValidityWindow = enforceValidityWindow;
        _requireDigitalSignatureKeyUsage = requireDigitalSignatureKeyUsage;
    }

    /// <inheritdoc/>
    public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint)
    {
        ArgumentNullException.ThrowIfNull(untrustedHint);
        if (untrustedHint.RawCertificateDer.IsEmpty)
            return _trustedCertificates;

        ReadOnlySpan<byte> hintedDer = untrustedHint.RawCertificateDer.Span;
        for (int i = 0; i < _trustedCertificates.Length; i++)
        {
            X509Certificate2 candidate = _trustedCertificates[i];
            if (CryptographicOperations.FixedTimeEquals(candidate.RawDataMemory.Span, hintedDer))
                return [candidate];
        }

        // Untrusted KeyInfo certificate did not match any pinned anchor.
        return [];
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
    {
        ArgumentNullException.ThrowIfNull(verifiedCertificate);
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");

        X509Certificate2? matched = null;
        ReadOnlySpan<byte> actualDer = verifiedCertificate.RawDataMemory.Span;
        for (int i = 0; i < _trustedCertificates.Length; i++)
        {
            if (CryptographicOperations.FixedTimeEquals(_trustedCertificates[i].RawDataMemory.Span, actualDer))
            {
                matched = _trustedCertificates[i];
                break;
            }
        }
        if (matched is null)
            return XmlTrustDecision.Untrusted("STX_TRUST_UNKNOWN_KEY");

        if (_enforceValidityWindow)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            DateTimeOffset notBefore = new(matched.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            DateTimeOffset notAfter = new(matched.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            if (now + _clockSkew < notBefore)
                return XmlTrustDecision.Untrusted("STX_TRUST_CERT_NOT_YET_VALID");
            if (now - _clockSkew >= notAfter)
                return XmlTrustDecision.Untrusted("STX_TRUST_CERT_EXPIRED");
        }

        if (!IsKeyUsageAllowedForSigning(matched, _requireDigitalSignatureKeyUsage))
            return XmlTrustDecision.Untrusted("STX_TRUST_KEY_USAGE_INVALID");

        if (algorithm is XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512)
        {
            using RSA? rsa = matched.GetRSAPublicKey();
            if (rsa is null)
                return XmlTrustDecision.Untrusted("STX_TRUST_KEY_TYPE_MISMATCH");
            if (rsa.KeySize < minimumRsaKeySizeBits)
                return XmlTrustDecision.Untrusted("STX_TRUST_KEY_SIZE_TOO_SMALL");
        }
        else if (algorithm is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
        {
            using ECDsa? ecdsa = matched.GetECDsaPublicKey();
            if (ecdsa is null)
                return XmlTrustDecision.Untrusted("STX_TRUST_KEY_TYPE_MISMATCH");
            if (!IsEcdsaCurveAllowed(ecdsa, algorithm))
                return XmlTrustDecision.Untrusted("STX_TRUST_KEY_CURVE_MISMATCH");
        }
        else
        {
            return XmlTrustDecision.Untrusted("STX_TRUST_ALGORITHM_UNSUPPORTED");
        }

        return XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(matched));
    }

    private static bool IsKeyUsageAllowedForSigning(X509Certificate2 certificate, bool requireExtensionPresent)
    {
        bool foundExtension = false;
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509KeyUsageExtension keyUsage)
            {
                foundExtension = true;
                if (!keyUsage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
                    return false;
            }
        }
        return foundExtension || !requireExtensionPresent;
    }

    private static bool IsEcdsaCurveAllowed(ECDsa ecdsa, XmlSignatureAlgorithm algorithm)
    {
        int expectedKeySize = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => 256,
            XmlSignatureAlgorithm.EcdsaSha384 => 384,
            XmlSignatureAlgorithm.EcdsaSha512 => 521,
            _ => -1,
        };
        if (ecdsa.KeySize != expectedKeySize)
            return false;

        string expectedOid = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => ECCurve.NamedCurves.nistP256.Oid.Value!,
            XmlSignatureAlgorithm.EcdsaSha384 => ECCurve.NamedCurves.nistP384.Oid.Value!,
            XmlSignatureAlgorithm.EcdsaSha512 => ECCurve.NamedCurves.nistP521.Oid.Value!,
            _ => string.Empty,
        };
        ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        return parameters.Curve.IsNamed &&
               string.Equals(parameters.Curve.Oid?.Value, expectedOid, StringComparison.Ordinal);
    }
}

/// <summary>Runtime cryptographic provider capability checks with fail-closed enforcement.</summary>
public static class XmlCryptoProviderCapabilities
{
    /// <summary>Returns <see langword="true"/> when the current platform provider supports the specified authenticated content encryption algorithm.</summary>
    public static bool IsSupported(XmlContentEncryptionAlgorithm algorithm) => algorithm switch
    {
        XmlContentEncryptionAlgorithm.Aes256Gcm or XmlContentEncryptionAlgorithm.Aes128Gcm => AesGcm.IsSupported,
        _ => false,
    };

    /// <summary>Returns <see langword="true"/> when the current platform provider supports the specified digest algorithm.</summary>
    public static bool IsSupported(XmlDigestAlgorithm algorithm) => algorithm is
        XmlDigestAlgorithm.Sha256 or XmlDigestAlgorithm.Sha384 or XmlDigestAlgorithm.Sha512;

    /// <summary>Returns <see langword="true"/> when the current platform provider supports the specified signature algorithm.</summary>
    public static bool IsSupported(XmlSignatureAlgorithm algorithm) => algorithm is
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 or
        XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512;

    /// <summary>Returns <see langword="true"/> when the current platform provider supports the specified key management algorithm.</summary>
    public static bool IsSupported(XmlKeyManagementAlgorithm algorithm) => algorithm is
        XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256;

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlContentEncryptionAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "STX_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlSignatureAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "STX_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlDigestAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "STX_SEC_UNSUPPORTED_PROVIDER_DIGEST");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlKeyManagementAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "STX_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");

    internal static void EnsureSupportedCore(bool supported, string failureCode)
    {
        if (!supported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, failureCode);
    }
}
