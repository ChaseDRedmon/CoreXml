using System.Buffers;
using System.Security.Cryptography;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Shared internal pooled <see cref="IBufferWriter{T}"/> for cryptographic and XML security pipelines.
/// Zeroes rented buffers with <see cref="CryptographicOperations.ZeroMemory"/> before returning them
/// to <see cref="ArrayPool{T}"/> on growth and disposal.
/// </summary>
internal sealed class PooledZeroBufferWriter(int initialCapacity) : IBufferWriter<byte>, IDisposable
{
    private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 256));
    private int _written;
    private int _highWaterMark;

    public int WrittenCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _written;
        }
    }

    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(buf is null, this);
            return buf.AsSpan(0, _written);
        }
    }

    public ReadOnlyMemory<byte> WrittenMemory
    {
        get
        {
            byte[]? buf = _buffer;
            ObjectDisposedException.ThrowIf(buf is null, this);
            return buf.AsMemory(0, _written);
        }
    }

    public void Advance(int count)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        if (count < 0 || count > buf.Length - _written)
            throw new ArgumentOutOfRangeException(nameof(count));
        _written += count;
        if (_written > _highWaterMark)
            _highWaterMark = _written;
    }

    /// <summary>Records additional scratch bytes written past <see cref="WrittenCount"/> so they are guaranteed to be zeroed on reset/dispose.</summary>
    public void RecordScratchExtent(int scratchBytesAfterWritten)
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        int extent = (int)Math.Min((long)_written + Math.Max(scratchBytesAfterWritten, 0), buf.Length);
        if (extent > _highWaterMark)
            _highWaterMark = extent;
    }

    public void Reset()
    {
        byte[]? buf = _buffer;
        ObjectDisposedException.ThrowIf(buf is null, this);
        int clearLen = Math.Min(_highWaterMark, buf.Length);
        if (clearLen > 0)
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, clearLen));
        _written = 0;
        _highWaterMark = 0;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public byte[] ToArray()
    {
        ReadOnlySpan<byte> span = WrittenSpan;
        return span.IsEmpty ? [] : span.ToArray();
    }

    private void EnsureCapacity(int sizeHint)
    {
        byte[]? current = _buffer;
        ObjectDisposedException.ThrowIf(current is null, this);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        int needed = Math.Max(sizeHint, 1);
        if (current.Length - _written >= needed)
            return;

        long next = Math.Max((long)current.Length * 2, (long)_written + needed);
        byte[] grown = ArrayPool<byte>.Shared.Rent(checked((int)next));
        current.AsSpan(0, _written).CopyTo(grown);
        CryptographicOperations.ZeroMemory(current.AsSpan(0, Math.Min(_highWaterMark, current.Length)));
        ArrayPool<byte>.Shared.Return(current);
        _buffer = grown;
        _highWaterMark = _written;
    }

    public void Dispose()
    {
        byte[]? buf = _buffer;
        if (buf is not null)
        {
            _buffer = null;
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_highWaterMark, buf.Length)));
            ArrayPool<byte>.Shared.Return(buf);
            _written = 0;
            _highWaterMark = 0;
        }
    }
}
