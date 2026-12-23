using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace CoreXml.Cryptography;

/// <summary>
/// Compact slice pointing into a <see cref="Utf8ByteArena"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct ArenaSlice(int offset, int length)
{
    public static ArenaSlice Empty => default;

    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public bool IsEmpty => Length == 0;
}

/// <summary>
/// Zero-string pooled UTF-8 byte arena with mark/rewind semantics for bounded XML security scanning and canonicalization.
/// Always zeroes rented storage on dispose or growth.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct Utf8ByteArena : IDisposable
{
    private byte[]? _buffer;
    private int _written;
    private int _highWater;
    private readonly int _maxBytes;

    public Utf8ByteArena(int initialCapacity, int maxBytes)
    {
        int cap = Math.Clamp(initialCapacity, 256, Math.Max(256, maxBytes));
        _buffer = ArrayPool<byte>.Shared.Rent(cap);
        _written = 0;
        _highWater = 0;
        _maxBytes = maxBytes;
    }

    internal readonly int HighWaterMark => _highWater;

    public readonly int Mark() => _written;

    public void Rewind(int mark)
    {
        if (mark < 0 || mark > _written)
            throw new ArgumentOutOfRangeException(nameof(mark));
        _written = mark;
    }

    public readonly ReadOnlySpan<byte> GetSpan(ArenaSlice slice) =>
        slice.Length == 0 ? ReadOnlySpan<byte>.Empty : _buffer.AsSpan(slice.Offset, slice.Length);

    public ArenaSlice Append(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return ArenaSlice.Empty;

        EnsureCapacity(data.Length);
        int start = _written;
        data.CopyTo(_buffer.AsSpan(start));
        _written += data.Length;
        if (_written > _highWater) _highWater = _written;
        return new ArenaSlice(start, data.Length);
    }

    public ArenaSlice Append(ReadOnlySequence<byte> sequence)
    {
        if (sequence.IsEmpty)
            return ArenaSlice.Empty;

        int len = checked((int)sequence.Length);
        EnsureCapacity(len);
        int start = _written;
        sequence.CopyTo(_buffer.AsSpan(start, len));
        _written += len;
        if (_written > _highWater) _highWater = _written;
        return new ArenaSlice(start, len);
    }

    public ArenaSlice AppendName(ref Utf8XmlReader reader) =>
        reader.HasNameSequence ? Append(reader.NameSequence) : Append(reader.NameSpan);

    public ArenaSlice AppendPrefix(ref Utf8XmlReader reader)
    {
        if (!reader.HasNameSequence)
            return Append(reader.PrefixSpan);

        // Single scan of full name sequence for ':'
        ReadOnlySequence<byte> nameSeq = reader.NameSequence;
        int colon = FindColonInSequence(nameSeq);
        return colon < 0 ? ArenaSlice.Empty : Append(nameSeq.Slice(0, colon));
    }

    public ArenaSlice AppendLocalName(ref Utf8XmlReader reader)
    {
        if (!reader.HasNameSequence)
            return Append(reader.LocalNameSpan);

        ReadOnlySequence<byte> nameSeq = reader.NameSequence;
        int colon = FindColonInSequence(nameSeq);
        return colon < 0 ? Append(nameSeq) : Append(nameSeq.Slice(colon + 1));
    }

    /// <summary>
    /// Appends the normalized/unescaped UTF-8 value of the current reader token into the arena.
    /// </summary>
    public ArenaSlice AppendNormalizedValue(ref Utf8XmlReader reader)
    {
        if (!reader.ValueIsEscaped)
            return reader.HasValueSequence ? Append(reader.ValueSequence) : Append(reader.ValueSpan);

        long rawLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (rawLen == 0)
            return ArenaSlice.Empty;
        if (rawLen > _maxBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

        int ilen = (int)rawLen;
        EnsureCapacity(ilen);
        int start = _written;
        if (!reader.TryCopyValueTo(_buffer.AsSpan(start, ilen), out int written))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_MALFORMED_XML");

        _written += written;
        if (_written > _highWater) _highWater = _written;
        return new ArenaSlice(start, written);
    }

    public readonly bool Equals(ArenaSlice slice, ReadOnlySpan<byte> expected) =>
        GetSpan(slice).SequenceEqual(expected);

    public readonly bool Equals(ArenaSlice a, ArenaSlice b) =>
        GetSpan(a).SequenceEqual(GetSpan(b));

    public readonly int Compare(ArenaSlice a, ArenaSlice b) =>
        GetSpan(a).SequenceCompareTo(GetSpan(b));

    /// <summary>
    /// Resolves <paramref name="prefix"/> in <paramref name="nsResolver"/> and appends the resolved UTF-8 URI into this arena,
    /// failing closed with <c>CXML_SEC_UNBOUND_PREFIX</c> when the prefix is unbound.
    /// </summary>
    public ArenaSlice ResolveNamespace(Utf8XmlNamespaceResolver nsResolver, ArenaSlice prefix, bool isAttribute)
    {
        if (!nsResolver.TryLookupNamespace(GetSpan(prefix), isAttribute, out ReadOnlySpan<byte> uri))
            throw XmlSecurityException.Create(XmlSecurityFailureKind.InvalidInput, "CXML_SEC_UNBOUND_PREFIX");
        return uri.IsEmpty ? ArenaSlice.Empty : Append(uri);
    }

    public void Dispose()
    {
        byte[]? buf = _buffer;
        if (buf is not null)
        {
            _buffer = null;
            int toZero = Math.Min(Math.Max(_written, _highWater), buf.Length);
            CryptographicOperations.ZeroMemory(buf.AsSpan(0, toZero));
            ArrayPool<byte>.Shared.Return(buf, clearArray: true);
            _written = 0;
            _highWater = 0;
        }
    }

    private void EnsureCapacity(int additionalBytes)
    {
        long requiredLong = (long)_written + additionalBytes;
        if (requiredLong > _maxBytes)
            throw XmlSecurityException.Create(XmlSecurityFailureKind.LimitExceeded, "CXML_SEC_LIMIT_DECODED_CHARS");

        int required = (int)requiredLong;
        byte[] current = _buffer!;
        if (required <= current.Length)
            return;

        long doubled = Math.Max((long)current.Length * 2, required);
        int nextSize = (int)Math.Min(doubled, _maxBytes);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
        current.AsSpan(0, _written).CopyTo(grown);
        int toZero = Math.Min(Math.Max(_written, _highWater), current.Length);
        CryptographicOperations.ZeroMemory(current.AsSpan(0, toZero));
        ArrayPool<byte>.Shared.Return(current, clearArray: true);
        _buffer = grown;
        _highWater = _written;
    }

    private static int FindColonInSequence(ReadOnlySequence<byte> seq)
    {
        int offset = 0;
        foreach (ReadOnlyMemory<byte> segment in seq)
        {
            int idx = segment.Span.IndexOf((byte)':');
            if (idx >= 0)
                return offset + idx;
            offset += segment.Length;
        }
        return -1;
    }
}
