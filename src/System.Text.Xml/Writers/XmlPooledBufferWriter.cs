using System.Buffers;
using System.Runtime.CompilerServices;

namespace System.Text.Xml;

/// <summary>
/// A reusable pooled <see cref="IBufferWriter{T}"/> backed by <see cref="ArrayPool{T}.Shared"/> with
/// optional zeroing of all written and recorded scratch extents on buffer growth, <see cref="Reset"/>,
/// and <see cref="Dispose"/> (using a non-inlined, non-optimized clear so the JIT cannot elide writes).
/// </summary>
public sealed class XmlPooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    private readonly bool _zeroBuffersOnDispose;
    private byte[]? _buffer;
    private int _written;
    private int _highWaterMark;

    /// <summary>
    /// Initializes a new <see cref="XmlPooledBufferWriter"/> with at least <paramref name="initialCapacity"/> bytes rented from <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    /// <param name="initialCapacity">Requested minimum initial buffer capacity in bytes (floored at 256).</param>
    /// <param name="zeroBuffersOnDispose">
    /// When <see langword="true"/>, zeroes all written and scratch-recorded bytes with a non-elidable clear
    /// before returning buffers to <see cref="ArrayPool{T}.Shared"/> on growth, <see cref="Reset"/>, and <see cref="Dispose"/>.
    /// </param>
    public XmlPooledBufferWriter(int initialCapacity = 256, bool zeroBuffersOnDispose = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 256));
    }

    /// <summary>Gets whether written and scratch extents are cryptographically zeroed on growth, reset, and disposal.</summary>
    public bool ZeroBuffersOnDispose => _zeroBuffersOnDispose;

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
        if (count < 0 || count > buf.Length - _written)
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
        return _buffer.AsMemory(_written);
    }

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_written);
    }

    /// <summary>Copies the written bytes into a newly allocated array (or <see cref="Array.Empty{T}"/> when empty).</summary>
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

        long minRequired = (long)_written + needed;
        if (minRequired > Array.MaxLength)
            ThrowHelper.ThrowInvalidOperationException("Pooled buffer writer capacity exceeded maximum array length.");

        int nextSize = (int)Math.Min(Math.Max((long)current.Length * 2, minRequired), Array.MaxLength);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
        current.AsSpan(0, _written).CopyTo(grown);
        if (_zeroBuffersOnDispose)
            ZeroMemory(current.AsSpan(0, Math.Min(_highWaterMark, current.Length)));
        ArrayPool<byte>.Shared.Return(current);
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
            ArrayPool<byte>.Shared.Return(buf);
            _written = 0;
            _highWaterMark = 0;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    internal static void ZeroMemory(Span<byte> buffer) => buffer.Clear();
}
