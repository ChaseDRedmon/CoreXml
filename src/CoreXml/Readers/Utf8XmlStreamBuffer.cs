using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// A bounded, pooled sliding-window buffer adapter for feeding a readable <see cref="Stream"/>
/// into <see cref="Utf8XmlReader"/> across arbitrary chunk boundaries.
/// </summary>
public sealed class Utf8XmlStreamBuffer : IDisposable
{
    private readonly Stream? _stream;
    private readonly ArrayPool<byte> _pool;
    private readonly int _maxBufferBytes;
    private readonly long _maxTotalBytes;
    private readonly bool _leaveOpen;
    private readonly bool _zeroBuffersOnDispose;
    private ReadOnlyMemory<byte> _memory;
    private byte[]? _buffer;
    private int _offset;
    private int _count;
    private bool _eof;
    private bool _limitReached;
    private bool _totalLimitReached;
    private bool _disposed;
    private bool _advancedSinceLastFill = true;
    private long _bytesRead;

    /// <summary>
    /// Initializes a new <see cref="Utf8XmlStreamBuffer"/> backed directly by an existing
    /// <see cref="ReadOnlyMemory{T}"/> buffer without copying or renting from <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="memory">The contiguous UTF-8 byte buffer to expose.</param>
    public Utf8XmlStreamBuffer(ReadOnlyMemory<byte> memory)
    {
        _stream = null;
        _pool = ArrayPool<byte>.Shared;
        _memory = memory;
        _maxBufferBytes = Math.Max(1, memory.Length);
        _maxTotalBytes = long.MaxValue;
        _leaveOpen = true;
        _zeroBuffersOnDispose = true;
        _count = memory.Length;
        _eof = true;
        _bytesRead = memory.Length;
    }

    /// <summary>
    /// Initializes a new <see cref="Utf8XmlStreamBuffer"/> over <paramref name="stream"/>.
    /// </summary>
    /// <param name="stream">The readable source stream.</param>
    /// <param name="initialBufferSize">
    /// The initial rented buffer capacity in bytes (clamped to <paramref name="maxBufferBytes"/>).
    /// Must be positive. Defaults to <c>65536</c>.
    /// </param>
    /// <param name="maxBufferBytes">
    /// The maximum buffer capacity in bytes permitted when growing for large tokens.
    /// Must be positive. Defaults to <c>16777216</c> (16 MiB).
    /// </param>
    /// <param name="leaveOpen">
    /// <see langword="true"/> to leave <paramref name="stream"/> open when this buffer is disposed;
    /// <see langword="false"/> to dispose it. Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, clears rented buffers before returning them to
    /// <see cref="ArrayPool{T}.Shared"/> on growth or disposal. Defaults to <see langword="true"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialBufferSize"/> or <paramref name="maxBufferBytes"/> is less than or equal to zero.</exception>
    [OverloadResolutionPriority(1)]
    public Utf8XmlStreamBuffer(
        Stream stream,
        int initialBufferSize = 65536,
        int maxBufferBytes = 16 * 1024 * 1024,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true)
        : this(stream, ArrayPool<byte>.Shared, initialBufferSize, maxBufferBytes, leaveOpen, zeroBuffersOnDispose, long.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="Utf8XmlStreamBuffer"/> over <paramref name="stream"/> with an optional
    /// cumulative total-byte cap (<paramref name="maxTotalBytes"/>).
    /// </summary>
    /// <param name="stream">The readable source stream.</param>
    /// <param name="initialBufferSize">
    /// The initial rented buffer capacity in bytes (clamped to <paramref name="maxBufferBytes"/>).
    /// Must be positive. Defaults to <c>65536</c>.
    /// </param>
    /// <param name="maxBufferBytes">
    /// The maximum buffer capacity in bytes permitted when growing for large tokens.
    /// Must be positive. Defaults to <c>16777216</c> (16 MiB).
    /// </param>
    /// <param name="leaveOpen">
    /// <see langword="true"/> to leave <paramref name="stream"/> open when this buffer is disposed;
    /// <see langword="false"/> to dispose it. Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, clears rented buffers before returning them to
    /// <see cref="ArrayPool{T}.Shared"/> on growth or disposal. Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="maxTotalBytes">
    /// The maximum cumulative number of raw bytes permitted to be read from <paramref name="stream"/>.
    /// Must be positive. Defaults to <see cref="long.MaxValue"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialBufferSize"/>, <paramref name="maxBufferBytes"/>, or <paramref name="maxTotalBytes"/> is less than or equal to zero.</exception>
    public Utf8XmlStreamBuffer(
        Stream stream,
        int initialBufferSize = 65536,
        int maxBufferBytes = 16 * 1024 * 1024,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true,
        long maxTotalBytes = long.MaxValue)
        : this(stream, ArrayPool<byte>.Shared, initialBufferSize, maxBufferBytes, leaveOpen, zeroBuffersOnDispose, maxTotalBytes)
    {
    }

    internal Utf8XmlStreamBuffer(
        Stream stream,
        ArrayPool<byte> pool,
        int initialBufferSize = 65536,
        int maxBufferBytes = 16 * 1024 * 1024,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true,
        long maxTotalBytes = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(pool);
        if (!stream.CanRead)
            ThrowHelper.ThrowArgumentException("Stream must be readable.", nameof(stream));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialBufferSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBufferBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotalBytes);

        _stream = stream;
        _pool = pool;
        _maxBufferBytes = maxBufferBytes;
        _maxTotalBytes = maxTotalBytes;
        _leaveOpen = leaveOpen;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        int actualInitial = Math.Min(initialBufferSize, maxBufferBytes);
        _buffer = pool.Rent(actualInitial);
    }

