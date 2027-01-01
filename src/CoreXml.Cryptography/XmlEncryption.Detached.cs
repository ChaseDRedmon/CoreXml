using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Cryptography;

/// <summary>
/// Owned, disposable result of <see cref="XmlEncryption.EncryptDetachedBinary"/> containing the
/// <c>&lt;xenc:EncryptedData&gt;</c> descriptor XML (carrying <c>&lt;xenc:CipherReference&gt;</c>)
/// and raw binary AEAD ciphertext (<c>IV[12] || CT || TAG[16]</c>). Disposing zeroes the ciphertext buffer.
/// </summary>
public sealed class DetachedEncryptedBinaryResult : IDisposable
{
    private readonly Lock _sync = new();
    private byte[]? _encryptedDataXmlUtf8;
    private byte[]? _cipherPayload;
    private readonly int _cipherLength;
    private int _activeReaders;
    private bool _disposed;

    internal DetachedEncryptedBinaryResult(byte[] encryptedDataXmlUtf8, byte[] cipherPayload, int cipherLength)
    {
        _encryptedDataXmlUtf8 = encryptedDataXmlUtf8;
        _cipherPayload = cipherPayload;
        _cipherLength = cipherLength;
    }

    /// <summary>Gets the UTF-8 encoded <c>&lt;xenc:EncryptedData&gt;</c> XML descriptor referencing the detached ciphertext.</summary>
    public ReadOnlyMemory<byte> EncryptedDataXmlUtf8
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _encryptedDataXmlUtf8;
            }
        }
    }

    /// <summary>Gets the raw binary AEAD payload (<c>IV[12] || Ciphertext || Tag[16]</c>).</summary>
    public ReadOnlyMemory<byte> CipherPayload
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _cipherPayload.AsMemory(0, _cipherLength);
            }
        }
    }

    /// <summary>Copies the UTF-8 <c>&lt;xenc:EncryptedData&gt;</c> descriptor into a new byte array.</summary>
    public byte[] ToEncryptedDataXmlUtf8Bytes()
    {
        byte[]? xml = EnterRead(out _);
        try
        {
            return [.. xml!];
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Copies the raw binary AEAD payload into a new byte array.</summary>
    public byte[] ToCipherPayloadBytes()
    {
        EnterRead(out byte[]? cipher);
        try
        {
            return cipher.AsSpan(0, _cipherLength).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Zeroes the owned ciphertext buffer and releases any owned memory.</summary>
    public void Dispose()
    {
        byte[]? cipherToClear = null;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeReaders == 0)
            {
                cipherToClear = _cipherPayload;
                _cipherPayload = null;
                _encryptedDataXmlUtf8 = null;
            }
        }

        ClearAndReleaseCipher(cipherToClear);
    }

    private byte[]? EnterRead(out byte[]? cipher)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeReaders++;
            cipher = _cipherPayload;
            return _encryptedDataXmlUtf8;
        }
    }

    private void ExitRead()
    {
        byte[]? cipherToClear = null;
        lock (_sync)
        {
            _activeReaders--;
            if (_disposed && _activeReaders == 0)
            {
                cipherToClear = _cipherPayload;
                _cipherPayload = null;
                _encryptedDataXmlUtf8 = null;
            }
        }

        ClearAndReleaseCipher(cipherToClear);
    }

    private void ClearAndReleaseCipher(byte[]? cipher)
    {
        if (cipher is null) return;
        CryptographicOperations.ZeroMemory(cipher.AsSpan(0, Math.Min(_cipherLength, cipher.Length)));
    }
}

/// <summary>
/// Owned, disposable plaintext produced by <see cref="XmlEncryption.DecryptDetachedBinary(ReadOnlySpan{byte}, DetachedEncryptedDataDescriptor, IXmlDecryptionKeyResolver, XmlDecryptionOptions?)"/>.
/// Disposing zeroes the owned plaintext buffer with <see cref="CryptographicOperations.ZeroMemory"/>.
/// </summary>
public sealed class DetachedDecryptedBinaryResult : IDisposable
{
    private readonly Lock _sync = new();
    private byte[]? _buffer;
    private readonly int _length;
    private int _activeReaders;
    private bool _disposed;

    /// <summary>Gets the exact ordinal content encryption algorithm URI verified for this payload.</summary>
    public string ContentEncryptionAlgorithmUri { get; }

    /// <summary>Gets the exact ordinal key management algorithm URI verified for this payload.</summary>
    public string KeyManagementAlgorithmUri { get; }

    /// <summary>Gets the security tier classification for migration auditing and telemetry.</summary>
    public XmlAlgorithmSecurityTier SecurityTier { get; }

    internal DetachedDecryptedBinaryResult(
        byte[] buffer,
        int length,
        string contentEncryptionAlgorithmUri = "",
        string keyManagementAlgorithmUri = "",
        XmlAlgorithmSecurityTier securityTier = XmlAlgorithmSecurityTier.ClassicalStrong)
    {
        _buffer = buffer;
        _length = length;
        ContentEncryptionAlgorithmUri = contentEncryptionAlgorithmUri;
        KeyManagementAlgorithmUri = keyManagementAlgorithmUri;
        SecurityTier = securityTier;
    }

    /// <summary>Gets the length in bytes of the authenticated decrypted plaintext.</summary>
    public int Length
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _length;
            }
        }
    }

    /// <summary>Gets a read-only view of the authenticated decrypted plaintext bytes.</summary>
    public ReadOnlyMemory<byte> Plaintext
    {
        get
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _length == 0 ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, _length);
            }
        }
    }

    /// <summary>Copies the authenticated decrypted plaintext into a new byte array.</summary>
    public byte[] ToArray()
    {
        byte[]? buf = EnterRead();
        try
        {
            return _length == 0 ? [] : buf.AsSpan(0, _length).ToArray();
        }
        finally
        {
            ExitRead();
        }
    }

    /// <summary>Zeroes the plaintext buffer and releases any owned memory.</summary>
    public void Dispose()
    {
        byte[]? bufToClear = null;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeReaders == 0)
            {
                bufToClear = _buffer;
                _buffer = null;
            }
        }

        ClearAndReleaseBuffer(bufToClear);
    }

    private byte[]? EnterRead()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeReaders++;
            return _buffer;
        }
    }

    private void ExitRead()
    {
        byte[]? bufToClear = null;
        lock (_sync)
        {
            _activeReaders--;
            if (_disposed && _activeReaders == 0)
            {
                bufToClear = _buffer;
                _buffer = null;
            }
        }

        ClearAndReleaseBuffer(bufToClear);
    }

    private static void ClearAndReleaseBuffer(byte[]? buf)
    {
        if (buf is null) return;
        CryptographicOperations.ZeroMemory(buf);
    }
}

/// <summary>
/// Validated metadata parsed from a detached <c>&lt;xenc:EncryptedData&gt;</c> descriptor carrying
/// <c>&lt;xenc:CipherReference URI="..."&gt;</c>.
/// </summary>
public sealed class DetachedEncryptedDataDescriptor
{
    private readonly byte[] _wrappedKey;
    private readonly byte[] _certificateDer;
    private readonly byte[] _originatorPublicKey;

