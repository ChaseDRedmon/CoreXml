using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using CoreXml.Cryptography;
using CoreXml.Mtom;

namespace CoreXml.As4;

/// <summary>Input parameters for protecting and packaging an outgoing AS4 SOAP 1.2 + SwA MIME message.</summary>
public sealed class As4ProtectRequest
{
    /// <summary>Gets or initializes the ebMS 3.0 <c>eb:Messaging</c> header.</summary>
    public required EbMs3Messaging Messaging { get; init; }

    /// <summary>Gets or initializes the processing mode controlling MEP, algorithms, compression, and limits.</summary>
    public required As4PMode PMode { get; init; }

    /// <summary>Gets or initializes optional inner XML UTF-8 bytes placed inside <c>s:Body</c>.</summary>
    public ReadOnlyMemory<byte> BodyInnerXmlUtf8 { get; init; }

    /// <summary>Gets or initializes optional SwA MIME attachments (only valid for <c>UserMessage</c>).</summary>
    public IReadOnlyList<As4AttachmentInput>? Attachments { get; init; }

    /// <summary>Gets or initializes signing credentials (required when <see cref="As4PMode.RequireSignature"/> is <see langword="true"/>).</summary>
    public XmlSigningCredentials? SigningCredentials { get; init; }

    /// <summary>Gets or initializes encryption recipient public key (required when <see cref="As4PMode.RequireEncryption"/> is <see langword="true"/> and attachments are present).</summary>
    public XmlEncryptionRecipient? EncryptionRecipient { get; init; }

    /// <summary>Gets or initializes an optional <see cref="TimeProvider"/> for <c>wsu:Timestamp</c> generation.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Gets or initializes the <c>wsu:Timestamp</c> TTL. Defaults to 5 minutes.</summary>
    public TimeSpan TimestampTtl { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets or initializes an optional custom signature provider (for example, Ed25519).</summary>
    public IXmlCustomSignatureProvider? CustomSignatureProvider { get; init; }

    /// <summary>Gets or initializes an optional custom key agreement provider (for example, X25519).</summary>
    public IXmlKeyAgreementProvider? KeyAgreementProvider { get; init; }

    /// <summary>Gets or initializes the GZip compression level when compression is enabled. Defaults to <see cref="CompressionLevel.Fastest"/>.</summary>
    public CompressionLevel CompressionLevel { get; init; } = CompressionLevel.Fastest;
}

/// <summary>
/// Owned, disposable protected AS4 SOAP 1.2 + SwA MIME <c>multipart/related</c> message.
/// Disposing releases all in-memory and disk-spilled attachment buffers.
/// </summary>
public sealed class As4ProtectedMessage : IDisposable, IAsyncDisposable
{
    private readonly List<(string ContentId, string ContentType, As4SpillBuffer WirePayload)> _wireAttachments;
    private byte[]? _soapEnvelopeUtf8;
    private int _disposed;

    /// <summary>Gets the HTTP/MIME <c>Content-Type</c> header value for this package.</summary>
    public string ContentTypeHeader { get; }

    /// <summary>Gets the MIME multipart boundary string.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized <c>Content-ID</c> of the SOAP 1.2 root part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the ebMS 3.0 <c>MessageId</c> of the protected message.</summary>
    public string MessageId { get; }

    /// <summary>Gets the final SOAP 1.2 envelope UTF-8 bytes.</summary>
    public ReadOnlyMemory<byte> SoapEnvelopeUtf8
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _soapEnvelopeUtf8;
        }
    }

    /// <summary>Gets whether any wire attachment spilled to disk.</summary>
    public bool HasDiskSpilledAttachment
    {
        get
        {
            for (int i = 0; i < _wireAttachments.Count; i++)
            {
                if (_wireAttachments[i].WirePayload.IsSpilledToDisk)
                    return true;
            }
            return false;
        }
    }

    internal As4ProtectedMessage(
        string contentTypeHeader,
        string boundary,
        string startContentId,
        string messageId,
        byte[] soapEnvelopeUtf8,
        List<(string ContentId, string ContentType, As4SpillBuffer WirePayload)> wireAttachments)
    {
        ContentTypeHeader = contentTypeHeader;
        Boundary = boundary;
        StartContentId = startContentId;
        MessageId = messageId;
        _soapEnvelopeUtf8 = soapEnvelopeUtf8;
        _wireAttachments = wireAttachments;
    }

    /// <summary>Streams the complete MIME <c>multipart/related</c> wire package into <paramref name="destination"/>.</summary>
    public ValueTask WriteToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(destination);
        return As4MimeCodec.WritePackageAsync(destination, Boundary, StartContentId, _soapEnvelopeUtf8, _wireAttachments, cancellationToken);
    }

    /// <summary>Serializes the complete MIME <c>multipart/related</c> wire package to a byte array.</summary>
    public async ValueTask<byte[]> ToWireBytesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var pooled = new XmlPooledBufferWriter(4096, zeroBuffersOnDispose: true);
        using Stream dest = pooled.AsWriteStream(leaveOpen: true);
        await WriteToAsync(dest, cancellationToken).ConfigureAwait(false);
        return pooled.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        byte[]? env = Interlocked.Exchange(ref _soapEnvelopeUtf8, null);
        if (env is not null)
            CryptographicOperations.ZeroMemory(env);
        for (int i = 0; i < _wireAttachments.Count; i++)
            _wireAttachments[i].WirePayload.Dispose();
        _wireAttachments.Clear();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        byte[]? env = Interlocked.Exchange(ref _soapEnvelopeUtf8, null);
        if (env is not null)
            CryptographicOperations.ZeroMemory(env);
        for (int i = 0; i < _wireAttachments.Count; i++)
            await _wireAttachments[i].WirePayload.DisposeAsync().ConfigureAwait(false);
        _wireAttachments.Clear();
    }
}

