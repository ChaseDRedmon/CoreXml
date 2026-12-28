using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using CoreXml.Internal;
using CoreXml.Serialization;

namespace CoreXml.Cryptography;

/// <summary>Specifies whether XML Encryption 1.1 replaces an entire element or only its inner content.</summary>
public enum XmlEncryptionMode
{
    /// <summary>Replaces the entire selected element (<c>http://www.w3.org/2001/04/xmlenc#Element</c>), including root elements.</summary>
    Element = 1,

    /// <summary>Replaces only the child nodes and text inside the selected element (<c>http://www.w3.org/2001/04/xmlenc#Content</c>).</summary>
    Content = 2,
}

/// <summary>
/// Opt-in extensibility hook for non-BCL key agreement algorithms (such as X25519).
/// Implementations must derive shared secrets safely and clear temporary sensitive buffers.
/// </summary>
public interface IXmlKeyAgreementProvider
{
    /// <summary>Returns <see langword="true"/> when this provider implements <paramref name="algorithm"/>.</summary>
    bool Supports(XmlKeyManagementAlgorithm algorithm);

    /// <summary>Performs sender-side ephemeral key agreement, returning the shared secret, originator public key bytes, and named curve OID.</summary>
    (byte[] SharedSecret, byte[] OriginatorPublicKey, string NamedCurveOid) DeriveSenderSecret(
        XmlKeyManagementAlgorithm algorithm,
        XmlEncryptionRecipient recipient);

    /// <summary>Performs recipient-side key agreement from the originator public key and recipient key hint.</summary>
    byte[] DeriveRecipientSecret(
        XmlKeyManagementAlgorithm algorithm,
        ReadOnlySpan<byte> originatorPublicKey,
        string? originatorCurveOid,
        XmlEncryptedKeyHint recipientHint);
}

/// <summary>
/// Borrowed recipient public key for XML Encryption 1.1 key transport (<c>xenc:EncryptedKey</c>) or key agreement (<c>xenc:AgreementMethod</c>).
/// Caller-supplied <see cref="RSA"/>, <see cref="ECDiffieHellman"/> keys and <see cref="X509Certificate2"/> instances are never exported or disposed by this library.
/// </summary>
public sealed class XmlEncryptionRecipient
{
    /// <summary>Gets the borrowed RSA public key, if supplied directly.</summary>
    public RSA? RsaPublicKey { get; }

    /// <summary>Gets the borrowed ECDH public key, if supplied directly.</summary>
    public ECDiffieHellman? EcdhPublicKey { get; }

    /// <summary>Gets the optional borrowed recipient <see cref="X509Certificate2"/>.</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>Gets the optional explicit <c>ds:KeyName</c> recipient identifier hint.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the optional algorithm-agnostic borrowed recipient public key handle (for example, <c>MLKem</c> or a custom provider handle).</summary>
    public object? KeyHandle { get; }

    /// <summary>Gets the optional algorithm URI associated with <see cref="KeyHandle"/>.</summary>
    public string? KeyAlgorithmUri { get; }

    private XmlEncryptionRecipient(
        RSA? rsaPublicKey,
        ECDiffieHellman? ecdhPublicKey,
        X509Certificate2? certificate,
        string? keyName,
        object? keyHandle = null,
        string? keyAlgorithmUri = null)
    {
        if (keyName is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
            if (!XmlName.IsValidXmlChars(keyName))
                throw new ArgumentException("Recipient KeyName contains invalid XML characters.", nameof(keyName));
        }

        RsaPublicKey = rsaPublicKey;
        EcdhPublicKey = ecdhPublicKey;
        Certificate = certificate;
        KeyName = keyName;
        KeyHandle = keyHandle;
        KeyAlgorithmUri = keyAlgorithmUri;
    }

    /// <summary>Creates a recipient backed by an algorithm-agnostic borrowed public key handle.</summary>
    public static XmlEncryptionRecipient FromKeyHandle(object publicKeyHandle, string algorithmUri, string? keyName = null, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(publicKeyHandle);
        ArgumentException.ThrowIfNullOrWhiteSpace(algorithmUri);
        return new XmlEncryptionRecipient(
            rsaPublicKey: publicKeyHandle as RSA,
            ecdhPublicKey: publicKeyHandle as ECDiffieHellman,
            certificate,
            keyName,
            keyHandle: publicKeyHandle,
            keyAlgorithmUri: algorithmUri);
    }

