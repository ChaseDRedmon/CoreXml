using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency streaming MIME multipart writer supporting arbitrary part ordering, header injection
/// validation, raw and Base64 streaming transfers, opened part streams, and pooled-buffer zeroing on disposal.
/// </summary>
public sealed class XmlMultipartWriter : IDisposable, IAsyncDisposable
{
    private const int CopyBufferSize = 64 * 1024;
    private const int Base64InputChunkSize = 12 * 1024;  // Multiple of 3 for clean streaming Base64.
    private const int Base64OutputChunkSize = 16 * 1024; // 12 KiB * 4 / 3 = 16 KiB exact.
    private const int MaxContentTypeLength = 512;
    private const int MaxHeaderNameLength = 256;
    private const int MaxHeaderValueLength = 4096;

    private readonly Stream _output;
    private readonly byte[] _boundaryDelimiterBytes;
    private readonly bool _leaveOpen;
    private readonly bool _zeroBuffersOnDispose;
    private ActivePartWriteStream? _activePartStream;
    private int _activePartGeneration;
    private int _partCount;
    private bool _completed;
    private bool _disposed;

    internal byte[] BoundaryDelimiterBytes => _boundaryDelimiterBytes;

    /// <summary>Initializes a new streaming <see cref="XmlMultipartWriter"/> targeting <paramref name="output"/>.</summary>
    /// <param name="output">Writable stream receiving the MIME multipart wire output.</param>
    /// <param name="boundary">Optional RFC 2046 MIME boundary (1..70 chars). Generates a CSPRNG boundary when omitted.</param>
    /// <param name="leaveOpen">When <see langword="true"/> (default), disposing the writer leaves <paramref name="output"/> open.</param>
    /// <param name="zeroBuffersOnDispose">When <see langword="true"/> (default), zeroes pooled scratch buffers on return and disposal.</param>
    public XmlMultipartWriter(
        Stream output,
        string? boundary = null,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("Multipart output stream must be writable.", nameof(output));

        Boundary = string.IsNullOrEmpty(boundary)
            ? XmlMultipartContentType.CreateBoundary()
            : ValidateBoundary(boundary);
        _boundaryDelimiterBytes = Encoding.ASCII.GetBytes("--" + Boundary);
        _output = output;
        _leaveOpen = leaveOpen;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
    }

    /// <summary>Gets the MIME multipart boundary string (without leading <c>--</c>).</summary>
    public string Boundary { get; }

    /// <summary>Gets the number of MIME parts started or written so far.</summary>
    public int PartCount => _partCount;

    /// <summary>Gets whether the closing MIME boundary has been written via <see cref="Complete"/> or <see cref="CompleteAsync"/>.</summary>
    public bool IsCompleted => _completed;

    /// <summary>Returns <see langword="true"/> if <paramref name="data"/> contains the active <c>--{Boundary}</c> delimiter sequence.</summary>
    public bool ContainsBoundaryDelimiter(ReadOnlySpan<byte> data) =>
        data.IndexOf(_boundaryDelimiterBytes) >= 0;

    /// <summary>Writes a complete MIME part synchronously from an in-memory span.</summary>
    public void WritePart(
        ReadOnlySpan<byte> body,
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.Binary,
        IReadOnlyDictionary<string, string>? additionalHeaders = null)
    {
        EnsureCanWritePart();
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out ReadOnlySpan<byte> teUtf8);
        WritePartHeaderSync(safeCt, normalizedCid, teUtf8, additionalHeaders);
        _partCount++;

        if (body.IsEmpty)
            return;

