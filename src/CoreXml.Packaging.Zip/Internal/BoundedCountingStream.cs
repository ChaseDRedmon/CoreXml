using System.Globalization;

namespace CoreXml.Packaging.Zip;

internal sealed class PackageByteBudget(long maxTotalBytes)
{
    private long _totalBytesRead;
    public long MaxTotalBytes { get; } = maxTotalBytes;
    public long TotalBytesRead => Interlocked.Read(ref _totalBytesRead);

    public void AddAndCheck(long bytes, string entryPath)
    {
        long next = Interlocked.Add(ref _totalBytesRead, bytes);
        if (next > MaxTotalBytes)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.MaxTotalBytesExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Aggregate decompressed bytes ({next}) exceeded MaxTotalBytes ({MaxTotalBytes})."),
                entryPath);
        }
    }
}

/// <summary>Reads a bounded slice from a seekable archive stream while tracking actual compressed bytes consumed.</summary>
internal sealed class CountingSliceStream : Stream
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Borrowed archive Stream owned by XmlZipPackageReader; CountingSliceStream leaves _source open.")]
    private readonly Stream _source;
    private readonly long _startOffset;
    private readonly long _length;
    private readonly object _seekLock;
    private long _position;

    public CountingSliceStream(Stream source, long startOffset, long length, object seekLock)
    {
        _source = source;
        _startOffset = startOffset;
        _length = length;
        _seekLock = seekLock;
    }

    public long CompressedBytesRead => Interlocked.Read(ref _position);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long remaining = _length - _position;
        if (remaining <= 0)
            return 0;

        int toRead = (int)Math.Min(buffer.Length, remaining);
        int read;
        lock (_seekLock)
        {
            _source.Position = _startOffset + _position;
            read = _source.Read(buffer[..toRead]);
        }
        _position += read;
        return read;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(buffer.AsSpan(offset, count)));
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Enforces exact runtime per-entry bytes, aggregate total bytes, and compression ratio caps during decompression.</summary>
internal sealed class BoundedCountingStream : Stream
{
    private const long RatioEnforcementFloorBytes = 4096;

    private readonly Stream _inner;
    private readonly CountingSliceStream _compressedSlice;
    private readonly PackageByteBudget _budget;
    private readonly XmlZipPackageLimits _limits;
    private readonly long _maxEntryBytes;
    private readonly string _entryPath;
    private readonly bool _isCompressed;
    private long _entryBytesRead;
    private bool _disposed;

    public BoundedCountingStream(
        Stream inner,
        CountingSliceStream compressedSlice,
        PackageByteBudget budget,
        XmlZipPackageLimits limits,
        string entryPath,
        bool isCompressed,
        long? maxEntryBytes = null)
    {
        _inner = inner;
        _compressedSlice = compressedSlice;
        _budget = budget;
        _limits = limits;
        _maxEntryBytes = maxEntryBytes.HasValue
            ? Math.Min(limits.MaxEntryBytes, maxEntryBytes.Value)
            : limits.MaxEntryBytes;
        _entryPath = entryPath;
        _isCompressed = isCompressed;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _entryBytesRead;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int read;
        try
        {
            read = _inner.Read(buffer);
        }
        catch (InvalidDataException ex)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidArchive,
                $"Entry '{_entryPath}' contains corrupt compressed data.",
                _entryPath,
                ex);
        }
        if (read > 0)
        {
            AccountAndValidate(read);
        }
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int read;
        try
        {
            read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidArchive,
                $"Entry '{_entryPath}' contains corrupt compressed data.",
                _entryPath,
                ex);
        }
        if (read > 0)
        {
            AccountAndValidate(read);
        }
        return read;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int read;
        try
        {
            read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.InvalidArchive,
                $"Entry '{_entryPath}' contains corrupt compressed data.",
                _entryPath,
                ex);
        }
        if (read > 0)
        {
            AccountAndValidate(read);
        }
        return read;
    }

    private void AccountAndValidate(int read)
    {
        long nextEntry = _entryBytesRead + read;
        if (nextEntry > _maxEntryBytes)
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.MaxEntryBytesExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Entry '{_entryPath}' exceeded MaxEntryBytes ({_maxEntryBytes}) while reading."),
                _entryPath);
        }

        _entryBytesRead = nextEntry;
        _budget.AddAndCheck(read, _entryPath);

        if (_isCompressed)
        {
            long compressedRead = _compressedSlice.CompressedBytesRead;
            if (compressedRead == 0)
            {
                throw new XmlZipPackageException(
                    XmlZipPackageFailureKind.CompressionRatioExceeded,
                    $"Compressed entry '{_entryPath}' produced bytes from a zero-length compressed payload.",
                    _entryPath);
            }

            if (_entryBytesRead >= RatioEnforcementFloorBytes)
            {
                double ratio = (double)_entryBytesRead / compressedRead;
                if (ratio > _limits.MaxCompressionRatio)
                {
                    throw new XmlZipPackageException(
                        XmlZipPackageFailureKind.CompressionRatioExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"Entry '{_entryPath}' exceeded MaxCompressionRatio ({_limits.MaxCompressionRatio:F2}) while reading (observed {ratio:F2})."),
                        _entryPath);
                }
            }
        }
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            try
            {
                _inner.Dispose();
            }
            finally
            {
                if (!ReferenceEquals(_inner, _compressedSlice))
                    _compressedSlice.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
