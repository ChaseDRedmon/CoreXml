using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Mtom;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.As4;

/// <summary>Internal parsed MIME attachment section buffered in memory or spilled to disk.</summary>
internal sealed class As4RawMimePart : IDisposable, IAsyncDisposable
{
    public string ContentId { get; }
    public string ContentType { get; }
    public As4SpillBuffer Storage { get; }

    public As4RawMimePart(string contentId, string contentType, As4SpillBuffer storage)
    {
        ContentId = contentId;
        ContentType = contentType;
        Storage = storage;
    }

    public void Dispose() => Storage.Dispose();
    public ValueTask DisposeAsync() => Storage.DisposeAsync();
}

/// <summary>Internal parsed MIME <c>multipart/related</c> package supporting out-of-order SOAP root part delivery.</summary>
internal sealed class As4ParsedMimePackage : IDisposable, IAsyncDisposable
{
    public byte[] SoapEnvelopeUtf8 { get; }
    public string? SoapContentId { get; }
    public Dictionary<string, As4RawMimePart> AttachmentsByCid { get; }
    private bool _disposed;

    public As4ParsedMimePackage(byte[] soapEnvelopeUtf8, string? soapContentId, Dictionary<string, As4RawMimePart> attachmentsByCid)
    {
        SoapEnvelopeUtf8 = soapEnvelopeUtf8;
        SoapContentId = soapContentId;
        AttachmentsByCid = attachmentsByCid;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(SoapEnvelopeUtf8);
        foreach (As4RawMimePart part in AttachmentsByCid.Values)
            part.Dispose();
        AttachmentsByCid.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        CryptographicOperations.ZeroMemory(SoapEnvelopeUtf8);
        foreach (As4RawMimePart part in AttachmentsByCid.Values)
            await part.DisposeAsync().ConfigureAwait(false);
        AttachmentsByCid.Clear();
    }
}

/// <summary>
/// Strict streaming SOAP 1.2 + SwA MIME <c>multipart/related</c> reader/writer built on <see cref="XmlMultipartReader"/>.
/// Enforces out-of-order non-seekable streaming, bounded disk-spill, header CRLF rejection, and <c>Content-ID</c> uniqueness.
/// </summary>
internal static class As4MimeCodec
{
    private const int CopyChunkSize = 64 * 1024;

    internal static void ValidateHeaderValue(string value, string failureCode = "AS4_MIME_HEADER_INJECTION")
    {
        if (string.IsNullOrEmpty(value))
            throw As4Exception.Create(As4FailureKind.MimeInjection, failureCode);

        ValidateHeaderValue(value.AsSpan(), failureCode);
    }

