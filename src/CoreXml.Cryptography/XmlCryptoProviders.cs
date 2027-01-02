using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CoreXml.Cryptography;

/// <summary>Classifies an XML cryptographic algorithm URI or preset for migration telemetry and policy enforcement.</summary>
public enum XmlAlgorithmSecurityTier
{
    /// <summary>Post-quantum asymmetric algorithm (for example, ML-DSA or ML-KEM).</summary>
    PostQuantum = 0,

    /// <summary>Hybrid classical + post-quantum algorithm construction.</summary>
    Hybrid = 1,

    /// <summary>Strong classical or quantum-resistant symmetric/hash algorithm (for example, RSA >= 3072, P-384/P-521, SHA-384/512, AES-256-GCM).</summary>
    ClassicalStrong = 2,

    /// <summary>Deprecated or legacy compatibility algorithm (for example, RSA-2048, P-256, AES-128-GCM, or Legacy package primitives).</summary>
    LegacyCompat = 3,
}

/// <summary>Identifies an algorithm or preset's stage in the rolling deprecation lifecycle.</summary>
public enum XmlCryptoLifecycleStage
{
    /// <summary>Stage 0: opt-in preview while wire URIs or interoperability converge.</summary>
    Preview = 0,

    /// <summary>Stage 1: active, supported, and recommended in core.</summary>
    Active = 1,

    /// <summary>Stage 2: deprecated in core and scheduled for eviction to <c>CoreXml.Cryptography.Legacy</c>.</summary>
    Deprecated = 2,

    /// <summary>Stage 3: evicted from core defaults and supplied exclusively by <c>CoreXml.Cryptography.Legacy</c>.</summary>
    Evicted = 3,
}

/// <summary>Allowlisted NIST elliptic curves for ECDSA and ECDH-ES operations.</summary>
public enum XmlEcCurve
{
    /// <summary>NIST P-256 (<c>secp256r1</c>, OID <c>1.2.840.10045.3.1.7</c>).</summary>
    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NistP384), TargetEvictionVersion = "2.0", Reason = "NIST P-256 is below the strict classical P-384 floor; migrate to NistP384.")]
    NistP256 = 256,

    /// <summary>NIST P-384 (<c>secp384r1</c>, OID <c>1.3.132.0.34</c>).</summary>
    NistP384 = 384,

    /// <summary>NIST P-521 (<c>secp521r1</c>, OID <c>1.3.132.0.35</c>).</summary>
    NistP521 = 521,
}

/// <summary>Distinguishes XML Encryption key establishment mechanisms.</summary>
public enum XmlKeyManagementMode
{
    /// <summary>Direct public-key transport wrapping a content encryption key (for example, RSA-OAEP).</summary>
    KeyTransport = 1,

    /// <summary>Diffie-Hellman-style key agreement followed by KDF and key wrap (for example, ECDH-ES + HKDF + AES-KW).</summary>
    KeyAgreement = 2,

    /// <summary>Key encapsulation mechanism producing a KEM ciphertext and derived shared secret (for example, ML-KEM).</summary>
    KeyEncapsulation = 3,
}

/// <summary>
/// Annotates XML security presets or algorithm identifiers with rolling deprecation metadata
/// consumed by documentation, telemetry, and Roslyn lifecycle analyzers (<c>CXML9001–CXML9005</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
public sealed class XmlAlgorithmLifecycleAttribute : Attribute
{
    /// <summary>Gets the rolling deprecation lifecycle stage.</summary>
    public XmlCryptoLifecycleStage Stage { get; }

    /// <summary>Gets the security tier classification.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets or sets the recommended replacement symbol or algorithm name.</summary>
    public string? Replacement { get; set; }

    /// <summary>Gets or sets the pre-eviction <c>CoreXml.Cryptography.Legacy</c> mirror symbol name for partner-locked routes.</summary>
    public string? LegacyMirror { get; set; }

    /// <summary>Gets or sets the target major version for eviction from core (for example, <c>"2.0"</c> or <c>"3.0"</c>).</summary>
    public string? TargetEvictionVersion { get; set; }

    /// <summary>Gets or sets a concise human-readable reason describing the lifecycle status.</summary>
    public string? Reason { get; set; }

    /// <summary>Initializes a new <see cref="XmlAlgorithmLifecycleAttribute"/>.</summary>
    public XmlAlgorithmLifecycleAttribute(XmlCryptoLifecycleStage stage, XmlAlgorithmSecurityTier securityTier)
    {
        if (!Enum.IsDefined(stage))
            throw new ArgumentOutOfRangeException(nameof(stage));
        if (!Enum.IsDefined(securityTier))
            throw new ArgumentOutOfRangeException(nameof(securityTier));
        Stage = stage;
        SecurityTier = securityTier;
    }
}

/// <summary>Immutable descriptor for an XML cryptographic algorithm URI with security tier and lifecycle metadata.</summary>
public readonly struct XmlAlgorithmUri : IEquatable<XmlAlgorithmUri>
{
    /// <summary>Gets the exact ordinal W3C / RFC algorithm URI.</summary>
    public string Value { get; }

    /// <summary>Gets the algorithm security tier classification.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets the algorithm lifecycle stage.</summary>
    public XmlCryptoLifecycleStage LifecycleStage { get; }

    /// <summary>Initializes a new <see cref="XmlAlgorithmUri"/> descriptor.</summary>
    public XmlAlgorithmUri(
        string value,
        XmlAlgorithmSecurityTier securityTier = XmlAlgorithmSecurityTier.ClassicalStrong,
        XmlCryptoLifecycleStage lifecycleStage = XmlCryptoLifecycleStage.Active)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!Enum.IsDefined(securityTier))
            throw new ArgumentOutOfRangeException(nameof(securityTier));
        if (!Enum.IsDefined(lifecycleStage))
            throw new ArgumentOutOfRangeException(nameof(lifecycleStage));
        Value = value;
        SecurityTier = securityTier;
        LifecycleStage = lifecycleStage;
    }

    /// <inheritdoc/>
    public bool Equals(XmlAlgorithmUri other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlAlgorithmUri other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Value is null ? 0 : StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value ?? string.Empty;

    /// <summary>Compares two algorithm descriptors ordinally by <see cref="Value"/>.</summary>
    public static bool operator ==(XmlAlgorithmUri left, XmlAlgorithmUri right) => left.Equals(right);

    /// <summary>Compares two algorithm descriptors ordinally for inequality by <see cref="Value"/>.</summary>
    public static bool operator !=(XmlAlgorithmUri left, XmlAlgorithmUri right) => !left.Equals(right);
}

/// <summary>Immutable key-strength constraints enforced consistently across signing, verification, encryption, decryption, and <c>ds:KeyInfo</c> parsing.</summary>
public sealed class XmlKeyConstraintPolicy
{
    private readonly ImmutableArray<XmlEcCurve> _allowedEcCurves;

