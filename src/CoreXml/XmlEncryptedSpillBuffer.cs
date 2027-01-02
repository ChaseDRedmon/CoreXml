using System.Buffers;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// Bounded binary storage that holds small payloads in pooled memory (zeroed on disposal) and
/// automatically spills payloads exceeding <see cref="InMemoryThresholdBytes"/> into an ephemeral
/// AES-256-GCM encrypted temporary file that is cryptographically erased, zero-overwritten, and
/// deleted on disposal.
/// </summary>
public sealed class XmlEncryptedSpillBuffer : IDisposable, IAsyncDisposable
{
    private const int CopyBufferSize = 64 * 1024;
    private static readonly SearchValues<char> s_invalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly ArrayPool<byte> _pool;
    private readonly int _inMemoryThresholdBytes;
    private readonly long _maxBytes;
    private readonly string? _stagingDirectory;
    private readonly string _filePrefix;
    private readonly bool _zeroBuffersOnDispose;
    private XmlPooledBufferWriter? _memory;
    private XmlEncryptedTempFile? _spill;
    private long _length;
    private bool _writeCompleted;
    private bool _disposed;

    /// <summary>Initializes a new <see cref="XmlEncryptedSpillBuffer"/> backed by <see cref="ArrayPool{T}.Shared"/>.</summary>
    /// <param name="inMemoryThresholdBytes">
    /// Maximum number of bytes retained in pooled memory before spilling to an encrypted temporary file.
    /// Set to <c>0</c> to spill on the first non-empty write; set equal to <paramref name="maxBytes"/> to stay strictly in memory.
    /// </param>
    /// <param name="maxBytes">Hard maximum total byte length permitted for this buffer.</param>
    /// <param name="stagingDirectory">Optional confined staging directory for encrypted spill files; defaults to <see cref="Path.GetTempPath"/>.</param>
    /// <param name="filePrefix">Filename prefix used when creating encrypted spill files.</param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/> (default), zeroes pooled in-memory buffers on spill and disposal.
    /// </param>
    public XmlEncryptedSpillBuffer(
        int inMemoryThresholdBytes = 1024 * 1024,
        long maxBytes = long.MaxValue,
        string? stagingDirectory = null,
        string filePrefix = "corexml-spill",
        bool zeroBuffersOnDispose = true)
        : this(ArrayPool<byte>.Shared, inMemoryThresholdBytes, maxBytes, stagingDirectory, filePrefix, zeroBuffersOnDispose)
    {
    }

    internal XmlEncryptedSpillBuffer(
        ArrayPool<byte> pool,
        int inMemoryThresholdBytes,
        long maxBytes,
        string? stagingDirectory,
        string filePrefix,
        bool zeroBuffersOnDispose)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentOutOfRangeException.ThrowIfNegative(inMemoryThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePrefix);
        if (filePrefix is "." or ".." ||
            filePrefix.AsSpan().ContainsAny(s_invalidFileNameChars) ||
            filePrefix.Contains('/', StringComparison.Ordinal) ||
            filePrefix.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("File prefix must be a valid filename segment without path separators.", nameof(filePrefix));
        }

