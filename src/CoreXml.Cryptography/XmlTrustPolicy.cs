using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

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

    /// <summary>Initializes a new <see cref="XmlVerifiedSigner"/> summary with optional key identifier, public key, and Subject Key Identifier metadata.</summary>
    public XmlVerifiedSigner(
        string subject,
        string thumbprintSha256,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notAfterUtc,
        string? keyId = null,
        ReadOnlyMemory<byte> subjectPublicKeyInfo = default,
        ReadOnlyMemory<byte> subjectKeyIdentifier = default)
        : this(
            subject,
            thumbprintSha256,
            notBeforeUtc,
            notAfterUtc,
            keyId,
            subjectPublicKeyInfo.IsEmpty ? ReadOnlyMemory<byte>.Empty : subjectPublicKeyInfo.ToArray(),
            subjectKeyIdentifier.IsEmpty ? ReadOnlyMemory<byte>.Empty : subjectKeyIdentifier.ToArray(),
            skipDefensiveCopy: true)
    {
    }

    private XmlVerifiedSigner(
        string subject,
        string thumbprintSha256,
        DateTimeOffset notBeforeUtc,
        DateTimeOffset notAfterUtc,
        string? keyId,
        ReadOnlyMemory<byte> subjectPublicKeyInfo,
        ReadOnlyMemory<byte> subjectKeyIdentifier,
        bool skipDefensiveCopy)
    {
        _ = skipDefensiveCopy;
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprintSha256);
        Subject = subject;
        ThumbprintSha256 = thumbprintSha256;
        NotBeforeUtc = notBeforeUtc;
        NotAfterUtc = notAfterUtc;
        KeyId = keyId;
        SubjectPublicKeyInfo = subjectPublicKeyInfo;
        SubjectKeyIdentifier = subjectKeyIdentifier;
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
            spki.Length > 0 ? spki : ReadOnlyMemory<byte>.Empty,
            ski.Length > 0 ? ski : ReadOnlyMemory<byte>.Empty,
            skipDefensiveCopy: true);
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

    /// <summary>Gets the leaf-first X.509 certificate DER chain extracted from <c>ds:KeyInfo/ds:X509Data</c>.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> CertificateChainDer { get; }

    /// <summary>Gets the untrusted <c>ds:KeyName</c> string, if present.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the parsed untrusted <c>wsse:SecurityTokenReference</c> inside <c>ds:KeyInfo</c>, if present.</summary>
    public XmlSecurityTokenReference? SecurityTokenReference { get; }

    /// <summary>Gets whether any hint data was supplied.</summary>
    public bool IsEmpty =>
        RawCertificateDer.IsEmpty &&
        CertificateChainDer.Count == 0 &&
        string.IsNullOrEmpty(KeyName) &&
        SecurityTokenReference is null;

    /// <summary>Initializes a new untrusted signer hint with a defensive copy of any certificate DER bytes.</summary>
    public XmlSignerHint(ReadOnlyMemory<byte> rawCertificateDer, string? keyName = null)
    {
        RawCertificateDer = rawCertificateDer.IsEmpty ? ReadOnlyMemory<byte>.Empty : rawCertificateDer.ToArray();
        CertificateChainDer = RawCertificateDer.IsEmpty ? [] : [RawCertificateDer];
        KeyName = keyName;
    }

    /// <summary>Initializes a new untrusted signer hint with defensive copies of certificate chain DER bytes and optional <c>wsse:SecurityTokenReference</c> metadata.</summary>
    public XmlSignerHint(
        ReadOnlyMemory<byte> rawCertificateDer,
        string? keyName,
        IReadOnlyList<ReadOnlyMemory<byte>>? certificateChainDer,
        XmlSecurityTokenReference? securityTokenReference = null)
    {
        ReadOnlyMemory<byte>[] copiedChain;
        if (certificateChainDer is { Count: > 0 })
        {
            copiedChain = new ReadOnlyMemory<byte>[certificateChainDer.Count];
            for (int i = 0; i < certificateChainDer.Count; i++)
                copiedChain[i] = certificateChainDer[i].IsEmpty ? ReadOnlyMemory<byte>.Empty : certificateChainDer[i].ToArray();
        }
        else
        {
            copiedChain = [];
        }

        if (!rawCertificateDer.IsEmpty)
        {
            RawCertificateDer = rawCertificateDer.ToArray();
            CertificateChainDer = copiedChain.Length > 0 ? copiedChain : [RawCertificateDer];
        }
        else if (copiedChain.Length > 0)
        {
            RawCertificateDer = copiedChain[0];
            CertificateChainDer = copiedChain;
        }
        else
        {
            RawCertificateDer = ReadOnlyMemory<byte>.Empty;
            CertificateChainDer = [];
        }

        KeyName = keyName;
        SecurityTokenReference = securityTokenReference;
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
    public static XmlTrustDecision Trusted(XmlVerifiedSigner signer, string diagnosticCode = "CXML_TRUST_OK")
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

    /// <summary>
    /// Evaluates whether a cryptographically verified certificate satisfies trust, validity, key-usage,
    /// and algorithm-agnostic <see cref="XmlKeyConstraintPolicy"/> rules.
    /// </summary>
    XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.BuiltInAlgorithm is { } builtIn)
        {
            if (builtIn is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
            {
                XmlEcCurve requiredCurve = builtIn switch
                {
                    XmlSignatureAlgorithm.EcdsaSha256 => XmlEcCurve.NistP256,
                    XmlSignatureAlgorithm.EcdsaSha384 => XmlEcCurve.NistP384,
                    _ => XmlEcCurve.NistP521,
                };
                if (!context.KeyConstraints.IsEcCurveAllowed(requiredCurve))
                    return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_CURVE_MISMATCH");
            }
            return EvaluateSigner(context.VerifiedCertificate, builtIn, context.KeyConstraints.MinimumRsaKeySizeBits);
        }

        // Fail closed for non-built-in algorithms unless the concrete trust policy explicitly overrides
        // EvaluateSigner(XmlSignerEvaluationContext) to enforce pinning/trust before calling provider checks.
        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }
}