    /// <summary>Gets the default Stage-2 compatibility constraint policy (RSA >= 2048, P-256/P-384/P-521).</summary>
    public static XmlKeyConstraintPolicy Default { get; } = new(
        minimumRsaKeySizeBits: 2048,
        allowedEcCurves: [XmlEcCurve.NistP256, XmlEcCurve.NistP384, XmlEcCurve.NistP521]);

    /// <summary>
    /// Gets the strict classical constraint policy (RSA >= 3072, P-384/P-521 only, rejecting P-256).
    /// Note that RSA-3072 and P-384 represent interim classical hardening aligned with NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0.
    /// </summary>
    public static XmlKeyConstraintPolicy StrictClassical { get; } = new(
        minimumRsaKeySizeBits: 3072,
        allowedEcCurves: [XmlEcCurve.NistP384, XmlEcCurve.NistP521]);

    /// <summary>Gets the minimum permitted RSA key size in bits (at least 2048).</summary>
    public int MinimumRsaKeySizeBits { get; }

    /// <summary>Gets the immutable allowlist of permitted NIST elliptic curves.</summary>
    public IReadOnlyList<XmlEcCurve> AllowedEcCurves => _allowedEcCurves;

    /// <summary>Gets the minimum permitted EC curve bit size derived from <see cref="AllowedEcCurves"/>.</summary>
    public int MinimumEcCurveBits { get; }

    /// <summary>Initializes a new immutable <see cref="XmlKeyConstraintPolicy"/>.</summary>
    public XmlKeyConstraintPolicy(int minimumRsaKeySizeBits = 2048, IEnumerable<XmlEcCurve>? allowedEcCurves = null)
    {
        if (minimumRsaKeySizeBits < 2048)
            throw new ArgumentOutOfRangeException(nameof(minimumRsaKeySizeBits), "Minimum RSA key size must be at least 2048 bits.");

        ImmutableArray<XmlEcCurve> curves;
        if (allowedEcCurves is null)
        {
            curves = [XmlEcCurve.NistP256, XmlEcCurve.NistP384, XmlEcCurve.NistP521];
        }
        else
        {
            var builder = ImmutableArray.CreateBuilder<XmlEcCurve>();
            foreach (XmlEcCurve curve in allowedEcCurves)
            {
                if (!Enum.IsDefined(curve))
                    throw new ArgumentOutOfRangeException(nameof(allowedEcCurves), $"Unsupported EC curve '{curve}'.");
                if (!builder.Contains(curve))
                    builder.Add(curve);
            }
            if (builder.Count == 0)
                throw new ArgumentException("At least one EC curve must be allowed.", nameof(allowedEcCurves));
            curves = builder.ToImmutable();
        }

        int minBits = int.MaxValue;
        for (int i = 0; i < curves.Length; i++)
        {
            if ((int)curves[i] < minBits)
                minBits = (int)curves[i];
        }

        MinimumRsaKeySizeBits = minimumRsaKeySizeBits;
        _allowedEcCurves = curves;
        MinimumEcCurveBits = minBits;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="curve"/> is allowed by this policy.</summary>
    public bool IsEcCurveAllowed(XmlEcCurve curve) => _allowedEcCurves.Contains(curve);

    /// <summary>Returns <see langword="true"/> when the named NIST curve OID is allowed by this policy.</summary>
    public bool IsEcCurveAllowed(string? curveOid) =>
        TryGetEcCurveFromOid(curveOid, out XmlEcCurve curve) && _allowedEcCurves.Contains(curve);

    /// <summary>Returns the canonical OID string for a supported NIST curve.</summary>
    public static string GetCurveOid(XmlEcCurve curve) => curve switch
    {
        XmlEcCurve.NistP256 => ECCurve.NamedCurves.nistP256.Oid.Value!,
        XmlEcCurve.NistP384 => ECCurve.NamedCurves.nistP384.Oid.Value!,
        XmlEcCurve.NistP521 => ECCurve.NamedCurves.nistP521.Oid.Value!,
        _ => throw new ArgumentOutOfRangeException(nameof(curve)),
    };

    /// <summary>Attempts to map a NIST curve OID to <see cref="XmlEcCurve"/>.</summary>
    public static bool TryGetEcCurveFromOid(string? curveOid, out XmlEcCurve curve)
    {
        if (string.Equals(curveOid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal))
        {
            curve = XmlEcCurve.NistP256;
            return true;
        }
        if (string.Equals(curveOid, ECCurve.NamedCurves.nistP384.Oid.Value, StringComparison.Ordinal))
        {
            curve = XmlEcCurve.NistP384;
            return true;
        }
        if (string.Equals(curveOid, ECCurve.NamedCurves.nistP521.Oid.Value, StringComparison.Ordinal))
        {
            curve = XmlEcCurve.NistP521;
            return true;
        }
        curve = default;
        return false;
    }
}

/// <summary>Optional child parameter metadata carried inside <c>ds:SignatureMethod</c> for provider-specific algorithms (such as ML-DSA context strings).</summary>
public sealed class XmlSignatureMethodParameters
{
    /// <summary>Gets an empty parameter container.</summary>
    public static XmlSignatureMethodParameters Empty { get; } = new(ReadOnlyMemory<byte>.Empty);

    /// <summary>Gets optional raw context bytes associated with the signature method.</summary>
    public ReadOnlyMemory<byte> ContextBytes { get; }

    /// <summary>Initializes a new <see cref="XmlSignatureMethodParameters"/> instance.</summary>
    public XmlSignatureMethodParameters(ReadOnlyMemory<byte> contextBytes)
    {
        ContextBytes = contextBytes.IsEmpty ? ReadOnlyMemory<byte>.Empty : contextBytes.ToArray();
    }
}

/// <summary>Parsed wire metadata extracted from <c>xenc:EncryptedKey</c> for URI-keyed key management providers.</summary>
public sealed class XmlEncryptedKeyWireData
{
    /// <summary>Gets the <c>xenc:EncryptionMethod/@Algorithm</c> URI.</summary>
    public string EncryptionMethodUri { get; }

    /// <summary>Gets the optional <c>xenc:AgreementMethod/@Algorithm</c> URI.</summary>
    public string? AgreementMethodUri { get; init; }

    /// <summary>Gets the optional <c>xenc11:KeyDerivationMethod/@Algorithm</c> URI.</summary>
    public string? KeyDerivationMethodUri { get; init; }

    /// <summary>Gets the optional KDF <c>ds:DigestMethod/@Algorithm</c> URI.</summary>
    public string? KdfDigestMethodUri { get; init; }

    /// <summary>Gets the optional key-wrap algorithm URI.</summary>
    public string? KeyWrapAlgorithmUri { get; init; }

    /// <summary>Gets the optional OAEP <c>ds:DigestMethod/@Algorithm</c> URI.</summary>
    public string? OaepDigestMethodUri { get; init; }