/// <summary>
/// Builds and protects OASIS ebMS 3.0 / AS4 SOAP 1.2 + SwA MIME messages strictly honoring AS4 §3.1 order:
/// sign uncompressed payload -&gt; compress payload (optional GZip) -&gt; encrypt compressed payload (AEAD).
/// </summary>
public static class As4MessageProtector
{
    private const int CopyChunkSize = 64 * 1024;

    private static ReadOnlySpan<byte> Soap12NsUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;
    private static ReadOnlySpan<byte> WsseNsUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"u8;
    private static ReadOnlySpan<byte> WsuNsUtf8 => "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"u8;

    /// <summary>Protects and packages an outgoing AS4 message asynchronously.</summary>
    public static async ValueTask<As4ProtectedMessage> ProtectAsync(
        As4ProtectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Messaging, nameof(request));
        ArgumentNullException.ThrowIfNull(request.PMode, nameof(request));

        As4PMode pMode = request.PMode;
        pMode.ValidateRuntimeLimits();
        if (request.TimestampTtl <= TimeSpan.Zero || request.TimestampTtl > TimeSpan.FromHours(24))
            throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_TIMESTAMP_WINDOW_TOO_LARGE");
        As4Limits limits = pMode.Limits;

        IReadOnlyList<As4AttachmentInput> attachments = request.Attachments ?? [];
        bool hasUser = request.Messaging.UserMessage is not null;
        bool hasSignal = request.Messaging.SignalMessage is not null;
        if (hasUser == hasSignal)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MESSAGING_CARDINALITY");
        if (attachments.Count > 0 && !hasUser)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_SIGNAL_WITH_ATTACHMENTS");
        if (attachments.Count > limits.MaxAttachments)
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_MAX_ATTACHMENTS");

        if (pMode.RequireSignature && request.SigningCredentials is null)
            throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_MISSING_SIGNING_CREDENTIALS");
        if (pMode.RequireEncryption && attachments.Count > 0 && request.EncryptionRecipient is null)
            throw As4Exception.Create(As4FailureKind.SecurityDowngrade, "AS4_MISSING_ENCRYPTION_RECIPIENT");

        // Validate unique normalized Content-IDs and MIME header safety.
        var normalizedCids = new string[attachments.Count];
        var seenCids = new Dictionary<string, bool>(attachments.Count, StringComparer.Ordinal);
        for (int i = 0; i < attachments.Count; i++)
        {
            As4AttachmentInput att = attachments[i] ?? throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_NULL_ATTACHMENT");
            As4MimeCodec.ValidateHeaderValue(att.ContentId, "AS4_MIME_CID_INJECTION");
            As4MimeCodec.ValidateHeaderValue(att.ContentType, "AS4_MIME_CT_INJECTION");
            if (!XmlXopCid.TryNormalizeHeaderContentId(att.ContentId, out string? normCid))
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_PART_CID");
            if (!seenCids.TryAdd(normCid, true))
                throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_MIME_CID");
            normalizedCids[i] = normCid;
        }

        // Prepare effective eb:Messaging with unique wsu:Id and accurate PayloadInfo (MimeType + CompressionType).
        string idSuffix = Guid.NewGuid().ToString("N");
        string msgWsuId = $"msg-{idSuffix}";
        string bodyWsuId = $"body-{idSuffix}";
        string tsWsuId = $"ts-{idSuffix}";