/// <summary>
/// Asynchronous caller-supplied trust policy separating cryptographic verification from signer trust,
/// enabling non-blocking remote certificate resolution, OCSP/CRL revocation evaluation, and key rotation checks.
/// </summary>
public interface IAsyncXmlSignerTrustPolicy
{
    /// <summary>Asynchronously returns caller-trusted candidate certificates matching an untrusted message hint (without trusting unpinned certificates).</summary>
    ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
        XmlSignerHint untrustedHint,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously evaluates whether a cryptographically verified certificate satisfies trust, validity, key-usage,
    /// and algorithm-agnostic <see cref="XmlKeyConstraintPolicy"/> rules.
    /// </summary>
    ValueTask<XmlTrustDecision> EvaluateSignerAsync(
        XmlSignerEvaluationContext context,
        CancellationToken cancellationToken = default);
}

internal sealed class SyncTrustPolicyAsyncAdapter(IXmlSignerTrustPolicy inner) : IAsyncXmlSignerTrustPolicy
{
    public static IAsyncXmlSignerTrustPolicy Wrap(IXmlSignerTrustPolicy policy) =>
        policy as IAsyncXmlSignerTrustPolicy ?? new SyncTrustPolicyAsyncAdapter(policy);

    public ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
        XmlSignerHint untrustedHint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(untrustedHint);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(inner.ResolveCandidateCertificates(untrustedHint));
    }

    public ValueTask<XmlTrustDecision> EvaluateSignerAsync(
        XmlSignerEvaluationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(inner.EvaluateSigner(context));
    }
}

/// <summary>
/// Trust policy pinned to an explicit, caller-owned set of X.509 certificates supporting seamless key rotation.
/// Certificates are borrowed and never disposed by this policy.
/// </summary>
public sealed class PinnedCertificateTrustPolicy : IXmlSignerTrustPolicy, IAsyncXmlSignerTrustPolicy
{
    private readonly ImmutableArray<X509Certificate2> _trustedCertificates;
    private readonly CachedCertEntry[] _entries;
    private readonly IReadOnlyList<X509Certificate2> _trustedCertificatesList;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _clockSkew;
    private readonly bool _enforceValidityWindow;
    private readonly bool _requireDigitalSignatureKeyUsage;

