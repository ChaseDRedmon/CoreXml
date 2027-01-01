using CoreXml.Internal;

namespace CoreXml.As4;

/// <summary>Describes an outgoing AS4 SwA MIME attachment payload.</summary>
public sealed class As4AttachmentInput
{
    /// <summary>Gets the normalized MIME <c>Content-ID</c> (without angle brackets or <c>cid:</c> prefix).</summary>
    public string ContentId { get; }

    /// <summary>Gets the MIME <c>Content-Type</c> of the uncompressed payload (e.g., <c>application/xml</c> or <c>application/octet-stream</c>).</summary>
    public string ContentType { get; }

    /// <summary>Gets the in-memory uncompressed payload bytes, when supplied as memory.</summary>
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>Gets the readable uncompressed payload stream, when supplied as a stream.</summary>
    public Stream? PayloadStream { get; }

    /// <summary>Gets an optional per-attachment compression override (<see langword="null"/> inherits <see cref="As4PMode.CompressionEnabled"/>).</summary>
    public bool? Compress { get; }

    /// <summary>Gets optional additional <c>eb:PartProperties</c> entries.</summary>
    public IReadOnlyList<EbMs3Property>? AdditionalProperties { get; }

    /// <summary>Initializes an attachment input from in-memory bytes.</summary>
    public As4AttachmentInput(
        string contentId,
        string contentType,
        ReadOnlyMemory<byte> payload,
        bool? compress = null,
        IReadOnlyList<EbMs3Property>? additionalProperties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ContentId = contentId;
        ContentType = contentType;
        Payload = payload;
        Compress = compress;
        AdditionalProperties = additionalProperties;
    }

    /// <summary>Initializes an attachment input from a readable <see cref="Stream"/>.</summary>
    public As4AttachmentInput(
        string contentId,
        string contentType,
        Stream payloadStream,
        bool? compress = null,
        IReadOnlyList<EbMs3Property>? additionalProperties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(payloadStream);
        if (!payloadStream.CanRead)
            throw new ArgumentException("Attachment stream must be readable.", nameof(payloadStream));
        ContentId = contentId;
        ContentType = contentType;
        PayloadStream = payloadStream;
        Compress = compress;
        AdditionalProperties = additionalProperties;
    }
}

/// <summary>
/// Owned, disposable attachment payload exposed only after ALL AS4 signatures, digests, decryption,
/// decompression, and P-Mode checks succeed. Disposing releases pooled memory and deletes any spill file.
/// </summary>
public sealed class As4VerifiedAttachment : IDisposable, IAsyncDisposable
{
    private As4SpillBuffer? _storage;
    private bool _disposed;

    /// <summary>Gets the normalized MIME <c>Content-ID</c> (without angle brackets or <c>cid:</c> prefix).</summary>
    public string ContentId { get; }

    /// <summary>Gets the verified MIME <c>Content-Type</c> of the uncompressed payload.</summary>
    public string ContentType { get; }

    /// <summary>Gets the length in bytes of the uncompressed, verified payload.</summary>
    public long Length { get; }

    /// <summary>Gets whether the wire attachment was GZip-compressed.</summary>
    public bool WasCompressed { get; }

    /// <summary>Gets whether the wire attachment was encrypted.</summary>
    public bool WasEncrypted { get; }

    /// <summary>Gets whether this attachment spilled to a private temporary file on disk.</summary>
    public bool IsSpilledToDisk { get; }

    internal string? SpillFilePath { get; }

    internal As4VerifiedAttachment(
        string contentId,
        string contentType,
        As4SpillBuffer storage,
        bool wasCompressed,
        bool wasEncrypted)
    {
        ContentId = contentId;
        ContentType = contentType;
        _storage = storage;
        Length = storage.Length;
        WasCompressed = wasCompressed;
        WasEncrypted = wasEncrypted;
        IsSpilledToDisk = storage.IsSpilledToDisk;
        SpillFilePath = storage.SpillFilePath;
    }

