using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CoreXml;

/// <summary>
/// A reusable pooled <see cref="IBufferWriter{T}"/> backed by <see cref="ArrayPool{T}.Shared"/> with
/// optional zeroing of all written and recorded scratch extents on buffer growth, <see cref="Reset"/>,
/// and <see cref="Dispose"/> (delegating to <see cref="CryptographicOperations.ZeroMemory"/>).
/// </summary>
public sealed class XmlPooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    private readonly bool _zeroBuffersOnDispose;
    private readonly int _maxBytes;
    private byte[]? _buffer;
    private int _written;
    private int _highWaterMark;

    /// <summary>
    /// Initializes a new <see cref="XmlPooledBufferWriter"/> with at least <paramref name="initialCapacity"/> bytes rented from <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="initialCapacity">Requested minimum initial buffer capacity in bytes (floored at 256).</param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, zeroes all written and scratch-recorded bytes with a non-elidable clear
    /// before returning buffers to <see cref="ArrayPool{T}.Shared"/> on growth, <see cref="Reset"/>, and <see cref="Dispose"/>. Defaults to <see langword="true"/>.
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
    /// When <see langword="true"/>, zeroes all written and scratch-recorded bytes with a non-elidable clear
    /// before returning buffers to <see cref="ArrayPool{T}.Shared"/> on growth, <see cref="Reset"/>, and <see cref="Dispose"/>.
    /// </param>
    /// <param name="maxBytes">Hard maximum byte capacity permitted for this writer.</param>
    public XmlPooledBufferWriter(int initialCapacity, bool zeroBuffersOnDispose, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _maxBytes = maxBytes;
        int rentSize = Math.Min(Math.Max(initialCapacity, Math.Min(256, maxBytes)), maxBytes);
        _buffer = ArrayPool<byte>.Shared.Rent(rentSize);
    }

    /// <summary>Gets whether written and scratch extents are cryptographically zeroed on growth, reset, and disposal.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

    /// <summary>Gets the configured maximum byte capacity (defaults to <see cref="int.MaxValue"/>).</summary>
    public int MaxBytes => _maxBytes;

    /// <summary>Gets the number of bytes written to the buffer so far.</summary>
    public int WrittenCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _written;
        }
    }

    /// <summary>Gets a read-only span over the bytes written so far.</summary>
    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(buf is null, this);
            return buf.AsSpan(0, _written);
        }
    }

    /// <summary>Gets a read-only memory slice over the bytes written so far.</summary>
    public ReadOnlyMemory<byte> WrittenMemory
    {
        get
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(buf is null, this);
            return buf.AsMemory(0, _written);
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
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (_zeroBuffersOnDispose)
        {
            int clearLen = Math.Min(_highWaterMark, buf.Length);
            if (clearLen > 0)
                ZeroMemory(buf.AsSpan(0, clearLen));
        }
        _written = 0;
        _highWaterMark = 0;
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        byte[] buf = _buffer!;
        return buf.AsMemory(_written, Math.Min(buf.Length, _maxBytes) - _written);
    }

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        byte[] buf = _buffer!;
        return buf.AsSpan(_written, Math.Min(buf.Length, _maxBytes) - _written);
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
        Span<byte> probe = new Span<byte>(ref probeByte);
        int extra = stream.Read(probe);
        if (_zeroBuffersOnDispose)
            ZeroMemory(probe);
        if (extra == 0)
            return true;

        Reset();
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

        byte[] probe = ArrayPool<byte>.Shared.Rent(1);
        try
        {
            int extra = await stream.ReadAsync(probe.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (extra == 0)
                return true;
            Reset();
            return false;
        }
        finally
        {
            if (_zeroBuffersOnDispose)
                ZeroMemory(probe.AsSpan(0, 1));
            ArrayPool<byte>.Shared.Return(probe, clearArray: _zeroBuffersOnDispose);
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
                throw new XmlProcessingException("Pooled buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);
            buffer.CopyTo(owner.GetSpan(buffer.Length));
            owner.Advance(buffer.Length);
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int written = owner.WrittenCount;
            if ((long)written + 1 > owner.MaxBytes)
                throw new XmlProcessingException("Pooled buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);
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
        private int _position;
        private bool _disposed;

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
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
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _ = owner.WrittenCount;
                return _position;
            }
            set
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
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
            ObjectDisposedException.ThrowIf(_disposed, this);
            ReadOnlySpan<byte> written = owner.WrittenSpan;
            int available = written.Length - _position;
            if (available <= 0 || buffer.IsEmpty)
                return 0;
            int toCopy = Math.Min(available, buffer.Length);
            written.Slice(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }

        public override int ReadByte()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ReadOnlySpan<byte> written = owner.WrittenSpan;
            if (_position >= written.Length)
                return -1;
            return written[_position++];
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void CopyTo(Stream destination, int bufferSize)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(destination);
            ReadOnlySpan<byte> written = owner.WrittenSpan;
            int available = written.Length - _position;
            if (available <= 0)
                return;
            destination.Write(written.Slice(_position, available));
            _position += available;
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(destination);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            ReadOnlyMemory<byte> written = owner.WrittenMemory;
            int available = written.Length - _position;
            if (available <= 0)
                return Task.CompletedTask;
            int start = _position;
            _position += available;
            return destination.WriteAsync(written.Slice(start, available), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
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

        public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);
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

    private void EnsureCapacity(int sizeHint)
    {
        byte[]? current = _buffer;
        ObjectDisposedException.ThrowIf(current is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        int needed = Math.Max(sizeHint, 1);
        long minRequired = (long)_written + needed;
        if (minRequired > _maxBytes)
            throw new XmlProcessingException("Pooled buffer writer capacity exceeded configured maximum byte limit.", XmlProcessingFailureKind.MaxSizeExceeded);

        if (current.Length - _written >= needed)
            return;

        if (minRequired > Array.MaxLength)
            ThrowHelper.ThrowInvalidOperationException("Pooled buffer writer capacity exceeded maximum array length.");

        int maxAlloc = Math.Min(_maxBytes, Array.MaxLength);
        int nextSize = (int)Math.Min(Math.Max((long)current.Length * 2, minRequired), maxAlloc);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
        current.AsSpan(0, _written).CopyTo(grown);
        if (_zeroBuffersOnDispose)
            ZeroMemory(current.AsSpan(0, Math.Min(_highWaterMark, current.Length)));
        ArrayPool<byte>.Shared.Return(current, clearArray: _zeroBuffersOnDispose);
        _buffer = grown;
        _highWaterMark = _written;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        byte[]? buf = _buffer;
        if (buf is not null)
        {
            _buffer = null;
            if (_zeroBuffersOnDispose)
                ZeroMemory(buf.AsSpan(0, Math.Min(_highWaterMark, buf.Length)));
            ArrayPool<byte>.Shared.Return(buf, clearArray: _zeroBuffersOnDispose);
            _written = 0;
            _highWaterMark = 0;
        }
    }

    internal static void ZeroMemory(Span<byte> buffer) => CryptographicOperations.ZeroMemory(buffer);
}
