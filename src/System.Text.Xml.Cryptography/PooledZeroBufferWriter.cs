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
        CryptographicOperations.ZeroMemory(current.AsSpan(0, _written));
        ArrayPool<byte>.Shared.Return(current);
        _buffer = grown;
    }

    public void Dispose()
    {
        byte[]? buf = _buffer;
        if (buf is not null)
        {
            _buffer = null;
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, Math.Min(_written, buf.Length)));
            ArrayPool<byte>.Shared.Return(buf);
            _written = 0;
        }
    }
}
