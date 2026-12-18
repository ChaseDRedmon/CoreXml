using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace System.Text.Xml;

/// <summary>
/// A non-seekable read-only <see cref="Stream"/> adapter that yields a buffered byte prefix before reading
/// from an underlying <see cref="Stream"/>.
/// </summary>
public sealed class XmlPrefixedReadStream : Stream
{
    private readonly Stream _innerStream;
    private readonly bool _leaveOpen;
    private ReadOnlyMemory<byte> _prefix;
    private int _prefixOffset;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="XmlPrefixedReadStream"/> yielding <paramref name="prefix"/> before reading
    /// from <paramref name="innerStream"/>.
    /// </summary>
    public XmlPrefixedReadStream(ReadOnlyMemory<byte> prefix, Stream innerStream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(innerStream);
        if (!innerStream.CanRead)
            ThrowHelper.ThrowArgumentException("Stream must be readable.", nameof(innerStream));

        _prefix = prefix;
        _innerStream = innerStream;
        _leaveOpen = leaveOpen;
    }

    /// <summary>
    /// Initializes a new <see cref="XmlPrefixedReadStream"/> yielding <paramref name="prefix"/>[<paramref name="offset"/>..<c>offset + count</c>]
    /// before reading from <paramref name="innerStream"/>.
    /// </summary>
    public XmlPrefixedReadStream(byte[] prefix, int offset, int count, Stream innerStream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset > prefix.Length - count)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));
        ArgumentNullException.ThrowIfNull(innerStream);
        if (!innerStream.CanRead)
            ThrowHelper.ThrowArgumentException("Stream must be readable.", nameof(innerStream));

        _prefix = prefix.AsMemory(offset, count);
        _innerStream = innerStream;
        _leaveOpen = leaveOpen;
    }

    /// <inheritdoc />
    public override bool CanRead => !_disposed && _innerStream.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Flush() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return cancellationToken.IsCancellationRequested
            ? Task.FromCanceled(cancellationToken)
            : Task.CompletedTask;
    }

    /// <inheritdoc />
    public override int ReadByte()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prefixOffset < _prefix.Length)
            return _prefix.Span[_prefixOffset++];
        return _innerStream.ReadByte();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int remaining = _prefix.Length - _prefixOffset;
        if (remaining > 0)
        {
            int copy = Math.Min(remaining, buffer.Length);
            _prefix.Span.Slice(_prefixOffset, copy).CopyTo(buffer);
            _prefixOffset += copy;
            return copy;
        }
        return _innerStream.Read(buffer);
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);

        int remaining = _prefix.Length - _prefixOffset;
        if (remaining > 0)
        {
            int copy = Math.Min(remaining, buffer.Length);
            _prefix.Span.Slice(_prefixOffset, copy).CopyTo(buffer.Span);
            _prefixOffset += copy;
            return ValueTask.FromResult(copy);
        }

        return _innerStream.ReadAsync(buffer, cancellationToken);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _prefix = default;
            if (!_leaveOpen)
                _innerStream.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _prefix = default;
            if (!_leaveOpen)
                await _innerStream.DisposeAsync().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
