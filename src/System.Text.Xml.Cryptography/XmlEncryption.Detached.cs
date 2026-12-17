using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Owned, disposable result of <see cref="XmlEncryption.EncryptDetachedBinary"/> containing the
/// <c>&lt;xenc:EncryptedData&gt;</c> descriptor XML (carrying <c>&lt;xenc:CipherReference&gt;</c>)
/// and raw binary AEAD ciphertext (<c>IV[12] || CT || TAG[16]</c>). Disposing zeroes the ciphertext buffer.
/// </summary>
public sealed class DetachedEncryptedBinaryResult : IDisposable
{
    private byte[]? _encryptedDataXmlUtf8;
    private byte[]? _cipherPayload;
    private readonly int _cipherLength;
    private readonly bool _returnCipherToPool;
    private bool _disposed;

    internal DetachedEncryptedBinaryResult(byte[] encryptedDataXmlUtf8, byte[] cipherPayload, int cipherLength, bool returnCipherToPool)
    {
        _encryptedDataXmlUtf8 = encryptedDataXmlUtf8;
        _cipherPayload = cipherPayload;
        _cipherLength = cipherLength;
        _returnCipherToPool = returnCipherToPool;
    }

    /// <summary>Gets the UTF-8 encoded <c>&lt;xenc:EncryptedData&gt;</c> XML descriptor referencing the detached ciphertext.</summary>
    public ReadOnlyMemory<byte> EncryptedDataXmlUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _encryptedDataXmlUtf8;
        }
    }

    /// <summary>Gets the raw binary AEAD payload (<c>IV[12] || Ciphertext || Tag[16]</c>).</summary>
    public ReadOnlyMemory<byte> CipherPayload
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _cipherPayload.AsMemory(0, _cipherLength);
        }
    }

    /// <summary>Copies the UTF-8 <c>&lt;xenc:EncryptedData&gt;</c> descriptor into a new byte array.</summary>
    public byte[] ToEncryptedDataXmlUtf8Bytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _encryptedDataXmlUtf8!.ToArray();
    }

    /// <summary>Copies the raw binary AEAD payload into a new byte array.</summary>
    public byte[] ToCipherPayloadBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _cipherPayload.AsSpan(0, _cipherLength).ToArray();
    }

    /// <summary>Zeroes the owned ciphertext buffer and releases pooled memory.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        byte[]? cipher = _cipherPayload;
        _cipherPayload = null;
        if (cipher is not null)
        {
            CryptographicOperations.ZeroMemory(cipher.AsSpan(0, Math.Min(_cipherLength, cipher.Length)));
            if (_returnCipherToPool)
                ArrayPool<byte>.Shared.Return(cipher);
        }

        _encryptedDataXmlUtf8 = null;
    }
}

/// <summary>
/// Owned, disposable plaintext produced by <see cref="XmlEncryption.DecryptDetachedBinary"/>.
/// Disposing zeroes the pooled plaintext buffer with <see cref="CryptographicOperations.ZeroMemory"/>.
/// </summary>
public sealed class DetachedDecryptedBinaryResult : IDisposable
{
    private byte[]? _buffer;
    private readonly int _length;
    private readonly bool _returnToPool;
    private bool _disposed;

    internal DetachedDecryptedBinaryResult(byte[] buffer, int length, bool returnToPool)
    {
        _buffer = buffer;
        _length = length;
        _returnToPool = returnToPool;
    }

