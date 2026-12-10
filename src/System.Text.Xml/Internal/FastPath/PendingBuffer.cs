using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal;

/// <summary>
/// Pooled growable buffer used by source-generated fast deserializers to stage nested model structs
/// before materialization without heap-allocating per-item pending objects or retaining references.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct PendingBuffer<T>
{
    private T[]? _buffer;
    private int _count;

    public readonly int Count => _count;

    public readonly ReadOnlySpan<T> Span => _buffer is null ? default : _buffer.AsSpan(0, _count);

    public readonly Span<T> MutableSpan => _buffer is null ? default : _buffer.AsSpan(0, _count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T AddSlot()
    {
        int index = _count;
        T[]? buf = _buffer;
        if (buf is null || (uint)index >= (uint)buf.Length)
        {
            buf = Grow(index);
        }
        _count = index + 1;
        return ref buf[index];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private T[] Grow(int index)
    {
        int newSize = _buffer is null ? 8 : checked(_buffer.Length * 2);
        T[] next = ArrayPool<T>.Shared.Rent(newSize);
        if (_buffer is not null)
        {
            _buffer.AsSpan(0, index).CopyTo(next);
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                Array.Clear(_buffer, 0, index);
            }
            ArrayPool<T>.Shared.Return(_buffer);
        }
        _buffer = next;
        return next;
    }

    public void Dispose()
    {
        T[]? buf = _buffer;
        if (buf is not null)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                Array.Clear(buf, 0, _count);
            }
            _buffer = null;
            _count = 0;
            ArrayPool<T>.Shared.Return(buf);
        }
    }
}