        _pool = pool;
        _inMemoryThresholdBytes = inMemoryThresholdBytes;
        _maxBytes = maxBytes;
        _stagingDirectory = stagingDirectory;
        _filePrefix = filePrefix;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
    }

    /// <summary>Gets the total number of payload bytes written so far.</summary>
    public long Length => _length;

    /// <summary>Gets the configured in-memory byte threshold before encrypted disk spill occurs.</summary>
    public int InMemoryThresholdBytes => _inMemoryThresholdBytes;

    /// <summary>Gets the configured maximum total byte limit permitted for this buffer.</summary>
    public long MaxBytes => _maxBytes;

    /// <summary>Gets whether this buffer has spilled to an encrypted temporary file on disk.</summary>
    public bool IsSpilledToDisk => _spill is not null;

    /// <summary>Gets whether writing has been sealed via <see cref="CompleteWriting"/>, <see cref="CompleteWritingAsync"/>, or reading.</summary>
    public bool IsWriteCompleted => _writeCompleted;

    /// <summary>Gets whether pooled in-memory buffers are zeroed on spill and disposal.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

    /// <summary>Gets the number of payload bytes currently retained in managed memory (<c>0</c> once spilled to disk).</summary>
    public long RetainedMemoryBytes => _spill is null ? _length : 0;

    /// <summary>Gets the number of plaintext payload bytes currently staged in an encrypted file on disk (<c>0</c> while in memory).</summary>
    public long DiskStagingBytes => _spill is not null ? _length : 0;

    /// <summary>Gets the filesystem path of the active encrypted spill file, or <see langword="null"/> when in memory or disposed.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public string? SpillFilePath => _spill?.FilePath;

    internal XmlEncryptedTempFile? SpillFileForTesting => _spill;

    /// <summary>Appends <paramref name="data"/> to the buffer synchronously, spilling to an encrypted temporary file if needed.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        EnsureWritable();
        if (data.IsEmpty)
            return;

        if (data.Length > _maxBytes - _length)
            ThrowMaxBytesExceeded();

        if (_spill is not null)
        {
            _spill.Write(data);
            _length += data.Length;
            return;
        }

        if (data.Length > _inMemoryThresholdBytes - _length)
        {
            SpillToDisk(data);
            return;
        }

        XmlPooledBufferWriter mem = EnsureMemoryBuffer();
        data.CopyTo(mem.GetSpan(data.Length));
        mem.Advance(data.Length);
        _length += data.Length;
    }

    /// <summary>Asynchronously appends <paramref name="data"/> to the buffer, spilling to an encrypted temporary file if needed.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        if (data.IsEmpty)
            return ValueTask.CompletedTask;

        if (data.Length > _maxBytes - _length)
            ThrowMaxBytesExceeded();

        if (_spill is not null)
            return WriteToSpillAsync(data, cancellationToken);

        if (data.Length > _inMemoryThresholdBytes - _length)
            return SpillToDiskAsync(data, cancellationToken);

        XmlPooledBufferWriter mem = EnsureMemoryBuffer();
        data.Span.CopyTo(mem.GetSpan(data.Length));
        mem.Advance(data.Length);
        _length += data.Length;
        return ValueTask.CompletedTask;
    }

    /// <summary>Returns a writable, non-seekable <see cref="Stream"/> adapter over this buffer.</summary>
    /// <param name="leaveOpen">When <see langword="true"/> (default), disposing the stream leaves this buffer open.</param>
    public Stream AsWriteStream(bool leaveOpen = true)
    {
        EnsureWritable();
        return new SpillBufferWriteStream(this, leaveOpen);
    }

    /// <summary>Flushes any trailing encrypted spill chunk and seals the buffer against further writes.</summary>
    public void CompleteWriting()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_writeCompleted)
            return;
        _spill?.CompleteWriting();
        _writeCompleted = true;
    }

    /// <summary>Asynchronously flushes any trailing encrypted spill chunk and seals the buffer against further writes.</summary>
    public async ValueTask CompleteWritingAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_writeCompleted)
            return;
        if (_spill is not null)
            await _spill.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
        _writeCompleted = true;
    }

    /// <summary>
    /// Attempts to obtain a contiguous read-only span over the written bytes when the buffer has not spilled to disk.
    /// </summary>
    public bool TryGetWrittenSpan(out ReadOnlySpan<byte> span)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            span = default;
            return false;
        }

        span = _memory is not null ? _memory.WrittenSpan : ReadOnlySpan<byte>.Empty;
        return true;
    }

    /// <summary>
    /// Attempts to lease zero-copy read access to the written bytes when the buffer has not spilled to disk.
    /// Disposing the returned lease releases the underlying pooled buffer reference.
    /// </summary>
    public bool TryLeaseWrittenMemory([NotNullWhen(true)] out IMemoryOwner<byte>? lease)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            lease = null;
            return false;
        }

        lease = _memory is not null && _length > 0
            ? _memory.LeaseWrittenMemory()
            : EmptyMemoryOwner.Instance;
        return true;
    }

    /// <summary>
    /// Leases zero-copy read access to the written bytes when in memory, throwing <see cref="InvalidOperationException"/>
    /// if the buffer has spilled to disk.
    /// </summary>
    public IMemoryOwner<byte> LeaseWrittenMemory()
    {
        if (!TryLeaseWrittenMemory(out IMemoryOwner<byte>? lease))
            throw new InvalidOperationException("Cannot lease contiguous memory because the buffer has spilled to disk.");
        return lease;
    }

    /// <summary>
    /// Seals writing (if not already completed) and opens a fresh seekable, read-only <see cref="Stream"/>
    /// positioned at byte 0. The returned stream retains a safe ref-counted lease over either the pooled
    /// in-memory buffer or the encrypted spill file so out-of-order disposal of this buffer remains safe.
    /// </summary>
    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            if (!_writeCompleted)
            {
                _spill.CompleteWriting();
                _writeCompleted = true;
            }
            return _spill.OpenReadStream();
        }

        _writeCompleted = true;
        if (_memory is null || _length == 0)
            return new MemoryStream([], writable: false);

        IMemoryOwner<byte> lease = _memory.LeaseWrittenMemory();
        try
        {
            return new LeasedMemoryReadStream(lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>Copies all written payload bytes synchronously into <paramref name="destination"/>.</summary>
    public void CopyTo(Stream destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(destination);
        if (_length == 0)
            return;

        if (_spill is not null)
        {
            if (!_writeCompleted)
            {
                _spill.CompleteWriting();
                _writeCompleted = true;
            }

            using Stream src = _spill.OpenReadStream();
            byte[] buf = _pool.Rent(CopyBufferSize);
            try
            {
                int read;
                while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    destination.Write(buf, 0, read);
            }
            finally
            {
                XmlZeroingArrayPool.Return(buf, _pool, _zeroBuffersOnDispose);
            }
            return;
        }

        destination.Write(_memory!.WrittenSpan);
    }

    /// <summary>Asynchronously copies all written payload bytes into <paramref name="destination"/>.</summary>
    public async ValueTask CopyToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (_length == 0)
            return;

        if (_spill is not null)
        {
            if (!_writeCompleted)
            {
                await _spill.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
                _writeCompleted = true;
            }

            await _spill.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _memory!.WriteToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies the complete payload into a newly allocated byte array.</summary>
    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_length == 0)
            return [];

        if (_spill is not null)
        {
            if (!_writeCompleted)
            {
                _spill.CompleteWriting();
                _writeCompleted = true;
            }
            return _spill.ToArray();
        }

        return _memory!.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        XmlPooledBufferWriter? mem = _memory;
        _memory = null;
        XmlEncryptedTempFile? spill = _spill;
        _spill = null;
        try
        {
            mem?.Dispose();
        }
        finally
        {
            spill?.Dispose();
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_writeCompleted)
            throw new InvalidOperationException("Cannot write to XmlEncryptedSpillBuffer after writing has completed.");
    }

    private XmlPooledBufferWriter EnsureMemoryBuffer()
    {
        if (_memory is null)
        {
            int memCap = (int)Math.Min(_inMemoryThresholdBytes, _maxBytes);
            int initialCap = Math.Min(memCap, 4096);
            _memory = new XmlPooledBufferWriter(_pool, initialCap, _zeroBuffersOnDispose, memCap);
        }
        return _memory;
    }

    private void SpillToDisk(ReadOnlySpan<byte> pending)
    {
        var spill = new XmlEncryptedTempFile(_filePrefix, _stagingDirectory, _pool);
        try
        {
            if (_memory is not null && _memory.WrittenCount > 0)
                spill.Write(_memory.WrittenSpan);

            if (!pending.IsEmpty)
                spill.Write(pending);

            _spill = spill;
            _length += pending.Length;
            XmlPooledBufferWriter? mem = _memory;
            _memory = null;
            mem?.Dispose();
        }
        catch
        {
            spill.Dispose();
            throw;
        }
    }

    private async ValueTask SpillToDiskAsync(ReadOnlyMemory<byte> pending, CancellationToken cancellationToken)
    {
        var spill = new XmlEncryptedTempFile(_filePrefix, _stagingDirectory, _pool);
        try
        {
            if (_memory is not null && _memory.WrittenCount > 0)
                await spill.WriteFromAsync(_memory, cancellationToken).ConfigureAwait(false);

            if (!pending.IsEmpty)
                await spill.WriteAsync(pending, cancellationToken).ConfigureAwait(false);

            _spill = spill;
            _length += pending.Length;
            XmlPooledBufferWriter? mem = _memory;
            _memory = null;
            mem?.Dispose();
        }
        catch
        {
            spill.Dispose();
            throw;
        }
    }

    private async ValueTask WriteToSpillAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        await _spill!.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        _length += data.Length;
    }

    [DoesNotReturn]
    private void ThrowMaxBytesExceeded() =>
        throw new XmlProcessingException(
            string.Create(CultureInfo.InvariantCulture, $"Spill buffer payload exceeds configured MaxBytes limit ({_maxBytes} bytes)."),
            XmlProcessingFailureKind.MaxSizeExceeded);

    private sealed class EmptyMemoryOwner : IMemoryOwner<byte>
    {
        internal static EmptyMemoryOwner Instance { get; } = new();
        public Memory<byte> Memory => Memory<byte>.Empty;
        public void Dispose() { }
    }

    private sealed class SpillBufferWriteStream(XmlEncryptedSpillBuffer owner, bool leaveOpen) : Stream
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
                return owner.Length;
            }
        }
        public override long Position
        {
            get => Length;
            set => throw new NotSupportedException();
        }

        public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return cancellationToken.IsCancellationRequested
                ? Task.FromCanceled(cancellationToken)
                : Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ValidateBufferArguments(buffer, offset, count);
            owner.Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            owner.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Span<byte> single = new(ref value);
            owner.Write(single);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return owner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ValidateBufferArguments(buffer, offset, count);
            return owner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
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

    private sealed class LeasedMemoryReadStream(IMemoryOwner<byte> lease) : Stream
    {
        private IMemoryOwner<byte>? _lease = lease;
        private readonly int _length = lease.Memory.Length;
        private int _position;
        private int _disposed;

        public override bool CanRead => Volatile.Read(ref _disposed) == 0;
        public override bool CanSeek => Volatile.Read(ref _disposed) == 0;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                return _position;
            }
            set
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (value < 0 || value > _length)
                    throw new ArgumentOutOfRangeException(nameof(value));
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
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            int available = _length - _position;
            if (available <= 0 || buffer.IsEmpty)
                return 0;
            int toCopy = Math.Min(available, buffer.Length);
            _lease!.Memory.Span.Slice(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }

        public override int ReadByte()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_position >= _length)
                return -1;
            return _lease!.Memory.Span[_position++];
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<int>(cancellationToken);
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void CopyTo(Stream destination, int bufferSize)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentNullException.ThrowIfNull(destination);
            int available = _length - _position;
            if (available <= 0)
                return;
            destination.Write(_lease!.Memory.Span.Slice(_position, available));
            _position = _length;
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentNullException.ThrowIfNull(destination);
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            int available = _length - _position;
            if (available <= 0)
                return Task.CompletedTask;
            int start = _position;
            _position = _length;
            return destination.WriteAsync(_lease!.Memory.Slice(start, available), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0 || target > _length)
                throw new IOException("Attempted to seek outside the buffered stream bounds.");
            _position = (int)target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                IMemoryOwner<byte>? current = _lease;
                _lease = null;
                current?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
