using System.Buffers;
using System.Diagnostics.CodeAnalysis;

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
/// Bounded AS4 stream adapter over <see cref="XmlEncryptedSpillBuffer"/> that maps
/// <see cref="XmlProcessingFailureKind.MaxSizeExceeded"/> to typed <see cref="As4Exception"/> failures.
/// </summary>
internal sealed class As4SpillBuffer : Stream, IAsyncDisposable
{
    private readonly XmlEncryptedSpillBuffer _buffer;
    private readonly As4FailureKind _limitKind;
    private readonly string _limitCode;
    private Stream? _lazyReadStream;
    private bool _disposed;

    public bool IsSpilledToDisk => _buffer.IsSpilledToDisk;
    public string? SpillFilePath => _buffer.SpillFilePath;

    public As4SpillBuffer(
        int inMemoryThresholdBytes,
        long maxBytes,
        As4FailureKind limitKind = As4FailureKind.LimitExceeded,
        string limitCode = "AS4_LIMIT_ATTACHMENT_BYTES",
        string? stagingDirectory = null)
    {
        _limitKind = limitKind;
        _limitCode = limitCode;
        _buffer = new XmlEncryptedSpillBuffer(
            inMemoryThresholdBytes: inMemoryThresholdBytes,
            maxBytes: maxBytes,
            stagingDirectory: stagingDirectory,
            filePrefix: "stx-as4",
            zeroBuffersOnDispose: true);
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

    public override long Length => _buffer.Length;
    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => !_disposed;

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _lazyReadStream?.Position ?? _buffer.Length;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _lazyReadStream ??= _buffer.OpenReadStream();
            _lazyReadStream.Position = value;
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

        try
        {
            _buffer.Write(buffer);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw As4Exception.Create(_limitKind, _limitCode, ex);
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        if (buffer.IsEmpty)
            return ValueTask.CompletedTask;

        return WriteAsyncCore(buffer, cancellationToken);
    }

    private async ValueTask WriteAsyncCore(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            await _buffer.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw As4Exception.Create(_limitKind, _limitCode, ex);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _buffer.OpenReadStream();
    }

    public bool TryLeaseWrittenMemory([NotNullWhen(true)] out IMemoryOwner<byte>? lease)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _buffer.TryLeaseWrittenMemory(out lease);
    }

    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_buffer.Length > int.MaxValue)
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
        return _buffer.ToArray();
    }

    public ReadOnlySpan<byte> AsMemorySpanOrThrow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_buffer.TryGetWrittenSpan(out ReadOnlySpan<byte> span))
            throw new InvalidOperationException("Buffer has spilled to disk.");
        return span;
    }

    public ValueTask WritePayloadToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _buffer.CopyToAsync(destination, cancellationToken);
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
            try
            {
                lazyReadStream?.Dispose();
            }
            finally
            {
                _buffer.Dispose();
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

        try
        {
            if (lazyReadStream is not null)
                await lazyReadStream.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _buffer.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await base.DisposeAsync().ConfigureAwait(false);
                GC.SuppressFinalize(this);
            }
        }
    }

    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;
    }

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
        _lazyReadStream ??= _buffer.OpenReadStream();
        return _lazyReadStream.Read(buffer);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);
        if (buffer.IsEmpty)
            return ValueTask.FromResult(0);
        _lazyReadStream ??= _buffer.OpenReadStream();
        return _lazyReadStream.ReadAsync(buffer, cancellationToken);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _lazyReadStream ??= _buffer.OpenReadStream();
        return _lazyReadStream.Seek(offset, origin);
    }

    public override void SetLength(long value) => throw new NotSupportedException();
}