    /// <summary>Gets the optional OAEP <c>xenc11:MGF/@Algorithm</c> URI.</summary>
    public string? MgfAlgorithmUri { get; init; }

    /// <summary>Gets the decoded <c>xenc:CipherValue</c> wrapped key bytes.</summary>
    public ReadOnlyMemory<byte> WrappedKeyBytes { get; init; }

    /// <summary>Gets optional originator public key bytes for key agreement.</summary>
    public ReadOnlyMemory<byte> OriginatorPublicKeyBytes { get; init; }

    /// <summary>Gets the optional originator curve OID for EC key agreement.</summary>
    public string? OriginatorCurveOid { get; init; }

    /// <summary>Gets optional KEM ciphertext bytes for key encapsulation mechanisms.</summary>
    public ReadOnlyMemory<byte> KemCiphertextBytes { get; init; }

    /// <summary>Gets optional raw provider-specific agreement parameter XML bytes.</summary>
    public ReadOnlyMemory<byte> RawAgreementParams { get; init; }

    /// <summary>Initializes a new <see cref="XmlEncryptedKeyWireData"/> instance.</summary>
    public XmlEncryptedKeyWireData(string encryptionMethodUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptionMethodUri);
        EncryptionMethodUri = encryptionMethodUri;
    }
}

/// <summary>Result produced by <see cref="IXmlKeyManagementProvider.WrapKey"/> to emit <c>xenc:EncryptedKey</c>.</summary>
public sealed class XmlWrappedKeyResult
{
    /// <summary>Gets the wrapped content encryption key bytes written to <c>xenc:CipherValue</c>.</summary>
    public ReadOnlyMemory<byte> WrappedKeyBytes { get; }

    /// <summary>Gets the <c>xenc:EncryptionMethod/@Algorithm</c> URI.</summary>
    public string EncryptionMethodUri { get; }

    /// <summary>Gets the key establishment mechanism used.</summary>
    public XmlKeyManagementMode KeyManagementMode { get; }

    /// <summary>Gets the optional <c>xenc:AgreementMethod/@Algorithm</c> URI.</summary>
    public string? AgreementMethodUri { get; init; }

    /// <summary>Gets the optional <c>xenc11:KeyDerivationMethod/@Algorithm</c> URI.</summary>
    public string? KeyDerivationMethodUri { get; init; }

    /// <summary>Gets the optional KDF <c>ds:DigestMethod/@Algorithm</c> URI.</summary>
    public string? KdfDigestMethodUri { get; init; }

    /// <summary>Gets the optional key-wrap algorithm URI.</summary>
    public string? KeyWrapAlgorithmUri { get; init; }

    /// <summary>Gets the optional OAEP <c>ds:DigestMethod/@Algorithm</c> URI.</summary>
    public string? OaepDigestMethodUri { get; init; }

    /// <summary>Gets the optional OAEP <c>xenc11:MGF/@Algorithm</c> URI.</summary>
    public string? MgfAlgorithmUri { get; init; }

    /// <summary>Gets optional originator public key bytes for key agreement.</summary>
    public ReadOnlyMemory<byte> OriginatorPublicKeyBytes { get; init; }

    /// <summary>Gets the optional originator curve OID for EC key agreement.</summary>
    public string? OriginatorCurveOid { get; init; }

    /// <summary>Gets optional KEM ciphertext bytes for key encapsulation mechanisms.</summary>
    public ReadOnlyMemory<byte> KemCiphertextBytes { get; init; }

    /// <summary>Initializes a new <see cref="XmlWrappedKeyResult"/>.</summary>
    public XmlWrappedKeyResult(ReadOnlyMemory<byte> wrappedKeyBytes, string encryptionMethodUri, XmlKeyManagementMode keyManagementMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptionMethodUri);
        if (!Enum.IsDefined(keyManagementMode))
            throw new ArgumentOutOfRangeException(nameof(keyManagementMode));
        WrappedKeyBytes = wrappedKeyBytes;
        EncryptionMethodUri = encryptionMethodUri;
        KeyManagementMode = keyManagementMode;
    }
}

/// <summary>Ambient policy context supplied to <see cref="IXmlKeyManagementProvider"/> operations.</summary>
public sealed class XmlKeyManagementContext
{
    /// <summary>Gets the enforced key-strength constraints.</summary>
    public XmlKeyConstraintPolicy KeyConstraints { get; }

    /// <summary>Gets the content encryption key byte length (for example, 32 for AES-256).</summary>
    public int ContentKeyByteLength { get; }

    /// <summary>Gets the content encryption algorithm URI paired with this key wrap/unwrap operation.</summary>
    public string ContentEncryptionAlgorithmUri { get; }

    /// <summary>Initializes a new <see cref="XmlKeyManagementContext"/>.</summary>
    public XmlKeyManagementContext(XmlKeyConstraintPolicy keyConstraints, int contentKeyByteLength, string contentEncryptionAlgorithmUri)
    {
        ArgumentNullException.ThrowIfNull(keyConstraints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contentKeyByteLength);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentEncryptionAlgorithmUri);
        KeyConstraints = keyConstraints;
        ContentKeyByteLength = contentKeyByteLength;
        ContentEncryptionAlgorithmUri = contentEncryptionAlgorithmUri;
    }
}

/// <summary>Represents a locally resolved private key handle returned by <see cref="IXmlKeyMaterialResolver"/>.</summary>
public readonly struct XmlResolvedKeyMaterial : IEquatable<XmlResolvedKeyMaterial>
{
    /// <summary>Gets the local recipient key identifier for audit logging.</summary>
    public string KeyId { get; }

    /// <summary>Gets the resolved private key handle (for example, <see cref="RSA"/>, <see cref="ECDiffieHellman"/>, or a PQ key object).</summary>
    public object PrivateKeyHandle { get; }

    /// <summary>Gets the optional algorithm URI associated with the key handle.</summary>
    public string? AlgorithmUri { get; }

    /// <summary>Gets whether the caller should dispose <see cref="PrivateKeyHandle"/> when it implements <see cref="IDisposable"/>.</summary>
    public bool OwnsKey { get; }

    /// <summary>Initializes a new <see cref="XmlResolvedKeyMaterial"/> instance.</summary>
    public XmlResolvedKeyMaterial(string keyId, object privateKeyHandle, string? algorithmUri = null, bool ownsKey = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentNullException.ThrowIfNull(privateKeyHandle);
        KeyId = keyId;
        PrivateKeyHandle = privateKeyHandle;
        AlgorithmUri = algorithmUri;
        OwnsKey = ownsKey;
    }

    /// <inheritdoc/>
    public bool Equals(XmlResolvedKeyMaterial other) =>
        string.Equals(KeyId, other.KeyId, StringComparison.Ordinal) &&
        ReferenceEquals(PrivateKeyHandle, other.PrivateKeyHandle) &&
        string.Equals(AlgorithmUri, other.AlgorithmUri, StringComparison.Ordinal) &&
        OwnsKey == other.OwnsKey;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlResolvedKeyMaterial other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(
            KeyId is null ? 0 : StringComparer.Ordinal.GetHashCode(KeyId),
            PrivateKeyHandle,
            AlgorithmUri is null ? 0 : StringComparer.Ordinal.GetHashCode(AlgorithmUri),
            OwnsKey);

    /// <summary>Compares two resolved key material descriptors for equality.</summary>
    public static bool operator ==(XmlResolvedKeyMaterial left, XmlResolvedKeyMaterial right) => left.Equals(right);

    /// <summary>Compares two resolved key material descriptors for inequality.</summary>
    public static bool operator !=(XmlResolvedKeyMaterial left, XmlResolvedKeyMaterial right) => !left.Equals(right);
}

