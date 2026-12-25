using System.Buffers;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Trivia;

/// <summary>12-byte flat node record stored in <see cref="XmlTriviaDocument"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NodeRecord
{
    private const int KindShift = 29;
    private const int DataMask = (1 << KindShift) - 1;

    public int Start;
    public int Length;
    public int KindAndData;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NodeRecord(int start, int length, XmlTriviaNodeKind kind, int dataIndex)
    {
        Start = start;
        Length = length;
        KindAndData = (((int)kind - 1) << KindShift) | (dataIndex & DataMask);
    }

    public readonly XmlTriviaNodeKind Kind
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (XmlTriviaNodeKind)(((uint)KindAndData >> KindShift) + 1u);
    }

    public readonly int DataIndex
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => KindAndData & DataMask;
    }

    public readonly XmlTriviaSpan FullSpan
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(Start, Length);
    }
}

/// <summary>28-byte flat element record stored in <see cref="XmlTriviaDocument"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ElementRecord
{
    public const int FlagSelfClosing = 1 << 31;
    public const int FlagSingleSpaceClose = 1 << 30;
    public const int FlagHasRareTrivia = 1 << 29;
    public const int NameLengthMask = (1 << 29) - 1;
    public const ushort CountOverflowSentinel = 0xFFFF;

    public int NodeIndex;
    public int ParentElement;
    public int NameLengthAndFlags;
    public int OpenTagLength;
    public int AttrStart;
    public int ChildStart;
    public uint PackedCounts;

    public readonly bool IsSelfClosing
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (NameLengthAndFlags & FlagSelfClosing) != 0;
    }

    public readonly bool HasSingleSpaceClose
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (NameLengthAndFlags & FlagSingleSpaceClose) != 0;
    }

    public readonly bool HasRareTrivia
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (NameLengthAndFlags & FlagHasRareTrivia) != 0;
    }

    public readonly int NameLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => NameLengthAndFlags & NameLengthMask;
    }

    public readonly int RawAttrCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (int)(PackedCounts >> 16);
    }

    public readonly int RawChildCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (int)(PackedCounts & 0xFFFFu);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackCounts(int attrCount, int childCount)
    {
        uint hi = attrCount >= CountOverflowSentinel ? CountOverflowSentinel : (uint)attrCount;
        uint lo = childCount >= CountOverflowSentinel ? CountOverflowSentinel : (uint)childCount;
        return (hi << 16) | lo;
    }
}

/// <summary>20-byte flat attribute record stored in <see cref="XmlTriviaDocument"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AttributeRecord
{
    private const int SingleQuoteFlag = 1 << 31;
    private const int NameLengthMask = 0x7FFF_FFFF;

    public int LeadingStart;
    public int NameStart;
    public int NameLengthAndQuote;
    public int RawValueStart;
    public int RawValueLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AttributeRecord(int leadingStart, int nameStart, int nameLength, byte quoteByte, int rawValueStart, int rawValueLength)
    {
        LeadingStart = leadingStart;
        NameStart = nameStart;
        NameLengthAndQuote = quoteByte == (byte)'\'' ? (nameLength | SingleQuoteFlag) : nameLength;
        RawValueStart = rawValueStart;
        RawValueLength = rawValueLength;
    }

    public readonly int NameLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => NameLengthAndQuote & NameLengthMask;
    }

    public readonly char QuoteChar
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (NameLengthAndQuote & SingleQuoteFlag) != 0 ? '\'' : '"';
    }

    public readonly XmlTriviaSpan FullSpan => new(LeadingStart, (RawValueStart + RawValueLength + 1) - LeadingStart);
    public readonly XmlTriviaSpan LeadingTriviaSpan => new(LeadingStart, NameStart - LeadingStart);
    public readonly XmlTriviaSpan NameSpan => new(NameStart, NameLength);
    public readonly XmlTriviaSpan EqualsTriviaSpan => new(NameStart + NameLength, (RawValueStart - 1) - (NameStart + NameLength));
    public readonly XmlTriviaSpan RawValueSpan => new(RawValueStart, RawValueLength);
    public readonly XmlTriviaSpan ValueWithQuotesSpan => new(RawValueStart - 1, RawValueLength + 2);
}

/// <summary>12-byte metadata record for a processing instruction node.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct PiRecord(int targetLength, int dataStart, int dataLength)
{
    public readonly int TargetLength = targetLength;
    public readonly int DataStart = dataStart;
    public readonly int DataLength = dataLength;
}

/// <summary>Stores non-standard open-tag closing trivia or close-tag spans only when an element needs them.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct RareElementTrivia(
    int OpenTagClosingTriviaStart,
    int CloseTagStart,
    int CloseTagNameLength);

/// <summary>Metadata record for the optional XML declaration.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DeclarationRecord(
    XmlTriviaSpan FullSpan,
    XmlTriviaSpan VersionSpan,
    char VersionQuoteChar,
    XmlTriviaSpan EncodingSpan,
    char? EncodingQuoteChar,
    XmlTriviaSpan StandaloneSpan,
    char? StandaloneQuoteChar);

/// <summary>Zero-overhead pooled growable list for unmanaged structs used during single-pass scanning.</summary>
internal struct PooledList<T> : IDisposable where T : unmanaged
{
    private T[]? _array;
    private int _count;