    /// <summary>Gets the caller-configured trusted certificates (borrowed; caller retains disposal ownership).</summary>
    public IReadOnlyList<X509Certificate2> TrustedCertificates => _trustedCertificatesList;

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
        _trustedCertificatesList = _trustedCertificates;
        _entries = new CachedCertEntry[_trustedCertificates.Length];
        for (int i = 0; i < _trustedCertificates.Length; i++)
            _entries[i] = new CachedCertEntry(_trustedCertificates[i], requireDigitalSignatureKeyUsage);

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
            return _trustedCertificatesList;

        ReadOnlySpan<byte> hintedDer = untrustedHint.RawCertificateDer.Span;
        for (int i = 0; i < _entries.Length; i++)
        {
            CachedCertEntry entry = _entries[i];
            if (CryptographicOperations.FixedTimeEquals(entry.Certificate.RawDataMemory.Span, hintedDer))
                return entry.SingleList;
        }

        // Untrusted KeyInfo certificate did not match any pinned anchor.
        return [];
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<X509Certificate2>> ResolveCandidateCertificatesAsync(
        XmlSignerHint untrustedHint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(untrustedHint);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ResolveCandidateCertificates(untrustedHint));
    }

    /// <inheritdoc/>
    public ValueTask<XmlTrustDecision> EvaluateSignerAsync(
        XmlSignerEvaluationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(EvaluateSigner(context));
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        CachedCertEntry? matched = MatchPinnedCertificate(context.VerifiedCertificate);
        if (matched is null)
            return XmlTrustDecision.Untrusted("CXML_TRUST_UNKNOWN_KEY");

        XmlTrustDecision? baseFailure = ValidatePinnedBaseConstraints(matched, context.RequiredKeyUsage);
        if (baseFailure is not null)
            return baseFailure;

        if (context.BuiltInAlgorithm is { } algorithm)
        {
            XmlTrustDecision? constraintFailure = XmlSignerKeyValidation.EvaluateBuiltInConstraints(
                matched.RsaKeySize,
                matched.EcdsaKeySize,
                matched.EcdsaCurveOid,
                matched.PublicKeyOid,
                matched.RsaPssRestrictedHash,
                algorithm,
                context.KeyConstraints);
            return constraintFailure ?? matched.GetOrCreateTrustedDecision();
        }

        if (context.Providers.TryGetSignatureProvider(context.AlgorithmUri, out IXmlSignatureAlgorithmProvider? provider) &&
            provider is not null)
        {
            XmlTrustDecision providerDecision = provider.ValidateVerificationKey(
                context.AlgorithmUri,
                matched.Certificate,
                context.KeyConstraints);
            return providerDecision.IsTrusted
                ? matched.GetOrCreateTrustedDecision()
                : providerDecision;
        }

        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }

    private CachedCertEntry? MatchPinnedCertificate(X509Certificate2 verifiedCertificate)
    {
        ReadOnlySpan<byte> actualDer = verifiedCertificate.RawDataMemory.Span;
        for (int i = 0; i < _entries.Length; i++)
        {
            if (CryptographicOperations.FixedTimeEquals(_entries[i].Certificate.RawDataMemory.Span, actualDer))
                return _entries[i];
        }
        return null;
    }

    private XmlTrustDecision? ValidatePinnedBaseConstraints(CachedCertEntry matched, X509KeyUsageFlags requiredKeyUsage = X509KeyUsageFlags.DigitalSignature)
    {
        if (_enforceValidityWindow)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            long nowTicks = now.UtcTicks;
            long skewTicks = _clockSkew.Ticks;
            // Compare UtcTicks directly so extreme clocks/cert bounds never overflow, and treat RFC 5280 §4.1.2.5 boundaries inclusively.
            if (matched.NotBeforeUtc.UtcTicks - nowTicks > skewTicks)
                return XmlTrustDecision.Untrusted("CXML_TRUST_CERT_NOT_YET_VALID");
            if (nowTicks - matched.NotAfterUtc.UtcTicks > skewTicks)
                return XmlTrustDecision.Untrusted("CXML_TRUST_CERT_EXPIRED");
        }

        bool keyUsageAllowed = requiredKeyUsage == X509KeyUsageFlags.DigitalSignature
            ? matched.KeyUsageAllowed
            : XmlSignerKeyValidation.IsKeyUsageAllowed(matched.Certificate, requiredKeyUsage, _requireDigitalSignatureKeyUsage);
        return keyUsageAllowed
            ? null
            : XmlTrustDecision.Untrusted("CXML_TRUST_KEY_USAGE_INVALID");
    }

    /// <inheritdoc/>
    public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
    {
        ArgumentNullException.ThrowIfNull(verifiedCertificate);
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");

        CachedCertEntry? matched = MatchPinnedCertificate(verifiedCertificate);
        if (matched is null)
            return XmlTrustDecision.Untrusted("CXML_TRUST_UNKNOWN_KEY");

        XmlTrustDecision? baseFailure = ValidatePinnedBaseConstraints(matched);
        if (baseFailure is not null)
            return baseFailure;

        XmlTrustDecision? constraintFailure = XmlSignerKeyValidation.EvaluateLegacyBuiltInConstraints(
            matched.RsaKeySize,
            matched.EcdsaKeySize,
            matched.EcdsaCurveOid,
            matched.PublicKeyOid,
            matched.RsaPssRestrictedHash,
            algorithm,
            minimumRsaKeySizeBits);
        return constraintFailure ?? matched.GetOrCreateTrustedDecision();
    }

    private sealed class CachedCertEntry
    {
        public X509Certificate2 Certificate { get; }
        public IReadOnlyList<X509Certificate2> SingleList { get; }
        public DateTimeOffset NotBeforeUtc { get; }
        public DateTimeOffset NotAfterUtc { get; }
        public bool KeyUsageAllowed { get; }
        public int RsaKeySize { get; }
        public int EcdsaKeySize { get; }
        public string? EcdsaCurveOid { get; }
        public string? PublicKeyOid { get; }
        public HashAlgorithmName? RsaPssRestrictedHash { get; }
        private XmlTrustDecision? _trustedDecision;

        public CachedCertEntry(X509Certificate2 certificate, bool requireDigitalSignatureKeyUsage)
        {
            Certificate = certificate;
            SingleList = ImmutableArray.Create(certificate);
            NotBeforeUtc = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            NotAfterUtc = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            KeyUsageAllowed = XmlSignerKeyValidation.IsKeyUsageAllowedForSigning(certificate, requireDigitalSignatureKeyUsage);
            (RsaKeySize, EcdsaKeySize, EcdsaCurveOid, PublicKeyOid, RsaPssRestrictedHash) = XmlSignerKeyValidation.ExtractKeyInfo(certificate);
        }

        public XmlTrustDecision GetOrCreateTrustedDecision()
        {
            XmlTrustDecision? existing = Volatile.Read(ref _trustedDecision);
            if (existing is not null)
                return existing;

            XmlTrustDecision created = XmlTrustDecision.Trusted(XmlVerifiedSigner.FromCertificate(Certificate));
            return Interlocked.CompareExchange(ref _trustedDecision, created, null) ?? created;
        }
    }
}

