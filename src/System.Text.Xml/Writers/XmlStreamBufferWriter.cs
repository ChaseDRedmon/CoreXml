using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace System.Text.Xml;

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
    private readonly int _bufferSize;
    private readonly bool _leaveOpen;
    private readonly bool _zeroBuffersOnDispose;
    private byte[]? _buffer;
    private int _buffered;
    private int _highWaterMark;
    private bool _isOversized;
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
    /// When <see langword="true"/>, zeroes buffered extents on flush and zeroes rented buffers
    /// with <see cref="CryptographicOperations.ZeroMemory"/> before returning them to
    /// <see cref="ArrayPool{T}.Shared"/> on oversized shrink or disposal. Defaults to <see langword="false"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bufferSize"/> is less than or equal to zero.</exception>
    public XmlStreamBufferWriter(
        Stream stream,
        int bufferSize = 65536,
        bool leaveOpen = true,
        bool zeroBuffersOnDispose = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
            ThrowHelper.ThrowArgumentException("Stream must be writable.", nameof(stream));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);

        _stream = stream;
        _bufferSize = bufferSize;
        _leaveOpen = leaveOpen;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
    }

    /// <summary>
    /// Gets the total number of bytes accepted via <see cref="Advance(int)"/> (flushed plus currently buffered).
    /// </summary>
    public long BytesWritten => _flushedBytes + _buffered;

    /// <summary>
    /// Gets the number of bytes currently buffered in memory awaiting flush to the underlying stream.
    /// </summary>
    public int BufferedBytes => _buffered;

    /// <inheritdoc />
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or exceeds the remaining buffer capacity.</exception>
    public void Advance(int count)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (count < 0 || count > buf.Length - _buffered)
            ThrowHelper.ThrowArgumentOutOfRangeException(nameof(count));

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
            byte[] replacement = ArrayPool<byte>.Shared.Rent(_bufferSize);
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
        return buf.AsMemory(_buffered, buf.Length - _buffered);
    }

    /// <inheritdoc />
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        byte[] buf = EnsureAvailable(sizeHint);
        return buf.AsSpan(_buffered, buf.Length - _buffered);
    }

    /// <summary>
    /// Flushes any buffered bytes to the underlying stream and calls <see cref="Stream.Flush()"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    public void Flush()
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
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
    public async ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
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

    private byte[] EnsureAvailable(int sizeHint)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        int needed = Math.Max(sizeHint, 1);
        if (buf.Length - _buffered >= needed)
            return buf;

        if (_buffered > 0)
            FlushBufferCore(buf);

        if (buf.Length >= needed)
            return buf;

        byte[] oversized = ArrayPool<byte>.Shared.Rent(needed);
        ReturnBuffer(buf);
        _buffer = oversized;
        _highWaterMark = 0;
        _isOversized = true;
        return oversized;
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
        if (_zeroBuffersOnDispose)
            CryptographicOperations.ZeroMemory(buf);
        ArrayPool<byte>.Shared.Return(buf);
    }
}