    public PooledList(int initialCapacity)
    {
        _array = initialCapacity > 0 ? ArrayPool<T>.Shared.Rent(initialCapacity) : null;
        _count = 0;
    }

    public int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => _count;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _count = value;
    }

    public readonly ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref _array![index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        T[]? arr = _array;
        int count = _count;
        if (arr is null || (uint)count >= (uint)arr.Length)
        {
            Grow(count + 1);
            arr = _array!;
        }

        arr[count] = item;
        _count = count + 1;
    }

    public void AddRange(ReadOnlySpan<T> items)
    {
        if (items.IsEmpty)
        {
            return;
        }

        int count = _count;
        int required = count + items.Length;
        T[]? arr = _array;
        if (arr is null || required > arr.Length)
        {
            Grow(required);
            arr = _array!;
        }

        items.CopyTo(arr.AsSpan(count));
        _count = required;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<T> AsSpan(int start, int length) =>
        length == 0 ? [] : _array.AsSpan(start, length);

    public readonly T[] ToArray()
    {
        int count = _count;
        if (count == 0)
        {
            return [];
        }

        var result = new T[count];
        Array.Copy(_array!, 0, result, 0, count);
        return result;
    }

    private void Grow(int required)
    {
        T[]? old = _array;
        int nextCap = old is null ? Math.Max(required, 16) : Math.Max(required, old.Length * 2);
        T[] rented = ArrayPool<T>.Shared.Rent(nextCap);
        if (old is not null)
        {
            Array.Copy(old, 0, rented, 0, _count);
            ArrayPool<T>.Shared.Return(old, clearArray: true);
        }

        _array = rented;
    }

    public void Dispose()
    {
        T[]? arr = _array;
        if (arr is not null)
        {
            _array = null;
            _count = 0;
            ArrayPool<T>.Shared.Return(arr, clearArray: true);
        }
    }
}

/// <summary>Single contiguous doubling byte arena for <see cref="XmlSpanPatcher"/> edit payloads.</summary>
internal struct PatchArena
{
    private byte[]? _buffer;
    private int _length;

    public readonly int Length => _length;

    public void Rollback(int savedLength) => _length = savedLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ReadOnlySpan<byte> Slice(int offset, int length) =>
        length == 0 ? [] : _buffer.AsSpan(offset, length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int WriteByte(byte value)
    {
        EnsureCapacity(1);
        _buffer![_length++] = value;
        return 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return 0;
        }

        EnsureCapacity(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
        return bytes.Length;
    }

    public int WriteUtf8(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return 0;
        }

        int byteCount = XmlTriviaTextCodec.EncodeStrictUtf8Length(text);
        EnsureCapacity(byteCount);
        int written = XmlTriviaTextCodec.EncodeStrictUtf8Into(text, _buffer.AsSpan(_length, byteCount));
        _length += written;
        return written;
    }

    private void EnsureCapacity(int additional)
    {
        byte[]? buf = _buffer;
        int required = checked(_length + additional);
        if (buf is not null && required <= buf.Length)
        {
            return;
        }

        int currentCap = buf?.Length ?? 0;
        int nextCap = currentCap == 0 ? Math.Max(256, required) : Math.Max(required, currentCap * 2);
        var grown = new byte[nextCap];
        if (buf is not null && _length > 0)
        {
            Buffer.BlockCopy(buf, 0, grown, 0, _length);
        }

        _buffer = grown;
    }
}

/// <summary>Zero-overhead IBufferWriter that copies directly into an exact-sized <see cref="byte"/> array.</summary>
internal struct FixedByteArrayWriter(byte[] target) : IBufferWriter<byte>
{
    private int _offset;

    public readonly int WrittenCount => _offset;

    public void Advance(int count) => _offset += count;

    public readonly Memory<byte> GetMemory(int sizeHint = 0) => target.AsMemory(_offset);

    public readonly Span<byte> GetSpan(int sizeHint = 0) => target.AsSpan(_offset);

    public void Write(ReadOnlySpan<byte> data)
    {
        if (!data.IsEmpty)
        {
            data.CopyTo(target.AsSpan(_offset));
            _offset += data.Length;
        }
    }
}

internal sealed class NodeListView(XmlTriviaDocument owner, int[] indices, int start, int count, int parentElementIndex) : IReadOnlyList<XmlTriviaNode>
{
    public int Count => count;

    public XmlTriviaNode this[int index]
    {
        get
        {
            if ((uint)index >= (uint)count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return owner.MaterializeNode(indices[start + index], parentElementIndex);
        }
    }

    public IEnumerator<XmlTriviaNode> GetEnumerator()
    {
        for (int i = 0; i < count; i++)
        {
            yield return owner.MaterializeNode(indices[start + i], parentElementIndex);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class AttributeListView(XmlTriviaDocument owner, int parentElementIndex, int start, int count) : IReadOnlyList<XmlTriviaAttribute>
{
    public int Count => count;

    public XmlTriviaAttribute this[int index]
    {
        get
        {
            if ((uint)index >= (uint)count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return owner.MaterializeAttribute(start + index, parentElementIndex);
        }
    }

    public IEnumerator<XmlTriviaAttribute> GetEnumerator()
    {
        for (int i = 0; i < count; i++)
        {
            yield return owner.MaterializeAttribute(start + i, parentElementIndex);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
