using System.Buffers;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// A batched, pooled <see cref="IBufferWriter{T}"/> adapter over a writable <see cref="Stream"/>.
/// Buffers writes in an <see cref="ArrayPool{T}.Shared"/> rented buffer and flushes synchronously
/// to the underlying stream when buffered bytes reach the configured <c>bufferSize</c> threshold
/// or when a larger <see cref="GetSpan(int)"/> / <see cref="GetMemory(int)"/> request requires
/// more space. Oversized single writes are flushed immediately and shrink back to the normal
/// buffer size to avoid unbounded memory retention.
/// </summary>
public sealed class XmlStreamBufferWriter : IBufferWriter<byte>, IDisposable, IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly ArrayPool<byte> _pool;
    private readonly int _bufferSize;
    private readonly long _maxBytes;
    private readonly bool _leaveOpen;
    private readonly bool _zeroBuffersOnDispose;
    private byte[]? _buffer;
    private int _buffered;
    private int _highWaterMark;
    private bool _isOversized;
    private bool _aborted;
    private long _flushedBytes;

    /// <summary>
    /// Initializes a new <see cref="XmlStreamBufferWriter"/> over <paramref name="stream"/>.
    /// </summary>
    /// <param name="stream">The writable destination stream.</param>
    /// <param name="bufferSize">
    /// The minimum rented buffer capacity and synchronous flush threshold in bytes. Must be positive.
    /// Defaults to <c>65536</c>.
    /// </param>
    /// <param name="leaveOpen">
    /// <see langword="true"/> to leave <paramref name="stream"/> open after this writer is disposed;
    /// <see langword="false"/> to dispose it. Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, zeroes buffered extents with <see cref="CryptographicOperations.ZeroMemory"/>
    /// on flush and clears rented buffers via <see cref="ArrayPool{T}.Shared"/> on oversized shrink or disposal.
    /// Defaults to <see langword="true"/>.
    /// </param>
    /// <param name="maxBytes">
    /// Hard maximum total byte count permitted across flushed and buffered writes. Must be positive.
    /// Defaults to <see cref="long.MaxValue"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bufferSize"/> or <paramref name="maxBytes"/> is less than or equal to zero.</exception>
    public XmlStreamBufferWriter(
        Stream stream,
        int bufferSize = 65536,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true,
        long maxBytes = long.MaxValue)
        : this(stream, ArrayPool<byte>.Shared, bufferSize, leaveOpen, zeroBuffersOnDispose, maxBytes)
    {
    }

    internal XmlStreamBufferWriter(
        Stream stream,
        ArrayPool<byte> pool,
        int bufferSize = 65536,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = true,
        long maxBytes = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(pool);
        if (!stream.CanWrite)
            ThrowHelper.ThrowArgumentException("Stream must be writable.", nameof(stream));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _stream = stream;
        _pool = pool;
        _bufferSize = bufferSize;
        _maxBytes = maxBytes;
        _leaveOpen = leaveOpen;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _buffer = _pool.Rent(bufferSize);
    }

    /// <summary>Gets the configured maximum total byte limit permitted by this writer.</summary>
    public long MaxBytes => _maxBytes;

    /// <summary>Gets whether <see cref="Abort"/> has been called on this writer.</summary>
    public bool IsAborted => _aborted;

    /// <summary>
    /// Gets the total number of bytes accepted via <see cref="Advance(int)"/> (flushed plus currently buffered).
    /// </summary>
    public long BytesWritten => _flushedBytes + _buffered;

    /// <summary>
    /// Gets the number of bytes currently buffered in memory awaiting flush to the underlying stream.
    /// </summary>
    public int BufferedBytes => _buffered;

    /// <summary>
    /// Discards any buffered or uncommitted bytes without flushing them to the underlying stream and
    /// immediately zeroes the active pooled buffer when <c>zeroBuffersOnDispose</c> is enabled.
    /// Subsequent <see cref="Dispose"/> or <see cref="DisposeAsync"/> calls return pooled memory
    /// (and dispose the stream if <c>leaveOpen</c> is <see langword="false"/>) without writing buffered bytes.
    /// </summary>
    public void Abort()
    {
        byte[]? buf = _buffer;
        if (buf is null || _aborted)
            return;

        _aborted = true;
        _buffered = 0;
        _highWaterMark = 0;
        _isOversized = false;
        if (_zeroBuffersOnDispose)
            CryptographicOperations.ZeroMemory(buf);
    }

    /// <inheritdoc />
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The writer has been aborted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or exceeds the remaining buffer capacity.</exception>
    public void Advance(int count)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        if (count < 0 || count > buf.Length - _buffered)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
        if (count > _maxBytes - BytesWritten)
            throw new XmlProcessingException("Stream buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);

        _buffered += count;
        if (_buffered > _highWaterMark)
            _highWaterMark = _buffered;

        if (_isOversized)
        {
            if (_buffered > 0)
            {
                _stream.Write(buf, 0, _buffered);
                _flushedBytes += _buffered;
                _buffered = 0;
                _highWaterMark = 0;
            }
            byte[] replacement = _pool.Rent(_bufferSize);
            ReturnBuffer(buf);
            _buffer = replacement;
            _isOversized = false;
        }
        else if (_buffered >= _bufferSize)
        {
            FlushBufferCore(buf);
        }
    }

    /// <inheritdoc />
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        byte[] buf = EnsureAvailable(sizeHint);
        int available = (int)Math.Min(buf.Length - _buffered, _maxBytes - BytesWritten);
        return buf.AsMemory(_buffered, available);
    }

    /// <inheritdoc />
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        byte[] buf = EnsureAvailable(sizeHint);
        int available = (int)Math.Min(buf.Length - _buffered, _maxBytes - BytesWritten);
        return buf.AsSpan(_buffered, available);
    }

    /// <summary>
    /// Returns a writable, non-seekable <see cref="Stream"/> view over this writer that enforces <see cref="MaxBytes"/>
    /// incrementally and preserves <see cref="FlushAsync(CancellationToken)"/> without triggering synchronous I/O.
    /// </summary>
    public Stream AsWriteStream(bool leaveOpen = true)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        return new StreamBufferWriteStream(this, leaveOpen);
    }

    /// <summary>
    /// Flushes any buffered bytes to the underlying stream and calls <see cref="Stream.Flush()"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The writer has been aborted.</exception>
    public void Flush()
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        if (_buffered > 0)
            FlushBufferCore(buf);
        _stream.Flush();
    }

    /// <summary>
    /// Asynchronously flushes any buffered bytes to the underlying stream and calls
    /// <see cref="Stream.FlushAsync(CancellationToken)"/>.
    /// </summary>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The writer has been aborted.</exception>
    public async ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        cancellationToken.ThrowIfCancellationRequested();

        if (_buffered > 0)
        {
            await _stream.WriteAsync(buf.AsMemory(0, _buffered), cancellationToken).ConfigureAwait(false);
            _flushedBytes += _buffered;
            if (_zeroBuffersOnDispose && _highWaterMark > 0)
                CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_highWaterMark, buf.Length)));
            _buffered = 0;
            _highWaterMark = 0;
        }

        await _stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    /// <summary>
    /// Flushes any remaining buffered bytes to the underlying stream, returns pooled memory
    /// (zeroing it first if configured), and disposes the underlying stream unless
    /// <c>leaveOpen</c> was <see langword="true"/>.
    /// </summary>
    public void Dispose()
    {
        byte[]? buf = _buffer;
        if (buf is null)
            return;

        _buffer = null;
        int buffered = _buffered;
        _buffered = 0;
        _highWaterMark = 0;
        _isOversized = false;

        try
        {
            if (buffered > 0)
            {
                _stream.Write(buf, 0, buffered);
                _flushedBytes += buffered;
            }
        }
        finally
        {
            ReturnBuffer(buf);
            if (!_leaveOpen)
                _stream.Dispose();
        }
    }

    /// <summary>
    /// Asynchronously flushes any remaining buffered bytes to the underlying stream, returns pooled memory
    /// (zeroing it first if configured), and disposes the underlying stream unless
    /// <c>leaveOpen</c> was <see langword="true"/>.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        byte[]? buf = _buffer;
        if (buf is null)
            return ValueTask.CompletedTask;

        if (_buffered == 0 && _leaveOpen)
        {
            _buffer = null;
            _highWaterMark = 0;
            _isOversized = false;
            ReturnBuffer(buf);
            return ValueTask.CompletedTask;
        }

        return DisposeAsyncCore(buf);
    }

    private async ValueTask DisposeAsyncCore(byte[] buf)
    {
        _buffer = null;
        int buffered = _buffered;
        _buffered = 0;
        _highWaterMark = 0;
        _isOversized = false;

        try
        {
            if (buffered > 0)
            {
                await _stream.WriteAsync(buf.AsMemory(0, buffered)).ConfigureAwait(false);
                _flushedBytes += buffered;
            }
        }
        finally
        {
            ReturnBuffer(buf);
            if (!_leaveOpen)
                await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void EnsureQuota(long additionalBytes)
    {
        if (additionalBytes > _maxBytes - BytesWritten)
            throw new XmlProcessingException("Stream buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);
    }

    private void WriteSpanCore(ReadOnlySpan<byte> source)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        if (source.IsEmpty)
            return;
        EnsureQuota(source.Length);

        while (!source.IsEmpty)
        {
            buf = _buffer!;
            if (_buffered == 0 && source.Length >= _bufferSize)
            {
                _stream.Write(source);
                _flushedBytes += source.Length;
                return;
            }

            int space = buf.Length - _buffered;
            int toCopy = Math.Min(space, source.Length);
            source[..toCopy].CopyTo(buf.AsSpan(_buffered));
            _buffered += toCopy;
            if (_buffered > _highWaterMark)
                _highWaterMark = _buffered;
            source = source[toCopy..];

            if (_buffered >= _bufferSize)
                FlushBufferCore(buf);
        }
    }

    private ValueTask WriteMemoryAsyncCore(ReadOnlyMemory<byte> source, CancellationToken cancellationToken)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        if (source.IsEmpty)
            return ValueTask.CompletedTask;
        EnsureQuota(source.Length);

        if (source.Length < _bufferSize - _buffered)
        {
            source.Span.CopyTo(buf.AsSpan(_buffered));
            _buffered += source.Length;
            if (_buffered > _highWaterMark)
                _highWaterMark = _buffered;
            return ValueTask.CompletedTask;
        }

        return WriteMemorySlowAsync(source, cancellationToken);
    }

    private async ValueTask WriteMemorySlowAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken)
    {
        while (!source.IsEmpty)
        {
            byte[] buf = _buffer!;
            if (_buffered == 0 && source.Length >= _bufferSize)
            {
                await _stream.WriteAsync(source, cancellationToken).ConfigureAwait(false);
                _flushedBytes += source.Length;
                return;
            }

            int space = buf.Length - _buffered;
            int toCopy = Math.Min(space, source.Length);
            source.Span[..toCopy].CopyTo(buf.AsSpan(_buffered));
            _buffered += toCopy;
            if (_buffered > _highWaterMark)
                _highWaterMark = _buffered;
            source = source[toCopy..];

            if (_buffered >= _bufferSize)
            {
                await _stream.WriteAsync(buf.AsMemory(0, _buffered), cancellationToken).ConfigureAwait(false);
                _flushedBytes += _buffered;
                if (_zeroBuffersOnDispose && _highWaterMark > 0)
                    CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_highWaterMark, buf.Length)));
                _buffered = 0;
                _highWaterMark = 0;
            }
        }
    }

    private byte[] EnsureAvailable(int sizeHint)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_aborted)
            ThrowHelper.ThrowInvalidOperationException("The writer has been aborted.");
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        int needed = Math.Max(sizeHint, 1);
        EnsureQuota(needed);
        if (buf.Length - _buffered >= needed)
            return buf;

        if (_buffered > 0)
            FlushBufferCore(buf);

        if (buf.Length >= needed)
            return buf;

        byte[] oversized = _pool.Rent(needed);
        ReturnBuffer(buf);
        _buffer = oversized;
        _highWaterMark = 0;
        _isOversized = true;
        return oversized;
    }

    private sealed class StreamBufferWriteStream(XmlStreamBufferWriter owner, bool leaveOpen) : Stream
    {
        private bool _disposed;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_disposed;
        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return owner.BytesWritten;
            }
        }
        public override long Position
        {
            get => Length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            owner.WriteSpanCore(buffer);
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            byte singleByte = value;
            Span<byte> single = new(ref singleByte);
            owner.WriteSpanCore(single);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return owner.WriteMemoryAsyncCore(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ValidateBufferArguments(buffer, offset, count);
            return owner.WriteMemoryAsyncCore(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override void Flush()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            owner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return owner.FlushAsync(cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    owner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    await owner.DisposeAsync().ConfigureAwait(false);
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void FlushBufferCore(byte[] buf)
    {
        _stream.Write(buf, 0, _buffered);
        _flushedBytes += _buffered;
        if (_zeroBuffersOnDispose && _highWaterMark > 0)
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_highWaterMark, buf.Length)));
        _buffered = 0;
        _highWaterMark = 0;
    }

    private void ReturnBuffer(byte[] buf)
    {
        ZeroingArrayPool.Return(buf, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
    }
}