    /// <summary>Creates a recipient backed by a borrowed <see cref="MLKem"/> public key handle.</summary>
    [System.Diagnostics.CodeAnalysis.Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
    public static XmlEncryptionRecipient FromMlKem(MLKem publicKey, string? keyName = null, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        string uri = publicKey.Algorithm == MLKemAlgorithm.MLKem512
            ? XmlSecurityAlgorithmUris.MlKem512
            : publicKey.Algorithm == MLKemAlgorithm.MLKem768
                ? XmlSecurityAlgorithmUris.MlKem768
                : publicKey.Algorithm == MLKemAlgorithm.MLKem1024
                    ? XmlSecurityAlgorithmUris.MlKem1024
                    : throw new ArgumentException($"Unsupported ML-KEM algorithm '{publicKey.Algorithm.Name}'.", nameof(publicKey));
        return FromKeyHandle(publicKey, uri, keyName, certificate);
    }

    /// <summary>Creates a recipient backed by a borrowed <see cref="X509Certificate2"/> public key.</summary>
    public static XmlEncryptionRecipient FromCertificate(X509Certificate2 certificate, string? keyName = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return new XmlEncryptionRecipient(rsaPublicKey: null, ecdhPublicKey: null, certificate, keyName);
    }

    /// <summary>Creates a recipient backed by a borrowed <see cref="RSA"/> public key handle.</summary>
    public static XmlEncryptionRecipient FromRsaPublicKey(RSA publicKey, string? keyName = null, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return new XmlEncryptionRecipient(publicKey, ecdhPublicKey: null, certificate, keyName);
    }

    /// <summary>Creates a recipient backed by a borrowed <see cref="ECDiffieHellman"/> public key handle (NIST P-256/P-384/P-521).</summary>
    public static XmlEncryptionRecipient FromEcdhPublicKey(ECDiffieHellman publicKey, string? keyName = null, X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        return new XmlEncryptionRecipient(rsaPublicKey: null, publicKey, certificate, keyName);
    }

    /// <summary>Creates a recipient backed by a borrowed EC <see cref="X509Certificate2"/> public key for ECDH-ES key agreement.</summary>
    public static XmlEncryptionRecipient FromEcdhCertificate(X509Certificate2 certificate, string? keyName = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return new XmlEncryptionRecipient(rsaPublicKey: null, ecdhPublicKey: null, certificate, keyName);
    }

    internal RSA AcquirePublicRsaHandle(out bool shouldDispose)
    {
        if (RsaPublicKey is not null)
        {
            shouldDispose = false;
            return RsaPublicKey;
        }

        RSA? key = (Certificate?.GetRSAPublicKey()) ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_RECIPIENT_KEY_UNAVAILABLE");
        shouldDispose = true;
        return key;
    }

    internal ECDiffieHellman AcquirePublicEcdhHandle(out bool shouldDispose)
    {
        if (EcdhPublicKey is not null)
        {
            shouldDispose = false;
            return EcdhPublicKey;
        }

        ECDiffieHellman? key = (Certificate?.GetECDiffieHellmanPublicKey()) ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_RECIPIENT_KEY_UNAVAILABLE");
        shouldDispose = true;
        return key;
    }
}

/// <summary>Untrusted recipient key hint extracted from <c>xenc:EncryptedKey/ds:KeyInfo</c>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlEncryptedKeyHint : IEquatable<XmlEncryptedKeyHint>
{
    /// <summary>Gets the optional <c>ds:KeyName</c> text from <c>xenc:EncryptedKey/ds:KeyInfo</c>.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the optional DER bytes of the first <c>ds:X509Certificate</c> in <c>xenc:EncryptedKey/ds:KeyInfo</c>.</summary>
    public ReadOnlyMemory<byte> CertificateDer { get; }

    /// <summary>Gets the lowercase SHA-256 hex thumbprint of <see cref="CertificateDer"/>, or <see langword="null"/> if absent.</summary>
    public string? CertificateThumbprintSha256 { get; }

    /// <summary>Gets an empty recipient hint.</summary>
    public static XmlEncryptedKeyHint Empty => default;

    /// <summary>Initializes a new <see cref="XmlEncryptedKeyHint"/>.</summary>
    public XmlEncryptedKeyHint(string? keyName, ReadOnlyMemory<byte> certificateDer)
    {
        KeyName = string.IsNullOrWhiteSpace(keyName) ? null : keyName;
        CertificateDer = certificateDer;
        CertificateThumbprintSha256 = certificateDer.IsEmpty
            ? null
            : StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(certificateDer.Span);
    }

    /// <inheritdoc/>
    public bool Equals(XmlEncryptedKeyHint other) =>
        string.Equals(KeyName, other.KeyName, StringComparison.Ordinal) &&
        string.Equals(CertificateThumbprintSha256, other.CertificateThumbprintSha256, StringComparison.Ordinal) &&
        CertificateDer.Span.SequenceEqual(other.CertificateDer.Span);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlEncryptedKeyHint other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(KeyName, StringComparer.Ordinal);
        hash.Add(CertificateThumbprintSha256, StringComparer.Ordinal);
        hash.AddBytes(CertificateDer.Span);
        return hash.ToHashCode();
    }

    /// <summary>Compares two <see cref="XmlEncryptedKeyHint"/> values for equality.</summary>
    public static bool operator ==(XmlEncryptedKeyHint left, XmlEncryptedKeyHint right) => left.Equals(right);