/// <summary>Algorithm-agnostic, bounded local recipient key resolver mapping an untrusted key hint and algorithm URI to local key material.</summary>
public interface IXmlKeyMaterialResolver
{
    /// <summary>Attempts to resolve a local recipient private key handle matching <paramref name="hint"/> and <paramref name="algorithmUri"/>.</summary>
    bool TryResolveKey(XmlEncryptedKeyHint hint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey);
}

/// <summary>
/// Bounded local recipient key resolver supporting algorithm-agnostic key handles, <see cref="RSA"/>,
/// <see cref="ECDiffieHellman"/>, <see cref="X509Certificate2"/>, key rings, and bridges over legacy resolvers.
/// Caller-supplied key handles remain caller-owned and are never disposed by this resolver.
/// </summary>
public sealed class StaticKeyMaterialResolver : IXmlKeyMaterialResolver
{
    private readonly ImmutableArray<Entry> _entries;
    private readonly Entry? _defaultFallback;
    private readonly IXmlDecryptionKeyResolver? _legacyRsaResolver;
    private readonly IXmlKeyAgreementDecryptionKeyResolver? _legacyKeyAgreementResolver;

    private StaticKeyMaterialResolver(
        ImmutableArray<Entry> entries,
        Entry? defaultFallback,
        IXmlDecryptionKeyResolver? legacyRsaResolver = null,
        IXmlKeyAgreementDecryptionKeyResolver? legacyKeyAgreementResolver = null)
    {
        _entries = entries;
        _defaultFallback = defaultFallback;
        _legacyRsaResolver = legacyRsaResolver;
        _legacyKeyAgreementResolver = legacyKeyAgreementResolver;
    }

    /// <summary>Creates a resolver bound to a single borrowed algorithm-agnostic private key handle.</summary>
    public static StaticKeyMaterialResolver FromKeyHandle(object privateKeyHandle, string keyId = "default", string? algorithmUri = null, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKeyHandle);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        string? thumb = certificate is not null ? XmlSignatureCrypto.ComputeSha256Hex(certificate.RawDataMemory.Span, lowercase: true) : null;
        var entry = new Entry(keyId, privateKeyHandle, certificate: null, algorithmUri, thumb);
        return new StaticKeyMaterialResolver([entry], entry);
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="RSA"/> private key.</summary>
    public static StaticKeyMaterialResolver FromRsa(RSA privateKey, string keyId = "default", X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return FromKeyHandle(privateKey, keyId, algorithmUri: null, certificate);
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="ECDiffieHellman"/> private key.</summary>
    public static StaticKeyMaterialResolver FromEcdh(ECDiffieHellman privateKey, string keyId = "default", X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return FromKeyHandle(privateKey, keyId, algorithmUri: null, certificate);
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="MLKem"/> private key handle.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static StaticKeyMaterialResolver FromMlKem(MLKem privateKey, string keyId = "default", X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        string uri = privateKey.Algorithm == MLKemAlgorithm.MLKem512
            ? XmlSecurityAlgorithmUris.MlKem512
            : privateKey.Algorithm == MLKemAlgorithm.MLKem768
                ? XmlSecurityAlgorithmUris.MlKem768
                : privateKey.Algorithm == MLKemAlgorithm.MLKem1024
                    ? XmlSecurityAlgorithmUris.MlKem1024
                    : throw new ArgumentException($"Unsupported ML-KEM algorithm '{privateKey.Algorithm.Name}'.", nameof(privateKey));
        return FromKeyHandle(privateKey, keyId, uri, certificate);
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="X509Certificate2"/> containing a private key.</summary>
    public static StaticKeyMaterialResolver FromCertificate(X509Certificate2 certificate, string? keyId = null, string? algorithmUri = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
            throw new ArgumentException("Decryption certificate must have an associated private key.", nameof(certificate));
        string thumb = XmlSignatureCrypto.ComputeSha256Hex(certificate.RawDataMemory.Span, lowercase: true);
        var entry = new Entry(string.IsNullOrWhiteSpace(keyId) ? thumb : keyId, privateKeyHandle: null, certificate, algorithmUri, thumb);
        return new StaticKeyMaterialResolver([entry], entry);
    }

    /// <summary>Creates a rotation-capable resolver over an explicit set of named local key handles.</summary>
    public static StaticKeyMaterialResolver FromKeyRing(
        IEnumerable<(string KeyId, object PrivateKeyHandle, string? AlgorithmUri, X509Certificate2? Certificate)> keys,
        bool allowFallbackToFirstKey = false)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var builder = ImmutableArray.CreateBuilder<Entry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string keyId, object handle, string? algUri, X509Certificate2? cert) in keys)
        {
            if (string.IsNullOrWhiteSpace(keyId))
                throw new ArgumentException("Recipient key identifier cannot be null or whitespace.", nameof(keys));
            if (handle is null)
                throw new ArgumentException("Recipient key handle cannot be null.", nameof(keys));
            if (!seenIds.Add(keyId))
                throw new ArgumentException($"Duplicate recipient key identifier '{keyId}'.", nameof(keys));
            string? thumb = cert is not null ? XmlSignatureCrypto.ComputeSha256Hex(cert.RawDataMemory.Span, lowercase: true) : null;
            builder.Add(new Entry(keyId, handle, certificate: null, algUri, thumb));
        }

        if (builder.Count == 0)
            throw new ArgumentException("At least one decryption key is required.", nameof(keys));

        ImmutableArray<Entry> snapshot = builder.ToImmutable();
        return new StaticKeyMaterialResolver(snapshot, allowFallbackToFirstKey ? snapshot[0] : null);
    }

    /// <summary>Wraps an existing <see cref="IXmlDecryptionKeyResolver"/> as an <see cref="IXmlKeyMaterialResolver"/>.</summary>
    public static StaticKeyMaterialResolver FromLegacyRsaResolver(IXmlDecryptionKeyResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return new StaticKeyMaterialResolver([], defaultFallback: null, legacyRsaResolver: resolver);
    }

