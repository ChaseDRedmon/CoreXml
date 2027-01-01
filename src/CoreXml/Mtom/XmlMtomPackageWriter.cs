using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME <c>multipart/related</c> (<c>application/xop+xml</c>) writer
/// that emits the root XOP XML Infoset part directly to the output stream and streams queued binary
/// attachments in pooled 64 KiB chunks without full-payload buffering.
/// </summary>
public sealed class XmlMtomPackageWriter : XmlXopResolver, IDisposable, IAsyncDisposable
{
    private const int CopyBufferSize = 64 * 1024;

    private readonly Stream _output;
    private readonly XmlXopLimits _limits;
    private readonly bool _leaveOpen;
    private readonly byte[] _boundaryDelimiterBytes;
    private readonly List<QueuedAttachment> _attachments = [];
    private XmlStreamBufferWriter? _rootBufferWriter;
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

        _output = output;
        _limits = limits?.Clone() ?? new XmlXopLimits();
        _leaveOpen = leaveOpen;

        Boundary = string.IsNullOrEmpty(boundary)
            ? CreateCsprngBoundary()
            : ValidateBoundary(boundary);
        _boundaryDelimiterBytes = Encoding.ASCII.GetBytes("--" + Boundary);

        StartContentId = string.IsNullOrEmpty(startContentId)
            ? "http://tempuri.org/0"
            : XmlXopCid.NormalizeHeaderContentId(startContentId);

        StartInfo = string.IsNullOrEmpty(startInfo)
            ? "application/xml"
            : ValidateQuotedParamValue(startInfo, nameof(startInfo));

        ContentTypeHeader = $"multipart/related; type=\"application/xop+xml\"; start=\"<{StartContentId}>\"; boundary=\"{Boundary}\"; start-info=\"{StartInfo}\"";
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

        WriteRootHeader(_output);
        var rootWriter = new XmlStreamBufferWriter(_output, bufferSize: 1, leaveOpen: true, zeroBuffersOnDispose: true, maxBytes: _limits.MaxRootXmlBytes);
        Stream rootStream;
        try
        {
            rootStream = rootWriter.AsWriteStream(leaveOpen: false);
        }
        catch
        {
            rootWriter.Abort();
            rootWriter.Dispose();
            throw;
        }
        _rootBufferWriter = rootWriter;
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

        await WriteRootHeaderAsync(_output, cancellationToken).ConfigureAwait(false);
        var rootWriter = new XmlStreamBufferWriter(_output, bufferSize: 1, leaveOpen: true, zeroBuffersOnDispose: true, maxBytes: _limits.MaxRootXmlBytes);
        Stream rootStream;
        try
        {
            rootStream = rootWriter.AsWriteStream(leaveOpen: false);
        }
        catch
        {
            rootWriter.Abort();
            await rootWriter.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _rootBufferWriter = rootWriter;
        _rootStarted = true;
        return rootStream;
    }

    private void WriteRootHeader(Stream output)
    {
        int maxBytes = 128 + Boundary.Length + StartContentId.Length + StartInfo.Length;
        byte[]? rented = maxBytes > 512 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        StackBuffer512<byte> bufStorage = default;
        Span<byte> buf = rented is not null ? rented : bufStorage.AsSpan();
        int len = 0;
        try
        {
            len = FormatRootHeader(buf);
            output.Write(buf[..len]);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
            else if (len > 0) CryptographicOperations.ZeroMemory(buf[..len]);
        }
    }

