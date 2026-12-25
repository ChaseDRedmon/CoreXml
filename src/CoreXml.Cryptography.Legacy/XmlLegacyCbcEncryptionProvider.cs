using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace CoreXml.Cryptography.Legacy;

/// <summary>
/// Legacy XML Encryption 1.0 §5.2 <c>AES-256-CBC</c> / <c>AES-128-CBC</c> content encryption provider with
/// <b>ISO 10126 padding</b> backed exclusively by BCL <see cref="Aes"/> and <see cref="RandomNumberGenerator"/>.
/// <b>Unauthenticated encryption (no MAC):</b> use constant-time padding validation, uniform error responses,
/// and outer XMLDSig / WS-Security signing whenever peers support it.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Evicted unauthenticated legacy AES-CBC provider quarantined for explicit partner interoperability.")]
public sealed class XmlLegacyCbcEncryptionProvider : IXmlContentEncryptionProvider
{
    private const int BlockSizeBytes = 16;

    private readonly ImmutableArray<XmlAlgorithmUri> _supported;
    private readonly ImmutableHashSet<string> _supportedUris;

    /// <summary>Gets a provider supporting both <c>AES-256-CBC</c> and <c>AES-128-CBC</c>.</summary>
    public static XmlLegacyCbcEncryptionProvider Default { get; } = new(
    [
        XmlLegacyAlgorithmUris.Aes256Cbc,
        XmlLegacyAlgorithmUris.Aes128Cbc,
    ]);

    /// <summary>Gets a provider supporting <c>AES-256-CBC</c> exclusively.</summary>
    public static XmlLegacyCbcEncryptionProvider Aes256Only { get; } = new([XmlLegacyAlgorithmUris.Aes256Cbc]);