    internal DetachedEncryptedDataDescriptor(
        string cipherReferenceUri,
        string? typeUri,
        XmlContentEncryptionAlgorithm contentEncryptionAlgorithm,
        string? keyName,
        byte[] certificateDer,
        byte[] wrappedKey,
        int startOffset,
        int endOffset,
        XmlKeyManagementAlgorithm keyManagementAlgorithm = XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256,
        string? originatorCurveOid = null,
        byte[]? originatorPublicKey = null,
        string? contentEncryptionAlgorithmUri = null,
        string? keyManagementAlgorithmUri = null,
        XmlEncryptedKeyWireData? wireData = null)
    {
        CipherReferenceUri = cipherReferenceUri;
        TypeUri = typeUri;
        ContentEncryptionAlgorithm = contentEncryptionAlgorithm;
        ContentEncryptionAlgorithmUri = contentEncryptionAlgorithmUri ?? (Enum.IsDefined(contentEncryptionAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(contentEncryptionAlgorithm) : string.Empty);
        KeyManagementAlgorithm = keyManagementAlgorithm;
        KeyManagementAlgorithmUri = keyManagementAlgorithmUri ?? (Enum.IsDefined(keyManagementAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(keyManagementAlgorithm) : string.Empty);
        KeyName = keyName;
        _certificateDer = certificateDer;
        _wrappedKey = wrappedKey;
        OriginatorCurveOid = originatorCurveOid;
        _originatorPublicKey = originatorPublicKey ?? [];
        WireData = wireData;
        StartOffset = startOffset;
        EndOffset = endOffset;
    }

    /// <summary>Gets the raw <c>URI</c> attribute from <c>&lt;xenc:CipherReference&gt;</c>.</summary>
    public string CipherReferenceUri { get; }

    /// <summary>Gets the optional <c>Type</c> attribute from <c>&lt;xenc:EncryptedData&gt;</c>.</summary>
    public string? TypeUri { get; }

    /// <summary>Gets the validated authenticated content encryption algorithm.</summary>
    public XmlContentEncryptionAlgorithm ContentEncryptionAlgorithm { get; }

    /// <summary>Gets the exact ordinal content encryption algorithm URI.</summary>
    public string ContentEncryptionAlgorithmUri { get; }

    /// <summary>Gets the validated key management algorithm.</summary>
    public XmlKeyManagementAlgorithm KeyManagementAlgorithm { get; }

    /// <summary>Gets the exact ordinal key management algorithm URI.</summary>
    public string KeyManagementAlgorithmUri { get; }

    internal XmlEncryptedKeyWireData? WireData { get; }

    /// <summary>Gets the optional <c>&lt;ds:KeyName&gt;</c> hint inside <c>&lt;xenc:EncryptedKey&gt;</c>.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the optional embedded <c>&lt;ds:X509Certificate&gt;</c> DER bytes inside <c>&lt;xenc:EncryptedKey&gt;</c>.</summary>
    public ReadOnlyMemory<byte> CertificateDer => _certificateDer;

    /// <summary>Gets the wrapped content encryption key bytes (RSA-OAEP-SHA256 or RFC 3394 AES Key Wrap).</summary>
    public ReadOnlyMemory<byte> WrappedKey => _wrappedKey;

    /// <summary>Gets the optional originator named curve OID for key agreement (<c>urn:oid:...</c> stripped to OID).</summary>
    public string? OriginatorCurveOid { get; }

    /// <summary>Gets the optional originator public key bytes for key agreement.</summary>
    public ReadOnlyMemory<byte> OriginatorPublicKey => _originatorPublicKey;

    /// <summary>Gets the inclusive UTF-8 byte offset of <c>&lt;xenc:EncryptedData&gt;</c> in the scanned XML container.</summary>
    public int StartOffset { get; }

    /// <summary>Gets the exclusive UTF-8 byte offset immediately after <c>&lt;/xenc:EncryptedData&gt;</c>.</summary>
    public int EndOffset { get; }
}

public static partial class XmlEncryption
{
    /// <summary>
    /// Encrypts raw binary <paramref name="plaintext"/> using authenticated AES-GCM (<c>IV[12] || CT || TAG[16]</c>)
    /// with a fresh random CEK wrapped via RSA-OAEP-SHA256, and emits the corresponding
    /// <c>&lt;xenc:EncryptedData&gt;</c> XML descriptor referencing <paramref name="cipherReferenceUri"/> via
    /// <c>&lt;xenc:CipherReference&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Requires an opt-in <see cref="XmlEncryptionProfile"/> with <see cref="XmlEncryptionProfile.AllowDetachedCipherReference"/>
    /// enabled (such as <see cref="XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1"/>). Fails closed on default
    /// <see cref="XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1"/>.
    /// </remarks>
    public static DetachedEncryptedBinaryResult EncryptDetachedBinary(
        ReadOnlySpan<byte> plaintext,
        string cipherReferenceUri,
        string typeUri,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cipherReferenceUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeUri);
        ArgumentNullException.ThrowIfNull(recipient);

        XmlEncryptionOptions effective = options ?? new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
        XmlEncryptionProfile profile = effective.Profile;
        if (!profile.AllowDetachedCipherReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        string contentAlgUri = effective.ResolveContentEncryptionAlgorithmUri();
        if (!profile.IsContentEncryptionAlgorithmUriAllowed(contentAlgUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");

        bool isCustomContent = profile.CryptoProviders.TryGetContentEncryptionProvider(contentAlgUri, out IXmlContentEncryptionProvider? customContentProv) &&
            customContentProv is not null;
        XmlContentEncryptionAlgorithm contentAlg = default;
        if (isCustomContent)
        {
            if (!customContentProv!.IsSupportedOnCurrentPlatform(contentAlgUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");
        }
        else
        {
            if (!XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(contentAlgUri, out contentAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
        }

        string kmAlgUri = effective.ResolveKeyManagementAlgorithmUri();
        bool isCustomKm = profile.CryptoProviders.TryGetKeyManagementProvider(kmAlgUri, out IXmlKeyManagementProvider? customKmProv) &&
            customKmProv is not null;
        XmlKeyManagementAlgorithm keyMgmtAlg = default;
        if (isCustomKm)
        {
            if (!profile.IsKeyManagementAlgorithmUriAllowed(kmAlgUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
            if (!customKmProv!.IsSupportedOnCurrentPlatform(kmAlgUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
        }
        else
        {
            keyMgmtAlg = effective.ResolveKeyManagementAlgorithm();
            if (XmlSecurityAlgorithmUris.IsKeyAgreement(keyMgmtAlg))
            {
                string agreeUri = XmlSecurityAlgorithmUris.GetUri(keyMgmtAlg);
                string kwUri = XmlSecurityAlgorithmUris.GetKeyWrapUri(keyMgmtAlg);
                string kdfDigestUri = XmlSecurityAlgorithmUris.GetKeyAgreementHkdfDigestUri(keyMgmtAlg);
                if (!profile.IsKeyAgreementAlgorithmAllowed(agreeUri, XmlSecurityAlgorithmUris.Hkdf, kdfDigestUri, kwUri, out keyMgmtAlg))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
                if (effective.KeyAgreementProvider is null || !effective.KeyAgreementProvider.Supports(keyMgmtAlg))
                    XmlCryptoProviderCapabilities.EnsureSupported(keyMgmtAlg);
            }
            else
            {
                string builtInKmUri = XmlSecurityAlgorithmUris.GetUri(keyMgmtAlg);
                if (!profile.IsKeyManagementAlgorithmAllowed(builtInKmUri, XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Mgf1Sha256, out keyMgmtAlg))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
                XmlCryptoProviderCapabilities.EnsureSupported(keyMgmtAlg);
            }
        }

        int keyBytes = isCustomContent
            ? customContentProv!.GetKeyByteLength(contentAlgUri)
            : contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
        if (keyBytes <= 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
        if (plaintext.Length > effective.Limits.MaxInputBytes ||
            plaintext.Length > int.MaxValue - GcmNonceBytes - GcmTagBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        if (!string.IsNullOrWhiteSpace(recipient.KeyName) && !XmlName.IsValidXmlChars(recipient.KeyName))
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_NAME");
        }

        int cipherTotalLen = 0;
        byte[]? cek = null;
        byte[]? cipherPayload = null;
        byte[]? wrappedCek = null;
        byte[]? originatorPub = null;
        string? originatorCurveOid = null;
        XmlWrappedKeyResult? customWrapped = null;
        bool transferredCipher = false;

        try
        {
            cek = ArrayPool<byte>.Shared.Rent(keyBytes);
            RandomNumberGenerator.Fill(cek.AsSpan(0, keyBytes));

            if (isCustomContent)
            {
                cipherPayload = customContentProv!.Encrypt(plaintext, cek.AsSpan(0, keyBytes), contentAlgUri);
                cipherTotalLen = cipherPayload.Length;
            }
            else
            {
                cipherTotalLen = checked(GcmNonceBytes + plaintext.Length + GcmTagBytes);
                cipherPayload = new byte[cipherTotalLen];
                RandomNumberGenerator.Fill(cipherPayload.AsSpan(0, GcmNonceBytes));

                using var gcm = new AesGcm(cek.AsSpan(0, keyBytes), GcmTagBytes);
                gcm.Encrypt(
                    cipherPayload.AsSpan(0, GcmNonceBytes),
                    plaintext,
                    cipherPayload.AsSpan(GcmNonceBytes, plaintext.Length),
                    cipherPayload.AsSpan(GcmNonceBytes + plaintext.Length, GcmTagBytes));
            }

            if (isCustomKm)
            {
                var kmCtx = new XmlKeyManagementContext(profile.KeyConstraints, keyBytes, contentAlgUri);
                customWrapped = customKmProv!.WrapKey(cek.AsSpan(0, keyBytes), kmAlgUri, recipient, kmCtx);
                wrappedCek = customWrapped.WrappedKeyBytes.ToArray();
            }
            else
            {
                (wrappedCek, originatorPub, originatorCurveOid) = WrapCek(
                    cek.AsSpan(0, keyBytes),
                    keyMgmtAlg,
                    recipient,
                    profile,
                    effective.KeyAgreementProvider);
            }

            // Clear CEK immediately after wrapping.
            CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));

            byte[] encryptedDataXml = customWrapped is not null
                ? BuildDetachedEncryptedDataXmlUtf8(typeUri, contentAlgUri, cipherReferenceUri, recipient, effective.IncludeRecipientCertificate, customWrapped)
                : BuildDetachedEncryptedDataXmlUtf8(
                    typeUri,
                    contentAlgUri,
                    keyMgmtAlg,
                    cipherReferenceUri,
                    recipient,
                    effective.IncludeRecipientCertificate,
                    wrappedCek,
                    originatorPub,
                    originatorCurveOid);

            transferredCipher = true;
            return new DetachedEncryptedBinaryResult(encryptedDataXml, cipherPayload, cipherTotalLen);
        }
        finally
        {
            if (cek is not null)
                ZeroingArrayPool.Return(cek);
            if (wrappedCek is not null)
                CryptographicOperations.ZeroMemory(wrappedCek);
            if (originatorPub is not null)
                CryptographicOperations.ZeroMemory(originatorPub);
            if (!transferredCipher && cipherPayload is not null)
                CryptographicOperations.ZeroMemory(cipherPayload.AsSpan(0, Math.Min(cipherTotalLen, cipherPayload.Length)));
        }
    }

    /// <summary>
    /// Authenticates and decrypts raw binary AEAD ciphertext (<c>IV[12] || CT || TAG[16]</c>) described by
    /// <paramref name="descriptor"/> using RSA-OAEP-SHA256 key unwrapping and AES-GCM.
    /// </summary>
    /// <remarks>
    /// Requires an opt-in <see cref="XmlEncryptionProfile"/> with <see cref="XmlEncryptionProfile.AllowDetachedCipherReference"/>
    /// enabled. Fails closed on default <see cref="XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1"/>.
    /// </remarks>
    public static DetachedDecryptedBinaryResult DecryptDetachedBinary(
        ReadOnlySpan<byte> cipherPayload,
        DetachedEncryptedDataDescriptor descriptor,
        IXmlDecryptionKeyResolver keyResolver,
        XmlDecryptionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(keyResolver);

        XmlDecryptionOptions effective = options ?? new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
        XmlEncryptionProfile profile = effective.Profile;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt-detached-binary");

        DetachedDecryptedBinaryResult result;
        string resultContentAlgUri;
        XmlAlgorithmSecurityTier resultTier;
        try
        {
            if (!profile.AllowDetachedCipherReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

            string contentAlgUri = XmlSecurityAlgorithmUris.GetUri(descriptor.ContentEncryptionAlgorithm);
            if (!profile.IsContentEncryptionAlgorithmAllowed(contentAlgUri, out XmlContentEncryptionAlgorithm contentAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);

            if (cipherPayload.Length > effective.Limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
            if (cipherPayload.Length < GcmNonceBytes + GcmTagBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

            if (XmlSecurityAlgorithmUris.IsKeyAgreement(descriptor.KeyManagementAlgorithm))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            if (descriptor.KeyManagementAlgorithm != XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256 ||
                !profile.IsKeyManagementAlgorithmAllowed(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");

            var hint = new XmlEncryptedKeyHint(descriptor.KeyName, descriptor.CertificateDer);
            bool keyResolved = keyResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey resolved);
            if (!keyResolved || resolved.PrivateKey is null)
            {
                if (resolved.OwnsKey)
                    resolved.PrivateKey?.Dispose();
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            }

            int expectedKeyBytes = contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
            int plaintextLen = cipherPayload.Length - GcmNonceBytes - GcmTagBytes;
            byte[]? cek = null;
            byte[]? plaintextBuf = null;
            bool transferredPlaintext = false;

            try
            {
                cek = ArrayPool<byte>.Shared.Rent(expectedKeyBytes);
                plaintextBuf = plaintextLen == 0 ? [] : new byte[plaintextLen];

                try
                {
                    if (resolved.PrivateKey.KeySize < profile.MinimumRsaKeySizeBits ||
                        !resolved.PrivateKey.TryDecrypt(descriptor.WrappedKey.Span, cek.AsSpan(0, expectedKeyBytes), RSAEncryptionPadding.OaepSHA256, out int cekLen) ||
                        cekLen != expectedKeyBytes)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                }
                catch (CryptographicException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                try
                {
                    using var gcm = new AesGcm(cek.AsSpan(0, expectedKeyBytes), GcmTagBytes);
                    gcm.Decrypt(
                        cipherPayload[..GcmNonceBytes],
                        cipherPayload.Slice(GcmNonceBytes, plaintextLen),
                        cipherPayload.Slice(GcmNonceBytes + plaintextLen, GcmTagBytes),
                        plaintextBuf.AsSpan(0, plaintextLen));
                }
                catch (CryptographicException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                string kmUri = XmlSecurityAlgorithmUris.GetUri(descriptor.KeyManagementAlgorithm);
                resultContentAlgUri = contentAlgUri;
                resultTier = ResolveEncryptionTelemetryTier(profile, contentAlgUri, kmUri);
                result = new DetachedDecryptedBinaryResult(plaintextBuf, plaintextLen, contentAlgUri, kmUri, resultTier);
                transferredPlaintext = true;
            }
            finally
            {
                if (resolved.OwnsKey)
                    resolved.PrivateKey.Dispose();
                if (cek is not null)
                    ZeroingArrayPool.Return(cek);
                if (!transferredPlaintext && plaintextLen > 0 && plaintextBuf is not null)
                    CryptographicOperations.ZeroMemory(plaintextBuf.AsSpan(0, plaintextLen));
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                "decrypt",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effective.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                profile.Name,
                resultContentAlgUri,
                resultTier,
                signerThumbprintSha256: null,
                replayKeyHashSha256: null,
                startTimestamp,
                effective.AuditCallback);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Authenticates and decrypts raw binary AEAD ciphertext (<c>IV[12] || CT || TAG[16]</c>) described by
    /// <paramref name="descriptor"/> using ECDH-ES (or opt-in X25519), HKDF-SHA256, RFC 3394 AES Key Wrap, and AES-GCM.
    /// </summary>
    public static DetachedDecryptedBinaryResult DecryptDetachedBinary(
        ReadOnlySpan<byte> cipherPayload,
        DetachedEncryptedDataDescriptor descriptor,
        IXmlKeyAgreementDecryptionKeyResolver keyAgreementKeyResolver,
        XmlDecryptionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(keyAgreementKeyResolver);

        XmlDecryptionOptions effective = options ?? new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 };
        XmlEncryptionProfile profile = effective.Profile;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt-detached-binary");

        DetachedDecryptedBinaryResult result;
        string resultContentAlgUri;
        XmlAlgorithmSecurityTier resultTier;
        try
        {
            if (!profile.AllowDetachedCipherReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

            string contentAlgUri = XmlSecurityAlgorithmUris.GetUri(descriptor.ContentEncryptionAlgorithm);
            if (!profile.IsContentEncryptionAlgorithmAllowed(contentAlgUri, out XmlContentEncryptionAlgorithm contentAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);

            if (!XmlSecurityAlgorithmUris.IsKeyAgreement(descriptor.KeyManagementAlgorithm) ||
                !profile.IsKeyManagementAlgorithmAllowed(descriptor.KeyManagementAlgorithm))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
            }
            if (effective.KeyAgreementProvider is null || !effective.KeyAgreementProvider.Supports(descriptor.KeyManagementAlgorithm))
                XmlCryptoProviderCapabilities.EnsureSupported(descriptor.KeyManagementAlgorithm);

            if (cipherPayload.Length > effective.Limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
            if (cipherPayload.Length < GcmNonceBytes + GcmTagBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

            int expectedKeyBytes = contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
            int plaintextLen = cipherPayload.Length - GcmNonceBytes - GcmTagBytes;
            byte[]? cek = null;
            byte[]? plaintextBuf = null;
            bool transferredPlaintext = false;

            try
            {
                cek = ArrayPool<byte>.Shared.Rent(expectedKeyBytes);
                plaintextBuf = plaintextLen == 0 ? [] : new byte[plaintextLen];

                var hint = new XmlEncryptedKeyHint(descriptor.KeyName, descriptor.CertificateDer);
                _ = UnwrapKeyAgreementCek(
                    descriptor.KeyManagementAlgorithm,
                    descriptor.WrappedKey.Span,
                    descriptor.OriginatorPublicKey.Span,
                    descriptor.OriginatorCurveOid,
                    hint,
                    keyAgreementKeyResolver,
                    effective.KeyAgreementProvider,
                    cek.AsSpan(0, expectedKeyBytes),
                    profile.KeyConstraints);

                try
                {
                    using var gcm = new AesGcm(cek.AsSpan(0, expectedKeyBytes), GcmTagBytes);
                    gcm.Decrypt(
                        cipherPayload[..GcmNonceBytes],
                        cipherPayload.Slice(GcmNonceBytes, plaintextLen),
                        cipherPayload.Slice(GcmNonceBytes + plaintextLen, GcmTagBytes),
                        plaintextBuf.AsSpan(0, plaintextLen));
                }
                catch (CryptographicException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                string agreedKmUri = XmlSecurityAlgorithmUris.GetUri(descriptor.KeyManagementAlgorithm);
                resultContentAlgUri = contentAlgUri;
                resultTier = ResolveEncryptionTelemetryTier(profile, contentAlgUri, agreedKmUri);
                result = new DetachedDecryptedBinaryResult(plaintextBuf, plaintextLen, contentAlgUri, agreedKmUri, resultTier);
                transferredPlaintext = true;
            }
            finally
            {
                if (cek is not null)
                    ZeroingArrayPool.Return(cek);
                if (!transferredPlaintext && plaintextLen > 0 && plaintextBuf is not null)
                    CryptographicOperations.ZeroMemory(plaintextBuf.AsSpan(0, plaintextLen));
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                "decrypt",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effective.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                profile.Name,
                resultContentAlgUri,
                resultTier,
                signerThumbprintSha256: null,
                replayKeyHashSha256: null,
                startTimestamp,
                effective.AuditCallback);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Authenticates and decrypts raw binary detached ciphertext described by <paramref name="descriptor"/> using
    /// an algorithm-agnostic <see cref="IXmlKeyMaterialResolver"/> and per-profile URI-keyed cryptographic providers.
    /// </summary>
    public static DetachedDecryptedBinaryResult DecryptDetachedBinary(
        ReadOnlySpan<byte> cipherPayload,
        DetachedEncryptedDataDescriptor descriptor,
        IXmlKeyMaterialResolver keyMaterialResolver,
        XmlDecryptionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(keyMaterialResolver);

        XmlDecryptionOptions effective = options ?? new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
        XmlEncryptionProfile profile = effective.Profile;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt-detached-binary");

        DetachedDecryptedBinaryResult result;
        string resultContentAlgUri;
        XmlAlgorithmSecurityTier resultTier;
        try
        {
            if (!profile.AllowDetachedCipherReference)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

            string contentAlgUri = descriptor.ContentEncryptionAlgorithmUri;
            if (!profile.IsContentEncryptionAlgorithmUriAllowed(contentAlgUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");

            bool isCustomContent = profile.CryptoProviders.TryGetContentEncryptionProvider(contentAlgUri, out IXmlContentEncryptionProvider? customContentProv) &&
                customContentProv is not null;
            XmlContentEncryptionAlgorithm contentAlg = default;
            if (isCustomContent)
            {
                if (!customContentProv!.IsSupportedOnCurrentPlatform(contentAlgUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");
            }
            else
            {
                if (!profile.IsContentEncryptionAlgorithmAllowed(contentAlgUri, out contentAlg))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
                XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
            }

            string kmAlgUri = descriptor.KeyManagementAlgorithmUri;
            bool isCustomKm = profile.CryptoProviders.TryGetKeyManagementProvider(kmAlgUri, out IXmlKeyManagementProvider? customKmProv) &&
                customKmProv is not null;
            if (isCustomKm)
            {
                if (!profile.IsKeyManagementAlgorithmUriAllowed(kmAlgUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
                if (!customKmProv!.IsSupportedOnCurrentPlatform(kmAlgUri))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
            }

            if (cipherPayload.Length > effective.Limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");
            if (!isCustomContent && cipherPayload.Length < GcmNonceBytes + GcmTagBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

            int expectedKeyBytes = isCustomContent
                ? customContentProv!.GetKeyByteLength(contentAlgUri)
                : contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
            if (expectedKeyBytes <= 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
            int maxPlaintextLen = isCustomContent ? Math.Max(cipherPayload.Length, 1) : cipherPayload.Length - GcmNonceBytes - GcmTagBytes;
            byte[]? cek = null;
            byte[]? plaintextBuf = null;
            int plaintextLen = maxPlaintextLen;
            bool transferredPlaintext = false;

            try
            {
                cek = ArrayPool<byte>.Shared.Rent(expectedKeyBytes);
                plaintextBuf = maxPlaintextLen == 0 ? [] : new byte[maxPlaintextLen];
                var hint = new XmlEncryptedKeyHint(descriptor.KeyName, descriptor.CertificateDer);

                if (isCustomKm)
                {
                    XmlEncryptedKeyWireData wireData = descriptor.WireData ?? new XmlEncryptedKeyWireData(kmAlgUri)
                    {
                        WrappedKeyBytes = descriptor.WrappedKey,
                        OriginatorPublicKeyBytes = descriptor.OriginatorPublicKey,
                        OriginatorCurveOid = descriptor.OriginatorCurveOid,
                    };
                    var kmCtx = new XmlKeyManagementContext(profile.KeyConstraints, expectedKeyBytes, contentAlgUri);
                    try
                    {
                        _ = customKmProv!.UnwrapKey(wireData, hint, keyMaterialResolver, cek.AsSpan(0, expectedKeyBytes), kmCtx);
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                }
                else if (XmlSecurityAlgorithmUris.IsKeyAgreement(descriptor.KeyManagementAlgorithm))
                {
                    if (!profile.IsKeyManagementAlgorithmAllowed(descriptor.KeyManagementAlgorithm))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
                    if (effective.KeyAgreementProvider is null || !effective.KeyAgreementProvider.Supports(descriptor.KeyManagementAlgorithm))
                        XmlCryptoProviderCapabilities.EnsureSupported(descriptor.KeyManagementAlgorithm);
                    var bridge = new KeyMaterialToEcdhResolver(keyMaterialResolver, kmAlgUri);
                    _ = UnwrapKeyAgreementCek(
                        descriptor.KeyManagementAlgorithm,
                        descriptor.WrappedKey.Span,
                        descriptor.OriginatorPublicKey.Span,
                        descriptor.OriginatorCurveOid,
                        hint,
                        bridge,
                        effective.KeyAgreementProvider,
                        cek.AsSpan(0, expectedKeyBytes),
                        profile.KeyConstraints);
                }
                else
                {
                    if (!profile.IsKeyManagementAlgorithmUriAllowed(kmAlgUri) ||
                        descriptor.KeyManagementAlgorithm != XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256 ||
                        !profile.IsKeyManagementAlgorithmAllowed(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256))
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEY_MGMT_ALG");
                    }
                    if (!keyMaterialResolver.TryResolveKey(hint, kmAlgUri, out XmlResolvedKeyMaterial resolved) ||
                        resolved.PrivateKeyHandle is not RSA rsaKey)
                    {
                        if (resolved.OwnsKey && resolved.PrivateKeyHandle is IDisposable d)
                            d.Dispose();
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                    try
                    {
                        if (rsaKey.KeySize < profile.MinimumRsaKeySizeBits ||
                            !rsaKey.TryDecrypt(descriptor.WrappedKey.Span, cek.AsSpan(0, expectedKeyBytes), RSAEncryptionPadding.OaepSHA256, out int cekLen) ||
                            cekLen != expectedKeyBytes)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                        }
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                    finally
                    {
                        if (resolved.OwnsKey)
                            rsaKey.Dispose();
                    }
                }

                if (isCustomContent)
                {
                    try
                    {
                        plaintextLen = customContentProv!.Decrypt(cipherPayload, cek.AsSpan(0, expectedKeyBytes), contentAlgUri, plaintextBuf);
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                    if ((uint)plaintextLen > (uint)plaintextBuf.Length)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }
                else
                {
                    plaintextLen = cipherPayload.Length - GcmNonceBytes - GcmTagBytes;
                    try
                    {
                        using var gcm = new AesGcm(cek.AsSpan(0, expectedKeyBytes), GcmTagBytes);
                        gcm.Decrypt(
                            cipherPayload[..GcmNonceBytes],
                            cipherPayload.Slice(GcmNonceBytes, plaintextLen),
                            cipherPayload.Slice(GcmNonceBytes + plaintextLen, GcmTagBytes),
                            plaintextBuf.AsSpan(0, plaintextLen));
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                }

                resultContentAlgUri = contentAlgUri;
                resultTier = ResolveEncryptionTelemetryTier(profile, contentAlgUri, kmAlgUri);
                result = new DetachedDecryptedBinaryResult(plaintextBuf, plaintextLen, contentAlgUri, kmAlgUri, resultTier);
                transferredPlaintext = true;
            }
            finally
            {
                if (cek is not null)
                    ZeroingArrayPool.Return(cek);
                if (!transferredPlaintext && plaintextBuf is not null && maxPlaintextLen > 0)
                {
                    CryptographicOperations.ZeroMemory(plaintextBuf.AsSpan(0, Math.Min(maxPlaintextLen, plaintextBuf.Length)));
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                "decrypt",
                ex.FailureKind,
                ex.FailureCode,
                profile.Name,
                startTimestamp,
                effective.AuditCallback);
            throw;
        }

        try
        {
            XmlSecurityTelemetry.RecordSuccess(
                activity,
                "xmlenc",
                "decrypt-detached-binary",
                profile.Name,
                resultContentAlgUri,
                resultTier,
                signerThumbprintSha256: null,
                replayKeyHashSha256: null,
                startTimestamp,
                effective.AuditCallback);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Scans <paramref name="xmlUtf8"/> for detached <c>&lt;xenc:EncryptedData&gt;</c> elements carrying
    /// <c>&lt;xenc:CipherReference&gt;</c> under <paramref name="parentElementPath"/> (or as top-level elements
    /// when <paramref name="parentElementPath"/> is <see langword="null"/> or empty), enforcing strict XML Encryption 1.1
    /// structure and algorithm allowlisting.
    /// </summary>
    /// <remarks>
    /// Requires an opt-in <see cref="XmlEncryptionProfile"/> with <see cref="XmlEncryptionProfile.AllowDetachedCipherReference"/>
    /// enabled. Rejects <c>&lt;xenc:OAEPparams&gt;</c>, <c>&lt;ds:RetrievalMethod&gt;</c>, nested <c>&lt;xenc:EncryptedKey&gt;</c>,
    /// inline <c>&lt;xenc:CipherValue&gt;</c> on the outer descriptor, and disallowed algorithms.
    /// </remarks>
    public static IReadOnlyList<DetachedEncryptedDataDescriptor> ParseDetachedEncryptedDataDescriptors(
        ReadOnlySpan<byte> xmlUtf8,
        IReadOnlyList<XmlExpandedName>? parentElementPath = null,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        XmlDecryptionOptions effective = options ?? new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1 };
        XmlEncryptionProfile profile = effective.Profile;
        if (!profile.AllowDetachedCipherReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_CIPHER_REFERENCE_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        XmlSecurityLimits limits = effective.Limits;
        if (xmlUtf8.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (xmlUtf8.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        int targetDepth = (parentElementPath?.Count ?? 0) + 1;
        (byte[] Local, byte[] Ns)[]? expectedParentUtf8 = null;
        if (parentElementPath is { Count: > 0 })
        {
            expectedParentUtf8 = new (byte[] Local, byte[] Ns)[parentElementPath.Count];
            for (int i = 0; i < parentElementPath.Count; i++)
            {
                expectedParentUtf8[i] = (
                    Encoding.UTF8.GetBytes(parentElementPath[i].Name),
                    parentElementPath[i].Namespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(parentElementPath[i].Namespace));
            }
        }

        var reader = new Utf8XmlReader(xmlUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var arena = new Utf8ByteArena(4096, Math.Min(Math.Max(limits.MaxDecodedCharacters, 4096), 4 * 1024 * 1024));
        InlineBuffer16<DetachedFrame> stackInline = default;
        var stack = new StackList<DetachedFrame>(stackInline);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        InlineBuffer16<DetachedAttrSlice> attrInline = default;
        var rawAttrs = new StackList<DetachedAttrSlice>(attrInline);
        var descriptors = new List<DetachedEncryptedDataDescriptor>(4);

        using var algWriter = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using var keyNameWriter = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using var wrappedCekB64Writer = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true);
        using var certB64Writer = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using var origPubB64Writer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);

        bool inEncData = false;
        int encDepth = -1;
        int encStart = -1;
        string? curType = null;
        int contentAlgOff = -1, contentAlgLen = 0;
        int keyMgmtAlgOff = -1, keyMgmtAlgLen = 0;
        int keyMgmtDigestAlgOff = -1, keyMgmtDigestAlgLen = 0;
        int kdfDigestAlgOff = -1, kdfDigestAlgLen = 0;
        int mgfAlgOff = -1, mgfAlgLen = 0;
        int agreementAlgOff = -1, agreementAlgLen = 0;
        int kdfAlgOff = -1, kdfAlgLen = 0;
        string? curOrigCurveOid = null;
        string? curKeyName = null;
        string? curCipherRefUri = null;
        bool hasWrappedCek = false;
        bool hasCert = false;
        bool hasOrigPub = false;
        int contentAlgCount = 0, outerKeyInfoCount = 0, encKeyCount = 0, keyMgmtCount = 0, keyMgmtDigestCount = 0, kdfDigestCount = 0, mgfCount = 0;
        int agreementCount = 0, kdfCount = 0, origKeyInfoCount = 0, recKeyInfoCount = 0, keyValueCount = 0, ecKeyValueCount = 0, namedCurveCount = 0, pubKeyCount = 0;
        int innerKeyInfoCount = 0, keyNameCount = 0, x509DataCount = 0, x509CertCount = 0;
        int keyCipherDataCount = 0, keyCipherValCount = 0, outerCipherDataCount = 0, cipherRefCount = 0;
        int textRole = 0; // 1 = KeyName, 2 = CipherValue, 3 = X509Certificate, 4 = OriginatorPublicKey
        int textDepth = -1;
        int currentLeafChars = 0;
        long workUnits = 0;
        long decodedChars = 0;
        long decodedBase64Bytes = 0;
        int maxLeafChars = (int)Math.Min(limits.MaxDecodedBase64Bytes * 2L, 64 * 1024);

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    int arenaMark = arena.Mark();
                    nsResolver.PushScope();
                    if (inEncData && textRole != 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    int startOff = checked((int)reader.TokenStartIndex);
                    ArenaSlice prefix = arena.AppendPrefix(ref reader);
                    ArenaSlice local = arena.AppendLocalName(ref reader);
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_WORK_UNITS");

                        ArenaSlice ap = arena.AppendPrefix(ref reader);
                        ArenaSlice al = arena.AppendLocalName(ref reader);
                        ArenaSlice av = arena.AppendNormalizedValue(ref reader);

                        ReadOnlySpan<byte> apSpan = arena.GetSpan(ap);
                        ReadOnlySpan<byte> alSpan = arena.GetSpan(al);
                        ReadOnlySpan<byte> avSpan = arena.GetSpan(av);

                        decodedChars += XmlEncoding.CountUtf16Chars(avSpan);
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

                        if (apSpan.IsEmpty && alSpan.SequenceEqual("xmlns"u8))
                        {
                            if (nsResolver.BindingCount >= limits.MaxNamespaceBindings)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACE_BINDINGS");
                            if (!XmlSecurityPreflight.IsAbsoluteNamespaceUri(avSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_RELATIVE_NAMESPACE_URI");
                            nsResolver.Declare([], avSpan);
                        }
                        else if (apSpan.SequenceEqual("xmlns"u8))
                        {
                            if (nsResolver.BindingCount >= limits.MaxNamespaceBindings)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACE_BINDINGS");
                            if (!XmlSecurityPreflight.IsAbsoluteNamespaceUri(avSpan))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_RELATIVE_NAMESPACE_URI");
                            nsResolver.Declare(alSpan, avSpan);
                        }
                        else
                        {
                            rawAttrs.Add(new DetachedAttrSlice(ap, al, av));
                        }
                    }

                    if (!nsResolver.TryLookupNamespace(arena.GetSpan(prefix), isAttribute: false, out ReadOnlySpan<byte> nsUri))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNDECLARED_NAMESPACE");
                    ArenaSlice ns = nsUri.IsEmpty ? ArenaSlice.Empty : arena.Append(nsUri);

                    nsResolver.BeginAttributeCheck();
                    for (int ai = 0; ai < rawAttrs.Count; ai++)
                    {
                        DetachedAttrSlice attr = rawAttrs[ai];
                        if (!nsResolver.TryLookupNamespace(arena.GetSpan(attr.Prefix), isAttribute: true, out ReadOnlySpan<byte> attrNs))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBOUND_PREFIX");
                        if (!nsResolver.TryAddExpandedAttribute(attrNs, arena.GetSpan(attr.Local)))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DUPLICATE_ATTRIBUTE");
                    }

                    ReadOnlySpan<byte> localSpan = arena.GetSpan(local);
                    ReadOnlySpan<byte> nsSpan = arena.GetSpan(ns);

                    if (!inEncData && depth == targetDepth &&
                        localSpan.SequenceEqual("EncryptedData"u8) &&
                        nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                        MatchesParentPathUtf8(ref stack, ref arena, expectedParentUtf8))
                    {
                        if (descriptors.Count >= limits.MaxEncryptedNodes)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_ENCRYPTED_NODES");

                        inEncData = true;
                        encDepth = depth;
                        encStart = startOff;
                        curType = GetUnqualifiedAttrString(ref rawAttrs, ref arena, "Type"u8);
                        algWriter.Reset();
                        keyNameWriter.Reset();
                        wrappedCekB64Writer.Reset();
                        certB64Writer.Reset();
                        origPubB64Writer.Reset();
                        contentAlgOff = keyMgmtAlgOff = keyMgmtDigestAlgOff = kdfDigestAlgOff = mgfAlgOff = agreementAlgOff = kdfAlgOff = -1;
                        contentAlgLen = keyMgmtAlgLen = keyMgmtDigestAlgLen = kdfDigestAlgLen = mgfAlgLen = agreementAlgLen = kdfAlgLen = 0;
                        curOrigCurveOid = null;
                        curKeyName = null;
                        curCipherRefUri = null;
                        hasWrappedCek = false;
                        hasCert = false;
                        hasOrigPub = false;
                        contentAlgCount = outerKeyInfoCount = encKeyCount = keyMgmtCount = keyMgmtDigestCount = kdfDigestCount = mgfCount = 0;
                        agreementCount = kdfCount = origKeyInfoCount = recKeyInfoCount = keyValueCount = ecKeyValueCount = namedCurveCount = pubKeyCount = 0;
                        innerKeyInfoCount = keyNameCount = x509DataCount = x509CertCount = 0;
                        keyCipherDataCount = keyCipherValCount = outerCipherDataCount = cipherRefCount = 0;
                    }
                    else if (inEncData)
                    {
                        DetachedFrame parentFrame = stack[^1];
                        ReadOnlySpan<byte> parentLocal = arena.GetSpan(parentFrame.Local);
                        ReadOnlySpan<byte> parentNs = arena.GetSpan(parentFrame.Ns);
                        int relDepth = depth - encDepth;

                        // Strict XML Encryption 1.1 child allowlisting (rejects OAEPparams, RetrievalMethod, nested EncryptedKey, duplicates).
                        if (relDepth == 1 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("EncryptedData"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("EncryptionMethod"u8))
                            {
                                if (++contentAlgCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out contentAlgOff, out contentAlgLen);
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyInfo"u8))
                            {
                                if (++outerKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("CipherData"u8))
                            {
                                if (++outerCipherDataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("CipherData"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("CipherReference"u8))
                            {
                                if (++cipherRefCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curCipherRefUri = GetUnqualifiedAttrString(ref rawAttrs, ref arena, "URI"u8);
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) &&
                            parentLocal.SequenceEqual("KeyInfo"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("EncryptedKey"u8))
                            {
                                if (++encKeyCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 3 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("EncryptedKey"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("EncryptionMethod"u8))
                            {
                                if (++keyMgmtCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out keyMgmtAlgOff, out keyMgmtAlgLen);
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyInfo"u8))
                            {
                                if (++innerKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("CipherData"u8))
                            {
                                if (++keyCipherDataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("EncryptionMethod"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("DigestMethod"u8))
                            {
                                if (++keyMgmtDigestCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out keyMgmtDigestAlgOff, out keyMgmtDigestAlgLen);
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEnc11NamespaceUtf8) && localSpan.SequenceEqual("MGF"u8))
                            {
                                if (++mgfCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out mgfAlgOff, out mgfAlgLen);
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEnc11NamespaceUtf8) && localSpan.SequenceEqual("KeyDerivationMethod"u8))
                            {
                                if (++kdfCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out kdfAlgOff, out kdfAlgLen);
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 5 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEnc11NamespaceUtf8) &&
                            parentLocal.SequenceEqual("KeyDerivationMethod"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("DigestMethod"u8))
                            {
                                if (++kdfDigestCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out kdfDigestAlgOff, out kdfDigestAlgLen);
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) &&
                            parentLocal.SequenceEqual("KeyInfo"u8))
                        {
                            if (agreementCount == 0 && nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("AgreementMethod"u8))
                            {
                                if (keyNameCount > 0 || x509DataCount > 0)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                agreementCount++;
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out agreementAlgOff, out agreementAlgLen);
                            }
                            else if (agreementCount == 0 && nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyName"u8))
                            {
                                if (++keyNameCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 1;
                                textDepth = depth;
                                currentLeafChars = 0;
                                keyNameWriter.Reset();
                            }
                            else if (agreementCount == 0 && nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("X509Data"u8))
                            {
                                if (++x509DataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 5 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("AgreementMethod"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEnc11NamespaceUtf8) && localSpan.SequenceEqual("KeyDerivationMethod"u8))
                            {
                                if (++kdfCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out kdfAlgOff, out kdfAlgLen);
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("OriginatorKeyInfo"u8))
                            {
                                if (++origKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("RecipientKeyInfo"u8))
                            {
                                if (++recKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 6 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEnc11NamespaceUtf8) &&
                            parentLocal.SequenceEqual("KeyDerivationMethod"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("DigestMethod"u8))
                            {
                                if (++kdfDigestCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                StoreAttrInWriter(ref rawAttrs, ref arena, "Algorithm"u8, algWriter, out kdfDigestAlgOff, out kdfDigestAlgLen);
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 6 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("OriginatorKeyInfo"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyValue"u8))
                            {
                                if (++keyValueCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 7 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) &&
                            parentLocal.SequenceEqual("KeyValue"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsig11NamespaceUtf8) && localSpan.SequenceEqual("ECKeyValue"u8))
                            {
                                if (++ecKeyValueCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 8 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsig11NamespaceUtf8) &&
                            parentLocal.SequenceEqual("ECKeyValue"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsig11NamespaceUtf8) && localSpan.SequenceEqual("NamedCurve"u8))
                            {
                                if (++namedCurveCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                string? curveUri = GetUnqualifiedAttrString(ref rawAttrs, ref arena, "URI"u8);
                                if (curveUri is null || !curveUri.StartsWith("urn:oid:", StringComparison.Ordinal) || curveUri.Length <= 8)
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curOrigCurveOid = curveUri[8..];
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsig11NamespaceUtf8) && localSpan.SequenceEqual("PublicKey"u8))
                            {
                                if (++pubKeyCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 4;
                                textDepth = depth;
                                currentLeafChars = 0;
                                origPubB64Writer.Reset();
                                hasOrigPub = true;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 6 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("RecipientKeyInfo"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("KeyName"u8))
                            {
                                if (++keyNameCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 1;
                                textDepth = depth;
                                currentLeafChars = 0;
                                keyNameWriter.Reset();
                            }
                            else if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("X509Data"u8))
                            {
                                if (++x509DataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if ((relDepth == 5 || relDepth == 7) &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) &&
                            parentLocal.SequenceEqual("X509Data"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlDsigNamespaceUtf8) && localSpan.SequenceEqual("X509Certificate"u8))
                            {
                                if (++x509CertCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 3;
                                textDepth = depth;
                                currentLeafChars = 0;
                                certB64Writer.Reset();
                                hasCert = true;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 &&
                            parentNs.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) &&
                            parentLocal.SequenceEqual("CipherData"u8))
                        {
                            if (nsSpan.SequenceEqual(XmlSecurityAlgorithmUris.XmlEncNamespaceUtf8) && localSpan.SequenceEqual("CipherValue"u8))
                            {
                                if (++keyCipherValCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 2;
                                textDepth = depth;
                                currentLeafChars = 0;
                                wrappedCekB64Writer.Reset();
                                hasWrappedCek = true;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                    }

                    stack.Add(new DetachedFrame(local, ns, arenaMark));
                    continue;
                }

                if (inEncData && textRole != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    XmlPooledBufferWriter targetWriter = textRole switch
                    {
                        1 => keyNameWriter,
                        2 => wrappedCekB64Writer,
                        4 => origPubB64Writer,
                        _ => certB64Writer,
                    };
                    int before = targetWriter.WrittenCount;
                    AppendTextValueUtf8(ref reader, targetWriter);
                    int addedUtf16 = XmlEncoding.CountUtf16Chars(targetWriter.WrittenSpan[before..]);
                    decodedChars += addedUtf16;
                    if (decodedChars > limits.MaxDecodedCharacters)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");
                    currentLeafChars += addedUtf16;
                    if (currentLeafChars > maxLeafChars)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (inEncData && textRole != 0 && depth == textDepth)
                    {
                        if (textRole == 1)
                            curKeyName = Encoding.UTF8.GetString(keyNameWriter.WrittenSpan).Trim();
                        textRole = 0;
                        textDepth = -1;
                    }

                    if (inEncData && depth == encDepth)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        if (cipherRefCount != 1 || string.IsNullOrWhiteSpace(curCipherRefUri))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

                        if (contentAlgCount != 1 || outerKeyInfoCount != 1 || encKeyCount != 1 || keyMgmtCount != 1 ||
                            keyCipherDataCount != 1 || keyCipherValCount != 1 || outerCipherDataCount != 1)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }

                        ReadOnlySpan<byte> algSpan = algWriter.WrittenSpan;
                        ReadOnlySpan<byte> contentAlgUtf8 = contentAlgOff >= 0 ? algSpan.Slice(contentAlgOff, contentAlgLen) : default;
                        ReadOnlySpan<byte> keyMgmtAlgUtf8 = keyMgmtAlgOff >= 0 ? algSpan.Slice(keyMgmtAlgOff, keyMgmtAlgLen) : default;
                        ReadOnlySpan<byte> keyMgmtDigestAlgUtf8 = keyMgmtDigestAlgOff >= 0 ? algSpan.Slice(keyMgmtDigestAlgOff, keyMgmtDigestAlgLen) : default;
                        ReadOnlySpan<byte> kdfDigestAlgUtf8 = kdfDigestAlgOff >= 0 ? algSpan.Slice(kdfDigestAlgOff, kdfDigestAlgLen) : default;
                        ReadOnlySpan<byte> mgfAlgUtf8 = mgfAlgOff >= 0 ? algSpan.Slice(mgfAlgOff, mgfAlgLen) : default;

                        string contentAlgUriStr;
                        if (profile.IsContentEncryptionAlgorithmAllowed(contentAlgUtf8, out XmlContentEncryptionAlgorithm parsedContentAlg))
                        {
                            contentAlgUriStr = XmlSecurityAlgorithmUris.GetUri(parsedContentAlg);
                        }
                        else
                        {
                            contentAlgUriStr = Encoding.UTF8.GetString(contentAlgUtf8);
                            if (!profile.IsContentEncryptionAlgorithmUriAllowed(contentAlgUriStr) ||
                                !profile.CryptoProviders.TryGetContentEncryptionProvider(contentAlgUriStr, out IXmlContentEncryptionProvider? encProv) ||
                                encProv is null)
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
                            }
                            if (!encProv.IsSupportedOnCurrentPlatform(contentAlgUriStr))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");
                        }

                        XmlKeyManagementAlgorithm parsedKeyMgmtAlg = default;
                        string keyMgmtAlgUriStr;
                        byte[]? origPubBytes = null;
                        XmlEncryptedKeyWireData? wireData = null;
                        string rawKmUri = Encoding.UTF8.GetString(keyMgmtAlgUtf8);
                        if (profile.CryptoProviders.TryGetKeyManagementProvider(rawKmUri, out IXmlKeyManagementProvider? customKmProv) &&
                            customKmProv is not null &&
                            profile.IsKeyManagementAlgorithmUriAllowed(rawKmUri))
                        {
                            if (!customKmProv.IsSupportedOnCurrentPlatform(rawKmUri))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
                            keyMgmtAlgUriStr = rawKmUri;
                            if (agreementCount == 1 && hasOrigPub && !XmlWhitespace.IsAllXmlWhitespace(origPubB64Writer.WrittenSpan))
                            {
                                origPubBytes = DecodeDetachedBase64(origPubB64Writer.WrittenSpan, XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");
                                decodedBase64Bytes += origPubBytes.Length;
                                if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                                {
                                    CryptographicOperations.ZeroMemory(origPubBytes);
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");
                                }
                            }
                            wireData = new XmlEncryptedKeyWireData(keyMgmtAlgUriStr)
                            {
                                AgreementMethodUri = agreementAlgOff >= 0 ? Encoding.UTF8.GetString(algSpan.Slice(agreementAlgOff, agreementAlgLen)) : null,
                                KeyDerivationMethodUri = kdfAlgOff >= 0 ? Encoding.UTF8.GetString(algSpan.Slice(kdfAlgOff, kdfAlgLen)) : null,
                                KdfDigestMethodUri = kdfDigestAlgOff >= 0 ? Encoding.UTF8.GetString(algSpan.Slice(kdfDigestAlgOff, kdfDigestAlgLen)) : null,
                                KeyWrapAlgorithmUri = rawKmUri,
                                OaepDigestMethodUri = keyMgmtDigestAlgOff >= 0 ? Encoding.UTF8.GetString(algSpan.Slice(keyMgmtDigestAlgOff, keyMgmtDigestAlgLen)) : null,
                                MgfAlgorithmUri = mgfAlgOff >= 0 ? Encoding.UTF8.GetString(algSpan.Slice(mgfAlgOff, mgfAlgLen)) : null,
                                OriginatorCurveOid = curOrigCurveOid,
                                OriginatorPublicKeyBytes = origPubBytes ?? ReadOnlyMemory<byte>.Empty,
                            };
                        }
                        else if (agreementCount == 1)
                        {
                            if (mgfCount != 0 || keyMgmtDigestCount != 0 || kdfCount != 1 || kdfDigestCount != 1 || origKeyInfoCount != 1 ||
                                keyValueCount != 1 || ecKeyValueCount != 1 || namedCurveCount != 1 || pubKeyCount != 1 ||
                                !hasOrigPub || XmlWhitespace.IsAllXmlWhitespace(origPubB64Writer.WrittenSpan))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }

                            ReadOnlySpan<byte> agreementAlgUtf8 = agreementAlgOff >= 0 ? algSpan.Slice(agreementAlgOff, agreementAlgLen) : default;
                            ReadOnlySpan<byte> kdfAlgUtf8 = kdfAlgOff >= 0 ? algSpan.Slice(kdfAlgOff, kdfAlgLen) : default;
                            if (!profile.IsKeyAgreementAlgorithmAllowed(agreementAlgUtf8, kdfAlgUtf8, kdfDigestAlgUtf8, keyMgmtAlgUtf8, out parsedKeyMgmtAlg))
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
                            if (effective.KeyAgreementProvider is null || !effective.KeyAgreementProvider.Supports(parsedKeyMgmtAlg))
                                XmlCryptoProviderCapabilities.EnsureSupported(parsedKeyMgmtAlg);
                            keyMgmtAlgUriStr = XmlSecurityAlgorithmUris.GetUri(parsedKeyMgmtAlg);

                            origPubBytes = DecodeDetachedBase64(origPubB64Writer.WrittenSpan, XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");
                            decodedBase64Bytes += origPubBytes.Length;
                            if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                            {
                                CryptographicOperations.ZeroMemory(origPubBytes);
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");
                            }
                        }
                        else
                        {
                            if (keyMgmtDigestCount != 1 || kdfCount != 0 || kdfDigestCount != 0 || mgfCount != 1 ||
                                !profile.IsKeyManagementAlgorithmAllowed(keyMgmtAlgUtf8, keyMgmtDigestAlgUtf8, mgfAlgUtf8, out parsedKeyMgmtAlg))
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENCRYPTION_ALG");
                            }
                            keyMgmtAlgUriStr = XmlSecurityAlgorithmUris.GetUri(parsedKeyMgmtAlg);
                        }

                        if (!hasWrappedCek || XmlWhitespace.IsAllXmlWhitespace(wrappedCekB64Writer.WrittenSpan))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                        byte[] wrapped = DecodeDetachedBase64(wrappedCekB64Writer.WrittenSpan, XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                        decodedBase64Bytes += wrapped.Length;
                        if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                        {
                            CryptographicOperations.ZeroMemory(wrapped);
                            if (origPubBytes is not null)
                                CryptographicOperations.ZeroMemory(origPubBytes);
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");
                        }

                        byte[] certDer = [];
                        if (hasCert && !XmlWhitespace.IsAllXmlWhitespace(certB64Writer.WrittenSpan))
                        {
                            certDer = DecodeDetachedBase64(certB64Writer.WrittenSpan, XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_BASE64");
                            decodedBase64Bytes += certDer.Length;
                            if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                            {
                                CryptographicOperations.ZeroMemory(wrapped);
                                if (origPubBytes is not null)
                                    CryptographicOperations.ZeroMemory(origPubBytes);
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");
                            }
                        }

                        if (wireData is not null)
                        {
                            wireData = new XmlEncryptedKeyWireData(wireData.EncryptionMethodUri)
                            {
                                AgreementMethodUri = wireData.AgreementMethodUri,
                                KeyDerivationMethodUri = wireData.KeyDerivationMethodUri,
                                KdfDigestMethodUri = wireData.KdfDigestMethodUri,
                                KeyWrapAlgorithmUri = wireData.KeyWrapAlgorithmUri,
                                OaepDigestMethodUri = wireData.OaepDigestMethodUri,
                                MgfAlgorithmUri = wireData.MgfAlgorithmUri,
                                OriginatorCurveOid = wireData.OriginatorCurveOid,
                                OriginatorPublicKeyBytes = wireData.OriginatorPublicKeyBytes,
                                WrappedKeyBytes = wrapped,
                            };
                        }

                        descriptors.Add(new DetachedEncryptedDataDescriptor(
                            curCipherRefUri,
                            curType,
                            parsedContentAlg,
                            curKeyName,
                            certDer,
                            wrapped,
                            encStart,
                            endOff,
                            parsedKeyMgmtAlg,
                            curOrigCurveOid,
                            origPubBytes,
                            contentAlgUriStr,
                            keyMgmtAlgUriStr,
                            wireData));

                        inEncData = false;
                        encDepth = -1;
                    }

                    if (depth > 0)
                    {
                        DetachedFrame frame = stack[depth - 1];
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                        arena.Rewind(frame.ArenaMark);
                    }
                }
                else if (reader.TokenType == XmlTokenType.XmlDeclaration)
                {
                    XmlSecurityPreflight.ValidateXmlDeclarationVersion(ref reader);
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex)
        {
            throw ex.FailureKind switch
            {
                XmlProcessingFailureKind.MaxDepthExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DEPTH", ex),
                XmlProcessingFailureKind.MaxAttributesExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_ATTRIBUTES", ex),
                XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACES", ex),
                XmlProcessingFailureKind.MaxNameLengthExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAME_LENGTH", ex),
                XmlProcessingFailureKind.MaxSizeExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_NAMESPACE_BINDINGS", ex),
                XmlProcessingFailureKind.DtdProhibited => XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_DTD_PROHIBITED", ex),
                _ => XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex),
            };
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML", ex);
        }
        finally
        {
            rawAttrs.Dispose();
            stack.Dispose();
            arena.Dispose();
        }

        return descriptors;
    }

    private static byte[] BuildDetachedEncryptedDataXmlUtf8(
        string typeUri,
        string contentAlgUri,
        string cipherReferenceUri,
        XmlEncryptionRecipient recipient,
        bool includeRecipientCertificate,
        XmlWrappedKeyResult wrapped)
    {
        using var sink = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
        {
            writer.StartElement("xenc:EncryptedData");
            writer.Attribute("xmlns:xenc", XmlSecurityAlgorithmUris.XmlEncNamespace);
            writer.Attribute("Type", typeUri);

            writer.StartElement("xenc:EncryptionMethod");
            writer.Attribute("Algorithm", contentAlgUri);
            writer.EndElement();

            writer.StartElement("ds:KeyInfo");
            writer.Attribute("xmlns:ds", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteCustomEncryptedKeyElement(writer, wrapped, recipient, includeRecipientCertificate);
            writer.EndElement(); // ds:KeyInfo

            writer.StartElement("xenc:CipherData");
            writer.StartElement("xenc:CipherReference");
            writer.Attribute("URI", cipherReferenceUri);
            writer.EndElement();
            writer.EndElement();

            writer.EndElement(); // xenc:EncryptedData
            writer.Complete();
        }
        return sink.ToArray();
    }

    private static byte[] BuildDetachedEncryptedDataXmlUtf8(
        string typeUri,
        string contentAlgUri,
        XmlKeyManagementAlgorithm keyMgmtAlg,
        string cipherReferenceUri,
        XmlEncryptionRecipient recipient,
        bool includeRecipientCertificate,
        ReadOnlySpan<byte> wrappedCek,
        ReadOnlySpan<byte> originatorPublicKey,
        string? originatorCurveOid)
    {
        using var sink = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
        {
            writer.StartElement("xenc:EncryptedData");
            writer.Attribute("xmlns:xenc", XmlSecurityAlgorithmUris.XmlEncNamespace);
            writer.Attribute("Type", typeUri);

            writer.StartElement("xenc:EncryptionMethod");
            writer.Attribute("Algorithm", contentAlgUri);
            writer.EndElement();

            writer.StartElement("ds:KeyInfo");
            writer.Attribute("xmlns:ds", XmlSecurityAlgorithmUris.XmlDsigNamespace);
            WriteEncryptedKeyElement(
                writer,
                keyMgmtAlg,
                recipient,
                includeRecipientCertificate,
                wrappedCek,
                originatorPublicKey,
                originatorCurveOid);
            writer.EndElement(); // ds:KeyInfo

            writer.StartElement("xenc:CipherData");
            writer.StartElement("xenc:CipherReference");
            writer.Attribute("URI", cipherReferenceUri);
            writer.EndElement();
            writer.EndElement();

            writer.EndElement(); // xenc:EncryptedData
            writer.Complete();
        }

        return sink.ToArray();
    }

    private static bool MatchesParentPathUtf8(
        ref StackList<DetachedFrame> stack,
        ref Utf8ByteArena arena,
        (byte[] Local, byte[] Ns)[]? expectedPath)
    {
        if (expectedPath is null || expectedPath.Length == 0)
            return stack.Count == 0;

        if (stack.Count != expectedPath.Length)
            return false;

        for (int i = 0; i < expectedPath.Length; i++)
        {
            if (!arena.Equals(stack[i].Local, expectedPath[i].Local) ||
                !arena.Equals(stack[i].Ns, expectedPath[i].Ns))
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetUnqualifiedAttrString(
        ref StackList<DetachedAttrSlice> attrs,
        ref Utf8ByteArena arena,
        ReadOnlySpan<byte> name)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.IsEmpty && arena.Equals(attrs[i].Local, name))
                return Encoding.UTF8.GetString(arena.GetSpan(attrs[i].Value));
        }
        return null;
    }

    private static void StoreAttrInWriter(
        ref StackList<DetachedAttrSlice> attrs,
        ref Utf8ByteArena arena,
        ReadOnlySpan<byte> name,
        XmlPooledBufferWriter writer,
        out int offset,
        out int length)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.IsEmpty && arena.Equals(attrs[i].Local, name))
            {
                ReadOnlySpan<byte> span = arena.GetSpan(attrs[i].Value);
                offset = writer.WrittenCount;
                length = span.Length;
                writer.Write(span);
                return;
            }
        }

        offset = -1;
        length = 0;
    }

    private static void AppendTextValueUtf8(ref Utf8XmlReader reader, XmlPooledBufferWriter writer)
    {
        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> span = reader.ValueSpan;
            if (!span.IsEmpty)
                writer.Write(span);
            return;
        }

        int rawLen = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
        if (rawLen == 0)
            return;

        byte[] rented = ArrayPool<byte>.Shared.Rent(rawLen);
        try
        {
            if (!reader.TryCopyValueTo(rented, out int written))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
            if (written > 0)
                writer.Write(rented.AsSpan(0, written));
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private static byte[] DecodeDetachedBase64(ReadOnlySpan<byte> utf8WithWhitespace, XmlSecurityFailureKind failureKind, string failureCode)
    {
        byte[]? rentedClean = null;
        StackBuffer512<byte> stackCleanStorage = default;
        Span<byte> stackClean = stackCleanStorage.AsSpan();
        Span<byte> clean = utf8WithWhitespace.Length <= stackClean.Length
            ? stackClean
            : (rentedClean = ArrayPool<byte>.Shared.Rent(utf8WithWhitespace.Length));

        try
        {
            int cleanLen = XmlEncoding.RemoveXmlWhitespace(utf8WithWhitespace, clean);
            ReadOnlySpan<byte> src = clean[..cleanLen];
            if (src.IsEmpty || (src.Length & 3) != 0)
                throw XmlSecurityException.Create(failureKind, failureCode);

            int pad = 0;
            if (src[^1] == (byte)'=') pad++;
            if (src.Length >= 2 && src[^2] == (byte)'=') pad++;
            int expected = (src.Length / 4) * 3 - pad;
            if (expected <= 0)
                throw XmlSecurityException.Create(failureKind, failureCode);

            byte[] decoded = new byte[expected];
            OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(src, decoded, out int consumed, out int written, isFinalBlock: true);
            if (status != OperationStatus.Done || consumed != src.Length || written != expected ||
                !Utf8XmlBase64Decoder.HasCanonicalPaddingBits(src))
            {
                CryptographicOperations.ZeroMemory(decoded);
                throw XmlSecurityException.Create(failureKind, failureCode);
            }
            return decoded;
        }
        finally
        {
            if (rentedClean is not null)
                ZeroingArrayPool.Return(rentedClean);
            else
                CryptographicOperations.ZeroMemory(stackClean);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct DetachedFrame(ArenaSlice Local, ArenaSlice Ns, int ArenaMark);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct DetachedAttrSlice(ArenaSlice Prefix, ArenaSlice Local, ArenaSlice Value);
}