    /// <summary>Opens a fresh read-only stream positioned at byte 0 over the verified attachment payload.</summary>
    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _storage!.OpenReadStream();
    }

    /// <summary>Copies the verified payload into a new byte array.</summary>
    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _storage!.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _storage?.Dispose();
        _storage = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        if (_storage is not null)
        {
            await _storage.DisposeAsync().ConfigureAwait(false);
            _storage = null;
        }
    }
}

/// <summary>
/// Bounded binary storage that holds small payloads in memory (zeroed on disposal) and spills
/// payloads exceeding <c>inMemoryThresholdBytes</c> to an ephemeral AES-256-GCM encrypted temp file
/// deleted (with zero-overwrite) on disposal.
/// </summary>
internal sealed class As4SpillBuffer : Stream, IAsyncDisposable
{
    private readonly int _inMemoryThreshold;
    private readonly long _maxBytes;
    private readonly As4FailureKind _limitKind;
    private readonly string _limitCode;
    private readonly string? _stagingDirectory;
    private XmlPooledBufferWriter? _memory;
    private XmlEncryptedTempFile? _spill;
    private Stream? _lazyReadStream;
    private int _memPos;
    private long _length;
    private bool _disposed;

    public bool IsSpilledToDisk => _spill is not null;
    public string? SpillFilePath => _spill?.FilePath;

    public As4SpillBuffer(
        int inMemoryThresholdBytes,
        long maxBytes,
        As4FailureKind limitKind = As4FailureKind.LimitExceeded,
        string limitCode = "AS4_LIMIT_ATTACHMENT_BYTES",
        string? stagingDirectory = null)
    {
        _inMemoryThreshold = inMemoryThresholdBytes;
        _maxBytes = maxBytes;
        _limitKind = limitKind;
        _limitCode = limitCode;
        _stagingDirectory = stagingDirectory;
        if (_inMemoryThreshold == 0)
            SpillToDisk([]);
        else
            _memory = new XmlPooledBufferWriter(Math.Min(_inMemoryThreshold, 4096), zeroBuffersOnDispose: true, maxBytes: _inMemoryThreshold);
    }

    public static As4SpillBuffer FromBytes(ReadOnlySpan<byte> data, int inMemoryThresholdBytes, long maxBytes, string? stagingDirectory = null)
    {
        var buffer = new As4SpillBuffer(inMemoryThresholdBytes, maxBytes, stagingDirectory: stagingDirectory);
        try
        {
            buffer.Write(data);
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    public override long Length => _length;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _spill is not null ? (_lazyReadStream?.Position ?? _spill.Length) : _memPos;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_spill is not null)
            {
                _lazyReadStream ??= _spill.OpenReadStream();
                _lazyReadStream.Position = value;
            }
            else
            {
                if (value < 0 || value > _memory!.WrittenCount)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _memPos = (int)value;
            }
        }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return;

        if (buffer.Length > _maxBytes - _length)
            throw As4Exception.Create(_limitKind, _limitCode);

        if (_spill is not null)
        {
            _spill.Write(buffer);
            _length += buffer.Length;
            return;
        }

        if (buffer.Length > _inMemoryThreshold - _length)
        {
            SpillToDisk(buffer);
            _length += buffer.Length;
            return;
        }

        buffer.CopyTo(_memory!.GetSpan(buffer.Length));
        _memory.Advance(buffer.Length);
        _length += buffer.Length;
        _memPos = _memory.WrittenCount;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        if (buffer.IsEmpty)
            return ValueTask.CompletedTask;

        if (buffer.Length > _maxBytes - _length)
            throw As4Exception.Create(_limitKind, _limitCode);

        if (_spill is not null)
            return WriteToSpillAsync(buffer, cancellationToken);

        if (buffer.Length > _inMemoryThreshold - _length)
            return SpillToDiskAsync(buffer, cancellationToken);

