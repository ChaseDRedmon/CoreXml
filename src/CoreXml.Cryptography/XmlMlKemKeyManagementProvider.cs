using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Post-quantum XML Encryption key encapsulation provider for FIPS 203 <c>ML-KEM-512</c>, <c>ML-KEM-768</c>, and <c>ML-KEM-1024</c>
/// paired with <c>HKDF-SHA384</c> / <c>HKDF-SHA512</c> and RFC 3394 <c>AES-256-KW</c>, built directly on .NET 10 / .NET 11 BCL <see cref="MLKem"/>,
/// <see cref="HKDF"/>, and <see cref="Aes"/> (zero third-party native crypto libraries).
/// Gated by <c>CXMLPQC001</c> while <c>draft-eastlake-rfc9231bis</c> finalizes and cross-implementation interop completes.
/// </summary>
[Experimental("CXMLPQC001", UrlFormat = "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md")]
public sealed class XmlMlKemKeyManagementProvider : IXmlKeyManagementProvider
{
    private const int KekByteLength = 32;
    private const int SharedSecretByteLength = 32;

    private readonly ImmutableArray<XmlAlgorithmUri> _supportedAlgorithms;
    private readonly ImmutableHashSet<string> _supportedUris;
    private readonly HashAlgorithmName _hkdfHash;
    private readonly string _hkdfDigestUri;

