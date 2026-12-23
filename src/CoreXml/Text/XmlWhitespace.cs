using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>
/// General-purpose XML 1.0 whitespace (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>)
/// classification, trimming, replacement, collapse, and removal helpers.
/// </summary>
public static class XmlWhitespace
{
    /// <summary>Shared vectorized search table for XML 1.0 UTF-8 whitespace bytes (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>).</summary>
    public static SearchValues<byte> Utf8SearchValues => Utf8XmlPrimitives.XmlWhitespaceBytes;

    /// <summary>Shared vectorized search table for XML 1.0 UTF-16 whitespace characters (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>).</summary>
    public static SearchValues<char> CharSearchValues => Utf8XmlPrimitives.XmlWhitespaceChars;

    /// <summary>Returns <see langword="true"/> if <paramref name="utf8Value"/> is empty or contains only XML 1.0 whitespace bytes.</summary>
    public static bool IsAllXmlWhitespace(ReadOnlySpan<byte> utf8Value) =>
        !utf8Value.ContainsAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is empty or contains only XML 1.0 whitespace characters.</summary>
    public static bool IsAllXmlWhitespace(ReadOnlySpan<char> value) =>
        !value.ContainsAnyExcept(Utf8XmlPrimitives.XmlWhitespaceChars);

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is an XML 1.0 whitespace character (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, or <c>#xD</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsXmlWhitespace(char value) => value is ' ' or '\t' or '\n' or '\r';

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is an XML 1.0 whitespace byte (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, or <c>0x0D</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsXmlWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r';

    /// <summary>Trims leading and trailing XML 1.0 whitespace characters from <paramref name="value"/>.</summary>
    public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> value) =>
        value.Trim(" \t\r\n");

    /// <summary>Trims leading and trailing XML 1.0 whitespace bytes from <paramref name="utf8Value"/>.</summary>
    public static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> utf8Value) =>
        Utf8XmlPrimitives.TrimXmlSpace(utf8Value);

