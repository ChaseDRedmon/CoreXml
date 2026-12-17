using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Cryptography;

/// <summary>
/// Fused single-pass SIMD counters for <see cref="XmlSecurityPreflight"/> over validated UTF-8 XML spans.
/// Computes exact UTF-16 decoded character counts and canonical XML byte expansion estimates in one
/// <see cref="Vector512{T}"/> / <see cref="Vector256{T}"/> / <see cref="Vector128{T}"/> pass without
/// re-validating UTF-8 or walking the input twice.
/// </summary>
internal static class XmlPreflightSimd
{
    /// <summary>
    /// Computes the exact UTF-16 <see cref="char"/> count of a validated UTF-8 span:
    /// <c>utf8.Length - count((b &amp; 0xC0) == 0x80) + count((b &amp; 0xF0) == 0xF0)</c>.
    /// </summary>
    internal static int CountUtf16Chars(ReadOnlySpan<byte> validUtf8)
    {
        if (validUtf8.IsEmpty)
            return 0;

        if (Vector512.IsHardwareAccelerated)
            return validUtf8.Length >= Vector512<byte>.Count ? CountUtf16Chars512(validUtf8) : CountUtf16CharsScalar(validUtf8);
        if (Vector256.IsHardwareAccelerated)
            return validUtf8.Length >= Vector256<byte>.Count ? CountUtf16Chars256(validUtf8) : CountUtf16CharsScalar(validUtf8);
        if (Vector128.IsHardwareAccelerated)
            return validUtf8.Length >= Vector128<byte>.Count ? CountUtf16Chars128(validUtf8) : CountUtf16CharsScalar(validUtf8);

        return CountUtf16CharsScalar(validUtf8);
    }

    private static int CountUtf16Chars512(ReadOnlySpan<byte> validUtf8)
    {
        int total = validUtf8.Length;
        int delta = 0;
        Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
        Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);

