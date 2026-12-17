using System.Buffers;
using System.Buffers.Text;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Xml;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace System.Text.Xml.CoreWCF.Security;

/// <summary>
/// Bounded streaming multipart SOAP 1.2 attachment security processor supporting:
/// (1) OASIS WS-Security SwA Profile 1.1.1 content-only and complete (canonicalized MIME headers + content), and
/// (2) W3C MTOM/XOP binary-optimized explicit peer agreements (<c>xop:Include href="cid:..."</c>) with zero
/// Base64 string round-trips on the binary path, strict out-of-order non-seekable streaming, bounded disk spill,
/// full holdback until all parts authenticate, and guaranteed cleanup on failure or cancellation.
/// </summary>
public static class SoapAttachmentProcessor
{
    private const string XopNamespace = "http://www.w3.org/2004/08/xop/include";
    private const string XopMediaType = "application/xop+xml";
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
        ArgumentNullException.ThrowIfNull(options.Profile);
        ArgumentNullException.ThrowIfNull(options.SigningCredentials);
        ArgumentNullException.ThrowIfNull(options.Limits);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        options.Limits.Validate();

        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.EncryptionRecipient is null)
            throw new ArgumentException("EncryptionRecipient is required when ProtectionMode is SignThenEncrypt.", nameof(options));
        if (options.TimestampLifetime <= TimeSpan.Zero || options.TimestampLifetime > options.Profile.SoapProfile.MaxTimestampLifetime)
            throw new ArgumentOutOfRangeException(nameof(options), "TimestampLifetime must be positive and within MaxTimestampLifetime.");
        if (attachments.Count == 0)
            throw new ArgumentException("At least one attachment is required.", nameof(attachments));
        if (attachments.Count + 1 > options.Limits.MaxParts)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PARTS");

        string rootCid = NormalizeContentIdToken(options.RootContentId);
        if (rootCid.Length == 0)
            throw new ArgumentException("RootContentId cannot be empty.", nameof(options));

        string boundary = string.IsNullOrWhiteSpace(options.Boundary)
            ? "stx-att-" + Guid.NewGuid().ToString("N")
            : options.Boundary.Trim();
        if (boundary.Length > 128 || ContainsMimeControlOrQuote(boundary))
            throw new ArgumentException("Boundary contains invalid characters or exceeds 128 characters.", nameof(options));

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
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_CONTENT_ID");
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
                        contentStream = new PrefixedReadStream(canonicalHdrs, contentStream);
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
                var encDescriptorsBuf = new ArrayBufferWriter<byte>(stagedInputs.Count * 1024);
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

            if (options.PlaceAttachmentsBeforeRoot)
            {
                for (int i = 0; i < emitOrder.Count; i++)
                    await WriteAttachmentPartAsync(destination, boundary, stagedInputs[emitOrder[i]], cancellationToken).ConfigureAwait(false);
                await WriteRootPartAsync(destination, boundary, rootCid, rootPartType, finalSoap, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await WriteRootPartAsync(destination, boundary, rootCid, rootPartType, finalSoap, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < emitOrder.Count; i++)
                    await WriteAttachmentPartAsync(destination, boundary, stagedInputs[emitOrder[i]], cancellationToken).ConfigureAwait(false);
            }

            byte[] closing = Encoding.ASCII.GetBytes($"--{boundary}--\r\n");
            await destination.WriteAsync(closing, cancellationToken).ConfigureAwait(false);

            return options.Profile.Model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized
                ? $"multipart/related; type=\"{XopMediaType}\"; start=\"<{rootCid}>\"; boundary=\"{boundary}\"; start-info=\"{Soap12MediaType}\""
                : $"multipart/related; type=\"{Soap12MediaType}\"; start=\"<{rootCid}>\"; boundary=\"{boundary}\"";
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
        ArgumentNullException.ThrowIfNull(options.Profile);
        ArgumentNullException.ThrowIfNull(options.SignerTrustPolicy);
        ArgumentNullException.ThrowIfNull(options.ReplayCache);
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentNullException.ThrowIfNull(options.Limits);
        options.Limits.Validate();

        if (!multipartStream.CanRead)
            throw new ArgumentException("Multipart stream must be readable.", nameof(multipartStream));
        if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt && options.DecryptionKeyResolver is null)
            throw new ArgumentException("DecryptionKeyResolver is required when ProtectionMode is SignThenEncrypt.", nameof(options));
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
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_MISSING_ROOT_PART");
            if (stagedAttachments.Count == 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_MISSING_ATTACHMENTS");

            // Stage 3: Inspect SOAP 1.2 root envelope for attachment <xenc:EncryptedData><xenc:CipherData><xenc:CipherReference URI="cid:..."/> descriptors.
            stage = "attachment-decryption";
            List<AttachmentEncryptionDescriptor> encDescriptors = InspectAttachmentEncryptionDescriptors(
                soapRootBytes,
                options.Limits.XmlLimits,
                cancellationToken);

            if (options.Profile.ProtectionMode == WsSecurityProtectionMode.SignedOnly)
            {
                if (encDescriptors.Count > 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNEXPECTED_ENCRYPTION");
                workingSoapBytes = soapRootBytes;
                soapRootBytes = null;
            }
            else
            {
                if (encDescriptors.Count == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_ENCRYPTION_REQUIRED");
                if (encDescriptors.Count != stagedAttachments.Count)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_ENCRYPTION_COUNT_MISMATCH");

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
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_ENCRYPTION_TYPE_MISMATCH");
                    if (!seenEncCids.Add(desc.ContentId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_ENCRYPTION_CID");
                    if (!stagedAttachments.TryGetValue(desc.ContentId, out StagedAttachment? cipherPart))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "STX_ATT_MISSING_CONTENT_ID");

                    StagedAttachment decryptedPart = await DecryptStagedAttachmentAsync(
                        cipherPart,
                        desc,
                        options.Profile,
                        options.DecryptionKeyResolver!,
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
                            options.DecryptionKeyResolver!,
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
            SoapHeaderSummary hdrs = InspectSoapForAttachmentVerify(workingSoapBytes, options.Profile.SoapProfile, options.Limits.XmlLimits, cancellationToken);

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
                        s = new PrefixedReadStream(canonicalHdrs, hashingContent);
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

                (DateTimeOffset createdUtc, DateTimeOffset expiresUtc) = ParseTimestampFromSelection(
                    tsRef.XmlSelection!,
                    options.Profile.SoapProfile.MaxTimestampLifetime,
                    options.ClockSkew,
                    nowUtc,
                    options.Limits.XmlLimits);

                string? verifiedAction = hdrs.ActionId is not null
                    ? ReadLeafText(FindRef(bundle, "#" + hdrs.ActionId).XmlSelection!, options.Limits.XmlLimits, "STX_WSSEC_INVALID_ACTION")
                    : null;
                string? verifiedTo = hdrs.ToId is not null
                    ? ReadLeafText(FindRef(bundle, "#" + hdrs.ToId).XmlSelection!, options.Limits.XmlLimits, "STX_WSSEC_INVALID_TO")
                    : null;
                string? verifiedMsgId = hdrs.MessageIdId is not null
                    ? ReadLeafText(FindRef(bundle, "#" + hdrs.MessageIdId).XmlSelection!, options.Limits.XmlLimits, "STX_WSSEC_INVALID_MESSAGE_ID")
                    : null;
                string? verifiedRelatesTo = hdrs.RelatesToId is not null
                    ? ReadLeafText(FindRef(bundle, "#" + hdrs.RelatesToId).XmlSelection!, options.Limits.XmlLimits, "STX_WSSEC_INVALID_RELATES_TO")
                    : null;

                if (options.AllowedActions.Count > 0 && (verifiedAction is null || !ContainsOrdinal(options.AllowedActions, verifiedAction)))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_ACTION_NOT_ALLOWED");
                if (options.AllowedRecipients.Count > 0 && (verifiedTo is null || !ContainsOrdinal(options.AllowedRecipients, verifiedTo)))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_RECIPIENT_NOT_ALLOWED");

                byte[] verifiedBodyBytes = bodyRef.XmlSelection!.ToUtf8Bytes();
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
                    replayResult = options.ReplayCache.TryAdd(keyHash, replayExp, nowUtc);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_WSSEC_REPLAY_CACHE_UNAVAILABLE", ex);
                }
                if (replayResult == XmlReplayCheckResult.Replayed)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_REPLAY_DETECTED");
                if (replayResult != XmlReplayCheckResult.Accepted)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ConcurrencyLimitExceeded, "STX_WSSEC_REPLAY_CACHE_UNAVAILABLE");

                // Stage 7: Only NOW materialize VerifiedSoapAttachment instances and transfer ownership!
                var verifiedAttachments = ImmutableArray.CreateBuilder<VerifiedSoapAttachment>(attachmentOrder.Count);
                try
                {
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
                        xuaContext: null);

                    byte[] ownedSoap = workingSoapBytes;
                    workingSoapBytes = null;
                    var validatedEnv = new ValidatedSoapEnvelope(soapCtx, ownedSoap, verifiedBodyBytes, hdrs.SecurityStart, hdrs.SecurityEnd);

                    var pkg = new ValidatedSoapAttachmentPackage(
                        options.Profile.Name,
                        options.Profile.Model,
                        validatedEnv,
                        verifiedAttachments.MoveToImmutable(),
                        diskStaging,
                        retainedMem);

                    // Ownership transferred out of stagedAttachments.
                    stagedAttachments.Clear();
                    return (pkg, "accepted", keyHash);
                }
                catch
                {
                    for (int i = 0; i < verifiedAttachments.Count; i++)
                        verifiedAttachments[i].Dispose();
                    throw;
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
        string s = raw.Trim();
        if (s.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
            s = s[4..];
        if (s.Length >= 2 && s[0] == '<' && s[^1] == '>')
            s = s[1..^1];
        s = s.Trim();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] <= 0x20 || s[i] == 0x7F || s[i] == '<' || s[i] == '>')
                return string.Empty;
        }
        return s;
    }

    /// <summary>
    /// Builds OASIS WS-Security SwA Profile 1.1.1 §5.3 canonicalized MIME headers for the configured protected header set.
    /// </summary>
    internal static byte[] BuildCanonicalProtectedHeadersUtf8(
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> protectedHeaderNames)
    {
        var sb = new StringBuilder(256);
        for (int i = 0; i < protectedHeaderNames.Count; i++)
        {
            string name = protectedHeaderNames[i];
            if (!headers.TryGetValue(name, out string? val) || val is null)
                continue;

            // Unfold RFC 2822 header folding (\r\n followed by SP/HTAB) and trim surrounding whitespace.
            string unfolded = UnfoldHeaderValue(val);
            sb.Append(name.ToLowerInvariant()).Append(": ").Append(unfolded).Append("\r\n");
        }
        sb.Append("\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string UnfoldHeaderValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        bool inWs = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\r' or '\n' or ' ' or '\t')
            {
                if (!inWs && sb.Length > 0)
                {
                    sb.Append(' ');
                    inWs = true;
                }
            }
            else
            {
                sb.Append(c);
                inWs = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static (string Boundary, string StartCid, string RootType) ParseMultipartRelatedContentType(
        string contentTypeHeader,
        SoapAttachmentSecurityModel model)
    {
        if (!MediaTypeHeaderValue.TryParse(contentTypeHeader, out MediaTypeHeaderValue? media) ||
            !media.MediaType.Equals("multipart/related", StringComparison.OrdinalIgnoreCase))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_NOT_MULTIPART_RELATED");
        }

        string? boundary = GetQuotedParam(media, "boundary");
        string? startRaw = GetQuotedParam(media, "start");
        string? typeParam = GetQuotedParam(media, "type");
        string? startInfo = GetQuotedParam(media, "start-info");

        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_MISSING_BOUNDARY");

        string startCid = NormalizeContentIdToken(startRaw);
        if (startCid.Length == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_MISSING_START_CID");

        if (model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
        {
            if (!string.Equals(typeParam, XopMediaType, StringComparison.OrdinalIgnoreCase) ||
                (startInfo is not null && !startInfo.StartsWith(Soap12MediaType, StringComparison.OrdinalIgnoreCase)))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_MTOM_CONTENT_TYPE_REQUIRED");
            }
        }
        else if (typeParam is not null &&
            !typeParam.Equals(Soap12MediaType, StringComparison.OrdinalIgnoreCase) &&
            !typeParam.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNSUPPORTED_ROOT_TYPE");
        }

        return (boundary, startCid, typeParam ?? Soap12MediaType);
    }

    private static string? GetQuotedParam(MediaTypeHeaderValue media, string name)
    {
        string? found = null;
        for (int i = 0; i < media.Parameters.Count; i++)
        {
            NameValueHeaderValue p = media.Parameters[i];
            if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (found is not null)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_DUPLICATE_CT_PARAM");
            string raw = p.Value.HasValue ? p.Value.Value! : string.Empty;
            if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
                raw = raw[1..^1];
            found = raw;
        }
        return found;
    }

    private static async ValueTask<(byte[]? RootSoapBytes, long RetainedMemory, long DiskStaging)> ReadMultipartPartsAsync(
        Stream multipartStream,
        string boundary,
        string startCid,
        string expectedRootType,
        SoapAttachmentSecurityModel model,
        SoapAttachmentLimits limits,
        long cipherOverheadPerPart,
        Dictionary<string, StagedAttachment> attachments,
        List<string> attachmentOrder,
        CancellationToken cancellationToken)
    {
        long bodyLimit = Math.Max((limits.MaxDecodedBytesPerPart + cipherOverheadPerPart) * 2L, limits.XmlLimits.MaxInputBytes);
        var reader = new MultipartReader(boundary, multipartStream)
        {
            HeadersCountLimit = limits.MaxHeadersPerPart,
            HeadersLengthLimit = limits.MaxHeaderBytesPerPart,
            BodyLengthLimit = bodyLimit,
        };

        int partCount = 0;
        long totalDecoded = 0;
        long retainedMem = 0;
        long diskStaging = 0;
        byte[]? rootSoap = null;
        var seenCids = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MultipartSection? section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
                if (section is null)
                    break;

                partCount++;
                if (partCount > limits.MaxParts)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PARTS");

                if (section.Headers is null || section.Headers.Count > limits.MaxHeadersPerPart)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_HEADERS");

                var partHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int headerBytes = 0;
                foreach (var kv in section.Headers)
                {
                    if (kv.Value.Count != 1)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_DUPLICATE_MIME_HEADER");
                    string v = kv.Value[0] ?? string.Empty;
                    headerBytes += kv.Key.Length + v.Length + 4;
                    if (headerBytes > limits.MaxHeaderBytesPerPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_HEADER_BYTES");
                    partHeaders[kv.Key] = v;
                }

                if (!partHeaders.TryGetValue("Content-ID", out string? rawCid))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_MISSING_CONTENT_ID");
                string cid = NormalizeContentIdToken(rawCid);
                if (cid.Length == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_CONTENT_ID");
                if (!seenCids.Add(cid))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_CONTENT_ID");

                string partCt = partHeaders.TryGetValue("Content-Type", out string? ctVal) && !string.IsNullOrWhiteSpace(ctVal)
                    ? ctVal
                    : "application/octet-stream";

                SoapAttachmentTransferEncoding transferEnc = ParseTransferEncoding(
                    partHeaders.TryGetValue("Content-Transfer-Encoding", out string? teVal) ? teVal : null);

                if (string.Equals(cid, startCid, StringComparison.Ordinal))
                {
                    if (rootSoap is not null)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_ROOT_PART");
                    if (!MediaTypeHeaderValue.TryParse(partCt, out MediaTypeHeaderValue? rootMedia))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNSUPPORTED_ROOT_TYPE");
                    bool validRootMedia = model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized
                        ? rootMedia.MediaType.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase)
                        : (rootMedia.MediaType.Equals(expectedRootType, StringComparison.OrdinalIgnoreCase) ||
                           rootMedia.MediaType.Equals(Soap12MediaType, StringComparison.OrdinalIgnoreCase) ||
                           rootMedia.MediaType.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase));
                    if (!validRootMedia)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNSUPPORTED_ROOT_TYPE");

                    rootSoap = await ReadDecodedPartToByteArrayAsync(
                        section.Body,
                        transferEnc,
                        limits.XmlLimits.MaxInputBytes,
                        cancellationToken).ConfigureAwait(false);
                    totalDecoded += rootSoap.Length;
                    if (totalDecoded > limits.MaxAggregateDecodedBytes + (cipherOverheadPerPart * limits.MaxParts))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_AGGREGATE_BYTES");
                }
                else
                {
                    StagedAttachment staged = await StageDecodedPartFromStreamAsync(
                        cid,
                        partCt,
                        transferEnc,
                        partHeaders,
                        section.Body,
                        limits,
                        retainedMem,
                        diskStaging,
                        totalDecoded,
                        cancellationToken,
                        extraPartOverheadBytes: cipherOverheadPerPart).ConfigureAwait(false);

                    retainedMem += staged.RetainedMemoryBytes;
                    diskStaging += staged.DiskStagingBytes;
                    totalDecoded += staged.Length;
                    attachments[cid] = staged;
                    attachmentOrder.Add(cid);
                }
            }
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            if (ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_EXCEEDED", ex);
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_TRUNCATED_MULTIPART", ex);
        }
        catch (IOException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_TRUNCATED_MULTIPART", ex);
        }

        return (rootSoap, retainedMem, diskStaging);
    }

    private static SoapAttachmentTransferEncoding ParseTransferEncoding(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return SoapAttachmentTransferEncoding.Binary;
        string trimmed = value.Trim();
        if (trimmed.Equals("binary", StringComparison.OrdinalIgnoreCase)) return SoapAttachmentTransferEncoding.Binary;
        if (trimmed.Equals("8bit", StringComparison.OrdinalIgnoreCase)) return SoapAttachmentTransferEncoding.EightBit;
        if (trimmed.Equals("7bit", StringComparison.OrdinalIgnoreCase)) return SoapAttachmentTransferEncoding.SevenBit;
        if (trimmed.Equals("base64", StringComparison.OrdinalIgnoreCase)) return SoapAttachmentTransferEncoding.Base64;
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNSUPPORTED_TRANSFER_ENCODING");
    }

    private static async ValueTask<byte[]> ReadDecodedPartToByteArrayAsync(
        Stream body,
        SoapAttachmentTransferEncoding transferEncoding,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream(Math.Min(maxBytes, 16 * 1024));
        try
        {
            await CopyDecodedPartAsync(body, transferEncoding, ms, maxBytes, cancellationToken).ConfigureAwait(false);
            return ms.ToArray();
        }
        finally
        {
            if (ms.TryGetBuffer(out ArraySegment<byte> seg) && seg.Array is not null)
                CryptographicOperations.ZeroMemory(seg.AsSpan());
        }
    }

    private static async ValueTask<StagedAttachment> StageFromMemoryAsync(
        string cid,
        string contentType,
        SoapAttachmentTransferEncoding transferEncoding,
        Dictionary<string, string> headers,
        ReadOnlyMemory<byte> payload,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        long currentAggregateDecoded,
        CancellationToken cancellationToken,
        long extraPartOverheadBytes = 0)
    {
        if (payload.Length > limits.MaxDecodedBytesPerPart + extraPartOverheadBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PART_BYTES");
        if (currentAggregateDecoded + payload.Length > limits.MaxAggregateDecodedBytes + (extraPartOverheadBytes * limits.MaxParts))
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_AGGREGATE_BYTES");

        if (payload.Length <= limits.MaxInMemoryPartBytes &&
            currentRetainedMem + payload.Length <= limits.MaxRetainedMemoryBytes)
        {
            byte[] copy = payload.ToArray();
            return new StagedAttachment(cid, contentType, transferEncoding, headers, copy.Length, copy, tempFilePath: null);
        }

        if (currentDiskStaging + payload.Length > limits.MaxTotalStagingBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_STAGING_BYTES");

        string tempPath = CreateStagingFilePath(limits.StagingDirectory);
        try
        {
            using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true);
            await fs.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await fs.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            return new StagedAttachment(cid, contentType, transferEncoding, headers, payload.Length, memoryBytes: null, tempPath);
        }
        catch
        {
            VerifiedSoapAttachment.TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static async ValueTask<StagedAttachment> StageFromStreamAsync(
        string cid,
        string contentType,
        SoapAttachmentTransferEncoding transferEncoding,
        Dictionary<string, string> headers,
        Stream rawPayloadStream,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        long currentAggregateDecoded,
        CancellationToken cancellationToken)
    {
        return await StageDecodedPartFromStreamAsync(
            cid,
            contentType,
            SoapAttachmentTransferEncoding.Binary, // outbound PayloadStream is already raw decoded bytes
            headers,
            rawPayloadStream,
            limits,
            currentRetainedMem,
            currentDiskStaging,
            currentAggregateDecoded,
            cancellationToken,
            overrideTransferEncodingForEmit: transferEncoding).ConfigureAwait(false);
    }

    private static async ValueTask<StagedAttachment> StageDecodedPartFromStreamAsync(
        string cid,
        string contentType,
        SoapAttachmentTransferEncoding decodeTransferEncoding,
        Dictionary<string, string> headers,
        Stream source,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        long currentAggregateDecoded,
        CancellationToken cancellationToken,
        SoapAttachmentTransferEncoding? overrideTransferEncodingForEmit = null,
        long extraPartOverheadBytes = 0)
    {
        long maxAggregate = limits.MaxAggregateDecodedBytes + (extraPartOverheadBytes * limits.MaxParts);
        long maxAllowedPart = Math.Min(limits.MaxDecodedBytesPerPart + extraPartOverheadBytes, maxAggregate - currentAggregateDecoded);
        if (maxAllowedPart < 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_AGGREGATE_BYTES");

        long memBudgetRemaining = Math.Max(0, limits.MaxRetainedMemoryBytes - currentRetainedMem);
        long maxInMem = Math.Min(limits.MaxInMemoryPartBytes, memBudgetRemaining);
        long maxDiskRemaining = Math.Max(0, limits.MaxTotalStagingBytes - currentDiskStaging);

        MemoryStream? memSink = new(Math.Min((int)Math.Min(maxInMem, 16 * 1024), 16 * 1024));
        FileStream? fileSink = null;
        string? tempPath = null;
        long totalWritten = 0;

        try
        {
            await DecodeStreamToSpillableSinkAsync(
                source,
                decodeTransferEncoding,
                maxAllowedPart,
                async (ReadOnlyMemory<byte> chunk) =>
                {
                    if (totalWritten + chunk.Length > maxAllowedPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PART_BYTES");

                    if (fileSink is null && totalWritten + chunk.Length > maxInMem)
                    {
                        if (totalWritten + chunk.Length > maxDiskRemaining)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_STAGING_BYTES");

                        tempPath = CreateStagingFilePath(limits.StagingDirectory);
                        fileSink = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true);
                        if (memSink is not null && memSink.Length > 0)
                        {
                            if (memSink.TryGetBuffer(out ArraySegment<byte> existing) && existing.Array is not null)
                            {
                                await fileSink.WriteAsync(existing.AsMemory(), cancellationToken).ConfigureAwait(false);
                                CryptographicOperations.ZeroMemory(existing.AsSpan());
                            }
                            memSink.Dispose();
                            memSink = null;
                        }
                    }

                    if (fileSink is not null)
                    {
                        if (totalWritten + chunk.Length > maxDiskRemaining)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_STAGING_BYTES");
                        await fileSink.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        memSink!.Write(chunk.Span);
                    }

                    totalWritten += chunk.Length;
                },
                cancellationToken).ConfigureAwait(false);

            if (fileSink is not null)
            {
                await fileSink.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
                fileSink.Dispose();
                fileSink = null;
                return new StagedAttachment(
                    cid,
                    contentType,
                    overrideTransferEncodingForEmit ?? decodeTransferEncoding,
                    headers,
                    totalWritten,
                    memoryBytes: null,
                    tempPath);
            }

            byte[] memBytes = memSink!.ToArray();
            if (memSink.TryGetBuffer(out ArraySegment<byte> msSeg) && msSeg.Array is not null)
                CryptographicOperations.ZeroMemory(msSeg.AsSpan());
            memSink.Dispose();
            memSink = null;
            return new StagedAttachment(
                cid,
                contentType,
                overrideTransferEncodingForEmit ?? decodeTransferEncoding,
                headers,
                totalWritten,
                memBytes,
                tempFilePath: null);
        }
        catch
        {
            if (fileSink is not null)
                fileSink.Dispose();
            if (tempPath is not null)
                VerifiedSoapAttachment.TryDeleteTempFile(tempPath);
            if (memSink is not null)
            {
                if (memSink.TryGetBuffer(out ArraySegment<byte> msSeg) && msSeg.Array is not null)
                    CryptographicOperations.ZeroMemory(msSeg.AsSpan());
                memSink.Dispose();
            }
            throw;
        }
    }

    private static async ValueTask CopyDecodedPartAsync(
        Stream source,
        SoapAttachmentTransferEncoding encoding,
        Stream destination,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        long written = 0;
        await DecodeStreamToSpillableSinkAsync(
            source,
            encoding,
            maxBytes,
            async chunk =>
            {
                if (written + chunk.Length > maxBytes)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PART_BYTES");
                await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                written += chunk.Length;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask DecodeStreamToSpillableSinkAsync(
        Stream source,
        SoapAttachmentTransferEncoding encoding,
        long maxDecodedBytes,
        Func<ReadOnlyMemory<byte>, ValueTask> onDecodedChunk,
        CancellationToken cancellationToken)
    {
        byte[] readBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        byte[]? b64CleanBuf = encoding == SoapAttachmentTransferEncoding.Base64 ? ArrayPool<byte>.Shared.Rent(16 * 1024 + 4) : null;
        byte[]? b64OutBuf = encoding == SoapAttachmentTransferEncoding.Base64 ? ArrayPool<byte>.Shared.Rent(16 * 1024) : null;
        int b64Carry = 0;
        bool seenPadding = false;
        long totalOut = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(readBuf.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                if (encoding != SoapAttachmentTransferEncoding.Base64)
                {
                    if (encoding == SoapAttachmentTransferEncoding.SevenBit)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            if (readBuf[i] > 0x7F)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_7BIT");
                        }
                    }

                    totalOut += read;
                    if (totalOut > maxDecodedBytes)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PART_BYTES");
                    await onDecodedChunk(readBuf.AsMemory(0, read)).ConfigureAwait(false);
                }
                else
                {
                    int cleanLen = b64Carry;
                    for (int i = 0; i < read; i++)
                    {
                        byte b = readBuf[i];
                        if (b is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t')
                            continue;
                        if (seenPadding)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_BASE64");
                        b64CleanBuf![cleanLen++] = b;
                    }

                    int fullQuartets = (cleanLen / 4) * 4;
                    if (fullQuartets > 0)
                    {
                        ReadOnlySpan<byte> qSpan = b64CleanBuf!.AsSpan(0, fullQuartets);
                        int eqIdx = qSpan.IndexOf((byte)'=');
                        if (eqIdx >= 0)
                        {
                            if (eqIdx < fullQuartets - 2)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_BASE64");
                            seenPadding = true;
                        }

                        OperationStatus st = Base64.DecodeFromUtf8(qSpan, b64OutBuf!, out int consumed, out int written, isFinalBlock: true);
                        if (st != OperationStatus.Done || consumed != fullQuartets)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_BASE64");

                        totalOut += written;
                        if (totalOut > maxDecodedBytes)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_PART_BYTES");
                        if (written > 0)
                            await onDecodedChunk(b64OutBuf.AsMemory(0, written)).ConfigureAwait(false);

                        b64Carry = cleanLen - fullQuartets;
                        if (b64Carry > 0)
                            Buffer.BlockCopy(b64CleanBuf!, fullQuartets, b64CleanBuf!, 0, b64Carry);
                    }
                    else
                    {
                        b64Carry = cleanLen;
                    }
                }
            }

            if (encoding == SoapAttachmentTransferEncoding.Base64 && b64Carry != 0)
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_BASE64");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(readBuf.AsSpan(0, 16 * 1024));
            ArrayPool<byte>.Shared.Return(readBuf);
            if (b64CleanBuf is not null)
            {
                CryptographicOperations.ZeroMemory(b64CleanBuf);
                ArrayPool<byte>.Shared.Return(b64CleanBuf);
            }
            if (b64OutBuf is not null)
            {
                CryptographicOperations.ZeroMemory(b64OutBuf);
                ArrayPool<byte>.Shared.Return(b64OutBuf);
            }
        }
    }

    private static async ValueTask<(StagedAttachment Encrypted, byte[] EncryptedDataUtf8)> EncryptStagedAttachmentAsync(
        StagedAttachment plain,
        SoapAttachmentSecurityProfile profile,
        string swaTypeUri,
        XmlEncryptionRecipient recipient,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        long currentAggregateEncoded,
        CancellationToken cancellationToken)
    {
        byte[] cek = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(GcmNonceBytes);
        byte[] tag = new byte[GcmTagBytes];
        byte[]? plaintextBytes = null;
        byte[]? cipherPayload = null;
        byte[]? wrappedCek = null;

        try
        {
            byte[] headerPrefix = profile.Model == SoapAttachmentSecurityModel.SwaComplete
                ? BuildCanonicalProtectedHeadersUtf8(plain.Headers, profile.ProtectedMimeHeaders)
                : [];

            int plainTotalLen = checked((int)(headerPrefix.Length + plain.Length));
            plaintextBytes = new byte[plainTotalLen];
            if (headerPrefix.Length > 0)
                headerPrefix.CopyTo(plaintextBytes, 0);

            using (Stream src = plain.OpenReadStream())
            {
                int offset = headerPrefix.Length;
                while (offset < plainTotalLen)
                {
                    int n = await src.ReadAsync(plaintextBytes.AsMemory(offset, plainTotalLen - offset), cancellationToken).ConfigureAwait(false);
                    if (n == 0) break;
                    offset += n;
                }
                if (offset != plainTotalLen)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_TRUNCATED_PART");
            }

            // Raw binary IV[12] || Ciphertext || Tag[16] — zero Base64 wire expansion on attachment part!
            cipherPayload = new byte[GcmNonceBytes + plainTotalLen + GcmTagBytes];
            nonce.CopyTo(cipherPayload, 0);
            using (var gcm = new AesGcm(cek, GcmTagBytes))
            {
                gcm.Encrypt(
                    nonce,
                    plaintextBytes,
                    cipherPayload.AsSpan(GcmNonceBytes, plainTotalLen),
                    cipherPayload.AsSpan(GcmNonceBytes + plainTotalLen, GcmTagBytes));
            }

            RSA recipientRsa = recipient.RsaPublicKey
                ?? (recipient.Certificate?.GetRSAPublicKey()
                    ?? throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedProvider, "STX_SEC_NO_RSA_PUBLIC_KEY"));
            bool disposeRsa = recipient.RsaPublicKey is null;
            try
            {
                if (recipientRsa.KeySize < 2048)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_SEC_KEY_SIZE_TOO_SMALL");
                wrappedCek = recipientRsa.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
            }
            finally
            {
                if (disposeRsa)
                    recipientRsa.Dispose();
            }

            byte[] encXmlUtf8 = BuildAttachmentEncryptedDataUtf8(swaTypeUri, recipient.KeyName, wrappedCek, plain.ContentId);

            var encHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = "application/octet-stream",
                ["Content-ID"] = $"<{plain.ContentId}>",
            };

            long cipherOverhead = (long)limits.MaxHeaderBytesPerPart + GcmNonceBytes + GcmTagBytes;
            StagedAttachment stagedCipher = await StageFromMemoryAsync(
                plain.ContentId,
                "application/octet-stream",
                SoapAttachmentTransferEncoding.Binary,
                encHeaders,
                cipherPayload,
                limits,
                currentRetainedMem,
                currentDiskStaging,
                currentAggregateEncoded,
                cancellationToken,
                extraPartOverheadBytes: cipherOverhead).ConfigureAwait(false);

            return (stagedCipher, encXmlUtf8);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            if (plaintextBytes is not null) CryptographicOperations.ZeroMemory(plaintextBytes);
            if (cipherPayload is not null) CryptographicOperations.ZeroMemory(cipherPayload);
            if (wrappedCek is not null) CryptographicOperations.ZeroMemory(wrappedCek);
        }
    }

    private static async ValueTask<StagedAttachment> DecryptStagedAttachmentAsync(
        StagedAttachment cipherPart,
        AttachmentEncryptionDescriptor descriptor,
        SoapAttachmentSecurityProfile profile,
        IXmlDecryptionKeyResolver keyResolver,
        SoapAttachmentLimits limits,
        long currentRetainedMem,
        long currentDiskStaging,
        CancellationToken cancellationToken)
    {
        if (cipherPart.Length < GcmNonceBytes + GcmTagBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

        var hint = new XmlEncryptedKeyHint(descriptor.KeyName, ReadOnlyMemory<byte>.Empty);
        if (!keyResolver.TryResolveKey(hint, out XmlResolvedDecryptionKey resolved) || resolved.PrivateKey is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

        byte[] cek = new byte[32];
        byte[]? cipherBytes = null;
        byte[]? plainBytes = null;

        try
        {
            try
            {
                if (resolved.PrivateKey.KeySize < 2048 ||
                    !resolved.PrivateKey.TryDecrypt(descriptor.WrappedCek, cek, RSAEncryptionPadding.OaepSHA256, out int cekLen) ||
                    cekLen != 32)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                }
            }
            catch (CryptographicException ex)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex);
            }

            int cipherLen = checked((int)cipherPart.Length);
            cipherBytes = new byte[cipherLen];
            using (Stream src = cipherPart.OpenReadStream())
            {
                int off = 0;
                while (off < cipherLen)
                {
                    int n = await src.ReadAsync(cipherBytes.AsMemory(off, cipherLen - off), cancellationToken).ConfigureAwait(false);
                    if (n == 0) break;
                    off += n;
                }
                if (off != cipherLen)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
            }

            int bodyLen = cipherLen - GcmNonceBytes - GcmTagBytes;
            plainBytes = new byte[bodyLen];
            try
            {
                using var gcm = new AesGcm(cek, GcmTagBytes);
                gcm.Decrypt(
                    cipherBytes.AsSpan(0, GcmNonceBytes),
                    cipherBytes.AsSpan(GcmNonceBytes, bodyLen),
                    cipherBytes.AsSpan(GcmNonceBytes + bodyLen, GcmTagBytes),
                    plainBytes);
            }
            catch (CryptographicException ex)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex);
            }

            if (profile.Model == SoapAttachmentSecurityModel.SwaComplete)
            {
                var restoredHeaders = new Dictionary<string, string>(cipherPart.Headers, StringComparer.OrdinalIgnoreCase);
                int contentOffset;
                if (plainBytes.AsSpan().StartsWith("\r\n"u8))
                {
                    // Empty canonical protected header block (when no protected headers were present).
                    contentOffset = 2;
                }
                else
                {
                    int splitIdx = plainBytes.AsSpan().IndexOf("\r\n\r\n"u8);
                    if (splitIdx < 0 || splitIdx > limits.MaxHeaderBytesPerPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                    string headerBlock = Encoding.UTF8.GetString(plainBytes.AsSpan(0, splitIdx));
                    string[] lines = headerBlock.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length > limits.MaxHeadersPerPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_ATT_LIMIT_HEADERS");

                    for (int i = 0; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon <= 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");
                        string hName = lines[i][..colon].Trim();
                        string hVal = lines[i][(colon + 1)..].Trim();
                        restoredHeaders[hName] = hVal;
                    }
                    contentOffset = splitIdx + 4;
                }

                string restoredCt = restoredHeaders.TryGetValue("Content-Type", out string? ct) ? ct : "application/octet-stream";
                return await StageFromMemoryAsync(
                    cipherPart.ContentId,
                    restoredCt,
                    SoapAttachmentTransferEncoding.Binary,
                    restoredHeaders,
                    plainBytes.AsMemory(contentOffset, plainBytes.Length - contentOffset),
                    limits,
                    currentRetainedMem,
                    currentDiskStaging,
                    currentAggregateDecoded: 0,
                    cancellationToken).ConfigureAwait(false);
            }

            return await StageFromMemoryAsync(
                cipherPart.ContentId,
                cipherPart.ContentType,
                SoapAttachmentTransferEncoding.Binary,
                new Dictionary<string, string>(cipherPart.Headers, StringComparer.OrdinalIgnoreCase),
                plainBytes,
                limits,
                currentRetainedMem,
                currentDiskStaging,
                currentAggregateDecoded: 0,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (resolved.OwnsKey)
                resolved.PrivateKey.Dispose();
            CryptographicOperations.ZeroMemory(cek);
            if (cipherBytes is not null) CryptographicOperations.ZeroMemory(cipherBytes);
            if (plainBytes is not null) CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private static List<AttachmentEncryptionDescriptor> InspectAttachmentEncryptionDescriptors(
        ReadOnlySpan<byte> soapUtf8,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int StartOff)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var descriptors = new List<AttachmentEncryptionDescriptor>(4);

        bool inSecEncData = false;
        int secEncDepth = -1;
        int secEncStart = -1;
        string? curType = null;
        string? curContentAlg = null;
        string? curKeyMgmtAlg = null;
        string? curDigestAlg = null;
        string? curMgfAlg = null;
        string? curKeyName = null;
        string? curCipherRefUri = null;
        string? curWrappedCekB64 = null;
        int contentAlgCount = 0, outerKeyInfoCount = 0, encKeyCount = 0, keyMgmtCount = 0, digestCount = 0, mgfCount = 0;
        int innerKeyInfoCount = 0, keyNameCount = 0, keyCipherDataCount = 0, keyCipherValCount = 0, outerCipherDataCount = 0, cipherRefCount = 0;
        int textRole = 0; // 1 = KeyName, 2 = CipherValue
        int textDepth = -1;
        var leafSb = new StringBuilder(512);
        long workUnits = 0;
        long decodedChars = 0;
        int maxLeafChars = (int)Math.Min((long)limits.MaxDecodedBase64Bytes * 2L, 16 * 1024);

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    if (inSecEncData && textRole != 0)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_UNEXPECTED_CHILD_IN_LEAF");

                    int startOff = checked((int)reader.TokenStartIndex);
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        decodedChars += av.Length;
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        }
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                        }
                        else
                            rawAttrs.Add((al, ap, av));
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);

                    if (!inSecEncData && depth == 4 &&
                        stack.Count == 3 &&
                        string.Equals(stack[0].Local, "Envelope", StringComparison.Ordinal) &&
                        string.Equals(stack[0].Ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) &&
                        string.Equals(stack[1].Local, "Header", StringComparison.Ordinal) &&
                        string.Equals(stack[1].Ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) &&
                        string.Equals(stack[2].Local, "Security", StringComparison.Ordinal) &&
                        string.Equals(stack[2].Ns, WsSecuritySoapProtector.WsseNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "EncryptedData", StringComparison.Ordinal) &&
                        string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
                    {
                        inSecEncData = true;
                        secEncDepth = depth;
                        secEncStart = startOff;
                        curType = GetUnqualifiedAttr(rawAttrs, "Type");
                        curContentAlg = null;
                        curKeyMgmtAlg = null;
                        curDigestAlg = null;
                        curMgfAlg = null;
                        curKeyName = null;
                        curCipherRefUri = null;
                        curWrappedCekB64 = null;
                        contentAlgCount = outerKeyInfoCount = encKeyCount = keyMgmtCount = digestCount = mgfCount = 0;
                        innerKeyInfoCount = keyNameCount = keyCipherDataCount = keyCipherValCount = outerCipherDataCount = cipherRefCount = 0;
                    }
                    else if (inSecEncData)
                    {
                        string parentLocal = stack[^1].Local;
                        string parentNs = stack[^1].Ns;
                        int relDepth = depth - secEncDepth;

                        // Strict XML Encryption 1.1 child allowlisting (rejects OAEPparams, RetrievalMethod, nested EncryptedKey, duplicates).
                        if (relDepth == 1 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptedData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                if (++contentAlgCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curContentAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                            {
                                if (++outerKeyInfoCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                if (++outerCipherDataCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "CipherData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherReference", StringComparison.Ordinal))
                            {
                                if (++cipherRefCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curCipherRefUri = GetUnqualifiedAttr(rawAttrs, "URI");
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 2 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "KeyInfo", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptedKey", StringComparison.Ordinal))
                            {
                                if (++encKeyCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 3 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptedKey", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptionMethod", StringComparison.Ordinal))
                            {
                                if (++keyMgmtCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curKeyMgmtAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyInfo", StringComparison.Ordinal))
                            {
                                if (++innerKeyInfoCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherData", StringComparison.Ordinal))
                            {
                                if (++keyCipherDataCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "EncryptionMethod", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "DigestMethod", StringComparison.Ordinal))
                            {
                                if (++digestCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curDigestAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEnc11Namespace, StringComparison.Ordinal) && string.Equals(local, "MGF", StringComparison.Ordinal))
                            {
                                if (++mgfCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                curMgfAlg = GetUnqualifiedAttr(rawAttrs, "Algorithm");
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "KeyInfo", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlDsigNamespace, StringComparison.Ordinal) && string.Equals(local, "KeyName", StringComparison.Ordinal))
                            {
                                if (++keyNameCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 1;
                                textDepth = depth;
                                leafSb.Clear();
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else if (relDepth == 4 && string.Equals(parentNs, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(parentLocal, "CipherData", StringComparison.Ordinal))
                        {
                            if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "CipherValue", StringComparison.Ordinal))
                            {
                                if (++keyCipherValCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                                textRole = 2;
                                textDepth = depth;
                                leafSb.Clear();
                            }
                            else
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                            }
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }
                    }

                    stack.Add((local, ns, startOff));
                    continue;
                }

                if (inSecEncData && textRole != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                {
                    string chunk = reader.GetString();
                    decodedChars += chunk.Length;
                    if (decodedChars > limits.MaxDecodedCharacters)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");
                    if (leafSb.Length + chunk.Length > maxLeafChars)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_BASE64_BYTES");
                    leafSb.Append(chunk);
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (inSecEncData && textRole != 0 && depth == textDepth)
                    {
                        if (textRole == 1) curKeyName = leafSb.ToString().Trim();
                        else if (textRole == 2) curWrappedCekB64 = leafSb.ToString().Trim();
                        textRole = 0;
                        textDepth = -1;
                    }

                    if (inSecEncData && depth == secEncDepth)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        if (cipherRefCount != 1 || curCipherRefUri is null || !curCipherRefUri.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_EXTERNAL_CIPHER_REF");

                        string cid = NormalizeContentIdToken(curCipherRefUri);
                        if (cid.Length == 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_ATT_INVALID_CONTENT_ID");

                        if (contentAlgCount != 1 || outerKeyInfoCount != 1 || encKeyCount != 1 || keyMgmtCount != 1 ||
                            digestCount != 1 || mgfCount != 1 || keyCipherDataCount != 1 || keyCipherValCount != 1 ||
                            outerCipherDataCount != 1)
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_SEC_UNEXPECTED_ENC_STRUCTURE");
                        }

                        if (!string.Equals(curContentAlg, XmlSecurityAlgorithmUris.Aes256Gcm, StringComparison.Ordinal) ||
                            !string.Equals(curKeyMgmtAlg, XmlSecurityAlgorithmUris.RsaOaep11, StringComparison.Ordinal) ||
                            !string.Equals(curDigestAlg, XmlSecurityAlgorithmUris.Sha256, StringComparison.Ordinal) ||
                            !string.Equals(curMgfAlg, XmlSecurityAlgorithmUris.Mgf1Sha256, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.UnsupportedAlgorithm, "STX_ATT_UNSUPPORTED_ENCRYPTION_ALG");
                        }

                        if (string.IsNullOrWhiteSpace(curWrappedCekB64))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED");

                        byte[] wrapped;
                        try { wrapped = Convert.FromBase64String(curWrappedCekB64); }
                        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_SEC_DECRYPTION_FAILED", ex); }

                        descriptors.Add(new AttachmentEncryptionDescriptor(
                            cid,
                            curType ?? string.Empty,
                            curKeyName,
                            wrapped,
                            secEncStart,
                            endOff));
                        inSecEncData = false;
                        secEncDepth = -1;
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
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        return descriptors;
    }

    private static Dictionary<string, string?> VerifyMtomXopBindings(
        ReadOnlySpan<byte> verifiedBodyUtf8,
        IEnumerable<string> verifiedAttachmentCids,
        XmlSecurityLimits limits)
    {
        var expectedCids = new HashSet<string>(verifiedAttachmentCids, StringComparer.Ordinal);
        var docIdByCid = new Dictionary<string, string?>(expectedCids.Count, StringComparer.Ordinal);
        var seenDocIds = new HashSet<string>(StringComparer.Ordinal);
        var boundDocIds = new HashSet<string>(StringComparer.Ordinal);

        int postC14nMaxAttrs = (int)Math.Min((long)limits.MaxAttributesPerElement + limits.MaxNamespaceBindings, int.MaxValue);
        var reader = new Utf8XmlReader(verifiedBodyUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = postC14nMaxAttrs,
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        }));

        var stack = new List<(string Local, string Ns, string? DocId, bool IsXopInclude)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);

        try
        {
            bool more = reader.Read();
            while (more)
            {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                if (stack.Count > 0 && stack[^1].IsXopInclude)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");

                int depth = stack.Count + 1;
                nsResolver.PushScope();
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                rawAttrs.Clear();

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.GetPrefix();
                    string al = reader.GetLocalName();
                    string av = reader.GetString();
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                    else
                        rawAttrs.Add((al, ap, av));
                }

                string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                string? curDocId = stack.Count > 0 ? stack[^1].DocId : null;
                bool isXop = false;

                if (string.Equals(local, "Document", StringComparison.Ordinal))
                {
                    string? idVal = GetUnqualifiedAttr(rawAttrs, "id");
                    if (!string.IsNullOrWhiteSpace(idVal))
                    {
                        if (!seenDocIds.Add(idVal))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_DOCUMENT_ID");
                        curDocId = idVal;
                    }
                }
                else if (string.Equals(local, "Include", StringComparison.Ordinal) &&
                    string.Equals(ns, XopNamespace, StringComparison.Ordinal))
                {
                    isXop = true;
                    string? href = GetUnqualifiedAttr(rawAttrs, "href");
                    if (href is null || !href.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_HREF");

                    string cid = NormalizeContentIdToken(href);
                    if (cid.Length == 0 || !expectedCids.Contains(cid))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.TargetNotFound, "STX_ATT_MISSING_CONTENT_ID");
                    if (curDocId is not null && !boundDocIds.Add(curDocId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_DOCUMENT_ID");
                    if (!docIdByCid.TryAdd(cid, curDocId))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_ATT_DUPLICATE_XOP_REFERENCE");
                }

                stack.Add((local, ns, curDocId, isXop));
                continue;
            }

            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stack.Count > 0 && stack[^1].IsXopInclude)
            {
                if (!string.IsNullOrWhiteSpace(reader.GetString()))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_INVALID_XOP_INCLUDE");
            }
            else if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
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
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (docIdByCid.Count != expectedCids.Count)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_ATT_UNREFERENCED_PART");

        return docIdByCid;
    }

    private static (byte[] PreparedSoap, List<XmlTargetSelector> XmlTargets) PrepareSoap12ForAttachmentSigning(
        ReadOnlySpan<byte> soapUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        DateTimeOffset nowUtc,
        TimeSpan timestampLifetime,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int Start, int NameEnd, string RawQName, string? WsuId, int Slot)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var envPrefixes = new HashSet<string>(StringComparer.Ordinal);

        string envPrefix = string.Empty;
        string? envWsuPrefix = null;
        int envNameEnd = -1;

        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? hdr = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? body = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? sec = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? act = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? to = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? mid = null;
        (int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId)? rel = null;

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
                    int nameEnd = startOff + 1 + reader.NameSpan.Length;
                string rawQName = Encoding.UTF8.GetString(reader.NameSpan);
                string prefix = reader.GetPrefix();
                string local = reader.GetLocalName();
                rawAttrs.Clear();

                while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                {
                    string ap = reader.GetPrefix();
                    string al = reader.GetLocalName();
                    string av = reader.GetString();
                    if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                    else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                    {
                        SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                        if (depth == 1)
                        {
                            envPrefixes.Add(al);
                            if (string.Equals(av, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) && envWsuPrefix is null)
                                envWsuPrefix = al;
                        }
                    }
                    else
                        rawAttrs.Add((al, ap, av));
                }

                string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                string? wsuId = null;
                for (int i = 0; i < rawAttrs.Count; i++)
                {
                    string aNs = SecurityFailures.ResolveNamespace(nsResolver, rawAttrs[i].Prefix, isAttribute: true);
                    if (string.Equals(aNs, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) &&
                        string.Equals(rawAttrs[i].Local, "Id", StringComparison.Ordinal))
                    {
                        wsuId = rawAttrs[i].Value;
                    }
                }

                int slot = 0;
                if (depth == 1)
                {
                    if (!string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) ||
                        !string.Equals(local, "Envelope", StringComparison.Ordinal))
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_NOT_SOAP12_ENVELOPE");
                    }
                    envPrefix = prefix;
                    envNameEnd = nameEnd;
                }
                else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                {
                    if (string.Equals(local, "Header", StringComparison.Ordinal))
                    {
                        if (body is not null)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
                        slot = 1;
                    }
                    else if (string.Equals(local, "Body", StringComparison.Ordinal)) slot = 2;
                }
                else if (depth == 3 && stack[^1].Slot == 1)
                {
                    if (string.Equals(ns, WsSecuritySoapProtector.WsseNamespace, StringComparison.Ordinal) && string.Equals(local, "Security", StringComparison.Ordinal)) slot = 3;
                    else if (string.Equals(ns, WsSecuritySoapProtector.WsaNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Action", StringComparison.Ordinal)) slot = 4;
                        else if (string.Equals(local, "To", StringComparison.Ordinal)) slot = 5;
                        else if (string.Equals(local, "MessageID", StringComparison.Ordinal)) slot = 6;
                        else if (string.Equals(local, "RelatesTo", StringComparison.Ordinal)) slot = 7;
                    }
                }

                stack.Add((local, ns, startOff, nameEnd, rawQName, wsuId, slot));
                continue;
            }

            if (reader.TokenType == XmlTokenType.EndElement)
            {
                int depth = stack.Count;
                if (depth > 0)
                {
                    var f = stack[depth - 1];
                    stack.RemoveAt(depth - 1);
                    if (f.Slot != 0)
                    {
                        int endOff = checked((int)reader.BytesConsumed);
                        bool sc = endOff >= 2 && soapUtf8[endOff - 2] == (byte)'/' && soapUtf8[endOff - 1] == (byte)'>';
                        var val = (f.Start, f.NameEnd, endOff, sc, f.RawQName, f.WsuId);
                        switch (f.Slot)
                        {
                            case 1: hdr = val; break;
                            case 2: body = val; break;
                            case 3: sec = val; break;
                            case 4: act = val; break;
                            case 5: to = val; break;
                            case 6: mid = val; break;
                            case 7: rel = val; break;
                        }
                    }
                    nsResolver.PopScope();
                }
            }

            more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }

        if (body is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_OR_AMBIGUOUS_BODY");
        if (soapProfile.RequireActionHeader && act is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_ACTION_HEADER");
        if (soapProfile.RequireToHeader && to is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_TO_HEADER");
        if (soapProfile.RequireMessageIdHeader && mid is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_MESSAGE_ID_HEADER");
        if (soapProfile.RequireRelatesToHeader && rel is null)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_RELATES_TO_HEADER");

        string wsuPrefix = envWsuPrefix ?? ChooseUnusedPrefix("wsu", envPrefixes);
        string muAttr = envPrefix.Length > 0
            ? $" {envPrefix}:mustUnderstand=\"1\""
            : $" xmlns:s=\"{WsSecuritySoapProtector.Soap12Namespace}\" s:mustUnderstand=\"1\"";

        DateTimeOffset expiresUtc = nowUtc + timestampLifetime;
        string tsXml =
            $"<{wsuPrefix}:Timestamp {wsuPrefix}:Id=\"_stx_ts_{Guid.NewGuid():N}\">" +
            $"<{wsuPrefix}:Created>{nowUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}</{wsuPrefix}:Created>" +
            $"<{wsuPrefix}:Expires>{expiresUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}</{wsuPrefix}:Expires>" +
            $"</{wsuPrefix}:Timestamp>";

        var edits = new List<(int Start, int End, byte[] Replacement)>(8);
        if (envWsuPrefix is null)
            edits.Add((envNameEnd, envNameEnd, Encoding.UTF8.GetBytes($" xmlns:{wsuPrefix}=\"{WsSecuritySoapProtector.WsuNamespace}\"")));

        void EnsureId((int Start, int NameEnd, int End, bool SelfClosing, string QName, string? WsuId) slotInfo, string prefix)
        {
            if (string.IsNullOrEmpty(slotInfo.WsuId))
                edits.Add((slotInfo.NameEnd, slotInfo.NameEnd, Encoding.UTF8.GetBytes($" {wsuPrefix}:Id=\"{prefix}{Guid.NewGuid():N}\"")));
        }

        EnsureId(body.Value, "_stx_body_");
        var targets = new List<XmlTargetSelector>(6) { TimestampTargetSelector, BodyTargetSelector };
        if (act is not null) { EnsureId(act.Value, "_stx_act_"); targets.Add(ActionTargetSelector); }
        if (to is not null) { EnsureId(to.Value, "_stx_to_"); targets.Add(ToTargetSelector); }
        if (mid is not null) { EnsureId(mid.Value, "_stx_mid_"); targets.Add(MessageIdTargetSelector); }
        if (rel is not null && (soapProfile.RequireRelatesToHeader || soapProfile.SignRelatesToWhenPresent))
        {
            EnsureId(rel.Value, "_stx_rel_");
            targets.Add(RelatesToTargetSelector);
        }

        if (sec is { } existingSec)
        {
            if (existingSec.SelfClosing)
                edits.Add((existingSec.End - 2, existingSec.End, Encoding.UTF8.GetBytes($">{tsXml}</{existingSec.QName}>")));
            else
            {
                int closeStart = soapUtf8[..existingSec.End].LastIndexOf((byte)'<');
                edits.Add((closeStart, closeStart, Encoding.UTF8.GetBytes(tsXml)));
            }
        }
        else
        {
            string secXml = $"<wsse:Security xmlns:wsse=\"{WsSecuritySoapProtector.WsseNamespace}\"{muAttr}>{tsXml}</wsse:Security>";
            if (hdr is { } existingHdr)
            {
                if (existingHdr.SelfClosing)
                    edits.Add((existingHdr.End - 2, existingHdr.End, Encoding.UTF8.GetBytes($">{secXml}</{existingHdr.QName}>")));
                else
                {
                    int closeStart = soapUtf8[..existingHdr.End].LastIndexOf((byte)'<');
                    edits.Add((closeStart, closeStart, Encoding.UTF8.GetBytes(secXml)));
                }
            }
            else
            {
                string hdrXml = envPrefix.Length > 0
                    ? $"<{envPrefix}:Header>{secXml}</{envPrefix}:Header>"
                    : $"<Header xmlns=\"{WsSecuritySoapProtector.Soap12Namespace}\">{secXml}</Header>";
                edits.Add((body.Value.Start, body.Value.Start, Encoding.UTF8.GetBytes(hdrXml)));
            }
        }

        return (ApplyEdits(soapUtf8, edits), targets);
    }

    private static SoapHeaderSummary InspectSoapForAttachmentVerify(
        ReadOnlySpan<byte> soapUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        var reader = new Utf8XmlReader(soapUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            MaxDepth = limits.MaxDepth,
            MaxAttributes = limits.MaxAttributesPerElement,
            SkipComments = false,
            SkipProcessingInstructions = false,
            SkipWhitespace = false,
        }));

        var stack = new List<(string Local, string Ns, int Start, int Slot)>(16);
        using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
        var rawAttrs = new List<(string Local, string Prefix, string Value)>(8);
        var seenWsuIds = new HashSet<string>(StringComparer.Ordinal);

        string? tsId = null, bodyId = null, actId = null, toId = null, midId = null, relId = null;
        int secStart = -1, secEnd = -1, headerCount = 0, bodyCount = 0, secCount = 0;
        int tsCount = 0, actCount = 0, toCount = 0, midCount = 0, relCount = 0;
        int bodyChildCount = 0, bodyEncDataCount = 0, totalEncDataCount = 0, totalEncKeyCount = 0;
        bool bodyHasNonWsText = false;
        string? bodyEncType = null;
        long workUnits = 0;
        long decodedChars = 0;

        try
        {
            bool more = reader.Read();
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++workUnits > limits.MaxAggregateWorkUnits)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    int startOff = checked((int)reader.TokenStartIndex);
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    rawAttrs.Clear();

                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (++workUnits > limits.MaxAggregateWorkUnits)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_WORK_UNITS");

                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        decodedChars += av.Length;
                        if (decodedChars > limits.MaxDecodedCharacters)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_DECODED_CHARS");

                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        }
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                        {
                            SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                        }
                        else
                            rawAttrs.Add((al, ap, av));
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    string? wsuId = null;
                    string? mu = null;
                    string? soapRole = null;
                    string? typeAttr = null;
                    for (int i = 0; i < rawAttrs.Count; i++)
                    {
                        string aNs = SecurityFailures.ResolveNamespace(nsResolver, rawAttrs[i].Prefix, isAttribute: true);
                        if (string.Equals(aNs, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) && string.Equals(rawAttrs[i].Local, "Id", StringComparison.Ordinal))
                        {
                            if (string.IsNullOrWhiteSpace(rawAttrs[i].Value) || !seenWsuIds.Add(rawAttrs[i].Value))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_WSU_ID");
                            if (seenWsuIds.Count > limits.MaxIdsInDocument)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "STX_SEC_LIMIT_IDS");
                            wsuId = rawAttrs[i].Value;
                        }
                        else if (string.Equals(aNs, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(rawAttrs[i].Local, "mustUnderstand", StringComparison.Ordinal)) mu = rawAttrs[i].Value;
                            else if (string.Equals(rawAttrs[i].Local, "role", StringComparison.Ordinal)) soapRole = rawAttrs[i].Value;
                        }
                        else if (aNs.Length == 0 && string.Equals(rawAttrs[i].Local, "Type", StringComparison.Ordinal))
                        {
                            typeAttr = rawAttrs[i].Value;
                        }
                    }

                    if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "EncryptedData", StringComparison.Ordinal)) totalEncDataCount++;
                        else if (string.Equals(local, "EncryptedKey", StringComparison.Ordinal)) totalEncKeyCount++;
                    }

                    int slot = 0;
                    if (depth == 1 && (!string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal) || !string.Equals(local, "Envelope", StringComparison.Ordinal)))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_NOT_SOAP12_ENVELOPE");
                    else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.Soap12Namespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Header", StringComparison.Ordinal))
                        {
                            if (bodyCount > 0)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
                            headerCount++;
                            slot = 1;
                        }
                        else if (string.Equals(local, "Body", StringComparison.Ordinal)) { bodyCount++; bodyId = wsuId; slot = 2; }
                    }
                    else if (depth == 3 && stack[^1].Slot == 2)
                    {
                        bodyChildCount++;
                        if (string.Equals(ns, XmlSecurityAlgorithmUris.XmlEncNamespace, StringComparison.Ordinal) && string.Equals(local, "EncryptedData", StringComparison.Ordinal))
                        {
                            bodyEncDataCount++;
                            bodyEncType = typeAttr;
                        }
                    }
                    else if (depth == 3 && stack[^1].Slot == 1)
                    {
                        if (string.Equals(ns, WsSecuritySoapProtector.WsseNamespace, StringComparison.Ordinal) && string.Equals(local, "Security", StringComparison.Ordinal))
                        {
                            secCount++;
                            if (secCount > 1)
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_SECURITY_HEADER");
                            if (soapProfile.RequireMustUnderstand && !string.Equals(mu, "1", StringComparison.Ordinal) && !string.Equals(mu, "true", StringComparison.Ordinal))
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MUST_UNDERSTAND_REQUIRED");
                            if (soapProfile.ExpectedSecurityHeaderRole is null)
                            {
                                if (soapRole is not null)
                                    throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            else if (!string.Equals(soapRole, soapProfile.ExpectedSecurityHeaderRole, StringComparison.Ordinal))
                            {
                                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNEXPECTED_SECURITY_ROLE");
                            }
                            secStart = startOff;
                            slot = 3;
                        }
                        else if (string.Equals(ns, WsSecuritySoapProtector.WsaNamespace, StringComparison.Ordinal))
                        {
                            if (string.Equals(local, "Action", StringComparison.Ordinal))
                            {
                                if (++actCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_ACTION");
                                actId = wsuId;
                            }
                            else if (string.Equals(local, "To", StringComparison.Ordinal))
                            {
                                if (++toCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_TO");
                                toId = wsuId;
                            }
                            else if (string.Equals(local, "MessageID", StringComparison.Ordinal))
                            {
                                if (++midCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_MESSAGE_ID");
                                midId = wsuId;
                            }
                            else if (string.Equals(local, "RelatesTo", StringComparison.Ordinal))
                            {
                                if (++relCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "STX_WSSEC_DUPLICATE_RELATES_TO");
                                relId = wsuId;
                            }
                        }
                    }
                    else if (depth == 4 && stack[^1].Slot == 3 &&
                        string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal) &&
                        string.Equals(local, "Timestamp", StringComparison.Ordinal))
                    {
                        if (++tsCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_DUPLICATE_TIMESTAMP");
                        tsId = wsuId;
                    }

                    stack.Add((local, ns, startOff, slot));
                    continue;
                }

                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData && stack.Count == 2 && stack[^1].Slot == 2)
                {
                    if (!IsAllXmlWs(reader.ValueSpan))
                        bodyHasNonWsText = true;
                }
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth > 0)
                    {
                        if (stack[depth - 1].Slot == 3)
                            secEnd = checked((int)reader.BytesConsumed);
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                    }
                }

                more = reader.Read();
            }
        }
        catch (XmlSecurityException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex);
        }

        if (headerCount != 1 || bodyCount != 1 || secCount != 1 || tsCount != 1 || string.IsNullOrEmpty(tsId) || string.IsNullOrEmpty(bodyId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_SOAP_STRUCTURE");
        if (soapProfile.RequireActionHeader && string.IsNullOrEmpty(actId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_ACTION");
        if (soapProfile.RequireToHeader && string.IsNullOrEmpty(toId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_TO");
        if (soapProfile.RequireMessageIdHeader && string.IsNullOrEmpty(midId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_MESSAGE_ID");
        if ((soapProfile.RequireRelatesToHeader || (soapProfile.SignRelatesToWhenPresent && relCount > 0)) && string.IsNullOrEmpty(relId))
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_MISSING_SIGNED_RELATES_TO");

        return new SoapHeaderSummary(
            tsId, bodyId, actId, toId, midId, relId, secStart, secEnd,
            bodyChildCount, bodyEncDataCount, totalEncDataCount, totalEncKeyCount, bodyHasNonWsText, bodyEncType);
    }

    private static byte[] EncryptSoapBodyWithSecurityIsolated(
        ReadOnlySpan<byte> soapWithSecurity,
        XmlEncryptionRecipient recipient,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(soapWithSecurity, soapProfile, limits, cancellationToken);
        byte[] savedSec = soapWithSecurity.Slice(summary.SecurityStart, summary.SecurityEnd - summary.SecurityStart).ToArray();
        byte[] withoutSec = RemoveRange(soapWithSecurity, summary.SecurityStart, summary.SecurityEnd);
        byte[]? encryptedWithoutSec = null;
        try
        {
            encryptedWithoutSec = XmlEncryption.Encrypt(
                withoutSec,
                BodyTargetSelector,
                XmlEncryptionMode.Content,
                recipient,
                new XmlEncryptionOptions { Limits = limits },
                encryptedDataId: "_stx_body_enc_" + Guid.NewGuid().ToString("N"),
                cancellationToken: cancellationToken);
            return InsertRange(encryptedWithoutSec, summary.SecurityStart, savedSec);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(savedSec);
            CryptographicOperations.ZeroMemory(withoutSec);
            if (encryptedWithoutSec is not null) CryptographicOperations.ZeroMemory(encryptedWithoutSec);
        }
    }

    private static byte[] DecryptSoapBodyWithSecurityIsolated(
        ReadOnlySpan<byte> soapWithEncryptedBody,
        IXmlDecryptionKeyResolver keyResolver,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(soapWithEncryptedBody, soapProfile, limits, cancellationToken);
        if (summary.TotalEncryptedDataCount == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_ENCRYPTION_REQUIRED");
        if (summary.TotalEncryptedDataCount != 1 ||
            summary.BodyEncryptedDataCount != 1 ||
            summary.BodyDirectChildCount != 1 ||
            summary.BodyHasNonWhitespaceText ||
            !string.Equals(summary.BodyEncryptedDataType, "http://www.w3.org/2001/04/xmlenc#Content", StringComparison.Ordinal))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_UNSUPPORTED_PROTECTION_ORDER");
        }

        byte[] savedSec = soapWithEncryptedBody.Slice(summary.SecurityStart, summary.SecurityEnd - summary.SecurityStart).ToArray();
        byte[] withoutSec = RemoveRange(soapWithEncryptedBody, summary.SecurityStart, summary.SecurityEnd);
        byte[]? decryptedWithoutSec = null;
        try
        {
            using DecryptedXmlResult decBody = XmlEncryption.Decrypt(
                withoutSec,
                BodyTargetSelector,
                keyResolver,
                new XmlDecryptionOptions { Limits = limits },
                cancellationToken);
            decryptedWithoutSec = decBody.ToReconstructedDocumentUtf8Bytes();
            byte[] restored = InsertRange(decryptedWithoutSec, summary.SecurityStart, savedSec);

            // Confirm zero residual encryption after body decryption.
            SoapHeaderSummary postSummary = InspectSoapForAttachmentVerify(restored, soapProfile, limits, cancellationToken);
            if (postSummary.TotalEncryptedDataCount > 0 || postSummary.TotalEncryptedKeyCount > 0)
            {
                CryptographicOperations.ZeroMemory(restored);
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_RESIDUAL_ENCRYPTION");
            }
            return restored;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(savedSec);
            CryptographicOperations.ZeroMemory(withoutSec);
            if (decryptedWithoutSec is not null) CryptographicOperations.ZeroMemory(decryptedWithoutSec);
        }
    }

    private static byte[] RemoveRange(ReadOnlySpan<byte> source, int start, int end)
    {
        byte[] res = new byte[source.Length - (end - start)];
        source[..start].CopyTo(res);
        source[end..].CopyTo(res.AsSpan(start));
        return res;
    }

    private static byte[] InsertRange(ReadOnlySpan<byte> source, int offset, ReadOnlySpan<byte> insertion)
    {
        byte[] res = new byte[source.Length + insertion.Length];
        source[..offset].CopyTo(res);
        insertion.CopyTo(res.AsSpan(offset));
        source[offset..].CopyTo(res.AsSpan(offset + insertion.Length));
        return res;
    }

    private static bool IsAllXmlWs(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
            if (span[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) return false;
        return true;
    }

    private static bool ContainsMimeControl(string value)
    {
        for (int i = 0; i < value.Length; i++)
            if (value[i] < 0x20 || value[i] == 0x7F) return true;
        return false;
    }

    private static bool ContainsMimeControlOrQuote(string value)
    {
        for (int i = 0; i < value.Length; i++)
            if (value[i] < 0x20 || value[i] == 0x7F || value[i] == '"') return true;
        return false;
    }

    private static byte[] SpliceIntoWsseSecurity(
        ReadOnlySpan<byte> signedSoapUtf8,
        ReadOnlySpan<byte> insertionUtf8,
        WsSecuritySoapProfile soapProfile,
        XmlSecurityLimits limits,
        CancellationToken cancellationToken)
    {
        SoapHeaderSummary summary = InspectSoapForAttachmentVerify(signedSoapUtf8, soapProfile, limits, cancellationToken);
        int closeStart = signedSoapUtf8[..summary.SecurityEnd].LastIndexOf((byte)'<');
        byte[] result = new byte[signedSoapUtf8.Length + insertionUtf8.Length];
        signedSoapUtf8[..closeStart].CopyTo(result);
        insertionUtf8.CopyTo(result.AsSpan(closeStart));
        signedSoapUtf8[closeStart..].CopyTo(result.AsSpan(closeStart + insertionUtf8.Length));
        return result;
    }

    private static byte[] RemoveRangesDescending(ReadOnlySpan<byte> source, List<AttachmentEncryptionDescriptor> descriptors)
    {
        var edits = new List<(int Start, int End, byte[] Replacement)>(descriptors.Count);
        for (int i = 0; i < descriptors.Count; i++)
            edits.Add((descriptors[i].StartOffset, descriptors[i].EndOffset, []));
        return ApplyEdits(source, edits);
    }

    private static byte[] ApplyEdits(ReadOnlySpan<byte> source, List<(int Start, int End, byte[] Replacement)> edits)
    {
        if (edits.Count == 0)
            return source.ToArray();
        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int totalLen = source.Length;
        for (int i = 0; i < edits.Count; i++)
            totalLen += edits[i].Replacement.Length - (edits[i].End - edits[i].Start);

        byte[] output = new byte[totalLen];
        int srcPos = 0, dstPos = 0;
        for (int i = 0; i < edits.Count; i++)
        {
            var e = edits[i];
            int chunk = e.Start - srcPos;
            if (chunk > 0)
            {
                source.Slice(srcPos, chunk).CopyTo(output.AsSpan(dstPos));
                dstPos += chunk;
            }
            if (e.Replacement.Length > 0)
            {
                e.Replacement.CopyTo(output.AsSpan(dstPos));
                dstPos += e.Replacement.Length;
            }
            srcPos = e.End;
        }
        int tail = source.Length - srcPos;
        if (tail > 0)
            source.Slice(srcPos, tail).CopyTo(output.AsSpan(dstPos));
        return output;
    }

    private static async ValueTask WriteRootPartAsync(Stream dest, string boundary, string rootCid, string rootType, byte[] soapBytes, CancellationToken ct)
    {
        byte[] hdr = Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-Type: {rootType}\r\nContent-Transfer-Encoding: 8bit\r\nContent-ID: <{rootCid}>\r\n\r\n");
        await dest.WriteAsync(hdr, ct).ConfigureAwait(false);
        await dest.WriteAsync(soapBytes, ct).ConfigureAwait(false);
        await dest.WriteAsync("\r\n"u8.ToArray(), ct).ConfigureAwait(false);
    }

    private static async ValueTask WriteAttachmentPartAsync(Stream dest, string boundary, StagedAttachment part, CancellationToken ct)
    {
        string teName = part.TransferEncoding switch
        {
            SoapAttachmentTransferEncoding.Binary => "binary",
            SoapAttachmentTransferEncoding.EightBit => "8bit",
            SoapAttachmentTransferEncoding.SevenBit => "7bit",
            SoapAttachmentTransferEncoding.Base64 => "base64",
            _ => "binary",
        };

        var sb = new StringBuilder(256);
        sb.Append("--").Append(boundary).Append("\r\n");
        sb.Append("Content-Type: ").Append(part.ContentType).Append("\r\n");
        sb.Append("Content-Transfer-Encoding: ").Append(teName).Append("\r\n");
        sb.Append("Content-ID: <").Append(part.ContentId).Append(">\r\n");
        foreach (KeyValuePair<string, string> kv in part.Headers)
        {
            if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Content-Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Content-ID", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        }
        sb.Append("\r\n");
        await dest.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);

        using Stream src = part.OpenReadStream();
        if (part.TransferEncoding == SoapAttachmentTransferEncoding.Base64)
        {
            byte[] inBuf = ArrayPool<byte>.Shared.Rent(12 * 1024); // multiple of 3 for clean streaming Base64!
            byte[] outBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                while (true)
                {
                    int total = 0;
                    while (total < 12 * 1024)
                    {
                        int n = await src.ReadAsync(inBuf.AsMemory(total, (12 * 1024) - total), ct).ConfigureAwait(false);
                        if (n == 0) break;
                        total += n;
                    }
                    if (total == 0) break;
                    Base64.EncodeToUtf8(inBuf.AsSpan(0, total), outBuf, out _, out int written, isFinalBlock: total < 12 * 1024);
                    await dest.WriteAsync(outBuf.AsMemory(0, written), ct).ConfigureAwait(false);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(inBuf.AsSpan(0, 12 * 1024));
                ArrayPool<byte>.Shared.Return(inBuf);
                CryptographicOperations.ZeroMemory(outBuf);
                ArrayPool<byte>.Shared.Return(outBuf);
            }
        }
        else
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                while (true)
                {
                    int n = await src.ReadAsync(buf.AsMemory(0, 16 * 1024), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    await dest.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buf.AsSpan(0, 16 * 1024));
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        await dest.WriteAsync("\r\n"u8.ToArray(), ct).ConfigureAwait(false);
    }

    private static XmlSecurityLimits CreateAttachmentCryptoLimits(SoapAttachmentLimits limits)
    {
        int maxPartInt = (int)Math.Min(limits.MaxDecodedBytesPerPart + limits.MaxHeaderBytesPerPart + 4096, int.MaxValue);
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
            MaxReferences = Math.Max(limits.XmlLimits.MaxReferences, limits.MaxParts + 8),
            MaxTransformsPerReference = limits.XmlLimits.MaxTransformsPerReference,
            MaxIdsInDocument = limits.XmlLimits.MaxIdsInDocument,
            MaxAggregateWorkUnits = limits.XmlLimits.MaxAggregateWorkUnits,
        };
    }

    private static VerifiedXmlReference FindRef(VerifiedXmlSignatureBundle bundle, string uri)
    {
        for (int i = 0; i < bundle.References.Count; i++)
        {
            if (string.Equals(bundle.References[i].ReferenceUri, uri, StringComparison.Ordinal))
                return bundle.References[i];
        }
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_REQUIRED_REFERENCE_MISSING");
    }

    private static (DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc) ParseTimestampFromSelection(
        VerifiedXmlSelection selection,
        TimeSpan maxLifetime,
        TimeSpan clockSkew,
        DateTimeOffset nowUtc,
        XmlSecurityLimits limits)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = Math.Min(limits.MaxDepth, 16),
                MaxAttributes = (int)Math.Min((long)limits.MaxAttributesPerElement + limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = true,
            }));

            var stack = new List<(string Local, string Ns)>(4);
            using var nsResolver = new Utf8XmlNamespaceResolver(limits.MaxNamespaceBindings);
            string? created = null, expires = null;
            int createdCount = 0, expiresCount = 0;
            int mode = 0;
            var sb = new StringBuilder(32);

            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    int depth = stack.Count + 1;
                    nsResolver.PushScope();
                    string prefix = reader.GetPrefix();
                    string local = reader.GetLocalName();
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute)
                    {
                        string ap = reader.GetPrefix();
                        string al = reader.GetLocalName();
                        string av = reader.GetString();
                        if (ap.Length == 0 && string.Equals(al, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, string.Empty, av, limits.MaxNamespaceBindings);
                        else if (string.Equals(ap, "xmlns", StringComparison.Ordinal))
                            SecurityFailures.DeclareNamespace(nsResolver, al, av, limits.MaxNamespaceBindings);
                    }

                    string ns = SecurityFailures.ResolveNamespace(nsResolver, prefix, isAttribute: false);
                    if (depth == 1)
                    {
                        if (!string.Equals(local, "Timestamp", StringComparison.Ordinal) ||
                            !string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal))
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else if (depth == 2 && string.Equals(ns, WsSecuritySoapProtector.WsuNamespace, StringComparison.Ordinal))
                    {
                        if (string.Equals(local, "Created", StringComparison.Ordinal))
                        {
                            if (++createdCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            mode = 1;
                            sb.Clear();
                        }
                        else if (string.Equals(local, "Expires", StringComparison.Ordinal))
                        {
                            if (++expiresCount > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                            mode = 2;
                            sb.Clear();
                        }
                        else
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                        }
                    }
                    else
                    {
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
                    }

                    stack.Add((local, ns));
                    continue;
                }

                if (mode != 0 && reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                    sb.Append(reader.GetString());
                else if (reader.TokenType == XmlTokenType.EndElement)
                {
                    int depth = stack.Count;
                    if (depth == 2 && mode != 0)
                    {
                        if (mode == 1) created = sb.ToString().Trim();
                        else if (mode == 2) expires = sb.ToString().Trim();
                        mode = 0;
                    }
                    if (depth > 0)
                    {
                        stack.RemoveAt(depth - 1);
                        nsResolver.PopScope();
                    }
                }
                more = reader.Read();
            }

            if (createdCount != 1 || expiresCount != 1 || string.IsNullOrEmpty(created) || string.IsNullOrEmpty(expires))
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");

            if (!TryParseStrictUtcTimestamp(created, out DateTimeOffset cUtc) ||
                !TryParseStrictUtcTimestamp(expires, out DateTimeOffset eUtc))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "STX_WSSEC_INVALID_TIMESTAMP");
            }

            DateTimeOffset maxNow = DateTimeOffset.MaxValue - nowUtc <= clockSkew ? DateTimeOffset.MaxValue : nowUtc + clockSkew;
            DateTimeOffset maxExp = DateTimeOffset.MaxValue - eUtc <= clockSkew ? DateTimeOffset.MaxValue : eUtc + clockSkew;

            if (eUtc < cUtc || (eUtc - cUtc) > maxLifetime)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_INVALID_TIMESTAMP_WINDOW");
            if (cUtc > maxNow)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_FUTURE");
            if (nowUtc >= maxExp)
                throw SecurityFailures.Create(XmlSecurityFailureKind.AuthenticationFailed, "STX_WSSEC_TIMESTAMP_EXPIRED");
            return (cUtc, eUtc);
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static bool TryParseStrictUtcTimestamp(string text, out DateTimeOffset valueUtc)
    {
        bool hasZone = text.EndsWith('Z') || text.EndsWith('z') ||
            (text.Length >= 6 && (text[^6] is '+' or '-') && text[^3] == ':');
        if (!hasZone)
        {
            valueUtc = default;
            return false;
        }
        try
        {
            valueUtc = XmlConvert.ToDateTimeOffset(text).ToUniversalTime();
            return true;
        }
        catch (FormatException)
        {
            valueUtc = default;
            return false;
        }
    }

    private static string ReadLeafText(VerifiedXmlSelection selection, XmlSecurityLimits limits, string code)
    {
        byte[] bytes = selection.ToUtf8Bytes();
        try
        {
            var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = 4,
                MaxAttributes = (int)Math.Min((long)limits.MaxAttributesPerElement + limits.MaxNamespaceBindings, 32),
                SkipComments = true,
                SkipProcessingInstructions = true,
                SkipWhitespace = false,
            }));
            int depth = 0;
            var sb = new StringBuilder(128);
            bool more = reader.Read();
            while (more)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (++depth > 1) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
                    while ((more = reader.Read()) && reader.TokenType == XmlTokenType.Attribute) { }
                    continue;
                }
                if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                    sb.Append(reader.GetString());
                else if (reader.TokenType == XmlTokenType.EndElement)
                    depth--;
                more = reader.Read();
            }
            string v = sb.ToString().Trim();
            if (v.Length == 0) throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, code);
            return v;
        }
        catch (XmlSecurityException) { throw; }
        catch (NotSupportedException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_DTD_PROHIBITED", ex); }
        catch (XmlProcessingException ex) { throw SecurityFailures.FromProcessingException(ex); }
        catch (FormatException ex) { throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "STX_SEC_MALFORMED_XML", ex); }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static string CreateStagingFilePath(string? stagingDirectory)
    {
        string dir = string.IsNullOrWhiteSpace(stagingDirectory) ? Path.GetTempPath() : stagingDirectory;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "stx-att-" + Guid.NewGuid().ToString("N") + ".tmp");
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

    private static bool ContainsOrdinal(IReadOnlyList<string> list, string target)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i], target, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string ChooseUnusedPrefix(string preferred, HashSet<string> used)
    {
        if (!used.Contains(preferred)) return preferred;
        if (!used.Contains("stxwsu")) return "stxwsu";
        for (int i = 0; ; i++)
        {
            string c = "stxwsu" + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(c)) return c;
        }
    }

    private static byte[] BuildAttachmentEncryptedDataUtf8(
        string swaTypeUri,
        string? recipientKeyName,
        ReadOnlySpan<byte> wrappedCek,
        string contentId)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8XmlWriter(buffer, maxDepth: 16, maxNameLength: 256, maxAttributes: 16, maxDocumentBytes: 256 * 1024, namespaceMode: true))
        {
            writer.StartElement("xenc:EncryptedData");
            writer.Attribute("xmlns:xenc", XmlSecurityAlgorithmUris.XmlEncNamespace);
            writer.Attribute("Type", swaTypeUri);

            writer.StartElement("xenc:EncryptionMethod");
            writer.Attribute("Algorithm", XmlSecurityAlgorithmUris.Aes256Gcm);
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

            if (!string.IsNullOrEmpty(recipientKeyName))
            {
                writer.StartElement("ds:KeyInfo");
                writer.StartElement("ds:KeyName");
                writer.Text(recipientKeyName);
                writer.EndElement();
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
            writer.Attribute("URI", "cid:" + contentId);
            writer.EndElement();
            writer.EndElement();

            writer.EndElement(); // xenc:EncryptedData
            writer.Complete();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private sealed record SoapHeaderSummary(
        string TimestampId,
        string BodyId,
        string? ActionId,
        string? ToId,
        string? MessageIdId,
        string? RelatesToId,
        int SecurityStart,
        int SecurityEnd,
        int BodyDirectChildCount,
        int BodyEncryptedDataCount,
        int TotalEncryptedDataCount,
        int TotalEncryptedKeyCount,
        bool BodyHasNonWhitespaceText,
        string? BodyEncryptedDataType);

    private sealed record AttachmentEncryptionDescriptor(
        string ContentId,
        string TypeUri,
        string? KeyName,
        byte[] WrappedCek,
        int StartOffset,
        int EndOffset);

    private sealed class StagedAttachment(
        string contentId,
        string contentType,
        SoapAttachmentTransferEncoding transferEncoding,
        Dictionary<string, string> headers,
        long length,
        byte[]? memoryBytes,
        string? tempFilePath) : IDisposable
    {
        private byte[]? _memoryBytes = memoryBytes;
        private string? _tempFilePath = tempFilePath;
        private bool _transferred;
        private bool _disposed;

        public string ContentId { get; } = contentId;
        public string ContentType { get; } = contentType;
        public SoapAttachmentTransferEncoding TransferEncoding { get; } = transferEncoding;
        public Dictionary<string, string> Headers { get; } = headers;
        public long Length { get; } = length;
        public long RetainedMemoryBytes => _memoryBytes is not null ? Length : 0;
        public long DiskStagingBytes => _tempFilePath is not null ? Length : 0;

        public Stream OpenReadStream() =>
            _memoryBytes is not null
                ? new MemoryStream(_memoryBytes, 0, checked((int)Length), writable: false)
                : new FileStream(_tempFilePath!, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, useAsync: true);

        public VerifiedSoapAttachment TransferToVerified(string? documentId, byte[] payloadSha256, bool wasEncrypted)
        {
            _transferred = true;
            byte[]? mem = _memoryBytes;
            string? path = _tempFilePath;
            _memoryBytes = null;
            _tempFilePath = null;
            return new VerifiedSoapAttachment(
                ContentId,
                documentId,
                ContentType,
                Headers.AsReadOnly(),
                Length,
                payloadSha256,
                wasEncrypted,
                mem,
                path);
        }

        public void Dispose()
        {
            if (_disposed || _transferred) return;
            _disposed = true;
            if (_memoryBytes is not null)
            {
                CryptographicOperations.ZeroMemory(_memoryBytes);
                _memoryBytes = null;
            }
            if (_tempFilePath is not null)
            {
                VerifiedSoapAttachment.TryDeleteTempFile(_tempFilePath);
                _tempFilePath = null;
            }
        }
    }

    // Owning prefix-stream adapter (disposes inner stream; distinct from non-owning PrefixedReadStream in System.Net.Http.Xml).
    private sealed class PrefixedReadStream(byte[] prefix, Stream inner) : Stream
    {
        private int _prefixPos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_prefixPos < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - _prefixPos);
                prefix.AsSpan(_prefixPos, n).CopyTo(buffer);
                _prefixPos += n;
                return n;
            }
            return inner.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_prefixPos < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - _prefixPos);
                prefix.AsSpan(_prefixPos, n).CopyTo(buffer.Span);
                _prefixPos += n;
                return ValueTask.FromResult(n);
            }
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class HashingReadStream(Stream inner, IncrementalHash hasher) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            if (n > 0) hasher.AppendData(buffer.AsSpan(offset, n));
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (n > 0) hasher.AppendData(buffer.Span[..n]);
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
