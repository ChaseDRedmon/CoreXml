using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Mtom;
using CoreXml.Internal;

namespace CoreXml.As4;

/// <summary>Options controlling fail-closed AS4 message validation, decryption, decompression, and replay checking.</summary>
public sealed class As4ValidationOptions
{
    /// <summary>Gets or initializes the processing mode defining expected bindings, security requirements, and limits.</summary>
    public required As4PMode PMode { get; init; }

    /// <summary>Gets or initializes the signer trust policy (required when <see cref="As4PMode.RequireSignature"/> is <see langword="true"/>).</summary>
    public IXmlSignerTrustPolicy? TrustPolicy { get; init; }

    /// <summary>Gets or initializes the RSA decryption key resolver (used for RSA-OAEP-SHA256 attachment decryption).</summary>
    public IXmlDecryptionKeyResolver? RsaDecryptionKeyResolver { get; init; }

    /// <summary>Gets or initializes the key agreement decryption key resolver (used for ECDH-ES / X25519 attachment decryption).</summary>
    public IXmlKeyAgreementDecryptionKeyResolver? KeyAgreementDecryptionKeyResolver { get; init; }

    /// <summary>Gets or initializes an optional algorithm-agnostic key material resolver (used for post-quantum ML-KEM or custom key management providers).</summary>
    public IXmlKeyMaterialResolver? KeyMaterialResolver { get; init; }

    /// <summary>
    /// Gets or initializes a bounded replay cache invoked only after signature verification succeeds.
    /// Defaults to a new <see cref="BoundedAs4ReplayCache"/> so standalone options fail closed by default.
    /// </summary>
    public IAs4ReplayCache? ReplayCache { get; init; } = new BoundedAs4ReplayCache();

    /// <summary>Gets or initializes the clock used to validate <c>wsu:Timestamp</c>. Defaults to <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Gets or initializes an optional custom signature provider (for example, Ed25519).</summary>
    public IXmlCustomSignatureProvider? CustomSignatureProvider { get; init; }

    /// <summary>Gets or initializes an optional custom key agreement provider (for example, X25519).</summary>
    public IXmlKeyAgreementProvider? KeyAgreementProvider { get; init; }

    /// <summary>Gets or initializes an optional privacy-safe audit callback invoked for every validation outcome.</summary>
    public Action<XmlSecurityAuditEvent>? AuditCallback { get; init; }
}

/// <summary>
/// Owned, disposable result of <see cref="As4MessageValidator.ValidateAsync"/>.
/// Returned only after ALL MIME, P-Mode, decryption, GZip decompression, signature, digest, timestamp,
/// and replay checks pass (strict holdback). Disposing releases memory and deletes any spill files.
/// </summary>
public sealed class As4ValidatedMessage : IDisposable, IAsyncDisposable
{
    private readonly As4VerifiedAttachment[] _attachments;
    private byte[]? _bodyElementUtf8;
    private int _disposed;

    /// <summary>Gets the validated ebMS 3.0 <c>eb:Messaging</c> header.</summary>
    public EbMs3Messaging Messaging { get; }