        var compressFlags = new bool[attachments.Count];
        EbMs3Messaging effectiveMessaging = request.Messaging with { WsuId = msgWsuId };
        if (hasUser)
        {
            EbMs3UserMessage user = request.Messaging.UserMessage!;
            var partInfos = new List<EbMs3PartInfo>(attachments.Count);
            for (int i = 0; i < attachments.Count; i++)
            {
                As4AttachmentInput att = attachments[i];
                bool shouldCompress = att.Compress ?? pMode.CompressionEnabled;
                compressFlags[i] = shouldCompress;

                var props = new List<EbMs3Property>(2 + (att.AdditionalProperties?.Count ?? 0))
                {
                    new(As4Namespaces.MimeTypeProperty, att.ContentType)
                };
                if (shouldCompress)
                {
                    if (!pMode.IsCompressionTypeAllowed(As4Namespaces.ApplicationGzip))
                        throw As4Exception.Create(As4FailureKind.AlgorithmNotAllowed, "AS4_COMPRESSION_DISALLOWED");
                    props.Add(new EbMs3Property(As4Namespaces.CompressionTypeProperty, As4Namespaces.ApplicationGzip));
                }
                if (att.AdditionalProperties is not null)
                    props.AddRange(att.AdditionalProperties);

                partInfos.Add(new EbMs3PartInfo("cid:" + normalizedCids[i], props));
            }
            effectiveMessaging = effectiveMessaging with
            {
                UserMessage = user with { PayloadInfo = partInfos.Count > 0 ? partInfos : user.PayloadInfo }
            };
        }

        // Stage streaming attachment inputs so we can hash uncompressed bytes AND then compress/encrypt without re-reading non-seekable streams.
        var stagedUncompressed = new As4SpillBuffer?[attachments.Count];
        var wireAttachments = new List<(string ContentId, string ContentType, As4SpillBuffer WirePayload)>(attachments.Count);
        var encryptedDataDescriptors = new List<byte[]>(attachments.Count);
        byte[]? soapEnvelope = null;
        bool ownershipTransferred = false;