    /// <summary>Gets a provider supporting <c>ML-KEM-512</c>, <c>ML-KEM-768</c>, and <c>ML-KEM-1024</c> with <c>HKDF-SHA384</c> and <c>AES-256-KW</c>.</summary>
    public static XmlMlKemKeyManagementProvider Default { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlKem512,
        XmlSecurityAlgorithmUris.MlKem768,
        XmlSecurityAlgorithmUris.MlKem1024,
    ],
    HashAlgorithmName.SHA384);

    /// <summary>Gets a provider supporting <c>ML-KEM-768</c> and <c>ML-KEM-1024</c> with <c>HKDF-SHA384</c> and <c>AES-256-KW</c>.</summary>
    public static XmlMlKemKeyManagementProvider PostQuantumDefault { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlKem768,
        XmlSecurityAlgorithmUris.MlKem1024,
    ],
    HashAlgorithmName.SHA384);

    /// <summary>Gets a CNSA 2.0 provider supporting <c>ML-KEM-1024</c> exclusively with <c>HKDF-SHA384</c> and <c>AES-256-KW</c>.</summary>
    public static XmlMlKemKeyManagementProvider Cnsa20 { get; } = new(
    [
        XmlSecurityAlgorithmUris.MlKem1024,
    ],
    HashAlgorithmName.SHA384);

    /// <summary>Initializes a new <see cref="XmlMlKemKeyManagementProvider"/> restricted to the specified ML-KEM URIs and HKDF hash (<c>SHA384</c> or <c>SHA512</c>).</summary>
    public XmlMlKemKeyManagementProvider(IEnumerable<string> allowedAlgorithmUris, HashAlgorithmName hkdfHash = default)
    {
        ArgumentNullException.ThrowIfNull(allowedAlgorithmUris);
        HashAlgorithmName resolvedHash = hkdfHash == default ? HashAlgorithmName.SHA384 : hkdfHash;
        if (resolvedHash == HashAlgorithmName.SHA384)
            _hkdfDigestUri = XmlSecurityAlgorithmUris.Sha384;
        else if (resolvedHash == HashAlgorithmName.SHA512)
            _hkdfDigestUri = XmlSecurityAlgorithmUris.Sha512;
        else
            throw new ArgumentException("ML-KEM HKDF hash must be SHA384 or SHA512.", nameof(hkdfHash));

        var list = ImmutableArray.CreateBuilder<XmlAlgorithmUri>();
        var set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string uri in allowedAlgorithmUris)
        {
            if (!TryMapAlgorithm(uri, out _, out _))
                throw new ArgumentException($"Unsupported ML-KEM algorithm URI '{uri}'.", nameof(allowedAlgorithmUris));
            if (set.Add(uri))
                list.Add(new XmlAlgorithmUri(uri, XmlAlgorithmSecurityTier.PostQuantum, XmlCryptoLifecycleStage.Preview));
        }
        if (list.Count == 0)
            throw new ArgumentException("At least one ML-KEM algorithm URI must be allowed.", nameof(allowedAlgorithmUris));

        _supportedAlgorithms = list.ToImmutable();
        _supportedUris = set.ToImmutable();
        _hkdfHash = resolvedHash;
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supportedAlgorithms;

    /// <inheritdoc/>
    public XmlKeyManagementMode Mode => XmlKeyManagementMode.KeyEncapsulation;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        !string.IsNullOrEmpty(algorithmUri) && _supportedUris.Contains(algorithmUri);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) =>
        Supports(algorithmUri) && PqBclInterop.IsMlKemSupported;

    /// <inheritdoc/>
    public XmlWrappedKeyResult WrapKey(
        ReadOnlySpan<byte> cek,
        string algorithmUri,
        XmlEncryptionRecipient recipient,
        XmlKeyManagementContext context)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(context);
        if (!TryMapAlgorithm(algorithmUri, out MLKemAlgorithm expectedAlg, out int ctLen) || !Supports(algorithmUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
        if (!PqBclInterop.IsMlKemSupported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_MLKEM");
        if (cek.Length != context.ContentKeyByteLength || cek.Length < 16 || (cek.Length & 7) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY");

        MLKem? pub = AcquireRecipientPublicKey(recipient, out bool dispose);
        if (pub is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_RECIPIENT_KEY_UNAVAILABLE");

        StackBuffer32<byte> sharedSecretStorage = default;
        Span<byte> sharedSecret = sharedSecretStorage.AsSpan(SharedSecretByteLength);
        StackBuffer32<byte> kekStorage = default;
        Span<byte> kek = kekStorage.AsSpan(KekByteLength);
        try
        {
            if (pub.Algorithm != expectedAlg)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_KEY_ALG_MISMATCH");

            byte[] kemCiphertext = new byte[ctLen];
            pub.Encapsulate(kemCiphertext, sharedSecret);

            DeriveKek(_hkdfHash, sharedSecret, kek, algorithmUri, context.ContentEncryptionAlgorithmUri);

            byte[] wrappedCek = AesKeyWrap.Wrap(kek, cek);
            return new XmlWrappedKeyResult(wrappedCek, algorithmUri, XmlKeyManagementMode.KeyEncapsulation)
            {
                KeyDerivationMethodUri = XmlSecurityAlgorithmUris.Hkdf,
                KdfDigestMethodUri = _hkdfDigestUri,
                KeyWrapAlgorithmUri = XmlSecurityAlgorithmUris.Aes256KeyWrap,
                KemCiphertextBytes = kemCiphertext,
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(kek);
            if (dispose)
                pub.Dispose();
        }
    }

    /// <inheritdoc/>
    public string UnwrapKey(
        XmlEncryptedKeyWireData wireData,
        XmlEncryptedKeyHint hint,
        IXmlKeyMaterialResolver keyResolver,
        Span<byte> cekDestination,
        XmlKeyManagementContext context)
    {
        ArgumentNullException.ThrowIfNull(wireData);
        ArgumentNullException.ThrowIfNull(keyResolver);
        ArgumentNullException.ThrowIfNull(context);
        if (!TryMapAlgorithm(wireData.EncryptionMethodUri, out MLKemAlgorithm expectedAlg, out int ctLen) ||
            !Supports(wireData.EncryptionMethodUri))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
        }
        if (!PqBclInterop.IsMlKemSupported)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_MLKEM");

        if (wireData.KeyDerivationMethodUri is not null &&
            !string.Equals(wireData.KeyDerivationMethodUri, XmlSecurityAlgorithmUris.Hkdf, StringComparison.Ordinal))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }
        if (wireData.OaepDigestMethodUri is not null ||
            wireData.MgfAlgorithmUri is not null ||
            wireData.AgreementMethodUri is not null ||
            !wireData.OriginatorPublicKeyBytes.IsEmpty)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }

        string kdfDigestUri = wireData.KdfDigestMethodUri ?? _hkdfDigestUri;
        HashAlgorithmName kdfHash;
        if (string.Equals(kdfDigestUri, XmlSecurityAlgorithmUris.Sha384, StringComparison.Ordinal))
            kdfHash = HashAlgorithmName.SHA384;
        else if (string.Equals(kdfDigestUri, XmlSecurityAlgorithmUris.Sha512, StringComparison.Ordinal))
            kdfHash = HashAlgorithmName.SHA512;
        else
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        if (kdfHash != _hkdfHash)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        int expectedWrappedCekLen = checked(context.ContentKeyByteLength + 8);
        ReadOnlySpan<byte> kemCt;
        ReadOnlySpan<byte> wrappedCek;
        if (!wireData.KemCiphertextBytes.IsEmpty)
        {
            if (wireData.KemCiphertextBytes.Length != ctLen || wireData.WrappedKeyBytes.Length != expectedWrappedCekLen)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            kemCt = wireData.KemCiphertextBytes.Span;
            wrappedCek = wireData.WrappedKeyBytes.Span;
        }
        else
        {
            // Draft concatenated xenc:CipherValue layout: ML-KEM ciphertext || RFC 3394 AES-256-KW wrapped CEK.
            ReadOnlySpan<byte> combined = wireData.WrappedKeyBytes.Span;
            if (combined.Length != checked(ctLen + expectedWrappedCekLen))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            kemCt = combined[..ctLen];
            wrappedCek = combined[ctLen..];
        }

        if (!keyResolver.TryResolveKey(hint, wireData.EncryptionMethodUri, out XmlResolvedKeyMaterial resolved))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        MLKem? priv = null;
        bool disposePriv = false;
        StackBuffer32<byte> sharedSecretStorage = default;
        Span<byte> sharedSecret = sharedSecretStorage.AsSpan(SharedSecretByteLength);
        StackBuffer32<byte> kekStorage = default;
        Span<byte> kek = kekStorage.AsSpan(KekByteLength);
        try
        {
            priv = resolved.PrivateKeyHandle as MLKem;
            if (priv is null && resolved.PrivateKeyHandle is X509Certificate2 cert)
            {
                priv = PqBclInterop.GetMlKemPrivateKey(cert);
                disposePriv = priv is not null;
            }

            if (priv is null || priv.Algorithm != expectedAlg)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

            priv.Decapsulate(kemCt, sharedSecret);
            DeriveKek(kdfHash, sharedSecret, kek, wireData.EncryptionMethodUri, context.ContentEncryptionAlgorithmUri);

            if (!AesKeyWrap.TryUnwrap(kek, wrappedCek, cekDestination[..context.ContentKeyByteLength], out int unwrappedLen) ||
                unwrappedLen != context.ContentKeyByteLength)
            {
                CryptographicOperations.ZeroMemory(cekDestination[..context.ContentKeyByteLength]);
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            }

            return resolved.KeyId;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(cekDestination[..context.ContentKeyByteLength]);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(kek);
            if (disposePriv)
                priv?.Dispose();
            if (resolved.OwnsKey && resolved.PrivateKeyHandle is IDisposable owned && !ReferenceEquals(owned, priv))
                owned.Dispose();
        }
    }

    internal static bool TryMapAlgorithm(string? uri, out MLKemAlgorithm algorithm, out int ciphertextSizeBytes)
    {
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlKem512, StringComparison.Ordinal))
        {
            algorithm = MLKemAlgorithm.MLKem512;
            ciphertextSizeBytes = 768;
            return true;
        }
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlKem768, StringComparison.Ordinal))
        {
            algorithm = MLKemAlgorithm.MLKem768;
            ciphertextSizeBytes = 1088;
            return true;
        }
        if (string.Equals(uri, XmlSecurityAlgorithmUris.MlKem1024, StringComparison.Ordinal))
        {
            algorithm = MLKemAlgorithm.MLKem1024;
            ciphertextSizeBytes = 1568;
            return true;
        }
        algorithm = default!;
        ciphertextSizeBytes = 0;
        return false;
    }

    private static MLKem? AcquireRecipientPublicKey(XmlEncryptionRecipient recipient, out bool shouldDispose)
    {
        if (recipient.KeyHandle is MLKem direct)
        {
            shouldDispose = false;
            return direct;
        }

        if (recipient.Certificate is not null)
        {
            MLKem? fromCert = PqBclInterop.GetMlKemPublicKey(recipient.Certificate);
            if (fromCert is not null)
            {
                shouldDispose = true;
                return fromCert;
            }
        }

        shouldDispose = false;
        return null;
    }

    private static void DeriveKek(
        HashAlgorithmName hkdfHash,
        ReadOnlySpan<byte> sharedSecret,
        Span<byte> kek,
        string kemUri,
        string contentEncUri)
    {
        ReadOnlySpan<byte> prefix = "stx-xmlenc-mlkem-v1|"u8;
        int maxLen = checked(prefix.Length + Encoding.UTF8.GetMaxByteCount(kemUri.Length) + 1 + Encoding.UTF8.GetMaxByteCount(contentEncUri.Length));
        byte[]? rented = maxLen > 512 ? ArrayPool<byte>.Shared.Rent(maxLen) : null;
        StackBuffer512<byte> stackBufStorage = default;
        Span<byte> infoBuf = rented is not null ? rented.AsSpan(0, maxLen) : stackBufStorage.AsSpan();
        int written = 0;
        try
        {
            prefix.CopyTo(infoBuf);
            written = prefix.Length;
            written += Encoding.UTF8.GetBytes(kemUri.AsSpan(), infoBuf[written..]);
            infoBuf[written++] = (byte)'|';
            written += Encoding.UTF8.GetBytes(contentEncUri.AsSpan(), infoBuf[written..]);
            HKDF.DeriveKey(hkdfHash, sharedSecret, kek, salt: [], infoBuf[..written]);
        }
        finally
        {
            if (rented is not null)
            {
                CryptographicOperations.ZeroMemory(rented.AsSpan(0, written));
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }
}
