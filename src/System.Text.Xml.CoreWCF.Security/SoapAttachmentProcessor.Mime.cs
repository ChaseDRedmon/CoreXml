using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace System.Text.Xml.CoreWCF.Security;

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


    private static string CreateStagingFilePath(string? stagingDirectory)
    {
        string dir = string.IsNullOrWhiteSpace(stagingDirectory) ? Path.GetTempPath() : stagingDirectory;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "stx-att-" + Guid.NewGuid().ToString("N") + ".tmp");
    }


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