    /// <summary>
    /// Replaces XML 1.0 tab (<c>#x9</c>), line feed (<c>#xA</c>), and carriage return (<c>#xD</c>) characters
    /// with space (<c>#x20</c>) without collapsing runs or trimming. Returns <paramref name="value"/> unchanged when no replacement is needed.
    /// </summary>
    public static string Replace(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return value;

        int first = value.AsSpan().IndexOfAny('\t', '\n', '\r');
        if (first < 0)
            return value;

        return string.Create(value.Length, (value, first), static (dest, state) =>
        {
            ReadOnlySpan<char> src = state.value.AsSpan();
            int pos = state.first;
            if (pos > 0)
                src[..pos].CopyTo(dest);

            ref ushort srcRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(src));
            ref ushort dstRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(dest));
            int length = src.Length;

            if (Vector512.IsHardwareAccelerated && length - pos >= Vector512<ushort>.Count)
            {
                Vector512<ushort> tab = Vector512.Create((ushort)'\t');
                Vector512<ushort> cr = Vector512.Create((ushort)'\r');
                Vector512<ushort> space = Vector512.Create((ushort)' ');
                for (; pos <= length - Vector512<ushort>.Count; pos += Vector512<ushort>.Count)
                {
                    Vector512<ushort> v = Vector512.LoadUnsafe(ref srcRef, (nuint)pos);
                    Vector512<ushort> mask = Vector512.LessThanOrEqual(v - tab, Vector512<ushort>.One) | Vector512.Equals(v, cr);
                    Vector512.ConditionalSelect(mask, space, v).StoreUnsafe(ref dstRef, (nuint)pos);
                }
            }

            if (Vector256.IsHardwareAccelerated && length - pos >= Vector256<ushort>.Count)
            {
                Vector256<ushort> tab = Vector256.Create((ushort)'\t');
                Vector256<ushort> cr = Vector256.Create((ushort)'\r');
                Vector256<ushort> space = Vector256.Create((ushort)' ');
                for (; pos <= length - Vector256<ushort>.Count; pos += Vector256<ushort>.Count)
                {
                    Vector256<ushort> v = Vector256.LoadUnsafe(ref srcRef, (nuint)pos);
                    Vector256<ushort> mask = Vector256.LessThanOrEqual(v - tab, Vector256<ushort>.One) | Vector256.Equals(v, cr);
                    Vector256.ConditionalSelect(mask, space, v).StoreUnsafe(ref dstRef, (nuint)pos);
                }
            }

            if (Vector128.IsHardwareAccelerated && length - pos >= Vector128<ushort>.Count)
            {
                Vector128<ushort> tab = Vector128.Create((ushort)'\t');
                Vector128<ushort> cr = Vector128.Create((ushort)'\r');
                Vector128<ushort> space = Vector128.Create((ushort)' ');
                for (; pos <= length - Vector128<ushort>.Count; pos += Vector128<ushort>.Count)
                {
                    Vector128<ushort> v = Vector128.LoadUnsafe(ref srcRef, (nuint)pos);
                    Vector128<ushort> mask = Vector128.LessThanOrEqual(v - tab, Vector128<ushort>.One) | Vector128.Equals(v, cr);
                    Vector128.ConditionalSelect(mask, space, v).StoreUnsafe(ref dstRef, (nuint)pos);
                }
            }

            for (; pos < length; pos++)
            {
                ushort c = Unsafe.Add(ref srcRef, pos);
                Unsafe.Add(ref dstRef, pos) = c is '\t' or '\n' or '\r' ? (ushort)' ' : c;
            }
        });
    }

    /// <summary>
    /// Collapses XML 1.0 whitespace per XML 1.0 §3.3.3, XSD <c>whiteSpace="collapse"</c>, and XPath <c>normalize-space()</c>:
    /// replaces <c>#x9</c>/<c>#xA</c>/<c>#xD</c> with <c>#x20</c>, strips leading and trailing whitespace, and collapses
    /// internal runs to a single <c>#x20</c>. Returns <paramref name="value"/> unchanged when already normalized.
    /// </summary>
    public static string Collapse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return string.Empty;

        ReadOnlySpan<char> trimmed = Trim(value.AsSpan());
        if (trimmed.IsEmpty)
            return string.Empty;

        if (trimmed.IndexOfAny('\t', '\n', '\r') < 0 && trimmed.IndexOf("  ") < 0)
            return trimmed.Length == value.Length ? value : trimmed.ToString();

        return CollapseTrimmed(trimmed);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/>, removing XML 1.0 whitespace characters
    /// (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>). Overlapping buffers are supported only when
    /// <paramref name="destination"/> starts at or before <paramref name="source"/>.
    /// </summary>
    /// <returns>The number of non-whitespace characters written to <paramref name="destination"/>.</returns>
    public static int Remove(ReadOnlySpan<char> source, Span<char> destination)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, source.Length, nameof(destination));
        if (source.Overlaps(destination, out int elementOffset) && elementOffset > 0)
            throw new ArgumentException("Destination cannot overlap source at a higher offset.", nameof(destination));

        int i = 0;
        int written = 0;
        int length = source.Length;
        ref ushort srcRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(source));
        ref ushort dstRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(destination));

        if (Vector256.IsHardwareAccelerated && (Avx2.IsSupported || Avx512Vbmi2.VL.IsSupported) && length >= Vector256<ushort>.Count)
        {
            Vector256<ushort> tab = Vector256.Create((ushort)'\t');
            Vector256<ushort> cr = Vector256.Create((ushort)'\r');
            Vector256<ushort> space = Vector256.Create((ushort)' ');
            Vector128<byte>[] shuffle = CompactShuffle.Indices;

            for (; i <= length - Vector256<ushort>.Count; i += Vector256<ushort>.Count)
            {
                Vector256<ushort> block = Vector256.LoadUnsafe(ref srcRef, (nuint)i);
                Vector256<ushort> ws = Vector256.LessThanOrEqual(block - tab, Vector256<ushort>.One) |
                                       Vector256.Equals(block, cr) |
                                       Vector256.Equals(block, space);
                uint mask = ws.ExtractMostSignificantBits();
                if (mask == 0)
                {
                    block.StoreUnsafe(ref dstRef, (nuint)written);
                    written += Vector256<ushort>.Count;
                }
                else if (mask != 0xFFFF)
                {
                    uint loMask = (byte)mask;
                    if (loMask == 0)
                    {
                        block.GetLower().StoreUnsafe(ref dstRef, (nuint)written);
                        written += Vector128<ushort>.Count;
                    }
                    else if (loMask != 0xFF)
                    {
                        Vector128<byte> loPacked = Vector128.Shuffle(block.GetLower().AsByte(), shuffle[loMask]);
                        loPacked.AsUInt16().StoreUnsafe(ref dstRef, (nuint)written);
                        written += Vector128<ushort>.Count - BitOperations.PopCount(loMask);
                    }

                    uint hiMask = (byte)(mask >> 8);
                    if (hiMask == 0)
                    {
                        block.GetUpper().StoreUnsafe(ref dstRef, (nuint)written);
                        written += Vector128<ushort>.Count;
                    }
                    else if (hiMask != 0xFF)
                    {
                        Vector128<byte> hiPacked = Vector128.Shuffle(block.GetUpper().AsByte(), shuffle[hiMask]);
                        hiPacked.AsUInt16().StoreUnsafe(ref dstRef, (nuint)written);
                        written += Vector128<ushort>.Count - BitOperations.PopCount(hiMask);
                    }
                }
            }
        }

        if (Vector128.IsHardwareAccelerated && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported || Avx512Vbmi2.VL.IsSupported) &&
            length - i >= Vector128<ushort>.Count)
        {
            Vector128<ushort> tab = Vector128.Create((ushort)'\t');
            Vector128<ushort> cr = Vector128.Create((ushort)'\r');
            Vector128<ushort> space = Vector128.Create((ushort)' ');
            Vector128<byte>[] shuffle = CompactShuffle.Indices;

            for (; i <= length - Vector128<ushort>.Count; i += Vector128<ushort>.Count)
            {
                Vector128<ushort> block = Vector128.LoadUnsafe(ref srcRef, (nuint)i);
                Vector128<ushort> ws = Vector128.LessThanOrEqual(block - tab, Vector128<ushort>.One) |
                                       Vector128.Equals(block, cr) |
                                       Vector128.Equals(block, space);
                uint mask = ws.ExtractMostSignificantBits();
                if (mask == 0)
                {
                    block.StoreUnsafe(ref dstRef, (nuint)written);
                    written += Vector128<ushort>.Count;
                }
                else if (mask != 0xFF)
                {
                    Vector128<byte> packed = Vector128.Shuffle(block.AsByte(), shuffle[mask]);
                    packed.AsUInt16().StoreUnsafe(ref dstRef, (nuint)written);
                    written += Vector128<ushort>.Count - BitOperations.PopCount(mask);
                }
            }
        }

        for (; i < length; i++)
        {
            ushort c = Unsafe.Add(ref srcRef, i);
            if (c is not (' ' or '\t' or '\n' or '\r'))
                Unsafe.Add(ref dstRef, written++) = c;
        }

        return written;
    }

    private static class CompactShuffle
    {
        internal static readonly Vector128<byte>[] Indices = Create();

        private static Vector128<byte>[] Create()
        {
            var table = new Vector128<byte>[256];
            StackBuffer16<byte> lanesStorage = default;
            Span<byte> lanes = lanesStorage.AsSpan();
            for (int mask = 0; mask < table.Length; mask++)
            {
                lanes.Fill(0x80);
                int outIdx = 0;
                for (int j = 0; j < 8; j++)
                {
                    if ((mask & (1 << j)) != 0)
                        continue;
                    lanes[outIdx * 2] = (byte)(j * 2);
                    lanes[outIdx * 2 + 1] = (byte)(j * 2 + 1);
                    outIdx++;
                }
                table[mask] = Vector128.Create<byte>(lanes);
            }
            return table;
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/>, removing XML 1.0 whitespace bytes
    /// (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>) in a single SIMD pass.
    /// </summary>
    /// <returns>The number of non-whitespace bytes written to <paramref name="destination"/>.</returns>
    public static int Remove(ReadOnlySpan<byte> source, Span<byte> destination) =>
        XmlEncoding.RemoveXmlWhitespace(source, destination);

    private static string CollapseTrimmed(ReadOnlySpan<char> trimmed)
    {
        char[]? rented = null;
        try
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = trimmed.Length <= 256
                ? bufStorage.AsSpan()
                : (rented = ArrayPool<char>.Shared.Rent(trimmed.Length));

            int written = 0;
            bool lastWasSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (IsXmlWhitespace(c))
                {
                    if (!lastWasSpace)
                    {
                        buf[written++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    buf[written++] = c;
                    lastWasSpace = false;
                }
            }

            return new string(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }
}