    /// <summary>Compares two <see cref="XmlEncryptedKeyHint"/> values for inequality.</summary>
    public static bool operator !=(XmlEncryptedKeyHint left, XmlEncryptedKeyHint right) => !left.Equals(right);
}

/// <summary>
/// Represents a locally resolved RSA decryption key returned by <see cref="IXmlDecryptionKeyResolver"/>.
/// Callers may return a borrowed handle (<see cref="OwnsKey"/> = <see langword="false"/>) or a per-call handle to be disposed after unwrapping.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlResolvedDecryptionKey : IEquatable<XmlResolvedDecryptionKey>
{
    /// <summary>Gets the local recipient key identifier (for audit logging; does not authenticate sender identity).</summary>
    public string KeyId { get; }

    /// <summary>Gets the RSA private key handle used for RSA-OAEP unwrapping.</summary>
    public RSA PrivateKey { get; }

    /// <summary>Gets whether <see cref="XmlEncryption"/> should dispose <see cref="PrivateKey"/> after unwrapping completes.</summary>
    public bool OwnsKey { get; }

    /// <summary>Initializes a resolved local decryption key.</summary>
    public XmlResolvedDecryptionKey(string keyId, RSA privateKey, bool ownsKey = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentNullException.ThrowIfNull(privateKey);
        KeyId = keyId;
        PrivateKey = privateKey;
        OwnsKey = ownsKey;
    }

    /// <inheritdoc/>
    public bool Equals(XmlResolvedDecryptionKey other) =>
        string.Equals(KeyId, other.KeyId, StringComparison.Ordinal) &&
        ReferenceEquals(PrivateKey, other.PrivateKey) &&
        OwnsKey == other.OwnsKey;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlResolvedDecryptionKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(
            KeyId is null ? 0 : StringComparer.Ordinal.GetHashCode(KeyId),
            PrivateKey,
            OwnsKey);

    /// <summary>Compares two <see cref="XmlResolvedDecryptionKey"/> values for equality.</summary>
    public static bool operator ==(XmlResolvedDecryptionKey left, XmlResolvedDecryptionKey right) => left.Equals(right);

    /// <summary>Compares two <see cref="XmlResolvedDecryptionKey"/> values for inequality.</summary>
    public static bool operator !=(XmlResolvedDecryptionKey left, XmlResolvedDecryptionKey right) => !left.Equals(right);
}

/// <summary>
/// Bounded, local-only key resolver mapping an untrusted <see cref="XmlEncryptedKeyHint"/> to an explicitly configured local recipient private key.
/// Implementations must never perform network, filesystem, or recursive XML fetches.
/// </summary>
public interface IXmlDecryptionKeyResolver
{
    /// <summary>Attempts to resolve a local recipient RSA private key for <paramref name="hint"/>.</summary>
    bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedDecryptionKey resolvedKey);
}

/// <summary>
/// Represents a locally resolved ECDH decryption key returned by <see cref="IXmlKeyAgreementDecryptionKeyResolver"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlResolvedKeyAgreementKey : IEquatable<XmlResolvedKeyAgreementKey>
{
    /// <summary>Gets the local recipient key identifier (for audit logging; does not authenticate sender identity).</summary>
    public string KeyId { get; }

    /// <summary>Gets the ECDH private key handle used for ECDH-ES key agreement.</summary>
    public ECDiffieHellman PrivateKey { get; }

    /// <summary>Gets whether <see cref="XmlEncryption"/> should dispose <see cref="PrivateKey"/> after key agreement completes.</summary>
    public bool OwnsKey { get; }

    /// <summary>Initializes a resolved local ECDH decryption key.</summary>
    public XmlResolvedKeyAgreementKey(string keyId, ECDiffieHellman privateKey, bool ownsKey = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentNullException.ThrowIfNull(privateKey);
        KeyId = keyId;
        PrivateKey = privateKey;
        OwnsKey = ownsKey;
    }

    /// <inheritdoc/>
    public bool Equals(XmlResolvedKeyAgreementKey other) =>
        string.Equals(KeyId, other.KeyId, StringComparison.Ordinal) &&
        ReferenceEquals(PrivateKey, other.PrivateKey) &&
        OwnsKey == other.OwnsKey;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlResolvedKeyAgreementKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(
            KeyId is null ? 0 : StringComparer.Ordinal.GetHashCode(KeyId),
            PrivateKey,
            OwnsKey);

    /// <summary>Compares two <see cref="XmlResolvedKeyAgreementKey"/> values for equality.</summary>
    public static bool operator ==(XmlResolvedKeyAgreementKey left, XmlResolvedKeyAgreementKey right) => left.Equals(right);

    /// <summary>Compares two <see cref="XmlResolvedKeyAgreementKey"/> values for inequality.</summary>
    public static bool operator !=(XmlResolvedKeyAgreementKey left, XmlResolvedKeyAgreementKey right) => !left.Equals(right);
}

