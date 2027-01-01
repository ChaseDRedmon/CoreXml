using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// A reusable pooled <see cref="IBufferWriter{T}"/> backed by <see cref="ArrayPool{T}.Shared"/> with
/// optional zeroing of written and recorded scratch extents on <see cref="Reset"/> (via
/// <see cref="CryptographicOperations.ZeroMemory"/>) and full rented-buffer clearing via
/// <see cref="ArrayPool{T}.Shared"/> on buffer growth and <see cref="Dispose"/>.
/// </summary>
public sealed class XmlPooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    private readonly Lock _sync = new();
    private readonly ArrayPool<byte> _pool;
    private readonly bool _zeroBuffersOnDispose;
    private readonly int _maxBytes;
    private byte[]? _buffer;
    private int _written;
    private int _highWaterMark;
    private int _version;
    private int _activeReaders;
    private bool _disposed;
    private bool _maxBytesExceeded;
    private List<byte[]>? _deferredReturns;

    /// <summary>
    /// Initializes a new <see cref="XmlPooledBufferWriter"/> with at least <paramref name="initialCapacity"/> bytes rented from <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="initialCapacity">Requested minimum initial buffer capacity in bytes (floored at 256).</param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, zeroes written and scratch-recorded bytes via <see cref="CryptographicOperations.ZeroMemory"/>
    /// on <see cref="Reset"/> and clears full rented buffers via <see cref="ArrayPool{T}.Shared"/> on growth and <see cref="Dispose"/>. Defaults to <see langword="true"/>.
    /// </param>
    public XmlPooledBufferWriter(int initialCapacity = 256, bool zeroBuffersOnDispose = true)
        : this(initialCapacity, zeroBuffersOnDispose, int.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="XmlPooledBufferWriter"/> with at least <paramref name="initialCapacity"/> bytes
    /// rented from <see cref="ArrayPool{T}.Shared"/>, optional secure zeroing, and a hard <paramref name="maxBytes"/> limit.
    /// </summary>
    /// <param name="initialCapacity">Requested minimum initial buffer capacity in bytes (clamped to <paramref name="maxBytes"/>).</param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, zeroes written and scratch-recorded bytes via <see cref="CryptographicOperations.ZeroMemory"/>
    /// on <see cref="Reset"/> and clears full rented buffers via <see cref="ArrayPool{T}.Shared"/> on growth and <see cref="Dispose"/>.
    /// </param>
    /// <param name="maxBytes">Hard maximum byte capacity permitted for this writer.</param>
    public XmlPooledBufferWriter(int initialCapacity, bool zeroBuffersOnDispose, int maxBytes)
        : this(ArrayPool<byte>.Shared, initialCapacity, zeroBuffersOnDispose, maxBytes)
    {
    }

    internal XmlPooledBufferWriter(ArrayPool<byte> pool, int initialCapacity = 256, bool zeroBuffersOnDispose = true, int maxBytes = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _pool = pool;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _maxBytes = maxBytes;
        int rentSize = Math.Min(Math.Max(initialCapacity, Math.Min(256, maxBytes)), maxBytes);
        _buffer = _pool.Rent(rentSize);
    }

    /// <summary>Gets whether written and scratch extents are zeroed on <see cref="Reset"/> and rented buffers are cleared on growth and <see cref="Dispose"/>.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

    /// <summary>Gets the configured maximum byte capacity (defaults to <see cref="int.MaxValue"/>).</summary>
    public int MaxBytes => _maxBytes;

    /// <summary>
    /// Gets a value indicating whether a write or read operation on this writer failed because
    /// <see cref="MaxBytes"/> was exceeded since construction or the last <see cref="Reset"/>.
    /// </summary>
    public bool MaxBytesExceeded => Volatile.Read(ref _maxBytesExceeded);

    /// <summary>Gets the number of bytes written to the buffer so far.</summary>
    public int WrittenCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            return _written;
        }
    }

    /// <summary>Gets a read-only span over the bytes written so far.</summary>
    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(_disposed || buf is null, this);
            return buf.AsSpan(0, _written);
        }
    }

    /// <summary>
    /// Gets an owned read-only memory snapshot of the bytes written so far, isolated from subsequent
    /// <see cref="Reset"/>, buffer growth, and <see cref="Dispose"/> operations.
    /// </summary>
    public ReadOnlyMemory<byte> WrittenMemory
    {
        get
        {
            lock (_sync)
            {
                byte[]? buf = _buffer;
                ObjectDisposedException.ThrowIf(_disposed || buf is null, this);
                return _written == 0 ? ReadOnlyMemory<byte>.Empty : buf.AsSpan(0, _written).ToArray();
            }
        }
    }

    internal int Version => Volatile.Read(ref _version);

    internal byte[] GetBackingArrayForTests()
    {
        lock (_sync)
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(_disposed || buf is null, this);
            return buf;
        }
    }

    internal bool IsReadStreamValid(int expectedVersion) =>
        !Volatile.Read(ref _disposed) && Volatile.Read(ref _buffer) is not null && Volatile.Read(ref _version) == expectedVersion;

    internal void ValidateReadStreamVersion(int expectedVersion)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) || Volatile.Read(ref _buffer) is null, this);
        if (Volatile.Read(ref _version) != expectedVersion)
            ThrowHelper.ThrowInvalidOperationException("The underlying XmlPooledBufferWriter was reset after this read stream was created.");
    }

    internal int ReadIntoSpan(int position, int expectedVersion, Span<byte> destination)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            if (_version != expectedVersion)
                ThrowHelper.ThrowInvalidOperationException("The underlying XmlPooledBufferWriter was reset after this read stream was created.");
            int available = _written - position;
            if (available <= 0 || destination.IsEmpty)
                return 0;
            int toCopy = Math.Min(available, destination.Length);
            _buffer.AsSpan(position, toCopy).CopyTo(destination);
            return toCopy;
        }
    }

    internal int ReadByteAt(int position, int expectedVersion)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            if (_version != expectedVersion)
                ThrowHelper.ThrowInvalidOperationException("The underlying XmlPooledBufferWriter was reset after this read stream was created.");
            if (position >= _written)
                return -1;
            return _buffer[position];
        }
    }

    internal int CopyToStream(Stream destination, int position, int expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(destination);
        byte[] buf;
        int available;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            if (_version != expectedVersion)
                ThrowHelper.ThrowInvalidOperationException("The underlying XmlPooledBufferWriter was reset after this read stream was created.");
            available = _written - position;
            if (available <= 0)
                return 0;
            buf = _buffer;
            _activeReaders++;
        }

        try
        {
            destination.Write(buf.AsSpan(position, available));
            return available;
        }
        finally
        {
            ReleaseActiveReader();
        }
    }

    /// <summary>
    /// Leases direct, zero-copy access to the currently written pooled bytes without allocating an intermediate copy.
    /// Disposing the returned <see cref="IMemoryOwner{T}"/> releases the read lease; if this writer grows or is disposed
    /// while a lease is active, zeroing and pool return of the leased buffer are deferred until the last lease is disposed.
    /// </summary>
    public IMemoryOwner<byte> LeaseWrittenMemory()
    {
        lock (_sync)
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(_disposed || buf is null, this);
            int len = _written;
            if (len == 0)
                return EmptyMemoryOwner.Instance;
            _activeReaders++;
            return new WrittenMemoryLease(this, buf, len);
        }
    }

    /// <summary>
    /// Asynchronously writes all currently written bytes directly to <paramref name="destination"/>
    /// without allocating an intermediate array copy.
    /// </summary>
    public ValueTask WriteToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);

        byte[] buf;
        int len;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            len = _written;
            if (len == 0)
                return ValueTask.CompletedTask;
            buf = _buffer;
            _activeReaders++;
        }

        return WriteLeasedValueTaskAsync(destination, buf, 0, len, cancellationToken);
    }

    private async ValueTask WriteLeasedValueTaskAsync(Stream destination, byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        try
        {
            await destination.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseActiveReader();
        }
    }

    internal Task WriteToAsync(Stream destination, int offset, int count, int expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        byte[] buf;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
            if (_version != expectedVersion)
                ThrowHelper.ThrowInvalidOperationException("The underlying XmlPooledBufferWriter was reset after this read stream was created.");
            if ((uint)offset > (uint)_written || (uint)count > (uint)(_written - offset))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
            if (count == 0)
                return Task.CompletedTask;
            buf = _buffer;
            _activeReaders++;
        }

        return WriteLeasedAsync(destination, buf, offset, count, cancellationToken);
    }

    private async Task WriteLeasedAsync(Stream destination, byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        try
        {
            await destination.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseActiveReader();
        }
    }

    private void ReleaseActiveReader()
    {
        List<byte[]>? toReturn = null;
        lock (_sync)
        {
            _activeReaders--;
            if (_activeReaders == 0 && _deferredReturns is not null)
            {
                toReturn = _deferredReturns;
                _deferredReturns = null;
            }
        }
        ReturnDeferred(null, toReturn);
    }

    private void ReturnDeferred(byte[]? single, List<byte[]>? many)
    {
        if (single is not null)
            ZeroingArrayPool.Return(single, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        if (many is not null)
        {
            for (int i = 0; i < many.Count; i++)
                ZeroingArrayPool.Return(many[i], _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }
    }

    /// <inheritdoc />
    public void Advance(int count)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (count < 0 || count > Math.Min(buf.Length, _maxBytes) - _written)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
        _written += count;
        if (_written > _highWaterMark)
            _highWaterMark = _written;
    }

    /// <summary>
    /// Records additional scratch bytes written past <see cref="WrittenCount"/> (for example, SIMD compaction tails)
    /// so they are guaranteed to be zeroed on buffer growth, <see cref="Reset"/>, and <see cref="Dispose"/> when
    /// <see cref="ZeroBuffersOnDispose"/> is <see langword="true"/>.
    /// </summary>
    public void RecordScratchExtent(int scratchBytesAfterWritten)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(scratchBytesAfterWritten);
        int extent = (int)Math.Min((long)_written + scratchBytesAfterWritten, buf.Length);
        if (extent > _highWaterMark)
            _highWaterMark = extent;
    }

    /// <summary>
    /// Resets the write cursor to zero while retaining the pooled backing buffer for reuse.
    /// When <see cref="ZeroBuffersOnDispose"/> is <see langword="true"/>, zeroes all written and recorded scratch bytes first.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(_disposed || buf is null, this);
            if (_activeReaders > 0)
                ThrowHelper.ThrowInvalidOperationException("Cannot reset XmlPooledBufferWriter while an active read operation is in progress.");
            if (_zeroBuffersOnDispose)
            {
                int clearLen = Math.Min(_highWaterMark, buf.Length);
                if (clearLen > 0)
                    ZeroMemory(buf.AsSpan(0, clearLen));
            }
            _written = 0;
            _highWaterMark = 0;
            Volatile.Write(ref _maxBytesExceeded, false);
            _version++;
        }
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        byte[] buf = _buffer!;
        int available = Math.Min(buf.Length, _maxBytes) - _written;
        if (_zeroBuffersOnDispose)
        {
            int exposedEnd = _written + available;
            if (exposedEnd > _highWaterMark)
                _highWaterMark = exposedEnd;
        }
        return buf.AsMemory(_written, available);
    }

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        byte[] buf = _buffer!;
        int available = Math.Min(buf.Length, _maxBytes) - _written;
        if (_zeroBuffersOnDispose)
        {
            int exposedEnd = _written + available;
            if (exposedEnd > _highWaterMark)
                _highWaterMark = exposedEnd;
        }
        return buf.AsSpan(_written, available);
    }

    /// <summary>
    /// Reads <paramref name="stream"/> into this writer up to <see cref="MaxBytes"/>.
    /// Returns <see langword="false"/> if the stream exceeds <see cref="MaxBytes"/> (resetting the writer and zeroing buffers when <see cref="ZeroBuffersOnDispose"/> is enabled).
    /// </summary>
    public bool TryReadFrom(Stream stream)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            ThrowHelper.ThrowArgumentException("Stream must be readable.", nameof(stream));

        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > (long)_maxBytes - _written)
            {
                Reset();
                MarkMaxBytesExceeded();
                return false;
            }
        }

        while (_written < _maxBytes)
        {
            int budget = _maxBytes - _written;
            int request = Math.Min(budget, 4096);
            Span<byte> dest = GetSpan(request);
            int toRead = Math.Min(dest.Length, budget);
            if (_zeroBuffersOnDispose)
                RecordScratchExtent(toRead);
            int read = stream.Read(dest[..toRead]);
            if (read == 0)
                return true;
            Advance(read);
        }

        byte probeByte = 0;
        Span<byte> probe = new(ref probeByte);
        int extra = stream.Read(probe);
        if (_zeroBuffersOnDispose)
            ZeroMemory(probe);
        if (extra == 0)
            return true;

        Reset();
        MarkMaxBytesExceeded();
        return false;
    }

    /// <summary>Asynchronously reads <paramref name="stream"/> into this writer up to <see cref="MaxBytes"/>, returning <see langword="false"/> if exceeded.</summary>
    public async ValueTask<bool> TryReadFromAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            ThrowHelper.ThrowArgumentException("Stream must be readable.", nameof(stream));
        cancellationToken.ThrowIfCancellationRequested();

        if (stream.CanSeek)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > (long)_maxBytes - _written)
            {
                Reset();
                MarkMaxBytesExceeded();
                return false;
            }
        }

        while (_written < _maxBytes)
        {
            int budget = _maxBytes - _written;
            int request = Math.Min(budget, 4096);
            Memory<byte> dest = GetMemory(request);
            int toRead = Math.Min(dest.Length, budget);
            if (_zeroBuffersOnDispose)
                RecordScratchExtent(toRead);
            int read = await stream.ReadAsync(dest[..toRead], cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return true;
            Advance(read);
        }

        byte[] probe = _pool.Rent(1);
        try
        {
            int extra = await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (extra == 0)
                return true;
            Reset();
            MarkMaxBytesExceeded();
            return false;
        }
        finally
        {
            ZeroingArrayPool.Return(probe, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }
    }

    /// <summary>Asynchronously reads <paramref name="reader"/> into this writer up to <see cref="MaxBytes"/>, returning <see langword="false"/> if exceeded.</summary>
    public async ValueTask<bool> TryReadFromAsync(PipeReader reader, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        ArgumentNullException.ThrowIfNull(reader);
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            ReadOnlySequence<byte> buffer = result.Buffer;
            bool advanced = false;
            try
            {
                if (result.IsCanceled)
                {
                    reader.AdvanceTo(buffer.Start);
                    advanced = true;
                    ThrowHelper.ThrowOperationCanceledException(cancellationToken);
                }

                if (buffer.Length > (long)_maxBytes - _written)
                {
                    reader.AdvanceTo(buffer.End);
                    advanced = true;
                    Reset();
                    MarkMaxBytesExceeded();
                    return false;
                }

                int len = (int)buffer.Length;
                if (len > 0)
                {
                    Span<byte> dest = GetSpan(len);
                    buffer.CopyTo(dest);
                    Advance(len);
                }

                reader.AdvanceTo(buffer.End);
                advanced = true;
            }
            finally
            {
                if (!advanced)
                    reader.AdvanceTo(buffer.Start);
            }

            if (result.IsCompleted)
                return true;
        }
    }

    /// <summary>Copies the written bytes into a newly allocated array (or <see cref="Array.Empty{T}"/> when empty).</summary>
    public byte[] ToArray()
    {
        ReadOnlySpan<byte> span = WrittenSpan;
        return span.IsEmpty ? [] : span.ToArray();
    }

    /// <summary>
    /// Returns a writable, non-seekable <see cref="Stream"/> view over this writer that enforces <see cref="MaxBytes"/>
    /// incrementally and preserves <see cref="ZeroBuffersOnDispose"/>.
    /// </summary>
    public Stream AsWriteStream(bool leaveOpen = true)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        return new PooledBufferWriteStream(this, leaveOpen);
    }

    /// <summary>
    /// Returns a read-only, seekable <see cref="Stream"/> view over the bytes written so far.
    /// Reads dynamically from this writer so premature disposal fails cleanly with <see cref="ObjectDisposedException"/>.
    /// </summary>
    public Stream AsReadStream(bool leaveOpen = true)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        return new PooledBufferReadStream(this, leaveOpen);
    }

    private sealed class PooledBufferWriteStream(XmlPooledBufferWriter owner, bool leaveOpen) : Stream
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
                return owner.WrittenCount;
            }
        }
        public override long Position
        {
            get => Length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _ = owner.WrittenCount;
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _ = owner.WrittenCount;
            return cancellationToken.IsCancellationRequested
                ? Task.FromCanceled(cancellationToken)
                : Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int written = owner.WrittenCount;
            if (buffer.IsEmpty)
                return;
            if ((long)written + buffer.Length > owner.MaxBytes)
                owner.ThrowMaxBytesExceeded();
            buffer.CopyTo(owner.GetSpan(buffer.Length));
            owner.Advance(buffer.Length);
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int written = owner.WrittenCount;
            if ((long)written + 1 > owner.MaxBytes)
                owner.ThrowMaxBytesExceeded();
            owner.GetSpan(1)[0] = value;
            owner.Advance(1);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled(cancellationToken);
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ValidateBufferArguments(buffer, offset, count);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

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

        public override ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    owner.Dispose();
            }
            return base.DisposeAsync();
        }
    }

    private sealed class PooledBufferReadStream(XmlPooledBufferWriter owner, bool leaveOpen) : Stream
    {
        private readonly int _version = owner.Version;
        private int _position;
        private bool _disposed;

        private void EnsureValid()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            owner.ValidateReadStreamVersion(_version);
        }

        public override bool CanRead => !_disposed && owner.IsReadStreamValid(_version);
        public override bool CanSeek => !_disposed && owner.IsReadStreamValid(_version);
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                EnsureValid();
                return owner.WrittenCount;
            }
        }
        public override long Position
        {
            get
            {
                EnsureValid();
                _ = owner.WrittenCount;
                return _position;
            }
            set
            {
                EnsureValid();
                int length = owner.WrittenCount;
                if (value < 0 || value > length)
                    ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
                _position = (int)value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            EnsureValid();
            int copied = owner.ReadIntoSpan(_position, _version, buffer);
            _position += copied;
            return copied;
        }

        public override int ReadByte()
        {
            EnsureValid();
            int b = owner.ReadByteAt(_position, _version);
            if (b >= 0)
                _position++;
            return b;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureValid();
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void CopyTo(Stream destination, int bufferSize)
        {
            EnsureValid();
            ArgumentNullException.ThrowIfNull(destination);
            _position += owner.CopyToStream(destination, _position, _version);
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            EnsureValid();
            ArgumentNullException.ThrowIfNull(destination);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            int available = owner.WrittenCount - _position;
            if (available <= 0)
                return Task.CompletedTask;
            int start = _position;
            _position += available;
            return owner.WriteToAsync(destination, start, available, _version, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            EnsureValid();
            int length = owner.WrittenCount;
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0 || target > length)
                throw new IOException("Attempted to seek outside the buffered stream bounds.");
            _position = (int)target;
            return _position;
        }

        public override void Flush() => EnsureValid();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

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

        public override ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!leaveOpen)
                    owner.Dispose();
            }
            return base.DisposeAsync();
        }
    }

    private void MarkMaxBytesExceeded() => Volatile.Write(ref _maxBytesExceeded, true);

    private void ThrowMaxBytesExceeded()
    {
        MarkMaxBytesExceeded();
        throw new XmlProcessingException("Pooled buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);
    }

    private void EnsureCapacity(int sizeHint)
    {
        byte[]? current = _buffer;
        ObjectDisposedException.ThrowIf(_disposed || current is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        int needed = Math.Max(sizeHint, 1);
        long minRequired = (long)_written + needed;
        if (minRequired > _maxBytes)
            ThrowMaxBytesExceeded();

        if (current.Length - _written >= needed)
            return;

        if (minRequired > Array.MaxLength)
            ThrowHelper.ThrowInvalidOperationException("Pooled buffer writer capacity exceeded maximum array length.");

        int maxAlloc = Math.Min(_maxBytes, Array.MaxLength);
        int nextSize = (int)Math.Min(Math.Max((long)current.Length * 2, minRequired), maxAlloc);
        byte[] grown = _pool.Rent(nextSize);
        byte[]? toReturnImmediately = null;
        bool adopted = false;
        try
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed || _buffer is null, this);
                byte[] live = _buffer;
                live.AsSpan(0, _written).CopyTo(grown);
                _buffer = grown;
                _highWaterMark = _written;
                adopted = true;
                if (_activeReaders > 0)
                    (_deferredReturns ??= []).Add(live);
                else
                    toReturnImmediately = live;
            }
        }
        finally
        {
            if (!adopted)
                ZeroingArrayPool.Return(grown, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }

        if (toReturnImmediately is not null)
            ZeroingArrayPool.Return(toReturnImmediately, _pool, zeroBuffersOnDispose: _zeroBuffersOnDispose);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        byte[]? toReturn = null;
        List<byte[]>? deferredToReturn = null;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _version++;
            _written = 0;
            _highWaterMark = 0;
            if (_buffer is { } buf)
            {
                _buffer = null;
                if (_activeReaders == 0)
                {
                    toReturn = buf;
                    deferredToReturn = _deferredReturns;
                    _deferredReturns = null;
                }
                else
                {
                    (_deferredReturns ??= []).Add(buf);
                }
            }
        }
        ReturnDeferred(toReturn, deferredToReturn);
    }

    internal static void ZeroMemory(Span<byte> buffer) => CryptographicOperations.ZeroMemory(buffer);

    private sealed class EmptyMemoryOwner : IMemoryOwner<byte>
    {
        internal static EmptyMemoryOwner Instance { get; } = new();

        // Array.Empty<byte>().AsMemory() ensures MemoryMarshal.TryGetArray always yields a non-null ArraySegment<byte>.Array.
        public Memory<byte> Memory => Array.Empty<byte>().AsMemory();

        public void Dispose()
        {
        }
    }

    private sealed class WrittenMemoryLease(XmlPooledBufferWriter owner, byte[] buffer, int length) : IMemoryOwner<byte>
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Lease borrows the parent XmlPooledBufferWriter and only releases its active-reader count on Dispose.")]
        private XmlPooledBufferWriter? _owner = owner;
        private byte[]? _buffer = buffer;
        private readonly int _length = length;

        public Memory<byte> Memory =>
            Volatile.Read(ref _buffer) is { } buf
                ? buf.AsMemory(0, _length)
                : throw new ObjectDisposedException(nameof(WrittenMemoryLease));

        public void Dispose()
        {
            XmlPooledBufferWriter? leasedOwner = Interlocked.Exchange(ref _owner, null);
            Volatile.Write(ref _buffer, null);
            leasedOwner?.ReleaseActiveReader();
        }
    }
}
