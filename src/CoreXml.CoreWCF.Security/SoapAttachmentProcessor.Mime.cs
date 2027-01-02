using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Mtom;
using Microsoft.Net.Http.Headers;

namespace CoreXml.CoreWCF.Security;

public static partial class SoapAttachmentProcessor
{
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
        if (!XmlMultipartContentType.TryParse(
            contentTypeHeader,
            out XmlMultipartContentType? parsed,
            requireMultipartRelated: true,
            rejectDuplicateParameters: true))
        {
            if (XmlMultipartContentType.TryParse(
                contentTypeHeader,
                out _,
                requireMultipartRelated: true,
                rejectDuplicateParameters: false))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_DUPLICATE_CT_PARAM");
            }

            if (string.IsNullOrWhiteSpace(contentTypeHeader) ||
                !contentTypeHeader.AsSpan().TrimStart().StartsWith("multipart/related", StringComparison.OrdinalIgnoreCase))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_NOT_MULTIPART_RELATED");
            }

            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_BOUNDARY");
        }

        if (parsed.Boundary.Length > 128)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_BOUNDARY");

        // Keep legacy cid:<...> normalization fallback via raw parsed.Start.
        string startCid = NormalizeContentIdToken(parsed.Start);
        if (startCid.Length == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_START_CID");

        string? typeParam = parsed.Type;
        string? startInfo = parsed.StartInfo;

        if (model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized)
        {
            if (!string.Equals(typeParam, XopMediaType, StringComparison.OrdinalIgnoreCase) ||
                (startInfo is not null && !startInfo.StartsWith(Soap12MediaType, StringComparison.OrdinalIgnoreCase)))
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_MTOM_CONTENT_TYPE_REQUIRED");
            }
        }
        else if (typeParam is not null &&
            !typeParam.Equals(Soap12MediaType, StringComparison.OrdinalIgnoreCase) &&
            !typeParam.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNSUPPORTED_ROOT_TYPE");
        }

        return (parsed.Boundary, startCid, typeParam ?? Soap12MediaType);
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
        using var reader = new XmlMultipartReader(
            multipartStream,
            boundary,
            new XmlMultipartReaderOptions
            {
                MaxParts = limits.MaxParts,
                MaxHeadersPerPart = limits.MaxHeadersPerPart,
                MaxHeaderBytes = limits.MaxHeaderBytesPerPart,
                MaxPartBodyBytes = bodyLimit,
                RejectDuplicateHeaders = true,
                ZeroBuffersOnDispose = true,
            },
            leaveOpen: true);

        long totalDecoded = 0;
        long retainedMem = 0;
        long diskStaging = 0;
        byte[]? rootSoap = null;
        bool rootSoapTransferred = false;
        var seenCids = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                XmlMultipartSection? section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false);
                if (section is null)
                    break;

                var partHeaders = new Dictionary<string, string>(section.Headers, StringComparer.OrdinalIgnoreCase);

                if (!partHeaders.TryGetValue("Content-ID", out string? rawCid))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_CONTENT_ID");
                string cid = NormalizeContentIdToken(rawCid);
                if (cid.Length == 0)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_CONTENT_ID");
                if (!seenCids.Add(cid))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_CONTENT_ID");

                string partCt = partHeaders.TryGetValue("Content-Type", out string? ctVal) && !string.IsNullOrWhiteSpace(ctVal)
                    ? ctVal
                    : "application/octet-stream";

                SoapAttachmentTransferEncoding transferEnc = ParseTransferEncoding(
                    partHeaders.TryGetValue("Content-Transfer-Encoding", out string? teVal) ? teVal : null);

                if (string.Equals(cid, startCid, StringComparison.Ordinal))
                {
                    if (rootSoap is not null)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.AmbiguousTarget, "CXML_ATT_DUPLICATE_ROOT_PART");
                    if (!MediaTypeHeaderValue.TryParse(partCt, out MediaTypeHeaderValue? rootMedia))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNSUPPORTED_ROOT_TYPE");
                    bool validRootMedia = model == SoapAttachmentSecurityModel.MtomXopBinaryOptimized
                        ? rootMedia.MediaType.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase)
                        : (rootMedia.MediaType.Equals(expectedRootType, StringComparison.OrdinalIgnoreCase) ||
                           rootMedia.MediaType.Equals(Soap12MediaType, StringComparison.OrdinalIgnoreCase) ||
                           rootMedia.MediaType.Equals(XopMediaType, StringComparison.OrdinalIgnoreCase));
                    if (!validRootMedia)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNSUPPORTED_ROOT_TYPE");

                    rootSoap = await ReadDecodedPartToByteArrayAsync(
                        section.Body,
                        transferEnc,
                        limits.XmlLimits.MaxInputBytes,
                        cancellationToken).ConfigureAwait(false);
                    totalDecoded += rootSoap.Length;
                    if (totalDecoded > limits.MaxAggregateDecodedBytes + (cipherOverheadPerPart * limits.MaxParts))
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");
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
            rootSoapTransferred = true;
        }
        catch (XmlSecurityException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_EXCEEDED", ex);
        }
        catch (XmlProcessingException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_TRUNCATED_MULTIPART", ex);
        }
        catch (IOException ex)
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_TRUNCATED_MULTIPART", ex);
        }
        finally
        {
            if (!rootSoapTransferred && rootSoap is not null)
                CryptographicOperations.ZeroMemory(rootSoap);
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
        throw SecurityFailures.Create(XmlSecurityFailureKind.ProfileMismatch, "CXML_ATT_UNSUPPORTED_TRANSFER_ENCODING");
    }

    private static async ValueTask<byte[]> ReadDecodedPartToByteArrayAsync(
        Stream body,
        SoapAttachmentTransferEncoding transferEncoding,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new XmlPooledBufferWriter(Math.Min(maxBytes, 16 * 1024), zeroBuffersOnDispose: true, maxBytes: maxBytes);
        if (transferEncoding != SoapAttachmentTransferEncoding.Base64)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int budget = maxBytes - buffer.WrittenCount;
                if (budget == 0)
                {
                    byte[] probe = ArrayPool<byte>.Shared.Rent(1);
                    try
                    {
                        if (await body.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0)
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES");
                    }
                    finally
                    {
                        XmlZeroingArrayPool.Return(probe);
                    }
                    break;
                }

                int request = Math.Min(budget, 16 * 1024);
                Memory<byte> dest = buffer.GetMemory(request);
                int toRead = Math.Min(dest.Length, budget);
                buffer.RecordScratchExtent(toRead);
                int read = await body.ReadAsync(dest[..toRead], cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                if (transferEncoding == SoapAttachmentTransferEncoding.SevenBit && !Ascii.IsValid(dest.Span[..read]))
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_7BIT");
                buffer.Advance(read);
            }

            return buffer.ToArray();
        }

        using var b64Decoder = new Utf8XmlBase64Decoder(maxBytes, zeroBuffersOnDispose: true);
        byte[] readBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await body.ReadAsync(readBuf.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                try
                {
                    b64Decoder.Decode(readBuf.AsSpan(0, read), buffer);
                }
                catch (FormatException ex)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_BASE64", ex);
                }
                catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES", ex);
                }
            }

            try
            {
                b64Decoder.Complete(requireNonEmpty: false);
            }
            catch (FormatException ex)
            {
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_BASE64", ex);
            }

            return buffer.ToArray();
        }
        finally
        {
            XmlZeroingArrayPool.Return(readBuf);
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES");
        if (currentAggregateDecoded + payload.Length > limits.MaxAggregateDecodedBytes + (extraPartOverheadBytes * limits.MaxParts))
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");

        long memBudgetRemaining = Math.Max(0, limits.MaxRetainedMemoryBytes - currentRetainedMem);
        int maxInMem = (int)Math.Min(limits.MaxInMemoryPartBytes, memBudgetRemaining);
        if (payload.Length > maxInMem && currentDiskStaging + payload.Length > limits.MaxTotalStagingBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_STAGING_BYTES");

        XmlEncryptedSpillBuffer? storage = null;
        try
        {
            storage = new XmlEncryptedSpillBuffer(
                inMemoryThresholdBytes: maxInMem,
                maxBytes: payload.Length,
                stagingDirectory: limits.StagingDirectory,
                filePrefix: "stx-att",
                zeroBuffersOnDispose: true);
            await storage.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await storage.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
            var staged = new StagedAttachment(cid, contentType, transferEncoding, headers, storage);
            storage = null;
            return staged;
        }
        finally
        {
            storage?.Dispose();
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");

        long memBudgetRemaining = Math.Max(0, limits.MaxRetainedMemoryBytes - currentRetainedMem);
        int maxInMem = (int)Math.Min(limits.MaxInMemoryPartBytes, memBudgetRemaining);
        long maxDiskRemaining = Math.Max(0, limits.MaxTotalStagingBytes - currentDiskStaging);

        XmlEncryptedSpillBuffer? storage = null;
        using Utf8XmlBase64Decoder? b64Decoder = decodeTransferEncoding == SoapAttachmentTransferEncoding.Base64
            ? new Utf8XmlBase64Decoder(maxAllowedPart, zeroBuffersOnDispose: true)
            : null;
        using XmlPooledBufferWriter? b64Chunk = b64Decoder is not null
            ? new XmlPooledBufferWriter(12 * 1024, zeroBuffersOnDispose: true)
            : null;
        byte[]? readBuf = null;
        try
        {
            storage = new XmlEncryptedSpillBuffer(
                inMemoryThresholdBytes: maxInMem,
                maxBytes: maxAllowedPart,
                stagingDirectory: limits.StagingDirectory,
                filePrefix: "stx-att",
                zeroBuffersOnDispose: true);
            readBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(readBuf.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                IMemoryOwner<byte>? b64Lease = null;
                try
                {
                    ReadOnlyMemory<byte> chunk;
                    if (b64Decoder is null)
                    {
                        if (decodeTransferEncoding == SoapAttachmentTransferEncoding.SevenBit && !Ascii.IsValid(readBuf.AsSpan(0, read)))
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_7BIT");
                        chunk = readBuf.AsMemory(0, read);
                    }
                    else
                    {
                        b64Chunk!.Reset();
                        try
                        {
                            b64Decoder.Decode(readBuf.AsSpan(0, read), b64Chunk);
                        }
                        catch (FormatException ex)
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_BASE64", ex);
                        }
                        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
                        {
                            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES", ex);
                        }
                        if (b64Chunk.WrittenCount == 0)
                            continue;
                        b64Lease = b64Chunk.LeaseWrittenMemory();
                        chunk = b64Lease.Memory;
                    }

                    long nextTotal = storage.Length + chunk.Length;
                    if (nextTotal > maxAllowedPart)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES");

                    // Pre-check disk staging budget BEFORE triggering spill so CXML_ATT_LIMIT_STAGING_BYTES fails without creating a temp file.
                    if ((storage.IsSpilledToDisk || nextTotal > maxInMem) && nextTotal > maxDiskRemaining)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_STAGING_BYTES");

                    await storage.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    b64Lease?.Dispose();
                }
            }

            if (b64Decoder is not null)
            {
                try
                {
                    b64Decoder.Complete(requireNonEmpty: false);
                }
                catch (FormatException ex)
                {
                    throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_INVALID_BASE64", ex);
                }
            }

            await storage.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
            var staged = new StagedAttachment(
                cid,
                contentType,
                overrideTransferEncodingForEmit ?? decodeTransferEncoding,
                headers,
                storage);
            storage = null;
            return staged;
        }
        finally
        {
            try
            {
                storage?.Dispose();
            }
            finally
            {
                if (readBuf is not null)
                    XmlZeroingArrayPool.Return(readBuf);
            }
        }
    }

    private static bool ContainsMimeControl(string value) => WsSecurityXmlHelpers.ContainsMimeControl(value);

    private static async ValueTask WriteAttachmentPartAsync(XmlMultipartWriter writer, StagedAttachment part, CancellationToken ct)
    {
        XmlMultipartTransferEncoding te = part.TransferEncoding switch
        {
            SoapAttachmentTransferEncoding.Binary => XmlMultipartTransferEncoding.Binary,
            SoapAttachmentTransferEncoding.EightBit => XmlMultipartTransferEncoding.EightBit,
            SoapAttachmentTransferEncoding.SevenBit => XmlMultipartTransferEncoding.SevenBit,
            SoapAttachmentTransferEncoding.Base64 => XmlMultipartTransferEncoding.Base64,
            _ => XmlMultipartTransferEncoding.Binary,
        };

        if (part.TryLeaseMemory(out IMemoryOwner<byte>? lease))
        {
            using (lease)
            {
                await writer.WritePartAsync(
                    lease.Memory,
                    part.ContentType,
                    part.ContentId,
                    te,
                    part.Headers,
                    ct).ConfigureAwait(false);
            }
        }
        else
        {
            using Stream src = part.OpenReadStream();
            _ = await writer.WritePartAsync(
                src,
                part.ContentType,
                part.ContentId,
                te,
                part.Headers,
                cancellationToken: ct).ConfigureAwait(false);
        }
    }

    private sealed class StagedAttachment(
        string contentId,
        string contentType,
        SoapAttachmentTransferEncoding transferEncoding,
        Dictionary<string, string> headers,
        XmlEncryptedSpillBuffer storage) : IDisposable
    {
        private XmlEncryptedSpillBuffer? _storage = storage;
        private bool _transferred;
        private bool _disposed;

        public string ContentId { get; } = contentId;
        public string ContentType { get; } = contentType;
        public SoapAttachmentTransferEncoding TransferEncoding { get; } = transferEncoding;
        public Dictionary<string, string> Headers { get; } = headers;
        public long Length { get; } = storage.Length;
        public long RetainedMemoryBytes => _storage?.RetainedMemoryBytes ?? 0;
        public long DiskStagingBytes => _storage?.DiskStagingBytes ?? 0;

        public bool TryGetMemorySpan(out ReadOnlySpan<byte> span)
        {
            if (_storage is not null)
                return _storage.TryGetWrittenSpan(out span);
            span = default;
            return false;
        }

        public bool TryLeaseMemory([NotNullWhen(true)] out IMemoryOwner<byte>? lease)
        {
            if (_storage is not null)
                return _storage.TryLeaseWrittenMemory(out lease);
            lease = null;
            return false;
        }

        public Stream OpenReadStream() => _storage!.OpenReadStream();

        public VerifiedSoapAttachment TransferToVerified(string? documentId, byte[] payloadSha256, bool wasEncrypted)
        {
            XmlEncryptedSpillBuffer buffer = _storage!;
            var verified = new VerifiedSoapAttachment(
                ContentId,
                documentId,
                ContentType,
                Headers.AsReadOnly(),
                Length,
                payloadSha256,
                wasEncrypted,
                buffer);
            _transferred = true;
            _storage = null;
            return verified;
        }

        public void Dispose()
        {
            if (_disposed || _transferred) return;
            _disposed = true;
            XmlEncryptedSpillBuffer? buffer = _storage;
            _storage = null;
            buffer?.Dispose();
        }
    }

    private sealed class HashingReadStream(Stream inner, IncrementalHash hasher) : Stream
    {
        private bool _disposed;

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

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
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
            if (disposing && !_disposed)
            {
                _disposed = true;
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await inner.DisposeAsync().ConfigureAwait(false);
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
