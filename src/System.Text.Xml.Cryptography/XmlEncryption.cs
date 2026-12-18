using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Serialization;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Bounded, NativeAOT-compatible XML Encryption 1.1 authenticated encryption and decryption engine.
/// Supports AES-256-GCM (and profile-allowed AES-128-GCM) with RSA-OAEP (SHA-256 digest and MGF1-SHA256)
/// for element replacement (<c>#Element</c>), element content replacement (<c>#Content</c>), and root elements.
/// Zero dependency on <c>System.Security.Cryptography.Xml</c>.
/// </summary>
public static partial class XmlEncryption
{
    private const string XmlEncElementType = "http://www.w3.org/2001/04/xmlenc#Element";
    private const string XmlEncContentType = "http://www.w3.org/2001/04/xmlenc#Content";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const int GcmNonceBytes = 12;
    private const int GcmTagBytes = 16;
    private const int WriteChunkBytes = 16 * 1024;

    /// <summary>
    /// Encrypts the selected XML element or its inner content using XML Encryption 1.1 AES-GCM and RSA-OAEP-SHA256.
    /// Generates a fresh content encryption key and fresh 96-bit IV per invocation and zeros all temporary key/plaintext buffers.
    /// </summary>
    public static byte[] Encrypt(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector targetSelector,
        XmlEncryptionMode mode,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null,
        string? encryptedDataId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(recipient);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (encryptedDataId is not null)
            XmlExpectedReference.ValidateNcNameId(encryptedDataId, nameof(encryptedDataId));

        XmlEncryptionOptions effective = options ?? XmlEncryptionOptions.Default;
        XmlEncryptionProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;

        ValidateEncryptionConfiguration(mode, effective);

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
            ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
            : null;
        ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

        {
            // Stage 1: Single-pass bounded preflight + target byte range + missing ancestor namespace capture.
            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EncryptionEncrypt,
                CaptureMissingNamespaces = mode == XmlEncryptionMode.Element,
            };
            _ = XmlSecurityPreflight.AnalyzeCore(
                utf8,
                targetSelector,
                signatureProfile: null,
                encryptionProfile: null,
                limits,
                requireTargetReferenceMatch: false,
                ref extraction,
                cancellationToken);

            // Stage 2: Prepare UTF-8 plaintext (for #Element mode, inject missing in-scope ancestor namespace declarations).
            byte[]? augmentedPlaintext = null;
            byte[]? missingNsDecl = extraction.MissingAncestorDeclUtf8;
            byte[]? targetQName = extraction.TargetQNameUtf8;
            int elemStart = extraction.ElementStart;
            int elemEnd = extraction.ElementEnd;
            ReadOnlySpan<byte> plaintext;
            int spliceStart;
            int spliceEnd;
            bool isSelfClosingContent = false;

            if (mode == XmlEncryptionMode.Element)
            {
                spliceStart = elemStart;
                spliceEnd = elemEnd;
                ReadOnlySpan<byte> rawElem = utf8.Slice(elemStart, elemEnd - elemStart);
                augmentedPlaintext = InjectMissingAncestorNamespaces(rawElem, missingNsDecl);
                plaintext = augmentedPlaintext is not null ? augmentedPlaintext.AsSpan() : rawElem;
            }
            else
            {
                int gtIndex = FindStartTagCloseBracket(utf8, elemStart, elemEnd);
                bool isSelfClosing = gtIndex > elemStart && utf8[gtIndex - 1] == (byte)'/';
                if (isSelfClosing)
                {
                    spliceStart = gtIndex - 1;
                    spliceEnd = elemEnd;
                    isSelfClosingContent = true;
                    plaintext = [];
                }
                else
                {
                    int contentStart = gtIndex + 1;
                    int contentEnd = FindCloseTagStartBracket(utf8, contentStart, elemEnd);
                    spliceStart = contentStart;
                    spliceEnd = contentEnd;
                    plaintext = utf8.Slice(contentStart, contentEnd - contentStart);
                }
            }

            try
            {
                // Stage 3: Encrypt plaintext with fresh CEK & fresh 96-bit IV, wrap CEK with recipient RSA-OAEP-SHA256.
                byte[] encryptedDataUtf8 = EncryptPlaintextToXmlEnc11(
                    plaintext,
                    mode,
                    recipient,
                    effective,
                    encryptedDataId);

                try
                {
                    // Stage 4: Splice <xenc:EncryptedData> into fresh output buffer (preserving prolog and outer siblings).
                    return SpliceEncryptedData(
                        utf8,
                        spliceStart,
                        spliceEnd,
                        isSelfClosingContent,
                        isSelfClosingContent ? targetQName : default,
                        encryptedDataUtf8);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(encryptedDataUtf8);
                }
            }
            finally
            {
                if (augmentedPlaintext is not null)
                    CryptographicOperations.ZeroMemory(augmentedPlaintext);
                if (missingNsDecl is not null)
                    CryptographicOperations.ZeroMemory(missingNsDecl);
            }
        }
    }

    /// <summary>Serializes <paramref name="value"/> once using a source-generated <see cref="XmlSerializerContext"/> and encrypts the root element.</summary>
    public static byte[] SerializeAndEncrypt<T>(
        T value,
        XmlEncryptionRecipient recipient,
        XmlSerializerContext context,
        XmlEncryptionOptions? options = null,
        string? encryptedDataId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(recipient);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, context);
        try
        {
            return Encrypt(serialized, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient, options, encryptedDataId, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>Serializes <paramref name="value"/> once using reflection and encrypts the root element.</summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may require types and members removed by trimming. Use the XmlSerializerContext overload for AOT.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation. Use the XmlSerializerContext overload for AOT.")]
    public static byte[] SerializeAndEncrypt<T>(
        T value,
        XmlEncryptionRecipient recipient,
        XmlSerializerOptions? serializerOptions = null,
        XmlEncryptionOptions? options = null,
        string? encryptedDataId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serialized = XmlSerializer.SerializeToUtf8Bytes(value, serializerOptions);
        try
        {
            return Encrypt(serialized, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient, options, encryptedDataId, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serialized);
        }
    }

    /// <summary>Reads a bounded XML stream, encrypts atomically, and writes to <paramref name="destination"/> only after encryption succeeds.</summary>
    public static async ValueTask EncryptAsync(
        Stream source,
        Stream destination,
        XmlTargetSelector targetSelector,
        XmlEncryptionMode mode,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null,
        string? encryptedDataId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(recipient);
        if (!source.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(source));
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (encryptedDataId is not null)
            XmlExpectedReference.ValidateNcNameId(encryptedDataId, nameof(encryptedDataId));

        XmlEncryptionOptions effective = options ?? XmlEncryptionOptions.Default;
        ValidateEncryptionConfiguration(mode, effective);

        byte[] encrypted;
        using (XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false))
        {
            encrypted = Encrypt(staged.WrittenSpan, targetSelector, mode, recipient, effective, encryptedDataId, cancellationToken);
        }

        try
        {
            await WriteToStreamChunkedAsync(destination, encrypted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
        }
    }

    /// <summary>Reads a bounded XML <see cref="PipeReader"/>, encrypts atomically, and writes to <paramref name="destination"/> with backpressure.</summary>
    public static async ValueTask EncryptAsync(
        PipeReader source,
        PipeWriter destination,
        XmlTargetSelector targetSelector,
        XmlEncryptionMode mode,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions? options = null,
        string? encryptedDataId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(targetSelector);
        ArgumentNullException.ThrowIfNull(recipient);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (encryptedDataId is not null)
            XmlExpectedReference.ValidateNcNameId(encryptedDataId, nameof(encryptedDataId));

        XmlEncryptionOptions effective = options ?? XmlEncryptionOptions.Default;
        ValidateEncryptionConfiguration(mode, effective);

        byte[] encrypted;
        using (XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false))
        {
            encrypted = Encrypt(staged.WrittenSpan, targetSelector, mode, recipient, effective, encryptedDataId, cancellationToken);
        }

        try
        {
            await WriteToPipeChunkedAsync(destination, encrypted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
        }
    }

    /// <summary>
    /// Authenticates and decrypts a bounded XML Encryption 1.1 <c>xenc:EncryptedData</c> selection selected by <paramref name="encryptedDataSelector"/>
    /// (which may select <c>xenc:EncryptedData</c> directly or a container element holding a single <c>#Content</c> <c>xenc:EncryptedData</c> child).
    /// Authenticates AES-GCM before parsing or exposing plaintext, clears all temporary buffers on exit, and never exposes distinguishable cryptographic failure detail.
    /// </summary>
    public static DecryptedXmlResult Decrypt(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector encryptedDataSelector,
        IXmlDecryptionKeyResolver keyResolver,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedDataSelector);
        ArgumentNullException.ThrowIfNull(keyResolver);

        XmlDecryptionOptions effective = options ?? XmlDecryptionOptions.Default;
        XmlEncryptionProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

        XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
        using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
            ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
            : null;
        ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

        {
            // Stage 1: Single-pass bounded preflight with full encryption profile + target xenc:EncryptedData extraction.
            // All cryptographic failures collapse to uniform AuthenticationFailed (STX_SEC_DECRYPTION_FAILED).
            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EncryptionDecrypt,
            };
            byte[]? wrappedKeyBytes = null;
            byte[]? wireCipherBytes = null;
            byte[]? cekBuf = null;
            byte[]? plaintextPooled = null;
            int plaintextLen = 0;
            byte[]? reconstructedPooled = null;
            int reconstructedLen = 0;
            bool transferredOwnership = false;

            try
            {
                _ = XmlSecurityPreflight.AnalyzeCore(
                    utf8,
                    encryptedDataSelector,
                    signatureProfile: null,
                    encryptionProfile: profile,
                    limits,
                    requireTargetReferenceMatch: false,
                    ref extraction,
                    cancellationToken);

                wrappedKeyBytes = extraction.WrappedKeyBytes;
                wireCipherBytes = extraction.ContentCipherBytes;
                extraction.WrappedKeyBytes = null;
                extraction.ContentCipherBytes = null;

                int expectedKeyBytes = extraction.ContentAlgorithm == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
                cekBuf = ArrayPool<byte>.Shared.Rent(Math.Max(expectedKeyBytes, 64));

                if (wireCipherBytes is null || wrappedKeyBytes is null || wireCipherBytes.Length < GcmNonceBytes + GcmTagBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                var hint = new XmlEncryptedKeyHint(extraction.KeyNameHint, extraction.CertificateDerHint);
                if (!keyResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey resolvedKey) ||
                    resolvedKey.PrivateKey is null ||
                    string.IsNullOrWhiteSpace(resolvedKey.KeyId))
                {
                    if (resolvedKey.OwnsKey)
                        resolvedKey.PrivateKey?.Dispose();
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                }

                int cekWritten;
                bool unwrapped;
                try
                {
                    if (resolvedKey.PrivateKey.KeySize < profile.MinimumRsaKeySizeBits)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");

                    try
                    {
                        unwrapped = resolvedKey.PrivateKey.TryDecrypt(
                            wrappedKeyBytes,
                            cekBuf,
                            RSAEncryptionPadding.OaepSHA256,
                            out cekWritten);
                    }
                    catch (CryptographicException)
                    {
                        unwrapped = false;
                        cekWritten = 0;
                    }
                }
                finally
                {
                    if (resolvedKey.OwnsKey)
                        resolvedKey.PrivateKey.Dispose();
                }

                if (!unwrapped || cekWritten != expectedKeyBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                plaintextLen = wireCipherBytes.Length - GcmNonceBytes - GcmTagBytes;
                if (plaintextLen > limits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

                plaintextPooled = ArrayPool<byte>.Shared.Rent(Math.Max(plaintextLen, 1));
                ReadOnlySpan<byte> nonce = wireCipherBytes.AsSpan(0, GcmNonceBytes);
                ReadOnlySpan<byte> cipherText = wireCipherBytes.AsSpan(GcmNonceBytes, plaintextLen);
                ReadOnlySpan<byte> tag = wireCipherBytes.AsSpan(GcmNonceBytes + plaintextLen, GcmTagBytes);

                try
                {
                    using var gcm = new AesGcm(cekBuf.AsSpan(0, expectedKeyBytes), GcmTagBytes);
                    gcm.Decrypt(nonce, cipherText, tag, plaintextPooled.AsSpan(0, plaintextLen));
                }
                catch (CryptographicException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                }

                // Clear CEK immediately after AES-GCM authentication completes.
                CryptographicOperations.ZeroMemory(cekBuf.AsSpan(0, cekBuf.Length));

                // Stage 2: Authenticated! Now perform bounded post-decryption XML validation BEFORE releasing plaintext.
                ValidateDecryptedXmlPostAuth(
                    plaintextPooled.AsSpan(0, plaintextLen),
                    extraction.EncryptionMode,
                    extraction.ContainerNamespaces ?? [],
                    limits,
                    cancellationToken);

                // Stage 3: Reconstruct outer document into an owned pooled buffer without mutating caller input.
                int prefixLen = extraction.EncDataStart;
                int suffixStart = extraction.EncDataEnd;
                int suffixLen = utf8.Length - suffixStart;
                reconstructedLen = checked(prefixLen + plaintextLen + suffixLen);
                if (reconstructedLen > limits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

                reconstructedPooled = ArrayPool<byte>.Shared.Rent(Math.Max(reconstructedLen, 1));
                utf8[..prefixLen].CopyTo(reconstructedPooled);
                plaintextPooled.AsSpan(0, plaintextLen).CopyTo(reconstructedPooled.AsSpan(prefixLen));
                utf8[suffixStart..].CopyTo(reconstructedPooled.AsSpan(prefixLen + plaintextLen));

                var result = new DecryptedXmlResult(
                    extraction.EncryptionMode,
                    profile.Name,
                    extraction.ContentAlgorithm,
                    extraction.KeyManagementAlgorithm,
                    resolvedKey.KeyId,
                    plaintextPooled,
                    plaintextLen,
                    reconstructedPooled,
                    reconstructedLen,
                    wasWholeDocument: encryptedDataSelector.IsWholeDocument && extraction.EncryptionMode == XmlEncryptionMode.Element);

                transferredOwnership = true;
                return result;
            }
            finally
            {
                extraction.ZeroOwnedSensitiveBuffers();
                if (cekBuf is not null)
                {
                    CryptographicOperations.ZeroMemory(cekBuf);
                    ArrayPool<byte>.Shared.Return(cekBuf);
                }
                if (wrappedKeyBytes is not null)
                    CryptographicOperations.ZeroMemory(wrappedKeyBytes);
                if (wireCipherBytes is not null)
                    CryptographicOperations.ZeroMemory(wireCipherBytes);
                if (!transferredOwnership)
                {
                    if (plaintextPooled is not null)
                    {
                        CryptographicOperations.ZeroMemory(plaintextPooled.AsSpan(0, Math.Min(plaintextLen, plaintextPooled.Length)));
                        ArrayPool<byte>.Shared.Return(plaintextPooled);
                    }
                    if (reconstructedPooled is not null)
                    {
                        CryptographicOperations.ZeroMemory(reconstructedPooled.AsSpan(0, Math.Min(reconstructedLen, reconstructedPooled.Length)));
                        ArrayPool<byte>.Shared.Return(reconstructedPooled);
                    }
                }
            }
        }
    }

    /// <summary>Reads a bounded encrypted XML <see cref="Stream"/> and authenticates/decrypts it with full holdback.</summary>
    public static async ValueTask<DecryptedXmlResult> DecryptAsync(
        Stream source,
        XmlTargetSelector encryptedDataSelector,
        IXmlDecryptionKeyResolver keyResolver,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encryptedDataSelector);
        ArgumentNullException.ThrowIfNull(keyResolver);
        if (!source.CanRead)
            throw new ArgumentException("Source stream must be readable.", nameof(source));

        XmlDecryptionOptions effective = options ?? XmlDecryptionOptions.Default;
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        return Decrypt(staged.WrittenSpan, encryptedDataSelector, keyResolver, effective, cancellationToken);
    }

    /// <summary>Reads a bounded encrypted XML <see cref="PipeReader"/> and authenticates/decrypts it with full holdback.</summary>
    public static async ValueTask<DecryptedXmlResult> DecryptAsync(
        PipeReader source,
        XmlTargetSelector encryptedDataSelector,
        IXmlDecryptionKeyResolver keyResolver,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encryptedDataSelector);
        ArgumentNullException.ThrowIfNull(keyResolver);

        XmlDecryptionOptions effective = options ?? XmlDecryptionOptions.Default;
        using XmlPooledBufferWriter staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        return Decrypt(staged.WrittenSpan, encryptedDataSelector, keyResolver, effective, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // Internal Implementation
    // -------------------------------------------------------------------------

    private static void ValidateEncryptionConfiguration(XmlEncryptionMode mode, XmlEncryptionOptions options)
    {
        XmlEncryptionProfile profile = options.Profile;
        if (mode == XmlEncryptionMode.Element && !profile.AllowElementReplacement)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
        if (mode == XmlEncryptionMode.Content && !profile.AllowContentReplacement)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");

        string contentUri = XmlSecurityAlgorithmUris.GetUri(options.ContentEncryptionAlgorithm);
        if (!profile.IsContentEncryptionAlgorithmAllowed(contentUri, out XmlContentEncryptionAlgorithm contentAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENC_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);

        string kmUri = XmlSecurityAlgorithmUris.GetUri(options.KeyManagementAlgorithm);
        if (!profile.IsKeyManagementAlgorithmAllowed(kmUri, XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Mgf1Sha256, out XmlKeyManagementAlgorithm kmAlg))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_KEYMGMT_ALG");
        XmlCryptoProviderCapabilities.EnsureSupported(kmAlg);
    }

    private static byte[] EncryptPlaintextToXmlEnc11(
        ReadOnlySpan<byte> plaintext,
        XmlEncryptionMode mode,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions options,
        string? encryptedDataId)
    {
        int keyBytes = options.ContentEncryptionAlgorithm == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
        if (plaintext.Length > options.Limits.MaxDecodedBase64Bytes - (GcmNonceBytes + GcmTagBytes))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");

        int wireCipherLen = GcmNonceBytes + plaintext.Length + GcmTagBytes;
        byte[] cek = ArrayPool<byte>.Shared.Rent(keyBytes);
        byte[] wireCipher = ArrayPool<byte>.Shared.Rent(wireCipherLen);
        byte[]? wrappedKey = null;

        try
        {
            RandomNumberGenerator.Fill(cek.AsSpan(0, keyBytes));
            Span<byte> nonce = wireCipher.AsSpan(0, GcmNonceBytes);
            RandomNumberGenerator.Fill(nonce);

            using (var gcm = new AesGcm(cek.AsSpan(0, keyBytes), GcmTagBytes))
            {
                gcm.Encrypt(
                    nonce,
                    plaintext,
                    wireCipher.AsSpan(GcmNonceBytes, plaintext.Length),
                    wireCipher.AsSpan(GcmNonceBytes + plaintext.Length, GcmTagBytes));
            }

            RSA recipientRsa = recipient.AcquirePublicRsaHandle(out bool shouldDisposeKey);
            try
            {
                if (recipientRsa.KeySize < options.Profile.MinimumRsaKeySizeBits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");

                try
                {
                    wrappedKey = recipientRsa.Encrypt(cek.AsSpan(0, keyBytes), RSAEncryptionPadding.OaepSHA256);
                }
                catch (CryptographicException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_KEY_WRAP_FAILED", ex);
                }
            }
            finally
            {
                if (shouldDisposeKey)
                    recipientRsa.Dispose();
            }

            // Clear CEK immediately after wrapping.
            CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));

            string typeUri = mode == XmlEncryptionMode.Element ? XmlEncElementType : XmlEncContentType;
            string contentAlgUri = XmlSecurityAlgorithmUris.GetUri(options.ContentEncryptionAlgorithm);

            bool emitCert = options.IncludeRecipientCertificate && recipient.Certificate is not null;
            bool emitKeyName = !string.IsNullOrWhiteSpace(recipient.KeyName);
            if (emitKeyName && !XmlName.IsValidXmlChars(recipient.KeyName))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_KEY_NAME");
            }

            int cipherB64Len = System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(wireCipherLen);
            int wrappedB64Len = System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(wrappedKey.Length);
            long maxDocBytes = Math.Max(1024L * 1024L, (long)cipherB64Len + wrappedB64Len + 65536L);

            using var sink = new XmlPooledBufferWriter(cipherB64Len + wrappedB64Len + 1024, zeroBuffersOnDispose: true);
            using (var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: maxDocBytes, namespaceMode: true))
            {
                writer.StartElement("xenc:EncryptedData");
                writer.Attribute("xmlns:xenc", XmlSecurityAlgorithmUris.XmlEncNamespace);
                if (encryptedDataId is not null)
                    writer.Attribute("Id", encryptedDataId);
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
                writer.Base64Value(wrappedKey);
                writer.EndElement();
                writer.EndElement();

                writer.EndElement(); // xenc:EncryptedKey
                writer.EndElement(); // ds:KeyInfo

                writer.StartElement("xenc:CipherData");
                writer.StartElement("xenc:CipherValue");
                writer.Base64Value(wireCipher.AsSpan(0, wireCipherLen));
                writer.EndElement();
                writer.EndElement();

                writer.EndElement(); // xenc:EncryptedData
                writer.Complete();
            }

            return sink.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));
            ArrayPool<byte>.Shared.Return(cek);
            CryptographicOperations.ZeroMemory(wireCipher.AsSpan(0, wireCipherLen));
            ArrayPool<byte>.Shared.Return(wireCipher);
            if (wrappedKey is not null)
                CryptographicOperations.ZeroMemory(wrappedKey);
        }
    }

    private static void ValidateDecryptedXmlPostAuth(
        ReadOnlySpan<byte> plaintextUtf8,
        XmlEncryptionMode mode,
        (byte[] Prefix, byte[] Uri)[] containerNamespaces,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        if (mode == XmlEncryptionMode.Element)
        {
            if (plaintextUtf8.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_DECRYPTED_XML");

            _ = XmlSecurityPreflight.AnalyzeCore(
                plaintextUtf8,
                XmlTargetSelector.WholeDocument,
                signatureProfile: null,
                encryptionProfile: null,
                limits,
                requireTargetReferenceMatch: false,
                cancellationToken);
            return;
        }

        // Content mode: validate plaintext directly as an XML fragment seeded with exact in-scope container namespaces.
        var fragExtraction = new PreflightExtractionState
        {
            Mode = PreflightMode.FragmentValidate,
            InheritedNamespaces = containerNamespaces,
        };
        _ = XmlSecurityPreflight.AnalyzeCore(
            plaintextUtf8,
            XmlTargetSelector.WholeDocument,
            signatureProfile: null,
            encryptionProfile: null,
            limits,
            requireTargetReferenceMatch: false,
            ref fragExtraction,
            cancellationToken);
    }

    private static readonly SearchValues<byte> s_startTagNameDelims = SearchValues.Create(" \t\r\n>/"u8);

    private static byte[]? InjectMissingAncestorNamespaces(
        ReadOnlySpan<byte> rawElementUtf8,
        byte[]? missingNamespaceDeclUtf8)
    {
        if (missingNamespaceDeclUtf8 is null || missingNamespaceDeclUtf8.Length == 0)
            return null;

        // Find end of element name right after '<'.
        int rel = rawElementUtf8[1..].IndexOfAny(s_startTagNameDelims);
        int nameEnd = rel < 0 ? rawElementUtf8.Length : 1 + rel;

        byte[] augmented = new byte[rawElementUtf8.Length + missingNamespaceDeclUtf8.Length];
        rawElementUtf8[..nameEnd].CopyTo(augmented);
        missingNamespaceDeclUtf8.CopyTo(augmented.AsSpan(nameEnd));
        rawElementUtf8[nameEnd..].CopyTo(augmented.AsSpan(nameEnd + missingNamespaceDeclUtf8.Length));
        return augmented;
    }

    private static byte[] SpliceEncryptedData(
        ReadOnlySpan<byte> originalUtf8,
        int spliceStart,
        int spliceEnd,
        bool isSelfClosingContent,
        ReadOnlySpan<byte> selfClosingQNameUtf8,
        byte[] encryptedDataUtf8)
    {
        int openLen = isSelfClosingContent ? 1 : 0;
        int closeLen = isSelfClosingContent ? 3 + selfClosingQNameUtf8.Length : 0;
        int tailLen = originalUtf8.Length - spliceEnd;
        byte[] result = new byte[spliceStart + openLen + encryptedDataUtf8.Length + closeLen + tailLen];

        int pos = 0;
        originalUtf8[..spliceStart].CopyTo(result);
        pos += spliceStart;
        if (isSelfClosingContent)
            result[pos++] = (byte)'>';
        encryptedDataUtf8.CopyTo(result, pos);
        pos += encryptedDataUtf8.Length;
        if (isSelfClosingContent)
        {
            result[pos++] = (byte)'<';
            result[pos++] = (byte)'/';
            selfClosingQNameUtf8.CopyTo(result.AsSpan(pos));
            pos += selfClosingQNameUtf8.Length;
            result[pos++] = (byte)'>';
        }
        originalUtf8[spliceEnd..].CopyTo(result.AsSpan(pos));
        return result;
    }

    private static int FindStartTagCloseBracket(ReadOnlySpan<byte> utf8, int elemStart, int elemEnd)
    {
        byte quote = 0;
        for (int i = elemStart + 1; i < elemEnd; i++)
        {
            byte b = utf8[i];
            if (quote != 0)
            {
                if (b == quote)
                    quote = 0;
            }
            else if (b is (byte)'"' or (byte)'\'')
            {
                quote = b;
            }
            else if (b == (byte)'>')
            {
                return i;
            }
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
    }

    private static int FindCloseTagStartBracket(ReadOnlySpan<byte> utf8, int contentStart, int elemEnd)
    {
        int rel = utf8[contentStart..elemEnd].LastIndexOf((byte)'<');
        if (rel >= 0)
            return contentStart + rel;
        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
    }

    private static async ValueTask WriteToStreamChunkedAsync(Stream destination, byte[] data, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(WriteChunkBytes, data.Length - offset);
            await destination.WriteAsync(data.AsMemory(offset, len), cancellationToken).ConfigureAwait(false);
            offset += len;
        }
    }

    private static async ValueTask WriteToPipeChunkedAsync(PipeWriter destination, byte[] data, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int len = Math.Min(WriteChunkBytes, data.Length - offset);
            Span<byte> span = destination.GetSpan(len);
            data.AsSpan(offset, len).CopyTo(span);
            destination.Advance(len);
            FlushResult fr = await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (fr.IsCanceled)
                throw new OperationCanceledException(cancellationToken);
            offset += len;
            if (fr.IsCompleted)
            {
                if (offset < data.Length)
                    throw new IOException("Destination PipeWriter completed before all encrypted XML bytes were written.");
                break;
            }
        }
    }
}