        try
        {
            // STEP 1 (AS4 §3.1): Build detached signing resources over UNCOMPRESSED payload bytes.
            var detachedResources = new List<XmlDetachedResource>(attachments.Count);
            var openedSignStreams = new List<Stream>(attachments.Count);
            try
            {
                for (int i = 0; i < attachments.Count; i++)
                {
                    As4AttachmentInput att = attachments[i];
                    string cidUri = "cid:" + normalizedCids[i];
                    if (att.PayloadStream is not null)
                    {
                        var spill = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxUncompressedBytes, stagingDirectory: limits.StagingDirectory);
                        stagedUncompressed[i] = spill;
                        byte[] copyBuf = System.Buffers.ArrayPool<byte>.Shared.Rent(CopyChunkSize);
                        try
                        {
                            int n;
                            while ((n = await att.PayloadStream.ReadAsync(copyBuf.AsMemory(0, CopyChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                                await spill.WriteAsync(copyBuf.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            XmlZeroingArrayPool.Return(copyBuf);
                        }
                        Stream readStream = spill.OpenReadStream();
                        openedSignStreams.Add(readStream);
                        detachedResources.Add(XmlDetachedResource.ForAttachmentContentId(cidUri, readStream));
                    }
                    else
                    {
                        detachedResources.Add(XmlDetachedResource.ForAttachmentContentId(cidUri, att.Payload));
                    }
                }

                // Build SOAP 1.2 envelope with eb:Messaging, optional wsse:Security + wsu:Timestamp, and s:Body.
                TimeProvider clock = request.TimeProvider ?? TimeProvider.System;
                DateTimeOffset createdUtc = clock.GetUtcNow();
                if (DateTimeOffset.MaxValue - createdUtc < request.TimestampTtl)
                    throw As4Exception.Create(As4FailureKind.TimestampInvalid, "AS4_TIMESTAMP_WINDOW_TOO_LARGE");
                DateTimeOffset expiresUtc = createdUtc.Add(request.TimestampTtl);
                bool emitSecurityHeader = pMode.RequireSignature || pMode.RequireTimestamp || (pMode.RequireEncryption && attachments.Count > 0);
                soapEnvelope = BuildSoap12EnvelopeUtf8(
                    effectiveMessaging,
                    request.BodyInnerXmlUtf8.Span,
                    bodyWsuId,
                    emitSecurityHeader,
                    pMode.RequireTimestamp ? tsWsuId : null,
                    createdUtc,
                    expiresUtc,
                    limits);

                // Sign SOAP targets + uncompressed cid: attachments via multi-reference WS-Security signature.
                if (pMode.RequireSignature)
                {
                    var xmlTargets = new List<XmlTargetSelector>(3)
                    {
                        XmlTargetSelector.ForIdentifiedElement(
                            new XmlExpandedName("Messaging", As4Namespaces.EbMs3),
                            XmlIdAttributeRule.WsuId,
                            [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)]),
                        XmlTargetSelector.ForIdentifiedElement(
                            new XmlExpandedName("Body", As4Namespaces.Soap12),
                            XmlIdAttributeRule.WsuId,
                            [new XmlExpandedName("Envelope", As4Namespaces.Soap12)]),
                    };
                    if (pMode.RequireTimestamp)
                    {
                        xmlTargets.Add(XmlTargetSelector.ForIdentifiedElement(
                            new XmlExpandedName("Timestamp", As4Namespaces.Wsu),
                            XmlIdAttributeRule.WsuId,
                            [
                                new XmlExpandedName("Envelope", As4Namespaces.Soap12),
                                new XmlExpandedName("Header", As4Namespaces.Soap12),
                                new XmlExpandedName("Security", As4Namespaces.Wsse),
                            ]));
                    }

                    var placement = XmlTargetSelector.ForElement(
                        new XmlExpandedName("Security", As4Namespaces.Wsse),
                        [new XmlExpandedName("Envelope", As4Namespaces.Soap12), new XmlExpandedName("Header", As4Namespaces.Soap12)]);

                    var signingOptions = new XmlSigningOptions
                    {
                        Profile = pMode.SecurityProfile.SignatureProfile,
                        SignatureAlgorithm = pMode.SignatureAlgorithm,
                        SignatureAlgorithmUri = pMode.SecurityProfile.SignatureProfile.OutboundSignatureAlgorithmUri,
                        DigestAlgorithm = pMode.DigestAlgorithm,
                        CanonicalizationAlgorithm = pMode.CanonicalizationAlgorithm,
                        CustomSignatureProvider = request.CustomSignatureProvider,
                        Limits = limits.ToXmlSecurityLimits(),
                    };

                    try
                    {
                        byte[] signedEnvelope = await XmlStreamingSignature.SignMultiReferenceAsync(
                            soapEnvelope,
                            xmlTargets,
                            placement,
                            request.SigningCredentials!,
                            detachedResources.Count > 0 ? detachedResources : null,
                            signingOptions,
                            cancellationToken).ConfigureAwait(false);
                        CryptographicOperations.ZeroMemory(soapEnvelope);
                        soapEnvelope = signedEnvelope;
                    }
                    catch (XmlSecurityException ex)
                    {
                        throw As4SecurityProfile.MapSecurityException(ex);
                    }
                }

                // STEP 2 & STEP 3 (AS4 §3.1): Compress payload -> Encrypt compressed payload.
                for (int i = 0; i < attachments.Count; i++)
                {
                    As4AttachmentInput att = attachments[i];
                    string normCid = normalizedCids[i];
                    bool shouldCompress = compressFlags[i];

                    As4SpillBuffer? compressedBuffer = null;
                    try
                    {
                        // Determine payload bytes/stream after optional compression.
                        string wireContentType = att.ContentType;
                        if (shouldCompress)
                        {
                            compressedBuffer = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, stagingDirectory: limits.StagingDirectory);
                            if (stagedUncompressed[i] is not null)
                            {
                                using Stream src = stagedUncompressed[i]!.OpenReadStream();
                                _ = await As4GzipCodec.CompressAsync(src, compressedBuffer, limits.MaxAttachmentBytes, request.CompressionLevel, cancellationToken).ConfigureAwait(false);
                            }
                            else
                            {
                                byte[] gz = As4GzipCodec.Compress(att.Payload.Span, (int)Math.Min(limits.MaxAttachmentBytes, int.MaxValue), request.CompressionLevel);
                                try
                                {
                                    await compressedBuffer.WriteAsync(gz, cancellationToken).ConfigureAwait(false);
                                }
                                finally
                                {
                                    CryptographicOperations.ZeroMemory(gz);
                                }
                            }
                            wireContentType = As4Namespaces.ApplicationGzip;
                        }

                        if (pMode.RequireEncryption)
                        {
                            As4SpillBuffer? sourceSpill = compressedBuffer ?? stagedUncompressed[i];
                            XmlPooledBufferWriter? pooledPlaintext = null;
                            try
                            {
                                ReadOnlySpan<byte> plaintextSpan;
                                if (sourceSpill is not null)
                                {
                                    if (sourceSpill.Length > int.MaxValue || sourceSpill.Length > limits.MaxAttachmentBytes)
                                        throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
                                    int maxPlaintextBytes = (int)Math.Min(limits.MaxAttachmentBytes, int.MaxValue);
                                    pooledPlaintext = new XmlPooledBufferWriter(
                                        (int)Math.Min(Math.Max(sourceSpill.Length, 256), 64 * 1024),
                                        zeroBuffersOnDispose: true,
                                        maxPlaintextBytes);
                                    using Stream src = sourceSpill.OpenReadStream();
                                    if (!pooledPlaintext.TryReadFrom(src, cancellationToken))
                                        throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
                                    plaintextSpan = pooledPlaintext.WrittenSpan;
                                }
                                else
                                {
                                    plaintextSpan = att.Payload.Span;
                                }

                                var encOpts = new XmlEncryptionOptions
                                {
                                    Profile = pMode.SecurityProfile.EncryptionProfile,
                                    ContentEncryptionAlgorithm = pMode.ContentEncryptionAlgorithm,
                                    KeyManagementAlgorithm = pMode.KeyManagementAlgorithm,
                                    KeyManagementAlgorithmUri = pMode.SecurityProfile.EncryptionProfile.OutboundKeyManagementAlgorithmUri,
                                    KeyAgreementProvider = request.KeyAgreementProvider,
                                    Limits = limits.ToXmlSecurityLimits(),
                                };

                                var wireSpill = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, stagingDirectory: limits.StagingDirectory);
                                try
                                {
                                    using DetachedEncryptedBinaryResult encResult = XmlEncryption.EncryptDetachedBinary(
                                        plaintextSpan,
                                        "cid:" + normCid,
                                        As4Namespaces.SwA11AttachmentContentOnly,
                                        request.EncryptionRecipient!,
                                        encOpts);

                                    encryptedDataDescriptors.Add(encResult.ToEncryptedDataXmlUtf8Bytes());
                                    await wireSpill.WriteAsync(encResult.CipherPayload, cancellationToken).ConfigureAwait(false);
                                    wireAttachments.Add((normCid, "application/octet-stream", wireSpill));
                                }
                                catch (XmlSecurityException ex)
                                {
                                    await wireSpill.DisposeAsync().ConfigureAwait(false);
                                    throw As4SecurityProfile.MapSecurityException(ex);
                                }
                                catch
                                {
                                    await wireSpill.DisposeAsync().ConfigureAwait(false);
                                    throw;
                                }
                            }
                            finally
                            {
                                pooledPlaintext?.Dispose();
                            }

                            if (compressedBuffer is not null)
                            {
                                await compressedBuffer.DisposeAsync().ConfigureAwait(false);
                                compressedBuffer = null;
                            }
                        }
                        else if (compressedBuffer is not null)
                        {
                            wireAttachments.Add((normCid, wireContentType, compressedBuffer));
                            compressedBuffer = null;
                        }
                        else if (stagedUncompressed[i] is not null)
                        {
                            wireAttachments.Add((normCid, wireContentType, stagedUncompressed[i]!));
                            stagedUncompressed[i] = null;
                        }
                        else
                        {
                            var wireSpill = As4SpillBuffer.FromBytes(att.Payload.Span, limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, limits.StagingDirectory);
                            wireAttachments.Add((normCid, wireContentType, wireSpill));
                        }
                    }
                    finally
                    {
                        if (compressedBuffer is not null)
                            await compressedBuffer.DisposeAsync().ConfigureAwait(false);
                    }
                }

                // Splice <xenc:EncryptedData> descriptors inside </wsse:Security> (outside <ds:Signature>).
                if (encryptedDataDescriptors.Count > 0)
                {
                    byte[] splicedEnvelope = SpliceIntoWsseSecurity(soapEnvelope, encryptedDataDescriptors, limits);
                    CryptographicOperations.ZeroMemory(soapEnvelope);
                    soapEnvelope = splicedEnvelope;
                }

                string boundary = XmlMultipartContentType.CreateBoundary("stx-as4");
                string startCid = $"soap-{idSuffix}@as4.local";
                string contentTypeHeader = As4MimeCodec.BuildContentTypeHeader(boundary, startCid);
                string messageId = request.Messaging.UserMessage?.MessageInfo.MessageId
                    ?? request.Messaging.SignalMessage!.MessageInfo.MessageId;

                var result = new As4ProtectedMessage(contentTypeHeader, boundary, startCid, messageId, soapEnvelope, wireAttachments);
                ownershipTransferred = true;
                return result;
            }
            finally
            {
                for (int i = 0; i < openedSignStreams.Count; i++)
                    await openedSignStreams[i].DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            for (int i = 0; i < encryptedDataDescriptors.Count; i++)
                CryptographicOperations.ZeroMemory(encryptedDataDescriptors[i]);
            if (!ownershipTransferred)
            {
                if (soapEnvelope is not null)
                    CryptographicOperations.ZeroMemory(soapEnvelope);
                for (int i = 0; i < wireAttachments.Count; i++)
                    await wireAttachments[i].WirePayload.DisposeAsync().ConfigureAwait(false);
            }
            for (int i = 0; i < stagedUncompressed.Length; i++)
            {
                if (stagedUncompressed[i] is not null)
                    await stagedUncompressed[i]!.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    internal static byte[] BuildSoap12EnvelopeUtf8(
        EbMs3Messaging messaging,
        ReadOnlySpan<byte> bodyInnerXmlUtf8,
        string bodyWsuId,
        bool includeSecurityHeader,
        string? timestampWsuId,
        DateTimeOffset createdUtc,
        DateTimeOffset expiresUtc,
        As4Limits limits)
    {
        using var buffer = new XmlPooledBufferWriter(2048 + bodyInnerXmlUtf8.Length);
        WriteSoap12EnvelopeUtf8(
            buffer,
            messaging,
            bodyInnerXmlUtf8,
            bodyWsuId,
            includeSecurityHeader,
            timestampWsuId,
            createdUtc,
            expiresUtc,
            limits);
        return buffer.WrittenSpan.ToArray();
    }

    internal static void WriteSoap12EnvelopeUtf8(
        IBufferWriter<byte> destination,
        EbMs3Messaging messaging,
        ReadOnlySpan<byte> bodyInnerXmlUtf8,
        string bodyWsuId,
        bool includeSecurityHeader,
        string? timestampWsuId,
        DateTimeOffset createdUtc,
        DateTimeOffset expiresUtc,
        As4Limits limits)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!bodyInnerXmlUtf8.IsEmpty)
        {
            if (bodyInnerXmlUtf8.Length > limits.MaxEnvelopeBytes)
                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ENVELOPE_BYTES");
            ValidateBodyInnerXml(bodyInnerXmlUtf8, limits);
        }

        var writerOptions = new XmlWriterOptions
        {
            NamespaceMode = true,
            LexicalMode = true,
            MaxDepth = limits.MaxXmlDepth,
            MaxAttributes = limits.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = limits.MaxEnvelopeBytes,
        };

        try
        {
            using var writer = new Utf8XmlWriter(destination, writerOptions);
            writer.StartElement("s:Envelope");
            writer.Attribute("xmlns:s", As4Namespaces.Soap12);
            writer.Attribute("xmlns:wsu", As4Namespaces.Wsu);

            writer.StartElement("s:Header");
            EbMs3HeaderSerializer.WriteTo(writer, messaging, includeSoapMustUnderstand: true, includeWsuNamespace: true);

            if (includeSecurityHeader)
            {
                writer.StartElement("wsse:Security");
                writer.Attribute("xmlns:wsse", As4Namespaces.Wsse);
                writer.Attribute("s:mustUnderstand", "true");
                if (timestampWsuId is not null)
                {
                    writer.StartElement("wsu:Timestamp");
                    writer.Attribute("wsu:Id", timestampWsuId);
                    writer.StartElement("wsu:Created");
                    writer.Text(createdUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                    writer.EndElement();
                    writer.StartElement("wsu:Expires");
                    writer.Text(expiresUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                    writer.EndElement();
                    writer.EndElement();
                }
                writer.FullEndElement(); // wsse:Security
            }

            writer.EndElement(); // s:Header

            writer.StartElement("s:Body");
            writer.Attribute("wsu:Id", bodyWsuId);
            if (!bodyInnerXmlUtf8.IsEmpty)
                writer.WriteRawUtf8(bodyInnerXmlUtf8);
            writer.EndElement(); // s:Body

            writer.EndElement(); // s:Envelope
            writer.Complete();
        }
        catch (As4Exception)
        {
            throw;
        }
        catch (XmlProcessingException ex)
        {
            throw As4Exception.Create(
                ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or
                    XmlProcessingFailureKind.MaxAttributesExceeded or
                    XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
                    XmlProcessingFailureKind.MaxNameLengthExceeded or
                    XmlProcessingFailureKind.MaxSizeExceeded
                    ? As4FailureKind.LimitExceeded
                    : As4FailureKind.InvalidMessage,
                ex.FailureKind == XmlProcessingFailureKind.DtdProhibited
                    ? "AS4_DTD_PROHIBITED"
                    : ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded
                        ? "AS4_LIMIT_ENVELOPE_BYTES"
                        : "AS4_INVALID_BODY_XML",
                ex);
        }
        catch (FormatException ex)
        {
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_BODY_XML", ex);
        }
    }

    private static void ValidateBodyInnerXml(ReadOnlySpan<byte> xmlUtf8, As4Limits limits)
    {
        // Reject leading UTF-8 BOM (EF BB BF) inside an inner XML fragment.
        if (xmlUtf8.Length >= 3 && xmlUtf8[0] == 0xEF && xmlUtf8[1] == 0xBB && xmlUtf8[2] == 0xBF)
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_BODY_XML");

        int bodyMaxDepth = limits.MaxXmlDepth - 2;
        try
        {
            var reader = new Utf8XmlReader(xmlUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                FragmentMode = true,
                MaxDepth = Math.Max(1, bodyMaxDepth),
                MaxAttributes = limits.MaxXmlAttributes,
                SkipComments = false,
                SkipProcessingInstructions = false,
                SkipWhitespace = false,
            }));

            using var nsResolver = new Utf8XmlNamespaceResolver();
            using var startTag = new Utf8XmlStartTag();

            // Seed namespaces inherited from <s:Envelope> ('xml' is built into Utf8XmlNamespaceResolver).
            nsResolver.PushScope();
            nsResolver.Declare("s"u8, Soap12NsUtf8);
            nsResolver.Declare("wsu"u8, WsuNsUtf8);

            bool hasToken = reader.Read();
            while (hasToken)
            {
                if (reader.TokenType == XmlTokenType.XmlDeclaration)
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_BODY_XML");

                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (bodyMaxDepth <= 0 || reader.CurrentDepth > bodyMaxDepth)
                        throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_INVALID_BODY_XML");

                    nsResolver.PushScope();
                    startTag.SetElement(in reader);

                    hasToken = reader.Read();
                    while (hasToken && reader.TokenType == XmlTokenType.Attribute)
                    {
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                        {
                            nsResolver.DeclareAttributeValue(declaredPrefix, ref reader);
                        }
                        else
                        {
                            startTag.AddAttribute(in reader, skipNamespaceDeclarations: true);
                        }
                        hasToken = reader.Read();
                    }

                    if (!startTag.TryResolveNamespaces(nsResolver, out _, checkDuplicateExpandedAttributes: true))
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNDECLARED_NAMESPACE");
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement && nsResolver.CurrentDepth > 1)
                    nsResolver.PopScope();

                hasToken = reader.Read();
            }
        }
        catch (As4Exception)
        {
            throw;
        }
        catch (XmlProcessingException ex)
        {
            throw As4Exception.Create(
                ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or
                    XmlProcessingFailureKind.MaxAttributesExceeded or
                    XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded or
                    XmlProcessingFailureKind.MaxNameLengthExceeded or
                    XmlProcessingFailureKind.MaxSizeExceeded
                    ? As4FailureKind.LimitExceeded
                    : As4FailureKind.InvalidMessage,
                ex.FailureKind == XmlProcessingFailureKind.DtdProhibited ? "AS4_DTD_PROHIBITED" : "AS4_INVALID_BODY_XML",
                ex);
        }
        catch (FormatException ex)
        {
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_BODY_XML", ex);
        }
        catch (NotSupportedException ex)
        {
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_BODY_XML", ex);
        }
    }

    internal static bool TryLocateWsseSecurityInsertionPoint(
        ReadOnlySpan<byte> soapEnvelope,
        As4Limits limits,
        out int insertionOffset,
        out bool isSelfClosing,
        out ReadOnlySpan<byte> securityQNameUtf8)
    {
        insertionOffset = -1;
        isSelfClosing = false;
        securityQNameUtf8 = default;

        if (soapEnvelope.IsEmpty)
            return false;

        try
        {
            var reader = new Utf8XmlReader(soapEnvelope, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
            {
                MaxDepth = limits.MaxXmlDepth,
                MaxAttributes = limits.MaxXmlAttributes,
                SkipComments = false,
                SkipProcessingInstructions = false,
                SkipWhitespace = false,
            }));

            using var nsResolver = new Utf8XmlNamespaceResolver();
            using var startTag = new Utf8XmlStartTag();

            int depth = 0;
            bool inSoapEnvelope = false;
            bool inSoapHeader = false;
            bool inTargetSecurity = false;
            int securityQNameStart = -1;
            int securityQNameLen = 0;

            bool hasToken = reader.Read();
            while (hasToken)
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    if (!startTag.TryReadStartTag(ref reader, nsResolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: false))
                        return false;

                    depth++;
                    if (depth == 1)
                    {
                        inSoapEnvelope =
                            startTag.ElementNamespaceUriUtf8.SequenceEqual(Soap12NsUtf8) &&
                            startTag.ElementLocalNameUtf8.SequenceEqual("Envelope"u8);
                    }
                    else if (depth == 2)
                    {
                        inSoapHeader = inSoapEnvelope &&
                            startTag.ElementNamespaceUriUtf8.SequenceEqual(Soap12NsUtf8) &&
                            startTag.ElementLocalNameUtf8.SequenceEqual("Header"u8);
                    }
                    else if (depth == 3 &&
                             inSoapHeader &&
                             startTag.ElementNamespaceUriUtf8.SequenceEqual(WsseNsUtf8) &&
                             startTag.ElementLocalNameUtf8.SequenceEqual("Security"u8))
                    {
                        inTargetSecurity = true;
                        securityQNameStart = checked((int)startTag.ElementTokenStartIndex + 1);
                        securityQNameLen = startTag.ElementNameUtf8.Length;
                    }
                    continue;
                }

                if (reader.TokenType == XmlTokenType.EndElement)
                {
                    if (inTargetSecurity && depth == 3)
                    {
                        if (reader.IsEmptyElement)
                        {
                            int slashOffset = checked((int)reader.BytesConsumed - 2);
                            if (slashOffset < 0 ||
                                slashOffset + 2 > soapEnvelope.Length ||
                                soapEnvelope[slashOffset] != (byte)'/' ||
                                soapEnvelope[slashOffset + 1] != (byte)'>' ||
                                securityQNameStart < 0 ||
                                securityQNameLen <= 0 ||
                                securityQNameStart + securityQNameLen > soapEnvelope.Length)
                            {
                                return false;
                            }

                            insertionOffset = slashOffset;
                            isSelfClosing = true;
                            securityQNameUtf8 = soapEnvelope.Slice(securityQNameStart, securityQNameLen);
                            return true;
                        }

                        int closeOffset = checked((int)reader.TokenStartIndex);
                        if (closeOffset < 0 ||
                            closeOffset + 2 > soapEnvelope.Length ||
                            soapEnvelope[closeOffset] != (byte)'<' ||
                            soapEnvelope[closeOffset + 1] != (byte)'/')
                        {
                            return false;
                        }

                        insertionOffset = closeOffset;
                        isSelfClosing = false;
                        securityQNameUtf8 = default;
                        return true;
                    }

                    if (depth == 3) inTargetSecurity = false;
                    else if (depth == 2) inSoapHeader = false;
                    else if (depth == 1) inSoapEnvelope = false;

                    if (depth > 0) depth--;
                    if (nsResolver.CurrentDepth > 0) nsResolver.PopScope();
                }

                hasToken = reader.Read();
            }
        }
        catch (XmlProcessingException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        return false;
    }

    internal static byte[] SpliceIntoWsseSecurity(byte[] soapEnvelope, ReadOnlySpan<byte> payloadUtf8, As4Limits limits)
    {
        ReadOnlySpan<byte> span = soapEnvelope;
        if (!TryLocateWsseSecurityInsertionPoint(span, limits, out int insertOffset, out bool isSelfClosing, out ReadOnlySpan<byte> qNameUtf8))
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_SECURITY_HEADER_MISSING");

        if (!isSelfClosing)
        {
            byte[] result = new byte[checked(soapEnvelope.Length + payloadUtf8.Length)];
            span[..insertOffset].CopyTo(result);
            payloadUtf8.CopyTo(result.AsSpan(insertOffset));
            span[insertOffset..].CopyTo(result.AsSpan(insertOffset + payloadUtf8.Length));
            return result;
        }

        // Convert self-closing "<qname .../>" at insertOffset into "<qname ...>{payload}</qname>".
        int expandedLen = checked(insertOffset + 1 + payloadUtf8.Length + 2 + qNameUtf8.Length + 1 + (span.Length - (insertOffset + 2)));
        byte[] expanded = new byte[expandedLen];
        int outPos = 0;
        span[..insertOffset].CopyTo(expanded.AsSpan(outPos)); outPos += insertOffset;
        expanded[outPos++] = (byte)'>';
        payloadUtf8.CopyTo(expanded.AsSpan(outPos)); outPos += payloadUtf8.Length;
        expanded[outPos++] = (byte)'<';
        expanded[outPos++] = (byte)'/';
        qNameUtf8.CopyTo(expanded.AsSpan(outPos)); outPos += qNameUtf8.Length;
        expanded[outPos++] = (byte)'>';
        span[(insertOffset + 2)..].CopyTo(expanded.AsSpan(outPos));
        return expanded;
    }

    private static byte[] SpliceIntoWsseSecurity(byte[] soapEnvelope, List<byte[]> descriptors, As4Limits limits)
    {
        ReadOnlySpan<byte> span = soapEnvelope;
        if (!TryLocateWsseSecurityInsertionPoint(span, limits, out int insertOffset, out bool isSelfClosing, out ReadOnlySpan<byte> qNameUtf8))
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_SECURITY_HEADER_MISSING");

        int extraLen = 0;
        for (int i = 0; i < descriptors.Count; i++)
            extraLen = checked(extraLen + descriptors[i].Length);

        if (!isSelfClosing)
        {
            byte[] result = new byte[checked(soapEnvelope.Length + extraLen)];
            span[..insertOffset].CopyTo(result);
            int pos = insertOffset;
            for (int i = 0; i < descriptors.Count; i++)
            {
                descriptors[i].CopyTo(result.AsSpan(pos));
                pos += descriptors[i].Length;
            }
            span[insertOffset..].CopyTo(result.AsSpan(pos));
            return result;
        }

        int expandedLen = checked(insertOffset + 1 + extraLen + 2 + qNameUtf8.Length + 1 + (span.Length - (insertOffset + 2)));
        byte[] expanded = new byte[expandedLen];
        int outPos = 0;
        span[..insertOffset].CopyTo(expanded.AsSpan(outPos)); outPos += insertOffset;
        expanded[outPos++] = (byte)'>';
        for (int i = 0; i < descriptors.Count; i++)
        {
            descriptors[i].CopyTo(expanded.AsSpan(outPos));
            outPos += descriptors[i].Length;
        }
        expanded[outPos++] = (byte)'<';
        expanded[outPos++] = (byte)'/';
        qNameUtf8.CopyTo(expanded.AsSpan(outPos)); outPos += qNameUtf8.Length;
        expanded[outPos++] = (byte)'>';
        span[(insertOffset + 2)..].CopyTo(expanded.AsSpan(outPos));
        return expanded;
    }
}
