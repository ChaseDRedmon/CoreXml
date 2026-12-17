using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Serialization;
using System.Xml;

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
        byte[]? rentedUtf8 = null;
        int rentedLen = 0;

        try
        {
            ReadOnlySpan<byte> utf8;
            if (XmlEncodingTranscoder.IsUtf16(detectedEncoding))
            {
                rentedUtf8 = XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(
                    xmlBytes, detectedEncoding, limits, out rentedLen, out _);
                utf8 = rentedUtf8.AsSpan(0, rentedLen);
            }
            else
            {
                utf8 = xmlBytes;
            }

            // Stage 1: Bounded preflight of input XML (prohibits DTDs, enforces depth/attribute/work limits & ID uniqueness).
            _ = XmlSecurityPreflight.AnalyzeCore(
                utf8,
                targetSelector,
                signatureProfile: null,
                encryptionProfile: null,
                limits,
                requireTargetReferenceMatch: false,
                cancellationToken);

            // Stage 2: Locate exact target byte range and capture in-scope ancestor namespaces.
            EncryptionTargetSlice target = LocateEncryptionTarget(utf8, targetSelector, limits, cancellationToken);

            // Stage 3: Prepare UTF-8 plaintext (for #Element mode, inject missing in-scope ancestor namespace declarations).
            byte[]? augmentedPlaintext = null;
            ReadOnlySpan<byte> plaintext;
            int spliceStart;
            int spliceEnd;
            string? selfClosingOpenPrefix = null;
            string? selfClosingCloseSuffix = null;

            if (mode == XmlEncryptionMode.Element)
            {
                spliceStart = target.ElementStart;
                spliceEnd = target.ElementEnd;
                ReadOnlySpan<byte> rawElem = utf8.Slice(target.ElementStart, target.ElementEnd - target.ElementStart);
                augmentedPlaintext = InjectMissingAncestorNamespaces(rawElem, target.MissingAncestorNamespaces);
                plaintext = augmentedPlaintext is not null ? augmentedPlaintext.AsSpan() : rawElem;
            }
            else
            {
                if (target.IsSelfClosing)
                {
                    spliceStart = target.SelfClosingSlashOffset;
                    spliceEnd = target.ElementEnd;
                    selfClosingOpenPrefix = ">";
                    selfClosingCloseSuffix = "</" + target.RawQualifiedName + ">";
                    plaintext = [];
                }
                else
                {
                    spliceStart = target.ContentStart;
                    spliceEnd = target.ContentEnd;
                    plaintext = utf8.Slice(target.ContentStart, target.ContentEnd - target.ContentStart);
                }
            }

            try
            {
                // Stage 4: Encrypt plaintext with fresh CEK & fresh 96-bit IV, wrap CEK with recipient RSA-OAEP-SHA256.
                byte[] encryptedDataUtf8 = EncryptPlaintextToXmlEnc11(
                    plaintext,
                    mode,
                    recipient,
                    effective,
                    encryptedDataId);

                try
                {
                    // Stage 5: Splice <xenc:EncryptedData> into fresh output buffer (preserving prolog and outer siblings).
                    return SpliceEncryptedData(
                        utf8,
                        spliceStart,
                        spliceEnd,
                        selfClosingOpenPrefix,
                        encryptedDataUtf8,
                        selfClosingCloseSuffix);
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
            }
        }
        finally
        {
            if (rentedUtf8 is not null)
            {
                CryptographicOperations.ZeroMemory(rentedUtf8.AsSpan(0, rentedLen));
                ArrayPool<byte>.Shared.Return(rentedUtf8);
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

        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        byte[] encrypted;
        try
        {
            encrypted = Encrypt(staged, targetSelector, mode, recipient, effective, encryptedDataId, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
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

        byte[] staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        byte[] encrypted;
        try
        {
            encrypted = Encrypt(staged, targetSelector, mode, recipient, effective, encryptedDataId, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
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
        byte[]? rentedUtf8 = null;
        int rentedLen = 0;

        try
        {
            ReadOnlySpan<byte> utf8;
            if (XmlEncodingTranscoder.IsUtf16(detectedEncoding))
            {
                rentedUtf8 = XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(
                    xmlBytes, detectedEncoding, limits, out rentedLen, out _);
                utf8 = rentedUtf8.AsSpan(0, rentedLen);
            }
            else
            {
                utf8 = xmlBytes;
            }

            // Stage 1: Bounded preflight with full encryption profile (rejects DTD, CipherReference, RetrievalMethod,
            //          OAEPparams, recursive EncryptedKey, AES-CBC, RSA v1.5, missing/mismatched MGF, depth/work/node limits).
            _ = XmlSecurityPreflight.AnalyzeCore(
                utf8,
                encryptedDataSelector,
                signatureProfile: null,
                encryptionProfile: profile,
                limits,
                requireTargetReferenceMatch: false,
                cancellationToken);

            // Stage 2 & 3: Extract target xenc:EncryptedData, decode Base64 cipher values via SIMD UTF-8 compaction,
            //              and perform authenticated RSA-OAEP + AES-GCM decryption.
            // All cryptographic failures collapse to uniform AuthenticationFailed (STX_SEC_DECRYPTION_FAILED).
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
                ParsedEncryptedData parsed = ParseTargetEncryptedData(utf8, encryptedDataSelector, profile, limits, cancellationToken);
                wrappedKeyBytes = parsed.WrappedKeyBytes;
                wireCipherBytes = parsed.ContentCipherBytes;

                int expectedKeyBytes = parsed.ContentAlgorithm == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
                cekBuf = ArrayPool<byte>.Shared.Rent(Math.Max(expectedKeyBytes, 64));

                if (wireCipherBytes.Length < GcmNonceBytes + GcmTagBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                var hint = new XmlEncryptedKeyHint(parsed.KeyNameHint, parsed.CertificateDerHint);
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

                // Stage 4: Authenticated! Now perform bounded post-decryption XML validation BEFORE releasing plaintext.
                ValidateDecryptedXmlPostAuth(
                    plaintextPooled.AsSpan(0, plaintextLen),
                    parsed.Mode,
                    parsed.ContainerNamespaces,
                    limits,
                    cancellationToken);

                // Stage 5: Reconstruct outer document into an owned pooled buffer without mutating caller input.
                int prefixLen = parsed.EncryptedDataStart;
                int suffixStart = parsed.EncryptedDataEnd;
                int suffixLen = utf8.Length - suffixStart;
                reconstructedLen = checked(prefixLen + plaintextLen + suffixLen);
                if (reconstructedLen > limits.MaxInputBytes)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_INPUT_BYTES");

                reconstructedPooled = ArrayPool<byte>.Shared.Rent(Math.Max(reconstructedLen, 1));
                utf8[..prefixLen].CopyTo(reconstructedPooled);
                plaintextPooled.AsSpan(0, plaintextLen).CopyTo(reconstructedPooled.AsSpan(prefixLen));
                utf8[suffixStart..].CopyTo(reconstructedPooled.AsSpan(prefixLen + plaintextLen));

                var result = new DecryptedXmlResult(
                    parsed.Mode,
                    profile.Name,
                    parsed.ContentAlgorithm,
                    parsed.KeyManagementAlgorithm,
                    resolvedKey.KeyId,
                    plaintextPooled,
                    plaintextLen,
                    reconstructedPooled,
                    reconstructedLen,
                    wasWholeDocument: encryptedDataSelector.IsWholeDocument && parsed.Mode == XmlEncryptionMode.Element);

                transferredOwnership = true;
                return result;
            }
            finally
            {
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
        finally
        {
            if (rentedUtf8 is not null)
            {
                CryptographicOperations.ZeroMemory(rentedUtf8.AsSpan(0, rentedLen));
                ArrayPool<byte>.Shared.Return(rentedUtf8);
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
        byte[] staged = await XmlDetachedResource.ReadBoundedStreamAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return Decrypt(staged, encryptedDataSelector, keyResolver, effective, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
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
        byte[] staged = await XmlDetachedResource.ReadBoundedPipeAsync(source, effective.Limits.MaxInputBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return Decrypt(staged, encryptedDataSelector, keyResolver, effective, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(staged);
        }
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
            if (emitKeyName)
            {
                try
                {
                    XmlConvert.VerifyXmlChars(recipient.KeyName!);
                }
                catch (XmlException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_KEY_NAME", ex);
                }
            }

            int cipherB64Len = System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(wireCipherLen);
            int wrappedB64Len = System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(wrappedKey.Length);
            long maxDocBytes = Math.Max(1024L * 1024L, (long)cipherB64Len + wrappedB64Len + 65536L);

            using var sink = new PooledZeroBufferWriter(cipherB64Len + wrappedB64Len + 1024);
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

    private static EncryptionTargetSlice LocateEncryptionTarget(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector selector,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = CreateReader(utf8, limits);
        var stack = new List<(string Local, string Ns, int StartOffset, string RawName, bool IsTarget)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var localDeclaredPrefixes = new HashSet<string>(StringComparer.Ordinal);
        var missingAncestorNs = new List<(string Prefix, string Uri)>(8);

        int elemStart = -1;
        int elemEnd = -1;
        string rawName = string.Empty;
        bool found = false;

        bool more = reader.Read();
        while (more)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int depth = stack.Count + 1;
                nsResolver.PushScope();
                int startOff = checked((int)reader.TokenStartIndex);
                string rawQName = Encoding.UTF8.GetString(reader.NameSpan);
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();

                localDeclaredPrefixes.Clear();
                var rawAttrs = new List<(string Local, string Prefix, string Value)>(4);

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string aPrefix = reader.GetPrefix();
                    string aLocal = reader.GetLocalName();
                    string aVal = reader.GetString();

                    if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                    {
                        nsResolver.Declare(ReadOnlySpan<byte>.Empty, Encoding.UTF8.GetBytes(aVal));
                        localDeclaredPrefixes.Add(string.Empty);
                    }
                    else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                    {
                        nsResolver.Declare(Encoding.UTF8.GetBytes(aLocal), Encoding.UTF8.GetBytes(aVal));
                        localDeclaredPrefixes.Add(aLocal);
                    }
                    else
                    {
                        rawAttrs.Add((aLocal, aPrefix, aVal));
                    }
                }

                string? matchedId = null;
                if (selector.IdAttributeRule is not null)
                {
                    for (int i = 0; i < rawAttrs.Count; i++)
                    {
                        (string aLocal, string aPrefix, string aVal) = rawAttrs[i];
                        string aNs = ResolveNamespace(nsResolver, aPrefix, isAttribute: true);
                        if (selector.IdAttributeRule.Matches(aLocal, aNs))
                            matchedId = aVal;
                    }
                }

                string elemNs = ResolveNamespace(nsResolver, prefix, isAttribute: false);
                bool isTarget = false;
                if (!found)
                {
                    if (selector.IsWholeDocument && depth == 1)
                    {
                        isTarget = true;
                    }
                    else if (!selector.IsWholeDocument &&
                        (selector.IdAttributeRule is null || matchedId is not null) &&
                        string.Equals(local, selector.ElementName!.Name, StringComparison.Ordinal) &&
                        string.Equals(elemNs, selector.ElementName.Namespace, StringComparison.Ordinal) &&
                        AncestorPathMatches(stack, selector.ExpectedAncestorPath))
                    {
                        isTarget = true;
                    }
                }

                if (isTarget)
                {
                    found = true;
                    elemStart = startOff;
                    rawName = rawQName;
                    CollectMissingAncestorNamespaces(nsResolver, depth, localDeclaredPrefixes, missingAncestorNs);
                }

                stack.Add((local, elemNs, startOff, rawQName, isTarget));
                continue;
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                var frame = stack[depth - 1];
                stack.RemoveAt(depth - 1);

                if (frame.IsTarget)
                {
                    elemEnd = checked((int)reader.BytesConsumed);
                    break;
                }

                nsResolver.PopScope();
            }

            more = reader.Read();
        }

        if (!found || elemStart < 0 || elemEnd <= elemStart)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");

        // Locate exact unquoted '>' closing the start tag.
        int gtIndex = FindStartTagCloseBracket(utf8, elemStart, elemEnd);
        bool isSelfClosing = gtIndex > elemStart && utf8[gtIndex - 1] == (byte)'/';
        int slashOffset = isSelfClosing ? gtIndex - 1 : -1;
        int contentStart = isSelfClosing ? -1 : gtIndex + 1;
        int contentEnd = isSelfClosing ? -1 : FindCloseTagStartBracket(utf8, contentStart, elemEnd);

        return new EncryptionTargetSlice(
            elemStart,
            elemEnd,
            contentStart,
            contentEnd,
            isSelfClosing,
            slashOffset,
            rawName,
            missingAncestorNs);
    }

    private static ParsedEncryptedData ParseTargetEncryptedData(
        ReadOnlySpan<byte> utf8,
        XmlTargetSelector selector,
        XmlEncryptionProfile profile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = CreateReader(utf8, limits);
        var stack = new List<(string Local, string Ns, int StartOffset, bool IsSelectorTarget)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);

        int encDataStart = -1;
        int encDataEnd = -1;
        int encDataDepth = -1;
        int selectorTargetDepth = -1;
        bool insideSelectorTarget = false;
        bool selectorTargetIsContainer = false;
        int containerChildElementCount = 0;

        List<(string Prefix, string Uri)> containerNamespaces = [];

        XmlEncryptionMode mode = XmlEncryptionMode.Element;
        XmlContentEncryptionAlgorithm contentAlg = default;
        bool hasContentAlg = false;
        XmlKeyManagementAlgorithm keyMgmtAlg = default;
        bool hasKeyMgmtAlg = false;
        byte[]? contentCipherBytes = null;
        byte[]? wrappedKeyBytes = null;
        string? keyNameHint = null;
        byte[]? certDerHint = null;

        int encDataKeyInfoDepth = -1;
        int encDataKeyInfoCount = 0;
        int encKeyDepth = -1;
        int encKeyCount = 0;
        int encKeyMethodDepth = -1;
        string? encKeyMethodAlg = null;
        string? encKeyDigestAlg = null;
        string? encKeyMgfAlg = null;
        int cipherDataDepth = -1;
        int encKeyInfoDepth = -1;
        int encKeyInfoCount = 0;
        bool inEncDataCipherValue = false;
        bool inEncKeyCipherValue = false;
        bool inKeyName = false;
        bool inX509Cert = false;
        using var base64Writer = new PooledZeroBufferWriter(1024);
        StringBuilder? keyNameText = null;
        Span<byte> textScratch = stackalloc byte[512];

        try
        {
        bool more = reader.Read();
        while (more)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                int depth = stack.Count + 1;
                nsResolver.PushScope();
                int startOff = checked((int)reader.TokenStartIndex);
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();

                string? matchedId = null;
                string? typeAttr = null;
                string? algAttr = null;

                var rawAttrs = new List<(string Local, string Prefix, string Value)>(4);
                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string aPrefix = reader.GetPrefix();
                    string aLocal = reader.GetLocalName();
                    string aVal = reader.GetString();

                    if (aPrefix.Length == 0 && string.Equals(aLocal, "xmlns", StringComparison.Ordinal))
                        nsResolver.Declare(ReadOnlySpan<byte>.Empty, Encoding.UTF8.GetBytes(aVal));
                    else if (string.Equals(aPrefix, "xmlns", StringComparison.Ordinal))
                        nsResolver.Declare(Encoding.UTF8.GetBytes(aLocal), Encoding.UTF8.GetBytes(aVal));
                    else
                        rawAttrs.Add((aLocal, aPrefix, aVal));
                }

                string elemNs = ResolveNamespace(nsResolver, prefix, isAttribute: false);

                for (int i = 0; i < rawAttrs.Count; i++)
                {
                    (string aLocal, string aPrefix, string aVal) = rawAttrs[i];
                    string aNs = ResolveNamespace(nsResolver, aPrefix, isAttribute: true);
                    if (selector.IdAttributeRule is not null && selector.IdAttributeRule.Matches(aLocal, aNs))
                        matchedId = aVal;
                    if (aNs.Length == 0)
                    {
                        if (string.Equals(aLocal, "Type", StringComparison.Ordinal)) typeAttr = aVal;
                        else if (string.Equals(aLocal, "Algorithm", StringComparison.Ordinal)) algAttr = aVal;
                    }
                }

                bool isSelectorTarget = false;
                if (!insideSelectorTarget && encDataEnd < 0)
                {
                    if (selector.IsWholeDocument && depth == 1)
                    {
                        isSelectorTarget = true;
                    }
                    else if (!selector.IsWholeDocument &&
                        (selector.IdAttributeRule is null || matchedId is not null) &&
                        string.Equals(local, selector.ElementName!.Name, StringComparison.Ordinal) &&
                        string.Equals(elemNs, selector.ElementName.Namespace, StringComparison.Ordinal) &&
                        AncestorPathMatches(stack, selector.ExpectedAncestorPath))
                    {
                        isSelectorTarget = true;
                    }
                }

                if (isSelectorTarget)
                {
                    insideSelectorTarget = true;
                    selectorTargetDepth = depth;
                    if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "EncryptedData", StringComparison.Ordinal))
                    {
                        encDataStart = startOff;
                        encDataDepth = depth;
                        mode = ParseEncryptionMode(typeAttr, profile);
                        if (mode == XmlEncryptionMode.Content && depth == 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_MISMATCH");
                        SnapshotEffectiveNamespaces(nsResolver, depth - 1, containerNamespaces);
                    }
                    else
                    {
                        selectorTargetIsContainer = true;
                        SnapshotEffectiveNamespaces(nsResolver, depth, containerNamespaces);
                    }
                }
                else if (insideSelectorTarget && selectorTargetIsContainer && depth == selectorTargetDepth + 1)
                {
                    containerChildElementCount++;
                    if (containerChildElementCount > 1 ||
                        !string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) ||
                        !string.Equals(local, "EncryptedData", StringComparison.Ordinal))
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                    }

                    encDataStart = startOff;
                    encDataDepth = depth;
                    mode = ParseEncryptionMode(typeAttr, profile);
                    if (mode != XmlEncryptionMode.Content)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_MISMATCH");
                }
                else if (encDataDepth > 0 && depth > encDataDepth)
                {
                    // Inside target <xenc:EncryptedData>
                    if (depth == encDataDepth + 1)
                    {
                        if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                if (!profile.IsContentEncryptionAlgorithmAllowed(algAttr, out contentAlg))
                                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_ENC_ALG");
                                hasContentAlg = true;
                            }
                            else if (string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                cipherDataDepth = depth;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                            string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                        {
                            encDataKeyInfoCount++;
                            if (encDataKeyInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            encDataKeyInfoDepth = depth;
                        }
                        else
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                    }
                    else if (cipherDataDepth == encDataDepth + 1 && depth == cipherDataDepth + 1 &&
                        string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "CipherValue", StringComparison.Ordinal))
                    {
                        inEncDataCipherValue = true;
                        base64Writer.Reset();
                    }
                    else if (encKeyDepth < 0 && encDataKeyInfoDepth == encDataDepth + 1 && depth == encDataDepth + 2 &&
                        string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "EncryptedKey", StringComparison.Ordinal))
                    {
                        encKeyCount++;
                        if (encKeyCount > 1)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_MULTIPLE_ENCRYPTED_KEYS");
                        encKeyDepth = depth;
                    }
                    else if (encKeyDepth > 0 && depth > encKeyDepth)
                    {
                        if (depth == encKeyDepth + 1 &&
                            string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                encKeyMethodDepth = depth;
                                encKeyMethodAlg = algAttr;
                            }
                            else if (string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                cipherDataDepth = depth;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (depth == encKeyDepth + 1 &&
                            string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                            string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                        {
                            encKeyInfoCount++;
                            if (encKeyInfoCount > 1)
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_DUPLICATE_KEY_INFO");
                            encKeyInfoDepth = depth;
                        }
                        else if (encKeyMethodDepth > 0 && depth == encKeyMethodDepth + 1)
                        {
                            if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                                string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                            {
                                encKeyDigestAlg = algAttr;
                            }
                            else if (string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEnc11Namespace, StringComparison.Ordinal) &&
                                string.Equals(local, "MGF", StringComparison.Ordinal))
                            {
                                encKeyMgfAlg = algAttr;
                            }
                            else
                            {
                                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (cipherDataDepth == encKeyDepth + 1 && depth == cipherDataDepth + 1 &&
                            string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) &&
                            string.Equals(local, "CipherValue", StringComparison.Ordinal))
                        {
                            inEncKeyCipherValue = true;
                            base64Writer.Reset();
                        }
                        else if (encKeyInfoDepth > 0)
                        {
                            if (depth == encKeyInfoDepth + 1 &&
                                string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                                string.Equals(local, "KeyName", StringComparison.Ordinal))
                            {
                                inKeyName = true;
                                (keyNameText ??= new StringBuilder()).Clear();
                            }
                            else if (depth == encKeyInfoDepth + 1 &&
                                string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                                string.Equals(local, "X509Data", StringComparison.Ordinal))
                            {
                                // Allowed container for ds:X509Certificate
                            }
                            else if (depth == encKeyInfoDepth + 2 &&
                                string.Equals(elemNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) &&
                                string.Equals(local, "X509Certificate", StringComparison.Ordinal))
                            {
                                inX509Cert = true;
                                base64Writer.Reset();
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
                    else
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                    }
                }

                stack.Add((local, elemNs, startOff, isSelectorTarget));
                continue;
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                stack.RemoveAt(depth - 1);

                if (inEncDataCipherValue)
                {
                    contentCipherBytes = DecodeCompactedBase64Bounded(base64Writer.WrittenSpan, limits.MaxDecodedBase64Bytes);
                    base64Writer.Reset();
                    inEncDataCipherValue = false;
                }
                else if (inEncKeyCipherValue)
                {
                    wrappedKeyBytes = DecodeCompactedBase64Bounded(base64Writer.WrittenSpan, limits.MaxDecodedBase64Bytes);
                    base64Writer.Reset();
                    inEncKeyCipherValue = false;
                }
                else if (inKeyName)
                {
                    keyNameHint ??= keyNameText!.ToString();
                    keyNameText!.Clear();
                    inKeyName = false;
                }
                else if (inX509Cert)
                {
                    certDerHint ??= DecodeCompactedBase64Bounded(base64Writer.WrittenSpan, limits.MaxDecodedBase64Bytes);
                    base64Writer.Reset();
                    inX509Cert = false;
                }

                if (depth == encKeyMethodDepth)
                {
                    if (!profile.IsKeyManagementAlgorithmAllowed(encKeyMethodAlg, encKeyDigestAlg, encKeyMgfAlg, out keyMgmtAlg))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_UNSUPPORTED_KEYMGMT_ALG");
                    hasKeyMgmtAlg = true;
                    encKeyMethodDepth = -1;
                }

                if (depth == cipherDataDepth)
                    cipherDataDepth = -1;
                if (depth == encKeyInfoDepth)
                    encKeyInfoDepth = -1;
                if (depth == encKeyDepth)
                    encKeyDepth = -1;
                if (depth == encDataKeyInfoDepth)
                    encDataKeyInfoDepth = -1;

                if (depth == encDataDepth)
                {
                    encDataEnd = checked((int)reader.BytesConsumed);
                    encDataDepth = -1;
                }

                if (depth == selectorTargetDepth)
                {
                    insideSelectorTarget = false;
                    break;
                }

                nsResolver.PopScope();
            }
            else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
            {
                if (insideSelectorTarget && selectorTargetIsContainer && encDataDepth < 0 &&
                    stack.Count == selectorTargetDepth &&
                    reader.TokenType != XmlTokenType.Whitespace &&
                    !IsAllXmlWhitespace(reader.ValueSpan))
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                }

                if (inEncDataCipherValue || inEncKeyCipherValue || (inX509Cert && certDerHint is null))
                    AppendBase64CompactedUtf8(base64Writer, ref reader, textScratch);
                else if (inKeyName)
                    keyNameText!.Append(reader.GetString());
            }

            more = reader.Read();
        }

        if (encDataStart < 0 || encDataEnd <= encDataStart)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.TargetNotFound, "STX_SEC_TARGET_NOT_FOUND");
        if (!hasContentAlg || !hasKeyMgmtAlg || encKeyCount != 1 || contentCipherBytes is null || wrappedKeyBytes is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_INCOMPLETE_ENCRYPTED_NODE");

        return new ParsedEncryptedData(
            encDataStart,
            encDataEnd,
            mode,
            contentAlg,
            keyMgmtAlg,
            contentCipherBytes,
            wrappedKeyBytes,
            keyNameHint,
            certDerHint,
            containerNamespaces);
        }
        catch
        {
            if (contentCipherBytes is not null)
                CryptographicOperations.ZeroMemory(contentCipherBytes);
            if (wrappedKeyBytes is not null)
                CryptographicOperations.ZeroMemory(wrappedKeyBytes);
            throw;
        }
    }

    private static void ValidateDecryptedXmlPostAuth(
        ReadOnlySpan<byte> plaintextUtf8,
        XmlEncryptionMode mode,
        List<(string Prefix, string Uri)> containerNamespaces,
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

        // Content mode: wrap plaintext inside synthetic container carrying exact in-scope namespaces.
        var openSb = new StringBuilder(128);
        openSb.Append("<_stx_enc_content");
        for (int i = 0; i < containerNamespaces.Count; i++)
        {
            (string pfx, string uri) = containerNamespaces[i];
            if (pfx.Length == 0)
                openSb.Append(" xmlns=\"");
            else
                openSb.Append(" xmlns:").Append(pfx).Append("=\"");
            AppendEscapedXmlAttr(openSb, uri);
            openSb.Append('"');
        }
        openSb.Append('>');

        byte[] openBytes = Encoding.UTF8.GetBytes(openSb.ToString());
        ReadOnlySpan<byte> closeBytes = "</_stx_enc_content>"u8;
        int wrapperOverhead = checked(openBytes.Length + closeBytes.Length);
        int totalLen = checked(wrapperOverhead + plaintextUtf8.Length);
        byte[] wrapped = ArrayPool<byte>.Shared.Rent(totalLen);
        try
        {
            openBytes.CopyTo(wrapped, 0);
            plaintextUtf8.CopyTo(wrapped.AsSpan(openBytes.Length));
            closeBytes.CopyTo(wrapped.AsSpan(openBytes.Length + plaintextUtf8.Length));

            var contentLimits = new XmlSecurityLimits
            {
                MaxInputBytes = SaturatingAdd(limits.MaxInputBytes, wrapperOverhead),
                MaxDepth = SaturatingAdd(limits.MaxDepth, 1),
                MaxAttributesPerElement = limits.MaxAttributesPerElement,
                MaxNamespaceBindings = SaturatingAdd(limits.MaxNamespaceBindings, containerNamespaces.Count),
                MaxDecodedCharacters = SaturatingAdd(limits.MaxDecodedCharacters, wrapperOverhead),
                MaxDecodedBase64Bytes = limits.MaxDecodedBase64Bytes,
                MaxExpandedCanonicalBytes = SaturatingAdd(limits.MaxExpandedCanonicalBytes, SaturatingAdd(wrapperOverhead, wrapperOverhead)),
                MaxReferences = limits.MaxReferences,
                MaxTransformsPerReference = limits.MaxTransformsPerReference,
                MaxCertificatesInKeyInfo = limits.MaxCertificatesInKeyInfo,
                MaxIdsInDocument = limits.MaxIdsInDocument,
                MaxEncryptedNodes = limits.MaxEncryptedNodes,
                MaxAggregateWorkUnits = limits.MaxAggregateWorkUnits,
            };

            _ = XmlSecurityPreflight.AnalyzeCore(
                wrapped.AsSpan(0, totalLen),
                XmlTargetSelector.WholeDocument,
                signatureProfile: null,
                encryptionProfile: null,
                contentLimits,
                requireTargetReferenceMatch: false,
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapped.AsSpan(0, totalLen));
            ArrayPool<byte>.Shared.Return(wrapped);
        }
    }

    private static XmlEncryptionMode ParseEncryptionMode(string? typeAttr, XmlEncryptionProfile profile)
    {
        if (string.Equals(typeAttr, XmlEncElementType, StringComparison.Ordinal))
        {
            if (!profile.AllowElementReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
            return XmlEncryptionMode.Element;
        }

        if (string.Equals(typeAttr, XmlEncContentType, StringComparison.Ordinal))
        {
            if (!profile.AllowContentReplacement)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
            return XmlEncryptionMode.Content;
        }

        throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_ENC_TYPE_DISALLOWED");
    }

    private static void AppendBase64CompactedUtf8(
        PooledZeroBufferWriter writer,
        ref Utf8XmlReader reader,
        scoped Span<byte> textScratch)
    {
        ReadOnlySpan<byte> valSpan = reader.ValueSpan;
        if (valSpan.IsEmpty)
            return;

        if (!reader.ValueIsEscaped)
        {
            Span<byte> dest = writer.GetSpan(valSpan.Length);
            int written = XmlEncoding.RemoveXmlWhitespace(valSpan, dest);
            writer.RecordScratchExtent(valSpan.Length);
            writer.Advance(written);
            return;
        }

        byte[]? rented = valSpan.Length > textScratch.Length ? ArrayPool<byte>.Shared.Rent(valSpan.Length) : null;
        Span<byte> scratch = rented is not null ? rented.AsSpan(0, valSpan.Length) : textScratch;
        try
        {
            if (!Utf8XmlReader.TryUnescapeUtf8(valSpan, reader.TokenType, scratch, out int unescapedLen))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
            ReadOnlySpan<byte> unescaped = scratch[..unescapedLen];
            if (!unescaped.IsEmpty)
            {
                Span<byte> dest = writer.GetSpan(unescaped.Length);
                int written = XmlEncoding.RemoveXmlWhitespace(unescaped, dest);
                writer.RecordScratchExtent(unescaped.Length);
                writer.Advance(written);
            }
        }
        finally
        {
            if (rented is not null)
            {
                CryptographicOperations.ZeroMemory(rented.AsSpan(0, valSpan.Length));
                ArrayPool<byte>.Shared.Return(rented);
            }
            else
            {
                CryptographicOperations.ZeroMemory(textScratch[..valSpan.Length]);
            }
        }
    }

    private static byte[] DecodeCompactedBase64Bounded(ReadOnlySpan<byte> cleanUtf8, int maxDecodedBytes)
    {
        if (cleanUtf8.IsEmpty || (cleanUtf8.Length & 3) != 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");

        int padding = 0;
        if (cleanUtf8[^1] == (byte)'=') padding++;
        if (cleanUtf8.Length >= 2 && cleanUtf8[^2] == (byte)'=') padding++;

        int expectedDecoded = (cleanUtf8.Length / 4) * 3 - padding;
        if (expectedDecoded <= 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
        if (expectedDecoded > maxDecodedBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");

        byte[] result = new byte[expectedDecoded];
        OperationStatus status = System.Buffers.Text.Base64.DecodeFromUtf8(
            cleanUtf8, result, out int consumed, out int written, isFinalBlock: true);
        if (status != OperationStatus.Done || consumed != cleanUtf8.Length || written != expectedDecoded)
        {
            CryptographicOperations.ZeroMemory(result);
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_INVALID_BASE64");
        }
        return result;
    }

    private static byte[]? InjectMissingAncestorNamespaces(
        ReadOnlySpan<byte> rawElementUtf8,
        List<(string Prefix, string Uri)> missingNamespaces)
    {
        if (missingNamespaces.Count == 0)
            return null;

        // Find end of element name right after '<'.
        int nameEnd = 1;
        while (nameEnd < rawElementUtf8.Length &&
               rawElementUtf8[nameEnd] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'>' or (byte)'/'))
        {
            nameEnd++;
        }

        var sb = new StringBuilder(missingNamespaces.Count * 48);
        for (int i = 0; i < missingNamespaces.Count; i++)
        {
            (string pfx, string uri) = missingNamespaces[i];
            if (pfx.Length == 0)
                sb.Append(" xmlns=\"");
            else
                sb.Append(" xmlns:").Append(pfx).Append("=\"");
            AppendEscapedXmlAttr(sb, uri);
            sb.Append('"');
        }

        byte[] declBytes = Encoding.UTF8.GetBytes(sb.ToString());
        byte[] augmented = new byte[rawElementUtf8.Length + declBytes.Length];
        rawElementUtf8[..nameEnd].CopyTo(augmented);
        declBytes.CopyTo(augmented.AsSpan(nameEnd));
        rawElementUtf8[nameEnd..].CopyTo(augmented.AsSpan(nameEnd + declBytes.Length));
        return augmented;
    }

    private static byte[] SpliceEncryptedData(
        ReadOnlySpan<byte> originalUtf8,
        int spliceStart,
        int spliceEnd,
        string? openPrefix,
        byte[] encryptedDataUtf8,
        string? closeSuffix)
    {
        byte[] openBytes = openPrefix is not null ? Encoding.UTF8.GetBytes(openPrefix) : [];
        byte[] closeBytes = closeSuffix is not null ? Encoding.UTF8.GetBytes(closeSuffix) : [];
        int tailLen = originalUtf8.Length - spliceEnd;
        byte[] result = new byte[spliceStart + openBytes.Length + encryptedDataUtf8.Length + closeBytes.Length + tailLen];

        int pos = 0;
        originalUtf8[..spliceStart].CopyTo(result);
        pos += spliceStart;
        openBytes.CopyTo(result, pos);
        pos += openBytes.Length;
        encryptedDataUtf8.CopyTo(result, pos);
        pos += encryptedDataUtf8.Length;
        closeBytes.CopyTo(result, pos);
        pos += closeBytes.Length;
        originalUtf8[spliceEnd..].CopyTo(result.AsSpan(pos));
        return result;
    }

    private static void CollectMissingAncestorNamespaces(
        Utf8XmlNamespaceResolver nsResolver,
        int targetDepth,
        HashSet<string> localDeclaredPrefixes,
        List<(string Prefix, string Uri)> output)
    {
        output.Clear();
        var seen = new HashSet<string>(localDeclaredPrefixes, StringComparer.Ordinal);
        for (int i = nsResolver.BindingCount - 1; i >= 0; i--)
        {
            nsResolver.GetBinding(i, out int depth, out ReadOnlySpan<byte> pfxSpan, out ReadOnlySpan<byte> uriSpan);
            if (depth >= targetDepth)
                continue;
            string pfx = pfxSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(pfxSpan);
            if (!seen.Add(pfx))
                continue;
            if (pfx.Length == 0 && uriSpan.IsEmpty)
                continue;
            output.Add((pfx, uriSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriSpan)));
        }
        output.Reverse();
    }

    private static void SnapshotEffectiveNamespaces(
        Utf8XmlNamespaceResolver nsResolver,
        int maxDepth,
        List<(string Prefix, string Uri)> output)
    {
        output.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = nsResolver.BindingCount - 1; i >= 0; i--)
        {
            nsResolver.GetBinding(i, out int depth, out ReadOnlySpan<byte> pfxSpan, out ReadOnlySpan<byte> uriSpan);
            if (depth > maxDepth)
                continue;
            string pfx = pfxSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(pfxSpan);
            if (!seen.Add(pfx))
                continue;
            output.Add((pfx, uriSpan.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uriSpan)));
        }
        output.Reverse();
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
        for (int i = elemEnd - 1; i >= contentStart; i--)
        {
            if (utf8[i] == (byte)'<')
                return i;
        }
        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML");
    }

    private static string ResolveNamespace(Utf8XmlNamespaceResolver nsResolver, string prefix, bool isAttribute)
    {
        if (prefix.Length == 0 && isAttribute)
            return string.Empty;
        Span<byte> stackBuf = stackalloc byte[64];
        byte[]? rented = null;
        int byteCount = Encoding.UTF8.GetByteCount(prefix);
        Span<byte> prefixBytes = byteCount <= stackBuf.Length ? stackBuf[..byteCount] : (rented = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);
        try
        {
            Encoding.UTF8.GetBytes(prefix, prefixBytes);
            if (nsResolver.TryLookupNamespace(prefixBytes, isAttribute, out ReadOnlySpan<byte> uri))
                return uri.IsEmpty ? string.Empty : Encoding.UTF8.GetString(uri);
            return string.Empty;
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int SaturatingAdd(int a, int b)
    {
        long sum = (long)a + b;
        return sum > int.MaxValue ? int.MaxValue : (int)sum;
    }

    private static bool AncestorPathMatches<T>(
        List<T> stack,
        IReadOnlyList<XmlExpandedName> expectedPath)
        where T : ITuple
    {
        if (stack.Count != expectedPath.Count)
            return false;
        for (int i = 0; i < expectedPath.Count; i++)
        {
            string local = (string)stack[i][0]!;
            string ns = (string)stack[i][1]!;
            if (!string.Equals(local, expectedPath[i].Name, StringComparison.Ordinal) ||
                !string.Equals(ns, expectedPath[i].Namespace, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsAllXmlWhitespace(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return false;
        }
        return true;
    }

    private static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8, XmlSecurityLimits limits)
    {
        var state = new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        });
        return new Utf8XmlReader(utf8, isFinalBlock: true, state);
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

    private static void AppendEscapedXmlAttr(StringBuilder sb, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\t': sb.Append("&#x9;"); break;
                case '\n': sb.Append("&#xA;"); break;
                case '\r': sb.Append("&#xD;"); break;
                default: sb.Append(c); break;
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct EncryptionTargetSlice(
        int elementStart,
        int elementEnd,
        int contentStart,
        int contentEnd,
        bool isSelfClosing,
        int selfClosingSlashOffset,
        string rawQualifiedName,
        List<(string Prefix, string Uri)> missingAncestorNamespaces)
    {
        public int ElementStart { get; } = elementStart;
        public int ElementEnd { get; } = elementEnd;
        public int ContentStart { get; } = contentStart;
        public int ContentEnd { get; } = contentEnd;
        public bool IsSelfClosing { get; } = isSelfClosing;
        public int SelfClosingSlashOffset { get; } = selfClosingSlashOffset;
        public string RawQualifiedName { get; } = rawQualifiedName;
        public List<(string Prefix, string Uri)> MissingAncestorNamespaces { get; } = missingAncestorNamespaces;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct ParsedEncryptedData(
        int encryptedDataStart,
        int encryptedDataEnd,
        XmlEncryptionMode mode,
        XmlContentEncryptionAlgorithm contentAlgorithm,
        XmlKeyManagementAlgorithm keyManagementAlgorithm,
        byte[] contentCipherBytes,
        byte[] wrappedKeyBytes,
        string? keyNameHint,
        byte[]? certificateDerHint,
        List<(string Prefix, string Uri)> containerNamespaces)
    {
        public int EncryptedDataStart { get; } = encryptedDataStart;
        public int EncryptedDataEnd { get; } = encryptedDataEnd;
        public XmlEncryptionMode Mode { get; } = mode;
        public XmlContentEncryptionAlgorithm ContentAlgorithm { get; } = contentAlgorithm;
        public XmlKeyManagementAlgorithm KeyManagementAlgorithm { get; } = keyManagementAlgorithm;
        public byte[] ContentCipherBytes { get; } = contentCipherBytes;
        public byte[] WrappedKeyBytes { get; } = wrappedKeyBytes;
        public string? KeyNameHint { get; } = keyNameHint;
        public byte[]? CertificateDerHint { get; } = certificateDerHint;
        public List<(string Prefix, string Uri)> ContainerNamespaces { get; } = containerNamespaces;
    }
}
