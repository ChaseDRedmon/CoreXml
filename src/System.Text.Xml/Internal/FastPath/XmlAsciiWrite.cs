using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal;

/// <summary>
/// Fused single-pass SIMD UTF-16 XML character validator, escape detector, and ASCII-to-UTF-8 narrower.
/// Validates XML 1.0 legality, ensures no XML escape or non-ASCII characters are present, and narrows
/// UTF-16 code units directly into UTF-8 bytes in one <see cref="Vector512{T}"/> / <see cref="Vector256{T}"/> /
/// <see cref="Vector128{T}"/> pass without intermediate passes.
/// </summary>
internal static class XmlAsciiWrite
{
    /// <summary>
    /// Validates and narrows the longest leading run of plain unescaped XML text ASCII characters
    /// (<c>0x09</c>, <c>0x0A</c>, and <c>0x20..0x7F</c> excluding <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>)
    /// from <paramref name="source"/> into <paramref name="destination"/>.
    /// Returns <c>0</c> immediately for spans shorter than 16 characters so short strings stay on their scalar fast path.
    /// </summary>
    internal static int ValidateAndNarrowPlainText(ReadOnlySpan<char> source, Span<byte> destination)
    {
        int limit = Math.Min(source.Length, destination.Length);
        if (limit < Vector128<byte>.Count)
            return 0;

        ref ushort src = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(source));
        ref byte dst = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            if (limit >= Vector512<byte>.Count)
            {
                Vector512<ushort> space = Vector512.Create((ushort)0x20);
                Vector512<ushort> span = Vector512.Create((ushort)0x5F);
                Vector512<ushort> tab = Vector512.Create((ushort)'\t');
                Vector512<ushort> amp = Vector512.Create((ushort)'&');
                Vector512<ushort> lt = Vector512.Create((ushort)'<');
                Vector512<ushort> gt = Vector512.Create((ushort)'>');

                while (i <= limit - Vector512<byte>.Count)
                {
                    Vector512<ushort> a = Vector512.LoadUnsafe(ref src, (nuint)i);
                    Vector512<ushort> b = Vector512.LoadUnsafe(ref src, (nuint)(i + Vector512<ushort>.Count));
                    if ((BadTextMask512(a, space, span, tab, amp, lt, gt) |
                         BadTextMask512(b, space, span, tab, amp, lt, gt)) != Vector512<ushort>.Zero)
                    {
                        break;
                    }

                    Vector512.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                    i += Vector512<byte>.Count;
                }
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            if (limit >= Vector256<byte>.Count)
            {
                Vector256<ushort> space = Vector256.Create((ushort)0x20);
                Vector256<ushort> span = Vector256.Create((ushort)0x5F);
                Vector256<ushort> tab = Vector256.Create((ushort)'\t');
                Vector256<ushort> amp = Vector256.Create((ushort)'&');
                Vector256<ushort> lt = Vector256.Create((ushort)'<');
                Vector256<ushort> gt = Vector256.Create((ushort)'>');

                while (i <= limit - Vector256<byte>.Count)
                {
                    Vector256<ushort> a = Vector256.LoadUnsafe(ref src, (nuint)i);
                    Vector256<ushort> b = Vector256.LoadUnsafe(ref src, (nuint)(i + Vector256<ushort>.Count));
                    if ((BadTextMask256(a, space, span, tab, amp, lt, gt) |
                         BadTextMask256(b, space, span, tab, amp, lt, gt)) != Vector256<ushort>.Zero)
                    {
                        break;
                    }

                    Vector256.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                    i += Vector256<byte>.Count;
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<ushort> space = Vector128.Create((ushort)0x20);
            Vector128<ushort> span = Vector128.Create((ushort)0x5F);
            Vector128<ushort> tab = Vector128.Create((ushort)'\t');
            Vector128<ushort> amp = Vector128.Create((ushort)'&');
            Vector128<ushort> lt = Vector128.Create((ushort)'<');
            Vector128<ushort> gt = Vector128.Create((ushort)'>');

            while (i <= limit - Vector128<byte>.Count)
            {
                Vector128<ushort> a = Vector128.LoadUnsafe(ref src, (nuint)i);
                Vector128<ushort> b = Vector128.LoadUnsafe(ref src, (nuint)(i + Vector128<ushort>.Count));
                if ((BadTextMask128(a, space, span, tab, amp, lt, gt) |
                     BadTextMask128(b, space, span, tab, amp, lt, gt)) != Vector128<ushort>.Zero)
                {
                    break;
                }

                Vector128.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                i += Vector128<byte>.Count;
            }

            if (i <= limit - Vector128<ushort>.Count)
            {
                Vector128<ushort> a = Vector128.LoadUnsafe(ref src, (nuint)i);
                if (BadTextMask128(a, space, span, tab, amp, lt, gt) == Vector128<ushort>.Zero)
                {
                    Vector128.Narrow(a, a).GetLower().StoreUnsafe(ref dst, (nuint)i);
                    i += Vector128<ushort>.Count;
                }
            }
        }

        for (; i < limit; i++)
        {
            ushort c = Unsafe.Add(ref src, i);
            if (!IsPlainTextAscii(c))
                break;
            Unsafe.Add(ref dst, i) = (byte)c;
        }

        return i;
    }

    /// <summary>
    /// Validates and narrows the longest leading run of plain unescaped XML attribute ASCII characters
    /// (<c>0x20..0x7F</c> excluding <c>"</c>, <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>)
    /// from <paramref name="source"/> into <paramref name="destination"/>.
    /// Returns <c>0</c> immediately for spans shorter than 16 characters so short strings stay on their scalar fast path.
    /// </summary>
    internal static int ValidateAndNarrowPlainAttribute(ReadOnlySpan<char> source, Span<byte> destination)
    {
        int limit = Math.Min(source.Length, destination.Length);
        if (limit < Vector128<byte>.Count)
            return 0;

        ref ushort src = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(source));
        ref byte dst = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            if (limit >= Vector512<byte>.Count)
            {
                Vector512<ushort> space = Vector512.Create((ushort)0x20);
                Vector512<ushort> span = Vector512.Create((ushort)0x5F);
                Vector512<ushort> quot = Vector512.Create((ushort)'"');
                Vector512<ushort> amp = Vector512.Create((ushort)'&');
                Vector512<ushort> lt = Vector512.Create((ushort)'<');
                Vector512<ushort> gt = Vector512.Create((ushort)'>');

                while (i <= limit - Vector512<byte>.Count)
                {
                    Vector512<ushort> a = Vector512.LoadUnsafe(ref src, (nuint)i);
                    Vector512<ushort> b = Vector512.LoadUnsafe(ref src, (nuint)(i + Vector512<ushort>.Count));
                    if ((BadAttrMask512(a, space, span, quot, amp, lt, gt) |
                         BadAttrMask512(b, space, span, quot, amp, lt, gt)) != Vector512<ushort>.Zero)
                    {
                        break;
                    }

                    Vector512.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                    i += Vector512<byte>.Count;
                }
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            if (limit >= Vector256<byte>.Count)
            {
                Vector256<ushort> space = Vector256.Create((ushort)0x20);
                Vector256<ushort> span = Vector256.Create((ushort)0x5F);
                Vector256<ushort> quot = Vector256.Create((ushort)'"');
                Vector256<ushort> amp = Vector256.Create((ushort)'&');
                Vector256<ushort> lt = Vector256.Create((ushort)'<');
                Vector256<ushort> gt = Vector256.Create((ushort)'>');

                while (i <= limit - Vector256<byte>.Count)
                {
                    Vector256<ushort> a = Vector256.LoadUnsafe(ref src, (nuint)i);
                    Vector256<ushort> b = Vector256.LoadUnsafe(ref src, (nuint)(i + Vector256<ushort>.Count));
                    if ((BadAttrMask256(a, space, span, quot, amp, lt, gt) |
                         BadAttrMask256(b, space, span, quot, amp, lt, gt)) != Vector256<ushort>.Zero)
                    {
                        break;
                    }

                    Vector256.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                    i += Vector256<byte>.Count;
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<ushort> space = Vector128.Create((ushort)0x20);
            Vector128<ushort> span = Vector128.Create((ushort)0x5F);
            Vector128<ushort> quot = Vector128.Create((ushort)'"');
            Vector128<ushort> amp = Vector128.Create((ushort)'&');
            Vector128<ushort> lt = Vector128.Create((ushort)'<');
            Vector128<ushort> gt = Vector128.Create((ushort)'>');

            while (i <= limit - Vector128<byte>.Count)
            {
                Vector128<ushort> a = Vector128.LoadUnsafe(ref src, (nuint)i);
                Vector128<ushort> b = Vector128.LoadUnsafe(ref src, (nuint)(i + Vector128<ushort>.Count));
                if ((BadAttrMask128(a, space, span, quot, amp, lt, gt) |
                     BadAttrMask128(b, space, span, quot, amp, lt, gt)) != Vector128<ushort>.Zero)
                {
                    break;
                }

                Vector128.Narrow(a, b).StoreUnsafe(ref dst, (nuint)i);
                i += Vector128<byte>.Count;
            }

            if (i <= limit - Vector128<ushort>.Count)
            {
                Vector128<ushort> a = Vector128.LoadUnsafe(ref src, (nuint)i);
                if (BadAttrMask128(a, space, span, quot, amp, lt, gt) == Vector128<ushort>.Zero)
                {
                    Vector128.Narrow(a, a).GetLower().StoreUnsafe(ref dst, (nuint)i);
                    i += Vector128<ushort>.Count;
                }
            }
        }

        for (; i < limit; i++)
        {
            ushort c = Unsafe.Add(ref src, i);
            if (!IsPlainAttributeAscii(c))
                break;
            Unsafe.Add(ref dst, i) = (byte)c;
        }

        return i;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsPlainTextAscii(ushort c) =>
        ((uint)(c - 0x20) <= 0x5F || (uint)(c - '\t') <= 1u) &&
        c is not ('&' or '<' or '>');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsPlainAttributeAscii(ushort c) =>
        (uint)(c - 0x20) <= 0x5F &&
        c is not ('"' or '&' or '<' or '>');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ushort> BadTextMask512(
        Vector512<ushort> c,
        Vector512<ushort> space,
        Vector512<ushort> span,
        Vector512<ushort> tab,
        Vector512<ushort> amp,
        Vector512<ushort> lt,
        Vector512<ushort> gt)
    {
        Vector512<ushort> plain = Vector512.LessThanOrEqual(c - space, span) |
                                  Vector512.LessThanOrEqual(c - tab, Vector512<ushort>.One);
        return ~plain | Vector512.Equals(c, amp) | Vector512.Equals(c, lt) | Vector512.Equals(c, gt);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> BadTextMask256(
        Vector256<ushort> c,
        Vector256<ushort> space,
        Vector256<ushort> span,
        Vector256<ushort> tab,
        Vector256<ushort> amp,
        Vector256<ushort> lt,
        Vector256<ushort> gt)
    {
        Vector256<ushort> plain = Vector256.LessThanOrEqual(c - space, span) |
                                  Vector256.LessThanOrEqual(c - tab, Vector256<ushort>.One);
        return ~plain | Vector256.Equals(c, amp) | Vector256.Equals(c, lt) | Vector256.Equals(c, gt);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> BadTextMask128(
        Vector128<ushort> c,
        Vector128<ushort> space,
        Vector128<ushort> span,
        Vector128<ushort> tab,
        Vector128<ushort> amp,
        Vector128<ushort> lt,
        Vector128<ushort> gt)
    {
        Vector128<ushort> plain = Vector128.LessThanOrEqual(c - space, span) |
                                  Vector128.LessThanOrEqual(c - tab, Vector128<ushort>.One);
        return ~plain | Vector128.Equals(c, amp) | Vector128.Equals(c, lt) | Vector128.Equals(c, gt);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ushort> BadAttrMask512(
        Vector512<ushort> c,
        Vector512<ushort> space,
        Vector512<ushort> span,
        Vector512<ushort> quot,
        Vector512<ushort> amp,
        Vector512<ushort> lt,
        Vector512<ushort> gt) =>
        Vector512.GreaterThan(c - space, span) |
        Vector512.Equals(c, quot) |
        Vector512.Equals(c, amp) |
        Vector512.Equals(c, lt) |
        Vector512.Equals(c, gt);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> BadAttrMask256(
        Vector256<ushort> c,
        Vector256<ushort> space,
        Vector256<ushort> span,
        Vector256<ushort> quot,
        Vector256<ushort> amp,
        Vector256<ushort> lt,
        Vector256<ushort> gt) =>
        Vector256.GreaterThan(c - space, span) |
        Vector256.Equals(c, quot) |
        Vector256.Equals(c, amp) |
        Vector256.Equals(c, lt) |
        Vector256.Equals(c, gt);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> BadAttrMask128(
        Vector128<ushort> c,
        Vector128<ushort> space,
        Vector128<ushort> span,
        Vector128<ushort> quot,
        Vector128<ushort> amp,
        Vector128<ushort> lt,
        Vector128<ushort> gt) =>
        Vector128.GreaterThan(c - space, span) |
        Vector128.Equals(c, quot) |
        Vector128.Equals(c, amp) |
        Vector128.Equals(c, lt) |
        Vector128.Equals(c, gt);
}
