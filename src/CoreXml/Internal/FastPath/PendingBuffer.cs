using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CoreXml.Internal;

/// <summary>
/// Pooled growable buffer used by source-generated fast deserializers to stage nested model structs
/// before materialization without heap-allocating per-item pending objects or retaining references.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct PendingBuffer<T>
{
    private const int SliceLength = 2;
    private T[]? _buffer;
    private Page? _page;
    private int _start;
    private int _count;

    public readonly int Count => _count;

    public readonly ReadOnlySpan<T> Span => _buffer.AsSpan(_start, _count);

    public readonly Span<T> MutableSpan => _buffer.AsSpan(_start, _count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T AddSlot()
    {
        int index = _count;
        T[]? buf = _buffer;
        if (buf is null || index >= (_page is null ? buf.Length : SliceLength))
        {
            buf = Grow();
        }
        _count = index + 1;
        return ref buf[_start + index];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private T[] Grow()
    {
        if (_buffer is null && typeof(T).IsValueType)
        {
            _page = Page.Acquire(out _start);
            _buffer = _page.Items;
            return _buffer;
        }

        // The common single-list case can take exclusive ownership of the
        // original rental without copying the first two items.
        if (_start == 0 && _page is not null && _page.TryDetach())
        {
            _page = null;
            return _buffer!;
        }

        int newSize = _buffer is null || _page is not null ? 16 : checked(_buffer.Length * 2);
        T[] next = ArrayPool<T>.Shared.Rent(newSize);
        if (_buffer is not null)
        {
            Span.CopyTo(next);
            Release(_buffer);
        }
        _buffer = next;
        return next;
    }

    public void Dispose()
    {
        if (_buffer is { } buffer)
        {
            Release(buffer);
            _buffer = null;
            _count = 0;
        }
    }

    private void Release(T[] buffer)
    {
        if (_page is null || _page.TryDetach())
        {
            ArrayPool<T>.Shared.Return(buffer, clearArray: true);
        }
        else
        {
            Array.Clear(buffer, _start, _count);
            if (_page.Release())
                ArrayPool<T>.Shared.Return(buffer, clearArray: true);
        }
        _page = null;
        _start = 0;
    }

    // Generated readers validate the whole graph before constructing the model.
    // Hundreds of small sibling lists can therefore be live together. Give each
    // one a disjoint pair of slots and promote only the lists that outgrow it.
    private sealed class Page
    {
        // Only the renting thread issues slices. A thread must not root a model
        // if a reader fails or a caller abandons a buffer without disposing it.
        [ThreadStatic]
        private static WeakReference<Page>? t_current;

        internal T[] Items { get; private set; }
        private int _next;
        private int _leases;

        private Page(T[] items)
        {
            Items = items;
            _next = SliceLength;
            _leases = 1;
        }

        internal static Page Acquire(out int start)
        {
            int capacity = 16;
            Page? reusable = null;
            if (t_current is not null && t_current.TryGetTarget(out var page))
            {
                // A distinct owner may release on another thread. Never add a
                // lease after the last owner returned the array to the pool.
                int leases = Volatile.Read(ref page._leases);
                if (leases == 0)
                {
                    reusable = page;
                }
                else
                {
                    if (page._next <= page.Items.Length - SliceLength &&
                        Interlocked.CompareExchange(ref page._leases, leases + 1, leases) == leases)
                    {
                        start = page._next;
                        page._next += SliceLength;
                        return page;
                    }
                    // Amortize larger rentals only when siblings overlap. Avoid
                    // pushing a previously small array onto the large object heap.
                    capacity = 32;
                }
            }

            start = 0;
            var items = ArrayPool<T>.Shared.Rent(capacity);
            // Reuse idle bookkeeping, never the old rental. Rent can run an
            // event listener that reenters the reader, so claim it afterwards.
            if (reusable is not null && Interlocked.CompareExchange(ref reusable._leases, 1, 0) == 0)
            {
                reusable.Items = items;
                reusable._next = SliceLength;
                return reusable;
            }

            var fresh = new Page(items);
            if (t_current is null) t_current = new WeakReference<Page>(fresh);
            else t_current.SetTarget(fresh);
            return fresh;
        }

        internal bool TryDetach() => Interlocked.CompareExchange(ref _leases, 0, 1) == 1;

        internal bool Release() => Interlocked.Decrement(ref _leases) == 0;
    }
}
