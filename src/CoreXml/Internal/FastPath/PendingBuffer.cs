using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Internal;

/// <summary>
/// Pooled growable buffer used by source-generated fast deserializers to stage nested model structs
/// before materialization without heap-allocating per-item pending objects or retaining references.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[StructLayout(LayoutKind.Auto)]
public struct PendingBuffer<T>
{
    private const int SliceLength = 2;
    private RentalBox? _rental;
    private Page? _page;
    private int _start;
    private int _count;

    public readonly int Count => _count;

    public readonly ReadOnlySpan<T> Span
    {
        get
        {
            T[]? buf = GetLiveBufferOrNull();
            return buf is null ? ReadOnlySpan<T>.Empty : buf.AsSpan(_start, _count);
        }
    }

    public readonly Span<T> MutableSpan
    {
        get
        {
            T[]? buf = GetLiveBufferOrNull();
            return buf is null ? Span<T>.Empty : buf.AsSpan(_start, _count);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly T[]? GetLiveBufferOrNull()
    {
        if (_rental is { } rental)
            return rental.GetLiveArray();
        if (_page is { } page)
            return page.GetLiveArray(_start);
        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T AddSlot()
    {
        int index = _count;
        T[]? buf = GetLiveBufferOrNull();
        if (buf is null || index >= (_page is null ? buf.Length : SliceLength))
        {
            buf = Grow(buf);
        }
        _count = index + 1;
        return ref buf[_start + index];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private T[] Grow(T[]? current)
    {
        if (current is null && typeof(T).IsValueType)
        {
            _page = Page.Acquire(out _start);
            return _page.GetLiveArray(_start);
        }

        // The common single-list case can take exclusive ownership of the
        // original rental without copying the first two items.
        if (_start == 0 && _page is { } page && page.TryDetach(out T[]? detached))
        {
            _page = null;
            _rental = new RentalBox(detached);
            return detached;
        }

        int newSize = current is null || _page is not null ? 16 : checked(current.Length * 2);
        T[] next = ArrayPool<T>.Shared.Rent(newSize);
        if (current is not null)
        {
            current.AsSpan(_start, _count).CopyTo(next);
            ReleaseCurrent();
        }
        _rental = new RentalBox(next);
        _start = 0;
        return next;
    }

    public void Dispose()
    {
        ReleaseCurrent();
        _count = 0;
    }

    private void ReleaseCurrent()
    {
        if (_rental is { } rental)
        {
            rental.Release();
            _rental = null;
        }
        else if (_page is { } page)
        {
            page.ReleaseSlice(_start, _count);
            _page = null;
        }
        _start = 0;
    }

    private sealed class RentalBox(T[] array)
    {
        private T[]? _array = array;
        private int _disposed;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T[] GetLiveArray()
        {
            T[]? arr = Volatile.Read(ref _array);
            ObjectDisposedException.ThrowIf(arr is null || Volatile.Read(ref _disposed) != 0, typeof(PendingBuffer<T>));
            return arr;
        }

        internal void Release()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            T[]? arr = Interlocked.Exchange(ref _array, null);
            if (arr is not null)
                ArrayPool<T>.Shared.Return(arr, clearArray: true);
        }
    }

    // Generated readers validate the whole graph before constructing the model.
    // Hundreds of small sibling lists can therefore be live together. Give each
    // one a disjoint pair of slots and promote only the lists that outgrow it.
    // Retired pages are never reused so stale value copies cannot alias a fresh rental.
    private sealed class Page
    {
        // Only the renting thread issues slices. A thread must not root a model
        // if a reader fails or a caller abandons a buffer without disposing it.
        [ThreadStatic]
        private static WeakReference<Page>? t_current;

        private readonly Lock _sync = new();
        private T[]? _items;
        private int _next;
        private int _leases;
        private int _releasedMask;

        private Page(T[] items)
        {
            _items = items;
            _next = SliceLength;
            _leases = 1;
            _releasedMask = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T[] GetLiveArray(int start)
        {
            int bit = 1 << (start / SliceLength);
            ObjectDisposedException.ThrowIf((Volatile.Read(ref _releasedMask) & bit) != 0, typeof(PendingBuffer<T>));
            T[]? items = Volatile.Read(ref _items);
            ObjectDisposedException.ThrowIf(items is null, typeof(PendingBuffer<T>));
            return items;
        }

        internal static Page Acquire(out int start)
        {
            int capacity = 16;
            if (t_current is not null && t_current.TryGetTarget(out var page))
            {
                // A distinct owner may release on another thread. Synchronize slice
                // allocation with ReleaseSlice/TryDetach so a lease is never added
                // after the final owner returns the backing array to the pool.
                if (Volatile.Read(ref page._items) is not null)
                {
                    lock (page._sync)
                    {
                        if (page._items is { } currentItems && page._leases > 0)
                        {
                            int nextStart = page._next;
                            if (nextStart <= currentItems.Length - SliceLength && (nextStart / SliceLength) < 31)
                            {
                                start = nextStart;
                                page._next = nextStart + SliceLength;
                                page._leases++;
                                return page;
                            }
                            // Amortize larger rentals only when siblings overlap. Avoid
                            // pushing a previously small array onto the large object heap.
                            capacity = 32;
                        }
                    }
                }
            }

            start = 0;
            var items = ArrayPool<T>.Shared.Rent(capacity);
            var fresh = new Page(items);
            if (t_current is null) t_current = new WeakReference<Page>(fresh);
            else t_current.SetTarget(fresh);
            return fresh;
        }

        internal bool TryDetach(out T[] detached)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf((_releasedMask & 1) != 0, typeof(PendingBuffer<T>));
                if (_leases != 1 || _items is null)
                {
                    detached = null!;
                    return false;
                }
                Volatile.Write(ref _releasedMask, _releasedMask | 1);
                _leases = 0;
                detached = _items;
                Volatile.Write(ref _items, null);
                return true;
            }
        }

        internal void ReleaseSlice(int start, int count)
        {
            T[]? toReturn = null;
            int bit = 1 << (start / SliceLength);
            lock (_sync)
            {
                if ((_releasedMask & bit) != 0)
                    return;
                Volatile.Write(ref _releasedMask, _releasedMask | bit);
                T[]? items = _items;
                if (items is not null && count > 0)
                    Array.Clear(items, start, Math.Min(count, items.Length - start));
                if (--_leases == 0)
                {
                    toReturn = _items;
                    Volatile.Write(ref _items, null);
                }
            }
            if (toReturn is not null)
                ArrayPool<T>.Shared.Return(toReturn, clearArray: true);
        }
    }
}