    /// <summary>Gets the length in bytes of the authenticated decrypted plaintext.</summary>
    public int Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _length;
        }
    }

    /// <summary>Gets a read-only view of the authenticated decrypted plaintext bytes.</summary>
    public ReadOnlyMemory<byte> Plaintext
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _length == 0 ? ReadOnlyMemory<byte>.Empty : _buffer.AsMemory(0, _length);
        }
    }

    /// <summary>Copies the authenticated decrypted plaintext into a new byte array.</summary>
    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _length == 0 ? [] : _buffer.AsSpan(0, _length).ToArray();
    }

    /// <summary>Zeroes the plaintext buffer and returns it to <see cref="ArrayPool{T}"/>.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        byte[]? buf = _buffer;
        _buffer = null;
        if (buf is not null)
        {
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_length, buf.Length)));
            if (_returnToPool)
                ArrayPool<byte>.Shared.Return(buf);
        }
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

    internal DetachedEncryptedDataDescriptor(
        string cipherReferenceUri,
        string? typeUri,
        XmlContentEncryptionAlgorithm contentEncryptionAlgorithm,
        string? keyName,
        byte[] certificateDer,
        byte[] wrappedKey,
        int startOffset,
        int endOffset)
    {
        CipherReferenceUri = cipherReferenceUri;
        TypeUri = typeUri;
        ContentEncryptionAlgorithm = contentEncryptionAlgorithm;
        KeyName = keyName;
        _certificateDer = certificateDer;
        _wrappedKey = wrappedKey;
        StartOffset = startOffset;
        EndOffset = endOffset;
    }

    /// <summary>Gets the raw <c>URI</c> attribute from <c>&lt;xenc:CipherReference&gt;</c>.</summary>
    public string CipherReferenceUri { get; }

    /// <summary>Gets the optional <c>Type</c> attribute from <c>&lt;xenc:EncryptedData&gt;</c>.</summary>
    public string? TypeUri { get; }

    /// <summary>Gets the validated authenticated content encryption algorithm.</summary>
    public XmlContentEncryptionAlgorithm ContentEncryptionAlgorithm { get; }

    /// <summary>Gets the optional <c>&lt;ds:KeyName&gt;</c> hint inside <c>&lt;xenc:EncryptedKey&gt;</c>.</summary>
    public string? KeyName { get; }

    /// <summary>Gets the optional embedded <c>&lt;ds:X509Certificate&gt;</c> DER bytes inside <c>&lt;xenc:EncryptedKey&gt;</c>.</summary>
    public ReadOnlyMemory<byte> CertificateDer => _certificateDer;

    /// <summary>Gets the RSA-OAEP-SHA256 wrapped content encryption key bytes.</summary>
    public ReadOnlyMemory<byte> WrappedKey => _wrappedKey;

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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CIPHER_REFERENCE_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        string contentAlgUri = XmlSecurityAlgorithmUris.GetUri(effective.ContentEncryptionAlgorithm);
        if (!profile.IsContentEncryptionAlgorithmAllowed(contentAlgUri, out XmlContentEncryptionAlgorithm contentAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENCRYPTION_ALG");
        string keyMgmtAlgUri = XmlSecurityAlgorithmUris.GetUri(effective.KeyManagementAlgorithm);
        if (!profile.IsKeyManagementAlgorithmAllowed(keyMgmtAlgUri, XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Mgf1Sha256, out XmlKeyManagementAlgorithm keyMgmtAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_KEY_MGMT_ALG");

        XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
        XmlCryptoProviderCapabilities.EnsureSupported(keyMgmtAlg);

        int keyBytes = contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
        if (plaintext.Length > effective.Limits.MaxInputBytes ||
            plaintext.Length > int.MaxValue - GcmNonceBytes - GcmTagBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        if (!string.IsNullOrWhiteSpace(recipient.KeyName))
        {
            try { XmlConvert.VerifyXmlChars(recipient.KeyName!); }
            catch (XmlException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_KEY_NAME", ex);
            }
        }

        int cipherTotalLen = checked(GcmNonceBytes + plaintext.Length + GcmTagBytes);
        byte[]? cek = null;
        byte[]? cipherPayload = null;
        byte[]? wrappedCek = null;
        bool transferredCipher = false;

        try
        {
            cek = ArrayPool<byte>.Shared.Rent(keyBytes);
            cipherPayload = ArrayPool<byte>.Shared.Rent(cipherTotalLen);
            RandomNumberGenerator.Fill(cek.AsSpan(0, keyBytes));
            RandomNumberGenerator.Fill(cipherPayload.AsSpan(0, GcmNonceBytes));

            using (var gcm = new AesGcm(cek.AsSpan(0, keyBytes), GcmTagBytes))
            {
                gcm.Encrypt(
                    cipherPayload.AsSpan(0, GcmNonceBytes),
                    plaintext,
                    cipherPayload.AsSpan(GcmNonceBytes, plaintext.Length),
                    cipherPayload.AsSpan(GcmNonceBytes + plaintext.Length, GcmTagBytes));
            }

            RSA recipientRsa = recipient.AcquirePublicRsaHandle(out bool shouldDisposeKey);
            try
            {
                if (recipientRsa.KeySize < profile.MinimumRsaKeySizeBits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");
                wrappedCek = recipientRsa.Encrypt(cek.AsSpan(0, keyBytes), RSAEncryptionPadding.OaepSHA256);
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_KEY_WRAP_FAILED", ex);
            }
            finally
            {
                if (shouldDisposeKey)
                    recipientRsa.Dispose();
            }

            // Clear CEK immediately after wrapping.
            CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));

            byte[] encryptedDataXml = BuildDetachedEncryptedDataXmlUtf8(
                typeUri,
                contentAlgUri,
                cipherReferenceUri,
                recipient,
                effective.IncludeRecipientCertificate,
                wrappedCek);

            transferredCipher = true;
            return new DetachedEncryptedBinaryResult(encryptedDataXml, cipherPayload, cipherTotalLen, returnCipherToPool: true);
        }
        finally
        {
            if (cek is not null)
            {
                CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));
                ArrayPool<byte>.Shared.Return(cek);
            }
            if (wrappedCek is not null)
                CryptographicOperations.ZeroMemory(wrappedCek);
            if (!transferredCipher && cipherPayload is not null)
            {
                CryptographicOperations.ZeroMemory(cipherPayload.AsSpan(0, cipherTotalLen));
                ArrayPool<byte>.Shared.Return(cipherPayload);
            }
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
        if (!profile.AllowDetachedCipherReference)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CIPHER_REFERENCE_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        string contentAlgUri = XmlSecurityAlgorithmUris.GetUri(descriptor.ContentEncryptionAlgorithm);
        if (!profile.IsContentEncryptionAlgorithmAllowed(contentAlgUri, out XmlContentEncryptionAlgorithm contentAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENCRYPTION_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);

        if (cipherPayload.Length > effective.Limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");
        if (cipherPayload.Length < GcmNonceBytes + GcmTagBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

        var hint = new XmlEncryptedKeyHint(descriptor.KeyName, descriptor.CertificateDer);
        bool keyResolved = keyResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey resolved);
        if (!keyResolved || resolved.PrivateKey is null)
        {
            if (resolved.OwnsKey)
                resolved.PrivateKey?.Dispose();
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
        }

        int expectedKeyBytes = contentAlg == XmlContentEncryptionAlgorithm.Aes128Gcm ? 16 : 32;
        int plaintextLen = cipherPayload.Length - GcmNonceBytes - GcmTagBytes;
        byte[]? cek = null;
        byte[]? plaintextBuf = null;
        bool transferredPlaintext = false;

        try
        {
            cek = ArrayPool<byte>.Shared.Rent(expectedKeyBytes);
            plaintextBuf = plaintextLen == 0 ? [] : ArrayPool<byte>.Shared.Rent(plaintextLen);

            try
            {
                if (resolved.PrivateKey.KeySize < profile.MinimumRsaKeySizeBits ||
                    !resolved.PrivateKey.TryDecrypt(descriptor.WrappedKey.Span, cek.AsSpan(0, expectedKeyBytes), RSAEncryptionPadding.OaepSHA256, out int cekLen) ||
                    cekLen != expectedKeyBytes)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                }
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex);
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
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex);
            }

            transferredPlaintext = true;
            return new DetachedDecryptedBinaryResult(plaintextBuf, plaintextLen, returnToPool: plaintextLen > 0);
        }
        finally
        {
            if (resolved.OwnsKey)
                resolved.PrivateKey.Dispose();
            if (cek is not null)
            {
                CryptographicOperations.ZeroMemory(cek.AsSpan(0, expectedKeyBytes));
                ArrayPool<byte>.Shared.Return(cek);
            }
            if (!transferredPlaintext && plaintextLen > 0 && plaintextBuf is not null)
            {
                CryptographicOperations.ZeroMemory(plaintextBuf.AsSpan(0, plaintextLen));
                ArrayPool<byte>.Shared.Return(plaintextBuf);
            }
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_CIPHER_REFERENCE_DISALLOWED");

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();

        XmlSecurityLimits limits = effective.Limits;
        if (xmlUtf8.Length == 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlUtf8.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        int targetDepth = (parentElementPath?.Count ?? 0) + 1;
        var reader = new Utf8XmlReader(xmlUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var descriptors = new List<DetachedEncryptedDataDescriptor>(4);

        bool inEncData = false;
        int encDepth = -1;
        int encStart = -1;
        string? curType = null;
        string? curContentAlg = null;
        string? curKeyMgmtAlg = null;
        string? curDigestAlg = null;
        string? curMgfAlg = null;
        string? curKeyName = null;
        string? curCertB64 = null;
        string? curCipherRefUri = null;
        string? curWrappedCekB64 = null;
        int contentAlgCount = 0, outerKeyInfoCount = 0, encKeyCount = 0, keyMgmtCount = 0, digestCount = 0, mgfCount = 0;
        int innerKeyInfoCount = 0, keyNameCount = 0, x509DataCount = 0, x509CertCount = 0;
        int keyCipherDataCount = 0, keyCipherValCount = 0, outerCipherDataCount = 0, cipherRefCount = 0;
        int textRole = 0; // 1 = KeyName, 2 = CipherValue, 3 = X509Certificate
        int textDepth = -1;
        var leafSb = new StringBuilder(512);
        long workUnits = 0;
        long decodedChars = 0;
        long decodedBase64Bytes = 0;
        int maxLeafChars = (int)Math.Min((long)limits.MaxDecodedBase64Bytes * 2L, 64 * 1024);

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    if (inEncData && textRole != 0)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    int startOff = checked((int)reader.TokenStartIndex);
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        decodedChars += av.Length;
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                            DeclareUtf8(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                            DeclareUtf8(nsResolver, al, av, limits.MaxNamespaceBindings);
                        else
                            rawAttrs.Add((al, ap, av));
                    }

                    string ns = ResolveUtf8(nsResolver, prefix);

                    if (!inEncData && depth == targetDepth &&
                        string.Equals(local, "EncryptedData", StringComparison.Ordinal) &&
                        string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                        MatchesParentPath(stack, parentElementPath))
                    {
                        if (descriptors.Count >= limits.MaxEncryptedNodes)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ENCRYPTED_NODES");

                        inEncData = true;
                        encDepth = depth;
                        encStart = startOff;
                        curType = GetUnqualifiedAttr(rawAttrs, "Type");
                        curContentAlg = null;
                        curKeyMgmtAlg = null;
                        curDigestAlg = null;
                        curMgfAlg = null;
                        curKeyName = null;
                        curCertB64 = null;
                        curCipherRefUri = null;
                        curWrappedCekB64 = null;
                        contentAlgCount = outerKeyInfoCount = encKeyCount = keyMgmtCount = digestCount = mgfCount = 0;
                        innerKeyInfoCount = keyNameCount = x509DataCount = x509CertCount = 0;
                        keyCipherDataCount = keyCipherValCount = outerCipherDataCount = cipherRefCount = 0;
                    }
                    else if (inEncData)
                    {
                        string parentLocal = stack[^1].Local;
                        string parentNs = stack[^1].Ns;
                        int relDepth = depth - encDepth;

                        // Strict XML Encryption 1.1 child allowlisting (rejects OAEPparams, RetrievalMethod, nested EncryptedKey, duplicates).
                        if (relDepth == 1 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptedData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                if (++contentAlgCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curContentAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                            {
                                if (++outerKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                if (++outerCipherDataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "CipherData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherReference", StringComparison.Ordinal))
                            {
                                if (++cipherRefCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curCipherRefUri = GetUnqualifiedAttr(rawAttrs, "URI");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "KeyInfo", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptedKey", StringComparison.Ordinal))
                            {
                                if (++encKeyCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 3 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptedKey", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                if (++keyMgmtCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curKeyMgmtAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                            {
                                if (++innerKeyInfoCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                if (++keyCipherDataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptionMethod", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                            {
                                if (++digestCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curDigestAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEnc11Namespace, StringComparison.Ordinal) && string.Equals(local, "MGF", StringComparison.Ordinal))
                            {
                                if (++mgfCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curMgfAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "KeyInfo", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyName", StringComparison.Ordinal))
                            {
                                if (++keyNameCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 1;
                                textDepth = depth;
                                leafSb.Clear();
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "X509Data", StringComparison.Ordinal))
                            {
                                if (++x509DataCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 5 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "X509Data", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "X509Certificate", StringComparison.Ordinal))
                            {
                                if (++x509CertCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 3;
                                textDepth = depth;
                                leafSb.Clear();
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "CipherData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherValue", StringComparison.Ordinal))
                            {
                                if (++keyCipherValCount > 1) throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 2;
                                textDepth = depth;
                                leafSb.Clear();
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                    }

                    stack.Add((local, ns));
                    continue;
                }

                if (inEncData && textRole != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    string chunk = reader.GetString();
                    decodedChars += chunk.Length;
                    if (decodedChars > limits.MaxDecodedCharacters)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
                    if (leafSb.Length + chunk.Length > maxLeafChars)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");
                    leafSb.Append(chunk);
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (inEncData && textRole != 0 && depth == textDepth)
                    {
                        if (textRole == 1) curKeyName = leafSb.ToString().Trim();
                        else if (textRole == 2) curWrappedCekB64 = leafSb.ToString().Trim();
                        else if (textRole == 3) curCertB64 = leafSb.ToString().Trim();
                        textRole = 0;
                        textDepth = -1;
                    }

                    if (inEncData && depth == encDepth)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        if (cipherRefCount != 1 || string.IsNullOrWhiteSpace(curCipherRefUri))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");

                        if (contentAlgCount != 1 || outerKeyInfoCount != 1 || encKeyCount != 1 || keyMgmtCount != 1 ||
                            digestCount != 1 || mgfCount != 1 || keyCipherDataCount != 1 || keyCipherValCount != 1 ||
                            outerCipherDataCount != 1)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }

                        if (!profile.IsContentEncryptionAlgorithmAllowed(curContentAlg, out XmlContentEncryptionAlgorithm parsedContentAlg) ||
                            !profile.IsKeyManagementAlgorithmAllowed(curKeyMgmtAlg, curDigestAlg, curMgfAlg, out _))
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENCRYPTION_ALG");
                        }

                        if (string.IsNullOrWhiteSpace(curWrappedCekB64))
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                        byte[] wrapped;
                        try { wrapped = Convert.FromBase64String(curWrappedCekB64); }
                        catch (FormatException ex) { throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex); }
                        decodedBase64Bytes += wrapped.Length;
                        if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");

                        byte[] certDer = [];
                        if (!string.IsNullOrWhiteSpace(curCertB64))
                        {
                            try { certDer = Convert.FromBase64String(curCertB64); }
                            catch (FormatException ex) { throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64", ex); }
                            decodedBase64Bytes += certDer.Length;
                            if (decodedBase64Bytes > limits.MaxDecodedBase64Bytes)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");
                        }

                        descriptors.Add(new DetachedEncryptedDataDescriptor(
                            curCipherRefUri,
                            curType,
                            parsedContentAlg,
                            curKeyName,
                            certDer,
                            wrapped,
                            encStart,
                            endOff));

                        inEncData = false;
                        encDepth = -1;
                    }

                    if (depth > 0)
                    {
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        catch (XmlProcessingException ex)
        {
            throw ex.FailureKind switch
            {
                XmlProcessingFailureKind.MaxDepthExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DEPTH", ex),
                XmlProcessingFailureKind.MaxAttributesExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_ATTRIBUTES", ex),
                XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACES", ex),
                XmlProcessingFailureKind.MaxNameLengthExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAME_LENGTH", ex),
                XmlProcessingFailureKind.MaxSizeExceeded => XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACE_BINDINGS", ex),
                XmlProcessingFailureKind.DtdProhibited => XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex),
                _ => XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex),
            };
        }
        catch (FormatException ex)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        return descriptors;
    }

    private static byte[] BuildDetachedEncryptedDataXmlUtf8(
        string typeUri,
        string contentAlgUri,
        string cipherReferenceUri,
        XmlEncryptionRecipient recipient,
        bool includeRecipientCertificate,
        ReadOnlySpan<byte> wrappedCek)
    {
        bool emitCert = includeRecipientCertificate && recipient.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(recipient.KeyName);

        using var sink = new PooledZeroBufferWriter(1024);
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
            writer.StartElement("xenc:EncryptedKey");

            writer.StartElement("xenc:EncryptionMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.RsaOaep11);
            writer.StartElement("ds:DigestMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.Sha256);
            writer.EndElement();
            writer.StartElement("xenc11:MGF");
            writer.Attribute("xmlns:xenc11", XmlSecurityAlgorithmUris.XmlEnc11Namespace);
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.Mgf1Sha256);
            writer.EndElement();
            writer.EndElement();

            if (emitCert || emitKeyName)
            {
                writer.StartElement("ds:KeyInfo");
                if (emitKeyName)
                {
                    writer.StartElement("ds:KeyName");
                    writer.Text(recipient.KeyName!);
                    writer.EndElement();
                }
                if (emitCert)
                {
                    writer.StartElement("ds:X509Data");
                    writer.StartElement("ds:X509Certificate");
                    writer.Base64Value(recipient.Certificate!.RawDataMemory.Span);
                    writer.EndElement();
                    writer.EndElement();
                }
                writer.EndElement();
            }

            writer.StartElement("xenc:CipherData");
            writer.StartElement("xenc:CipherValue");
            writer.Base64Value(wrappedCek);
            writer.EndElement();
            writer.EndElement();

            writer.EndElement(); // xenc:EncryptedKey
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

    private static bool MatchesParentPath(List<(string Local, string Ns)> stack, IReadOnlyList<XmlExpandedName>? parentPath)
    {
        if (parentPath is null || parentPath.Count == 0)
            return stack.Count == 0;

        if (stack.Count != parentPath.Count)
            return false;

        for (int i = 0; i < parentPath.Count; i++)
        {
            if (!string.Equals(stack[i].Local, parentPath[i].Name, StringComparison.Ordinal) ||
                !string.Equals(stack[i].Ns, parentPath[i].Namespace, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static void DeclareUtf8(Utf8XmlNamespaceResolver resolver, string prefix, string uri, int maxBindings)
    {
        if (resolver.BindingCount >= maxBindings)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_NAMESPACE_BINDINGS");
        resolver.Declare(prefix.AsSpan(), uri.AsSpan());
    }

    private static string ResolveUtf8(Utf8XmlNamespaceResolver resolver, string prefix)
    {
        if (!resolver.TryLookupNamespace(prefix.AsSpan(), isAttribute: false, out string? uri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNDECLARED_NAMESPACE");
        return uri;
    }

    private static string? GetUnqualifiedAttr(List<(string Local, string Prefix, string Value)> attrs, string name)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (attrs[i].Prefix.Length == 0 && string.Equals(attrs[i].Local, name, StringComparison.Ordinal))
                return attrs[i].Value;
        }
        return null;
    }
}