    /// <summary>Wraps an existing <see cref="IXmlKeyAgreementDecryptionKeyResolver"/> as an <see cref="IXmlKeyMaterialResolver"/>.</summary>
    public static StaticKeyMaterialResolver FromLegacyKeyAgreementResolver(IXmlKeyAgreementDecryptionKeyResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return new StaticKeyMaterialResolver([], defaultFallback: null, legacyKeyAgreementResolver: resolver);
    }

    /// <inheritdoc/>
    public bool TryResolveKey(XmlEncryptedKeyHint hint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithmUri);

        if (_legacyRsaResolver is not null)
        {
            if (_legacyRsaResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey rsaKey))
            {
                resolvedKey = new XmlResolvedKeyMaterial(rsaKey.KeyId, rsaKey.PrivateKey, algorithmUri, rsaKey.OwnsKey);
                return true;
            }
            resolvedKey = default;
            return false;
        }

        if (_legacyKeyAgreementResolver is not null)
        {
            if (_legacyKeyAgreementResolver.TryResolveKey(hint, out XmlResolvedKeyAgreementKey ecdhKey))
            {
                resolvedKey = new XmlResolvedKeyMaterial(ecdhKey.KeyId, ecdhKey.PrivateKey, algorithmUri, ecdhKey.OwnsKey);
                return true;
            }
            resolvedKey = default;
            return false;
        }

        if (hint.CertificateThumbprintSha256 is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].MatchesAlgorithm(algorithmUri) &&
                    _entries[i].ThumbprintSha256 is not null &&
                    string.Equals(_entries[i].ThumbprintSha256, hint.CertificateThumbprintSha256, StringComparison.Ordinal))
                {
                    return _entries[i].TryMaterialize(algorithmUri, out resolvedKey);
                }
            }
        }

        if (hint.KeyName is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].MatchesAlgorithm(algorithmUri) &&
                    string.Equals(_entries[i].KeyId, hint.KeyName, StringComparison.Ordinal))
                {
                    return _entries[i].TryMaterialize(algorithmUri, out resolvedKey);
                }
            }
        }

        if (_defaultFallback is not null && _defaultFallback.MatchesAlgorithm(algorithmUri))
            return _defaultFallback.TryMaterialize(algorithmUri, out resolvedKey);

        resolvedKey = default;
        return false;
    }

    private sealed class Entry(string keyId, object? privateKeyHandle, X509Certificate2? certificate, string? algorithmUri, string? thumbprintSha256)
    {
        public string KeyId { get; } = keyId;
        public string? ThumbprintSha256 { get; } = thumbprintSha256;

        public bool MatchesAlgorithm(string requestedUri) =>
            algorithmUri is null || string.Equals(algorithmUri, requestedUri, StringComparison.Ordinal);

        public bool TryMaterialize(string requestedUri, out XmlResolvedKeyMaterial resolved)
        {
            if (privateKeyHandle is not null)
            {
                resolved = new XmlResolvedKeyMaterial(KeyId, privateKeyHandle, algorithmUri ?? requestedUri, ownsKey: false);
                return true;
            }

            if (certificate is not null)
            {
                if (requestedUri.Contains("ecdh", StringComparison.OrdinalIgnoreCase))
                {
                    ECDiffieHellman? ecdh = certificate.GetECDiffieHellmanPrivateKey();
                    if (ecdh is not null)
                    {
                        resolved = new XmlResolvedKeyMaterial(KeyId, ecdh, requestedUri, ownsKey: true);
                        return true;
                    }
                }

                RSA? rsa = certificate.GetRSAPrivateKey();
                if (rsa is not null)
                {
                    resolved = new XmlResolvedKeyMaterial(KeyId, rsa, requestedUri, ownsKey: true);
                    return true;
                }

                ECDiffieHellman? fallbackEcdh = certificate.GetECDiffieHellmanPrivateKey();
                if (fallbackEcdh is not null)
                {
                    resolved = new XmlResolvedKeyMaterial(KeyId, fallbackEcdh, requestedUri, ownsKey: true);
                    return true;
                }

                resolved = new XmlResolvedKeyMaterial(KeyId, certificate, requestedUri, ownsKey: false);
                return true;
            }

            resolved = default;
            return false;
        }
    }
}

/// <summary>URI-keyed signature algorithm provider attached per-profile via <see cref="XmlCryptoProviderSet"/>.</summary>
public interface IXmlSignatureAlgorithmProvider
{
    /// <summary>Gets the algorithm URIs implemented by this provider.</summary>
    IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; }

    /// <summary>Returns <see langword="true"/> when this provider handles <paramref name="algorithmUri"/>.</summary>
    bool Supports(string algorithmUri);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithmUri"/> is supported by the host platform runtime.</summary>
    bool IsSupportedOnCurrentPlatform(string algorithmUri);

    /// <summary>Returns <see langword="true"/> when <c>ds:SignatureMethod</c> child parameter elements (for example, context strings) are permitted for <paramref name="algorithmUri"/>.</summary>
    bool AllowsSignatureMethodParameters(string algorithmUri) => false;

    /// <summary>Validates that a decoded signature value byte length conforms to <paramref name="algorithmUri"/> and <paramref name="keyConstraints"/>.</summary>
    bool IsSignatureLengthValid(string algorithmUri, int signatureByteLength, XmlKeyConstraintPolicy keyConstraints);

    /// <summary>Validates that <paramref name="credentials"/> satisfies <paramref name="algorithmUri"/> and <paramref name="keyConstraints"/>.</summary>
    void ValidateSigningKey(string algorithmUri, XmlSigningCredentials credentials, XmlKeyConstraintPolicy keyConstraints);

    /// <summary>Validates that <paramref name="certificate"/> satisfies <paramref name="algorithmUri"/> and <paramref name="keyConstraints"/>.</summary>
    XmlTrustDecision ValidateVerificationKey(string algorithmUri, X509Certificate2 certificate, XmlKeyConstraintPolicy keyConstraints);

    /// <summary>Signs canonical <c>ds:SignedInfo</c> UTF-8 bytes using <paramref name="algorithmUri"/> and <paramref name="credentials"/>.</summary>
    byte[] Sign(
        ReadOnlySpan<byte> canonicalSignedInfo,
        string algorithmUri,
        XmlSigningCredentials credentials,
        XmlSignatureMethodParameters? parameters = null);

    /// <summary>Verifies <paramref name="signatureBytes"/> over canonical <c>ds:SignedInfo</c> UTF-8 bytes.</summary>
    bool Verify(
        ReadOnlySpan<byte> canonicalSignedInfo,
        ReadOnlySpan<byte> signatureBytes,
        string algorithmUri,
        X509Certificate2 signerCertificate,
        XmlSignatureMethodParameters? parameters = null);
}