    /// <summary>Initializes a new <see cref="XmlLegacyCbcEncryptionProvider"/> restricted to the specified CBC URIs.</summary>
    public XmlLegacyCbcEncryptionProvider(IEnumerable<string> allowedAlgorithmUris)
    {
        ArgumentNullException.ThrowIfNull(allowedAlgorithmUris);
        var list = ImmutableArray.CreateBuilder<XmlAlgorithmUri>();
        var set = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string uri in allowedAlgorithmUris)
        {
            if (GetKeyLengthOrZero(uri) == 0)
                throw new ArgumentException($"Unsupported legacy CBC algorithm URI '{uri}'.", nameof(allowedAlgorithmUris));
            if (set.Add(uri))
                list.Add(new XmlAlgorithmUri(uri, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Evicted));
        }
        if (list.Count == 0)
            throw new ArgumentException("At least one legacy CBC algorithm URI must be allowed.", nameof(allowedAlgorithmUris));
        _supported = list.ToImmutable();
        _supportedUris = set.ToImmutable();
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        !string.IsNullOrEmpty(algorithmUri) && _supportedUris.Contains(algorithmUri);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri);

    /// <inheritdoc/>
    public bool IsAuthenticatedEncryption(string algorithmUri) => false;

    /// <inheritdoc/>
    public int GetKeyByteLength(string algorithmUri)
    {
        int len = GetKeyLengthOrZero(algorithmUri);
        return Supports(algorithmUri) && len > 0
            ? len
            : throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG", "Unsupported legacy CBC encryption algorithm URI.");
    }

    /// <inheritdoc/>
    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri)
    {
        int expectedKeyLen = GetKeyByteLength(algorithmUri);
        if (key.Length != expectedKeyLen)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY", "Invalid CBC content encryption key length.");

        // XML Encryption 1.0 §5.2 ISO 10126 padding: random padding bytes followed by length byte in [1..16].
        int padLen = BlockSizeBytes - (plaintext.Length & (BlockSizeBytes - 1));
        int paddedLen = checked(plaintext.Length + padLen);
        int outputLen = checked(BlockSizeBytes + paddedLen);
        byte[] output = new byte[outputLen];
        byte[]? padded = null;
        byte[]? keyCopy = null;
        try
        {
            padded = ArrayPool<byte>.Shared.Rent(paddedLen);
            keyCopy = key.ToArray();

            plaintext.CopyTo(padded);
            if (padLen > 1)
                RandomNumberGenerator.Fill(padded.AsSpan(plaintext.Length, padLen - 1));
            padded[paddedLen - 1] = (byte)padLen;

            Span<byte> iv = output.AsSpan(0, BlockSizeBytes);
            RandomNumberGenerator.Fill(iv);

            using var aes = Aes.Create();
            aes.Key = keyCopy;
            int written = aes.EncryptCbc(padded.AsSpan(0, paddedLen), iv, output.AsSpan(BlockSizeBytes), PaddingMode.None);
            if (written != paddedLen)
                throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_ENCRYPTION_FAILED", "Legacy CBC encryption failed.");
            return output;
        }
        finally
        {
            if (keyCopy is not null)
                CryptographicOperations.ZeroMemory(keyCopy);
            if (padded is not null)
            {
                CryptographicOperations.ZeroMemory(padded.AsSpan(0, paddedLen));
                ArrayPool<byte>.Shared.Return(padded, clearArray: true);
            }
        }
    }

    /// <inheritdoc/>
    public int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination)
    {
        int expectedKeyLen = GetKeyByteLength(algorithmUri);
        if (key.Length != expectedKeyLen)
            throw CreateUniformFailure();

        // Minimum wire size: 16-byte IV + at least one 16-byte padded block.
        if (ciphertext.Length < BlockSizeBytes * 2 || (ciphertext.Length & (BlockSizeBytes - 1)) != 0)
            throw CreateUniformFailure();

        int bodyLen = ciphertext.Length - BlockSizeBytes;
        byte[]? keyCopy = null;
        byte[]? decrypted = null;
        try
        {
            keyCopy = key.ToArray();
            decrypted = ArrayPool<byte>.Shared.Rent(bodyLen);

            using var aes = Aes.Create();
            aes.Key = keyCopy;
            int written = aes.DecryptCbc(ciphertext[BlockSizeBytes..], ciphertext[..BlockSizeBytes], decrypted.AsSpan(0, bodyLen), PaddingMode.None);

            // Constant-time ISO 10126 pad-length validation without branching on invalid byte values.
            int lenMatch = ((written ^ bodyLen) - 1) >> 31; // -1 when written == bodyLen, else 0
            int lastByte = decrypted[bodyLen - 1];
            int geOne = (0 - lastByte) >> 31;              // -1 when lastByte >= 1
            int leBlock = (lastByte - (BlockSizeBytes + 1)) >> 31; // -1 when lastByte <= 16
            int validMask = lenMatch & geOne & leBlock;    // -1 when valid, else 0

            // Clamp padLen to [1..16] branchlessly before computing plaintext length.
            int safePadLen = (lastByte & validMask) | (1 & ~validMask);
            int plainLen = bodyLen - safePadLen;
            int fitsDest = ((plainLen - plaintextDestination.Length - 1) >> 31) & ((~plainLen) >> 31); // -1 when 0 <= plainLen <= dest.Length
            int ok = validMask & fitsDest;

            if (ok == 0)
                throw CreateUniformFailure();

            decrypted.AsSpan(0, plainLen).CopyTo(plaintextDestination);
            return plainLen;
        }
        catch (CryptographicException)
        {
            throw CreateUniformFailure();
        }
        finally
        {
            if (keyCopy is not null)
                CryptographicOperations.ZeroMemory(keyCopy);
            if (decrypted is not null)
            {
                CryptographicOperations.ZeroMemory(decrypted.AsSpan(0, bodyLen));
                ArrayPool<byte>.Shared.Return(decrypted, clearArray: true);
            }
        }
    }

    private static XmlSecurityException CreateUniformFailure() =>
        new(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "XML cryptographic authentication failed.");

    private static int GetKeyLengthOrZero(string? uri)
    {
        if (string.Equals(uri, XmlLegacyAlgorithmUris.Aes256Cbc, StringComparison.Ordinal))
            return 32;
        if (string.Equals(uri, XmlLegacyAlgorithmUris.Aes128Cbc, StringComparison.Ordinal))
            return 16;
        return 0;
    }
}