/// <summary>
/// Bounded, local-only key resolver mapping an untrusted <see cref="XmlEncryptedKeyHint"/> to an explicitly configured local recipient ECDH private key.
/// </summary>
public interface IXmlKeyAgreementDecryptionKeyResolver
{
    /// <summary>Attempts to resolve a local recipient ECDH private key for <paramref name="hint"/>.</summary>
    bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedKeyAgreementKey resolvedKey);
}

/// <summary>
/// Bounded local recipient key resolver supporting explicit key rotation across one or more borrowed ECDH private keys or certificates.
/// Caller-supplied <see cref="ECDiffieHellman"/> and <see cref="X509Certificate2"/> instances remain caller-owned and are never disposed by this resolver.
/// </summary>
public sealed class StaticEcdhDecryptionKeyResolver : IXmlKeyAgreementDecryptionKeyResolver
{
    private readonly ImmutableArray<Entry> _entries;
    private readonly Entry? _defaultFallback;

    private StaticEcdhDecryptionKeyResolver(ImmutableArray<Entry> entries, Entry? defaultFallback)
    {
        _entries = entries;
        _defaultFallback = defaultFallback;
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="ECDiffieHellman"/> private key.</summary>
    public static StaticEcdhDecryptionKeyResolver FromEcdh(ECDiffieHellman privateKey, string keyId = "default", X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        string? thumb = certificate is not null ? StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(certificate.RawDataMemory.Span) : null;
        var entry = new Entry(keyId, privateKey, certificate: null, thumb);
        return new StaticEcdhDecryptionKeyResolver([entry], entry);
    }

    /// <summary>Creates a resolver bound to a single borrowed EC <see cref="X509Certificate2"/> containing a private key.</summary>
    public static StaticEcdhDecryptionKeyResolver FromCertificate(X509Certificate2 certificate, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
            throw new ArgumentException("Decryption certificate must have an associated private key.", nameof(certificate));
        string thumb = StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(certificate.RawDataMemory.Span);
        var entry = new Entry(string.IsNullOrWhiteSpace(keyId) ? thumb : keyId, privateKey: null, certificate, thumb);
        return new StaticEcdhDecryptionKeyResolver([entry], entry);
    }

    /// <summary>Creates a rotation-capable resolver over an explicit set of named local ECDH keys.</summary>
    public static StaticEcdhDecryptionKeyResolver FromKeyRing(
        IEnumerable<(string KeyId, ECDiffieHellman PrivateKey, X509Certificate2? Certificate)> keys,
        bool allowFallbackToFirstKey = false)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var builder = ImmutableArray.CreateBuilder<Entry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string keyId, ECDiffieHellman privateKey, X509Certificate2? cert) in keys)
        {
            if (string.IsNullOrWhiteSpace(keyId))
                throw new ArgumentException("Recipient key identifier cannot be null or whitespace.", nameof(keys));
            if (privateKey is null)
                throw new ArgumentException("Recipient ECDH private key cannot be null.", nameof(keys));
            if (!seenIds.Add(keyId))
                throw new ArgumentException($"Duplicate recipient key identifier '{keyId}'.", nameof(keys));
            string? thumb = cert is not null ? StaticRsaDecryptionKeyResolver.ComputeSha256HexLower(cert.RawDataMemory.Span) : null;
            builder.Add(new Entry(keyId, privateKey, certificate: null, thumb));
        }

        if (builder.Count == 0)
            throw new ArgumentException("At least one decryption key is required.", nameof(keys));

        ImmutableArray<Entry> snapshot = builder.ToImmutable();
        return new StaticEcdhDecryptionKeyResolver(snapshot, allowFallbackToFirstKey ? snapshot[0] : null);
    }

    /// <inheritdoc />
    public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedKeyAgreementKey resolvedKey)
    {
        if (hint.CertificateThumbprintSha256 is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].ThumbprintSha256 is not null &&
                    string.Equals(_entries[i].ThumbprintSha256, hint.CertificateThumbprintSha256, StringComparison.Ordinal))
                {
                    return _entries[i].TryMaterialize(out resolvedKey);
                }
            }
        }

        if (hint.KeyName is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (string.Equals(_entries[i].KeyId, hint.KeyName, StringComparison.Ordinal))
                    return _entries[i].TryMaterialize(out resolvedKey);
            }
        }

        if (_defaultFallback is not null)
            return _defaultFallback.TryMaterialize(out resolvedKey);

        resolvedKey = default;
        return false;
    }

    private sealed class Entry(string keyId, ECDiffieHellman? privateKey, X509Certificate2? certificate, string? thumbprintSha256)
    {
        public string KeyId { get; } = keyId;
        public string? ThumbprintSha256 { get; } = thumbprintSha256;

        public bool TryMaterialize(out XmlResolvedKeyAgreementKey resolved)
        {
            if (privateKey is not null)
            {
                resolved = new XmlResolvedKeyAgreementKey(KeyId, privateKey, ownsKey: false);
                return true;
            }

            ECDiffieHellman? ecdh = certificate?.GetECDiffieHellmanPrivateKey();
            if (ecdh is not null)
            {
                resolved = new XmlResolvedKeyAgreementKey(KeyId, ecdh, ownsKey: true);
                return true;
            }

            resolved = default;
            return false;
        }
    }
}