/// <summary>URI-keyed streaming digest algorithm provider attached per-profile via <see cref="XmlCryptoProviderSet"/>.</summary>
public interface IXmlDigestAlgorithmProvider
{
    /// <summary>Gets the digest algorithm URIs implemented by this provider.</summary>
    IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; }

    /// <summary>Returns <see langword="true"/> when this provider handles <paramref name="algorithmUri"/>.</summary>
    bool Supports(string algorithmUri);

    /// <summary>Gets the fixed digest output byte length for <paramref name="algorithmUri"/>.</summary>
    int GetDigestByteLength(string algorithmUri);

    /// <summary>Creates a streaming <see cref="IncrementalHash"/> instance for <paramref name="algorithmUri"/>.</summary>
    IncrementalHash CreateIncrementalHash(string algorithmUri);

    /// <summary>Computes a one-shot digest into <paramref name="destination"/>.</summary>
    bool TryComputeHash(string algorithmUri, ReadOnlySpan<byte> data, Span<byte> destination, out int bytesWritten);
}

/// <summary>URI-keyed key transport, key agreement, or KEM provider attached per-profile via <see cref="XmlCryptoProviderSet"/>.</summary>
public interface IXmlKeyManagementProvider
{
    /// <summary>Gets the key management algorithm URIs implemented by this provider.</summary>
    IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; }

    /// <summary>Gets the key establishment mechanism implemented by this provider.</summary>
    XmlKeyManagementMode Mode { get; }

    /// <summary>Returns <see langword="true"/> when this provider handles <paramref name="algorithmUri"/>.</summary>
    bool Supports(string algorithmUri);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithmUri"/> is supported by the host platform runtime.</summary>
    bool IsSupportedOnCurrentPlatform(string algorithmUri);

    /// <summary>Wraps or encapsulates <paramref name="cek"/> for <paramref name="recipient"/>.</summary>
    XmlWrappedKeyResult WrapKey(
        ReadOnlySpan<byte> cek,
        string algorithmUri,
        XmlEncryptionRecipient recipient,
        XmlKeyManagementContext context);

    /// <summary>Unwraps or decapsulates a content encryption key into <paramref name="cekDestination"/>.</summary>
    string UnwrapKey(
        XmlEncryptedKeyWireData wireData,
        XmlEncryptedKeyHint hint,
        IXmlKeyMaterialResolver keyResolver,
        Span<byte> cekDestination,
        XmlKeyManagementContext context);
}

/// <summary>URI-keyed content encryption provider attached per-profile via <see cref="XmlCryptoProviderSet"/>.</summary>
public interface IXmlContentEncryptionProvider
{
    /// <summary>Gets the content encryption algorithm URIs implemented by this provider.</summary>
    IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms { get; }

    /// <summary>Returns <see langword="true"/> when this provider handles <paramref name="algorithmUri"/>.</summary>
    bool Supports(string algorithmUri);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithmUri"/> is supported by the host platform runtime.</summary>
    bool IsSupportedOnCurrentPlatform(string algorithmUri);

    /// <summary>Returns <see langword="true"/> when <paramref name="algorithmUri"/> provides authenticated encryption (AEAD).</summary>
    bool IsAuthenticatedEncryption(string algorithmUri);

    /// <summary>Gets the required content encryption key byte length for <paramref name="algorithmUri"/>.</summary>
    int GetKeyByteLength(string algorithmUri);

    /// <summary>Encrypts <paramref name="plaintext"/> using <paramref name="key"/> and returns wire ciphertext bytes.</summary>
    byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri);

    /// <summary>Decrypts <paramref name="ciphertext"/> into <paramref name="plaintextDestination"/> and returns the plaintext byte count.</summary>
    int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination);
}

/// <summary>Pluggable bounded <c>ds:KeyInfo</c> child-element parser returning DER SubjectPublicKeyInfo bytes.</summary>
public interface IXmlKeyInfoParser
{
    /// <summary>Returns <see langword="true"/> when this parser recognizes the element expanded name.</summary>
    bool CanParse(ReadOnlySpan<byte> namespaceUriUtf8, ReadOnlySpan<byte> localNameUtf8);

    /// <summary>Attempts to parse the bounded XML element into DER-encoded SubjectPublicKeyInfo bytes enforcing <paramref name="keyConstraints"/>.</summary>
    bool TryParsePublicKeySpki(
        ReadOnlySpan<byte> elementXmlUtf8,
        XmlKeyConstraintPolicy keyConstraints,
        out byte[] subjectPublicKeyInfoDer);
}

/// <summary>
/// Immutable, per-profile set of URI-keyed cryptographic providers and <c>ds:KeyInfo</c> parsers.
/// Deliberately provides no global or static mutable registry.
/// </summary>
public sealed class XmlCryptoProviderSet
{
    private readonly FrozenDictionary<string, IXmlSignatureAlgorithmProvider> _signatureProviders;
    private readonly FrozenDictionary<string, IXmlDigestAlgorithmProvider> _digestProviders;
    private readonly FrozenDictionary<string, IXmlKeyManagementProvider> _keyManagementProviders;
    private readonly FrozenDictionary<string, IXmlContentEncryptionProvider> _contentEncryptionProviders;
    private readonly ImmutableArray<IXmlKeyInfoParser> _keyInfoParsers;
    private readonly FrozenDictionary<string, XmlAlgorithmUri> _descriptors;

    /// <summary>Gets an empty provider set.</summary>
    public static XmlCryptoProviderSet Empty { get; } = new(
        FrozenDictionary<string, IXmlSignatureAlgorithmProvider>.Empty,
        FrozenDictionary<string, IXmlDigestAlgorithmProvider>.Empty,
        FrozenDictionary<string, IXmlKeyManagementProvider>.Empty,
        FrozenDictionary<string, IXmlContentEncryptionProvider>.Empty,
        [],
        FrozenDictionary<string, XmlAlgorithmUri>.Empty);

    /// <summary>Gets whether this provider set contains zero providers and parsers.</summary>
    public bool IsEmpty =>
        _signatureProviders.Count == 0 &&
        _digestProviders.Count == 0 &&
        _keyManagementProviders.Count == 0 &&
        _contentEncryptionProviders.Count == 0 &&
        _keyInfoParsers.IsEmpty;

    /// <summary>Gets all registered signature algorithm providers.</summary>
    public IEnumerable<IXmlSignatureAlgorithmProvider> SignatureProviders => _signatureProviders.Values.Distinct();

    /// <summary>Gets all registered digest algorithm providers.</summary>
    public IEnumerable<IXmlDigestAlgorithmProvider> DigestProviders => _digestProviders.Values.Distinct();

    /// <summary>Gets all registered key management providers.</summary>
    public IEnumerable<IXmlKeyManagementProvider> KeyManagementProviders => _keyManagementProviders.Values.Distinct();

    /// <summary>Gets all registered content encryption providers.</summary>
    public IEnumerable<IXmlContentEncryptionProvider> ContentEncryptionProviders => _contentEncryptionProviders.Values.Distinct();

    /// <summary>Gets all registered pluggable <c>ds:KeyInfo</c> parsers.</summary>
    public IReadOnlyList<IXmlKeyInfoParser> KeyInfoParsers => _keyInfoParsers;

