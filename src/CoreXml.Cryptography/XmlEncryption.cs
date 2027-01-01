using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;

namespace CoreXml.Cryptography;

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
        XmlSecurityLimits limits = effective.Limits;

        ValidateEncryptionConfiguration(mode, effective);

        using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        if (xmlBytes.IsEmpty)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
        if (xmlBytes.Length > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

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
                ReadOnlySpan<byte> rawElem = utf8[elemStart..elemEnd];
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
                    plaintext = utf8[contentStart..contentEnd];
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
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt");

        DecryptedXmlResult result;
        try
        {
            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
            cancellationToken.ThrowIfCancellationRequested();

            if (xmlBytes.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
            if (xmlBytes.Length > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
            using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
                ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
                : null;
            ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

            // Stage 1: Single-pass bounded preflight with full encryption profile + target xenc:EncryptedData extraction.
            // All cryptographic failures collapse to uniform AuthenticationFailed (CXML_SEC_DECRYPTION_FAILED).
            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EncryptionDecrypt,
                KeyAgreementProvider = effective.KeyAgreementProvider,
            };
            byte[]? wrappedKeyBytes = null;
            byte[]? wireCipherBytes = null;
            byte[]? cekBuf = null;
            byte[]? plaintextPooled = null;
            byte[]? reconstructedPooled = null;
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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                var hint = new XmlEncryptedKeyHint(extraction.KeyNameHint, extraction.CertificateDerHint);
                if (!keyResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey resolvedKey) ||
                    resolvedKey.PrivateKey is null ||
                    string.IsNullOrWhiteSpace(resolvedKey.KeyId))
                {
                    if (resolvedKey.OwnsKey)
                        resolvedKey.PrivateKey?.Dispose();
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                int cekWritten;
                bool unwrapped;
                try
                {
                    if (resolvedKey.PrivateKey.KeySize < profile.MinimumRsaKeySizeBits)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL");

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
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                result = FinalizeDecryption(
                    utf8,
                    ref extraction,
                    profile,
                    limits,
                    encryptedDataSelector,
                    resolvedKey.KeyId,
                    cekBuf.AsSpan(0, expectedKeyBytes),
                    wireCipherBytes,
                    out plaintextPooled,
                    out reconstructedPooled,
                    out transferredOwnership,
                    cancellationToken);
            }
            finally
            {
                extraction.ZeroOwnedSensitiveBuffers();
                if (cekBuf is not null)
                    ZeroingArrayPool.Return(cekBuf);
                if (wrappedKeyBytes is not null)
                    CryptographicOperations.ZeroMemory(wrappedKeyBytes);
                if (wireCipherBytes is not null)
                    CryptographicOperations.ZeroMemory(wireCipherBytes);
                if (!transferredOwnership)
                {
                    if (plaintextPooled is not null)
                        ZeroingArrayPool.Return(plaintextPooled);
                    if (reconstructedPooled is not null)
                        ZeroingArrayPool.Return(reconstructedPooled);
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt",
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
                "decrypt",
                profile.Name,
                result.ContentEncryptionAlgorithmUri,
                result.SecurityTier,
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
    /// Authenticates and decrypts a bounded XML Encryption 1.1 <c>xenc:EncryptedData</c> selection protected with
    /// ECDH-ES (or opt-in X25519 via <see cref="XmlDecryptionOptions.KeyAgreementProvider"/>), HKDF-SHA256,
    /// RFC 3394 AES Key Wrap, and AES-GCM.
    /// </summary>
    public static DecryptedXmlResult Decrypt(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector encryptedDataSelector,
        IXmlKeyAgreementDecryptionKeyResolver keyAgreementKeyResolver,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedDataSelector);
        ArgumentNullException.ThrowIfNull(keyAgreementKeyResolver);

        XmlDecryptionOptions effective = options ?? new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };
        XmlEncryptionProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt");

        DecryptedXmlResult result;
        try
        {
            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
            cancellationToken.ThrowIfCancellationRequested();

            if (xmlBytes.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
            if (xmlBytes.Length > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
            using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
                ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
                : null;
            ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EncryptionDecrypt,
                KeyAgreementProvider = effective.KeyAgreementProvider,
            };
            byte[]? wrappedKeyBytes = null;
            byte[]? wireCipherBytes = null;
            byte[]? originatorPubBytes = null;
            byte[]? cekBuf = null;
            byte[]? plaintextPooled = null;
            byte[]? reconstructedPooled = null;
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
                originatorPubBytes = extraction.OriginatorPublicKeyBytes;
                extraction.WrappedKeyBytes = null;
                extraction.ContentCipherBytes = null;
                extraction.OriginatorPublicKeyBytes = null;

                if (!XmlSecurityAlgorithmUris.IsKeyAgreement(extraction.KeyManagementAlgorithm) ||
                    wireCipherBytes is null || wrappedKeyBytes is null || originatorPubBytes is null ||
                    wireCipherBytes.Length < GcmNonceBytes + GcmTagBytes)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                int expectedKeyBytes = extraction.ContentAlgorithm == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
                cekBuf = ArrayPool<byte>.Shared.Rent(Math.Max(expectedKeyBytes, 64));

                var hint = new XmlEncryptedKeyHint(extraction.KeyNameHint, extraction.CertificateDerHint);
                string recipientKeyId = UnwrapKeyAgreementCek(
                    extraction.KeyManagementAlgorithm,
                    wrappedKeyBytes,
                    originatorPubBytes,
                    extraction.OriginatorCurveOid,
                    hint,
                    keyAgreementKeyResolver,
                    effective.KeyAgreementProvider,
                    cekBuf.AsSpan(0, expectedKeyBytes),
                    profile.KeyConstraints);

                result = FinalizeDecryption(
                    utf8,
                    ref extraction,
                    profile,
                    limits,
                    encryptedDataSelector,
                    recipientKeyId,
                    cekBuf.AsSpan(0, expectedKeyBytes),
                    wireCipherBytes,
                    out plaintextPooled,
                    out reconstructedPooled,
                    out transferredOwnership,
                    cancellationToken);
            }
            finally
            {
                extraction.ZeroOwnedSensitiveBuffers();
                if (cekBuf is not null)
                    ZeroingArrayPool.Return(cekBuf);
                if (wrappedKeyBytes is not null)
                    CryptographicOperations.ZeroMemory(wrappedKeyBytes);
                if (wireCipherBytes is not null)
                    CryptographicOperations.ZeroMemory(wireCipherBytes);
                if (originatorPubBytes is not null)
                    CryptographicOperations.ZeroMemory(originatorPubBytes);
                if (!transferredOwnership)
                {
                    if (plaintextPooled is not null)
                        ZeroingArrayPool.Return(plaintextPooled);
                    if (reconstructedPooled is not null)
                        ZeroingArrayPool.Return(reconstructedPooled);
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt",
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
                "decrypt",
                profile.Name,
                result.ContentEncryptionAlgorithmUri,
                result.SecurityTier,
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
    /// Authenticates and decrypts a bounded XML Encryption 1.1 <c>xenc:EncryptedData</c> selection using an
    /// algorithm-agnostic <see cref="IXmlKeyMaterialResolver"/> and per-profile URI-keyed providers.
    /// </summary>
    public static DecryptedXmlResult Decrypt(
        ReadOnlySpan<byte> xmlBytes,
        XmlTargetSelector encryptedDataSelector,
        IXmlKeyMaterialResolver keyMaterialResolver,
        XmlDecryptionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encryptedDataSelector);
        ArgumentNullException.ThrowIfNull(keyMaterialResolver);

        XmlDecryptionOptions effective = options ?? XmlDecryptionOptions.Default;
        XmlEncryptionProfile profile = effective.Profile;
        XmlSecurityLimits limits = effective.Limits;
        long startTimestamp = Stopwatch.GetTimestamp();
        using Activity? activity = XmlSecurityTelemetry.StartActivity("xmlenc", "decrypt");

        DecryptedXmlResult result;
        try
        {
            using XmlSecurityAdmissionLease? lease = effective.AdmissionGate?.AcquireImmediate();
            cancellationToken.ThrowIfCancellationRequested();

            if (xmlBytes.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_EMPTY_INPUT");
            if (xmlBytes.Length > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            XmlDetectedEncoding detectedEncoding = XmlEncodingTranscoder.DetectEncoding(xmlBytes);
            using XmlPooledBufferWriter? transcodedUtf8 = XmlEncodingTranscoder.IsUtf16(detectedEncoding)
                ? XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(xmlBytes, detectedEncoding, limits, out _)
                : null;
            ReadOnlySpan<byte> utf8 = transcodedUtf8 is not null ? transcodedUtf8.WrittenSpan : xmlBytes;

            var extraction = new PreflightExtractionState
            {
                Mode = PreflightMode.EncryptionDecrypt,
                KeyAgreementProvider = effective.KeyAgreementProvider,
            };
            byte[]? wrappedKeyBytes = null;
            byte[]? wireCipherBytes = null;
            byte[]? originatorPubBytes = null;
            byte[]? cekBuf = null;
            byte[]? plaintextPooled = null;
            byte[]? reconstructedPooled = null;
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
                originatorPubBytes = extraction.OriginatorPublicKeyBytes;
                extraction.WrappedKeyBytes = null;
                extraction.ContentCipherBytes = null;
                extraction.OriginatorPublicKeyBytes = null;

                string contentAlgUri = extraction.ContentEncryptionUri ?? XmlSecurityAlgorithmUris.GetUri(extraction.ContentAlgorithm);
                string kmAlgUri = extraction.KeyManagementUri ?? (Enum.IsDefined(extraction.KeyManagementAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(extraction.KeyManagementAlgorithm) : string.Empty);
                IXmlContentEncryptionProvider? customContentProv = null;
                IXmlKeyManagementProvider? customKmProv = null;
                bool isCustomContent = extraction.IsCustomContentEncryption &&
                    profile.CryptoProviders.TryGetContentEncryptionProvider(contentAlgUri, out customContentProv) &&
                    customContentProv is not null;
                bool isCustomKm = extraction.IsCustomKeyManagement &&
                    profile.CryptoProviders.TryGetKeyManagementProvider(kmAlgUri, out customKmProv) &&
                    customKmProv is not null;

                int expectedKeyBytes = isCustomContent
                    ? customContentProv!.GetKeyByteLength(contentAlgUri)
                    : extraction.ContentAlgorithm == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
                if (expectedKeyBytes <= 0)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
                cekBuf = ArrayPool<byte>.Shared.Rent(Math.Max(expectedKeyBytes, 64));

                if (wireCipherBytes is null || wrappedKeyBytes is null)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                var hint = new XmlEncryptedKeyHint(extraction.KeyNameHint, extraction.CertificateDerHint);
                string recipientKeyId;
                if (isCustomKm)
                {
                    var wireData = new XmlEncryptedKeyWireData(kmAlgUri)
                    {
                        AgreementMethodUri = extraction.AgreementMethodUri,
                        KeyDerivationMethodUri = extraction.KeyDerivationMethodUri,
                        KdfDigestMethodUri = extraction.KdfDigestUri,
                        KeyWrapAlgorithmUri = extraction.KeyWrapUri,
                        OaepDigestMethodUri = extraction.OaepDigestUri,
                        MgfAlgorithmUri = extraction.MgfUri,
                        WrappedKeyBytes = wrappedKeyBytes,
                        OriginatorPublicKeyBytes = originatorPubBytes ?? ReadOnlyMemory<byte>.Empty,
                        OriginatorCurveOid = extraction.OriginatorCurveOid,
                    };
                    var kmCtx = new XmlKeyManagementContext(profile.KeyConstraints, expectedKeyBytes, contentAlgUri);
                    try
                    {
                        recipientKeyId = customKmProv!.UnwrapKey(wireData, hint, keyMaterialResolver, cekBuf.AsSpan(0, expectedKeyBytes), kmCtx);
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                }
                else if (XmlSecurityAlgorithmUris.IsKeyAgreement(extraction.KeyManagementAlgorithm))
                {
                    if (originatorPubBytes is null)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    var bridge = new KeyMaterialToEcdhResolver(keyMaterialResolver, kmAlgUri);
                    recipientKeyId = UnwrapKeyAgreementCek(
                        extraction.KeyManagementAlgorithm,
                        wrappedKeyBytes,
                        originatorPubBytes,
                        extraction.OriginatorCurveOid,
                        hint,
                        bridge,
                        effective.KeyAgreementProvider,
                        cekBuf.AsSpan(0, expectedKeyBytes),
                        profile.KeyConstraints);
                }
                else
                {
                    if (!keyMaterialResolver.TryResolveKey(hint, kmAlgUri, out XmlResolvedKeyMaterial resolved) ||
                        resolved.PrivateKeyHandle is not RSA rsaKey)
                    {
                        if (resolved.OwnsKey && resolved.PrivateKeyHandle is IDisposable d)
                            d.Dispose();
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }

                    try
                    {
                        if (rsaKey.KeySize < profile.MinimumRsaKeySizeBits)
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL");
                        if (!rsaKey.TryDecrypt(wrappedKeyBytes, cekBuf, RSAEncryptionPadding.OaepSHA256, out int cekWritten) ||
                            cekWritten != expectedKeyBytes)
                        {
                            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                        }
                        recipientKeyId = resolved.KeyId;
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
                    bool isAuthenticatedContent = customContentProv!.IsAuthenticatedEncryption(contentAlgUri);
                    plaintextPooled = ArrayPool<byte>.Shared.Rent(Math.Max(wireCipherBytes.Length, 1));
                    int plaintextLen;
                    try
                    {
                        plaintextLen = customContentProv.Decrypt(wireCipherBytes, cekBuf.AsSpan(0, expectedKeyBytes), contentAlgUri, plaintextPooled);
                    }
                    catch (CryptographicException)
                    {
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    }
                    if ((uint)plaintextLen > (uint)plaintextPooled.Length)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                    result = FinalizeDecryptedPlaintext(
                        utf8,
                        ref extraction,
                        profile,
                        limits,
                        encryptedDataSelector,
                        recipientKeyId,
                        contentAlgUri,
                        kmAlgUri,
                        plaintextPooled,
                        plaintextLen,
                        isAuthenticatedContent,
                        out reconstructedPooled,
                        out transferredOwnership,
                        cancellationToken);
                }
                else
                {
                    if (wireCipherBytes.Length < GcmNonceBytes + GcmTagBytes)
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                    result = FinalizeDecryption(
                        utf8,
                        ref extraction,
                        profile,
                        limits,
                        encryptedDataSelector,
                        recipientKeyId,
                        cekBuf.AsSpan(0, expectedKeyBytes),
                        wireCipherBytes,
                        out plaintextPooled,
                        out reconstructedPooled,
                        out transferredOwnership,
                        cancellationToken);
                }
            }
            finally
            {
                extraction.ZeroOwnedSensitiveBuffers();
                if (cekBuf is not null)
                    ZeroingArrayPool.Return(cekBuf);
                if (wrappedKeyBytes is not null)
                    CryptographicOperations.ZeroMemory(wrappedKeyBytes);
                if (wireCipherBytes is not null)
                    CryptographicOperations.ZeroMemory(wireCipherBytes);
                if (originatorPubBytes is not null)
                    CryptographicOperations.ZeroMemory(originatorPubBytes);
                if (!transferredOwnership)
                {
                    if (plaintextPooled is not null)
                        ZeroingArrayPool.Return(plaintextPooled);
                    if (reconstructedPooled is not null)
                        ZeroingArrayPool.Return(reconstructedPooled);
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            XmlSecurityTelemetry.RecordFailure(
                activity,
                "xmlenc",
                "decrypt",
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
                "decrypt",
                profile.Name,
                result.ContentEncryptionAlgorithmUri,
                result.SecurityTier,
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

    private sealed class KeyMaterialToEcdhResolver(IXmlKeyMaterialResolver inner, string algorithmUri) : IXmlKeyAgreementDecryptionKeyResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedKeyAgreementKey resolvedKey)
        {
            if (inner.TryResolveKey(hint, algorithmUri, out XmlResolvedKeyMaterial mat))
            {
                if (mat.PrivateKeyHandle is ECDiffieHellman ecdh)
                {
                    resolvedKey = new XmlResolvedKeyAgreementKey(mat.KeyId, ecdh, mat.OwnsKey);
                    return true;
                }
                if (mat.OwnsKey && mat.PrivateKeyHandle is IDisposable d)
                    d.Dispose();
            }
            resolvedKey = default;
            return false;
        }
    }

    private static DecryptedXmlResult FinalizeDecryption(
        ReadOnlySpan<byte> utf8,
        ref PreflightExtractionState extraction,
        XmlEncryptionProfile profile,
        XmlSecurityLimits limits,
        XmlTargetSelector encryptedDataSelector,
        string recipientKeyId,
        Span<byte> cek,
        byte[] wireCipherBytes,
        out byte[]? plaintextPooled,
        out byte[]? reconstructedPooled,
        out bool transferredOwnership,
        CancellationToken cancellationToken)
    {
        plaintextPooled = null;
        reconstructedPooled = null;
        transferredOwnership = false;

        int plaintextLen = wireCipherBytes.Length - GcmNonceBytes - GcmTagBytes;
        if (plaintextLen > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        plaintextPooled = ArrayPool<byte>.Shared.Rent(Math.Max(plaintextLen, 1));
        ReadOnlySpan<byte> nonce = wireCipherBytes.AsSpan(0, GcmNonceBytes);
        ReadOnlySpan<byte> cipherText = wireCipherBytes.AsSpan(GcmNonceBytes, plaintextLen);
        ReadOnlySpan<byte> tag = wireCipherBytes.AsSpan(GcmNonceBytes + plaintextLen, GcmTagBytes);

        try
        {
            using var gcm = new AesGcm(cek, GcmTagBytes);
            gcm.Decrypt(nonce, cipherText, tag, plaintextPooled.AsSpan(0, plaintextLen));
        }
        catch (CryptographicException)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
        }

        // Stage 2: Authenticated! Now perform bounded post-decryption XML validation BEFORE releasing plaintext.
        ValidateDecryptedXmlPostAuth(
            plaintextPooled.AsSpan(0, plaintextLen),
            extraction.EncryptionMode,
            extraction.ResolvedEncDataDepth,
            extraction.EncDataStart,
            extraction.ContainerNamespaces ?? [],
            limits,
            cancellationToken);

        // Stage 3: Reconstruct outer document into an owned pooled buffer without mutating caller input.
        int prefixLen = extraction.EncDataStart;
        int suffixStart = extraction.EncDataEnd;
        int suffixLen = utf8.Length - suffixStart;
        int reconstructedLen = checked(prefixLen + plaintextLen + suffixLen);
        if (reconstructedLen > limits.MaxInputBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

        reconstructedPooled = ArrayPool<byte>.Shared.Rent(Math.Max(reconstructedLen, 1));
        utf8[..prefixLen].CopyTo(reconstructedPooled);
        plaintextPooled.AsSpan(0, plaintextLen).CopyTo(reconstructedPooled.AsSpan(prefixLen));
        utf8[suffixStart..].CopyTo(reconstructedPooled.AsSpan(prefixLen + plaintextLen));

        string contentAlgUri = extraction.ContentEncryptionUri ?? XmlSecurityAlgorithmUris.GetUri(extraction.ContentAlgorithm);
        string kmAlgUri = extraction.KeyManagementUri ?? (Enum.IsDefined(extraction.KeyManagementAlgorithm) ? XmlSecurityAlgorithmUris.GetUri(extraction.KeyManagementAlgorithm) : string.Empty);
        XmlAlgorithmSecurityTier tier = ResolveEncryptionTelemetryTier(profile, contentAlgUri, kmAlgUri);

        var result = new DecryptedXmlResult(
            extraction.EncryptionMode,
            profile.Name,
            extraction.ContentAlgorithm,
            extraction.KeyManagementAlgorithm,
            recipientKeyId,
            plaintextPooled,
            plaintextLen,
            reconstructedPooled,
            reconstructedLen,
            wasWholeDocument: encryptedDataSelector.IsWholeDocument && extraction.EncryptionMode == XmlEncryptionMode.Element,
            contentAlgUri,
            kmAlgUri,
            tier);

        transferredOwnership = true;
        return result;
    }

    private static DecryptedXmlResult FinalizeDecryptedPlaintext(
        ReadOnlySpan<byte> utf8,
        ref PreflightExtractionState extraction,
        XmlEncryptionProfile profile,
        XmlSecurityLimits limits,
        XmlTargetSelector encryptedDataSelector,
        string recipientKeyId,
        string contentAlgUri,
        string kmAlgUri,
        byte[] plaintextPooled,
        int plaintextLen,
        bool isAuthenticatedContent,
        out byte[]? reconstructedPooled,
        out bool transferredOwnership,
        CancellationToken cancellationToken)
    {
        reconstructedPooled = null;
        transferredOwnership = false;

        if ((uint)plaintextLen > (uint)plaintextPooled.Length)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        int reconstructedLen;
        try
        {
            if (plaintextLen > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            ValidateDecryptedXmlPostAuth(
                plaintextPooled.AsSpan(0, plaintextLen),
                extraction.EncryptionMode,
                extraction.ResolvedEncDataDepth,
                extraction.EncDataStart,
                extraction.ContainerNamespaces ?? [],
                limits,
                cancellationToken);

            int prefixLen = extraction.EncDataStart;
            int suffixStart = extraction.EncDataEnd;
            int suffixLen = utf8.Length - suffixStart;
            reconstructedLen = checked(prefixLen + plaintextLen + suffixLen);
            if (reconstructedLen > limits.MaxInputBytes)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_INPUT_BYTES");

            reconstructedPooled = ArrayPool<byte>.Shared.Rent(Math.Max(reconstructedLen, 1));
            utf8[..prefixLen].CopyTo(reconstructedPooled);
            plaintextPooled.AsSpan(0, plaintextLen).CopyTo(reconstructedPooled.AsSpan(prefixLen));
            utf8[suffixStart..].CopyTo(reconstructedPooled.AsSpan(prefixLen + plaintextLen));
        }
        catch (Exception ex) when (!isAuthenticatedContent && ex is not OperationCanceledException)
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
        }

        XmlAlgorithmSecurityTier tier = ResolveEncryptionTelemetryTier(profile, contentAlgUri, kmAlgUri);
        var result = new DecryptedXmlResult(
            extraction.EncryptionMode,
            profile.Name,
            extraction.ContentAlgorithm,
            extraction.KeyManagementAlgorithm,
            recipientKeyId,
            plaintextPooled,
            plaintextLen,
            reconstructedPooled,
            reconstructedLen,
            wasWholeDocument: encryptedDataSelector.IsWholeDocument && extraction.EncryptionMode == XmlEncryptionMode.Element,
            contentAlgUri,
            kmAlgUri,
            tier);
        transferredOwnership = true;
        return result;
    }

    internal static XmlAlgorithmSecurityTier ResolveEncryptionTelemetryTier(
        XmlEncryptionProfile profile,
        string contentAlgUri,
        string kmAlgUri)
    {
        XmlAlgorithmSecurityTier contentTier = profile.CryptoProviders.TryGetDescriptor(contentAlgUri, out XmlAlgorithmUri cd)
            ? cd.SecurityTier
            : XmlSecurityAlgorithmUris.GetSecurityTier(contentAlgUri);
        XmlAlgorithmSecurityTier kmTier = profile.CryptoProviders.TryGetDescriptor(kmAlgUri, out XmlAlgorithmUri kd)
            ? kd.SecurityTier
            : XmlSecurityAlgorithmUris.GetSecurityTier(kmAlgUri);
        // AES-256-GCM provides 128-bit post-quantum symmetric security (Grover); preserve the asymmetric PQ/Hybrid tier when paired with it.
        if (kmTier is XmlAlgorithmSecurityTier.PostQuantum or XmlAlgorithmSecurityTier.Hybrid &&
            string.Equals(contentAlgUri, XmlSecurityAlgorithmUris.Aes256Gcm, StringComparison.Ordinal))
        {
            return kmTier;
        }
        return contentTier >= kmTier ? contentTier : kmTier;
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
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");
        if (mode == XmlEncryptionMode.Content && !profile.AllowContentReplacement)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_SEC_ENC_TYPE_DISALLOWED");

        string contentUri = options.ResolveContentEncryptionAlgorithmUri();
        if (!profile.IsContentEncryptionAlgorithmUriAllowed(contentUri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
        if (profile.CryptoProviders.TryGetContentEncryptionProvider(contentUri, out IXmlContentEncryptionProvider? customEnc) &&
            customEnc is not null)
        {
            if (!customEnc.IsSupportedOnCurrentPlatform(contentUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_CONTENT_ENC");
        }
        else if (XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(contentUri, out XmlContentEncryptionAlgorithm contentAlg))
        {
            XmlCryptoProviderCapabilities.EnsureSupported(contentAlg);
        }
        else
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
        }

        string kmUri = options.ResolveKeyManagementAlgorithmUri();
        if (profile.CryptoProviders.TryGetKeyManagementProvider(kmUri, out IXmlKeyManagementProvider? customKm) &&
            customKm is not null)
        {
            if (!profile.IsKeyManagementAlgorithmUriAllowed(kmUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
            if (!customKm.IsSupportedOnCurrentPlatform(kmUri))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
            return;
        }

        XmlKeyManagementAlgorithm kmAlg = options.ResolveKeyManagementAlgorithm();
        if (!string.Equals(XmlSecurityAlgorithmUris.GetUri(kmAlg), kmUri, StringComparison.Ordinal))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
        if (XmlSecurityAlgorithmUris.IsKeyAgreement(kmAlg))
        {
            string kwUri = XmlSecurityAlgorithmUris.GetKeyWrapUri(kmAlg);
            string agreeUri = XmlSecurityAlgorithmUris.GetUri(kmAlg);
            string kdfDigestUri = XmlSecurityAlgorithmUris.GetKeyAgreementHkdfDigestUri(kmAlg);
            if (!profile.IsKeyAgreementAlgorithmAllowed(agreeUri, XmlSecurityAlgorithmUris.Hkdf, kdfDigestUri, kwUri, out kmAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
            if (options.KeyAgreementProvider is null || !options.KeyAgreementProvider.Supports(kmAlg))
                XmlCryptoProviderCapabilities.EnsureSupported(kmAlg);
        }
        else
        {
            string builtInKmUri = XmlSecurityAlgorithmUris.GetUri(kmAlg);
            if (!profile.IsKeyManagementAlgorithmAllowed(builtInKmUri, XmlSecurityAlgorithmUris.Sha256, XmlSecurityAlgorithmUris.Mgf1Sha256, out kmAlg))
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
            XmlCryptoProviderCapabilities.EnsureSupported(kmAlg);
        }
    }

    internal static (byte[] WrappedKey, byte[]? OriginatorPublicKey, string? OriginatorCurveOid) WrapCek(
        ReadOnlySpan<byte> cek,
        XmlKeyManagementAlgorithm keyMgmtAlg,
        XmlEncryptionRecipient recipient,
        XmlEncryptionProfile profile,
        IXmlKeyAgreementProvider? keyAgreementProvider)
    {
        if (!XmlSecurityAlgorithmUris.IsKeyAgreement(keyMgmtAlg))
        {
            RSA recipientRsa = recipient.AcquirePublicRsaHandle(out bool shouldDisposeKey);
            try
            {
                if (recipientRsa.KeySize < profile.MinimumRsaKeySizeBits)
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_SIZE_TOO_SMALL");
                return (recipientRsa.Encrypt(cek, RSAEncryptionPadding.OaepSHA256), null, null);
            }
            catch (CryptographicException ex)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_KEY_WRAP_FAILED", ex);
            }
            finally
            {
                if (shouldDisposeKey)
                    recipientRsa.Dispose();
            }
        }

        byte[]? sharedSecret = null;
        byte[]? originatorPub = null;
        string curveOid;
        int kekBytes = XmlSecurityAlgorithmUris.GetKeyWrapKekBytes(keyMgmtAlg);
        StackBuffer32<byte> kekStorage = default;
        Span<byte> kek = kekStorage.AsSpan();
        Span<byte> kekSlice = kek[..kekBytes];
        try
        {
            if (keyAgreementProvider is not null && keyAgreementProvider.Supports(keyMgmtAlg))
            {
                (sharedSecret, originatorPub, curveOid) = keyAgreementProvider.DeriveSenderSecret(keyMgmtAlg, recipient);
            }
            else if (keyMgmtAlg is XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap)
            {
                ECDiffieHellman recipientEcdh = recipient.AcquirePublicEcdhHandle(out bool shouldDisposeKey);
                try
                {
                    ECParameters recParams = recipientEcdh.ExportParameters(includePrivateParameters: false);
                    curveOid = ValidateAndNormalizeNistCurveOid(recParams.Curve, profile.KeyConstraints);
                    using ECDiffieHellman ephemeral = ECDiffieHellman.Create(recParams.Curve);
                    originatorPub = ExportUncompressedEcPoint(ephemeral.ExportParameters(includePrivateParameters: false));
                    sharedSecret = ephemeral.DeriveRawSecretAgreement(recipientEcdh.PublicKey);
                }
                catch (CryptographicException ex)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_KEY_WRAP_FAILED", ex);
                }
                finally
                {
                    if (shouldDisposeKey)
                        recipientEcdh.Dispose();
                }
            }
            else
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
            }

            ReadOnlySpan<byte> info = Encoding.UTF8.GetBytes(XmlSecurityAlgorithmUris.GetKeyWrapUri(keyMgmtAlg));
            HashAlgorithmName hkdfHash = XmlSecurityAlgorithmUris.GetKeyAgreementHkdfHashAlgorithmName(keyMgmtAlg);
            HKDF.DeriveKey(hkdfHash, sharedSecret, kekSlice, salt: default, info: info);
            byte[] wrapped = AesKeyWrap.Wrap(kekSlice, cek);
            return (wrapped, originatorPub, curveOid);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            if (sharedSecret is not null)
                CryptographicOperations.ZeroMemory(sharedSecret);
        }
    }

    internal static string UnwrapKeyAgreementCek(
        XmlKeyManagementAlgorithm keyMgmtAlg,
        ReadOnlySpan<byte> wrappedKey,
        ReadOnlySpan<byte> originatorPublicKey,
        string? originatorCurveOid,
        XmlEncryptedKeyHint hint,
        IXmlKeyAgreementDecryptionKeyResolver keyResolver,
        IXmlKeyAgreementProvider? keyAgreementProvider,
        Span<byte> cekDestination,
        XmlKeyConstraintPolicy? keyConstraints = null)
    {
        byte[]? sharedSecret = null;
        int kekBytes = XmlSecurityAlgorithmUris.GetKeyWrapKekBytes(keyMgmtAlg);
        StackBuffer32<byte> kekStorage = default;
        Span<byte> kek = kekStorage.AsSpan();
        Span<byte> kekSlice = kek[..kekBytes];
        XmlKeyConstraintPolicy effectiveConstraints = keyConstraints ?? XmlKeyConstraintPolicy.Default;
        string keyId;
        try
        {
            if (keyAgreementProvider is not null && keyAgreementProvider.Supports(keyMgmtAlg))
            {
                try
                {
                    sharedSecret = keyAgreementProvider.DeriveRecipientSecret(keyMgmtAlg, originatorPublicKey, originatorCurveOid, hint);
                    keyId = "custom-key-agreement";
                }
                catch (CryptographicException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }
            }
            else if (keyMgmtAlg is XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap
                or XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap)
            {
                if (!effectiveConstraints.IsEcCurveAllowed(originatorCurveOid))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH");

                if (!keyResolver.TryResolveKey(hint, out XmlResolvedKeyAgreementKey resolvedKey) ||
                    resolvedKey.PrivateKey is null ||
                    string.IsNullOrWhiteSpace(resolvedKey.KeyId))
                {
                    if (resolvedKey.OwnsKey)
                        resolvedKey.PrivateKey?.Dispose();
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }

                keyId = resolvedKey.KeyId;
                try
                {
                    ECCurve curve = ResolveNistCurveFromOid(originatorCurveOid);
                    ECParameters recipientParams = resolvedKey.PrivateKey.ExportParameters(includePrivateParameters: false);
                    string recipientCurveOid = ValidateAndNormalizeNistCurveOid(recipientParams.Curve, effectiveConstraints);
                    if (!string.Equals(recipientCurveOid, originatorCurveOid, StringComparison.Ordinal))
                        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

                    ECParameters origParams = ImportUncompressedEcPoint(curve, originatorPublicKey);
                    using ECDiffieHellman origPub = ECDiffieHellman.Create(origParams);
                    sharedSecret = resolvedKey.PrivateKey.DeriveRawSecretAgreement(origPub.PublicKey);
                }
                catch (XmlSecurityException ex) when (ex.FailureKind == XmlSecurityFailureKind.UnsupportedAlgorithm)
                {
                    throw;
                }
                catch (Exception ex) when (ex is CryptographicException or XmlSecurityException or ArgumentException)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }
                finally
                {
                    if (resolvedKey.OwnsKey)
                        resolvedKey.PrivateKey.Dispose();
                }
            }
            else
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedProvider, "CXML_SEC_UNSUPPORTED_PROVIDER_KEYMGMT");
            }

            ReadOnlySpan<byte> info = Encoding.UTF8.GetBytes(XmlSecurityAlgorithmUris.GetKeyWrapUri(keyMgmtAlg));
            HashAlgorithmName hkdfHash = XmlSecurityAlgorithmUris.GetKeyAgreementHkdfHashAlgorithmName(keyMgmtAlg);
            try
            {
                HKDF.DeriveKey(hkdfHash, sharedSecret, kekSlice, salt: default, info: info);
                if (!AesKeyWrap.TryUnwrap(kekSlice, wrappedKey, cekDestination, out int unwrappedLen) ||
                    unwrappedLen != cekDestination.Length)
                {
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
                }
            }
            catch (CryptographicException)
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
            }
            return keyId;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            if (sharedSecret is not null)
                CryptographicOperations.ZeroMemory(sharedSecret);
        }
    }

    internal static void WriteEncryptedKeyElement(
        Utf8XmlWriter writer,
        XmlKeyManagementAlgorithm keyMgmtAlg,
        XmlEncryptionRecipient recipient,
        bool includeRecipientCertificate,
        ReadOnlySpan<byte> wrappedKey,
        ReadOnlySpan<byte> originatorPublicKey,
        string? originatorCurveOid)
    {
        bool emitCert = includeRecipientCertificate && recipient.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(recipient.KeyName);

        writer.StartElement("xenc:EncryptedKey");

        if (XmlSecurityAlgorithmUris.IsKeyAgreement(keyMgmtAlg))
        {
            writer.StartElement("xenc:EncryptionMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetKeyWrapUri(keyMgmtAlg));
            writer.EndElement();

            writer.StartElement("ds:KeyInfo");
            writer.StartElement("xenc:AgreementMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetUri(keyMgmtAlg));

            writer.StartElement("xenc11:KeyDerivationMethod");
            writer.Attribute("xmlns:xenc11", XmlSecurityAlgorithmUris.XmlEnc11Namespace);
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.Hkdf);
            writer.StartElement("ds:DigestMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.GetKeyAgreementHkdfDigestUri(keyMgmtAlg));
            writer.EndElement();
            writer.EndElement();

            writer.StartElement("xenc:OriginatorKeyInfo");
            writer.StartElement("ds:KeyValue");
            writer.StartElement("dsig11:ECKeyValue");
            writer.Attribute("xmlns:dsig11", XmlSecurityAlgorithmUris.XmlDsig11Namespace);
            writer.StartElement("dsig11:NamedCurve");
            writer.Attribute("URI", "urn:oid:" + originatorCurveOid);
            writer.EndElement();
            writer.StartElement("dsig11:PublicKey");
            writer.Base64Value(originatorPublicKey);
            writer.EndElement();
            writer.EndElement();
            writer.EndElement();
            writer.EndElement();

            if (emitCert || emitKeyName)
            {
                writer.StartElement("xenc:RecipientKeyInfo");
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

            writer.EndElement(); // xenc:AgreementMethod
            writer.EndElement(); // ds:KeyInfo
        }
        else
        {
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
        }

        writer.StartElement("xenc:CipherData");
        writer.StartElement("xenc:CipherValue");
        writer.Base64Value(wrappedKey);
        writer.EndElement();
        writer.EndElement();

        writer.EndElement(); // xenc:EncryptedKey
    }

    private static string ValidateAndNormalizeNistCurveOid(ECCurve curve, XmlKeyConstraintPolicy keyConstraints)
    {
        if (!curve.IsNamed || curve.Oid?.Value is null)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH");

        string oid = curve.Oid.Value;
        if (!keyConstraints.IsEcCurveAllowed(oid))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_KEY_CURVE_MISMATCH");
        return oid;
    }

    private static ECCurve ResolveNistCurveFromOid(string? oid)
    {
        if (string.Equals(oid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal))
            return ECCurve.NamedCurves.nistP256;
        if (string.Equals(oid, ECCurve.NamedCurves.nistP384.Oid.Value, StringComparison.Ordinal))
            return ECCurve.NamedCurves.nistP384;
        if (string.Equals(oid, ECCurve.NamedCurves.nistP521.Oid.Value, StringComparison.Ordinal))
            return ECCurve.NamedCurves.nistP521;
        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
    }

    private static int GetCoordLength(ECCurve curve)
    {
        string oid = curve.Oid?.Value ?? string.Empty;
        if (string.Equals(oid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal)) return 32;
        if (string.Equals(oid, ECCurve.NamedCurves.nistP384.Oid.Value, StringComparison.Ordinal)) return 48;
        if (string.Equals(oid, ECCurve.NamedCurves.nistP521.Oid.Value, StringComparison.Ordinal)) return 66;
        throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");
    }

    private static byte[] ExportUncompressedEcPoint(ECParameters parameters)
    {
        byte[] x = parameters.Q.X ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY");
        byte[] y = parameters.Q.Y ?? throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY");
        byte[] point = new byte[1 + x.Length + y.Length];
        point[0] = 0x04;
        x.CopyTo(point, 1);
        y.CopyTo(point, 1 + x.Length);
        return point;
    }

    private static ECParameters ImportUncompressedEcPoint(ECCurve curve, ReadOnlySpan<byte> point)
    {
        int coordLen = GetCoordLength(curve);
        if (point.Length != 1 + (2 * coordLen) || point[0] != 0x04)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_SEC_DECRYPTION_FAILED");

        return new ECParameters
        {
            Curve = curve,
            Q = new ECPoint
            {
                X = point.Slice(1, coordLen).ToArray(),
                Y = point.Slice(1 + coordLen, coordLen).ToArray(),
            },
        };
    }

    private static byte[] EncryptPlaintextToXmlEnc11(
        ReadOnlySpan<byte> plaintext,
        XmlEncryptionMode mode,
        XmlEncryptionRecipient recipient,
        XmlEncryptionOptions options,
        string? encryptedDataId)
    {
        XmlKeyManagementAlgorithm keyMgmtAlg = options.ResolveKeyManagementAlgorithm();
        string contentAlgUri = options.ResolveContentEncryptionAlgorithmUri();
        string kmAlgUri = options.ResolveKeyManagementAlgorithmUri();

        options.Profile.CryptoProviders.TryGetContentEncryptionProvider(contentAlgUri, out IXmlContentEncryptionProvider? customEnc);
        options.Profile.CryptoProviders.TryGetKeyManagementProvider(kmAlgUri, out IXmlKeyManagementProvider? customKm);

        int keyBytes;
        if (customEnc is not null)
        {
            keyBytes = customEnc.GetKeyByteLength(contentAlgUri);
            if (keyBytes <= 0)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
        }
        else if (XmlSecurityAlgorithmUris.TryParseContentEncryptionAlgorithm(contentAlgUri, out XmlContentEncryptionAlgorithm contentAlg))
        {
            keyBytes = contentAlg == XmlContentEncryptionAlgorithm.Aes256Gcm ? 32 : 16;
        }
        else
        {
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_ENC_ALG");
        }

        if (customKm is null && !string.Equals(XmlSecurityAlgorithmUris.GetUri(keyMgmtAlg), kmAlgUri, StringComparison.Ordinal))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "CXML_SEC_UNSUPPORTED_KEYMGMT_ALG");
        if (plaintext.Length > options.Limits.MaxDecodedBase64Bytes - (GcmNonceBytes + GcmTagBytes))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_BASE64_BYTES");

        byte[] cek = ArrayPool<byte>.Shared.Rent(keyBytes);
        byte[]? rentedWireCipher = null;
        byte[]? customCipherBytes = null;
        int wireCipherLen;
        byte[]? wrappedKey = null;
        byte[]? originatorPub = null;
        string? originatorCurveOid = null;

        try
        {
            RandomNumberGenerator.Fill(cek.AsSpan(0, keyBytes));
            ReadOnlySpan<byte> wireCipherSpan;
            if (customEnc is not null)
            {
                customCipherBytes = customEnc.Encrypt(plaintext, cek.AsSpan(0, keyBytes), contentAlgUri);
                wireCipherSpan = customCipherBytes;
                wireCipherLen = customCipherBytes.Length;
            }
            else
            {
                wireCipherLen = GcmNonceBytes + plaintext.Length + GcmTagBytes;
                rentedWireCipher = ArrayPool<byte>.Shared.Rent(wireCipherLen);
                Span<byte> nonce = rentedWireCipher.AsSpan(0, GcmNonceBytes);
                RandomNumberGenerator.Fill(nonce);

                using var gcm = new AesGcm(cek.AsSpan(0, keyBytes), GcmTagBytes);
                gcm.Encrypt(
                    nonce,
                    plaintext,
                    rentedWireCipher.AsSpan(GcmNonceBytes, plaintext.Length),
                    rentedWireCipher.AsSpan(GcmNonceBytes + plaintext.Length, GcmTagBytes));
                wireCipherSpan = rentedWireCipher.AsSpan(0, wireCipherLen);
            }

            XmlWrappedKeyResult? customWrapped = null;
            if (customKm is not null)
            {
                var kmCtx = new XmlKeyManagementContext(options.Profile.KeyConstraints, keyBytes, contentAlgUri);
                customWrapped = customKm.WrapKey(cek.AsSpan(0, keyBytes), kmAlgUri, recipient, kmCtx);
                wrappedKey = customWrapped.WrappedKeyBytes.ToArray();
            }
            else
            {
                (wrappedKey, originatorPub, originatorCurveOid) = WrapCek(
                    cek.AsSpan(0, keyBytes),
                    keyMgmtAlg,
                    recipient,
                    options.Profile,
                    options.KeyAgreementProvider);
            }

            // Clear CEK immediately after wrapping.
            CryptographicOperations.ZeroMemory(cek.AsSpan(0, keyBytes));

            string typeUri = mode == XmlEncryptionMode.Element ? XmlEncElementType : XmlEncContentType;

            if (!string.IsNullOrWhiteSpace(recipient.KeyName) && !XmlName.IsValidXmlChars(recipient.KeyName))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_INVALID_KEY_NAME");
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
                if (customWrapped is not null)
                {
                    WriteCustomEncryptedKeyElement(writer, customWrapped, recipient, options.IncludeRecipientCertificate);
                }
                else
                {
                    WriteEncryptedKeyElement(
                        writer,
                        keyMgmtAlg,
                        recipient,
                        options.IncludeRecipientCertificate,
                        wrappedKey,
                        originatorPub,
                        originatorCurveOid);
                }
                writer.EndElement(); // ds:KeyInfo

                writer.StartElement("xenc:CipherData");
                writer.StartElement("xenc:CipherValue");
                writer.Base64Value(wireCipherSpan);
                writer.EndElement();
                writer.EndElement();

                writer.EndElement(); // xenc:EncryptedData
                writer.Complete();
            }

            return sink.ToArray();
        }
        finally
        {
            ZeroingArrayPool.Return(cek);
            if (rentedWireCipher is not null)
                ZeroingArrayPool.Return(rentedWireCipher);
            if (customCipherBytes is not null)
                CryptographicOperations.ZeroMemory(customCipherBytes);
            if (wrappedKey is not null)
                CryptographicOperations.ZeroMemory(wrappedKey);
            if (originatorPub is not null)
                CryptographicOperations.ZeroMemory(originatorPub);
        }
    }

    internal static void WriteCustomEncryptedKeyElement(
        Utf8XmlWriter writer,
        XmlWrappedKeyResult wrapped,
        XmlEncryptionRecipient recipient,
        bool includeRecipientCertificate)
    {
        bool emitCert = includeRecipientCertificate && recipient.Certificate is not null;
        bool emitKeyName = !string.IsNullOrWhiteSpace(recipient.KeyName);

        writer.StartElement("xenc:EncryptedKey");
        writer.StartElement("xenc:EncryptionMethod");
        writer.Attribute("Algorithm", wrapped.EncryptionMethodUri);
        if (wrapped.OaepDigestMethodUri is not null)
        {
            writer.StartElement("ds:DigestMethod");
            writer.Attribute("Algorithm", wrapped.OaepDigestMethodUri);
            writer.EndElement();
        }
        if (wrapped.MgfAlgorithmUri is not null)
        {
            writer.StartElement("xenc11:MGF");
            writer.Attribute("xmlns:xenc11", XmlSecurityAlgorithmUris.XmlEnc11Namespace);
            writer.Attribute("Algorithm", wrapped.MgfAlgorithmUri);
            writer.EndElement();
        }
        if (wrapped.KeyManagementMode == XmlKeyManagementMode.KeyEncapsulation &&
            wrapped.KeyDerivationMethodUri is not null &&
            wrapped.KdfDigestMethodUri is not null)
        {
            writer.StartElement("xenc11:KeyDerivationMethod");
            writer.Attribute("xmlns:xenc11", XmlSecurityAlgorithmUris.XmlEnc11Namespace);
            writer.Attribute("Algorithm", wrapped.KeyDerivationMethodUri);
            writer.StartElement("ds:DigestMethod");
            writer.Attribute("Algorithm", wrapped.KdfDigestMethodUri);
            writer.EndElement();
            writer.EndElement();
        }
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
        if (wrapped.KeyManagementMode == XmlKeyManagementMode.KeyEncapsulation && !wrapped.KemCiphertextBytes.IsEmpty)
        {
            int totalLen = checked(wrapped.KemCiphertextBytes.Length + wrapped.WrappedKeyBytes.Length);
            byte[] combined = ArrayPool<byte>.Shared.Rent(totalLen);
            try
            {
                wrapped.KemCiphertextBytes.Span.CopyTo(combined);
                wrapped.WrappedKeyBytes.Span.CopyTo(combined.AsSpan(wrapped.KemCiphertextBytes.Length));
                writer.Base64Value(combined.AsSpan(0, totalLen));
            }
            finally
            {
                ZeroingArrayPool.Return(combined);
            }
        }
        else
        {
            writer.Base64Value(wrapped.WrappedKeyBytes.Span);
        }
        writer.EndElement();
        writer.EndElement();
        writer.EndElement();
    }

    private static void ValidateDecryptedXmlPostAuth(
        ReadOnlySpan<byte> plaintextUtf8,
        XmlEncryptionMode mode,
        int encDataDepth,
        int encDataStart,
        (byte[] Prefix, byte[] Uri)[] containerNamespaces,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        int baseDepth = Math.Max(0, encDataDepth - 1);
        int remainingMaxDepth = limits.MaxDepth - baseDepth;
        if (remainingMaxDepth <= 0)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DEPTH");

        XmlSecurityLimits innerLimits = baseDepth == 0 ? limits : limits with { MaxDepth = remainingMaxDepth };

        if (mode == XmlEncryptionMode.Element)
        {
            if (plaintextUtf8.IsEmpty)
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_DECRYPTED_XML");

            if ((encDataDepth > 1 || encDataStart > 0) &&
                (plaintextUtf8.StartsWith("\xEF\xBB\xBF"u8) || StartsWithXmlDeclarationAfterWhitespace(plaintextUtf8)))
            {
                throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_DECRYPTED_XML");
            }

            XmlSecurityPreflightResult innerRes = XmlSecurityPreflight.AnalyzeCore(
                plaintextUtf8,
                XmlTargetSelector.WholeDocument,
                signatureProfile: null,
                encryptionProfile: null,
                innerLimits,
                requireTargetReferenceMatch: false,
                cancellationToken);

            if (encDataDepth > 1)
            {
                ReadOnlySpan<byte> prolog = plaintextUtf8[..innerRes.TargetStartOffset];
                ReadOnlySpan<byte> epilog = plaintextUtf8[(innerRes.TargetStartOffset + innerRes.TargetLength)..];
                if (!XmlWhitespace.IsAllXmlWhitespace(prolog) || !XmlWhitespace.IsAllXmlWhitespace(epilog))
                    throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_DECRYPTED_XML");
            }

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
            innerLimits,
            requireTargetReferenceMatch: false,
            ref fragExtraction,
            cancellationToken);
    }

    private static bool StartsWithXmlDeclarationAfterWhitespace(ReadOnlySpan<byte> utf8)
    {
        int nonWs = utf8.IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues);
        if (nonWs < 0)
            return false;

        ReadOnlySpan<byte> trimmed = utf8[nonWs..];
        if (trimmed.Length < 5 || trimmed[0] != (byte)'<' || trimmed[1] != (byte)'?')
            return false;
        if (!Ascii.EqualsIgnoreCase(trimmed.Slice(2, 3), "xml"u8))
            return false;

        return trimmed.Length == 5 ||
            trimmed[5] == (byte)'?' ||
            XmlWhitespace.Utf8SearchValues.Contains(trimmed[5]);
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
        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
    }

    private static int FindCloseTagStartBracket(ReadOnlySpan<byte> utf8, int contentStart, int elemEnd)
    {
        int rel = utf8[contentStart..elemEnd].LastIndexOf((byte)'<');
        if (rel >= 0)
            return contentStart + rel;
        throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");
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
