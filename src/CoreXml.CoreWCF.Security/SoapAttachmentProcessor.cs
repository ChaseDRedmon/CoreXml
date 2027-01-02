using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Mtom;

namespace CoreXml.CoreWCF.Security;

/// <summary>
/// Bounded streaming multipart SOAP 1.2 attachment security processor supporting:
/// (1) OASIS WS-Security SwA Profile 1.1.1 content-only and complete (canonicalized MIME headers + content), and
/// (2) W3C MTOM/XOP binary-optimized explicit peer agreements (<c>xop:Include href="cid:..."</c>) with zero
/// Base64 string round-trips on the binary path, strict out-of-order non-seekable streaming, bounded disk spill,
/// full holdback until all parts authenticate, and guaranteed cleanup on failure or cancellation.
/// </summary>
public static partial class SoapAttachmentProcessor
{
    private const string XopNamespace = XmlXopConstants.XopNamespace;
    private const string XopMediaType = XmlXopConstants.XopMediaType;
    private const string Soap12MediaType = "application/soap+xml";
    private const string SwaAttachmentContentOnlyType = "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only";
    private const string SwaAttachmentCompleteType = "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Complete";
    private const int GcmNonceBytes = 12;
    private const int GcmTagBytes = 16;

    private static readonly XmlExpandedName EnvelopeName = new("Envelope", WsSecuritySoapProtector.Soap12Namespace);
    private static readonly XmlExpandedName HeaderName = new("Header", WsSecuritySoapProtector.Soap12Namespace);
    private static readonly XmlExpandedName BodyName = new("Body", WsSecuritySoapProtector.Soap12Namespace);
    private static readonly XmlExpandedName SecurityName = new("Security", WsSecuritySoapProtector.WsseNamespace);
    private static readonly XmlExpandedName TimestampName = new("Timestamp", WsSecuritySoapProtector.WsuNamespace);
    private static readonly XmlExpandedName ActionName = new("Action", WsSecuritySoapProtector.WsaNamespace);
    private static readonly XmlExpandedName ToName = new("To", WsSecuritySoapProtector.WsaNamespace);
    private static readonly XmlExpandedName MessageIdName = new("MessageID", WsSecuritySoapProtector.WsaNamespace);
    private static readonly XmlExpandedName RelatesToName = new("RelatesTo", WsSecuritySoapProtector.WsaNamespace);