        buffer.Span.CopyTo(_memory!.GetSpan(buffer.Length));
        _memory.Advance(buffer.Length);
        _length += buffer.Length;
        _memPos = _memory.WrittenCount;
        return ValueTask.CompletedTask;
    }

    private async ValueTask WriteToSpillAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        await _spill!.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        _length += buffer.Length;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
            return _spill.OpenReadStream();

        return _memory!.AsReadStream(leaveOpen: true);
    }

    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            if (_length > int.MaxValue)
                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
            return _spill.ToArray();
        }

        return _memory!.ToArray();
    }

    public ReadOnlySpan<byte> AsMemorySpanOrThrow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
            throw new InvalidOperationException("Buffer has spilled to disk.");
        return _memory!.WrittenSpan;
    }

    public async ValueTask WritePayloadToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            await _spill.CompleteWritingAsync(cancellationToken).ConfigureAwait(false);
            await _spill.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _memory!.WriteToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private void SpillToDisk(ReadOnlySpan<byte> pending)
    {
        var spill = new XmlEncryptedTempFile("stx-as4", _stagingDirectory);
        try
        {
            if (_memory is not null && _memory.WrittenCount > 0)
                spill.Write(_memory.WrittenSpan);

            if (!pending.IsEmpty)
                spill.Write(pending);

            _spill = spill;
            ZeroAndDisposeMemory();
        }
        catch
        {
            spill.Dispose();
            throw;
        }
    }

    private async ValueTask SpillToDiskAsync(ReadOnlyMemory<byte> pending, CancellationToken cancellationToken)
    {
        var spill = new XmlEncryptedTempFile("stx-as4", _stagingDirectory);
        try
        {
            if (_memory is not null && _memory.WrittenCount > 0)
                await spill.WriteFromAsync(_memory, cancellationToken).ConfigureAwait(false);

            if (!pending.IsEmpty)
                await spill.WriteAsync(pending, cancellationToken).ConfigureAwait(false);

            _spill = spill;
            ZeroAndDisposeMemory();
            _length += pending.Length;
        }
        catch
        {
            spill.Dispose();
            throw;
        }
    }

    private void ZeroAndDisposeMemory()
    {
        if (_memory is null)
            return;
        _memory.Dispose();
        _memory = null;
        _memPos = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;
        if (disposing)
        {
            Stream? lazyReadStream = _lazyReadStream;
            _lazyReadStream = null;
            XmlEncryptedTempFile? spill = _spill;
            _spill = null;
            try
            {
                ZeroAndDisposeMemory();
            }
            finally
            {
                try
                {
                    lazyReadStream?.Dispose();
                }
                finally
                {
                    spill?.Dispose();
                }
            }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stream? lazyReadStream = _lazyReadStream;
        _lazyReadStream = null;
        XmlEncryptedTempFile? spill = _spill;
        _spill = null;

        try
        {
            ZeroAndDisposeMemory();
        }
        finally
        {
            try
            {
                if (lazyReadStream is not null)
                    await lazyReadStream.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    spill?.Dispose();
                }
                finally
                {
                    await base.DisposeAsync().ConfigureAwait(false);
                    GC.SuppressFinalize(this);
                }
            }
        }
    }

    public override void Flush() => _spill?.CompleteWriting();
    public override Task FlushAsync(CancellationToken cancellationToken) => _spill is not null ? _spill.CompleteWritingAsync(cancellationToken).AsTask() : Task.CompletedTask;

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        if (_spill is not null)
        {
            _lazyReadStream ??= _spill.OpenReadStream();
            return _lazyReadStream.Read(buffer);
        }

        ReadOnlySpan<byte> written = _memory!.WrittenSpan;
        int avail = written.Length - _memPos;
        if (avail <= 0)
            return 0;
        int toCopy = Math.Min(avail, buffer.Length);
        written.Slice(_memPos, toCopy).CopyTo(buffer);
        _memPos += toCopy;
        return toCopy;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);
        if (buffer.IsEmpty)
            return ValueTask.FromResult(0);

        if (_spill is not null)
        {
            _lazyReadStream ??= _spill.OpenReadStream();
            return _lazyReadStream.ReadAsync(buffer, cancellationToken);
        }

        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_spill is not null)
        {
            _lazyReadStream ??= _spill.OpenReadStream();
            return _lazyReadStream.Seek(offset, origin);
        }

        int len = _memory!.WrittenCount;
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _memPos + offset,
            SeekOrigin.End => len + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0 || target > len)
            throw new IOException("Attempted to seek outside the buffered stream bounds.");
        _memPos = (int)target;
        return _memPos;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
}
