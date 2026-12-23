using System.Buffers;
using System.Buffers.Text;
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
        if (!MediaTypeHeaderValue.TryParse(contentTypeHeader, out MediaTypeHeaderValue? media) ||
            !media.MediaType.Equals("multipart/related", StringComparison.OrdinalIgnoreCase))
        {
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_NOT_MULTIPART_RELATED");
        }

        string? boundary = GetQuotedParam(media, "boundary");
        string? startRaw = GetQuotedParam(media, "start");
        string? typeParam = GetQuotedParam(media, "type");
        string? startInfo = GetQuotedParam(media, "start-info");

        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128 || !IsPrintableAscii(boundary))
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_BOUNDARY");

        string startCid = NormalizeContentIdToken(startRaw);
        if (startCid.Length == 0)
            throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_MISSING_START_CID");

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
                throw SecurityFailures.Create(XmlSecurityFailureKind.InvalidInput, "CXML_ATT_DUPLICATE_CT_PARAM");
            found = HeaderUtilities.RemoveQuotes(p.Value).ToString();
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
                        CryptographicOperations.ZeroMemory(probe.AsSpan(0, 1));
                        ArrayPool<byte>.Shared.Return(probe, clearArray: true);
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

        byte[] readBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using var b64Decoder = new Utf8XmlBase64Decoder(maxBytes, zeroBuffersOnDispose: true);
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
            CryptographicOperations.ZeroMemory(readBuf.AsSpan(0, 16 * 1024));
            ArrayPool<byte>.Shared.Return(readBuf, clearArray: true);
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

        if (payload.Length <= limits.MaxInMemoryPartBytes &&
            currentRetainedMem + payload.Length <= limits.MaxRetainedMemoryBytes)
        {
            byte[] copy = payload.ToArray();
            return new StagedAttachment(cid, contentType, transferEncoding, headers, copy.Length, copy, tempFilePath: null);
        }

        if (currentDiskStaging + payload.Length > limits.MaxTotalStagingBytes)
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_STAGING_BYTES");

        string tempPath = CreateStagingFilePath(limits.StagingDirectory);
        try
        {
            using FileStream fs = CreatePrivateStagingFileStream(tempPath);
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
            throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_AGGREGATE_BYTES");

        long memBudgetRemaining = Math.Max(0, limits.MaxRetainedMemoryBytes - currentRetainedMem);
        long maxInMem = Math.Min(limits.MaxInMemoryPartBytes, memBudgetRemaining);
        long maxDiskRemaining = Math.Max(0, limits.MaxTotalStagingBytes - currentDiskStaging);

        XmlPooledBufferWriter? memSink = new(Math.Min((int)Math.Min(maxInMem, 16 * 1024), 16 * 1024), zeroBuffersOnDispose: true);
        FileStream? fileSink = null;
        string? tempPath = null;
        long totalWritten = 0;
        byte[] readBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using Utf8XmlBase64Decoder? b64Decoder = decodeTransferEncoding == SoapAttachmentTransferEncoding.Base64
            ? new Utf8XmlBase64Decoder(maxAllowedPart, zeroBuffersOnDispose: true)
            : null;
        using XmlPooledBufferWriter? b64Chunk = b64Decoder is not null
            ? new XmlPooledBufferWriter(12 * 1024, zeroBuffersOnDispose: true)
            : null;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(readBuf.AsMemory(0, 16 * 1024), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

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
                    chunk = b64Chunk.WrittenMemory;
                    if (chunk.IsEmpty)
                        continue;
                }

                if (totalWritten + chunk.Length > maxAllowedPart)
                    throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_PART_BYTES");

                if (fileSink is null && totalWritten + chunk.Length > maxInMem)
                {
                    if (totalWritten + chunk.Length > maxDiskRemaining)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_STAGING_BYTES");

                    tempPath = CreateStagingFilePath(limits.StagingDirectory);
                    fileSink = CreatePrivateStagingFileStream(tempPath);
                    if (memSink is not null && memSink.WrittenCount > 0)
                    {
                        await fileSink.WriteAsync(memSink.WrittenMemory, cancellationToken).ConfigureAwait(false);
                    }
                    memSink?.Dispose();
                    memSink = null;
                }

                if (fileSink is not null)
                {
                    if (totalWritten + chunk.Length > maxDiskRemaining)
                        throw SecurityFailures.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_ATT_LIMIT_STAGING_BYTES");
                    await fileSink.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    chunk.Span.CopyTo(memSink!.GetSpan(chunk.Length));
                    memSink.Advance(chunk.Length);
                }

                totalWritten += chunk.Length;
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
            memSink?.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(readBuf.AsSpan(0, 16 * 1024));
            ArrayPool<byte>.Shared.Return(readBuf, clearArray: true);
        }
    }


    private static bool IsPrintableAscii(string value) => WsSecurityXmlHelpers.IsPrintableAscii(value);

    private static bool ContainsMimeControl(string value) => WsSecurityXmlHelpers.ContainsMimeControl(value);

    private static bool ContainsMimeControlOrQuote(string value) => WsSecurityXmlHelpers.ContainsMimeControlOrQuote(value);


    private static readonly byte[] CrlfBytes = "\r\n"u8.ToArray();

    private static async ValueTask WriteRootPartAsync(Stream dest, string boundary, string rootCid, string rootType, byte[] soapBytes, CancellationToken ct)
    {
        using var hdrBuf = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        hdrBuf.Write("--"u8);
        WriteAsciiString(hdrBuf, boundary);
        hdrBuf.Write("\r\nContent-Type: "u8);
        WriteAsciiString(hdrBuf, rootType);
        hdrBuf.Write("\r\nContent-Transfer-Encoding: 8bit\r\nContent-ID: <"u8);
        WriteAsciiString(hdrBuf, rootCid);
        hdrBuf.Write(">\r\n\r\n"u8);

        await dest.WriteAsync(hdrBuf.WrittenMemory, ct).ConfigureAwait(false);
        await dest.WriteAsync(soapBytes, ct).ConfigureAwait(false);
        await dest.WriteAsync(CrlfBytes, ct).ConfigureAwait(false);
    }

    private static async ValueTask WriteAttachmentPartAsync(Stream dest, string boundary, StagedAttachment part, CancellationToken ct)
    {
        ReadOnlySpan<byte> teName = part.TransferEncoding switch
        {
            SoapAttachmentTransferEncoding.Binary => "binary"u8,
            SoapAttachmentTransferEncoding.EightBit => "8bit"u8,
            SoapAttachmentTransferEncoding.SevenBit => "7bit"u8,
            SoapAttachmentTransferEncoding.Base64 => "base64"u8,
            _ => "binary"u8,
        };

        using (var hdrBuf = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true))
        {
            hdrBuf.Write("--"u8);
            WriteAsciiString(hdrBuf, boundary);
            hdrBuf.Write("\r\nContent-Type: "u8);
            WriteAsciiString(hdrBuf, part.ContentType);
            hdrBuf.Write("\r\nContent-Transfer-Encoding: "u8);
            hdrBuf.Write(teName);
            hdrBuf.Write("\r\nContent-ID: <"u8);
            WriteAsciiString(hdrBuf, part.ContentId);
            hdrBuf.Write(">\r\n"u8);
            foreach (KeyValuePair<string, string> kv in part.Headers)
            {
                if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.Equals("Content-Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.Equals("Content-ID", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                WriteAsciiString(hdrBuf, kv.Key);
                hdrBuf.Write(": "u8);
                WriteAsciiString(hdrBuf, kv.Value);
                hdrBuf.Write("\r\n"u8);
            }
            hdrBuf.Write("\r\n"u8);
            await dest.WriteAsync(hdrBuf.WrittenMemory, ct).ConfigureAwait(false);
        }

        using Stream src = part.OpenReadStream();
        if (part.TransferEncoding == SoapAttachmentTransferEncoding.Base64)
        {
            byte[] inBuf = ArrayPool<byte>.Shared.Rent(12 * 1024); // multiple of 3 for clean streaming Base64!
            byte[] outBuf = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                while (true)
                {
                    int total = await src.ReadAtLeastAsync(inBuf.AsMemory(0, 12 * 1024), 12 * 1024, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                    if (total == 0) break;
                    Base64.EncodeToUtf8(inBuf.AsSpan(0, total), outBuf, out _, out int written, isFinalBlock: total < 12 * 1024);
                    await dest.WriteAsync(outBuf.AsMemory(0, written), ct).ConfigureAwait(false);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(inBuf.AsSpan(0, 12 * 1024));
                ArrayPool<byte>.Shared.Return(inBuf, clearArray: true);
                CryptographicOperations.ZeroMemory(outBuf);
                ArrayPool<byte>.Shared.Return(outBuf, clearArray: true);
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
                ArrayPool<byte>.Shared.Return(buf, clearArray: true);
            }
        }

        await dest.WriteAsync(CrlfBytes, ct).ConfigureAwait(false);
    }


    private static string CreateStagingFilePath(string? stagingDirectory)
    {
        string dir;
        if (string.IsNullOrWhiteSpace(stagingDirectory))
        {
            dir = Path.GetTempPath();
        }
        else
        {
            dir = stagingDirectory;
            if (!OperatingSystem.IsWindows())
                Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else
                Directory.CreateDirectory(dir);
        }
        return Path.Combine(dir, "stx-att-" + Guid.NewGuid().ToString("N") + ".tmp");
    }

    private static FileStream CreatePrivateStagingFileStream(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 16 * 1024,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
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

        public bool TryGetMemorySpan(out ReadOnlySpan<byte> span)
        {
            if (_memoryBytes is not null)
            {
                span = _memoryBytes.AsSpan(0, checked((int)Length));
                return true;
            }
            span = default;
            return false;
        }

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

    private static void WriteAsciiString(XmlPooledBufferWriter writer, string value)
    {
        if (value.Length == 0)
            return;
        int maxBytes = Encoding.ASCII.GetMaxByteCount(value.Length);
        int written = Encoding.ASCII.GetBytes(value, writer.GetSpan(maxBytes));
        writer.Advance(written);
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
