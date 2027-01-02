using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) writer
/// that emits the root XOP XML Infoset part directly to the output stream and streams queued binary
/// attachments in pooled 64 KiB chunks without full-payload buffering.
/// </summary>
public sealed class XmlMtomPackageWriter : XmlXopResolver, IDisposable, IAsyncDisposable
{
    private const int CopyBufferSize = 64 * 1024;

    private readonly XmlMultipartWriter _multipart;
    private readonly XmlXopLimits _limits;
    private readonly List<QueuedAttachment> _attachments = [];
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Owned and returned to caller; closed on Complete or aborted via XmlMultipartWriter.Dispose.")]
    private Stream? _activeRootStream;
    private int _sequence;
    private long _totalDeclaredBytes;
    private bool _rootStarted;
    private bool _completed;
    private bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct QueuedAttachment(string contentId, string contentType, ReadOnlyMemory<byte> memory, Stream? stream)
    {
        public readonly string ContentId = contentId;
        public readonly string ContentType = contentType;
        public readonly ReadOnlyMemory<byte> Memory = memory;
        public readonly Stream? Stream = stream;
    }

    /// <summary>Initializes a new streaming MTOM/XOP package writer targeting <paramref name="output"/>.</summary>
    public XmlMtomPackageWriter(
        Stream output,
        string? startInfo = "application/soap+xml",
        string? boundary = null,
        string? startContentId = null,
        XmlXopLimits? limits = null,
        bool leaveOpen = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("MTOM output stream must be writable.", nameof(output));

        _limits = limits?.Clone() ?? new XmlXopLimits();

        Boundary = string.IsNullOrEmpty(boundary)
            ? XmlMultipartContentType.CreateBoundary("stx-mtom")
            : ValidateBoundary(boundary);

        StartContentId = string.IsNullOrEmpty(startContentId)
            ? "http://tempuri.org/0"
            : XmlXopCid.NormalizeHeaderContentId(startContentId);

        StartInfo = string.IsNullOrEmpty(startInfo)
            ? "application/xml"
            : XmlMultipartContentType.ValidateQuotedParamValue(startInfo, nameof(startInfo));

        ContentTypeHeader = XmlMultipartContentType.FormatMultipartRelated(
            Boundary,
            XmlXopConstants.XopMediaType,
            StartContentId,
            StartInfo);

        _multipart = new XmlMultipartWriter(output, Boundary, leaveOpen: leaveOpen, zeroBuffersOnDispose: true);
    }

    /// <summary>Gets the MIME multipart boundary string.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized Content-ID of the root XOP XML Infoset part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the <c>start-info</c> media type (for example <c>application/soap+xml</c> or <c>text/xml</c>).</summary>
    public string StartInfo { get; }

    /// <summary>Gets the formatted HTTP/MIME <c>Content-Type</c> header value for this MTOM package.</summary>
    public string ContentTypeHeader { get; }

    /// <summary>Gets the number of binary attachments queued so far.</summary>
    public int AttachmentCount => _attachments.Count;

    /// <summary>
    /// Writes the opening MIME boundary and root part headers, returning a writable <see cref="Stream"/>
    /// that streams the root XOP XML Infoset directly into the underlying output stream.
    /// </summary>
    public Stream OpenRootXmlStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");