internal static class XmlSignerKeyValidation
{
    internal static (int RsaKeySize, int EcdsaKeySize, string? EcdsaCurveOid, string? PublicKeyOid, HashAlgorithmName? RsaPssRestrictedHash) ExtractKeyInfo(X509Certificate2 certificate)
    {
        string? publicKeyOid = certificate.PublicKey.Oid?.Value;
        using RSA? rsa = XmlSignatureCrypto.TryExtractRsaPublicKey(certificate, out HashAlgorithmName? rsaPssRestrictedHash);
        int rsaKeySize = rsa is not null ? rsa.KeySize : -1;

        int ecdsaKeySize = -1;
        string? ecdsaCurveOid = null;
        using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
        if (ecdsa is not null)
        {
            ecdsaKeySize = ecdsa.KeySize;
            ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: false);
            ecdsaCurveOid = parameters.Curve.IsNamed ? parameters.Curve.Oid?.Value : null;
        }

        return (rsaKeySize, ecdsaKeySize, ecdsaCurveOid, publicKeyOid, rsaPssRestrictedHash);
    }

    internal static bool IsKeyUsageAllowed(X509Certificate2 certificate, X509KeyUsageFlags requiredUsage, bool requireExtensionPresent)
    {
        if (requiredUsage == X509KeyUsageFlags.None)
            return false;
        bool foundExtension = false;
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509KeyUsageExtension keyUsage)
            {
                foundExtension = true;
                if (!keyUsage.KeyUsages.HasFlag(requiredUsage))
                    return false;
            }
        }
        return foundExtension || !requireExtensionPresent;
    }

    internal static bool IsKeyUsageAllowedForSigning(X509Certificate2 certificate, bool requireExtensionPresent)
        => IsKeyUsageAllowed(certificate, X509KeyUsageFlags.DigitalSignature, requireExtensionPresent);

    internal static bool IsEcdsaCurveAllowed(int keySize, string? curveOid, XmlSignatureAlgorithm algorithm)
    {
        int expectedKeySize = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => 256,
            XmlSignatureAlgorithm.EcdsaSha384 => 384,
            XmlSignatureAlgorithm.EcdsaSha512 => 521,
            _ => -1,
        };
        if (keySize != expectedKeySize || curveOid is null)
            return false;

        string expectedOid = algorithm switch
        {
            XmlSignatureAlgorithm.EcdsaSha256 => ECCurve.NamedCurves.nistP256.Oid.Value!,
            XmlSignatureAlgorithm.EcdsaSha384 => ECCurve.NamedCurves.nistP384.Oid.Value!,
            XmlSignatureAlgorithm.EcdsaSha512 => ECCurve.NamedCurves.nistP521.Oid.Value!,
            _ => string.Empty,
        };
        return string.Equals(curveOid, expectedOid, StringComparison.Ordinal);
    }

    internal static XmlTrustDecision? EvaluateBuiltInConstraints(
        int rsaKeySize,
        int ecdsaKeySize,
        string? ecdsaCurveOid,
        string? publicKeyOid,
        HashAlgorithmName? rsaPssRestrictedHash,
        XmlSignatureAlgorithm algorithm,
        XmlKeyConstraintPolicy keyConstraints)
    {
        if (algorithm is XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512)
        {
            if (!string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal) || rsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaKeySize < keyConstraints.MinimumRsaKeySizeBits)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
            return null;
        }

        if (algorithm is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512)
        {
            bool oidCompatible = string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal) ||
                string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPssPublicKeyOid, StringComparison.Ordinal);
            if (!oidCompatible || rsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaPssRestrictedHash is { } restricted && restricted != XmlSignatureCrypto.GetHashAlgorithmName(algorithm))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaKeySize < keyConstraints.MinimumRsaKeySizeBits)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
            return null;
        }

        if (algorithm is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
        {
            if (!string.Equals(publicKeyOid, XmlSignatureCrypto.EccPublicKeyOid, StringComparison.Ordinal) || ecdsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (!IsEcdsaCurveAllowed(ecdsaKeySize, ecdsaCurveOid, algorithm) ||
                !keyConstraints.IsEcCurveAllowed(ecdsaCurveOid))
            {
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_CURVE_MISMATCH");
            }
            return null;
        }

        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }

    internal static XmlTrustDecision? EvaluateLegacyBuiltInConstraints(
        int rsaKeySize,
        int ecdsaKeySize,
        string? ecdsaCurveOid,
        string? publicKeyOid,
        HashAlgorithmName? rsaPssRestrictedHash,
        XmlSignatureAlgorithm algorithm,
        int minimumRsaKeySizeBits)
    {
        if (algorithm is XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512)
        {
            if (!string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal) || rsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaKeySize < minimumRsaKeySizeBits)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
            return null;
        }

        if (algorithm is XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512)
        {
            bool oidCompatible = string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPublicKeyOid, StringComparison.Ordinal) ||
                string.Equals(publicKeyOid, XmlSignatureCrypto.RsaPssPublicKeyOid, StringComparison.Ordinal);
            if (!oidCompatible || rsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaPssRestrictedHash is { } restricted && restricted != XmlSignatureCrypto.GetHashAlgorithmName(algorithm))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (rsaKeySize < minimumRsaKeySizeBits)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_SIZE_TOO_SMALL");
            return null;
        }

        if (algorithm is XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512)
        {
            if (!string.Equals(publicKeyOid, XmlSignatureCrypto.EccPublicKeyOid, StringComparison.Ordinal) || ecdsaKeySize < 0)
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_TYPE_MISMATCH");
            if (!IsEcdsaCurveAllowed(ecdsaKeySize, ecdsaCurveOid, algorithm))
                return XmlTrustDecision.Untrusted("CXML_TRUST_KEY_CURVE_MISMATCH");
            return null;
        }

        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }

    internal static XmlTrustDecision? EvaluateKeyConstraints(
        X509Certificate2 certificate,
        XmlSignerEvaluationContext context)
    {
        if (context.BuiltInAlgorithm is { } builtIn)
        {
            (int rsaKeySize, int ecdsaKeySize, string? ecdsaCurveOid, string? publicKeyOid, HashAlgorithmName? rsaPssRestrictedHash) = ExtractKeyInfo(certificate);
            return EvaluateBuiltInConstraints(rsaKeySize, ecdsaKeySize, ecdsaCurveOid, publicKeyOid, rsaPssRestrictedHash, builtIn, context.KeyConstraints);
        }

        if (context.Providers.TryGetSignatureProvider(context.AlgorithmUri, out IXmlSignatureAlgorithmProvider? provider) &&
            provider is not null)
        {
            XmlTrustDecision providerDecision = provider.ValidateVerificationKey(
                context.AlgorithmUri,
                certificate,
                context.KeyConstraints);
            return providerDecision.IsTrusted ? null : providerDecision;
        }

        return XmlTrustDecision.Untrusted("CXML_TRUST_ALGORITHM_UNSUPPORTED");
    }

    internal static XmlTrustDecision? EvaluateLegacyKeyConstraints(
        X509Certificate2 certificate,
        XmlSignatureAlgorithm algorithm,
        int minimumRsaKeySizeBits)
    {
        (int rsaKeySize, int ecdsaKeySize, string? ecdsaCurveOid, string? publicKeyOid, HashAlgorithmName? rsaPssRestrictedHash) = ExtractKeyInfo(certificate);
        return EvaluateLegacyBuiltInConstraints(rsaKeySize, ecdsaKeySize, ecdsaCurveOid, publicKeyOid, rsaPssRestrictedHash, algorithm, minimumRsaKeySizeBits);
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

    /// <summary>Returns <see langword="true"/> when the current platform provider and XMLDSig engine support the specified signature algorithm.</summary>
    public static bool IsSupported(XmlSignatureAlgorithm algorithm) => algorithm is
        XmlSignatureAlgorithm.RsaSha256 or XmlSignatureAlgorithm.RsaSha384 or XmlSignatureAlgorithm.RsaSha512 or
        XmlSignatureAlgorithm.RsaPssSha256 or XmlSignatureAlgorithm.RsaPssSha384 or XmlSignatureAlgorithm.RsaPssSha512 or
        XmlSignatureAlgorithm.EcdsaSha256 or XmlSignatureAlgorithm.EcdsaSha384 or XmlSignatureAlgorithm.EcdsaSha512;

    /// <summary>Returns <see langword="true"/> when the current platform provider supports the specified key management algorithm.</summary>
    public static bool IsSupported(XmlKeyManagementAlgorithm algorithm) => algorithm is
        XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256 or
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap or
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap or
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap or
        XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap;

    /// <summary>Returns <see langword="true"/> when the current host runtime supports FIPS 204 ML-DSA.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static bool IsMlDsaSupported => PqBclInterop.IsMlDsaSupported;

    /// <summary>Returns <see langword="true"/> when the current host runtime supports FIPS 203 ML-KEM.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static bool IsMlKemSupported => PqBclInterop.IsMlKemSupported;

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when ML-DSA is unavailable.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static void EnsureMlDsaSupported() =>
        EnsureSupportedCore(PqBclInterop.IsMlDsaSupported, "CXML_SEC_UNSUPPORTED_PROVIDER_MLDSA");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when ML-KEM is unavailable.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static void EnsureMlKemSupported() =>
        EnsureSupportedCore(PqBclInterop.IsMlKemSupported, "CXML_SEC_UNSUPPORTED_PROVIDER_MLKEM");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlContentEncryptionAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlSignatureAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "CXML_SEC_UNSUPPORTED_PROVIDER_SIGNATURE");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlDigestAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "CXML_SEC_UNSUPPORTED_PROVIDER_DIGEST");

    /// <summary>Throws a privacy-safe <see cref="XmlSecurityException"/> with <see cref="XmlSecurityFailureKind.UnsupportedProvider"/> when the algorithm is unavailable.</summary>
    public static void EnsureSupported(XmlKeyManagementAlgorithm algorithm) =>
        EnsureSupportedCore(IsSupported(algorithm), "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");

    internal static void EnsureSupportedCore(bool supported, string failureCode)
    {
        if (!supported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, failureCode);
    }
}