    private async ValueTask WriteRootHeaderAsync(Stream output, CancellationToken cancellationToken)
    {
        int maxBytes = 128 + Boundary.Length + StartContentId.Length + StartInfo.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(512, maxBytes));
        try
        {
            int len = FormatRootHeader(rented);
            await output.WriteAsync(rented.AsMemory(0, len), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    private int FormatRootHeader(Span<byte> destination)
    {
        if (System.Text.Unicode.Utf8.TryWrite(
            destination,
            CultureInfo.InvariantCulture,
            $"--{Boundary}\r\nContent-ID: <{StartContentId}>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"{StartInfo}\"\r\n\r\n",
            out int written))
        {
            return written;
        }
        string header = $"--{Boundary}\r\nContent-ID: <{StartContentId}>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"{StartInfo}\"\r\n\r\n";
        return Encoding.ASCII.GetBytes(header, destination);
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

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            for (int i = 0; i < _attachments.Count; i++)
            {
                QueuedAttachment att = _attachments[i];
                bool useBase64;
                if (att.Stream is not null)
                {
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_boundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = StreamContainsBoundaryDelimiter(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal);
                    }
                }
                else
                {
                    useBase64 = !att.Memory.IsEmpty && ContainsBoundaryDelimiter(att.Memory.Span);
                }

                string transferEncoding = useBase64 ? "base64" : "binary";
                WritePartHeader(_output, buffer, Boundary, att.ContentId, att.ContentType, transferEncoding);

                if (att.Stream is not null)
                {
                    if (useBase64)
                    {
                        streamedTotal = WriteStreamAsBase64(att.Stream, buffer, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal);
                    }
                    else
                    {
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_boundaryDelimiterBytes.Length - 1) * 2, 16));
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
                            _output.Write(buffer, 0, read);
                        }
                    }
                }
                else if (!att.Memory.IsEmpty)
                {
                    if (useBase64)
                        WriteMemoryAsBase64(att.Memory, buffer);
                    else
                        _output.Write(att.Memory.Span);
                }
            }

            if (System.Text.Unicode.Utf8.TryWrite(buffer, CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n", out int closingLen))
            {
                _output.Write(buffer, 0, closingLen);
            }
            else
            {
                byte[] closing = Encoding.ASCII.GetBytes($"\r\n--{Boundary}--\r\n");
                _output.Write(closing, 0, closing.Length);
            }
            _output.Flush();
        }
        finally
        {
            if (tailBuf is not null) ZeroingArrayPool.Return(tailBuf);
            if (buffer is not null) ZeroingArrayPool.Return(buffer);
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

        byte[]? buffer = null;
        byte[]? tailBuf = null;
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            for (int i = 0; i < _attachments.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QueuedAttachment att = _attachments[i];
                bool useBase64;
                if (att.Stream is not null)
                {
                    if (!att.Stream.CanSeek)
                    {
                        useBase64 = true;
                    }
                    else
                    {
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_boundaryDelimiterBytes.Length - 1) * 2, 16));
                        useBase64 = await StreamContainsBoundaryDelimiterAsync(att.Stream, buffer, tailBuf, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    useBase64 = !att.Memory.IsEmpty && ContainsBoundaryDelimiter(att.Memory.Span);
                }

                string transferEncoding = useBase64 ? "base64" : "binary";
                await WritePartHeaderAsync(_output, buffer, Boundary, att.ContentId, att.ContentType, transferEncoding, cancellationToken).ConfigureAwait(false);

                if (att.Stream is not null)
                {
                    if (useBase64)
                    {
                        streamedTotal = await WriteStreamAsBase64Async(att.Stream, buffer, _limits.MaxPartBytes, _limits.MaxTotalAttachmentBytes, streamedTotal, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        tailBuf ??= ArrayPool<byte>.Shared.Rent(Math.Max((_boundaryDelimiterBytes.Length - 1) * 2, 16));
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
                            await _output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                else if (!att.Memory.IsEmpty)
                {
                    if (useBase64)
                        await WriteMemoryAsBase64Async(att.Memory, buffer, cancellationToken).ConfigureAwait(false);
                    else
                        await _output.WriteAsync(att.Memory, cancellationToken).ConfigureAwait(false);
                }
            }

            if (System.Text.Unicode.Utf8.TryWrite(buffer, CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n", out int closingLen))
            {
                await _output.WriteAsync(buffer.AsMemory(0, closingLen), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] closing = Encoding.ASCII.GetBytes($"\r\n--{Boundary}--\r\n");
                await _output.WriteAsync(closing, cancellationToken).ConfigureAwait(false);
            }
            await _output.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        }
        finally
        {
            if (tailBuf is not null) ZeroingArrayPool.Return(tailBuf);
            if (buffer is not null) ZeroingArrayPool.Return(buffer);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        XmlStreamBufferWriter? rootWriter = _rootBufferWriter;
        _rootBufferWriter = null;
        try
        {
            if (rootWriter is not null)
            {
                if (!_completed)
                    rootWriter.Abort();
                rootWriter.Dispose();
            }
        }
        finally
        {
            if (!_leaveOpen) _output.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        XmlStreamBufferWriter? rootWriter = _rootBufferWriter;
        _rootBufferWriter = null;
        try
        {
            if (rootWriter is not null)
            {
                if (!_completed)
                    rootWriter.Abort();
                await rootWriter.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (!_leaveOpen) await _output.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string CreateCsprngBoundary()
    {
        StackBuffer32<byte> randomStorage = default;
        Span<byte> random = randomStorage.AsSpan(24);
        RandomNumberGenerator.Fill(random);
        return string.Concat("stx-mtom-", Convert.ToHexStringLower(random));
    }

    private bool ContainsBoundaryDelimiter(ReadOnlySpan<byte> data) =>
        data.IndexOf(_boundaryDelimiterBytes) >= 0;

    private bool CheckChunkForDelimiter(ReadOnlySpan<byte> chunk, byte[] tailBuf, ref int carry)
    {
        int overlap = _boundaryDelimiterBytes.Length - 1;
        if (overlap > 0 && carry > 0)
        {
            int take = Math.Min(overlap, chunk.Length);
            chunk[..take].CopyTo(tailBuf.AsSpan(carry));
            if (tailBuf.AsSpan(0, carry + take).IndexOf(_boundaryDelimiterBytes) >= 0)
                return true;
        }

        if (chunk.IndexOf(_boundaryDelimiterBytes) >= 0)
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

    private static void WritePartHeader(Stream output, byte[] buffer, string boundary, string contentId, string contentType, string transferEncoding)
    {
        if (System.Text.Unicode.Utf8.TryWrite(
            buffer,
            CultureInfo.InvariantCulture,
            $"\r\n--{boundary}\r\nContent-ID: <{contentId}>\r\nContent-Transfer-Encoding: {transferEncoding}\r\nContent-Type: {contentType}\r\n\r\n",
            out int headerLen))
        {
            output.Write(buffer, 0, headerLen);
            return;
        }

        string partHeader = $"\r\n--{boundary}\r\nContent-ID: <{contentId}>\r\nContent-Transfer-Encoding: {transferEncoding}\r\nContent-Type: {contentType}\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(partHeader);
        output.Write(headerBytes, 0, headerBytes.Length);
    }

    private static async ValueTask WritePartHeaderAsync(Stream output, byte[] buffer, string boundary, string contentId, string contentType, string transferEncoding, CancellationToken cancellationToken)
    {
        if (System.Text.Unicode.Utf8.TryWrite(
            buffer,
            CultureInfo.InvariantCulture,
            $"\r\n--{boundary}\r\nContent-ID: <{contentId}>\r\nContent-Transfer-Encoding: {transferEncoding}\r\nContent-Type: {contentType}\r\n\r\n",
            out int headerLen))
        {
            await output.WriteAsync(buffer.AsMemory(0, headerLen), cancellationToken).ConfigureAwait(false);
            return;
        }

        string partHeader = $"\r\n--{boundary}\r\nContent-ID: <{contentId}>\r\nContent-Transfer-Encoding: {transferEncoding}\r\nContent-Type: {contentType}\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(partHeader);
        await output.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
    }

    private void WriteMemoryAsBase64(ReadOnlyMemory<byte> data, byte[] outBuffer)
    {
        const int chunkSize = 12 * 1024;
        int offset = 0;
        while (offset < data.Length)
        {
            int count = Math.Min(chunkSize, data.Length - offset);
            bool isFinal = offset + count == data.Length;
            Base64.EncodeToUtf8(data.Span.Slice(offset, count), outBuffer, out _, out int written, isFinalBlock: isFinal);
            _output.Write(outBuffer, 0, written);
            offset += count;
        }
    }

    private async ValueTask WriteMemoryAsBase64Async(ReadOnlyMemory<byte> data, byte[] outBuffer, CancellationToken cancellationToken)
    {
        const int chunkSize = 12 * 1024;
        int offset = 0;
        while (offset < data.Length)
        {
            int count = Math.Min(chunkSize, data.Length - offset);
            bool isFinal = offset + count == data.Length;
            Base64.EncodeToUtf8(data.Span.Slice(offset, count), outBuffer, out _, out int written, isFinalBlock: isFinal);
            await _output.WriteAsync(outBuffer.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            offset += count;
        }
    }

    private long WriteStreamAsBase64(Stream stream, byte[] outBuffer, long maxPartBytes, long maxTotalBytes, long streamedTotal)
    {
        const int chunkSize = 12 * 1024;
        byte[] inBuf = ArrayPool<byte>.Shared.Rent(chunkSize);
        long partBytes = 0;
        try
        {
            while (true)
            {
                int total = stream.ReadAtLeast(inBuf.AsSpan(0, chunkSize), chunkSize, throwOnEndOfStream: false);
                if (total == 0)
                    break;
                partBytes += total;
                streamedTotal += total;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                Base64.EncodeToUtf8(inBuf.AsSpan(0, total), outBuffer, out _, out int written, isFinalBlock: total < chunkSize);
                _output.Write(outBuffer, 0, written);
            }
            return streamedTotal;
        }
        finally
        {
            ZeroingArrayPool.Return(inBuf);
        }
    }

    private async ValueTask<long> WriteStreamAsBase64Async(Stream stream, byte[] outBuffer, long maxPartBytes, long maxTotalBytes, long streamedTotal, CancellationToken cancellationToken)
    {
        const int chunkSize = 12 * 1024;
        byte[] inBuf = ArrayPool<byte>.Shared.Rent(chunkSize);
        long partBytes = 0;
        try
        {
            while (true)
            {
                int total = await stream.ReadAtLeastAsync(inBuf.AsMemory(0, chunkSize), chunkSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                if (total == 0)
                    break;
                partBytes += total;
                streamedTotal += total;
                if (partBytes > maxPartBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({maxPartBytes})."));
                if (streamedTotal > maxTotalBytes)
                    throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({maxTotalBytes})."));
                Base64.EncodeToUtf8(inBuf.AsSpan(0, total), outBuffer, out _, out int written, isFinalBlock: total < chunkSize);
                await _output.WriteAsync(outBuffer.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            }
            return streamedTotal;
        }
        finally
        {
            ZeroingArrayPool.Return(inBuf);
        }
    }

    private static readonly SearchValues<char> s_validBoundaryChars = SearchValues.Create(
        "!#$%&'()*+,-./0123456789:<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");
    private static readonly SearchValues<char> s_validQuotedParamChars = SearchValues.Create(
        " !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    private static string ValidateBoundary(string value)
    {
        if (value.Length == 0 || value.Length > 70)
            throw new ArgumentException("MIME boundary length must be between 1 and 70 characters (RFC 2046).", nameof(value));
        if (value.AsSpan().ContainsAnyExcept(s_validBoundaryChars))
            throw new ArgumentException("MIME boundary contains forbidden character.", nameof(value));
        return value;
    }

    private static string ValidateQuotedParamValue(string value, string paramName)
    {
        if (value.Length == 0 || value.Length > 512)
            throw new ArgumentException("Invalid MIME header value length.", paramName);
        if (value.AsSpan().ContainsAnyExcept(s_validQuotedParamChars))
            throw new ArgumentException("MIME header parameter contains forbidden character.", paramName);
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
