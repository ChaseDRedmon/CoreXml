using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace CoreXml.Nodes;

[InlineArray(8)]
internal struct InlineStackBuffer8<T>
{
    private T _e0;
}

/// <summary>
/// Zero-allocation (for depth &lt;= 8) LIFO stack backed by an 8-slot <see cref="InlineArrayAttribute"/>
/// buffer with plain heap array spill for deeper trees.
/// </summary>
internal ref struct InlineStack<T>
{
    internal const int InlineCapacity = 8;

    private InlineStackBuffer8<T> _inline;
    private T[]? _heap;
    private int _count;

    public readonly int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(T item)
    {
        if (_heap is null)
        {
            if (_count < InlineCapacity)
            {
                _inline[_count++] = item;
                return;
            }
            GrowFromInline(item);
            return;
        }

        if (_count == _heap.Length)
            GrowHeap();
        _heap[_count++] = item;
    }

    [UnscopedRef]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T PeekRef()
    {
        if (_heap is not null)
            return ref _heap[_count - 1];
        return ref _inline[_count - 1];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop()
    {
        int index = --_count;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            if (_heap is not null)
                _heap[index] = default!;
            else
                _inline[index] = default!;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowFromInline(T item)
    {
        var heap = new T[InlineCapacity * 2];
        Span<T> inlineSpan = _inline;
        inlineSpan.CopyTo(heap);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            inlineSpan.Clear();
        heap[InlineCapacity] = item;
        _heap = heap;
        _count = InlineCapacity + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowHeap() =>
        Array.Resize(ref _heap, _heap!.Length * 2);
}
