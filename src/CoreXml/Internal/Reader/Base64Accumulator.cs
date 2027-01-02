using System.Buffers;

namespace CoreXml.Internal.Reader;

/// <summary>
/// Synchronous, owning scratch for a binary-capable <see cref="CoreXmlReader"/> that pulls already-decoded
/// binary chunks from <see cref="CoreXmlReader.ReadElementContentAsBase64"/> / <see cref="CoreXmlReader.ReadContentAsBase64"/>.
/// A full segment is never recopied during growth, and the final array belongs to the caller.
/// Distinct from UTF-8 streaming Base64 decoders (<c>StreamingBase64Decoder</c> for XSD <c>xs:base64Binary</c>
/// async deserialization, and <c>IncrementalBase64Hasher</c> in <c>CoreXml.Cryptography</c>).
/// </summary>
internal ref struct Base64Accumulator
{
    private const int InitialSize = 8192;
    private const int MaximumSize = 1024 * 1024;
    private const int ProbeSize = 4096;

    private byte[]? _current;
    private byte[][]? _full;
    private int _count;
    private int _used;
    private int _total;

    internal static byte[] ReadElement(CoreXmlReader reader)
    {
        Base64Accumulator buffer = default;
        try
        {
            buffer.Read(reader, element: true);
            return buffer.ToArray();
        }
        finally { buffer.Dispose(); }
    }

    internal void ReadContent(CoreXmlReader reader) => Read(reader, element: false);

    private void Read(CoreXmlReader reader, bool element)
    {
        _current ??= ArrayPool<byte>.Shared.Rent(InitialSize);
        while (true)
        {
            int remaining = _current.Length - _used;
            if (remaining == 0)
            {
                if (!ReadNextSegment(reader, element)) return;
                continue;
            }

            // A short read is not EOF. Keep calling the same reader method
            // without inspecting any node properties until it returns zero.
            int read = ReadBlock(reader, element, _current, _used, remaining);
            if (read == 0) return;
            _used += read;
            _total += read;
        }
    }

    private readonly int ReadBlock(CoreXmlReader reader, bool element, byte[] buffer, int offset, int count)
    {
        int read = element
            ? reader.ReadElementContentAsBase64(buffer, offset, count)
            : reader.ReadContentAsBase64(buffer, offset, count);
        if ((uint)read > (uint)count)
            throw new InvalidOperationException("The XML reader returned an invalid binary byte count.");
        if (read > Array.MaxLength - _total)
            throw new OverflowException("The decoded XML content exceeds the maximum array length.");
        return read;
    }

    private bool ReadNextSegment(CoreXmlReader reader, bool element)
    {
        // Exact boundaries are common for attachments. Only acquire the next
        // large segment if a small probe actually yielded more payload.
        byte[] probe = ArrayPool<byte>.Shared.Rent(ProbeSize);
        try
        {
            int read = ReadBlock(reader, element, probe, 0, ProbeSize);
            if (read == 0) return false;

            if (_full is null || _count == _full.Length)
            {
                byte[][] next = ArrayPool<byte[]>.Shared.Rent(Math.Max(16, _count * 2));
                byte[][]? oldFull = _full;
                if (oldFull is not null)
                {
                    oldFull.AsSpan(0, _count).CopyTo(next);
                    _full = next;
                    ArrayPool<byte[]>.Shared.Return(oldFull, clearArray: true);
                }
                else
                {
                    _full = next;
                }
            }

            byte[] segment = ArrayPool<byte>.Shared.Rent(Math.Min(_total, MaximumSize));
            _full[_count++] = _current!;
            _current = segment;
            probe.AsSpan(0, read).CopyTo(segment);
            _used = read;
            _total += read;
            return true;
        }
        finally { ZeroingArrayPool.Return(probe); }
    }

    internal readonly byte[] ToArray()
    {
        if (_total == 0) return [];
        byte[] result = new byte[_total];
        Span<byte> tail = result;
        for (int i = 0; i < _count; i++)
        {
            byte[] segment = _full![i];
            segment.AsSpan().CopyTo(tail);
            tail = tail[segment.Length..];
        }
        _current.AsSpan(0, _used).CopyTo(tail);
        return result;
    }

    public void Dispose()
    {
        byte[]? current = _current;
        byte[][]? full = _full;
        int count = _count;
        this = default;

        try
        {
            if (current is not null) ZeroingArrayPool.Return(current);
        }
        finally
        {
            if (full is not null)
            {
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        byte[] seg = full[i];
                        full[i] = null!;
                        if (seg is not null) ZeroingArrayPool.Return(seg);
                    }
                }
                finally
                {
                    ArrayPool<byte[]>.Shared.Return(full, clearArray: true);
                }
            }
        }
    }
}