/// <summary>
/// Bounded local recipient key resolver supporting explicit key rotation across one or more borrowed RSA private keys or certificates.
/// Caller-supplied <see cref="RSA"/> and <see cref="X509Certificate2"/> instances remain caller-owned and are never disposed by this resolver.
/// </summary>
public sealed class StaticRsaDecryptionKeyResolver : IXmlDecryptionKeyResolver
{
    private readonly ImmutableArray<Entry> _entries;
    private readonly Entry? _defaultFallback;

    private StaticRsaDecryptionKeyResolver(ImmutableArray<Entry> entries, Entry? defaultFallback)
    {
        _entries = entries;
        _defaultFallback = defaultFallback;
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="RSA"/> private key (optionally tagged with a <paramref name="keyId"/> and certificate).</summary>
    public static StaticRsaDecryptionKeyResolver FromRsa(RSA privateKey, string keyId = "default", X509Certificate2? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        string? thumb = certificate is not null ? ComputeSha256HexLower(certificate.RawDataMemory.Span) : null;
        var entry = new Entry(keyId, privateKey, certificate: null, thumb);
        return new StaticRsaDecryptionKeyResolver([entry], entry);
    }

    /// <summary>Creates a resolver bound to a single borrowed <see cref="X509Certificate2"/> containing a private key.</summary>
    public static StaticRsaDecryptionKeyResolver FromCertificate(X509Certificate2 certificate, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
            throw new ArgumentException("Decryption certificate must have an associated private key.", nameof(certificate));
        string thumb = ComputeSha256HexLower(certificate.RawDataMemory.Span);
        var entry = new Entry(string.IsNullOrWhiteSpace(keyId) ? thumb : keyId, privateKey: null, certificate, thumb);
        return new StaticRsaDecryptionKeyResolver([entry], entry);
    }

    /// <summary>
    /// Creates a rotation-capable resolver over an explicit set of named local keys (e.g., active + retired decryption keys).
    /// When <paramref name="allowFallbackToFirstKey"/> is <see langword="false"/> (default), the message hint must match a configured key name or certificate thumbprint.
    /// </summary>
    public static StaticRsaDecryptionKeyResolver FromKeyRing(
        IEnumerable<(string KeyId, RSA PrivateKey, X509Certificate2? Certificate)> keys,
        bool allowFallbackToFirstKey = false)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var builder = ImmutableArray.CreateBuilder<Entry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string keyId, RSA privateKey, X509Certificate2? cert) in keys)
        {
            if (string.IsNullOrWhiteSpace(keyId))
                throw new ArgumentException("Recipient key identifier cannot be null or whitespace.", nameof(keys));
            if (privateKey is null)
                throw new ArgumentException("Recipient RSA private key cannot be null.", nameof(keys));
            if (!seenIds.Add(keyId))
                throw new ArgumentException($"Duplicate recipient key identifier '{keyId}'.", nameof(keys));
            string? thumb = cert is not null ? ComputeSha256HexLower(cert.RawDataMemory.Span) : null;
            builder.Add(new Entry(keyId, privateKey, certificate: null, thumb));
        }

        if (builder.Count == 0)
            throw new ArgumentException("At least one decryption key is required.", nameof(keys));

        ImmutableArray<Entry> snapshot = builder.ToImmutable();
        return new StaticRsaDecryptionKeyResolver(snapshot, allowFallbackToFirstKey ? snapshot[0] : null);
    }

    internal static string ComputeSha256HexLower(ReadOnlySpan<byte> data)
    {
        StackBuffer32<byte> hashStorage = default;
        Span<byte> hash = hashStorage.AsSpan(SHA256.HashSizeInBytes);
        SHA256.HashData(data, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <inheritdoc />
    public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedDecryptionKey resolvedKey)
    {
        // 1. Match exact X.509 certificate SHA-256 thumbprint if present.
        if (hint.CertificateThumbprintSha256 is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (_entries[i].ThumbprintSha256 is not null &&
                    string.Equals(_entries[i].ThumbprintSha256, hint.CertificateThumbprintSha256, StringComparison.Ordinal))
                {
                    return _entries[i].TryMaterialize(out resolvedKey);
                }
            }
        }

        // 2. Match exact KeyName if present.
        if (hint.KeyName is not null)
        {
            for (int i = 0; i < _entries.Length; i++)
            {
                if (string.Equals(_entries[i].KeyId, hint.KeyName, StringComparison.Ordinal))
                    return _entries[i].TryMaterialize(out resolvedKey);
            }
        }

        // 3. Explicit single-recipient or configured fallback only when no conflicting hint contradicted it,
        //    or when the single default key is configured (wrong key still fails uniformly in OAEP/GCM!).
        if (_defaultFallback is not null)
            return _defaultFallback.TryMaterialize(out resolvedKey);

        resolvedKey = default;
        return false;
    }

    private sealed class Entry(string keyId, RSA? privateKey, X509Certificate2? certificate, string? thumbprintSha256)
    {
        public string KeyId { get; } = keyId;
        public string? ThumbprintSha256 { get; } = thumbprintSha256;

        public bool TryMaterialize(out XmlResolvedDecryptionKey resolved)
        {
            if (privateKey is not null)
            {
                resolved = new XmlResolvedDecryptionKey(KeyId, privateKey, ownsKey: false);
                return true;
            }

            RSA? rsa = certificate?.GetRSAPrivateKey();
            if (rsa is not null)
            {
                resolved = new XmlResolvedDecryptionKey(KeyId, rsa, ownsKey: true);
                return true;
            }

            resolved = default;
            return false;
        }
    }
}