    /// <summary>Gets the UTF-8 bytes of the <c>s:Body</c> element (canonical verified bytes when signed; wire slice when unsigned).</summary>
    public ReadOnlyMemory<byte> BodyElementUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _bodyElementUtf8;
        }
    }

    /// <summary>Gets all verified, decrypted, decompressed SwA attachments.</summary>
    public IReadOnlyList<As4VerifiedAttachment> Attachments
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _attachments;
        }
    }

    /// <summary>Gets the trusted signer metadata when the message was signed.</summary>
    public XmlVerifiedSigner? VerifiedSigner { get; }

    /// <summary>
    /// Gets the exact verified <c>ds:Reference</c> entries (URI, DigestMethod, DigestValue, Transforms, InclusiveNamespaces)
    /// suitable for constructing <c>ebbp:NonRepudiationInformation</c> receipts.
    /// </summary>
    public IReadOnlyList<EbMs3NonRepudiationReference> VerifiedReferences { get; }

    /// <summary>Gets the validated <c>wsu:Timestamp/wsu:Created</c> UTC timestamp, if present.</summary>
    public DateTimeOffset? CreatedUtc { get; }

    /// <summary>Gets the validated <c>wsu:Timestamp/wsu:Expires</c> UTC timestamp, if present.</summary>
    public DateTimeOffset? ExpiresUtc { get; }

    /// <summary>Gets whether the message was cryptographically signed and verified.</summary>
    public bool WasSigned { get; }

    /// <summary>Gets whether one or more attachments were encrypted and decrypted.</summary>
    public bool WasEncrypted { get; }

    internal As4ValidatedMessage(
        EbMs3Messaging messaging,
        byte[] bodyElementUtf8,
        As4VerifiedAttachment[] attachments,
        XmlVerifiedSigner? verifiedSigner,
        IReadOnlyList<EbMs3NonRepudiationReference> verifiedReferences,
        DateTimeOffset? createdUtc,
        DateTimeOffset? expiresUtc,
        bool wasSigned,
        bool wasEncrypted)
    {
        Messaging = messaging;
        _bodyElementUtf8 = bodyElementUtf8;
        _attachments = attachments;
        VerifiedSigner = verifiedSigner;
        VerifiedReferences = verifiedReferences;
        CreatedUtc = createdUtc;
        ExpiresUtc = expiresUtc;
        WasSigned = wasSigned;
        WasEncrypted = wasEncrypted;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        byte[]? body = Interlocked.Exchange(ref _bodyElementUtf8, null);
        if (body is not null)
            CryptographicOperations.ZeroMemory(body);
        for (int i = 0; i < _attachments.Length; i++)
            _attachments[i].Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        byte[]? body = Interlocked.Exchange(ref _bodyElementUtf8, null);
        if (body is not null)
            CryptographicOperations.ZeroMemory(body);
        for (int i = 0; i < _attachments.Length; i++)
            await _attachments[i].DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Validates incoming SOAP 1.2 + SwA MIME AS4 messages strictly honoring AS4 §3.1 receive order:
/// decrypt ciphertext -&gt; bounded incremental GZip decompress -&gt; verify <c>ds:Reference</c> digest over uncompressed bytes,
/// with strict holdback until every security, P-Mode, and replay check passes.
/// </summary>
public static class As4MessageValidator
{
    /// <summary>Validates a streaming (possibly non-seekable and out-of-order) SwA MIME <c>multipart/related</c> AS4 message.</summary>
    public static async ValueTask<As4ValidatedMessage> ValidateAsync(
        Stream multipartStream,
        string contentTypeHeader,
        As4ValidationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(multipartStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentTypeHeader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.PMode, nameof(options));

        As4PMode pMode = options.PMode;
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = As4Telemetry.StartActivity("validate");
        As4ValidatedMessage result;
        string? sigAlgUri;
        XmlAlgorithmSecurityTier? tier;
        string? replayHash;
        try
        {
            pMode.ValidateRuntimeLimits();
            As4Limits limits = pMode.Limits;

            if (pMode.RequireSignature && options.TrustPolicy is null)
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_TRUST_POLICY");

            As4ParsedMimePackage package = await As4MimeCodec.ReadPackageAsync(multipartStream, contentTypeHeader, limits, cancellationToken).ConfigureAwait(false);
            await using (package.ConfigureAwait(false))
            {
                (result, sigAlgUri, tier, replayHash) =
                    await ValidateCoreAsync(package.SoapEnvelopeUtf8, package.AttachmentsByCid, options, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (As4Exception ex)
        {
            As4Telemetry.RecordFailure(activity, ex, startTs, options);
            throw;
        }

        try
        {
            As4Telemetry.RecordSuccess(
                activity,
                pMode.SecurityProfile.Name,
                sigAlgUri,
                tier,
                result.VerifiedSigner?.ThumbprintSha256,
                replayHash,
                startTs,
                options);
            return result;
        }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Validates a standalone SOAP 1.2 AS4 envelope (e.g., <c>PullRequest</c>, <c>Receipt</c>, <c>Error</c>, or attachment-less <c>UserMessage</c>).</summary>
    public static async ValueTask<As4ValidatedMessage> ValidateEnvelopeAsync(
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        As4ValidationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.PMode, nameof(options));
        long startTs = Stopwatch.GetTimestamp();
        using Activity? activity = As4Telemetry.StartActivity("validate");
        As4ValidatedMessage result;
        string? sigAlgUri;
        XmlAlgorithmSecurityTier? tier;
        string? replayHash;
        try
        {
            options.PMode.ValidateRuntimeLimits();
            if (options.PMode.RequireSignature && options.TrustPolicy is null)
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_TRUST_POLICY");

            var emptyAttachments = new Dictionary<string, As4RawMimePart>(StringComparer.Ordinal);
            byte[] envelopeCopy = soapEnvelopeUtf8.ToArray();
            try
            {
                (result, sigAlgUri, tier, replayHash) =
                    await ValidateCoreAsync(envelopeCopy, emptyAttachments, options, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(envelopeCopy);
            }
        }
        catch (As4Exception ex)
        {
            As4Telemetry.RecordFailure(activity, ex, startTs, options);
            throw;
        }

        try
        {
            As4Telemetry.RecordSuccess(
                activity,
                options.PMode.SecurityProfile.Name,
                sigAlgUri,
                tier,
                result.VerifiedSigner?.ThumbprintSha256,
                replayHash,
                startTs,
                options);
            return result;
        }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async ValueTask<(As4ValidatedMessage Message, string? AlgorithmUri, XmlAlgorithmSecurityTier? SecurityTier, string? ReplayKeyHashSha256)> ValidateCoreAsync(
        byte[] soapEnvelopeUtf8,
        Dictionary<string, As4RawMimePart> rawAttachments,
        As4ValidationOptions options,
        CancellationToken cancellationToken)
    {
        As4PMode pMode = options.PMode;
        As4Limits limits = pMode.Limits;

        // 1. Inspect SOAP 1.2 envelope (DTD prohibition, global wsu:Id uniqueness, banned elements/algorithms).
        As4SoapEnvelopeInfo envInfo = As4SoapEnvelopeReader.Inspect(soapEnvelopeUtf8, limits);

        byte[] verifiedBodyElementUtf8 = envInfo.BodyElementUtf8;
        byte[]? verifiedMessagingElementUtf8 = null;
        byte[]? verifiedTimestampElementUtf8 = null;
        byte[]? sigEnvelopeUtf8 = null;
        var stagedVerified = new List<As4VerifiedAttachment>();
        var openHashStreams = new List<Stream>();
        bool ownershipTransferred = false;

        try
        {
        // 2. Parse and strictly validate eb:Messaging header.
        EbMs3Messaging messaging = EbMs3HeaderSerializer.Parse(envInfo.MessagingElementUtf8, limits);

        // 3. Enforce P-Mode bindings.
        ValidatePModeBindings(messaging, pMode);

        // 4. Enforce presence of required security artifacts (no unsigned/unencrypted downgrade).
        if (pMode.RequireSignature && !envInfo.HasSignature)
            throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_MISSING_SIGNATURE");
        if (pMode.RequireTimestamp && !envInfo.HasTimestamp)
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_MISSING_TIMESTAMP");

        if (envInfo.HasTimestamp)
            ValidateTimestamp(envInfo.CreatedUtc, envInfo.ExpiresUtc, options.TimeProvider.GetUtcNow(), pMode);

        // 5. Reconcile eb:PayloadInfo cid: references with received MIME attachment parts (exact 1-to-1).
        var expectedParts = new List<(string Cid, string MimeType, bool IsCompressed)>();
        var expectedCidSet = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (messaging.UserMessage is { PayloadInfo: { Count: > 0 } payloadParts })
        {
            for (int i = 0; i < payloadParts.Count; i++)
            {
                EbMs3PartInfo part = payloadParts[i];
                if (part.Href is null || !part.Href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!XmlXopCid.TryParseCidHref(part.Href, out string? cid))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_CID_HREF");
                if (!expectedCidSet.TryAdd(cid, true))
                    throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_PART_CID");
                if (!rawAttachments.TryGetValue(cid, out As4RawMimePart? matchedPart))
                    throw As4Exception.Create(As4FailureKind.MissingAttachment, "AS4_MISSING_ATTACHMENT_PART");
                string rawPartMimeType = matchedPart.ContentType;

                string? mimeType = GetPropertyValue(part.PartProperties, As4Namespaces.MimeTypeProperty);
                string? compType = GetPropertyValue(part.PartProperties, As4Namespaces.CompressionTypeProperty);
                bool isCompressed = false;
                if (!string.IsNullOrEmpty(compType))
                {
                    if (!pMode.IsCompressionTypeAllowed(compType) ||
                        !string.Equals(compType, As4Namespaces.ApplicationGzip, StringComparison.OrdinalIgnoreCase))
                    {
                        throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_UNSUPPORTED_COMPRESSION_TYPE");
                    }
                    if (string.IsNullOrWhiteSpace(mimeType))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_MIME_TYPE_FOR_COMPRESSED");
                    isCompressed = true;
                }

                expectedParts.Add((cid, mimeType ?? rawPartMimeType, isCompressed));
            }
        }
        else if (messaging.SignalMessage is not null && rawAttachments.Count > 0)
        {
            throw As4Exception.Create(As4FailureKind.UnreferencedAttachment, "AS4_SIGNAL_HAS_UNREFERENCED_ATTACHMENT");
        }

        // Reject ANY unreferenced/extra MIME attachment part not declared in eb:PayloadInfo.
        foreach (string receivedCid in rawAttachments.Keys)
        {
            if (!expectedCidSet.ContainsKey(receivedCid))
                throw As4Exception.Create(As4FailureKind.UnreferencedAttachment, "AS4_UNREFERENCED_ATTACHMENT_PART");
        }

        // 6. Parse detached <xenc:EncryptedData> descriptors inside wsse:Security.
        IReadOnlyList<DetachedEncryptedDataDescriptor> encDescriptors = [];
        if (envInfo.HasSecurityHeader)
        {
            try
            {
                XmlExpandedName[] securityPath =
                [
                    new("Envelope", As4Namespaces.Soap12),
                    new("Header", As4Namespaces.Soap12),
                    new("Security", As4Namespaces.Wsse),
                ];
                var decOpts = new XmlDecryptionOptions
                {
                    Profile = pMode.SecurityProfile.EncryptionProfile,
                    KeyAgreementProvider = options.KeyAgreementProvider,
                    Limits = limits.ToXmlSecurityLimits(),
                };
                encDescriptors = XmlEncryption.ParseDetachedEncryptedDataDescriptors(soapEnvelopeUtf8, securityPath, decOpts, cancellationToken);
            }
            catch (XmlSecurityException ex)
            {
                throw As4SecurityProfile.MapSecurityException(ex);
            }
        }

        var descriptorByCid = new Dictionary<string, DetachedEncryptedDataDescriptor>(encDescriptors.Count, StringComparer.Ordinal);
        for (int i = 0; i < encDescriptors.Count; i++)
        {
            DetachedEncryptedDataDescriptor desc = encDescriptors[i];
            if (!string.Equals(desc.TypeUri, As4Namespaces.SwA11AttachmentContentOnly, StringComparison.Ordinal))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_CIPHER_TYPE_URI");
            if (!XmlXopCid.TryParseCidHref(desc.CipherReferenceUri, out string? descCid))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_CIPHER_REF_CID");
            if (!descriptorByCid.TryAdd(descCid, desc))
                throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_CIPHER_REF_CID");
            if (!expectedCidSet.ContainsKey(descCid))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_CIPHER_REF_UNKNOWN_PART");
        }

        if (pMode.RequireEncryption && expectedParts.Count > 0)
        {
            for (int i = 0; i < expectedParts.Count; i++)
            {
                if (!descriptorByCid.ContainsKey(expectedParts[i].Cid))
                    throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_UNENCRYPTED_ATTACHMENT_REJECTED");
            }
        }

        // Strict holdback staging: ALL intermediate and final buffers are disposed on ANY failure!
        stagedVerified.EnsureCapacity(expectedParts.Count);
        openHashStreams.EnsureCapacity(expectedParts.Count);

        {
            bool anyEncrypted = false;
            for (int i = 0; i < expectedParts.Count; i++)
            {
                (string cid, string mimeType, bool isCompressed) = expectedParts[i];
                As4RawMimePart rawPart = rawAttachments[cid];
                bool isEncrypted = descriptorByCid.TryGetValue(cid, out DetachedEncryptedDataDescriptor? encDesc);

                As4SpillBuffer? decryptedBuffer = null;
                As4SpillBuffer? finalBuffer = null;
                try
                {
                    // STEP 1 (AS4 §3.1): Decrypt ciphertext.
                    if (isEncrypted)
                    {
                        anyEncrypted = true;
                        if (rawPart.Storage.Length > int.MaxValue || rawPart.Storage.Length > limits.MaxAttachmentBytes)
                            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
                        int maxCipherBytes = (int)Math.Min(limits.MaxAttachmentBytes, int.MaxValue);
                        using var pooledCipher = new XmlPooledBufferWriter(
                            (int)Math.Min(Math.Max(rawPart.Storage.Length, 256), 64 * 1024),
                            zeroBuffersOnDispose: true,
                            maxCipherBytes);
                        using (Stream cipherStream = rawPart.Storage.OpenReadStream())
                        {
                            if (!pooledCipher.TryReadFrom(cipherStream))
                                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
                        }
                        ReadOnlySpan<byte> cipherBytes = pooledCipher.WrittenSpan;
                        var decOpts = new XmlDecryptionOptions
                        {
                            Profile = pMode.SecurityProfile.EncryptionProfile,
                            KeyAgreementProvider = options.KeyAgreementProvider,
                            Limits = limits.ToXmlSecurityLimits(),
                        };

                        try
                        {
                            bool isKeyAgreement = encDesc!.KeyManagementAlgorithm is
                                XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes128KeyWrap or
                                XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap or
                                XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap or
                                XmlKeyManagementAlgorithm.EcdhEsHkdfSha512Aes256KeyWrap or
                                XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap;

                            using DetachedDecryptedBinaryResult decResult = options.KeyMaterialResolver is not null
                                ? XmlEncryption.DecryptDetachedBinary(cipherBytes, encDesc, options.KeyMaterialResolver, decOpts)
                                : isKeyAgreement
                                    ? options.KeyAgreementDecryptionKeyResolver is not null
                                        ? XmlEncryption.DecryptDetachedBinary(cipherBytes, encDesc, options.KeyAgreementDecryptionKeyResolver, decOpts)
                                        : throw As4Exception.Create(As4FailureKind.DecryptionFailed, "AS4_MISSING_KEY_AGREEMENT_RESOLVER")
                                    : options.RsaDecryptionKeyResolver is not null
                                        ? XmlEncryption.DecryptDetachedBinary(cipherBytes, encDesc, options.RsaDecryptionKeyResolver, decOpts)
                                        : throw As4Exception.Create(As4FailureKind.DecryptionFailed, "AS4_MISSING_RSA_RESOLVER");

                            decryptedBuffer = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, stagingDirectory: limits.StagingDirectory);
                            await decryptedBuffer.WriteAsync(decResult.Plaintext, cancellationToken).ConfigureAwait(false);
                        }
                        catch (XmlSecurityException ex)
                        {
                            throw As4SecurityProfile.MapSecurityException(ex);
                        }
                    }

                    // STEP 2 (AS4 §3.1): Decompress GZip incrementally enforcing MaxUncompressedBytes & MaxCompressionRatio.
                    if (isCompressed)
                    {
                        finalBuffer = new As4SpillBuffer(
                            limits.InMemoryThresholdBytes,
                            limits.MaxUncompressedBytes,
                            As4FailureKind.CompressionLimitExceeded,
                            "AS4_GZIP_MAX_UNCOMPRESSED_BYTES",
                            limits.StagingDirectory);

                        As4SpillBuffer sourceBuffer = decryptedBuffer ?? rawPart.Storage;
                        using Stream compressedStream = sourceBuffer.OpenReadStream();
                        _ = await As4GzipCodec.DecompressAsync(
                            compressedStream,
                            finalBuffer,
                            limits.MaxUncompressedBytes,
                            limits.MaxCompressionRatio,
                            cancellationToken).ConfigureAwait(false);

                        if (decryptedBuffer is not null)
                        {
                            await decryptedBuffer.DisposeAsync().ConfigureAwait(false);
                            decryptedBuffer = null;
                        }
                    }
                    else if (decryptedBuffer is not null)
                    {
                        finalBuffer = decryptedBuffer;
                        decryptedBuffer = null;
                    }
                    else
                    {
                        // Unencrypted and uncompressed: copy into owned buffer so raw MIME package disposal is independent.
                        finalBuffer = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, stagingDirectory: limits.StagingDirectory);
                        await rawPart.Storage.WritePayloadToAsync(finalBuffer, cancellationToken).ConfigureAwait(false);
                    }

                    stagedVerified.Add(new As4VerifiedAttachment(cid, mimeType, finalBuffer, isCompressed, isEncrypted));
                    finalBuffer = null;
                }
                finally
                {
                    if (decryptedBuffer is not null)
                        await decryptedBuffer.DisposeAsync().ConfigureAwait(false);
                    if (finalBuffer is not null)
                        await finalBuffer.DisposeAsync().ConfigureAwait(false);
                }
            }

            // STEP 3 (AS4 §3.1): Verify WS-Security signature covering eb:Messaging, s:Body, wsu:Timestamp, and ALL uncompressed cid: attachments!
            XmlVerifiedSigner? verifiedSigner = null;
            string? verifiedSigAlgUri = null;
            XmlAlgorithmSecurityTier? verifiedSecurityTier = null;
            var verifiedRefs = new List<EbMs3NonRepudiationReference>();
            if (envInfo.HasSignature && options.TrustPolicy is null)
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_TRUST_POLICY");

            if (envInfo.HasSignature && messaging.SignalMessage?.Receipt is not null)
            {
                (verifiedSigner, List<EbMs3NonRepudiationReference> receiptVerifiedRefs, verifiedBodyElementUtf8, verifiedMessagingElementUtf8, verifiedTimestampElementUtf8) = As4ReceiptSignatureHelper.VerifyReceiptEnvelope(
                    soapEnvelopeUtf8,
                    envInfo,
                    pMode,
                    options.TrustPolicy!,
                    options.CustomSignatureProvider,
                    cancellationToken);
                verifiedRefs.AddRange(receiptVerifiedRefs);
            }
            else if (envInfo.HasSignature)
            {
                if (string.IsNullOrEmpty(envInfo.MessagingWsuId) || string.IsNullOrEmpty(envInfo.BodyWsuId))
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_SIGNED_TARGET_WSU_ID");

                var expectedRefs = new List<XmlExpectedReference>(3 + stagedVerified.Count)
                {
                    XmlExpectedReference.ForIdentifiedElement(XmlTargetSelector.ForIdentifiedElement(
                        new XmlExpandedName("Messaging", As4Namespaces.EbMs3),
                        XmlIdAttributeRule.WsuId,
                        [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)])),
                    XmlExpectedReference.ForIdentifiedElement(XmlTargetSelector.ForIdentifiedElement(
                        new XmlExpandedName("Body", As4Namespaces.Soap12),
                        XmlIdAttributeRule.WsuId,
                        [new XmlExpandedName("Envelope", As4Namespaces.Soap12)])),
                };

                if (envInfo.HasTimestamp)
                {
                    if (string.IsNullOrEmpty(envInfo.TimestampWsuId))
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_TIMESTAMP_WSU_ID");

                    expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(XmlTargetSelector.ForIdentifiedElement(
                        new XmlExpandedName("Timestamp", As4Namespaces.Wsu),
                        XmlIdAttributeRule.WsuId,
                        [
                            new XmlExpandedName("Envelope", As4Namespaces.Soap12),
                            new XmlExpandedName("Header", As4Namespaces.Soap12),
                            new XmlExpandedName("Security", As4Namespaces.Wsse),
                        ])));
                }

                for (int i = 0; i < stagedVerified.Count; i++)
                {
                    Stream s = stagedVerified[i].OpenReadStream();
                    openHashStreams.Add(s);
                    expectedRefs.Add(XmlExpectedReference.ForDetachedResource(
                        XmlDetachedResource.ForAttachmentContentId("cid:" + stagedVerified[i].ContentId, s)));
                }

                var sigParent = XmlTargetSelector.ForElement(
                    new XmlExpandedName("Security", As4Namespaces.Wsse),
                    [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)]);

                var verifyOpts = new XmlVerificationOptions
                {
                    Profile = pMode.SecurityProfile.SignatureProfile,
                    CustomSignatureProvider = options.CustomSignatureProvider,
                    Limits = limits.ToXmlSecurityLimits(),
                };

                try
                {
                    sigEnvelopeUtf8 = encDescriptors.Count > 0
                        ? StripValidatedEncryptedDataRanges(soapEnvelopeUtf8, encDescriptors)
                        : soapEnvelopeUtf8;

                    using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                        sigEnvelopeUtf8,
                        expectedRefs,
                        sigParent,
                        options.TrustPolicy!,
                        verifyOpts,
                        cancellationToken).ConfigureAwait(false);

                    verifiedSigner = bundle.Signer;
                    verifiedSigAlgUri = bundle.AlgorithmUri;
                    verifiedSecurityTier = bundle.SecurityTier;
                    string expectedMessagingRefUri = "#" + envInfo.MessagingWsuId;
                    string expectedBodyRefUri = "#" + envInfo.BodyWsuId;
                    string? expectedTimestampRefUri = envInfo.HasTimestamp ? "#" + envInfo.TimestampWsuId : null;

                    // Map verified reference digests + wire transforms into EbMs3NonRepudiationReference entries for NRR receipts.
                    var wireTransformLookup = new Dictionary<string, (IReadOnlyList<string>? Transforms, string? PrefixList)>(envInfo.SignatureReferences.Count, StringComparer.Ordinal);
                    for (int i = 0; i < envInfo.SignatureReferences.Count; i++)
                    {
                        EbMs3NonRepudiationReference wr = envInfo.SignatureReferences[i];
                        wireTransformLookup[wr.Uri] = (wr.TransformAlgorithms, wr.InclusiveNamespacesPrefixList);
                    }

                    for (int i = 0; i < bundle.References.Count; i++)
                    {
                        VerifiedXmlReference vr = bundle.References[i];
                        if (vr.XmlSelection is not null)
                        {
                            if (string.Equals(vr.ReferenceUri, expectedBodyRefUri, StringComparison.Ordinal))
                            {
                                byte[] replacedBody = verifiedBodyElementUtf8;
                                verifiedBodyElementUtf8 = vr.XmlSelection.ToUtf8Bytes();
                                if (!ReferenceEquals(replacedBody, verifiedBodyElementUtf8))
                                    CryptographicOperations.ZeroMemory(replacedBody);
                            }
                            else if (string.Equals(vr.ReferenceUri, expectedMessagingRefUri, StringComparison.Ordinal))
                                verifiedMessagingElementUtf8 = vr.XmlSelection.ToUtf8Bytes();
                            else if (expectedTimestampRefUri is not null && string.Equals(vr.ReferenceUri, expectedTimestampRefUri, StringComparison.Ordinal))
                                verifiedTimestampElementUtf8 = vr.XmlSelection.ToUtf8Bytes();
                        }

                        string digestAlgUri = XmlSecurityAlgorithmUris.GetUri(vr.DigestAlgorithm);
                        string digestB64 = Convert.ToBase64String(vr.DigestBytes.Span);
                        wireTransformLookup.TryGetValue(vr.ReferenceUri, out var tInfo);
                        verifiedRefs.Add(new EbMs3NonRepudiationReference(
                            vr.ReferenceUri,
                            digestAlgUri,
                            digestB64,
                            tInfo.Transforms,
                            tInfo.PrefixList));
                    }
                }
                catch (XmlSecurityException ex)
                {
                    throw As4SecurityProfile.MapSecurityException(ex);
                }
            }

            // Re-parse eb:Messaging and wsu:Timestamp strictly from canonical verified bytes when signed
            // so downstream consumers, P-Mode checks, and replay keys never trust pre-verification raw slices.
            DateTimeOffset? verifiedCreatedUtc = envInfo.CreatedUtc;
            DateTimeOffset? verifiedExpiresUtc = envInfo.ExpiresUtc;
            if (envInfo.HasSignature)
            {
                if (verifiedMessagingElementUtf8 is null)
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_VERIFIED_MESSAGING");

                messaging = EbMs3HeaderSerializer.Parse(verifiedMessagingElementUtf8, limits);
                ValidatePModeBindings(messaging, pMode);
                ValidateVerifiedPayloadConsistency(messaging, expectedParts, rawAttachments, pMode);

                if (envInfo.HasTimestamp)
                {
                    if (verifiedTimestampElementUtf8 is null)
                        throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_MISSING_VERIFIED_TIMESTAMP");
                    (verifiedCreatedUtc, verifiedExpiresUtc) = ParseVerifiedTimestamp(verifiedTimestampElementUtf8, limits);
                    ValidateTimestamp(verifiedCreatedUtc, verifiedExpiresUtc, options.TimeProvider.GetUtcNow(), pMode);
                }
            }

            // STEP 4: Replay check ONLY AFTER signature verification succeeds!
            string messageId = messaging.UserMessage?.MessageInfo.MessageId ?? messaging.SignalMessage!.MessageInfo.MessageId;
            DateTimeOffset msgTimestamp = messaging.UserMessage?.MessageInfo.Timestamp ?? messaging.SignalMessage!.MessageInfo.Timestamp;
            if (options.ReplayCache is not null)
            {
                DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();
                TimeSpan maxRetention = AddDurationClamped(pMode.MaxMessageAge, pMode.MaxTimestampSkew);
                DateTimeOffset cappedExpiry = AddClamped(verifiedCreatedUtc ?? nowUtc, maxRetention);
                DateTimeOffset expiry = verifiedExpiresUtc is { } ve && ve < cappedExpiry ? ve : cappedExpiry;
                bool accepted;
                try
                {
                    accepted = await options.ReplayCache.TryAcceptAsync(messageId, verifiedCreatedUtc ?? msgTimestamp, expiry, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw As4Exception.Create(As4FailureKind.ReplayDetected, "AS4_REPLAY_CACHE_UNAVAILABLE", ex);
                }
                if (!accepted)
                    throw As4Exception.Create(As4FailureKind.ReplayDetected, "AS4_REPLAY_DETECTED");
            }

            string? replayKeyHash = options.ReplayCache is not null
                ? BoundedXmlReplayCache.ComputeHashedKey("as4", messageId)
                : null;
            As4VerifiedAttachment[] finalAttachments = [.. stagedVerified];
            var message = new As4ValidatedMessage(
                messaging,
                verifiedBodyElementUtf8,
                finalAttachments,
                verifiedSigner,
                verifiedRefs,
                verifiedCreatedUtc,
                verifiedExpiresUtc,
                envInfo.HasSignature,
                anyEncrypted);
            ownershipTransferred = true;
            return (message, verifiedSigAlgUri, verifiedSecurityTier, replayKeyHash);
        }
        }
        finally
        {
            for (int i = 0; i < openHashStreams.Count; i++)
                await openHashStreams[i].DisposeAsync().ConfigureAwait(false);

            CryptographicOperations.ZeroMemory(envInfo.MessagingElementUtf8);
            if (verifiedMessagingElementUtf8 is not null)
                CryptographicOperations.ZeroMemory(verifiedMessagingElementUtf8);
            if (verifiedTimestampElementUtf8 is not null)
                CryptographicOperations.ZeroMemory(verifiedTimestampElementUtf8);
            if (sigEnvelopeUtf8 is not null && !ReferenceEquals(sigEnvelopeUtf8, soapEnvelopeUtf8))
                CryptographicOperations.ZeroMemory(sigEnvelopeUtf8);
            if (!ReferenceEquals(envInfo.BodyElementUtf8, verifiedBodyElementUtf8))
                CryptographicOperations.ZeroMemory(envInfo.BodyElementUtf8);

            if (!ownershipTransferred)
            {
                CryptographicOperations.ZeroMemory(verifiedBodyElementUtf8);
                for (int i = 0; i < stagedVerified.Count; i++)
                    await stagedVerified[i].DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static void ValidateVerifiedPayloadConsistency(
        EbMs3Messaging verifiedMessaging,
        List<(string Cid, string MimeType, bool IsCompressed)> expectedParts,
        Dictionary<string, As4RawMimePart> rawAttachments,
        As4PMode pMode)
    {
        var verifiedParts = new List<(string Cid, string MimeType, bool IsCompressed)>(expectedParts.Count);
        if (verifiedMessaging.UserMessage is { PayloadInfo: { Count: > 0 } payloadParts })
        {
            for (int i = 0; i < payloadParts.Count; i++)
            {
                EbMs3PartInfo part = payloadParts[i];
                if (part.Href is null || !part.Href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!XmlXopCid.TryParseCidHref(part.Href, out string? cid) || !rawAttachments.TryGetValue(cid, out As4RawMimePart? matchedPart))
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_VERIFIED_HEADER_MISMATCH");

                string? mimeType = GetPropertyValue(part.PartProperties, As4Namespaces.MimeTypeProperty);
                string? compType = GetPropertyValue(part.PartProperties, As4Namespaces.CompressionTypeProperty);
                bool isCompressed = !string.IsNullOrEmpty(compType);
                if (isCompressed &&
                    (!pMode.IsCompressionTypeAllowed(compType!) ||
                     !string.Equals(compType, As4Namespaces.ApplicationGzip, StringComparison.OrdinalIgnoreCase) ||
                     string.IsNullOrWhiteSpace(mimeType)))
                {
                    throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_VERIFIED_HEADER_MISMATCH");
                }
                verifiedParts.Add((cid, mimeType ?? matchedPart.ContentType, isCompressed));
            }
        }
        else if (verifiedMessaging.SignalMessage is not null && expectedParts.Count > 0)
        {
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_VERIFIED_HEADER_MISMATCH");
        }

        if (verifiedParts.Count != expectedParts.Count)
            throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_VERIFIED_HEADER_MISMATCH");
        for (int i = 0; i < expectedParts.Count; i++)
        {
            if (!string.Equals(verifiedParts[i].Cid, expectedParts[i].Cid, StringComparison.Ordinal) ||
                !string.Equals(verifiedParts[i].MimeType, expectedParts[i].MimeType, StringComparison.Ordinal) ||
                verifiedParts[i].IsCompressed != expectedParts[i].IsCompressed)
            {
                throw As4Exception.Create(As4FailureKind.SignatureFailed, "AS4_VERIFIED_HEADER_MISMATCH");
            }
        }
    }

    private static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseVerifiedTimestamp(ReadOnlySpan<byte> canonicalTimestampUtf8, As4Limits limits)
    {
        var reader = new Utf8XmlReader(canonicalTimestampUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = Math.Min(limits.MaxXmlDepth, 16),
            MaxAttributes = limits.MaxXmlAttributes,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = true,
        }));

        using var nsResolver = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag();
        int depth = 0;
        int mode = 0; // 1=Created, 2=Expires
        DateTimeOffset? createdUtc = null;
        DateTimeOffset? expiresUtc = null;
        var text = new StringBuilder();

        try
        {
            bool hasToken = reader.Read();
            while (hasToken)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    depth++;
                    nsResolver.PushScope();
                    startTag.SetElement(in reader);

                    hasToken = reader.Read();
                    while (hasToken && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declPrefix))
                            nsResolver.DeclareAttributeValue(declPrefix, ref reader);
                        else
                            startTag.AddAttribute(in reader, skipNamespaceDeclarations: true);
                        hasToken = reader.Read();
                    }

                    if (!startTag.TryResolveNamespaces(nsResolver, out _, checkDuplicateExpandedAttributes: true))
                        throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");

                    ReadOnlySpan<byte> ns = startTag.ElementNamespaceUriUtf8;
                    ReadOnlySpan<byte> local = startTag.ElementLocalNameUtf8;
                    bool isWsu = ns.SequenceEqual("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8);

                    if (depth == 1)
                    {
                        if (!isWsu || !local.SequenceEqual("Timestamp"u8))
                            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                    }
                    else if (depth == 2 && isWsu)
                    {
                        if (local.SequenceEqual("Created"u8))
                        {
                            if (createdUtc is not null)
                                throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_CREATED");
                            mode = 1;
                            text.Clear();
                        }
                        else if (local.SequenceEqual("Expires"u8))
                        {
                            if (expiresUtc is not null)
                                throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_EXPIRES");
                            mode = 2;
                            text.Clear();
                        }
                        else
                        {
                            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                    }
                    continue;
                }

                if (mode != 0 && reader.TokenType is XmlTokenType.Comment or XmlTokenType.ProcessingInstruction)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_COMMENT_IN_IDENTIFIER");

                if (mode != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    if (!reader.ValueIsEscaped && !reader.HasValueSequence)
                    {
                        text.Append(Encoding.UTF8.GetString(reader.ValueSpan));
                    }
                    else
                    {
                        int len = checked((int)(reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length));
                        if (len > 0)
                        {
                            byte[] rented = ArrayPool<byte>.Shared.Rent(len);
                            try
                            {
                                if (!reader.TryCopyValueTo(rented, out int written))
                                    throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                                text.Append(Encoding.UTF8.GetString(rented.AsSpan(0, written)));
                            }
                            finally
                            {
                                ZeroingArrayPool.Return(rented);
                            }
                        }
                    }
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (depth == 2 && mode != 0)
                    {
                        if (!As4SoapEnvelopeReader.TryParseXsdDateTimeWithTimezone(text.ToString(), out DateTimeOffset parsed))
                            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP");
                        if (mode == 1) createdUtc = parsed;
                        else expiresUtc = parsed;
                        mode = 0;
                    }
                    if (depth > 0) depth--;
                    if (nsResolver.CurrentDepth > 0) nsResolver.PopScope();
                }

                hasToken = reader.Read();
            }
        }
        catch (As4Exception) { throw; }
        catch (XmlProcessingException ex) { throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP", ex); }
        catch (FormatException ex) { throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVALID_TIMESTAMP", ex); }

        if (createdUtc is null || expiresUtc is null)
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INCOMPLETE_TIMESTAMP");

        return (createdUtc.Value, expiresUtc.Value);
    }

    private static void ValidateTimestamp(DateTimeOffset? createdUtc, DateTimeOffset? expiresUtc, DateTimeOffset nowUtc, As4PMode pMode)
    {
        if (createdUtc is null || expiresUtc is null)
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INCOMPLETE_TIMESTAMP");

        if (expiresUtc.Value <= createdUtc.Value)
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_INVERTED_TIMESTAMP");

        if (expiresUtc.Value - createdUtc.Value > TimeSpan.FromHours(24))
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_TIMESTAMP_WINDOW_TOO_LARGE");

        if (createdUtc.Value > AddClamped(nowUtc, pMode.MaxTimestampSkew))
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_TIMESTAMP_IN_FUTURE");

        if (expiresUtc.Value < SubtractClamped(nowUtc, pMode.MaxTimestampSkew))
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_TIMESTAMP_EXPIRED");

        if (nowUtc - createdUtc.Value > AddDurationClamped(pMode.MaxMessageAge, pMode.MaxTimestampSkew))
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_MESSAGE_TOO_OLD");
    }

    private static DateTimeOffset AddClamped(DateTimeOffset value, TimeSpan delta)
    {
        if (delta >= TimeSpan.Zero)
            return DateTimeOffset.MaxValue - value <= delta ? DateTimeOffset.MaxValue : value + delta;
        if (delta == TimeSpan.MinValue)
            return DateTimeOffset.MinValue;
        TimeSpan absDelta = -delta;
        return value - DateTimeOffset.MinValue <= absDelta ? DateTimeOffset.MinValue : value + delta;
    }

    private static DateTimeOffset SubtractClamped(DateTimeOffset value, TimeSpan delta)
    {
        if (delta >= TimeSpan.Zero)
            return value - DateTimeOffset.MinValue <= delta ? DateTimeOffset.MinValue : value - delta;
        if (delta == TimeSpan.MinValue)
            return DateTimeOffset.MaxValue;
        TimeSpan absDelta = -delta;
        return DateTimeOffset.MaxValue - value <= absDelta ? DateTimeOffset.MaxValue : value - delta;
    }

    private static TimeSpan AddDurationClamped(TimeSpan a, TimeSpan b)
    {
        if (b >= TimeSpan.Zero)
            return TimeSpan.MaxValue - a <= b ? TimeSpan.MaxValue : a + b;
        return a - TimeSpan.MinValue <= -b ? TimeSpan.MinValue : a + b;
    }

    private static void ValidatePModeBindings(EbMs3Messaging messaging, As4PMode pMode)
    {
        if (messaging.UserMessage is not { } user)
            return;

        if (pMode.ExpectedAgreementRef is not null &&
            !string.Equals(user.CollaborationInfo.AgreementRef?.Value, pMode.ExpectedAgreementRef, StringComparison.Ordinal))
        {
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_AGREEMENT_MISMATCH");
        }
        if (pMode.ExpectedService is not null &&
            !string.Equals(user.CollaborationInfo.Service.Value, pMode.ExpectedService, StringComparison.Ordinal))
        {
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_SERVICE_MISMATCH");
        }
        if (pMode.ExpectedAction is not null &&
            !string.Equals(user.CollaborationInfo.Action, pMode.ExpectedAction, StringComparison.Ordinal))
        {
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_ACTION_MISMATCH");
        }
        if (pMode.ExpectedFromRole is not null &&
            !string.Equals(user.PartyInfo.From.Role, pMode.ExpectedFromRole, StringComparison.Ordinal))
        {
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_FROM_ROLE_MISMATCH");
        }
        if (pMode.ExpectedToRole is not null &&
            !string.Equals(user.PartyInfo.To.Role, pMode.ExpectedToRole, StringComparison.Ordinal))
        {
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_TO_ROLE_MISMATCH");
        }
        if (pMode.ExpectedFromPartyId is not null && !ContainsPartyId(user.PartyInfo.From.PartyIds, pMode.ExpectedFromPartyId))
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_FROM_PARTY_MISMATCH");
        if (pMode.ExpectedToPartyId is not null && !ContainsPartyId(user.PartyInfo.To.PartyIds, pMode.ExpectedToPartyId))
            throw As4Exception.Create(As4FailureKind.PModeMismatch, "AS4_PMODE_TO_PARTY_MISMATCH");
    }

    private static bool ContainsPartyId(IReadOnlyList<EbMs3PartyId> partyIds, string expected)
    {
        for (int i = 0; i < partyIds.Count; i++)
        {
            if (string.Equals(partyIds[i].Value, expected, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static byte[] StripValidatedEncryptedDataRanges(
        byte[] soapEnvelopeUtf8,
        IReadOnlyList<DetachedEncryptedDataDescriptor> descriptors)
    {
        var ranges = new (int Start, int End)[descriptors.Count];
        for (int i = 0; i < descriptors.Count; i++)
        {
            int start = descriptors[i].StartOffset;
            int end = descriptors[i].EndOffset;
            if (start < 0 || end <= start || end > soapEnvelopeUtf8.Length)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_ENCRYPTED_DATA_RANGE");
            ranges[i] = (start, end);
        }

        Array.Sort(ranges, static (a, b) => a.Start.CompareTo(b.Start));
        int removed = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            if (i > 0 && ranges[i].Start < ranges[i - 1].End)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_OVERLAPPING_ENCRYPTED_DATA_RANGE");
            removed += ranges[i].End - ranges[i].Start;
        }

        byte[] result = new byte[soapEnvelopeUtf8.Length - removed];
        int srcPos = 0;
        int dstPos = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            int chunkLen = ranges[i].Start - srcPos;
            if (chunkLen > 0)
            {
                Buffer.BlockCopy(soapEnvelopeUtf8, srcPos, result, dstPos, chunkLen);
                dstPos += chunkLen;
            }
            srcPos = ranges[i].End;
        }
        int tailLen = soapEnvelopeUtf8.Length - srcPos;
        if (tailLen > 0)
            Buffer.BlockCopy(soapEnvelopeUtf8, srcPos, result, dstPos, tailLen);

        return result;
    }

    private static string? GetPropertyValue(IReadOnlyList<EbMs3Property>? props, string name)
    {
        if (props is null)
            return null;
        for (int i = 0; i < props.Count; i++)
        {
            if (string.Equals(props[i].Name, name, StringComparison.Ordinal))
                return props[i].Value;
        }
        return null;
    }
}
