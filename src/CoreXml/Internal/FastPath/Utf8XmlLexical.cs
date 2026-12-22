using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Internal;

/// <summary>
/// Shared zero-allocation UTF-8 XML lexical scanners, 64-bit attribute Bloom mask hashing,
/// and namespace-declaration predicates reused across <see cref="Utf8XmlReader"/>,
/// <see cref="FastXmlReader"/>, <c>XmlByteReader</c>, and <see cref="Utf8XmlWriter"/>.
/// </summary>
internal static class Utf8XmlLexical
{
    /// <summary>
    /// Returns the index of the first byte in <paramref name="span"/> that is not XML 1.0 whitespace
    /// (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>), or <c>-1</c> if <paramref name="span"/> is empty or all whitespace.
    /// Fast-paths 0/1-byte runs and short suffixes to avoid vector setup overhead.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonXmlSpace(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty) return -1;
        if (!Utf8XmlPrimitives.IsXmlSpace(span[0])) return 0;
        if (span.Length == 1) return -1;
        if (!Utf8XmlPrimitives.IsXmlSpace(span[1])) return 1;
        return XmlByteScan.IndexOfNonSpace(span);
    }

    /// <summary>
    /// Returns the number of leading XML 1.0 whitespace bytes in <paramref name="span"/> (<c>0..span.Length</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int SkipXmlSpace(ReadOnlySpan<byte> span)
    {
        int index = IndexOfNonXmlSpace(span);
        return index < 0 ? span.Length : index;
    }

    /// <summary>
    /// Scans and validates a leading ASCII XML QName (at most one <c>':'</c> separating valid ASCII NCNames).
    /// Returns the scanned byte length (<c>&gt;= 1</c>) on success, or <c>-1</c> if the span starts with a
    /// non-ASCII-NCNameStart byte, contains a non-ASCII byte, has an invalid/duplicate colon, or terminates mid-prefix/local-name.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ScanAsciiQName(ReadOnlySpan<byte> span, out int colonIndex)
    {
        colonIndex = -1;
        int len = span.Length;
        if (len == 0)
            return -1;

        ref byte ptr = ref MemoryMarshal.GetReference(span);
        if (!XmlNameCharacters.IsAsciiNcNameStartByte(ptr))
            return -1;

        int q = 1;
        int localColon = -1;
        while ((uint)q < (uint)len)
        {
            byte b = Unsafe.Add(ref ptr, q);
            if (XmlNameCharacters.IsAsciiNcNameCharacterByte(b))
            {
                q++;
                continue;
            }
            if (b == (byte)':')
            {
                if (localColon >= 0)
                    return -1;
                localColon = q;
                q++;
                if ((uint)q >= (uint)len || !XmlNameCharacters.IsAsciiNcNameStartByte(Unsafe.Add(ref ptr, q)))
                    return -1;
                q++;
                continue;
            }
            if (b >= 0x80)
                return -1;
            break;
        }

        colonIndex = localColon;
        return q;
    }

    /// <summary>Computes a 2-bit 64-bit Bloom filter mask for duplicate-attribute pre-screening.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ComputeAttributeBloomMask(ReadOnlySpan<byte> name)
    {
        int len = name.Length;
        if (len == 0) return 1UL;
        uint b0 = name[0];
        uint bLast = name[len - 1];
        uint bMid = name[len >> 1];
        uint h1 = (b0 * 31u) ^ (bLast * 131u) ^ (uint)len;
        uint h2 = (bMid * 37u) ^ (b0 * 17u) ^ ((uint)len * 7u);
        return (1UL << (int)(h1 & 63u)) | (1UL << (int)(h2 & 63u));
    }

    /// <summary>
    /// Computes the bit-for-bit identical 2-bit 64-bit Bloom filter mask for an ASCII UTF-16 attribute name.
    /// Callers must verify <see cref="System.Text.Ascii.IsValid(ReadOnlySpan{char})"/> before combining with UTF-8 masks.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ComputeAsciiAttributeBloomMask(ReadOnlySpan<char> name)
    {
        int len = name.Length;
        if (len == 0) return 1UL;
        uint b0 = name[0];
        uint bLast = name[len - 1];
        uint bMid = name[len >> 1];
        uint h1 = (b0 * 31u) ^ (bLast * 131u) ^ (uint)len;
        uint h2 = (bMid * 37u) ^ (b0 * 17u) ^ ((uint)len * 7u);
        return (1UL << (int)(h1 & 63u)) | (1UL << (int)(h2 & 63u));
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="name"/> is <c>xmlns</c> or starts with <c>xmlns:</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsNamespaceDeclarationName(ReadOnlySpan<byte> name) =>
        name.Length == 5
            ? name.SequenceEqual("xmlns"u8)
            : name.Length > 5 && name[5] == (byte)':' && name[..5].SequenceEqual("xmlns"u8);

    /// <summary>Returns <see langword="true"/> if <paramref name="name"/> starts with <c>xmlns:</c> and has a non-empty local prefix.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsPrefixedNamespaceDeclarationName(ReadOnlySpan<byte> name) =>
        name.Length > 6 && name[..6].SequenceEqual("xmlns:"u8);
}