/// <summary>
/// Policy helper encouraging outer XMLDSig / WS-Security signature verification whenever unauthenticated CBC ciphertexts are consumed.
/// </summary>
public static class XmlLegacyEncryptionPolicy
{
    /// <summary>
    /// Ensures an unauthenticated legacy CBC decryption is protected by a verified outer signature when
    /// <paramref name="requireOuterSignature"/> is <see langword="true"/>.
    /// </summary>
    public static void EnsureOuterSignatureIfUnauthenticated(
        string contentEncryptionAlgorithmUri,
        bool hasVerifiedOuterSignature,
        bool requireOuterSignature = true)
    {
        bool isCbc = string.Equals(contentEncryptionAlgorithmUri, XmlLegacyAlgorithmUris.Aes256Cbc, StringComparison.Ordinal) ||
                     string.Equals(contentEncryptionAlgorithmUri, XmlLegacyAlgorithmUris.Aes128Cbc, StringComparison.Ordinal);
        if (isCbc && requireOuterSignature && !hasVerifiedOuterSignature)
            throw new XmlSecurityException(XmlSecurityFailureKind.ProfileMismatch, "CXML_LEGACY_CBC_REQUIRES_OUTER_SIGNATURE", "Unauthenticated legacy CBC ciphertext requires a verified outer signature.");
    }
}

/// <summary>
/// Pre-mirrored Stage-2 classical <c>AES-128-GCM</c> content encryption provider backed by BCL <see cref="AesGcm"/>.
/// Tagged <see cref="XmlAlgorithmSecurityTier.LegacyCompat"/> and <see cref="XmlCryptoLifecycleStage.Deprecated"/>.
/// </summary>
[XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Active LegacyCompat mirror provider for Stage-2 AES-128-GCM encryption.")]
public sealed class XmlStage2Aes128GcmEncryptionProvider : IXmlContentEncryptionProvider
{
    private const int KeyBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly ImmutableArray<XmlAlgorithmUri> _supported =
        [new XmlAlgorithmUri(XmlLegacyAlgorithmUris.Stage2Aes128Gcm, XmlAlgorithmSecurityTier.LegacyCompat, XmlCryptoLifecycleStage.Deprecated)];

    /// <summary>Gets the singleton Stage-2 <c>AES-128-GCM</c> mirror provider.</summary>
    public static XmlStage2Aes128GcmEncryptionProvider Instance { get; } = new();

    private XmlStage2Aes128GcmEncryptionProvider()
    {
    }

    /// <inheritdoc/>
    public IReadOnlyList<XmlAlgorithmUri> SupportedAlgorithms => _supported;

    /// <inheritdoc/>
    public bool Supports(string algorithmUri) =>
        string.Equals(algorithmUri, XmlLegacyAlgorithmUris.Stage2Aes128Gcm, StringComparison.Ordinal);

    /// <inheritdoc/>
    public bool IsSupportedOnCurrentPlatform(string algorithmUri) => Supports(algorithmUri) && AesGcm.IsSupported;

    /// <inheritdoc/>
    public bool IsAuthenticatedEncryption(string algorithmUri) => true;

    /// <inheritdoc/>
    public int GetKeyByteLength(string algorithmUri) =>
        Supports(algorithmUri)
            ? KeyBytes
            : throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG", "Unsupported encryption algorithm URI.");

    /// <inheritdoc/>
    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string algorithmUri)
    {
        if (!Supports(algorithmUri))
            throw new XmlSecurityException(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG", "Unsupported encryption algorithm URI.");
        if (key.Length != KeyBytes)
            throw new XmlSecurityException(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY", "Invalid AES-128-GCM key length.");

        byte[] output = new byte[checked(NonceBytes + plaintext.Length + TagBytes)];
        Span<byte> nonce = output.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, TagBytes);
        gcm.Encrypt(nonce, plaintext, output.AsSpan(NonceBytes, plaintext.Length), output.AsSpan(NonceBytes + plaintext.Length, TagBytes));
        return output;
    }

    /// <inheritdoc/>
    public int Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key, string algorithmUri, Span<byte> plaintextDestination)
    {
        if (!Supports(algorithmUri) || key.Length != KeyBytes || ciphertext.Length < NonceBytes + TagBytes)
            throw CreateUniformFailure();

        int plainLen = ciphertext.Length - NonceBytes - TagBytes;
        if (plaintextDestination.Length < plainLen)
            throw CreateUniformFailure();

        try
        {
            using var gcm = new AesGcm(key, TagBytes);
            gcm.Decrypt(
                ciphertext[..NonceBytes],
                ciphertext.Slice(NonceBytes, plainLen),
                ciphertext.Slice(NonceBytes + plainLen, TagBytes),
                plaintextDestination[..plainLen]);
            return plainLen;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(plaintextDestination[..plainLen]);
            throw CreateUniformFailure();
        }
    }

    private static XmlSecurityException CreateUniformFailure() =>
        new(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED", "XML cryptographic authentication failed.");
}
