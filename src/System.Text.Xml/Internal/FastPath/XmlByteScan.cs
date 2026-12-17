using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace System.Text.Xml.Internal;

/// <summary>Checks XML-specific byte restrictions. UTF-8 well-formedness is checked separately.</summary>
internal static class XmlByteScan
{
    // The three-byte sequences EF BF BE and EF BF BF are forbidden in XML 1.0.
    // Overlap consecutive blocks by two bytes so no such sequence can straddle
    // the checks. The last load is anchored to the end of the span.
    internal static bool HasNoForbiddenXmlBytes(ReadOnlySpan<byte> bytes)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            if (bytes.Length >= Vector512<byte>.Count)
            {
                ref byte start = ref MemoryMarshal.GetReference(bytes);
                nuint last = (nuint)(bytes.Length - Vector512<byte>.Count);
                for (nuint offset = 0; offset < last; offset += (nuint)(Vector512<byte>.Count - 2))
                    if (!IsValidBlock(Vector512.LoadUnsafe(ref start, offset))) return false;
                return IsValidBlock(Vector512.LoadUnsafe(ref start, last));
            }
            return HasNoForbiddenXmlBytesScalar(bytes);
        }
        if (Vector256.IsHardwareAccelerated)
        {
            if (bytes.Length >= Vector256<byte>.Count)
            {
                ref byte start = ref MemoryMarshal.GetReference(bytes);
                nuint last = (nuint)(bytes.Length - Vector256<byte>.Count);
                for (nuint offset = 0; offset < last; offset += (nuint)(Vector256<byte>.Count - 2))
                    if (!IsValidBlock(Vector256.LoadUnsafe(ref start, offset))) return false;
                return IsValidBlock(Vector256.LoadUnsafe(ref start, last));
            }
            return HasNoForbiddenXmlBytesScalar(bytes);
        }
        if (Vector128.IsHardwareAccelerated)
        {
            if (bytes.Length >= Vector128<byte>.Count)
            {
                ref byte start = ref MemoryMarshal.GetReference(bytes);
                nuint last = (nuint)(bytes.Length - Vector128<byte>.Count);
                for (nuint offset = 0; offset < last; offset += (nuint)(Vector128<byte>.Count - 2))
                    if (!IsValidBlock(Vector128.LoadUnsafe(ref start, offset))) return false;
                return IsValidBlock(Vector128.LoadUnsafe(ref start, last));
            }
            return HasNoForbiddenXmlBytesScalar(bytes);
        }
        if (Vector64.IsHardwareAccelerated)
        {
            if (bytes.Length >= Vector64<byte>.Count)
            {
                ref byte start = ref MemoryMarshal.GetReference(bytes);
                nuint last = (nuint)(bytes.Length - Vector64<byte>.Count);
                for (nuint offset = 0; offset < last; offset += (nuint)(Vector64<byte>.Count - 2))
                    if (!IsValidBlock(Vector64.LoadUnsafe(ref start, offset))) return false;
                return IsValidBlock(Vector64.LoadUnsafe(ref start, last));
            }
            return HasNoForbiddenXmlBytesScalar(bytes);
        }

        return HasNoForbiddenXmlBytesScalar(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasNoForbiddenXmlBytesScalar(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if (!Utf8XmlPrimitives.IsLegalXmlByte(bytes[i])) return false;
            if (bytes[i] == 0xEF && i <= bytes.Length - 3 && bytes[i + 1] == 0xBF && bytes[i + 2] >= 0xBE)
                return false;
        }
        return true;
    }

    // Most runs contain neither controls nor an EF lead. The shifted masks
    // line up all three bytes at the position of each possible lead.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector512<byte> bytes)
    {
        var controls = Vector512.LessThan(bytes, Vector512.Create((byte)0x20));
        var lead = Vector512.Equals(bytes, Vector512.Create((byte)0xEF));
        if ((controls | lead) == Vector512<byte>.Zero) return true;
        if (controls != Vector512<byte>.Zero)
        {
            var allowed = Vector512.LessThanOrEqual(bytes - Vector512.Create((byte)9), Vector512<byte>.One) |
                Vector512.Equals(bytes, Vector512.Create((byte)13));
            if ((controls & ~allowed) != Vector512<byte>.Zero) return false;
            if (lead == Vector512<byte>.Zero) return true;
        }
        var middle = Vector512.Equals(bytes, Vector512.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector512.GreaterThanOrEqual(bytes, Vector512.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector256<byte> bytes)
    {
        var controls = Vector256.LessThan(bytes, Vector256.Create((byte)0x20));
        var lead = Vector256.Equals(bytes, Vector256.Create((byte)0xEF));
        if ((controls | lead) == Vector256<byte>.Zero) return true;
        if (controls != Vector256<byte>.Zero)
        {
            var allowed = Vector256.LessThanOrEqual(bytes - Vector256.Create((byte)9), Vector256<byte>.One) |
                Vector256.Equals(bytes, Vector256.Create((byte)13));
            if ((controls & ~allowed) != Vector256<byte>.Zero) return false;
            if (lead == Vector256<byte>.Zero) return true;
        }
        var middle = Vector256.Equals(bytes, Vector256.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector256.GreaterThanOrEqual(bytes, Vector256.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector128<byte> bytes)
    {
        var controls = Vector128.LessThan(bytes, Vector128.Create((byte)0x20));
        var lead = Vector128.Equals(bytes, Vector128.Create((byte)0xEF));
        if ((controls | lead) == Vector128<byte>.Zero) return true;
        if (controls != Vector128<byte>.Zero)
        {
            var allowed = Vector128.LessThanOrEqual(bytes - Vector128.Create((byte)9), Vector128<byte>.One) |
                Vector128.Equals(bytes, Vector128.Create((byte)13));
            if ((controls & ~allowed) != Vector128<byte>.Zero) return false;
            if (lead == Vector128<byte>.Zero) return true;
        }
        var middle = Vector128.Equals(bytes, Vector128.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector128.GreaterThanOrEqual(bytes, Vector128.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsValidBlock(Vector64<byte> bytes)
    {
        var controls = Vector64.LessThan(bytes, Vector64.Create((byte)0x20));
        var lead = Vector64.Equals(bytes, Vector64.Create((byte)0xEF));
        if ((controls | lead) == Vector64<byte>.Zero) return true;
        if (controls != Vector64<byte>.Zero)
        {
            var allowed = Vector64.LessThanOrEqual(bytes - Vector64.Create((byte)9), Vector64<byte>.One) |
                Vector64.Equals(bytes, Vector64.Create((byte)13));
            if ((controls & ~allowed) != Vector64<byte>.Zero) return false;
            if (lead == Vector64<byte>.Zero) return true;
        }
        var middle = Vector64.Equals(bytes, Vector64.Create((byte)0xBF)).ExtractMostSignificantBits();
        var last = Vector64.GreaterThanOrEqual(bytes, Vector64.Create((byte)0xBE)).ExtractMostSignificantBits();
        return (lead.ExtractMostSignificantBits() & (middle >> 1) & (last >> 2)) == 0;
    }

    private static class NameBoundaries
    {
        internal static readonly SearchValues<byte> Attribute = SearchValues.Create(" \t\r\n="u8);
        internal static readonly SearchValues<byte> OpenTag = SearchValues.Create(" \t\r\n/>"u8);
        internal static readonly SearchValues<byte> Token = SearchValues.Create(" \t\r\n/>=?"u8);
    }

    // Delegate single-set searches to .NET 10+ SearchValues<byte>, which natively selects
    // Vector128/Vector256/Vector512 and beats or matches custom shuffle loops across sizes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfAttributeNameEnd(ReadOnlySpan<byte> value) =>
        value.IndexOfAny(NameBoundaries.Attribute);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfOpenNameEnd(ReadOnlySpan<byte> value) =>
        value.IndexOfAny(NameBoundaries.OpenTag);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfTokenNameEnd(ReadOnlySpan<byte> value) =>
        value.IndexOfAny(NameBoundaries.Token);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfSpace(ReadOnlySpan<byte> value) =>
        value.IndexOfAny(Utf8XmlPrimitives.XmlWhitespaceBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfAttributeSpecial(ReadOnlySpan<byte> value) =>
        value.IndexOfAny(Utf8XmlPrimitives.AttrSpecialBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int IndexOfNonSpace(ReadOnlySpan<byte> value) =>
        value.IndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int LastIndexOfNonSpace(ReadOnlySpan<byte> value) =>
        value.LastIndexOfAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);
}