    internal static void ValidateHeaderValue(ReadOnlySpan<char> value, string failureCode = "AS4_MIME_HEADER_INJECTION")
    {
        if (value.IsEmpty)
            throw As4Exception.Create(As4FailureKind.MimeInjection, failureCode);

        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (ch is '\r' or '\n' or '\0' || ch < 0x20 || ch >= 0x7F)
                throw As4Exception.Create(As4FailureKind.MimeInjection, failureCode);
        }
    }

    internal static (string Boundary, string? StartContentId, string? StartType) ParseMultipartContentType(string contentTypeHeader)
    {
        ValidateHeaderValue(contentTypeHeader, "AS4_MIME_CONTENT_TYPE_INJECTION");

        ReadOnlySpan<char> header = contentTypeHeader.AsSpan();
        bool sawMediaType = false;
        string? boundary = null;
        string? start = null;
        string? type = null;

        foreach (Range segmentRange in header.Split(';'))
        {
            ReadOnlySpan<char> seg = header[segmentRange].Trim();
            if (!sawMediaType)
            {
                sawMediaType = true;
                if (!seg.Equals("multipart/related", StringComparison.OrdinalIgnoreCase))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_MULTIPART_TYPE");
                continue;
            }

            if (seg.IsEmpty)
                continue;

            int eq = seg.IndexOf('=');
            if (eq <= 0)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MALFORMED_MIME_PARAM");

            ReadOnlySpan<char> name = seg[..eq].Trim();
            ReadOnlySpan<char> rawVal = seg[(eq + 1)..].Trim();
            if (rawVal.Length >= 2 && rawVal[0] == '"' && rawVal[^1] == '"')
                rawVal = rawVal[1..^1];
            ValidateHeaderValue(rawVal, "AS4_MIME_PARAM_INJECTION");

            if (name.Equals("boundary", StringComparison.OrdinalIgnoreCase))
            {
                if (boundary is not null)
                    throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MIME_BOUNDARY");
                boundary = rawVal.ToString();
            }
            else if (name.Equals("start", StringComparison.OrdinalIgnoreCase))
            {
                if (start is not null)
                    throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MIME_START");
                if (!XmlXopCid.TryNormalizeHeaderContentId(rawVal.ToString(), out string? normStart))
                    throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_MIME_START_CID");
                start = normStart;
            }
            else if (name.Equals("type", StringComparison.OrdinalIgnoreCase))
            {
                if (type is not null)
                    throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_MIME_TYPE");
                type = rawVal.ToString();
            }
        }

        if (string.IsNullOrEmpty(boundary))
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_MIME_BOUNDARY");
        if (type is not null && !type.StartsWith("application/soap+xml", StringComparison.OrdinalIgnoreCase))
            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_SOAP_MEDIA_TYPE");

        return (boundary, start, type);
    }

    internal static async ValueTask<As4ParsedMimePackage> ReadPackageAsync(
        Stream multipartStream,
        string contentTypeHeader,
        As4Limits limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(multipartStream);
        (string boundary, string? startCid, _) = ParseMultipartContentType(contentTypeHeader);

        var readerOptions = new XmlMultipartReaderOptions
        {
            MaxParts = (int)Math.Min(int.MaxValue, limits.MaxAttachments + 1L),
            MaxHeaderBytes = limits.MaxHeaderBytes,
            MaxHeadersPerPart = 32,
            MaxPartBodyBytes = Math.Max(limits.MaxAttachmentBytes, limits.MaxEnvelopeBytes),
            RejectDuplicateHeaders = true,
            ZeroBuffersOnDispose = true,
        };

        byte[]? soapEnvelope = null;
        string? soapCid = null;
        var attachments = new Dictionary<string, As4RawMimePart>(StringComparer.Ordinal);
        long totalAttachmentBytes = 0;
        byte[] copyBuf = ArrayPool<byte>.Shared.Rent(CopyChunkSize);

        try
        {
            var reader = new XmlMultipartReader(multipartStream, boundary, readerOptions, leaveOpen: true);
            await using (reader.ConfigureAwait(false))
            {
                XmlMultipartSection? section;
                while ((section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false)) is not null)
                {
                    // Validate every MIME header key/value against CRLF/control injection.
                    foreach (KeyValuePair<string, string> kv in section.Headers)
                    {
                        ValidateHeaderValue(kv.Key, "AS4_MIME_HEADER_NAME_INJECTION");
                        ValidateHeaderValue(kv.Value, "AS4_MIME_HEADER_VALUE_INJECTION");
                    }

                    string? cte = section.ContentTransferEncoding;
                    if (cte is not null &&
                        !string.Equals(cte.Trim(), "binary", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(cte.Trim(), "8bit", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(cte.Trim(), "7bit", StringComparison.OrdinalIgnoreCase))
                    {
                        throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNSUPPORTED_CONTENT_TRANSFER_ENCODING");
                    }

                    string? rawCid = section.ContentId;
                    string? normalizedCid = null;
                    if (rawCid is not null)
                    {
                        if (!XmlXopCid.TryNormalizeHeaderContentId(rawCid, out normalizedCid))
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_INVALID_PART_CID");
                    }

                    string partCt = section.ContentType ?? "application/octet-stream";
                    bool isSoapRoot = startCid is not null
                        ? string.Equals(normalizedCid, startCid, StringComparison.Ordinal)
                        : (soapEnvelope is null && partCt.TrimStart().StartsWith("application/soap+xml", StringComparison.OrdinalIgnoreCase));

                    if (isSoapRoot)
                    {
                        if (!partCt.TrimStart().StartsWith("application/soap+xml", StringComparison.OrdinalIgnoreCase))
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_UNEXPECTED_SOAP_MEDIA_TYPE");
                        if (soapEnvelope is not null)
                            throw As4Exception.Create(As4FailureKind.DuplicateElement, "AS4_DUPLICATE_SOAP_ROOT_PART");

                        using var envelopeWriter = new XmlPooledBufferWriter(
                            Math.Min(limits.MaxEnvelopeBytes, 8192),
                            zeroBuffersOnDispose: true,
                            maxBytes: limits.MaxEnvelopeBytes);
                        if (!await envelopeWriter.TryReadFromAsync(section.Body, cancellationToken).ConfigureAwait(false))
                            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ENVELOPE_BYTES");
                        soapEnvelope = envelopeWriter.ToArray();
                        soapCid = normalizedCid;
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(normalizedCid))
                            throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_ATTACHMENT_CID");
                        if (attachments.ContainsKey(normalizedCid))
                            throw As4Exception.Create(As4FailureKind.DuplicateContentId, "AS4_DUPLICATE_MIME_CID");
                        if (attachments.Count >= limits.MaxAttachments)
                            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_MAX_ATTACHMENTS");

                        var spill = new As4SpillBuffer(limits.InMemoryThresholdBytes, limits.MaxAttachmentBytes, stagingDirectory: limits.StagingDirectory);
                        try
                        {
                            int n;
                            while ((n = await section.Body.ReadAsync(copyBuf.AsMemory(0, CopyChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                if (n > limits.MaxTotalAttachmentBytes - totalAttachmentBytes)
                                    throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_TOTAL_ATTACHMENT_BYTES");
                                totalAttachmentBytes += n;
                                await spill.WriteAsync(copyBuf.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                            }
                        }
                        catch
                        {
                            await spill.DisposeAsync().ConfigureAwait(false);
                            throw;
                        }

                        attachments.Add(normalizedCid, new As4RawMimePart(normalizedCid, partCt, spill));
                    }
                }
            }

            if (soapEnvelope is null)
                throw As4Exception.Create(As4FailureKind.InvalidMessage, "AS4_MISSING_SOAP_ROOT_PART");

            return new As4ParsedMimePackage(soapEnvelope, soapCid, attachments);
        }
        catch (As4Exception)
        {
            foreach (As4RawMimePart part in attachments.Values)
                await part.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch (XmlProcessingException ex)
        {
            foreach (As4RawMimePart part in attachments.Values)
                await part.DisposeAsync().ConfigureAwait(false);
            throw As4Exception.Create(
                ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded ? As4FailureKind.LimitExceeded : As4FailureKind.InvalidMessage,
                ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded ? "AS4_LIMIT_MIME" : "AS4_MALFORMED_MIME",
                ex);
        }
        catch
        {
            foreach (As4RawMimePart part in attachments.Values)
                await part.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            ZeroingArrayPool.Return(copyBuf);
        }
    }

    internal static async ValueTask WritePackageAsync(
        Stream output,
        string boundary,
        string startContentId,
        ReadOnlyMemory<byte> soapEnvelopeUtf8,
        IReadOnlyList<(string ContentId, string ContentType, As4SpillBuffer WirePayload)> attachments,
        CancellationToken cancellationToken)
    {
        ValidateHeaderValue(boundary, "AS4_MIME_BOUNDARY_INJECTION");
        ValidateHeaderValue(startContentId, "AS4_MIME_START_CID_INJECTION");

        using var headerBuf = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);

        WriteBytes(headerBuf, "--"u8);
        WriteAscii(headerBuf, boundary);
        WriteBytes(headerBuf, "\r\nContent-ID: <"u8);
        WriteAscii(headerBuf, startContentId);
        WriteBytes(headerBuf, ">\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/soap+xml; charset=utf-8\r\n\r\n"u8);
        await FlushHeaderBufferAsync(headerBuf, output, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(soapEnvelopeUtf8, cancellationToken).ConfigureAwait(false);

        for (int i = 0; i < attachments.Count; i++)
        {
            (string cid, string ct, As4SpillBuffer payload) = attachments[i];
            ValidateHeaderValue(cid, "AS4_MIME_CID_INJECTION");
            ValidateHeaderValue(ct, "AS4_MIME_CT_INJECTION");

            WriteBytes(headerBuf, "\r\n--"u8);
            WriteAscii(headerBuf, boundary);
            WriteBytes(headerBuf, "\r\nContent-ID: <"u8);
            WriteAscii(headerBuf, cid);
            WriteBytes(headerBuf, ">\r\nContent-Transfer-Encoding: binary\r\nContent-Type: "u8);
            WriteAscii(headerBuf, ct);
            WriteBytes(headerBuf, "\r\n\r\n"u8);
            await FlushHeaderBufferAsync(headerBuf, output, cancellationToken).ConfigureAwait(false);
            await payload.WritePayloadToAsync(output, cancellationToken).ConfigureAwait(false);
        }

        WriteBytes(headerBuf, "\r\n--"u8);
        WriteAscii(headerBuf, boundary);
        WriteBytes(headerBuf, "--\r\n"u8);
        await FlushHeaderBufferAsync(headerBuf, output, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static void WriteBytes(XmlPooledBufferWriter buffer, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(buffer.GetSpan(bytes.Length));
        buffer.Advance(bytes.Length);
    }

    private static void WriteAscii(XmlPooledBufferWriter buffer, string value)
    {
        if (value.Length == 0)
            return;
        int written = Encoding.ASCII.GetBytes(value, buffer.GetSpan(value.Length));
        buffer.Advance(written);
    }

    private static async ValueTask FlushHeaderBufferAsync(
        XmlPooledBufferWriter buffer,
        Stream output,
        CancellationToken cancellationToken)
    {
        await buffer.WriteToAsync(output, cancellationToken).ConfigureAwait(false);
        buffer.Reset();
    }

    internal static string BuildContentTypeHeader(string boundary, string startContentId)
    {
        ValidateHeaderValue(boundary, "AS4_MIME_BOUNDARY_INJECTION");
        ValidateHeaderValue(startContentId, "AS4_MIME_START_CID_INJECTION");
        return $"multipart/related; type=\"application/soap+xml\"; start=\"<{startContentId}>\"; boundary=\"{boundary}\"";
    }
}