        while (validUtf8.Length >= Vector512<byte>.Count)
        {
            Vector512<byte> block = Vector512.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }
            validUtf8 = validUtf8[Vector512<byte>.Count..];
        }

        return total + delta + CountUtf16DeltaScalar(validUtf8);
    }

    private static int CountUtf16Chars256(ReadOnlySpan<byte> validUtf8)
    {
        int total = validUtf8.Length;
        int delta = 0;
        Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
        Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);

        while (validUtf8.Length >= Vector256<byte>.Count)
        {
            Vector256<byte> block = Vector256.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }
            validUtf8 = validUtf8[Vector256<byte>.Count..];
        }

        return total + delta + CountUtf16DeltaScalar(validUtf8);
    }

    private static int CountUtf16Chars128(ReadOnlySpan<byte> validUtf8)
    {
        int total = validUtf8.Length;
        int delta = 0;
        Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
        Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);

        while (validUtf8.Length >= Vector128<byte>.Count)
        {
            Vector128<byte> block = Vector128.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }
            validUtf8 = validUtf8[Vector128<byte>.Count..];
        }

        return total + delta + CountUtf16DeltaScalar(validUtf8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountUtf16CharsScalar(ReadOnlySpan<byte> validUtf8) =>
        validUtf8.Length + CountUtf16DeltaScalar(validUtf8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountUtf16DeltaScalar(ReadOnlySpan<byte> validUtf8)
    {
        int delta = 0;
        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
                delta += ScalarUtf16Delta(b);
        }
        return delta;
    }

    /// <summary>
    /// Computes both the exact UTF-16 <see cref="char"/> count and canonical text byte count
    /// (<c>&amp;</c> +4, <c>&lt;</c> +3, <c>&gt;</c> +3, <c>\r</c> +4) in a single SIMD pass.
    /// </summary>
    internal static int CountCharsAndCanonicalTextBytes(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        if (validUtf8.IsEmpty)
        {
            canonicalBytes = 0;
            return 0;
        }

        if (Vector512.IsHardwareAccelerated)
            return validUtf8.Length >= Vector512<byte>.Count
                ? CountCharsAndCanonicalTextBytes512(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalTextBytesScalar(validUtf8, out canonicalBytes);
        if (Vector256.IsHardwareAccelerated)
            return validUtf8.Length >= Vector256<byte>.Count
                ? CountCharsAndCanonicalTextBytes256(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalTextBytesScalar(validUtf8, out canonicalBytes);
        if (Vector128.IsHardwareAccelerated)
            return validUtf8.Length >= Vector128<byte>.Count
                ? CountCharsAndCanonicalTextBytes128(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalTextBytesScalar(validUtf8, out canonicalBytes);

        return CountCharsAndCanonicalTextBytesScalar(validUtf8, out canonicalBytes);
    }

    private static int CountCharsAndCanonicalTextBytes512(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector512<byte> amp = Vector512.Create((byte)'&');
        Vector512<byte> cr = Vector512.Create((byte)'\r');
        Vector512<byte> lt = Vector512.Create((byte)'<');
        Vector512<byte> gt = Vector512.Create((byte)'>');
        Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
        Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);

        while (validUtf8.Length >= Vector512<byte>.Count)
        {
            Vector512<byte> block = Vector512.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            ulong m4 = (Vector512.Equals(block, amp) | Vector512.Equals(block, cr)).ExtractMostSignificantBits();
            ulong m3 = (Vector512.Equals(block, lt) | Vector512.Equals(block, gt)).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector512<byte>.Count..];
        }

        CountCharsAndCanonicalTextTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    private static int CountCharsAndCanonicalTextBytes256(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector256<byte> amp = Vector256.Create((byte)'&');
        Vector256<byte> cr = Vector256.Create((byte)'\r');
        Vector256<byte> lt = Vector256.Create((byte)'<');
        Vector256<byte> gt = Vector256.Create((byte)'>');
        Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
        Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);

        while (validUtf8.Length >= Vector256<byte>.Count)
        {
            Vector256<byte> block = Vector256.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            uint m4 = (Vector256.Equals(block, amp) | Vector256.Equals(block, cr)).ExtractMostSignificantBits();
            uint m3 = (Vector256.Equals(block, lt) | Vector256.Equals(block, gt)).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector256<byte>.Count..];
        }

        CountCharsAndCanonicalTextTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    private static int CountCharsAndCanonicalTextBytes128(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector128<byte> amp = Vector128.Create((byte)'&');
        Vector128<byte> cr = Vector128.Create((byte)'\r');
        Vector128<byte> lt = Vector128.Create((byte)'<');
        Vector128<byte> gt = Vector128.Create((byte)'>');
        Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
        Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);

        while (validUtf8.Length >= Vector128<byte>.Count)
        {
            Vector128<byte> block = Vector128.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            uint m4 = (Vector128.Equals(block, amp) | Vector128.Equals(block, cr)).ExtractMostSignificantBits();
            uint m3 = (Vector128.Equals(block, lt) | Vector128.Equals(block, gt)).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector128<byte>.Count..];
        }

        CountCharsAndCanonicalTextTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountCharsAndCanonicalTextBytesScalar(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int utf16Delta = 0;
        long extraBytes = 0;
        CountCharsAndCanonicalTextTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)validUtf8.Length + extraBytes;
        return validUtf8.Length + utf16Delta;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CountCharsAndCanonicalTextTailScalar(ReadOnlySpan<byte> validUtf8, ref int utf16Delta, ref long extraBytes)
    {
        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
                utf16Delta += ScalarUtf16Delta(b);
            else if (b is (byte)'&' or (byte)'\r')
                extraBytes += 4;
            else if (b is (byte)'<' or (byte)'>')
                extraBytes += 3;
        }
    }

    /// <summary>
    /// Computes both the exact UTF-16 <see cref="char"/> count and canonical attribute-value byte count
    /// (<c>"</c> +5, <c>&amp;</c>/<c>\t</c>/<c>\n</c>/<c>\r</c> +4, <c>&lt;</c> +3) in a single SIMD pass.
    /// </summary>
    internal static int CountCharsAndCanonicalAttributeValueBytes(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        if (validUtf8.IsEmpty)
        {
            canonicalBytes = 0;
            return 0;
        }

        if (Vector512.IsHardwareAccelerated)
            return validUtf8.Length >= Vector512<byte>.Count
                ? CountCharsAndCanonicalAttrBytes512(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalAttrBytesScalar(validUtf8, out canonicalBytes);
        if (Vector256.IsHardwareAccelerated)
            return validUtf8.Length >= Vector256<byte>.Count
                ? CountCharsAndCanonicalAttrBytes256(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalAttrBytesScalar(validUtf8, out canonicalBytes);
        if (Vector128.IsHardwareAccelerated)
            return validUtf8.Length >= Vector128<byte>.Count
                ? CountCharsAndCanonicalAttrBytes128(validUtf8, out canonicalBytes)
                : CountCharsAndCanonicalAttrBytesScalar(validUtf8, out canonicalBytes);

        return CountCharsAndCanonicalAttrBytesScalar(validUtf8, out canonicalBytes);
    }

    private static int CountCharsAndCanonicalAttrBytes512(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector512<byte> quot = Vector512.Create((byte)'"');
        Vector512<byte> tab = Vector512.Create((byte)'\t');
        Vector512<byte> cr = Vector512.Create((byte)'\r');
        Vector512<byte> amp = Vector512.Create((byte)'&');
        Vector512<byte> lt = Vector512.Create((byte)'<');
        Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
        Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);

        while (validUtf8.Length >= Vector512<byte>.Count)
        {
            Vector512<byte> block = Vector512.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            ulong m5 = Vector512.Equals(block, quot).ExtractMostSignificantBits();
            ulong m4 = (Vector512.LessThanOrEqual(block - tab, Vector512<byte>.One) |
                        Vector512.Equals(block, cr) |
                        Vector512.Equals(block, amp)).ExtractMostSignificantBits();
            ulong m3 = Vector512.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector512<byte>.Count..];
        }

        CountCharsAndCanonicalAttrTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    private static int CountCharsAndCanonicalAttrBytes256(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector256<byte> quot = Vector256.Create((byte)'"');
        Vector256<byte> tab = Vector256.Create((byte)'\t');
        Vector256<byte> cr = Vector256.Create((byte)'\r');
        Vector256<byte> amp = Vector256.Create((byte)'&');
        Vector256<byte> lt = Vector256.Create((byte)'<');
        Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
        Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);

        while (validUtf8.Length >= Vector256<byte>.Count)
        {
            Vector256<byte> block = Vector256.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            uint m5 = Vector256.Equals(block, quot).ExtractMostSignificantBits();
            uint m4 = (Vector256.LessThanOrEqual(block - tab, Vector256<byte>.One) |
                       Vector256.Equals(block, cr) |
                       Vector256.Equals(block, amp)).ExtractMostSignificantBits();
            uint m3 = Vector256.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector256<byte>.Count..];
        }

        CountCharsAndCanonicalAttrTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    private static int CountCharsAndCanonicalAttrBytes128(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        int utf16Delta = 0;
        long extraBytes = 0;
        Vector128<byte> quot = Vector128.Create((byte)'"');
        Vector128<byte> tab = Vector128.Create((byte)'\t');
        Vector128<byte> cr = Vector128.Create((byte)'\r');
        Vector128<byte> amp = Vector128.Create((byte)'&');
        Vector128<byte> lt = Vector128.Create((byte)'<');
        Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
        Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);

        while (validUtf8.Length >= Vector128<byte>.Count)
        {
            Vector128<byte> block = Vector128.Create(validUtf8);
            if (block.ExtractMostSignificantBits() != 0)
            {
                uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
            }

            uint m5 = Vector128.Equals(block, quot).ExtractMostSignificantBits();
            uint m4 = (Vector128.LessThanOrEqual(block - tab, Vector128<byte>.One) |
                       Vector128.Equals(block, cr) |
                       Vector128.Equals(block, amp)).ExtractMostSignificantBits();
            uint m3 = Vector128.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            validUtf8 = validUtf8[Vector128<byte>.Count..];
        }

        CountCharsAndCanonicalAttrTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountCharsAndCanonicalAttrBytesScalar(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int utf16Delta = 0;
        long extraBytes = 0;
        CountCharsAndCanonicalAttrTailScalar(validUtf8, ref utf16Delta, ref extraBytes);
        canonicalBytes = (long)validUtf8.Length + extraBytes;
        return validUtf8.Length + utf16Delta;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CountCharsAndCanonicalAttrTailScalar(ReadOnlySpan<byte> validUtf8, ref int utf16Delta, ref long extraBytes)
    {
        for (int i = 0; i < validUtf8.Length; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
                utf16Delta += ScalarUtf16Delta(b);
            else
                extraBytes += ScalarAttrExtraBytes(b);
        }
    }

    /// <summary>
    /// Computes canonical attribute-value byte count (<c>"</c> +5, <c>&amp;</c>/<c>\t</c>/<c>\n</c>/<c>\r</c> +4, <c>&lt;</c> +3)
    /// in a single SIMD pass (for inherited namespace bindings whose characters were already counted).
    /// </summary>
    internal static long CountCanonicalAttributeValueBytes(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return 0;

        if (Vector512.IsHardwareAccelerated)
            return utf8.Length >= Vector512<byte>.Count ? CountCanonicalAttrBytes512(utf8) : CountCanonicalAttrBytesScalar(utf8);
        if (Vector256.IsHardwareAccelerated)
            return utf8.Length >= Vector256<byte>.Count ? CountCanonicalAttrBytes256(utf8) : CountCanonicalAttrBytesScalar(utf8);
        if (Vector128.IsHardwareAccelerated)
            return utf8.Length >= Vector128<byte>.Count ? CountCanonicalAttrBytes128(utf8) : CountCanonicalAttrBytesScalar(utf8);

        return CountCanonicalAttrBytesScalar(utf8);
    }

    private static long CountCanonicalAttrBytes512(ReadOnlySpan<byte> utf8)
    {
        long total = utf8.Length;
        long extraBytes = 0;
        Vector512<byte> quot = Vector512.Create((byte)'"');
        Vector512<byte> tab = Vector512.Create((byte)'\t');
        Vector512<byte> cr = Vector512.Create((byte)'\r');
        Vector512<byte> amp = Vector512.Create((byte)'&');
        Vector512<byte> lt = Vector512.Create((byte)'<');

        while (utf8.Length >= Vector512<byte>.Count)
        {
            Vector512<byte> block = Vector512.Create(utf8);
            ulong m5 = Vector512.Equals(block, quot).ExtractMostSignificantBits();
            ulong m4 = (Vector512.LessThanOrEqual(block - tab, Vector512<byte>.One) |
                        Vector512.Equals(block, cr) |
                        Vector512.Equals(block, amp)).ExtractMostSignificantBits();
            ulong m3 = Vector512.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            utf8 = utf8[Vector512<byte>.Count..];
        }

        return total + extraBytes + CountCanonicalAttrExtraScalar(utf8);
    }

    private static long CountCanonicalAttrBytes256(ReadOnlySpan<byte> utf8)
    {
        long total = utf8.Length;
        long extraBytes = 0;
        Vector256<byte> quot = Vector256.Create((byte)'"');
        Vector256<byte> tab = Vector256.Create((byte)'\t');
        Vector256<byte> cr = Vector256.Create((byte)'\r');
        Vector256<byte> amp = Vector256.Create((byte)'&');
        Vector256<byte> lt = Vector256.Create((byte)'<');

        while (utf8.Length >= Vector256<byte>.Count)
        {
            Vector256<byte> block = Vector256.Create(utf8);
            uint m5 = Vector256.Equals(block, quot).ExtractMostSignificantBits();
            uint m4 = (Vector256.LessThanOrEqual(block - tab, Vector256<byte>.One) |
                       Vector256.Equals(block, cr) |
                       Vector256.Equals(block, amp)).ExtractMostSignificantBits();
            uint m3 = Vector256.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            utf8 = utf8[Vector256<byte>.Count..];
        }

        return total + extraBytes + CountCanonicalAttrExtraScalar(utf8);
    }

    private static long CountCanonicalAttrBytes128(ReadOnlySpan<byte> utf8)
    {
        long total = utf8.Length;
        long extraBytes = 0;
        Vector128<byte> quot = Vector128.Create((byte)'"');
        Vector128<byte> tab = Vector128.Create((byte)'\t');
        Vector128<byte> cr = Vector128.Create((byte)'\r');
        Vector128<byte> amp = Vector128.Create((byte)'&');
        Vector128<byte> lt = Vector128.Create((byte)'<');

        while (utf8.Length >= Vector128<byte>.Count)
        {
            Vector128<byte> block = Vector128.Create(utf8);
            uint m5 = Vector128.Equals(block, quot).ExtractMostSignificantBits();
            uint m4 = (Vector128.LessThanOrEqual(block - tab, Vector128<byte>.One) |
                       Vector128.Equals(block, cr) |
                       Vector128.Equals(block, amp)).ExtractMostSignificantBits();
            uint m3 = Vector128.Equals(block, lt).ExtractMostSignificantBits();
            extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                          (long)BitOperations.PopCount(m4) * 4 +
                          (long)BitOperations.PopCount(m3) * 3;
            utf8 = utf8[Vector128<byte>.Count..];
        }

        return total + extraBytes + CountCanonicalAttrExtraScalar(utf8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long CountCanonicalAttrBytesScalar(ReadOnlySpan<byte> utf8) =>
        (long)utf8.Length + CountCanonicalAttrExtraScalar(utf8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long CountCanonicalAttrExtraScalar(ReadOnlySpan<byte> utf8)
    {
        long extraBytes = 0;
        for (int i = 0; i < utf8.Length; i++)
            extraBytes += ScalarAttrExtraBytes(utf8[i]);
        return extraBytes;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ScalarUtf16Delta(byte b)
    {
        if ((b & 0xC0) == 0x80)
            return -1;
        if ((b & 0xF0) == 0xF0)
            return 1;
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ScalarAttrExtraBytes(byte b) => b switch
    {
        (byte)'"' => 5,
        (byte)'&' or (byte)'\t' or (byte)'\n' or (byte)'\r' => 4,
        (byte)'<' => 3,
        _ => 0,
    };
}
