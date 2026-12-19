using System.Buffers;
using System.Security.Cryptography;

namespace System.Text.Xml.As4;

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
/// payloads exceeding <c>inMemoryThresholdBytes</c> to a private <c>0600</c> temp file deleted on disposal.
/// </summary>
internal sealed class As4SpillBuffer : Stream, IAsyncDisposable
{
    private readonly int _inMemoryThreshold;
    private readonly long _maxBytes;
    private readonly As4FailureKind _limitKind;
    private readonly string _limitCode;
    private MemoryStream? _memory;
    private FileStream? _file;
    private string? _spillPath;
    private long _length;
    private bool _disposed;

    public bool IsSpilledToDisk => _spillPath is not null;
    public string? SpillFilePath => _spillPath;

    public As4SpillBuffer(int inMemoryThresholdBytes, long maxBytes, As4FailureKind limitKind = As4FailureKind.LimitExceeded, string limitCode = "AS4_LIMIT_ATTACHMENT_BYTES")
    {
        _inMemoryThreshold = inMemoryThresholdBytes;
        _maxBytes = maxBytes;
        _limitKind = limitKind;
        _limitCode = limitCode;
        if (_inMemoryThreshold == 0)
            SpillToDisk(ReadOnlySpan<byte>.Empty);
        else
            _memory = new MemoryStream(Math.Min(_inMemoryThreshold, 4096));
    }

    public static As4SpillBuffer FromBytes(ReadOnlySpan<byte> data, int inMemoryThresholdBytes, long maxBytes)
    {
        var buffer = new As4SpillBuffer(inMemoryThresholdBytes, maxBytes);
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
        get => _file is not null ? _file.Position : (_memory?.Position ?? 0);
        set
        {
            if (_file is not null) _file.Position = value;
            else _memory!.Position = value;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return;

        if (buffer.Length > _maxBytes - _length)
            throw As4Exception.Create(_limitKind, _limitCode);

        if (_file is not null)
        {
            _file.Write(buffer);
            _length += buffer.Length;
            return;
        }

        if (buffer.Length > _inMemoryThreshold - _length)
        {
            SpillToDisk(buffer);
            _length += buffer.Length;
            return;
        }

        _memory!.Write(buffer);
        _length += buffer.Length;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return ValueTask.CompletedTask;

        if (buffer.Length > _maxBytes - _length)
            throw As4Exception.Create(_limitKind, _limitCode);

        if (_file is not null)
        {
            _length += buffer.Length;
            return _file.WriteAsync(buffer, cancellationToken);
        }

        if (buffer.Length > _inMemoryThreshold - _length)
        {
            SpillToDisk(buffer.Span);
            _length += buffer.Length;
            return ValueTask.CompletedTask;
        }

        _memory!.Write(buffer.Span);
        _length += buffer.Length;
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_file is not null)
        {
            _file.Flush();
            return new FileStream(_spillPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 64 * 1024, useAsync: true);
        }

        if (_memory!.TryGetBuffer(out ArraySegment<byte> seg))
            return new MemoryStream(seg.Array!, seg.Offset, seg.Count, writable: false);

        return new MemoryStream(_memory.ToArray(), writable: false);
    }

    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_file is not null)
        {
            if (_length > int.MaxValue)
                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_LIMIT_ARRAY_SIZE");
            _file.Flush();
            long prevPos = _file.Position;
            _file.Position = 0;
            byte[] result = new byte[(int)_length];
            int offset = 0;
            while (offset < result.Length)
            {
                int read = _file.Read(result, offset, result.Length - offset);
                if (read == 0)
                    break;
                offset += read;
            }
            _file.Position = prevPos;
            return result;
        }

        return _memory!.ToArray();
    }

    public ReadOnlySpan<byte> AsMemorySpanOrThrow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_file is not null)
            throw new InvalidOperationException("Buffer has spilled to disk.");
        if (_memory!.TryGetBuffer(out ArraySegment<byte> seg))
            return seg.AsSpan();
        return _memory.ToArray();
    }

    public async ValueTask WritePayloadToAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_file is not null)
        {
            await _file.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            _file.Position = 0;
            await _file.CopyToAsync(destination, 64 * 1024, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            return;
        }

        if (_memory!.TryGetBuffer(out ArraySegment<byte> seg))
        {
            await destination.WriteAsync(seg.AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        byte[] copy = _memory.ToArray();
        await destination.WriteAsync(copy, cancellationToken).ConfigureAwait(false);
    }

    private void SpillToDisk(ReadOnlySpan<byte> pending)
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-as4-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.ReadWrite,
            BufferSize = 64 * 1024,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        FileStream fs = new(path, options);
        try
        {
            if (_memory is not null)
            {
                if (_memory.TryGetBuffer(out ArraySegment<byte> seg) && seg.Count > 0)
                    fs.Write(seg.AsSpan());
                ZeroAndDisposeMemory();
            }

            if (!pending.IsEmpty)
                fs.Write(pending);

            _file = fs;
            _spillPath = path;
        }
        catch
        {
            fs.Dispose();
            TryDeleteFile(path);
            throw;
        }
    }

    private void ZeroAndDisposeMemory()
    {
        if (_memory is null)
            return;
        if (_memory.TryGetBuffer(out ArraySegment<byte> seg))
            CryptographicOperations.ZeroMemory(seg.AsSpan());
        _memory.Dispose();
        _memory = null;
    }

    private static void TryDeleteFile(string? path)
    {
        if (path is null)
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp spill file on dispose.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp spill file on dispose.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = true;
        if (disposing)
        {
            ZeroAndDisposeMemory();
            _file?.Dispose();
            _file = null;
            TryDeleteFile(_spillPath);
            _spillPath = null;
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        ZeroAndDisposeMemory();
        if (_file is not null)
        {
            await _file.DisposeAsync().ConfigureAwait(false);
            _file = null;
        }
        TryDeleteFile(_spillPath);
        _spillPath = null;
        await base.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    public override void Flush() => _file?.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _file?.FlushAsync(cancellationToken) ?? Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => _file is not null ? _file.Read(buffer, offset, count) : _memory!.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => _file is not null ? _file.Seek(offset, origin) : _memory!.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
}