/// <summary>Options controlling bounded XML Encryption 1.1 encryption behavior.</summary>
public sealed class XmlEncryptionOptions
{
    private readonly XmlEncryptionProfile _profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1;
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;
    private readonly XmlContentEncryptionAlgorithm _contentAlg = XmlContentEncryptionAlgorithm.Aes256Gcm;
    private readonly XmlKeyManagementAlgorithm _keyMgmtAlg = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256;
    private readonly bool _hasExplicitContentAlg;
    private readonly bool _hasExplicitKeyMgmtAlg;
    private readonly string? _contentAlgUri;
    private readonly string? _keyMgmtAlgUri;

    /// <summary>Gets the default encryption options using <see cref="XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1"/>.</summary>
    public static XmlEncryptionOptions Default { get; } = new();

    /// <summary>Gets or initializes the immutable XML Encryption 1.1 profile.</summary>
    public XmlEncryptionProfile Profile
    {
        get => _profile;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _profile = value;
        }
    }

    /// <summary>Gets or initializes the bounded resource limits enforced during preflight and encryption.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes the authenticated content encryption algorithm (must be allowed by <see cref="Profile"/>).</summary>
    public XmlContentEncryptionAlgorithm ContentEncryptionAlgorithm
    {
        get => _contentAlg;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _contentAlg = value;
            _hasExplicitContentAlg = true;
        }
    }

    /// <summary>Gets or initializes the key management algorithm (must be allowed by <see cref="Profile"/>).</summary>
    public XmlKeyManagementAlgorithm KeyManagementAlgorithm
    {
        get => _keyMgmtAlg;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _keyMgmtAlg = value;
            _hasExplicitKeyMgmtAlg = true;
        }
    }

    /// <summary>Gets or initializes an optional URI-keyed content encryption algorithm (inherits <see cref="XmlEncryptionProfile.OutboundContentEncryptionAlgorithmUri"/> when omitted).</summary>
    public string? ContentEncryptionAlgorithmUri
    {
        get => _contentAlgUri;
        init
        {
            if (value is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _contentAlgUri = value;
        }
    }

    /// <summary>Gets or initializes an optional URI-keyed key management algorithm (inherits <see cref="XmlEncryptionProfile.OutboundKeyManagementAlgorithmUri"/> when omitted).</summary>
    public string? KeyManagementAlgorithmUri
    {
        get => _keyMgmtAlgUri;
        init
        {
            if (value is not null)
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            _keyMgmtAlgUri = value;
        }
    }

    internal string ResolveContentEncryptionAlgorithmUri() =>
        _contentAlgUri ??
        (_hasExplicitContentAlg
            ? XmlSecurityAlgorithmUris.GetUri(_contentAlg)
            : _profile.OutboundContentEncryptionAlgorithmUri);

    internal string ResolveKeyManagementAlgorithmUri() =>
        _keyMgmtAlgUri ??
        (_hasExplicitKeyMgmtAlg
            ? XmlSecurityAlgorithmUris.GetUri(_keyMgmtAlg)
            : _profile.OutboundKeyManagementAlgorithmUri);

    internal XmlKeyManagementAlgorithm ResolveKeyManagementAlgorithm() =>
        _hasExplicitKeyMgmtAlg ? _keyMgmtAlg : _profile.AllowedKeyManagementAlgorithms.FirstOrDefault(_keyMgmtAlg);

    internal XmlContentEncryptionAlgorithm ResolveContentEncryptionAlgorithm() =>
        _hasExplicitContentAlg ? _contentAlg : _profile.AllowedContentEncryptionAlgorithms.FirstOrDefault(_contentAlg);

    /// <summary>Gets or initializes whether to embed the recipient certificate in <c>xenc:EncryptedKey/ds:KeyInfo</c> when provided (default <see langword="true"/>).</summary>
    public bool IncludeRecipientCertificate { get; init; } = true;

    /// <summary>Gets or initializes an optional bounded concurrent security operation admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes an optional opt-in key agreement provider (for example, X25519).</summary>
    public IXmlKeyAgreementProvider? KeyAgreementProvider { get; init; }
}