    private XmlCryptoProviderSet(
        FrozenDictionary<string, IXmlSignatureAlgorithmProvider> signatureProviders,
        FrozenDictionary<string, IXmlDigestAlgorithmProvider> digestProviders,
        FrozenDictionary<string, IXmlKeyManagementProvider> keyManagementProviders,
        FrozenDictionary<string, IXmlContentEncryptionProvider> contentEncryptionProviders,
        ImmutableArray<IXmlKeyInfoParser> keyInfoParsers,
        FrozenDictionary<string, XmlAlgorithmUri> descriptors)
    {
        _signatureProviders = signatureProviders;
        _digestProviders = digestProviders;
        _keyManagementProviders = keyManagementProviders;
        _contentEncryptionProviders = contentEncryptionProviders;
        _keyInfoParsers = keyInfoParsers;
        _descriptors = descriptors;
    }

    /// <summary>Returns a new provider set with <paramref name="provider"/> registered for all URIs it declares.</summary>
    public XmlCryptoProviderSet WithSignatureProvider(IXmlSignatureAlgorithmProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        (FrozenDictionary<string, IXmlSignatureAlgorithmProvider> map, FrozenDictionary<string, XmlAlgorithmUri> desc) =
            Register(_signatureProviders, _descriptors, provider, provider.SupportedAlgorithms, nameof(provider));
        return new(map, _digestProviders, _keyManagementProviders, _contentEncryptionProviders, _keyInfoParsers, desc);
    }

    /// <summary>Returns a new provider set with <paramref name="provider"/> registered for all digest URIs it declares.</summary>
    public XmlCryptoProviderSet WithDigestProvider(IXmlDigestAlgorithmProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        (FrozenDictionary<string, IXmlDigestAlgorithmProvider> map, FrozenDictionary<string, XmlAlgorithmUri> desc) =
            Register(_digestProviders, _descriptors, provider, provider.SupportedAlgorithms, nameof(provider));
        return new(_signatureProviders, map, _keyManagementProviders, _contentEncryptionProviders, _keyInfoParsers, desc);
    }

    /// <summary>Returns a new provider set with <paramref name="provider"/> registered for all key management URIs it declares.</summary>
    public XmlCryptoProviderSet WithKeyManagementProvider(IXmlKeyManagementProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        (FrozenDictionary<string, IXmlKeyManagementProvider> map, FrozenDictionary<string, XmlAlgorithmUri> desc) =
            Register(_keyManagementProviders, _descriptors, provider, provider.SupportedAlgorithms, nameof(provider));
        return new(_signatureProviders, _digestProviders, map, _contentEncryptionProviders, _keyInfoParsers, desc);
    }

    /// <summary>Returns a new provider set with <paramref name="provider"/> registered for all content encryption URIs it declares.</summary>
    public XmlCryptoProviderSet WithContentEncryptionProvider(IXmlContentEncryptionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        (FrozenDictionary<string, IXmlContentEncryptionProvider> map, FrozenDictionary<string, XmlAlgorithmUri> desc) =
            Register(_contentEncryptionProviders, _descriptors, provider, provider.SupportedAlgorithms, nameof(provider));
        return new(_signatureProviders, _digestProviders, _keyManagementProviders, map, _keyInfoParsers, desc);
    }

    /// <summary>Returns a new provider set with <paramref name="parser"/> appended.</summary>
    public XmlCryptoProviderSet WithKeyInfoParser(IXmlKeyInfoParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        return new(_signatureProviders, _digestProviders, _keyManagementProviders, _contentEncryptionProviders, _keyInfoParsers.Add(parser), _descriptors);
    }

    /// <summary>Merges two provider sets fail-closed, throwing <see cref="ArgumentException"/> on any duplicate algorithm URI registration.</summary>
    public XmlCryptoProviderSet Merge(XmlCryptoProviderSet other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.IsEmpty)
            return this;
        if (IsEmpty)
            return other;

        Dictionary<string, IXmlSignatureAlgorithmProvider> sigs = new(_signatureProviders, StringComparer.Ordinal);
        Dictionary<string, IXmlDigestAlgorithmProvider> digs = new(_digestProviders, StringComparer.Ordinal);
        Dictionary<string, IXmlKeyManagementProvider> km = new(_keyManagementProviders, StringComparer.Ordinal);
        Dictionary<string, IXmlContentEncryptionProvider> enc = new(_contentEncryptionProviders, StringComparer.Ordinal);
        Dictionary<string, XmlAlgorithmUri> desc = new(_descriptors, StringComparer.Ordinal);

        foreach (KeyValuePair<string, IXmlSignatureAlgorithmProvider> kvp in other._signatureProviders)
        {
            if (!sigs.TryAdd(kvp.Key, kvp.Value))
                throw new ArgumentException($"Duplicate signature algorithm URI registration '{kvp.Key}'.", nameof(other));
        }
        foreach (KeyValuePair<string, IXmlDigestAlgorithmProvider> kvp in other._digestProviders)
        {
            if (!digs.TryAdd(kvp.Key, kvp.Value))
                throw new ArgumentException($"Duplicate digest algorithm URI registration '{kvp.Key}'.", nameof(other));
        }
        foreach (KeyValuePair<string, IXmlKeyManagementProvider> kvp in other._keyManagementProviders)
        {
            if (!km.TryAdd(kvp.Key, kvp.Value))
                throw new ArgumentException($"Duplicate key management algorithm URI registration '{kvp.Key}'.", nameof(other));
        }
        foreach (KeyValuePair<string, IXmlContentEncryptionProvider> kvp in other._contentEncryptionProviders)
        {
            if (!enc.TryAdd(kvp.Key, kvp.Value))
                throw new ArgumentException($"Duplicate content encryption algorithm URI registration '{kvp.Key}'.", nameof(other));
        }
        foreach (KeyValuePair<string, XmlAlgorithmUri> kvp in other._descriptors)
        {
            desc.TryAdd(kvp.Key, kvp.Value);
        }