    private static readonly XmlExpandedName[] SecurityElementPath = [EnvelopeName, HeaderName, SecurityName];
    private static readonly XmlTargetSelector SecurityParentSelector =
        XmlTargetSelector.ForElement(SecurityName, [EnvelopeName, HeaderName]);
    private static readonly XmlTargetSelector TimestampTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(TimestampName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName, SecurityName]);
    private static readonly XmlTargetSelector BodyTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(BodyName, XmlIdAttributeRule.WsuId, [EnvelopeName]);
    private static readonly XmlTargetSelector ActionTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(ActionName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
    private static readonly XmlTargetSelector ToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(ToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
    private static readonly XmlTargetSelector MessageIdTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(MessageIdName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);
    private static readonly XmlTargetSelector RelatesToTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(RelatesToName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName]);

    /// <summary>
    /// Protects an outbound SOAP 1.2 envelope and its MIME attachments according to <paramref name="options"/>
    /// and writes the resulting <c>multipart/related</c> wire message to <paramref name="destination"/>,
    /// returning the exact HTTP <c>Content-Type</c> header value.
    /// </summary>
    public static async ValueTask<string> WriteProtectedMultipartAsync(
        ReadOnlyMemory<byte> soap12EnvelopeUtf8,
        IReadOnlyList<SoapAttachmentInput> attachments,
        Stream destination,
        SoapAttachmentProtectionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SigningCredentials, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        options.Limits.Validate(nameof(options));

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.EncryptionRecipient is null)
            throw new ArgumentException("EncryptionRecipient is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.TimestampLifetime <= TimeSpan.Zero || options.TimestampLifetime > options.Profile.SoapProfile.MaxTimestampLifetime)
            throw new ArgumentOutOfRangeException(nameof(options), "TimestampLifetime must be positive and within MaxTimestampLifetime.");
        if (attachments.Count == 0)
            throw new ArgumentException("At least one attachment is required.", nameof(attachments));
        if (attachments.Count + 1L > options.Limits.MaxParts)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PARTS");

        string rootCid = NormalizeContentIdToken(options.RootContentId);
        if (rootCid.Length == 0)
            throw new ArgumentException("RootContentId cannot be empty.", nameof(options));

        string boundary = string.IsNullOrWhiteSpace(options.Boundary)
            ? XmlMultipartContentType.CreateBoundary("stx-att")
            : options.Boundary.Trim();
        if (!XmlMultipartContentType.IsValidBoundary(boundary))
            throw new ArgumentException("Boundary must be 1 to 70 valid RFC 2046 characters.", nameof(options));

        // Stage outbound attachment streams once (so non-seekable streams can be hashed then emitted/encrypted safely).
        var stagedInputs = new List<StagedAttachment>(attachments.Count);
        var seenCids = new HashSet<string>(StringComparer.Ordinal) { rootCid };
        long retainedMem = 0;
        long diskStaging = 0;
        long totalDecoded = 0;

        byte[]? preparedSoap = null;
        byte[]? signedSoap = null;
        byte[]? finalSoap = null;

        try
        {
            for (int i = 0; i < attachments.Count; i++)
            {
                SoapAttachmentInput att = attachments[i] ?? throw new ArgumentException("Attachments cannot contain null entries.", nameof(attachments));
                string cid = NormalizeContentIdToken(att.ContentId);
                if (cid.Length == 0 || !seenCids.Add(cid))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_CONTENT_ID");
                if (att.PayloadBytes is null && att.PayloadStream is null)
                    throw new ArgumentException($"Attachment '{cid}' must provide PayloadBytes or PayloadStream.", nameof(attachments));
                if (att.PayloadBytes is not null && att.PayloadStream is not null)
                    throw new ArgumentException($"Attachment '{cid}' cannot specify both PayloadBytes and PayloadStream.", nameof(attachments));

                if (string.IsNullOrWhiteSpace(att.ContentType) || ContainsMimeControl(att.ContentType))
                    throw new ArgumentException($"Attachment '{cid}' has an invalid ContentType.", nameof(attachments));

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = att.ContentType,
                    ["Content-ID"] = $"<{cid}>",
                };
                if (att.AdditionalHeaders is not null)
                {
                    foreach (KeyValuePair<string, string> kv in att.AdditionalHeaders)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            string hKey = kv.Key.Trim();
                            if (ContainsMimeControl(hKey) || hKey.Contains(':', StringComparison.Ordinal) || ContainsMimeControl(kv.Value))
                                throw new ArgumentException($"Attachment '{cid}' header '{hKey}' contains invalid control characters.", nameof(attachments));
                            headers[hKey] = kv.Value;
                        }
                    }
                }

                StagedAttachment staged = att.PayloadBytes is { } mem
                    ? await StageFromMemoryAsync(cid, att.ContentType, att.TransferEncoding, headers, mem, options.Limits, retainedMem, diskStaging, totalDecoded, cancellationToken).ConfigureAwait(false)
                    : await StageFromStreamAsync(cid, att.ContentType, att.TransferEncoding, headers, att.PayloadStream!, options.Limits, retainedMem, diskStaging, totalDecoded, cancellationToken).ConfigureAwait(false);

                retainedMem += staged.RetainedMemoryBytes;
                diskStaging += staged.DiskStagingBytes;
                totalDecoded += staged.Length;
                stagedInputs.Add(staged);
            }

            // Prepare SOAP 1.2 envelope (add wsu:Id + Timestamp inside wsse:Security).
            (preparedSoap, List<XmlTargetSelector> xmlTargets) = PrepareSoap12ForAttachmentSigning(
                soap12EnvelopeUtf8.Span,
                options.Profile.SoapProfile,
                options.Limits.XmlLimits,
                options.TimeProvider.GetUtcNow(),
                options.TimestampLifetime,
                cancellationToken);

            // Build detached cid: resources directly over raw binary (or canonicalized MIME headers + raw binary for SwA Complete).
            // ZERO Base64 string round-trip on the binary path!
            var detachedStreamsToDispose = new List<Stream>(stagedInputs.Count);
            var detachedResources = new List<XmlDetachedResource>(stagedInputs.Count);
            try
            {
                for (int i = 0; i < stagedInputs.Count; i++)
                {
                    StagedAttachment s = stagedInputs[i];
                    Stream contentStream = s.OpenReadStream();
                    if (options.Profile.Model == SoapAttachmentSecurityModel.SwaComplete)
                    {
                        byte[] canonicalHdrs = BuildCanonicalProtectedHeadersUtf8(s.Headers, options.Profile.ProtectedMimeHeaders);
                        contentStream = new XmlPrefixedReadStream(canonicalHdrs, contentStream, leaveOpen: false);
                    }
                    detachedStreamsToDispose.Add(contentStream);
                    detachedResources.Add(XmlDetachedResource.ForAttachmentContentId("cid:" + s.ContentId, contentStream));
                }

                // Sign SOAP targets + all cid: attachments atomically in one XMLDSig <ds:Signature>.
                // Raise MaxInputBytes on signing options to accommodate multi-MiB attachment streams.
                XmlSecurityLimits signLimits = CreateAttachmentCryptoLimits(options.Limits);
                var signOptions = new XmlSigningOptions
                {
                    Profile = options.Profile.SoapProfile.SignatureProfile,
                    Limits = signLimits,
                    IncludeKeyInfoCertificate = true,
                };

                signedSoap = await XmlStreamingSignature.SignMultiReferenceAsync(
                    preparedSoap,
                    xmlTargets,
                    SecurityParentSelector,
                    options.SigningCredentials,
                    detachedResources,
                    signOptions,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                for (int i = 0; i < detachedStreamsToDispose.Count; i++)
                    detachedStreamsToDispose[i].Dispose();
            }

            // If SignThenEncrypt: encrypt each attachment into raw binary IV[12] || CT || TAG[16] with fresh CEK wrapped via RSA-OAEP-SHA256,
            // splice <xenc:EncryptedData><xenc:CipherData><xenc:CipherReference URI="cid:..."/></xenc:CipherData></xenc:EncryptedData> into <wsse:Security>.
            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt)
            {
                using var encDescriptorsBuf = new XmlPooledBufferWriter(stagedInputs.Count * 1024, zeroBuffersOnDispose: true);
                string swaType = options.Profile.Model == SoapAttachmentSecurityModel.SwaComplete
                    ? SwaAttachmentCompleteType
                    : SwaAttachmentContentOnlyType;

                long encRetained = 0;
                long encDisk = 0;
                long encAggregate = 0;

                for (int i = 0; i < stagedInputs.Count; i++)
                {
                    StagedAttachment plain = stagedInputs[i];
                    (StagedAttachment encrypted, byte[] encDataUtf8) = await EncryptStagedAttachmentAsync(
                        plain,
                        options.Profile,
                        swaType,
                        options.EncryptionRecipient!,
                        options.Limits,
                        encRetained,
                        encDisk,
                        encAggregate,
                        cancellationToken).ConfigureAwait(false);

                    encRetained += encrypted.RetainedMemoryBytes;
                    encDisk += encrypted.DiskStagingBytes;
                    encAggregate += encrypted.Length;
                    plain.Dispose();
                    stagedInputs[i] = encrypted;
                    encDescriptorsBuf.Write(encDataUtf8);
                }

                byte[] withEncDescriptors = SpliceIntoWsseSecurity(signedSoap, encDescriptorsBuf.WrittenSpan, options.Profile.SoapProfile, options.Limits.XmlLimits, cancellationToken);
                if (options.Profile.EncryptSoapBody)
                {
                    try
                    {
                        finalSoap = EncryptSoapBodyWithSecurityIsolated(
                            withEncDescriptors,
                            options.EncryptionRecipient!,
                            options.Profile.SoapProfile,
                            options.Limits.XmlLimits,
                            cancellationToken);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(withEncDescriptors);
                    }
                }
                else
                {
                    finalSoap = withEncDescriptors;
                }
            }
            else
            {
                finalSoap = signedSoap;
                signedSoap = null;
            }

            // Emit multipart/related stream in requested part ordering.
            string rootPartType = options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized
                ? $"{XopMediaType}; charset=utf-8; type=\"{Soap12MediaType}\""
                : $"{Soap12MediaType}; charset=utf-8";

            var emitOrder = new List<int>(stagedInputs.Count);
            if (options.ReverseAttachmentOrder)
            {
                for (int i = stagedInputs.Count - 1; i >= 0; i--) emitOrder.Add(i);
            }
            else
            {
                for (int i = 0; i < stagedInputs.Count; i++) emitOrder.Add(i);
            }

            var multipartWriter = new XmlMultipartWriter(destination, boundary, leaveOpen: true, zeroBuffersOnDispose: true);
            await using (multipartWriter.ConfigureAwait(false))
            {
                if (options.PlaceAttachmentsBeforeRoot)
                {
                    for (int i = 0; i < emitOrder.Count; i++)
                        await WriteAttachmentPartAsync(multipartWriter, stagedInputs[emitOrder[i]], cancellationToken).ConfigureAwait(false);
                    await multipartWriter.WritePartAsync(
                        finalSoap,
                        rootPartType,
                        rootCid,
                        XmlMultipartTransferEncoding.EightBit,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await multipartWriter.WritePartAsync(
                        finalSoap,
                        rootPartType,
                        rootCid,
                        XmlMultipartTransferEncoding.EightBit,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    for (int i = 0; i < emitOrder.Count; i++)
                        await WriteAttachmentPartAsync(multipartWriter, stagedInputs[emitOrder[i]], cancellationToken).ConfigureAwait(false);
                }

                await multipartWriter.CompleteAsync(cancellationToken).ConfigureAwait(false);
            }

            return options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized
                ? XmlMultipartContentType.FormatMultipartRelated(boundary, XopMediaType, rootCid, Soap12MediaType)
                : XmlMultipartContentType.FormatMultipartRelated(boundary, Soap12MediaType, rootCid);
        }
        finally
        {
            if (preparedSoap is not null) CryptographicOperations.ZeroMemory(preparedSoap);
            if (signedSoap is not null) CryptographicOperations.ZeroMemory(signedSoap);
            if (finalSoap is not null) CryptographicOperations.ZeroMemory(finalSoap);
            for (int i = 0; i < stagedInputs.Count; i++)
                stagedInputs[i].Dispose();
        }
    }

    /// <summary>
    /// Reads a bounded, potentially non-seekable and out-of-order <c>multipart/related</c> stream,
    /// decrypts (when configured) and cryptographically verifies the SOAP 1.2 envelope and ALL attachment parts
    /// with full holdback (if any part fails, zero parts are published and all staged buffers/files are cleaned up).
    /// </summary>
    public static ValueTask<ValidatedSoapAttachmentPackage> ValidateMultipartAsync(
        Stream multipartStream,
        string contentTypeHeader,
        SoapAttachmentValidationOptions options,
        CancellationToken cancellationToken = default) =>
        ValidateMultipartCoreAsync(multipartStream, contentTypeHeader, options, cancellationToken);

    internal static async ValueTask<(ValidatedSoapAttachmentPackage Package, string Stage, string? ReplayKeyHash)> ValidateMultipartWithStageAsync(
        Stream multipartStream,
        string contentTypeHeader,
        SoapAttachmentValidationOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(multipartStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentTypeHeader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Profile, nameof(options));
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy, nameof(options));
        ArgumentNullException.ThrowIfNull(options.ReplayCache, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Limits, nameof(options));
        options.Limits.Validate(nameof(options));

        if (!multipartStream.CanRead)
            throw new ArgumentException("Multipart stream must be readable.", nameof(multipartStream));
        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt &&
            options.DecryptionKeyResolver is null &&
            options.KeyMaterialResolver is null)
        {
            throw new ArgumentException("DecryptionKeyResolver or KeyMaterialResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        }
        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(options), "ClockSkew must be between 0 and 15 minutes.");

        using XmlSecurityAdmissionLease? lease = options.AdmissionGate?.AcquireImmediate();
        cancellationToken.ThrowIfCancellationRequested();

        string stage = "multipart-parse";
        string? replayKeyHash = null;

        byte[]? soapRootBytes = null;
        byte[]? workingSoapBytes = null;
        var stagedAttachments = new Dictionary<string, StagedAttachment>(StringComparer.Ordinal);
        var attachmentOrder = new List<string>(4);
        var payloadHashTrackers = new Dictionary<string, IncrementalHash>(StringComparer.Ordinal);
        long retainedMem = 0;
        long diskStaging = 0;

        try
        {
            // Stage 1: Parse multipart/related Content-Type strictly.
            (string boundary, string startCid, string rootType) = ParseMultipartRelatedContentType(contentTypeHeader, options.Profile.Model);

            // Stage 2: Stream-read ALL MIME parts in arbitrary physical order with strict limits & closing-boundary check.
            long cipherOverheadPerPart = options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                ? (long)options.Limits.MaxHeaderBytesPerPart + GcmNonceBytes + GcmTagBytes
                : 0;
            (soapRootBytes, retainedMem, diskStaging) = await ReadMultipartPartsAsync(
                multipartStream,
                boundary,
                startCid,
                rootType,
                options.Profile.Model,
                options.Limits,
                cipherOverheadPerPart,
                stagedAttachments,
                attachmentOrder,
                cancellationToken).ConfigureAwait(false);

            if (soapRootBytes is null || soapRootBytes.Length == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_ROOT_PART");
            if (stagedAttachments.Count == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_MISSING_ATTACHMENTS");

            // Stage 3: Inspect SOAP 1.2 root envelope for attachment <xenc:EncryptedData><xenc:CipherData><xenc:CipherReference URI="cid:..."/> descriptors.
            stage = "attachment-decryption";
            XmlSecurityLimits descriptorLimits = CreateAttachmentDescriptorLimits(options.Limits);
            List<AttachmentEncryptionDescriptor> encDescriptors = InspectAttachmentEncryptionDescriptors(
                soapRootBytes,
                options.Profile,
                descriptorLimits,
                cancellationToken);

            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly)
            {
                if (encDescriptors.Count > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNEXPECTED_ENCRYPTION");
                workingSoapBytes = soapRootBytes;
                soapRootBytes = null;
            }
            else
            {
                if (encDescriptors.Count == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_ENCRYPTION_REQUIRED");
                if (encDescriptors.Count != stagedAttachments.Count)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_ENCRYPTION_COUNT_MISMATCH");

                string expectedSwaType = options.Profile.Model == SoapAttachmentSecurityModel.SwaComplete
                    ? SwaAttachmentCompleteType
                    : SwaAttachmentContentOnlyType;

                var seenEncCids = new HashSet<string>(StringComparer.Ordinal);
                long newRetained = 0;
                long newDisk = 0;

                for (int i = 0; i < encDescriptors.Count; i++)
                {
                    AttachmentEncryptionDescriptor desc = encDescriptors[i];
                    if (!string.Equals(desc.TypeUri, expectedSwaType, StringComparison.Ordinal))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_ENCRYPTION_TYPE_MISMATCH");
                    if (!seenEncCids.Add(desc.ContentId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_ENCRYPTION_CID");
                    if (!stagedAttachments.TryGetValue(desc.ContentId, out StagedAttachment? cipherPart))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "CXML_ATT_MISSING_CONTENT_ID");

                    StagedAttachment decryptedPart = await DecryptStagedAttachmentAsync(
                        cipherPart,
                        desc,
                        options.Profile,
                        options.DecryptionKeyResolver,
                        options.KeyMaterialResolver,
                        options.Limits,
                        newRetained,
                        newDisk,
                        cancellationToken).ConfigureAwait(false);

                    newRetained += decryptedPart.RetainedMemoryBytes;
                    newDisk += decryptedPart.DiskStagingBytes;
                    cipherPart.Dispose();
                    stagedAttachments[desc.ContentId] = decryptedPart;
                }

                retainedMem = newRetained;
                diskStaging = newDisk;

                // Remove the verified attachment <xenc:EncryptedData> sibling descriptors from <wsse:Security>
                // (siblings never alter ancestor namespaces) before verifying XMLDSig.
                byte[] soapWithoutEncDescs = RemoveRangesDescending(soapRootBytes, encDescriptors);
                CryptographicOperations.ZeroMemory(soapRootBytes);
                soapRootBytes = null;

                if (options.Profile.EncryptSoapBody)
                {
                    try
                    {
                        workingSoapBytes = DecryptSoapBodyWithSecurityIsolated(
                            soapWithoutEncDescs,
                            options.DecryptionKeyResolver,
                            options.KeyMaterialResolver,
                            options.Profile.SoapProfile,
                            options.Limits.XmlLimits,
                            cancellationToken);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(soapWithoutEncDescs);
                    }
                }
                else
                {
                    workingSoapBytes = soapWithoutEncDescs;
                }
            }

            // Stage 4: Strict SOAP 1.2 + multi-reference XMLDSig verification over BOTH SOAP targets AND ALL cid: attachments atomically!
            // Full holdback: if ANY attachment digest fails, ValidateMultipartAsync throws and disposes/deletes ALL staged parts!
            stage = "signature";
            SoapHeaderSummary hdrs = InspectSoapForAttachmentVerify(workingSoapBytes, options.Profile.SoapProfile, options.Limits.XmlLimits, enforceMustUnderstand: true, cancellationToken);
            if (hdrs.TotalEncryptedDataCount > 0 || hdrs.TotalEncryptedKeyCount > 0)
            {
                throw SecurityFailures.Create(
                    XmlSecurityFailureKind.ProfileMismatch,
                    options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly
                        ? "CXML_ATT_UNEXPECTED_ENCRYPTION"
                        : "CXML_WSSEC_RESIDUAL_ENCRYPTION");
            }

            var expectedRefs = new List<XmlExpectedReference>(6 + stagedAttachments.Count)
            {
                XmlExpectedReference.ForIdentifiedElement(TimestampTargetSelector),
                XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector),
            };
            if (hdrs.ActionId is not null) expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(ActionTargetSelector));
            if (hdrs.ToId is not null) expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(ToTargetSelector));
            if (hdrs.MessageIdId is not null) expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(MessageIdTargetSelector));
            if (hdrs.RelatesToId is not null) expectedRefs.Add(XmlExpectedReference.ForIdentifiedElement(RelatesToTargetSelector));

            var verifyStreamsToDispose = new List<Stream>(stagedAttachments.Count);
            VerifiedXmlSignatureBundle bundle;
            try
            {
                for (int i = 0; i < attachmentOrder.Count; i++)
                {
                    string cid = attachmentOrder[i];
                    StagedAttachment part = stagedAttachments[cid];
                    Stream s = part.OpenReadStream();
                    if (options.Profile.Model == SoapAttachmentSecurityModel.SwaComplete)
                    {
                        // Track pure payload SHA-256 while hashing canonical headers + payload in a single pass!
                        var payloadHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        payloadHashTrackers[cid] = payloadHasher;
                        Stream hashingContent = new HashingReadStream(s, payloadHasher);
                        byte[] canonicalHdrs = BuildCanonicalProtectedHeadersUtf8(part.Headers, options.Profile.ProtectedMimeHeaders);
                        s = new XmlPrefixedReadStream(canonicalHdrs, hashingContent, leaveOpen: false);
                    }
                    verifyStreamsToDispose.Add(s);
                    expectedRefs.Add(XmlExpectedReference.ForDetachedResource(
                        XmlDetachedResource.ForAttachmentContentId("cid:" + cid, s)));
                }

                XmlSecurityLimits verifyLimits = CreateAttachmentCryptoLimits(options.Limits);
                bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
                    workingSoapBytes,
                    expectedRefs,
                    SecurityParentSelector,
                    options.SignerTrustPolicy,
                    new XmlVerificationOptions
                    {
                        Profile = options.Profile.SoapProfile.SignatureProfile,
                        Limits = verifyLimits,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                for (int i = 0; i < verifyStreamsToDispose.Count; i++)
                    verifyStreamsToDispose[i].Dispose();
            }

            using (bundle)
            {
                stage = "policy";
                DateTimeOffset nowUtc = options.TimeProvider.GetUtcNow();

                VerifiedXmlReference tsRef = FindRef(bundle, "#" + hdrs.TimestampId);
                VerifiedXmlReference bodyRef = FindRef(bundle, "#" + hdrs.BodyId);

                (DateTimeOffset createdUtc, DateTimeOffset expiresUtc) = WsSecurityXmlHelpers.ParseAndValidateTimestamp(
                    tsRef.XmlSelection!,
                    options.Profile.SoapProfile.MaxTimestampLifetime,
                    options.ClockSkew,
                    nowUtc,
                    options.Limits.XmlLimits);

                string? verifiedAction = hdrs.ActionId is not null
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindRef(bundle, "#" + hdrs.ActionId).XmlSelection!, options.Limits.XmlLimits, "CXML_WSSEC_INVALID_ACTION")
                    : null;
                string? verifiedTo = hdrs.ToId is not null
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindRef(bundle, "#" + hdrs.ToId).XmlSelection!, options.Limits.XmlLimits, "CXML_WSSEC_INVALID_TO")
                    : null;
                string? verifiedMsgId = hdrs.MessageIdId is not null
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindRef(bundle, "#" + hdrs.MessageIdId).XmlSelection!, options.Limits.XmlLimits, "CXML_WSSEC_INVALID_MESSAGE_ID")
                    : null;
                string? verifiedRelatesTo = hdrs.RelatesToId is not null
                    ? WsSecurityXmlHelpers.ReadVerifiedLeafElementText(FindRef(bundle, "#" + hdrs.RelatesToId).XmlSelection!, options.Limits.XmlLimits, "CXML_WSSEC_INVALID_RELATES_TO")
                    : null;

                if (options.AllowedActions.Count > 0 && (verifiedAction is null || !ContainsOrdinal(options.AllowedActions, verifiedAction)))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_ACTION_NOT_ALLOWED");
                if (options.AllowedRecipients.Count > 0 && (verifiedTo is null || !ContainsOrdinal(options.AllowedRecipients, verifiedTo)))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_RECIPIENT_NOT_ALLOWED");

                byte[]? verifiedBodyBytes = null;
                byte[][]? verifiedHeaderArray = null;
                List<byte[]>? verifiedHeaders = null;
                ImmutableArray<VerifiedSoapAttachment> materializedAttachments = default;
                ImmutableArray<VerifiedSoapAttachment>.Builder? verifiedAttachments = null;
                bool ownershipTransferred = false;
                try
                {
                    verifiedBodyBytes = bodyRef.XmlSelection!.ToUtf8Bytes();
                    Dictionary<string, string?> docIdByCid;

                    // Stage 5: For MTOM/XOP, enforce exact 1-to-1 bijection between verified <xop:Include href="cid:..."/>
                    // inside the verified <s:Body> and verified MIME parts, and bind enclosing <Document id="..."> metadata!
                    if (options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
                    {
                        docIdByCid = VerifyMtomXopBindings(verifiedBodyBytes, stagedAttachments.Keys, options.Limits.XmlLimits);
                    }
                    else
                    {
                        docIdByCid = new Dictionary<string, string?>(stagedAttachments.Count, StringComparer.Ordinal);
                        foreach (string cid in stagedAttachments.Keys)
                            docIdByCid[cid] = null;
                    }

                    // Stage 6: Atomic replay check.
                    stage = "replay";
                    string replayDisc = !string.IsNullOrEmpty(verifiedMsgId)
                        ? verifiedMsgId
                        : string.Concat(createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), "\0", Convert.ToHexString(bodyRef.DigestBytes.Span));
                    string keyHash = BoundedMemoryReplayCache.ComputeHashedKey(bundle.Signer.ThumbprintSha256, replayDisc);
                    replayKeyHash = keyHash;

                    DateTimeOffset replayExp = DateTimeOffset.MaxValue - expiresUtc <= options.ClockSkew
                        ? DateTimeOffset.MaxValue
                        : expiresUtc + options.ClockSkew;

                    XmlReplayCheckResult replayResult;
                    try
                    {
                        replayResult = await options.ReplayCache.CheckAndRecordAsync(keyHash, replayExp, nowUtc, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_WSSEC_REPLAY_CACHE_UNAVAILABLE", ex);
                    }
                    if (replayResult == XmlReplayCheckResult.Replayed)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "CXML_WSSEC_REPLAY_DETECTED");
                    if (replayResult != XmlReplayCheckResult.Accepted)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "CXML_WSSEC_REPLAY_CACHE_UNAVAILABLE");

                    // Stage 7: Only NOW materialize VerifiedSoapAttachment instances and transfer ownership!
                    verifiedAttachments = ImmutableArray.CreateBuilder<VerifiedSoapAttachment>(attachmentOrder.Count);
                    for (int i = 0; i < attachmentOrder.Count; i++)
                    {
                        string cid = attachmentOrder[i];
                        StagedAttachment part = stagedAttachments[cid];
                        byte[] payloadSha256 = payloadHashTrackers.TryGetValue(cid, out IncrementalHash? ph)
                            ? ph.GetHashAndReset()
                            : FindRef(bundle, "cid:" + cid).DigestBytes.ToArray();

                        string? docId = docIdByCid.TryGetValue(cid, out string? d) ? d : null;
                        verifiedAttachments.Add(part.TransferToVerified(
                            docId,
                            payloadSha256,
                            wasEncrypted: options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt));
                    }

                    foreach (IncrementalHash ph in payloadHashTrackers.Values)
                        ph.Dispose();
                    payloadHashTrackers.Clear();

                    var claims = new List<Claim>(3)
                    {
                        new(ClaimTypes.Thumbprint, bundle.Signer.ThumbprintSha256, ClaimValueTypes.String, bundle.Signer.Subject ?? bundle.Signer.ThumbprintSha256),
                    };
                    if (!string.IsNullOrEmpty(bundle.Signer.Subject))
                    {
                        claims.Add(new(ClaimTypes.X500DistinguishedName, bundle.Signer.Subject, ClaimValueTypes.String, bundle.Signer.Subject));
                        claims.Add(new(ClaimTypes.Name, bundle.Signer.Subject, ClaimValueTypes.String, bundle.Signer.Subject));
                    }
                    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "WsSecurityAttachmentX509"));

                    var soapCtx = new AuthenticatedWsSecurityContext(
                        options.Profile.SoapProfile.Name,
                        options.Profile.EncryptSoapBody,
                        bundle.Signer,
                        principal,
                        verifiedAction,
                        verifiedTo,
                        verifiedMsgId,
                        verifiedRelatesTo,
                        createdUtc,
                        expiresUtc,
                        keyHash,
                        xuaContext: null,
                        verifiedSignatureAlgorithmUri: bundle.AlgorithmUri,
                        verifiedSecurityTier: bundle.SecurityTier);

                    verifiedHeaders = [];
                    if (hdrs.ActionId is not null)
                        verifiedHeaders.Add(FindRef(bundle, "#" + hdrs.ActionId).XmlSelection!.ToUtf8Bytes());
                    if (hdrs.ToId is not null)
                        verifiedHeaders.Add(FindRef(bundle, "#" + hdrs.ToId).XmlSelection!.ToUtf8Bytes());
                    if (hdrs.MessageIdId is not null)
                        verifiedHeaders.Add(FindRef(bundle, "#" + hdrs.MessageIdId).XmlSelection!.ToUtf8Bytes());
                    if (hdrs.RelatesToId is not null)
                        verifiedHeaders.Add(FindRef(bundle, "#" + hdrs.RelatesToId).XmlSelection!.ToUtf8Bytes());
                    verifiedHeaderArray = [.. verifiedHeaders];

                    var validatedEnv = new ValidatedSoapEnvelope(
                        soapCtx,
                        workingSoapBytes,
                        verifiedBodyBytes,
                        hdrs.SecurityStart,
                        hdrs.SecurityEnd,
                        verifiedHeaderArray,
                        options.Limits.XmlLimits);

                    materializedAttachments = verifiedAttachments.MoveToImmutable();
                    var pkg = new ValidatedSoapAttachmentPackage(
                        options.Profile.Name,
                        options.Profile.Model,
                        validatedEnv,
                        materializedAttachments,
                        diskStaging,
                        retainedMem);

                    // Ownership transferred only after final package construction succeeds.
                    ownershipTransferred = true;
                    workingSoapBytes = null;
                    stagedAttachments.Clear();
                    return (pkg, "accepted", keyHash);
                }
                finally
                {
                    if (!ownershipTransferred)
                    {
                        if (!materializedAttachments.IsDefault)
                        {
                            for (int i = 0; i < materializedAttachments.Length; i++)
                                materializedAttachments[i].Dispose();
                        }
                        else if (verifiedAttachments is not null)
                        {
                            for (int i = 0; i < verifiedAttachments.Count; i++)
                                verifiedAttachments[i].Dispose();
                        }
                        if (verifiedHeaderArray is not null)
                        {
                            for (int i = 0; i < verifiedHeaderArray.Length; i++)
                                CryptographicOperations.ZeroMemory(verifiedHeaderArray[i]);
                        }
                        else if (verifiedHeaders is not null)
                        {
                            for (int i = 0; i < verifiedHeaders.Count; i++)
                                CryptographicOperations.ZeroMemory(verifiedHeaders[i]);
                        }
                        if (verifiedBodyBytes is not null)
                            CryptographicOperations.ZeroMemory(verifiedBodyBytes);
                    }
                }
            }
        }
        catch (XmlSecurityException ex)
        {
            throw new WsSecurityStageException(ex, stage, replayKeyHash);
        }
        finally
        {
            if (soapRootBytes is not null) CryptographicOperations.ZeroMemory(soapRootBytes);
            if (workingSoapBytes is not null) CryptographicOperations.ZeroMemory(workingSoapBytes);
            foreach (IncrementalHash ph in payloadHashTrackers.Values)
                ph.Dispose();
            foreach (StagedAttachment part in stagedAttachments.Values)
                part.Dispose();
        }
    }

    private static async ValueTask<ValidatedSoapAttachmentPackage> ValidateMultipartCoreAsync(
        Stream multipartStream,
        string contentTypeHeader,
        SoapAttachmentValidationOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            (ValidatedSoapAttachmentPackage pkg, _, _) = await ValidateMultipartWithStageAsync(
                multipartStream, contentTypeHeader, options, cancellationToken).ConfigureAwait(false);
            return pkg;
        }
        catch (WsSecurityStageException stageEx)
        {
            throw stageEx.InnerSecurityException;
        }
    }

    /// <summary>
    /// Normalizes a MIME Content-ID header or <c>cid:</c> URI into its bare identifier
    /// (stripping optional <c>cid:</c> prefix and angle brackets <c>&lt;...&gt;</c>).
    /// </summary>
    internal static string NormalizeContentIdToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            // Support both strict RFC 2392 cid: URIs and angle-bracketed cid:<...> forms used by some legacy SwA peers.
            if (XmlXopCid.TryParseCidHref(trimmed, out string? parsedHref))
                return parsedHref;
            string inner = trimmed[4..];
            return inner.Length >= 2 && inner[0] == '<' && inner[^1] == '>' &&
                   XmlXopCid.TryNormalizeHeaderContentId(inner, out string? parsedBracketed)
                ? parsedBracketed
                : string.Empty;
        }

        return XmlXopCid.TryNormalizeHeaderContentId(trimmed, out string? normalized)
            ? normalized
            : string.Empty;
    }

    /// <summary>
    /// Builds OASIS WS-Security SwA Profile 1.1.1 §5.3 canonicalized MIME headers for the configured protected header set.
    /// </summary>
    internal static byte[] BuildCanonicalProtectedHeadersUtf8(
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> protectedHeaderNames)
    {
        using var writer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        for (int i = 0; i < protectedHeaderNames.Count; i++)
        {
            string name = protectedHeaderNames[i];
            if (!headers.TryGetValue(name, out string? val) || val is null)
                continue;

            int nameMax = Encoding.UTF8.GetMaxByteCount(name.Length);
            Span<byte> nameDest = writer.GetSpan(nameMax);
            int nameWritten = Encoding.UTF8.GetBytes(name, nameDest);
            for (int j = 0; j < nameWritten; j++)
            {
                byte b = nameDest[j];
                if ((uint)(b - 'A') <= ('Z' - 'A'))
                    nameDest[j] = (byte)(b | 0x20);
            }
            writer.Advance(nameWritten);
            writer.Write(": "u8);

            // Unfold RFC 2822 header folding (\r\n followed by SP/HTAB) and trim surrounding whitespace.
            string unfolded = UnfoldHeaderValue(val);
            if (unfolded.Length > 0)
            {
                int valMax = Encoding.UTF8.GetMaxByteCount(unfolded.Length);
                int valWritten = Encoding.UTF8.GetBytes(unfolded, writer.GetSpan(valMax));
                writer.Advance(valWritten);
            }
            writer.Write("\r\n"u8);
        }
        writer.Write("\r\n"u8);
        return writer.ToArray();
    }


    internal static XmlSecurityLimits CreateAttachmentDescriptorLimits(SoapAttachmentLimits limits) =>
        limits.XmlLimits with
        {
            MaxEncryptedNodes = Math.Max(limits.XmlLimits.MaxEncryptedNodes, SaturatingAdd(limits.MaxParts, 2)),
        };

    internal static XmlSecurityLimits CreateAttachmentCryptoLimits(SoapAttachmentLimits limits)
    {
        long headerOverhead = Math.Max(limits.MaxHeaderBytesPerPart, 0L) + 4096L;
        long maxPartLong = limits.MaxDecodedBytesPerPart > long.MaxValue - headerOverhead
            ? long.MaxValue
            : limits.MaxDecodedBytesPerPart + headerOverhead;
        int maxPartInt = (int)Math.Clamp(maxPartLong, 1L, int.MaxValue);
        int effectiveInput = Math.Max(limits.XmlLimits.MaxInputBytes, maxPartInt);
        return new XmlSecurityLimits
        {
            MaxInputBytes = effectiveInput,
            MaxDepth = limits.XmlLimits.MaxDepth,
            MaxAttributesPerElement = limits.XmlLimits.MaxAttributesPerElement,
            MaxNamespaceBindings = limits.XmlLimits.MaxNamespaceBindings,
            MaxDecodedCharacters = limits.XmlLimits.MaxDecodedCharacters,
            MaxDecodedBase64Bytes = Math.Max(limits.XmlLimits.MaxDecodedBase64Bytes, maxPartInt),
            MaxExpandedCanonicalBytes = limits.XmlLimits.MaxExpandedCanonicalBytes,
            MaxReferences = Math.Max(limits.XmlLimits.MaxReferences, SaturatingAdd(limits.MaxParts, 8)),
            MaxTransformsPerReference = limits.XmlLimits.MaxTransformsPerReference,
            MaxIdsInDocument = limits.XmlLimits.MaxIdsInDocument,
            MaxEncryptedNodes = Math.Max(limits.XmlLimits.MaxEncryptedNodes, SaturatingAdd(limits.MaxParts, 2)),
            MaxAggregateWorkUnits = limits.XmlLimits.MaxAggregateWorkUnits,
        };
    }

    private static int SaturatingAdd(int value, int delta) =>
        (int)Math.Clamp((long)value + delta, 1L, int.MaxValue);

    private static VerifiedXmlReference FindRef(VerifiedXmlSignatureBundle bundle, string uri)
    {
        for (int i = 0; i < bundle.References.Count; i++)
        {
            if (string.Equals(bundle.References[i].ReferenceUri, uri, StringComparison.Ordinal))
                return bundle.References[i];
        }
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_WSSEC_REQUIRED_REFERENCE_MISSING");
    }


    private static bool ContainsOrdinal(IReadOnlyList<string> list, string target)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i], target, StringComparison.Ordinal)) return true;
        return false;
    }

}
