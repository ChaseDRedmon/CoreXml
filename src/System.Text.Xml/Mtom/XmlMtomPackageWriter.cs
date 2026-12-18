using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace System.Text.Xml.Mtom;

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
    private readonly List<QueuedAttachment> _attachments = [];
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
            ? string.Create(CultureInfo.InvariantCulture, $"uuid:{Guid.NewGuid()}+id=1")
            : ValidateBoundary(boundary);

        StartContentId = string.IsNullOrEmpty(startContentId)
            ? "http://tempuri.org/0"
            : XmlXopCid.NormalizeHeaderContentId(startContentId);

        StartInfo = string.IsNullOrEmpty(startInfo)
            ? "application/xml"
            : ValidateQuotedParamValue(startInfo, nameof(startInfo));

        ContentTypeHeader = string.Create(
            CultureInfo.InvariantCulture,
            $"multipart/related; type=\"application/xop+xml\"; start=\"<{StartContentId}>\"; boundary=\"{Boundary}\"; start-info=\"{StartInfo}\"");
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
        _rootStarted = true;

        WriteRootHeader(_output);
        return new BoundedRootWriteStream(_output, _limits.MaxRootXmlBytes);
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
        _rootStarted = true;

        await WriteRootHeaderAsync(_output, cancellationToken).ConfigureAwait(false);
        return new BoundedRootWriteStream(_output, _limits.MaxRootXmlBytes);
    }

    private void WriteRootHeader(Stream output)
    {
        int maxBytes = 128 + Boundary.Length + StartContentId.Length + StartInfo.Length;
        byte[]? rented = maxBytes > 512 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        Span<byte> buf = rented is not null ? rented : stackalloc byte[512];
        try
        {
            int len = FormatRootHeader(buf);
            output.Write(buf[..len]);
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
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
            ArrayPool<byte>.Shared.Return(rented);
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
        string header = string.Create(
            CultureInfo.InvariantCulture,
            $"--{Boundary}\r\nContent-ID: <{StartContentId}>\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\"{StartInfo}\"\r\n\r\n");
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

        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                QueuedAttachment att = _attachments[i];
                if (System.Text.Unicode.Utf8.TryWrite(
                    buffer,
                    CultureInfo.InvariantCulture,
                    $"\r\n--{Boundary}\r\nContent-ID: <{att.ContentId}>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: {att.ContentType}\r\n\r\n",
                    out int headerLen))
                {
                    _output.Write(buffer, 0, headerLen);
                }
                else
                {
                    string partHeader = string.Create(
                        CultureInfo.InvariantCulture,
                        $"\r\n--{Boundary}\r\nContent-ID: <{att.ContentId}>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: {att.ContentType}\r\n\r\n");
                    byte[] headerBytes = Encoding.ASCII.GetBytes(partHeader);
                    _output.Write(headerBytes, 0, headerBytes.Length);
                }

                if (att.Stream is not null)
                {
                    long partBytes = 0;
                    int read;
                    while ((read = att.Stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        partBytes += read;
                        streamedTotal += read;
                        if (partBytes > _limits.MaxPartBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                        if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        _output.Write(buffer, 0, read);
                    }
                }
                else if (!att.Memory.IsEmpty)
                {
                    _output.Write(att.Memory.Span);
                }
            }

            if (System.Text.Unicode.Utf8.TryWrite(buffer, CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n", out int closingLen))
            {
                _output.Write(buffer, 0, closingLen);
            }
            else
            {
                byte[] closing = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n"));
                _output.Write(closing, 0, closing.Length);
            }
            _output.Flush();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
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

        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long streamedTotal = _totalDeclaredBytes;
        try
        {
            for (int i = 0; i < _attachments.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QueuedAttachment att = _attachments[i];
                if (System.Text.Unicode.Utf8.TryWrite(
                    buffer,
                    CultureInfo.InvariantCulture,
                    $"\r\n--{Boundary}\r\nContent-ID: <{att.ContentId}>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: {att.ContentType}\r\n\r\n",
                    out int headerLen))
                {
                    await _output.WriteAsync(buffer.AsMemory(0, headerLen), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    string partHeader = string.Create(
                        CultureInfo.InvariantCulture,
                        $"\r\n--{Boundary}\r\nContent-ID: <{att.ContentId}>\r\nContent-Transfer-Encoding: binary\r\nContent-Type: {att.ContentType}\r\n\r\n");
                    byte[] headerBytes = Encoding.ASCII.GetBytes(partHeader);
                    await _output.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
                }

                if (att.Stream is not null)
                {
                    long partBytes = 0;
                    int read;
                    while ((read = await att.Stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        partBytes += read;
                        streamedTotal += read;
                        if (partBytes > _limits.MaxPartBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM attachment stream exceeds MaxPartBytes limit ({_limits.MaxPartBytes})."));
                        if (streamedTotal > _limits.MaxTotalAttachmentBytes)
                            throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"Total MTOM attachment bytes exceed MaxTotalAttachmentBytes limit ({_limits.MaxTotalAttachmentBytes})."));
                        await _output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                }
                else if (!att.Memory.IsEmpty)
                {
                    await _output.WriteAsync(att.Memory, cancellationToken).ConfigureAwait(false);
                }
            }

            if (System.Text.Unicode.Utf8.TryWrite(buffer, CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n", out int closingLen))
            {
                await _output.WriteAsync(buffer.AsMemory(0, closingLen), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] closing = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"\r\n--{Boundary}--\r\n"));
                await _output.WriteAsync(closing, cancellationToken).ConfigureAwait(false);
            }
            await _output.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_leaveOpen) _output.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_leaveOpen) await _output.DisposeAsync().ConfigureAwait(false);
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

    private sealed class BoundedRootWriteStream(Stream inner, int maxBytes) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Charge(count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Charge(buffer.Length);
            inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Charge(buffer.Length);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Charge(count);
            return inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        private void Charge(int count)
        {
            _written += count;
            if (_written > maxBytes)
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"MTOM root XML part exceeds MaxRootXmlBytes limit ({maxBytes})."));
        }
    }
}