/// <summary>Options controlling bounded XML Encryption 1.1 authenticated decryption behavior.</summary>
public sealed class XmlDecryptionOptions
{
    private readonly XmlEncryptionProfile _profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1;
    private readonly XmlSecurityLimits _limits = XmlSecurityLimits.Default;

    /// <summary>Gets the default decryption options using <see cref="XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1"/>.</summary>
    public static XmlDecryptionOptions Default { get; } = new();

    /// <summary>Gets or initializes the immutable XML Encryption 1.1 profile.</summary>
    public XmlEncryptionProfile Profile
    {
        get => _profile;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _profile = value;
        }
    }

    /// <summary>Gets or initializes the bounded resource limits enforced before and after decryption.</summary>
    public XmlSecurityLimits Limits
    {
        get => _limits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _limits = value;
        }
    }

    /// <summary>Gets or initializes an optional bounded concurrent security operation admission gate.</summary>
    public XmlSecurityAdmissionGate? AdmissionGate { get; init; }

    /// <summary>Gets or initializes an optional opt-in key agreement provider (for example, X25519).</summary>
    public IXmlKeyAgreementProvider? KeyAgreementProvider { get; init; }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every decryption outcome.</summary>
    public Action<XmlSecurityAuditEvent>? AuditCallback { get; init; }
}

/// <summary>
/// Owned, ref-counted result of authenticated XML Encryption 1.1 decryption.
/// Exposes only the authenticated decrypted UTF-8 fragment (and an explicitly labeled reconstructed document);
/// content encryption alone does NOT authenticate sender identity or surrounding unencrypted XML siblings.
/// Disposing this instance zeros all pooled plaintext buffers.
/// </summary>
public sealed class DecryptedXmlResult : IDisposable
{
    private readonly Lock _sync = new();
    private byte[]? _decryptedPooled;
    private readonly int _decryptedLength;
    private byte[]? _reconstructedPooled;
    private readonly int _reconstructedLength;
    private int _activeReaders;
    private bool _disposed;

    /// <summary>Gets whether the decrypted node replaced an element (<c>#Element</c>) or element content (<c>#Content</c>).</summary>
    public XmlEncryptionMode Mode { get; }

    /// <summary>Gets the versioned encryption profile name enforced during decryption.</summary>
    public string ProfileName { get; }

    /// <summary>Gets the authenticated content encryption algorithm that protected this payload.</summary>
    public XmlContentEncryptionAlgorithm ContentEncryptionAlgorithm { get; }

    /// <summary>Gets the key management algorithm used to unwrap the content encryption key.</summary>
    public XmlKeyManagementAlgorithm KeyManagementAlgorithm { get; }

    /// <summary>Gets the exact ordinal content encryption algorithm URI verified for this payload.</summary>
    public string ContentEncryptionAlgorithmUri { get; }

    /// <summary>Gets the exact ordinal key management algorithm URI verified for this payload.</summary>
    public string KeyManagementAlgorithmUri { get; }

    /// <summary>Gets the security tier classification for migration auditing and telemetry.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    /// <summary>Gets the local recipient key identifier resolved to decrypt this payload (does NOT imply sender identity).</summary>
    public string RecipientKeyId { get; }

