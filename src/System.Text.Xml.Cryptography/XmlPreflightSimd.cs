using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
        int len = validUtf8.Length;
        if (len == 0)
            return 0;

        int i = 0;
        int delta = 0;

        if (len >= Vector128<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(validUtf8);

            if (Vector512.IsHardwareAccelerated && len >= Vector512<byte>.Count)
            {
                Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
                Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);
                for (; i <= len - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    Vector512<byte> block = Vector512.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }
                }
            }

            if (Vector256.IsHardwareAccelerated && i <= len - Vector256<byte>.Count)
            {
                Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
                Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);
                for (; i <= len - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    Vector256<byte> block = Vector256.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }
                }
            }

            if (Vector128.IsHardwareAccelerated && i <= len - Vector128<byte>.Count)
            {
                Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
                Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);
                for (; i <= len - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    Vector128<byte> block = Vector128.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }
                }
            }
        }

        for (; i < len; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
                delta += ScalarUtf16Delta(b);
        }

        return len + delta;
    }

    /// <summary>
    /// Computes both the exact UTF-16 <see cref="char"/> count and canonical text byte count
    /// (<c>&amp;</c> +4, <c>&lt;</c> +3, <c>&gt;</c> +3, <c>\r</c> +4) in a single SIMD pass.
    /// </summary>
    internal static int CountCharsAndCanonicalTextBytes(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        if (len == 0)
        {
            canonicalBytes = 0;
            return 0;
        }

        int i = 0;
        int utf16Delta = 0;
        long extraBytes = 0;

        if (len >= Vector128<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(validUtf8);

            if (Vector512.IsHardwareAccelerated && len >= Vector512<byte>.Count)
            {
                Vector512<byte> amp = Vector512.Create((byte)'&');
                Vector512<byte> cr = Vector512.Create((byte)'\r');
                Vector512<byte> lt = Vector512.Create((byte)'<');
                Vector512<byte> gt = Vector512.Create((byte)'>');
                Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
                Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);

                for (; i <= len - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    Vector512<byte> block = Vector512.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        ulong cont = Vector512.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        ulong four = Vector512.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }

                    ulong m4 = (Vector512.Equals(block, amp) | Vector512.Equals(block, cr)).ExtractMostSignificantBits();
                    ulong m3 = (Vector512.Equals(block, lt) | Vector512.Equals(block, gt)).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
                }
            }

            if (Vector256.IsHardwareAccelerated && i <= len - Vector256<byte>.Count)
            {
                Vector256<byte> amp = Vector256.Create((byte)'&');
                Vector256<byte> cr = Vector256.Create((byte)'\r');
                Vector256<byte> lt = Vector256.Create((byte)'<');
                Vector256<byte> gt = Vector256.Create((byte)'>');
                Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
                Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);

                for (; i <= len - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    Vector256<byte> block = Vector256.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        uint cont = Vector256.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        uint four = Vector256.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }

                    uint m4 = (Vector256.Equals(block, amp) | Vector256.Equals(block, cr)).ExtractMostSignificantBits();
                    uint m3 = (Vector256.Equals(block, lt) | Vector256.Equals(block, gt)).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
                }
            }

            if (Vector128.IsHardwareAccelerated && i <= len - Vector128<byte>.Count)
            {
                Vector128<byte> amp = Vector128.Create((byte)'&');
                Vector128<byte> cr = Vector128.Create((byte)'\r');
                Vector128<byte> lt = Vector128.Create((byte)'<');
                Vector128<byte> gt = Vector128.Create((byte)'>');
                Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
                Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);

                for (; i <= len - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    Vector128<byte> block = Vector128.LoadUnsafe(ref first, (nuint)i);
                    if (block.ExtractMostSignificantBits() != 0)
                    {
                        uint cont = Vector128.LessThan(block.AsSByte(), neg64).ExtractMostSignificantBits();
                        uint four = Vector128.Equals(block & maskF0, maskF0).ExtractMostSignificantBits();
                        utf16Delta += BitOperations.PopCount(four) - BitOperations.PopCount(cont);
                    }

                    uint m4 = (Vector128.Equals(block, amp) | Vector128.Equals(block, cr)).ExtractMostSignificantBits();
                    uint m3 = (Vector128.Equals(block, lt) | Vector128.Equals(block, gt)).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m4) * 4 + (long)BitOperations.PopCount(m3) * 3;
                }
            }
        }

        for (; i < len; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
            {
                utf16Delta += ScalarUtf16Delta(b);
            }
            else if (b is (byte)'&' or (byte)'\r')
            {
                extraBytes += 4;
            }
            else if (b is (byte)'<' or (byte)'>')
            {
                extraBytes += 3;
            }
        }

        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    /// <summary>
    /// Computes both the exact UTF-16 <see cref="char"/> count and canonical attribute-value byte count
    /// (<c>"</c> +5, <c>&amp;</c>/<c>\t</c>/<c>\n</c>/<c>\r</c> +4, <c>&lt;</c> +3) in a single SIMD pass.
    /// </summary>
    internal static int CountCharsAndCanonicalAttributeValueBytes(ReadOnlySpan<byte> validUtf8, out long canonicalBytes)
    {
        int len = validUtf8.Length;
        if (len == 0)
        {
            canonicalBytes = 0;
            return 0;
        }

        int i = 0;
        int utf16Delta = 0;
        long extraBytes = 0;

        if (len >= Vector128<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(validUtf8);

            if (Vector512.IsHardwareAccelerated && len >= Vector512<byte>.Count)
            {
                Vector512<byte> quot = Vector512.Create((byte)'"');
                Vector512<byte> tab = Vector512.Create((byte)'\t');
                Vector512<byte> cr = Vector512.Create((byte)'\r');
                Vector512<byte> amp = Vector512.Create((byte)'&');
                Vector512<byte> lt = Vector512.Create((byte)'<');
                Vector512<sbyte> neg64 = Vector512.Create((sbyte)-64);
                Vector512<byte> maskF0 = Vector512.Create((byte)0xF0);

                for (; i <= len - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    Vector512<byte> block = Vector512.LoadUnsafe(ref first, (nuint)i);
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
                }
            }

            if (Vector256.IsHardwareAccelerated && i <= len - Vector256<byte>.Count)
            {
                Vector256<byte> quot = Vector256.Create((byte)'"');
                Vector256<byte> tab = Vector256.Create((byte)'\t');
                Vector256<byte> cr = Vector256.Create((byte)'\r');
                Vector256<byte> amp = Vector256.Create((byte)'&');
                Vector256<byte> lt = Vector256.Create((byte)'<');
                Vector256<sbyte> neg64 = Vector256.Create((sbyte)-64);
                Vector256<byte> maskF0 = Vector256.Create((byte)0xF0);

                for (; i <= len - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    Vector256<byte> block = Vector256.LoadUnsafe(ref first, (nuint)i);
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
                }
            }

            if (Vector128.IsHardwareAccelerated && i <= len - Vector128<byte>.Count)
            {
                Vector128<byte> quot = Vector128.Create((byte)'"');
                Vector128<byte> tab = Vector128.Create((byte)'\t');
                Vector128<byte> cr = Vector128.Create((byte)'\r');
                Vector128<byte> amp = Vector128.Create((byte)'&');
                Vector128<byte> lt = Vector128.Create((byte)'<');
                Vector128<sbyte> neg64 = Vector128.Create((sbyte)-64);
                Vector128<byte> maskF0 = Vector128.Create((byte)0xF0);

                for (; i <= len - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    Vector128<byte> block = Vector128.LoadUnsafe(ref first, (nuint)i);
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
                }
            }
        }

        for (; i < len; i++)
        {
            byte b = validUtf8[i];
            if (b >= 0x80)
                utf16Delta += ScalarUtf16Delta(b);
            else
                extraBytes += ScalarAttrExtraBytes(b);
        }

        canonicalBytes = (long)len + extraBytes;
        return len + utf16Delta;
    }

    /// <summary>
    /// Computes canonical attribute-value byte count (<c>"</c> +5, <c>&amp;</c>/<c>\t</c>/<c>\n</c>/<c>\r</c> +4, <c>&lt;</c> +3)
    /// in a single SIMD pass (for inherited namespace bindings whose characters were already counted).
    /// </summary>
    internal static long CountCanonicalAttributeValueBytes(ReadOnlySpan<byte> utf8)
    {
        int len = utf8.Length;
        if (len == 0)
            return 0;

        int i = 0;
        long extraBytes = 0;

        if (len >= Vector128<byte>.Count)
        {
            ref byte first = ref MemoryMarshal.GetReference(utf8);

            if (Vector512.IsHardwareAccelerated && len >= Vector512<byte>.Count)
            {
                Vector512<byte> quot = Vector512.Create((byte)'"');
                Vector512<byte> tab = Vector512.Create((byte)'\t');
                Vector512<byte> cr = Vector512.Create((byte)'\r');
                Vector512<byte> amp = Vector512.Create((byte)'&');
                Vector512<byte> lt = Vector512.Create((byte)'<');

                for (; i <= len - Vector512<byte>.Count; i += Vector512<byte>.Count)
                {
                    Vector512<byte> block = Vector512.LoadUnsafe(ref first, (nuint)i);
                    ulong m5 = Vector512.Equals(block, quot).ExtractMostSignificantBits();
                    ulong m4 = (Vector512.LessThanOrEqual(block - tab, Vector512<byte>.One) |
                                Vector512.Equals(block, cr) |
                                Vector512.Equals(block, amp)).ExtractMostSignificantBits();
                    ulong m3 = Vector512.Equals(block, lt).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                                  (long)BitOperations.PopCount(m4) * 4 +
                                  (long)BitOperations.PopCount(m3) * 3;
                }
            }

            if (Vector256.IsHardwareAccelerated && i <= len - Vector256<byte>.Count)
            {
                Vector256<byte> quot = Vector256.Create((byte)'"');
                Vector256<byte> tab = Vector256.Create((byte)'\t');
                Vector256<byte> cr = Vector256.Create((byte)'\r');
                Vector256<byte> amp = Vector256.Create((byte)'&');
                Vector256<byte> lt = Vector256.Create((byte)'<');

                for (; i <= len - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    Vector256<byte> block = Vector256.LoadUnsafe(ref first, (nuint)i);
                    uint m5 = Vector256.Equals(block, quot).ExtractMostSignificantBits();
                    uint m4 = (Vector256.LessThanOrEqual(block - tab, Vector256<byte>.One) |
                               Vector256.Equals(block, cr) |
                               Vector256.Equals(block, amp)).ExtractMostSignificantBits();
                    uint m3 = Vector256.Equals(block, lt).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                                  (long)BitOperations.PopCount(m4) * 4 +
                                  (long)BitOperations.PopCount(m3) * 3;
                }
            }

            if (Vector128.IsHardwareAccelerated && i <= len - Vector128<byte>.Count)
            {
                Vector128<byte> quot = Vector128.Create((byte)'"');
                Vector128<byte> tab = Vector128.Create((byte)'\t');
                Vector128<byte> cr = Vector128.Create((byte)'\r');
                Vector128<byte> amp = Vector128.Create((byte)'&');
                Vector128<byte> lt = Vector128.Create((byte)'<');

                for (; i <= len - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    Vector128<byte> block = Vector128.LoadUnsafe(ref first, (nuint)i);
                    uint m5 = Vector128.Equals(block, quot).ExtractMostSignificantBits();
                    uint m4 = (Vector128.LessThanOrEqual(block - tab, Vector128<byte>.One) |
                               Vector128.Equals(block, cr) |
                               Vector128.Equals(block, amp)).ExtractMostSignificantBits();
                    uint m3 = Vector128.Equals(block, lt).ExtractMostSignificantBits();
                    extraBytes += (long)BitOperations.PopCount(m5) * 5 +
                                  (long)BitOperations.PopCount(m4) * 4 +
                                  (long)BitOperations.PopCount(m3) * 3;
                }
            }
        }

        for (; i < len; i++)
            extraBytes += ScalarAttrExtraBytes(utf8[i]);

        return (long)len + extraBytes;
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