        if (transferEncoding == XmlMultipartTransferEncoding.Base64)
            WriteSpanAsBase64(body);
        else
            _output.Write(body);
    }

    /// <summary>Writes a complete MIME part asynchronously from an in-memory buffer.</summary>
    public async ValueTask WritePartAsync(
        ReadOnlyMemory<byte> body,
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.Binary,
        IReadOnlyDictionary<string, string>? additionalHeaders = null,
        CancellationToken cancellationToken = default)
    {
        EnsureCanWritePart();
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out _);
        await WritePartHeaderAsync(safeCt, normalizedCid, transferEncoding, additionalHeaders, cancellationToken).ConfigureAwait(false);
        _partCount++;

        if (body.IsEmpty)
            return;

        if (transferEncoding == XmlMultipartTransferEncoding.Base64)
            await WriteMemoryAsBase64Async(body, cancellationToken).ConfigureAwait(false);
        else
            await _output.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Streams a complete MIME part synchronously from <paramref name="body"/>, returning the total source bytes read.</summary>
    public long WritePart(
        Stream body,
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.Binary,
        IReadOnlyDictionary<string, string>? additionalHeaders = null,
        long maxBytes = long.MaxValue)
    {
        EnsureCanWritePart();
        ArgumentNullException.ThrowIfNull(body);
        if (!body.CanRead)
            throw new ArgumentException("MIME part body stream must be readable.", nameof(body));
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out ReadOnlySpan<byte> teUtf8);
        WritePartHeaderSync(safeCt, normalizedCid, teUtf8, additionalHeaders);
        _partCount++;

        return transferEncoding == XmlMultipartTransferEncoding.Base64
            ? WriteStreamAsBase64(body, maxBytes)
            : WriteStreamRaw(body, maxBytes);
    }

    /// <summary>Streams a complete MIME part asynchronously from <paramref name="body"/>, returning the total source bytes read.</summary>
    public async ValueTask<long> WritePartAsync(
        Stream body,
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.Binary,
        IReadOnlyDictionary<string, string>? additionalHeaders = null,
        long maxBytes = long.MaxValue,
        CancellationToken cancellationToken = default)
    {
        EnsureCanWritePart();
        ArgumentNullException.ThrowIfNull(body);
        if (!body.CanRead)
            throw new ArgumentException("MIME part body stream must be readable.", nameof(body));
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out _);
        await WritePartHeaderAsync(safeCt, normalizedCid, transferEncoding, additionalHeaders, cancellationToken).ConfigureAwait(false);
        _partCount++;

        return transferEncoding == XmlMultipartTransferEncoding.Base64
            ? await WriteStreamAsBase64Async(body, maxBytes, cancellationToken).ConfigureAwait(false)
            : await WriteStreamRawAsync(body, maxBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the opening boundary and part headers synchronously and returns a writable <see cref="Stream"/>
    /// bounded by <paramref name="maxBytes"/>. Dispose the returned stream before writing another part or completing.
    /// </summary>
    public Stream OpenPartStream(
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.EightBit,
        IReadOnlyDictionary<string, string>? additionalHeaders = null,
        long maxBytes = long.MaxValue)
    {
        EnsureCanWritePart();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (transferEncoding == XmlMultipartTransferEncoding.Base64)
            throw new NotSupportedException("Base64 transfer encoding is not supported on OpenPartStream; use WritePart or WritePartAsync instead.");
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out ReadOnlySpan<byte> teUtf8);
        WritePartHeaderSync(safeCt, normalizedCid, teUtf8, additionalHeaders);

        int generation = ++_activePartGeneration;
        var stream = new ActivePartWriteStream(this, _output, maxBytes, generation);
        _activePartStream = stream;
        _partCount++;
        return stream;
    }

    internal Stream OpenXopRootPartStream(string startInfo, string startContentId, long maxBytes)
    {
        EnsureCanWritePart();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        string safeStartInfo = startInfo ?? string.Empty;
        int escapedStartInfoLen = XmlMultipartContentType.ValidateAndGetEscapedQuotedParamLength(safeStartInfo, nameof(startInfo));
        string normalizedCid = XmlXopCid.NormalizeHeaderContentId(startContentId);
        WriteXopRootPartHeaderSync(safeStartInfo, escapedStartInfoLen, normalizedCid);

        int generation = ++_activePartGeneration;
        var stream = new ActivePartWriteStream(this, _output, maxBytes, generation);
        _activePartStream = stream;
        _partCount++;
        return stream;
    }

    /// <summary>
    /// Writes the opening boundary and part headers asynchronously and returns a writable <see cref="Stream"/>
    /// bounded by <paramref name="maxBytes"/>. Dispose the returned stream before writing another part or completing.
    /// </summary>
    public async ValueTask<Stream> OpenPartStreamAsync(
        string contentType,
        string? contentId = null,
        XmlMultipartTransferEncoding transferEncoding = XmlMultipartTransferEncoding.EightBit,
        IReadOnlyDictionary<string, string>? additionalHeaders = null,
        long maxBytes = long.MaxValue,
        CancellationToken cancellationToken = default)
    {
        EnsureCanWritePart();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        cancellationToken.ThrowIfCancellationRequested();
        if (transferEncoding == XmlMultipartTransferEncoding.Base64)
            throw new NotSupportedException("Base64 transfer encoding is not supported on OpenPartStreamAsync; use WritePart or WritePartAsync instead.");
        ValidatePartHeaders(contentType, contentId, transferEncoding, additionalHeaders, out string safeCt, out string? normalizedCid, out _);
        await WritePartHeaderAsync(safeCt, normalizedCid, transferEncoding, additionalHeaders, cancellationToken).ConfigureAwait(false);

        int generation = ++_activePartGeneration;
        var stream = new ActivePartWriteStream(this, _output, maxBytes, generation);
        _activePartStream = stream;
        _partCount++;
        return stream;
    }

    internal async ValueTask<Stream> OpenXopRootPartStreamAsync(string startInfo, string startContentId, long maxBytes, CancellationToken cancellationToken)
    {
        EnsureCanWritePart();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        cancellationToken.ThrowIfCancellationRequested();
        string safeStartInfo = startInfo ?? string.Empty;
        int escapedStartInfoLen = XmlMultipartContentType.ValidateAndGetEscapedQuotedParamLength(safeStartInfo, nameof(startInfo));
        string normalizedCid = XmlXopCid.NormalizeHeaderContentId(startContentId);
        await WriteXopRootPartHeaderAsync(safeStartInfo, escapedStartInfoLen, normalizedCid, cancellationToken).ConfigureAwait(false);

        int generation = ++_activePartGeneration;
        var stream = new ActivePartWriteStream(this, _output, maxBytes, generation);
        _activePartStream = stream;
        _partCount++;
        return stream;
    }

    /// <summary>Writes the closing MIME boundary and flushes the underlying output stream synchronously.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;
        if (_activePartStream is not null)
            throw new InvalidOperationException("Cannot complete the multipart writer while an opened part stream is still active.");

        _completed = true;
        int needed = (_partCount > 0 ? 2 : 0) + _boundaryDelimiterBytes.Length + 4;
        byte[] closingBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatClosingBoundary(closingBuf);
            _output.Write(closingBuf, 0, len);
        }
        finally
        {
            XmlZeroingArrayPool.Return(closingBuf, _zeroBuffersOnDispose);
        }
        _output.Flush();
    }

    /// <summary>Writes the closing MIME boundary and flushes the underlying output stream asynchronously.</summary>
    public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_completed)
            return;
        if (_activePartStream is not null)
            throw new InvalidOperationException("Cannot complete the multipart writer while an opened part stream is still active.");

        _completed = true;
        int needed = (_partCount > 0 ? 2 : 0) + _boundaryDelimiterBytes.Length + 4;
        byte[] closingBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatClosingBoundary(closingBuf);
            await _output.WriteAsync(closingBuf.AsMemory(0, len), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            XmlZeroingArrayPool.Return(closingBuf, _zeroBuffersOnDispose);
        }
        await _output.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        ActivePartWriteStream? active = _activePartStream;
        _activePartStream = null;
        try
        {
            if (active is not null)
            {
                active.Abort();
                active.Dispose();
            }
        }
        finally
        {
            if (!_leaveOpen)
                _output.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        ActivePartWriteStream? active = _activePartStream;
        _activePartStream = null;
        try
        {
            if (active is not null)
            {
                active.Abort();
                await active.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (!_leaveOpen)
                await _output.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void ClearActivePartWriter(int generation)
    {
        if (_activePartGeneration == generation)
            _activePartStream = null;
    }

    private void EnsureCanWritePart()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            throw new InvalidOperationException("Cannot write MIME parts after Complete has been called.");
        if (_activePartStream is not null)
            throw new InvalidOperationException("An opened MIME part stream must be disposed before writing another part.");
    }

    private int FormatClosingBoundary(Span<byte> dest)
    {
        int pos = 0;
        if (_partCount > 0)
            CopyBytes(dest, ref pos, "\r\n"u8);
        CopyBytes(dest, ref pos, _boundaryDelimiterBytes);
        CopyBytes(dest, ref pos, "--\r\n"u8);
        return pos;
    }

    private int ComputePartHeaderByteLength(
        string safeCt,
        string? normalizedCid,
        int teLen,
        IReadOnlyDictionary<string, string>? additionalHeaders)
    {
        int total = (_partCount > 0 ? 2 : 0) + _boundaryDelimiterBytes.Length + 2;
        if (normalizedCid is not null)
            total += 13 + normalizedCid.Length + 3;
        total += 27 + teLen + 16 + safeCt.Length + 4;
        if (additionalHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in additionalHeaders)
            {
                if (IsAuthoritativeHeader(kv.Key))
                    continue;
                total += kv.Key.Length + 2 + kv.Value.Length + 2;
            }
        }
        return total;
    }

    private void WritePartHeaderSync(
        string safeCt,
        string? normalizedCid,
        ReadOnlySpan<byte> teUtf8,
        IReadOnlyDictionary<string, string>? additionalHeaders)
    {
        int needed = ComputePartHeaderByteLength(safeCt, normalizedCid, teUtf8.Length, additionalHeaders);
        byte[] headerBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatPartHeader(headerBuf, safeCt, normalizedCid, teUtf8, additionalHeaders);
            _output.Write(headerBuf, 0, len);
        }
        finally
        {
            XmlZeroingArrayPool.Return(headerBuf, _zeroBuffersOnDispose);
        }
    }

    private async ValueTask WritePartHeaderAsync(
        string safeCt,
        string? normalizedCid,
        XmlMultipartTransferEncoding transferEncoding,
        IReadOnlyDictionary<string, string>? additionalHeaders,
        CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> teUtf8 = GetTransferEncodingUtf8(transferEncoding);
        int needed = ComputePartHeaderByteLength(safeCt, normalizedCid, teUtf8.Length, additionalHeaders);
        byte[] headerBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatPartHeader(headerBuf, safeCt, normalizedCid, teUtf8, additionalHeaders);
            await _output.WriteAsync(headerBuf.AsMemory(0, len), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            XmlZeroingArrayPool.Return(headerBuf, _zeroBuffersOnDispose);
        }
    }

    private void WriteXopRootPartHeaderSync(string startInfo, int escapedStartInfoLen, string startContentId)
    {
        int needed = (_partCount > 0 ? 2 : 0) + _boundaryDelimiterBytes.Length + 2
            + 13 + startContentId.Length + 3
            + 31
            + 56 + escapedStartInfoLen + 5;
        byte[] headerBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatXopRootPartHeader(headerBuf, startInfo, startContentId);
            _output.Write(headerBuf, 0, len);
        }
        finally
        {
            XmlZeroingArrayPool.Return(headerBuf, _zeroBuffersOnDispose);
        }
    }

    private async ValueTask WriteXopRootPartHeaderAsync(string startInfo, int escapedStartInfoLen, string startContentId, CancellationToken cancellationToken)
    {
        int needed = (_partCount > 0 ? 2 : 0) + _boundaryDelimiterBytes.Length + 2
            + 13 + startContentId.Length + 3
            + 31
            + 56 + escapedStartInfoLen + 5;
        byte[] headerBuf = ArrayPool<byte>.Shared.Rent(needed);
        try
        {
            int len = FormatXopRootPartHeader(headerBuf, startInfo, startContentId);
            await _output.WriteAsync(headerBuf.AsMemory(0, len), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            XmlZeroingArrayPool.Return(headerBuf, _zeroBuffersOnDispose);
        }
    }

    private int FormatXopRootPartHeader(Span<byte> dest, string startInfo, string startContentId)
    {
        int pos = 0;
        if (_partCount > 0)
            CopyBytes(dest, ref pos, "\r\n"u8);
        CopyBytes(dest, ref pos, _boundaryDelimiterBytes);
        CopyBytes(dest, ref pos, "\r\nContent-ID: <"u8);
        CopyAscii(dest, ref pos, startContentId);
        CopyBytes(dest, ref pos, ">\r\nContent-Transfer-Encoding: 8bit\r\nContent-Type: application/xop+xml;charset=utf-8;type=\""u8);
        XmlMultipartContentType.CopyEscapedQuotedParamAscii(dest, ref pos, startInfo);
        CopyBytes(dest, ref pos, "\"\r\n\r\n"u8);
        return pos;
    }

    private int FormatPartHeader(
        Span<byte> dest,
        string safeCt,
        string? normalizedCid,
        ReadOnlySpan<byte> teUtf8,
        IReadOnlyDictionary<string, string>? additionalHeaders)
    {
        int pos = 0;
        if (_partCount > 0)
            CopyBytes(dest, ref pos, "\r\n"u8);

        CopyBytes(dest, ref pos, _boundaryDelimiterBytes);
        CopyBytes(dest, ref pos, "\r\n"u8);

        if (normalizedCid is not null)
        {
            CopyBytes(dest, ref pos, "Content-ID: <"u8);
            CopyAscii(dest, ref pos, normalizedCid);
            CopyBytes(dest, ref pos, ">\r\n"u8);
        }

        CopyBytes(dest, ref pos, "Content-Transfer-Encoding: "u8);
        CopyBytes(dest, ref pos, teUtf8);
        CopyBytes(dest, ref pos, "\r\nContent-Type: "u8);
        CopyAscii(dest, ref pos, safeCt);
        CopyBytes(dest, ref pos, "\r\n"u8);

        if (additionalHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in additionalHeaders)
            {
                if (IsAuthoritativeHeader(kv.Key))
                    continue;
                CopyAscii(dest, ref pos, kv.Key);
                CopyBytes(dest, ref pos, ": "u8);
                CopyAscii(dest, ref pos, kv.Value);
                CopyBytes(dest, ref pos, "\r\n"u8);
            }
        }

        CopyBytes(dest, ref pos, "\r\n"u8);
        return pos;
    }

    private void WriteSpanAsBase64(ReadOnlySpan<byte> data)
    {
        byte[] outBuf = ArrayPool<byte>.Shared.Rent(Base64OutputChunkSize);
        try
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int count = Math.Min(Base64InputChunkSize, data.Length - offset);
                bool isFinal = offset + count == data.Length;
                Base64.EncodeToUtf8(data.Slice(offset, count), outBuf, out _, out int written, isFinalBlock: isFinal);
                _output.Write(outBuf, 0, written);
                offset += count;
            }
        }
        finally
        {
            XmlZeroingArrayPool.Return(outBuf, _zeroBuffersOnDispose);
        }
    }

    private async ValueTask WriteMemoryAsBase64Async(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        byte[] outBuf = ArrayPool<byte>.Shared.Rent(Base64OutputChunkSize);
        try
        {
            int offset = 0;
            while (offset < data.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(Base64InputChunkSize, data.Length - offset);
                bool isFinal = offset + count == data.Length;
                Base64.EncodeToUtf8(data.Span.Slice(offset, count), outBuf, out _, out int written, isFinalBlock: isFinal);
                await _output.WriteAsync(outBuf.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
                offset += count;
            }
        }
        finally
        {
            XmlZeroingArrayPool.Return(outBuf, _zeroBuffersOnDispose);
        }
    }

    private long WriteStreamAsBase64(Stream body, long maxBytes)
    {
        byte[] inBuf = ArrayPool<byte>.Shared.Rent(Base64InputChunkSize);
        byte[]? outBuf = null;
        long totalRead = 0;
        try
        {
            outBuf = ArrayPool<byte>.Shared.Rent(Base64OutputChunkSize);
            while (true)
            {
                int read = body.ReadAtLeast(inBuf.AsSpan(0, Base64InputChunkSize), Base64InputChunkSize, throwOnEndOfStream: false);
                if (read == 0)
                    break;
                if (read > maxBytes - totalRead)
                    ThrowMaxBytesExceeded(maxBytes);
                totalRead += read;
                Base64.EncodeToUtf8(inBuf.AsSpan(0, read), outBuf, out _, out int written, isFinalBlock: read < Base64InputChunkSize);
                _output.Write(outBuf, 0, written);
            }
            return totalRead;
        }
        finally
        {
            try
            {
                XmlZeroingArrayPool.Return(inBuf, _zeroBuffersOnDispose);
            }
            finally
            {
                if (outBuf is not null)
                    XmlZeroingArrayPool.Return(outBuf, _zeroBuffersOnDispose);
            }
        }
    }

    private async ValueTask<long> WriteStreamAsBase64Async(Stream body, long maxBytes, CancellationToken cancellationToken)
    {
        byte[] inBuf = ArrayPool<byte>.Shared.Rent(Base64InputChunkSize);
        byte[]? outBuf = null;
        long totalRead = 0;
        try
        {
            outBuf = ArrayPool<byte>.Shared.Rent(Base64OutputChunkSize);
            while (true)
            {
                int read = await body.ReadAtLeastAsync(inBuf.AsMemory(0, Base64InputChunkSize), Base64InputChunkSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                if (read > maxBytes - totalRead)
                    ThrowMaxBytesExceeded(maxBytes);
                totalRead += read;
                Base64.EncodeToUtf8(inBuf.AsSpan(0, read), outBuf, out _, out int written, isFinalBlock: read < Base64InputChunkSize);
                await _output.WriteAsync(outBuf.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            }
            return totalRead;
        }
        finally
        {
            try
            {
                XmlZeroingArrayPool.Return(inBuf, _zeroBuffersOnDispose);
            }
            finally
            {
                if (outBuf is not null)
                    XmlZeroingArrayPool.Return(outBuf, _zeroBuffersOnDispose);
            }
        }
    }

    private long WriteStreamRaw(Stream body, long maxBytes)
    {
        byte[] buf = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long totalRead = 0;
        try
        {
            int read;
            while ((read = body.Read(buf, 0, CopyBufferSize)) > 0)
            {
                if (read > maxBytes - totalRead)
                    ThrowMaxBytesExceeded(maxBytes);
                totalRead += read;
                _output.Write(buf, 0, read);
            }
            return totalRead;
        }
        finally
        {
            XmlZeroingArrayPool.Return(buf, _zeroBuffersOnDispose);
        }
    }

    private async ValueTask<long> WriteStreamRawAsync(Stream body, long maxBytes, CancellationToken cancellationToken)
    {
        byte[] buf = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long totalRead = 0;
        try
        {
            int read;
            while ((read = await body.ReadAsync(buf.AsMemory(0, CopyBufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (read > maxBytes - totalRead)
                    ThrowMaxBytesExceeded(maxBytes);
                totalRead += read;
                await _output.WriteAsync(buf.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            return totalRead;
        }
        finally
        {
            XmlZeroingArrayPool.Return(buf, _zeroBuffersOnDispose);
        }
    }

    private static string ValidateBoundary(string boundary)
    {
        if (!XmlMultipartContentType.IsValidBoundary(boundary))
            throw new ArgumentException("MIME boundary length must be between 1 and 70 valid RFC 2046 characters.", nameof(boundary));
        return boundary;
    }

    private static void ValidatePartHeaders(
        string contentType,
        string? contentId,
        XmlMultipartTransferEncoding transferEncoding,
        IReadOnlyDictionary<string, string>? additionalHeaders,
        out string safeCt,
        out string? normalizedCid,
        out ReadOnlySpan<byte> teUtf8)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        if (contentType.AsSpan().ContainsAny('\r', '\n', '\0'))
            throw new ArgumentException("MIME Content-Type header contains forbidden CR, LF, or NUL character.", nameof(contentType));
        safeCt = contentType.Trim();
        if (safeCt.Length == 0 || safeCt.Length > MaxContentTypeLength || safeCt.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E'))
            throw new ArgumentException("MIME Content-Type header contains forbidden control or non-ASCII characters or exceeds 512 characters.", nameof(contentType));

        normalizedCid = contentId is not null ? XmlXopCid.NormalizeHeaderContentId(contentId) : null;
        teUtf8 = GetTransferEncodingUtf8(transferEncoding);

        if (additionalHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in additionalHeaders)
            {
                ValidateHeaderName(kv.Key);
                ValidateHeaderValue(kv.Value);
            }
        }
    }

    private static ReadOnlySpan<byte> GetTransferEncodingUtf8(XmlMultipartTransferEncoding transferEncoding) =>
        transferEncoding switch
        {
            XmlMultipartTransferEncoding.Binary => "binary"u8,
            XmlMultipartTransferEncoding.EightBit => "8bit"u8,
            XmlMultipartTransferEncoding.SevenBit => "7bit"u8,
            XmlMultipartTransferEncoding.Base64 => "base64"u8,
            _ => throw new ArgumentOutOfRangeException(nameof(transferEncoding)),
        };

    private static bool IsAuthoritativeHeader(string key) =>
        string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "Content-Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, "Content-ID", StringComparison.OrdinalIgnoreCase);

    private static void ValidateHeaderName(string name)
    {
        if (string.IsNullOrEmpty(name) ||
            name.Length > MaxHeaderNameLength ||
            name.AsSpan().ContainsAnyExceptInRange('\x21', '\x7E') ||
            name.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("MIME header name contains forbidden characters.", nameof(name));
        }
    }

    private static void ValidateHeaderValue(string value)
    {
        if (value is null ||
            value.Length > MaxHeaderValueLength ||
            value.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E'))
        {
            throw new ArgumentException("MIME header value contains forbidden control or non-ASCII characters.", nameof(value));
        }
    }

    private static void CopyBytes(Span<byte> dest, ref int pos, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(dest[pos..]);
        pos += bytes.Length;
    }

    private static void CopyAscii(Span<byte> dest, ref int pos, string value)
    {
        if (value.Length == 0)
            return;
        pos += Encoding.ASCII.GetBytes(value, dest[pos..]);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowMaxBytesExceeded(long maxBytes) =>
        throw new XmlProcessingException(
            string.Create(CultureInfo.InvariantCulture, $"MIME part body exceeds configured maxBytes limit ({maxBytes} bytes)."),
            XmlProcessingFailureKind.MaxSizeExceeded);

    private sealed class ActivePartWriteStream(XmlMultipartWriter owner, Stream output, long maxBytes, int generation) : Stream
    {
        private long _written;
        private bool _aborted;
        private bool _disposed;

        internal void Abort()
        {
            _aborted = true;
            _disposed = true;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed && !_aborted && output.CanWrite;
        public override long Length => _written;
        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            output.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            return output.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            if (buffer.IsEmpty)
                return;
            if (buffer.Length > maxBytes - _written)
                ThrowMaxBytesExceeded(maxBytes);
            output.Write(buffer);
            _written += buffer.Length;
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            if (1 > maxBytes - _written)
                ThrowMaxBytesExceeded(maxBytes);
            output.WriteByte(value);
            _written++;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed || _aborted, this);
            if (buffer.IsEmpty)
                return ValueTask.CompletedTask;
            if (buffer.Length > maxBytes - _written)
                ThrowMaxBytesExceeded(maxBytes);
            _written += buffer.Length;
            return output.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                owner.ClearActivePartWriter(generation);
            }
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner.ClearActivePartWriter(generation);
            }
            return base.DisposeAsync();
        }
    }
}
