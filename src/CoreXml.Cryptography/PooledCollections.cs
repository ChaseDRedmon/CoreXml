using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Cryptography;

[InlineArray(16)]
internal struct InlineBuffer16<T>
{
    private T _element0;
}

internal ref struct StackList<T>(Span<T> initialBuffer, bool clearOnReturn = true)
{
    private Span<T> _buffer = initialBuffer;
    private T[]? _rented = null;
    private int _count = 0;
    private readonly bool _clearOnReturn = clearOnReturn;

    public readonly int Count => _count;

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _buffer[index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Span<T> AsSpan() => _buffer[.._count];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        if ((uint)_count >= (uint)_buffer.Length)
            Grow();
        _buffer[_count++] = item;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        if (_clearOnReturn && _count > 0)
            _buffer[.._count].Clear();
        _count = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveAt(int index)
    {
        int newCount = _count - 1;
        if (index < newCount)
            _buffer[(index + 1).._count].CopyTo(_buffer[index..]);
        if (_clearOnReturn)
            _buffer[newCount] = default!;
        _count = newCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveRange(int index, int count)
    {
        if (count <= 0)
            return;
        int end = index + count;
        if (end < _count)
            _buffer[end.._count].CopyTo(_buffer[index..]);
        int newCount = _count - count;
        if (_clearOnReturn)
            _buffer[newCount.._count].Clear();
        _count = newCount;
    }

    public void Dispose()
    {
        T[]? rented = _rented;
        if (rented is not null)
        {
            _rented = null;
            _buffer = default;
            _count = 0;
            ArrayPool<T>.Shared.Return(rented, clearArray: true);
        }
        else if (_clearOnReturn && _count > 0)
        {
            _buffer[.._count].Clear();
            _count = 0;
        }
        else
        {
            _count = 0;
        }
    }

    private void Grow()
    {
        int nextCap = Math.Max(32, _buffer.Length * 2);
        T[] grown = ArrayPool<T>.Shared.Rent(nextCap);
        _buffer[.._count].CopyTo(grown);
        T[]? old = _rented;
        if (old is null && _clearOnReturn && _count > 0)
            _buffer[.._count].Clear();
        _rented = grown;
        _buffer = grown;
        if (old is not null)
            ArrayPool<T>.Shared.Return(old, clearArray: true);
    }
}

[StructLayout(LayoutKind.Auto)]
internal struct PooledList<T> : IDisposable
{
    private T[]? _items;
    private int _count;

    public PooledList(int initialCapacity)
    {
        _items = initialCapacity > 0 ? ArrayPool<T>.Shared.Rent(initialCapacity) : null;
        _count = 0;
    }

    public readonly int Count => _count;

    public readonly Span<T> AsSpan() => _items is null ? default : _items.AsSpan(0, _count);

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _items![index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        T[]? items = _items;
        if (items is null || _count >= items.Length)
            items = Grow();
        items[_count++] = item;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveAt(int index)
    {
        T[] items = _items!;
        int newCount = _count - 1;
        if (index < newCount)
            items.AsSpan(index + 1, _count - index - 1).CopyTo(items.AsSpan(index));
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            items[newCount] = default!;
        _count = newCount;
    }

    public void Dispose()
    {
        T[]? items = _items;
        if (items is not null)
        {
            _items = null;
            _count = 0;
            ArrayPool<T>.Shared.Return(items, clearArray: true);
        }
    }

    private T[] Grow()
    {
        T[]? old = _items;
        int nextCap = old is null ? 16 : old.Length * 2;
        T[] grown = ArrayPool<T>.Shared.Rent(nextCap);
        if (old is not null)
        {
            old.AsSpan(0, _count).CopyTo(grown);
            ArrayPool<T>.Shared.Return(old, clearArray: true);
        }
        _items = grown;
        return grown;
    }
}

[StructLayout(LayoutKind.Auto)]
internal struct PooledUtf8IdSet : IDisposable
{
    private const int LinearThreshold = 16;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry(int offset, int length, int hash)
    {
        public readonly int Offset = offset;
        public readonly int Length = length;
        public readonly int Hash = hash;
    }

    private byte[]? _bytes;
    private int _bytesUsed;
    private Entry[]? _entries;
    private int _count;
    private int[]? _buckets;

    public readonly int Count => _count;

    public bool TryAdd(ReadOnlySpan<byte> idUtf8)
    {
        int hash = ComputeHash(idUtf8);
        byte[]? bytes = _bytes;
        Entry[]? entries = _entries;

        if (_buckets is not null)
        {
            int mask = _bucketMask;
            int idx = hash & mask;
            while (true)
            {
                int slot = _buckets[idx] - 1;
                if (slot < 0)
                    break;
                ref readonly Entry e = ref entries![slot];
                if (e.Hash == hash && bytes.AsSpan(e.Offset, e.Length).SequenceEqual(idUtf8))
                    return false;
                idx = (idx + 1) & mask;
            }
        }
        else
        {
            for (int i = 0; i < _count; i++)
            {
                ref readonly Entry e = ref entries![i];
                if (e.Hash == hash && bytes.AsSpan(e.Offset, e.Length).SequenceEqual(idUtf8))
                    return false;
            }
        }

        int offset = _bytesUsed;
        EnsureByteCapacity(idUtf8.Length);
        if (!idUtf8.IsEmpty)
            idUtf8.CopyTo(_bytes.AsSpan(offset));
        _bytesUsed = offset + idUtf8.Length;

        EnsureEntryCapacity(_count + 1);
        int entryIndex = _count++;
        _entries![entryIndex] = new Entry(offset, idUtf8.Length, hash);

        if (_buckets is null)
        {
            if (_count >= LinearThreshold)
                RebuildBuckets(64);
        }
        else
        {
            if (_count * 2 >= _bucketMask + 1)
                RebuildBuckets((_bucketMask + 1) * 2);
            else
                InsertBucket(entryIndex, hash);
        }

        return true;
    }

    public void Dispose()
    {
        byte[]? bytes = _bytes;
        if (bytes is not null)
        {
            _bytes = null;
            if (_bytesUsed > 0)
                CryptographicOperations.ZeroMemory(bytes.AsSpan(0, _bytesUsed));
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
            _bytesUsed = 0;
        }

        Entry[]? entries = _entries;
        if (entries is not null)
        {
            _entries = null;
            ArrayPool<Entry>.Shared.Return(entries, clearArray: true);
        }

        int[]? buckets = _buckets;
        if (buckets is not null)
        {
            _buckets = null;
            ArrayPool<int>.Shared.Return(buckets, clearArray: true);
        }

        _count = 0;
    }

    private readonly void InsertBucket(int entryIndex, int hash)
    {
        int[] buckets = _buckets!;
        int mask = _bucketMask;
        int idx = hash & mask;
        while (buckets[idx] != 0)
            idx = (idx + 1) & mask;
        buckets[idx] = entryIndex + 1;
    }

    private void RebuildBuckets(int minSize)
    {
        int cap = 64;
        while (cap < minSize)
            cap *= 2;

        int[] next = ArrayPool<int>.Shared.Rent(cap);
        // Round down/use power of two length <= next.Length
        int pow2 = 64;
        while (pow2 * 2 <= next.Length)
            pow2 *= 2;
        Array.Clear(next, 0, pow2);

        int[]? old = _buckets;
        _buckets = next;
        // Note: store mask-friendly size via ArraySegment? Keep exact power-of-2 by using a separate field or renting exact size?
        // Actually ArrayPool returns power-of-2 arrays (64, 128, 256, ...) or >= cap. Let's compute exact power of 2 <= next.Length?
        // Wait: if we compute mask using `pow2 - 1`, we must store `_bucketLength = pow2`!
        if (old is not null)
            ArrayPool<int>.Shared.Return(old, clearArray: true);

        int mask = pow2 - 1;
        Entry[] entries = _entries!;
        for (int i = 0; i < _count; i++)
        {
            int idx = entries[i].Hash & mask;
            while (next[idx] != 0)
                idx = (idx + 1) & mask;
            next[idx] = i + 1;
        }
        _bucketMask = mask;
    }

    private int _bucketMask;

    private void EnsureByteCapacity(int additional)
    {
        int needed = checked(_bytesUsed + additional);
        byte[]? current = _bytes;
        if (current is not null && needed <= current.Length)
            return;

        int nextCap = current is null ? Math.Max(256, needed) : Math.Max(current.Length * 2, needed);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextCap);
        if (current is not null)
        {
            if (_bytesUsed > 0)
            {
                current.AsSpan(0, _bytesUsed).CopyTo(grown);
                CryptographicOperations.ZeroMemory(current.AsSpan(0, _bytesUsed));
            }
            ArrayPool<byte>.Shared.Return(current, clearArray: true);
        }
        _bytes = grown;
    }

    private void EnsureEntryCapacity(int required)
    {
        Entry[]? current = _entries;
        if (current is not null && required <= current.Length)
            return;

        int nextCap = current is null ? 16 : Math.Max(current.Length * 2, required);
        Entry[] grown = ArrayPool<Entry>.Shared.Rent(nextCap);
        if (current is not null)
        {
            current.AsSpan(0, _count).CopyTo(grown);
            ArrayPool<Entry>.Shared.Return(current, clearArray: true);
        }
        _entries = grown;
    }

    private static int ComputeHash(ReadOnlySpan<byte> bytes)
    {
        var hc = new HashCode();
        hc.AddBytes(bytes);
        return hc.ToHashCode();
    }
}

[StructLayout(LayoutKind.Auto)]
internal struct PooledExtraBitStack : IDisposable
{
    private ulong[]? _words;
    private int _wordCountPerSection;
    private int _frameStride;

    public PooledExtraBitStack(int targetCount)
    {
        if (targetCount > 64)
        {
            _wordCountPerSection = (targetCount + 63) >> 6;
            _frameStride = _wordCountPerSection * 2;
            _words = ArrayPool<ulong>.Shared.Rent(16 * _frameStride);
        }
    }

    public readonly bool IsActive => _wordCountPerSection > 0;
    public readonly int WordCountPerSection => _wordCountPerSection;

    public void PrepareFrame(int frameIndex)
    {
        int needed = (frameIndex + 1) * _frameStride;
        ulong[]? words = _words;
        if (words is null || needed > words.Length)
        {
            int nextLen = words is null ? Math.Max(needed, 16 * _frameStride) : Math.Max(needed, words.Length * 2);
            ulong[] grown = ArrayPool<ulong>.Shared.Rent(nextLen);
            if (words is not null)
            {
                words.AsSpan(0, frameIndex * _frameStride).CopyTo(grown);
                ArrayPool<ulong>.Shared.Return(words, clearArray: true);
            }
            _words = words = grown;
        }
        words.AsSpan(frameIndex * _frameStride, _frameStride).Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void SetTargetBit(int frameIndex, int targetIndex) =>
        _words![frameIndex * _frameStride + (targetIndex >> 6)] |= 1UL << (targetIndex & 63);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void SetAncestorBit(int frameIndex, int targetIndex) =>
        _words![frameIndex * _frameStride + _wordCountPerSection + (targetIndex >> 6)] |= 1UL << (targetIndex & 63);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool GetAncestorBit(int frameIndex, int targetIndex) =>
        (_words![frameIndex * _frameStride + _wordCountPerSection + (targetIndex >> 6)] & (1UL << (targetIndex & 63))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ulong GetTargetWord(int frameIndex, int wordIndex) =>
        _words![frameIndex * _frameStride + wordIndex];

    public void Dispose()
    {
        ulong[]? words = _words;
        if (words is not null)
        {
            _words = null;
            _wordCountPerSection = 0;
            _frameStride = 0;
            ArrayPool<ulong>.Shared.Return(words, clearArray: true);
        }
    }
}