    /// <summary>Gets the unread byte window currently buffered from the underlying stream.</summary>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    public ReadOnlySpan<byte> Buffer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stream is null)
                return _memory.Span.Slice(_offset, _count);
            return _buffer.AsSpan(_offset, _count);
        }
    }

    /// <summary>
    /// Gets the start index of <see cref="Buffer"/> within the current backing buffer.
    /// Add this value to relative ranges returned by <see cref="Utf8XmlReader"/> before calling
    /// <see cref="Advance(int)"/>; captured offsets remain valid in <see cref="GetRetainedSlice(int, int)"/>
    /// until the next fill or disposal.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    public int BufferOffset
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _offset;
        }
    }

    /// <summary>Gets the effective capacity of the current backing buffer in bytes (never exceeding <see cref="MaxBufferBytes"/>).</summary>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    public int BufferCapacity
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stream is null)
                return _memory.Length;
            return Math.Min(_buffer!.Length, _maxBufferBytes);
        }
    }

    /// <summary>Gets the configured maximum buffer capacity in bytes.</summary>
    public int MaxBufferBytes => _maxBufferBytes;

    /// <summary>Gets the configured maximum cumulative number of bytes permitted to be read from the underlying stream (defaults to <see cref="long.MaxValue"/>).</summary>
    public long MaxTotalBytes => _maxTotalBytes;

    /// <summary>Gets a value indicating whether the underlying stream has reported EOF (returned 0 bytes).</summary>
    public bool IsEndOfStream => _eof;

    /// <summary>
    /// Gets a value indicating whether the last fill attempt could not proceed because the buffer is full
    /// at <see cref="MaxBufferBytes"/>.
    /// </summary>
    public bool IsBufferLimitReached => _limitReached;

    /// <summary>
    /// Gets a value indicating whether the underlying stream exceeded <see cref="MaxTotalBytes"/>.
    /// </summary>
    public bool IsTotalBytesLimitReached => _totalLimitReached;

    /// <summary>Gets the total number of raw bytes read from the underlying stream.</summary>
    public long BytesRead => _bytesRead;

    /// <summary>Gets whether rented buffers are cleared before returning them to <see cref="ArrayPool{T}.Shared"/>.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

    /// <summary>
    /// Returns a slice of the currently retained backing buffer (from index <c>0</c> through the end of unread data).
    /// Valid until the next <see cref="TryFill()"/>, <see cref="TryFill(int)"/>, or <see cref="Dispose()"/> call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> or <paramref name="length"/> falls outside retained data.</exception>
    public ReadOnlySpan<byte> GetRetainedSlice(int start, int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stream is null)
            return _memory.Span[..(_offset + _count)].Slice(start, length);
        return _buffer.AsSpan(0, _offset + _count).Slice(start, length);
    }

    /// <summary>
    /// Advances the unread window by <paramref name="consumed"/> bytes without compacting or overwriting retained bytes.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="consumed"/> is negative or exceeds the unread byte count.</exception>
    public void Advance(int consumed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (consumed < 0 || consumed > _count)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(consumed));

        _offset += consumed;
        _count -= consumed;
        if (consumed > 0)
            _advancedSinceLastFill = true;
    }

    /// <summary>
    /// Compacts unread bytes, doubles the buffer up to <see cref="MaxBufferBytes"/> if full,
    /// and reads from the underlying stream into the free tail (performing a single
    /// <see cref="Stream.Read(byte[], int, int)"/> call unless coalescing reads during
    /// incomplete-token retry backoff).
    /// </summary>
    /// <returns>
    /// <see langword="true"/> if at least one byte was read from the stream;
    /// <see langword="false"/> if EOF was reached, <see cref="IsBufferLimitReached"/> is <see langword="true"/>,
    /// or <see cref="IsTotalBytesLimitReached"/> is <see langword="true"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    public bool TryFill() => TryFill(minBytes: 0);

    /// <summary>
    /// Compacts unread bytes, doubles the buffer up to <see cref="MaxBufferBytes"/> if full,
    /// and reads from the underlying stream until at least <paramref name="minBytes"/> unread bytes
    /// are buffered, the buffer capacity is filled, or EOF is reached.
    /// </summary>
    /// <param name="minBytes">
    /// Target minimum unread byte count before returning. <c>0</c> performs a single
    /// <see cref="Stream.Read(byte[], int, int)"/> call (unless coalescing reads during
    /// incomplete-token retry backoff); <see cref="int.MaxValue"/> fills all free space.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if at least one byte was read from the stream;
    /// <see langword="false"/> if EOF was reached, <see cref="IsBufferLimitReached"/> is <see langword="true"/>,
    /// or <see cref="IsTotalBytesLimitReached"/> is <see langword="true"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minBytes"/> is negative.</exception>
    public bool TryFill(int minBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (minBytes < 0)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(minBytes));

        if (_eof || _stream is null || _totalLimitReached)
            return false;

        if (_maxTotalBytes < long.MaxValue && _bytesRead >= _maxTotalBytes)
        {
            _limitReached = false;
            ProbeForTotalLimit();
            return false;
        }

        if (!TryPrepareBufferForFill(out byte[] buf, out int capacity))
            return false;

        int initialCount = _count;
        int minRequired = Math.Min(minBytes, capacity);
        bool useBackoff = !_advancedSinceLastFill && initialCount >= XmlStreamingRetryState.MinBackoffBytes;
        _advancedSinceLastFill = false;

        XmlIncompleteWaitKind waitKind = useBackoff
            ? XmlStreamingRetryGuard.ClassifyIncompleteToken(buf.AsSpan(0, initialCount))
            : XmlIncompleteWaitKind.None;
        int target = useBackoff
            ? (int)Math.Min(capacity, Math.Max(minRequired, initialCount * 2L))
            : minRequired;
        int totalRead = 0;
        while (_count < capacity)
        {
            int free = capacity - _count;
            int maxToRead;
            if (_maxTotalBytes == long.MaxValue)
            {
                maxToRead = free;
            }
            else
            {
                long remaining = _maxTotalBytes - _bytesRead;
                if (remaining <= 0)
                    break;
                maxToRead = remaining >= free ? free : (int)(remaining + 1);
            }

            int read = _stream.Read(buf, _count, maxToRead);
            if (read == 0)
            {
                _eof = true;
                break;
            }

            if (_maxTotalBytes < long.MaxValue && read > _maxTotalBytes - _bytesRead)
            {
                if (_zeroBuffersOnDispose)
                    CryptographicOperations.ZeroMemory(buf.AsSpan(_count, read));
                _totalLimitReached = true;
                _limitReached = false;
                return false;
            }

            int prevCount = _count;
            _count += read;
            _bytesRead += read;
            totalRead += read;
            if (_maxTotalBytes < long.MaxValue && _bytesRead >= _maxTotalBytes)
            {
                if (minBytes > _count && ProbeForTotalLimit())
                {
                    _limitReached = false;
                    return false;
                }
                break;
            }
            if (_count >= target)
                break;
            if (useBackoff && _count >= minRequired && XmlStreamingRetryGuard.HasClosingDelimiter(buf.AsSpan(0, _count), prevCount, waitKind))
                break;
        }

        return totalRead > 0;
    }

    /// <summary>
    /// Asynchronously compacts unread bytes, doubles the buffer up to <see cref="MaxBufferBytes"/> if full,
    /// and reads from the underlying stream into the free tail (performing a single
    /// <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> call unless coalescing reads during
    /// incomplete-token retry backoff).
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the asynchronous read operation.</param>
    /// <returns>
    /// <see langword="true"/> if at least one byte was read from the stream;
    /// <see langword="false"/> if EOF was reached, <see cref="IsBufferLimitReached"/> is <see langword="true"/>,
    /// or <see cref="IsTotalBytesLimitReached"/> is <see langword="true"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public ValueTask<bool> TryFillAsync(CancellationToken cancellationToken = default) =>
        TryFillAsync(minBytes: 0, cancellationToken);

    /// <summary>
    /// Asynchronously compacts unread bytes, doubles the buffer up to <see cref="MaxBufferBytes"/> if full,
    /// and reads from the underlying stream until at least <paramref name="minBytes"/> unread bytes
    /// are buffered, the buffer capacity is filled, or EOF is reached.
    /// </summary>
    /// <param name="minBytes">
    /// Target minimum unread byte count before returning. <c>0</c> performs a single
    /// <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> call (unless coalescing reads during
    /// incomplete-token retry backoff); <see cref="int.MaxValue"/> fills all free space.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the asynchronous read operation.</param>
    /// <returns>
    /// <see langword="true"/> if at least one byte was read from the stream;
    /// <see langword="false"/> if EOF was reached, <see cref="IsBufferLimitReached"/> is <see langword="true"/>,
    /// or <see cref="IsTotalBytesLimitReached"/> is <see langword="true"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">This buffer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minBytes"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public ValueTask<bool> TryFillAsync(int minBytes, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (minBytes < 0)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(minBytes));
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<bool>(cancellationToken);
        if (_eof || _stream is null || _totalLimitReached)
            return ValueTask.FromResult(false);

        return TryFillAsyncCore(minBytes, cancellationToken);
    }

    private async ValueTask<bool> TryFillAsyncCore(int minBytes, CancellationToken cancellationToken)
    {
        if (_maxTotalBytes < long.MaxValue && _bytesRead >= _maxTotalBytes)
        {
            _limitReached = false;
            await ProbeForTotalLimitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (!TryPrepareBufferForFill(out byte[] buf, out int capacity))
            return false;

        int initialCount = _count;
        int minRequired = Math.Min(minBytes, capacity);
        bool useBackoff = !_advancedSinceLastFill && initialCount >= XmlStreamingRetryState.MinBackoffBytes;
        _advancedSinceLastFill = false;

        XmlIncompleteWaitKind waitKind = useBackoff
            ? XmlStreamingRetryGuard.ClassifyIncompleteToken(buf.AsSpan(0, initialCount))
            : XmlIncompleteWaitKind.None;
        int target = useBackoff
            ? (int)Math.Min(capacity, Math.Max(minRequired, initialCount * 2L))
            : minRequired;
        int totalRead = 0;
        while (_count < capacity)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int free = capacity - _count;
            int maxToRead;
            if (_maxTotalBytes == long.MaxValue)
            {
                maxToRead = free;
            }
            else
            {
                long remaining = _maxTotalBytes - _bytesRead;
                if (remaining <= 0)
                    break;
                maxToRead = remaining >= free ? free : (int)(remaining + 1);
            }

            int read = await _stream!.ReadAsync(buf.AsMemory(_count, maxToRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _eof = true;
                break;
            }

            if (_maxTotalBytes < long.MaxValue && read > _maxTotalBytes - _bytesRead)
            {
                if (_zeroBuffersOnDispose)
                    CryptographicOperations.ZeroMemory(buf.AsSpan(_count, read));
                _totalLimitReached = true;
                _limitReached = false;
                return false;
            }

            int prevCount = _count;
            _count += read;
            _bytesRead += read;
            totalRead += read;
            if (_maxTotalBytes < long.MaxValue && _bytesRead >= _maxTotalBytes)
            {
                if (minBytes > _count && await ProbeForTotalLimitAsync(cancellationToken).ConfigureAwait(false))
                {
                    _limitReached = false;
                    return false;
                }
                break;
            }
            if (_count >= target)
                break;
            if (useBackoff && _count >= minRequired && XmlStreamingRetryGuard.HasClosingDelimiter(buf.AsSpan(0, _count), prevCount, waitKind))
                break;
        }

        return totalRead > 0;
    }

    private bool TryPrepareBufferForFill(out byte[] buf, out int capacity)
    {
        buf = _buffer!;

        if (_offset > 0)
        {
            if (_count > 0)
                buf.AsSpan(_offset, _count).CopyTo(buf);
            _offset = 0;
        }

        capacity = Math.Min(buf.Length, _maxBufferBytes);
        if (_count == capacity)
        {
            if (capacity >= _maxBufferBytes)
            {
                _limitReached = true;
                return false;
            }

            long doubled = (long)buf.Length * 2;
            int maxAlloc = Math.Min(_maxBufferBytes, Array.MaxLength);
            int nextSize = (int)Math.Min(doubled, maxAlloc);
            if (nextSize <= capacity)
            {
                _limitReached = true;
                return false;
            }

            byte[] grown = _pool.Rent(nextSize);
            if (_count > 0)
                buf.AsSpan(0, _count).CopyTo(grown);

            byte[] oldBuf = buf;
            _buffer = buf = grown;
            XmlZeroingArrayPool.Return(oldBuf, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
            capacity = Math.Min(buf.Length, _maxBufferBytes);
        }

        _limitReached = false;
        return true;
    }

    private bool ProbeForTotalLimit()
    {
        byte probeByte = 0;
        Span<byte> probe = new(ref probeByte);
        int extra = _stream!.Read(probe);
        if (_zeroBuffersOnDispose)
            CryptographicOperations.ZeroMemory(probe);
        if (extra == 0)
        {
            _eof = true;
            return false;
        }

        _totalLimitReached = true;
        return true;
    }

    private async ValueTask<bool> ProbeForTotalLimitAsync(CancellationToken cancellationToken)
    {
        byte[] probe = _pool.Rent(1);
        try
        {
            int extra = await _stream!.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (extra == 0)
            {
                _eof = true;
                return false;
            }

            _totalLimitReached = true;
            return true;
        }
        finally
        {
            XmlZeroingArrayPool.Return(probe, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _offset = 0;
        _count = 0;
        _memory = default;
        byte[]? buf = _buffer;
        if (buf is not null)
        {
            _buffer = null;
            XmlZeroingArrayPool.Return(buf, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }
        if (!_leaveOpen)
            _stream?.Dispose();
    }
}