        ImmutableArray<IXmlKeyInfoParser> parsers = _keyInfoParsers.AddRange(other._keyInfoParsers);
        return new(
            sigs.Count == 0 ? FrozenDictionary<string, IXmlSignatureAlgorithmProvider>.Empty : sigs.ToFrozenDictionary(StringComparer.Ordinal),
            digs.Count == 0 ? FrozenDictionary<string, IXmlDigestAlgorithmProvider>.Empty : digs.ToFrozenDictionary(StringComparer.Ordinal),
            km.Count == 0 ? FrozenDictionary<string, IXmlKeyManagementProvider>.Empty : km.ToFrozenDictionary(StringComparer.Ordinal),
            enc.Count == 0 ? FrozenDictionary<string, IXmlContentEncryptionProvider>.Empty : enc.ToFrozenDictionary(StringComparer.Ordinal),
            parsers,
            desc.Count == 0 ? FrozenDictionary<string, XmlAlgorithmUri>.Empty : desc.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>Looks up a registered signature algorithm provider by exact ordinal URI.</summary>
    public bool TryGetSignatureProvider(string? algorithmUri, out IXmlSignatureAlgorithmProvider? provider)
    {
        if (string.IsNullOrEmpty(algorithmUri))
        {
            provider = null;
            return false;
        }
        return _signatureProviders.TryGetValue(algorithmUri, out provider);
    }

    /// <summary>Looks up a registered digest algorithm provider by exact ordinal URI.</summary>
    public bool TryGetDigestProvider(string? algorithmUri, out IXmlDigestAlgorithmProvider? provider)
    {
        if (string.IsNullOrEmpty(algorithmUri))
        {
            provider = null;
            return false;
        }
        return _digestProviders.TryGetValue(algorithmUri, out provider);
    }

    /// <summary>Looks up a registered key management provider by exact ordinal URI.</summary>
    public bool TryGetKeyManagementProvider(string? algorithmUri, out IXmlKeyManagementProvider? provider)
    {
        if (string.IsNullOrEmpty(algorithmUri))
        {
            provider = null;
            return false;
        }
        return _keyManagementProviders.TryGetValue(algorithmUri, out provider);
    }

    /// <summary>Looks up a registered content encryption provider by exact ordinal URI.</summary>
    public bool TryGetContentEncryptionProvider(string? algorithmUri, out IXmlContentEncryptionProvider? provider)
    {
        if (string.IsNullOrEmpty(algorithmUri))
        {
            provider = null;
            return false;
        }
        return _contentEncryptionProviders.TryGetValue(algorithmUri, out provider);
    }

    /// <summary>Looks up metadata registered for <paramref name="algorithmUri"/>.</summary>
    public bool TryGetDescriptor(string? algorithmUri, out XmlAlgorithmUri descriptor)
    {
        if (string.IsNullOrEmpty(algorithmUri))
        {
            descriptor = default;
            return false;
        }
        return _descriptors.TryGetValue(algorithmUri, out descriptor);
    }

    private static (FrozenDictionary<string, TProvider>, FrozenDictionary<string, XmlAlgorithmUri>) Register<TProvider>(
        FrozenDictionary<string, TProvider> existing,
        FrozenDictionary<string, XmlAlgorithmUri> descriptors,
        TProvider provider,
        IReadOnlyList<XmlAlgorithmUri> supported,
        string paramName)
    {
        ArgumentNullException.ThrowIfNull(supported, paramName);
        if (supported.Count == 0)
            throw new ArgumentException("Provider must declare at least one supported algorithm URI.", paramName);

        Dictionary<string, TProvider> mapBuilder = new(existing, StringComparer.Ordinal);
        Dictionary<string, XmlAlgorithmUri> descBuilder = new(descriptors, StringComparer.Ordinal);
        for (int i = 0; i < supported.Count; i++)
        {
            XmlAlgorithmUri alg = supported[i];
            if (string.IsNullOrWhiteSpace(alg.Value))
                throw new ArgumentException("Provider algorithm URI cannot be null or whitespace.", paramName);
            if (!mapBuilder.TryAdd(alg.Value, provider))
                throw new ArgumentException($"Duplicate algorithm URI registration '{alg.Value}'.", paramName);
            descBuilder[alg.Value] = alg;
        }

        return (mapBuilder.ToFrozenDictionary(StringComparer.Ordinal), descBuilder.ToFrozenDictionary(StringComparer.Ordinal));
    }
}

/// <summary>Algorithm-agnostic evaluation context passed to <see cref="IXmlSignerTrustPolicy.EvaluateSigner(XmlSignerEvaluationContext)"/>.</summary>
public sealed class XmlSignerEvaluationContext
{
    /// <summary>Gets the cryptographically verified signer X.509 certificate.</summary>
    public X509Certificate2 VerifiedCertificate { get; }

    /// <summary>Gets the exact ordinal signature algorithm URI.</summary>
    public string AlgorithmUri { get; }

    /// <summary>Gets the corresponding built-in <see cref="XmlSignatureAlgorithm"/> when applicable, or <see langword="null"/> for provider-only URIs.</summary>
    public XmlSignatureAlgorithm? BuiltInAlgorithm { get; }

    /// <summary>Gets the enforced key-strength constraints.</summary>
    public XmlKeyConstraintPolicy KeyConstraints { get; }

    /// <summary>Gets the profile-scoped provider set.</summary>
    public XmlCryptoProviderSet Providers { get; }

    private readonly X509KeyUsageFlags _requiredKeyUsage = X509KeyUsageFlags.DigitalSignature;
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _untrustedIntermediateCertificatesDer = [];

    /// <summary>Gets the X.509 KeyUsage bit required for this signature verification (defaults to <see cref="X509KeyUsageFlags.DigitalSignature"/>; CRL verification uses <see cref="X509KeyUsageFlags.CrlSign"/>).</summary>
    public X509KeyUsageFlags RequiredKeyUsage
    {
        get => _requiredKeyUsage;
        init
        {
            if (value == X509KeyUsageFlags.None)
                throw new ArgumentOutOfRangeException(nameof(value), "RequiredKeyUsage cannot be X509KeyUsageFlags.None.");
            _requiredKeyUsage = value;
        }
    }

    /// <summary>
    /// Gets or initializes optional untrusted intermediate X.509 certificate DER bytes extracted from message <c>ds:KeyInfo</c>
    /// for chain building only (never treated as trust anchors).
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> UntrustedIntermediateCertificatesDer
    {
        get => _untrustedIntermediateCertificatesDer;
        init
        {
            if (value is null || value.Count == 0)
            {
                _untrustedIntermediateCertificatesDer = [];
                return;
            }

            var copy = new ReadOnlyMemory<byte>[value.Count];
            for (int i = 0; i < value.Count; i++)
                copy[i] = value[i].IsEmpty ? ReadOnlyMemory<byte>.Empty : value[i].ToArray();
            _untrustedIntermediateCertificatesDer = copy;
        }
    }

    /// <summary>Initializes a new <see cref="XmlSignerEvaluationContext"/>.</summary>
    public XmlSignerEvaluationContext(
        X509Certificate2 verifiedCertificate,
        string algorithmUri,
        XmlSignatureAlgorithm? builtInAlgorithm,
        XmlKeyConstraintPolicy keyConstraints,
        XmlCryptoProviderSet? providers = null)
    {
        ArgumentNullException.ThrowIfNull(verifiedCertificate);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithmUri);
        ArgumentNullException.ThrowIfNull(keyConstraints);
        VerifiedCertificate = verifiedCertificate;
        AlgorithmUri = algorithmUri;
        BuiltInAlgorithm = builtInAlgorithm;
        KeyConstraints = keyConstraints;
        Providers = providers ?? XmlCryptoProviderSet.Empty;
    }
}
