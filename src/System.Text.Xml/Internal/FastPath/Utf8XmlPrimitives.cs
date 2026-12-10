using System.Runtime.CompilerServices;
using System.Text.Unicode;

namespace System.Text.Xml.Internal;

/// <summary>
/// Shared XML 1.0 character validation, entity/character-reference decoding, and line-ending
/// normalization primitives used across the UTF-8 readers and writers.
/// </summary>
internal static class Utf8XmlPrimitives
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXmlSpace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLegalXmlByte(byte b) =>
        b >= 0x20 || b == 0x9 || b == 0xA || b == 0xD;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXmlChar(int scalar) =>
        scalar is 0x9 or 0xA or 0xD
            or >= 0x20 and <= 0xD7FF
            or >= 0xE000 and <= 0xFFFD
            or >= 0x10000 and <= 0x10FFFF;

    internal static bool HasOnlyValidXmlChars(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if ((uint)(c - 0x20) <= (0xD7FF - 0x20)) continue;
            if (c is '\t' or '\n' or '\r') continue;
            if (c is >= '\uE000' and <= '\uFFFD') continue;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return false;
                i++;
                continue;
            }
            return false;
        }
        return true;
    }

    internal static bool HasNoForbiddenXmlBytes(ReadOnlySpan<byte> bytes)
    {
        // Reject illegal XML 1.0 control bytes (< 0x20 other than TAB/LF/CR) via SIMD range scan.
        ReadOnlySpan<byte> ctrlScan = bytes;
        while (!ctrlScan.IsEmpty)
        {
            int idx = ctrlScan.IndexOfAnyExceptInRange((byte)0x20, (byte)0xFF);
            if (idx < 0) break;
            if (!IsLegalXmlByte(ctrlScan[idx])) return false;
            ctrlScan = ctrlScan.Slice(idx + 1);
        }

        // Reject U+FFFE (EF BF BE) and U+FFFF (EF BF BF) via SIMD 2-byte pattern scan.
        ReadOnlySpan<byte> ffPrefix = [0xEF, 0xBF];
        ReadOnlySpan<byte> ffScan = bytes;
        while (ffScan.Length >= 3)
        {
            int idx = ffScan.IndexOf(ffPrefix);
            if (idx < 0 || idx + 2 >= ffScan.Length) break;
            if (ffScan[idx + 2] >= 0xBE) return false;
            ffScan = ffScan.Slice(idx + 2);
        }

        return true;
    }

    internal static bool IsValidXmlUtf8(ReadOnlySpan<byte> bytes)
    {
        int firstNonFast = bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
        if (firstNonFast < 0) return true;
        ReadOnlySpan<byte> tail = bytes.Slice(firstNonFast);
        return Utf8.IsValid(tail) && HasNoForbiddenXmlBytes(tail);
    }

    internal static bool TryDecodePredefinedEntity(ReadOnlySpan<byte> body, out char ch)
    {
        if (body.SequenceEqual("amp"u8)) { ch = '&'; return true; }
        if (body.SequenceEqual("lt"u8)) { ch = '<'; return true; }
        if (body.SequenceEqual("gt"u8)) { ch = '>'; return true; }
        if (body.SequenceEqual("quot"u8)) { ch = '"'; return true; }
        if (body.SequenceEqual("apos"u8)) { ch = '\''; return true; }
        ch = '\0';
        return false;
    }

    internal static bool TryDecodeCharacterReference(ReadOnlySpan<byte> digits, out int scalar)
    {
        scalar = 0;
        if (digits.IsEmpty) return false;
        bool hex = digits[0] == (byte)'x';
        if (hex)
        {
            digits = digits[1..];
            if (digits.IsEmpty) return false;
            int val = 0;
            for (int i = 0; i < digits.Length; i++)
            {
                byte b = digits[i];
                int d = b switch
                {
                    >= (byte)'0' and <= (byte)'9' => b - '0',
                    >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                    _ => -1
                };
                if (d < 0) return false;
                val = (val << 4) | d;
                if (val > 0x10FFFF) return false;
            }
            scalar = val;
        }
        else
        {
            int val = 0;
            for (int i = 0; i < digits.Length; i++)
            {
                byte b = digits[i];
                if (b is < (byte)'0' or > (byte)'9') return false;
                val = val * 10 + (b - '0');
                if (val > 0x10FFFF) return false;
            }
            scalar = val;
        }
        return IsXmlChar(scalar);
    }

    internal static bool IsValidEntityBody(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty) return false;
        if (body[0] == (byte)'#')
            return TryDecodeCharacterReference(body[1..], out _);
        return TryDecodePredefinedEntity(body, out _);
    }

    internal static bool TryAppendEntity(ReadOnlySpan<byte> entity, Span<char> dest, ref int written)
    {
        if (entity.IsEmpty) return false;
        if (entity[0] == (byte)'#')
        {
            if (!TryDecodeCharacterReference(entity[1..], out int value))
                return false;
            if (value < 0x10000)
            {
                dest[written++] = (char)value;
                return true;
            }
            int adj = value - 0x10000;
            dest[written++] = (char)(0xD800 + (adj >> 10));
            dest[written++] = (char)(0xDC00 + (adj & 0x3FF));
            return true;
        }
        if (TryDecodePredefinedEntity(entity, out char ch))
        {
            dest[written++] = ch;
            return true;
        }
        return false;
    }

    internal static string NormalizeLineEndings(string value)
    {
        if (!value.Contains('\r', StringComparison.Ordinal)) return value;
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\r')
            {
                sb.Append('\n');
                if (i + 1 < value.Length && value[i + 1] == '\n') i++;
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