    /// <summary>Gets the UTF-8 byte length of the authenticated decrypted fragment.</summary>
    public int DecryptedUtf8Length
    {
        get
        {
            using (_sync.EnterScope())
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _decryptedLength;
            }
        }
    }

    /// <summary>Gets a human-readable description of what was NOT authenticated (surrounding XML and sender identity).</summary>
    public string UnauthenticatedScope { get; }

    internal DecryptedXmlResult(
        XmlEncryptionMode mode,
        string profileName,
        XmlContentEncryptionAlgorithm contentAlg,
        XmlKeyManagementAlgorithm keyMgmtAlg,
        string recipientKeyId,
        byte[] decryptedPooled,
        int decryptedLength,
        byte[] reconstructedPooled,
        int reconstructedLength,
        bool wasWholeDocument,
        string? contentAlgUri = null,
        string? keyMgmtAlgUri = null,
        XmlAlgorithmSecurityTier? securityTier = null)
    {
        Mode = mode;
        ProfileName = profileName;
        ContentEncryptionAlgorithm = contentAlg;
        KeyManagementAlgorithm = keyMgmtAlg;
        ContentEncryptionAlgorithmUri = contentAlgUri ?? (Enum.IsDefined(contentAlg) ? XmlSecurityAlgorithmUris.GetUri(contentAlg) : string.Empty);
        KeyManagementAlgorithmUri = keyMgmtAlgUri ?? (Enum.IsDefined(keyMgmtAlg) ? XmlSecurityAlgorithmUris.GetUri(keyMgmtAlg) : string.Empty);
        SecurityTier = securityTier ?? ComputeCombinedTier(ContentEncryptionAlgorithmUri, KeyManagementAlgorithmUri);
        RecipientKeyId = recipientKeyId;
        _decryptedPooled = decryptedPooled;
        _decryptedLength = decryptedLength;
        _reconstructedPooled = reconstructedPooled;
        _reconstructedLength = reconstructedLength;
        UnauthenticatedScope = wasWholeDocument
            ? "Sender identity is NOT authenticated by XML Encryption alone (public-key transport); prolog/PI outside the encrypted root is unauthenticated."
            : "Sender identity AND all surrounding unencrypted XML elements, attributes, and prolog outside the encrypted selection are NOT authenticated by XML Encryption alone.";
    }

    private static XmlAlgorithmSecurityTier ComputeCombinedTier(string encUri, string kmUri)
    {
        XmlAlgorithmSecurityTier a = XmlSecurityAlgorithmUris.GetSecurityTier(encUri);
        XmlAlgorithmSecurityTier b = XmlSecurityAlgorithmUris.GetSecurityTier(kmUri);
        return a >= b ? a : b;
    }

    /// <summary>Returns a freshly allocated UTF-8 byte array containing only the authenticated decrypted fragment.</summary>
    public byte[] ToDecryptedUtf8Bytes()
    {
        byte[] buf = EnterRead(out _);
        try
        {
            return buf.AsSpan(0, _decryptedLength).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>
    /// Returns a freshly allocated UTF-8 byte array containing the outer document with the encrypted selection replaced by the decrypted plaintext.
    /// Callers must treat surrounding outer XML outside the decrypted selection as unauthenticated unless separately signed.
    /// </summary>
    public byte[] ToReconstructedDocumentUtf8Bytes()
    {
        _ = EnterRead(out byte[] reconstructed);
        try
        {
            return reconstructed.AsSpan(0, _reconstructedLength).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Deserializes the authenticated decrypted XML element using a source-generated <see cref="XmlSerializerContext"/> (requires <see cref="XmlEncryptionMode.Element"/>).</summary>
    public T? DeserializeDecrypted<T>(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        VerifiedXmlSelection.EnsureDtdProhibited(context.Options);
        byte[] buf = EnterRead(out _);
        try
        {
            if (Mode != XmlEncryptionMode.Element)
                throw new InvalidOperationException("DeserializeDecrypted<T> requires XmlEncryptionMode.Element (a complete XML element).");
            return XmlSerializer.Deserialize<T>(buf.AsSpan(0, _decryptedLength), context);
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Deserializes the authenticated decrypted XML element using reflection (requires <see cref="XmlEncryptionMode.Element"/>).</summary>
    [RequiresUnreferencedCode("Reflection-based XML deserialization may require types and members removed by trimming. Use the XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML deserialization may require runtime code generation. Use the XmlSerializerContext overload for AOT.")]
    public T? DeserializeDecrypted<T>(XmlSerializerOptions? options = null)
    {
        VerifiedXmlSelection.EnsureDtdProhibited(options);
        byte[] buf = EnterRead(out _);
        try
        {
            if (Mode != XmlEncryptionMode.Element)
                throw new InvalidOperationException("DeserializeDecrypted<T> requires XmlEncryptionMode.Element (a complete XML element).");
            return XmlSerializer.Deserialize<T>(buf.AsSpan(0, _decryptedLength), options);
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Parses the authenticated decrypted XML element into a read-only <see cref="Dom.XmlDocument"/> (requires <see cref="XmlEncryptionMode.Element"/>).</summary>
    public Dom.XmlDocument OpenDecryptedDocument()
    {
        byte[] buf = EnterRead(out _);
        try
        {
            if (Mode != XmlEncryptionMode.Element)
                throw new InvalidOperationException("OpenDecryptedDocument requires XmlEncryptionMode.Element (a complete XML element).");
            return Dom.XmlDocument.Parse(buf.AsSpan(0, _decryptedLength));
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Marks this result disposed and zeros/returns all owned plaintext buffers once no active readers remain.</summary>
    public void Dispose()
    {
        using (_sync.EnterScope())
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_activeReaders == 0)
                ReleaseBuffersLocked();
        }
    }

    private byte[] EnterRead(out byte[] reconstructed)
    {
        using (_sync.EnterScope())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeReaders++;
            reconstructed = _reconstructedPooled!;
            return _decryptedPooled!;
        }
    }

    private void ExitRead()
    {
        using (_sync.EnterScope())
        {
            _activeReaders--;
            if (_disposed && _activeReaders == 0)
                ReleaseBuffersLocked();
        }
    }

    private void ReleaseBuffersLocked()
    {
        byte[]? dec = _decryptedPooled;
        _decryptedPooled = null;
        if (dec is not null)
            ArrayPool<byte>.Shared.Return(dec, clearArray: true);

        byte[]? rec = _reconstructedPooled;
        _reconstructedPooled = null;
        if (rec is not null)
            ArrayPool<byte>.Shared.Return(rec, clearArray: true);
    }
}