        Stream rootStream = _multipart.OpenXopRootPartStream(StartInfo, StartContentId, _limits.MaxRootXmlBytes);
        _activeRootStream = rootStream;
        _rootStarted = true;
        return rootStream;
    }

    /// <summary>
    /// Asynchronously writes the opening MIME boundary and root part headers, returning a writable <see cref="Stream"/>
    /// that streams the root XOP XML Infoset directly into the underlying output stream without synchronous I/O.
    /// </summary>
    public async ValueTask<Stream> OpenRootXmlStreamAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_rootStarted)
            throw new InvalidOperationException("The MTOM root XML stream has already been opened.");

        Stream rootStream = await _multipart.OpenXopRootPartStreamAsync(StartInfo, StartContentId, _limits.MaxRootXmlBytes, cancellationToken).ConfigureAwait(false);
        _activeRootStream = rootStream;
        _rootStarted = true;
        return rootStream;
    }

    /// <inheritdoc />
    public override string RegisterAttachment(ReadOnlyMemory<byte> data, string? contentType = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            throw new InvalidOperationException("Cannot register MTOM attachments after Complete has been called.");

        string safeCt = ValidateContentType(contentType);
        if (_attachments.Count + 1 >= _limits.MaxParts)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment count exceeds MaxParts limit ({_limits.MaxParts})."));
        if (data.Length > _limits.MaxPartBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
        if (_totalDeclaredBytes + data.Length > _limits.MaxTotalAttachmentBytes)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));

        string cid = XmlXopCid.GenerateContentId(++_sequence);
        _attachments.Add(new QueuedAttachment(cid, safeCt, data, stream: null));
        _totalDeclaredBytes += data.Length;
        return cid;
    }

    /// <inheritdoc />
    public override string RegisterAttachment(Stream data, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            throw new InvalidOperationException("Cannot register MTOM attachments after Complete has been called.");
        if (!data.CanRead)
            throw new ArgumentException("Attachment stream must be readable.", nameof(data));

        string safeCt = ValidateContentType(contentType);
        if (_attachments.Count + 1 >= _limits.MaxParts)
            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment count exceeds MaxParts limit ({_limits.MaxParts})."));

        string cid = XmlXopCid.GenerateContentId(++_sequence);
        _attachments.Add(new QueuedAttachment(cid, safeCt, default, data));
        return cid;
    }

    /// <inheritdoc />
    public override bool TryOpenAttachment(string contentId, [NotNullWhen(true)] out Stream? stream)
    {
        stream = null;
        return false;
    }

    /// <summary>Writes all queued binary attachment MIME parts and the terminating MIME boundary synchronously.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (!_rootStarted)
            throw new InvalidOperationException("OpenRootXmlStream must be called before completing the MTOM package.");
        _completed = true;

        Stream? rootStream = _activeRootStream;
        _activeRootStream = null;
        rootStream?.Dispose();

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                QueuedAttachment att = _attachments[i];
                if (att.Stream is not null)
                {
                    bool useBase64;
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = StreamContainsBoundaryDelimiter(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal);
                    }

                    if (useBase64)
                    {
                        long remainingTotal = _limits.MaxTotalAttachmentBytes - streamedTotal;
                        if (remainingTotal < 0)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        long maxForPart = Math.Min(_limits.MaxPartBytes, remainingTotal);
                        streamedTotal += _multipart.WritePart(
                            att.Stream,
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Base64,
                            additionalHeaders: null,
                            maxBytes: maxForPart);
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        using Stream partOut = _multipart.OpenPartStream(
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Binary,
                            additionalHeaders: null,
                            maxBytes: _limits.MaxPartBytes);
                        long partBytes = 0;
                        int carry = 0;
                        int read;
                        while ((read = att.Stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            partBytes += read;
                            streamedTotal += read;
                            if (partBytes > _limits.MaxPartBytes)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                            if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                            if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                                throw new XmlProcessingException("MTOM binary attachment payload contains the active MIME boundary delimiter.");
                            partOut.Write(buffer, 0, read);
                        }
                    }
                }
                else
                {
                    bool useBase64 = !att.Memory.IsEmpty && _multipart.ContainsBoundaryDelimiter(att.Memory.Span);
                    _multipart.WritePart(
                        att.Memory.Span,
                        att.ContentType,
                        att.ContentId,
                        useBase64 ? XmlMultipartTransferEncoding.Base64 : XmlMultipartTransferEncoding.Binary);
                }
            }

            _multipart.Complete();
        }
        finally
        {
            try
            {
                if (tailBuf is not null) XmlZeroingArrayPool.Return(tailBuf);
            }
            finally
            {
                if (buffer is not null) XmlZeroingArrayPool.Return(buffer);
            }
        }
    }

    /// <summary>Writes all queued binary attachment MIME parts and the terminating MIME boundary asynchronously.</summary>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (!_rootStarted)
            throw new InvalidOperationException("OpenRootXmlStream must be called before completing the MTOM package.");
        _completed = true;

        Stream? rootStream = _activeRootStream;
        _activeRootStream = null;
        if (rootStream is not null)
            await rootStream.DisposeAsync().ConfigureAwait(false);

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QueuedAttachment att = _attachments[i];
                if (att.Stream is not null)
                {
                    bool useBase64;
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = await StreamContainsBoundaryDelimiterAsync(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal, cancellationToken).ConfigureAwait(false);
                    }

                    if (useBase64)
                    {
                        long remainingTotal = _limits.MaxTotalAttachmentBytes - streamedTotal;
                        if (remainingTotal < 0)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        long maxForPart = Math.Min(_limits.MaxPartBytes, remainingTotal);
                        streamedTotal += await _multipart.WritePartAsync(
                            att.Stream,
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Base64,
                            additionalHeaders: null,
                            maxBytes: maxForPart,
                            cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        buffer ??= ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_multipart.BoundaryDelimiterBytes.Length - 1) * 2, 16));
                        Stream partOut = await _multipart.OpenPartStreamAsync(
                            att.ContentType,
                            att.ContentId,
                            XmlMultipartTransferEncoding.Binary,
                            additionalHeaders: null,
                            maxBytes: _limits.MaxPartBytes,
                            cancellationToken).ConfigureAwait(false);
                        await using (partOut.ConfigureAwait(false))
                        {
                            long partBytes = 0;
                            int carry = 0;
                            int read;
                            while ((read = await att.Stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                partBytes += read;
                                streamedTotal += read;
                                if (partBytes > _limits.MaxPartBytes)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                                if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                                    throw new XmlProcessingException("MTOM binary attachment payload contains the active MIME boundary delimiter.");
                                await partOut.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            }
                        }
                    }
                }
                else
                {
                    bool useBase64 = !att.Memory.IsEmpty && _multipart.ContainsBoundaryDelimiter(att.Memory.Span);
                    await _multipart.WritePartAsync(
                        att.Memory,
                        att.ContentType,
                        att.ContentId,
                        useBase64 ? XmlMultipartTransferEncoding.Base64 : XmlMultipartTransferEncoding.Binary,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            await _multipart.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (tailBuf is not null) XmlZeroingArrayPool.Return(tailBuf);
            }
            finally
            {
                if (buffer is not null) XmlZeroingArrayPool.Return(buffer);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activeRootStream = null;
        _multipart.Dispose();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _activeRootStream = null;
        return _multipart.DisposeAsync();
    }

    private bool CheckChunkForDelimiter(ReadOnlySpan<byte> chunk, byte[] tailBuf, ref int carry)
    {
        int overlap = _multipart.BoundaryDelimiterBytes.Length - 1;
        if (overlap > 0 && carry > 0)
        {
            int take = Math.Min(overlap, chunk.Length);
            chunk[..take].CopyTo(tailBuf.AsSpan(carry));
            if (tailBuf.AsSpan(0, carry + take).IndexOf(_multipart.BoundaryDelimiterBytes) >= 0)
                return true;
        }

        if (chunk.IndexOf(_multipart.BoundaryDelimiterBytes) >= 0)
            return true;

        if (overlap > 0)
        {
            if (chunk.Length >= overlap)
            {
                chunk[^overlap..].CopyTo(tailBuf);
                carry = overlap;
            }
            else
            {
                int total = carry + chunk.Length;
                if (total > overlap)
                {
                    int drop = total - overlap;
                    tailBuf.AsSpan(drop, carry - drop).CopyTo(tailBuf);
                    carry -= drop;
                }
                chunk.CopyTo(tailBuf.AsSpan(carry));
                carry += chunk.Length;
            }
        }
        return false;
    }

    private bool StreamContainsBoundaryDelimiter(
        Stream stream,
        byte[] buffer,
        byte[] tailBuf,
        long maxPartBytes,
        long maxTotalBytes,
        long streamedTotal)
    {
        long startPos = stream.Position;
        long partBytes = 0;
        int carry = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                partBytes += read;
                streamedTotal += read;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                {
                    succeeded = true;
                    return true;
                }
            }
            succeeded = true;
            return false;
        }
        finally
        {
            if (succeeded)
                stream.Position = startPos;
            else
            {
                try { stream.Position = startPos; }
                catch { /* Do not mask the primary read/quota/cancellation failure. */ }
            }
        }
    }

    private async ValueTask<bool> StreamContainsBoundaryDelimiterAsync(
        Stream stream,
        byte[] buffer,
        byte[] tailBuf,
        long maxPartBytes,
        long maxTotalBytes,
        long streamedTotal,
        CancellationToken cancellationToken)
    {
        long startPos = stream.Position;
        long partBytes = 0;
        int carry = 0;
        bool succeeded = false;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                partBytes += read;
                streamedTotal += read;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                if (CheckChunkForDelimiter(buffer.AsSpan(0, read), tailBuf, ref carry))
                {
                    succeeded = true;
                    return true;
                }
            }
            succeeded = true;
            return false;
        }
        finally
        {
            if (succeeded)
                stream.Position = startPos;
            else
            {
                try { stream.Position = startPos; }
                catch { /* Do not mask the primary read/quota/cancellation failure. */ }
            }
        }
    }

    private static string ValidateBoundary(string value)
    {
        if (!XmlMultipartContentType.IsValidBoundary(value))
            throw new ArgumentException("MIME boundary length must be between 1 and 70 valid RFC 2046 characters.", nameof(value));
        return value;
    }

    private static string ValidateContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return "application/octet-stream";
        return ValidateMimeToken(contentType.Trim(), nameof(contentType));
    }

    private static string ValidateMimeToken(string value, string paramName)
    {
        if (value.Length == 0 || value.Length > 512)
            throw new ArgumentException("Invalid MIME header value length.", paramName);
        if (value.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E'))
            throw new ArgumentException("MIME header value contains forbidden control or non-ASCII character.", paramName);
        return value;
    }
}
