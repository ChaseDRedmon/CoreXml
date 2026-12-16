using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;
using System.Text.Unicode;

namespace System.Text.Xml.Internal;

/// <summary>
/// Shared XML 1.0 character validation, entity/character-reference decoding, scalar parsing,
/// XML declaration lexical validation, and line-ending normalization primitives used across
/// the UTF-8 and UTF-16 readers and writers.
/// </summary>
internal static class Utf8XmlPrimitives
{
    internal static bool UnsupportedByteSignature(ReadOnlySpan<byte> bytes) => bytes is
        [0x00, 0x00, 0xFE, 0xFF, ..] or [0xFF, 0xFE, 0x00, 0x00, ..] or
        [0x00, 0x00, 0xFF, 0xFE, ..] or [0xFE, 0xFF, 0x00, 0x00, ..] or
        [0x00, 0x00, 0x00, 0x3C, ..] or [0x3C, 0x00, 0x00, 0x00, ..] or
        [0x00, 0x00, 0x3C, 0x00, ..] or [0x00, 0x3C, 0x00, 0x00, ..] or
        [0x4C, 0x6F, 0xA7, 0x94, ..];

    internal static string UnsupportedByteDeclaration(bool allowLegacy) => allowLegacy
        ? "The public byte reader supports only UTF-8, UTF-16, ISO-8859-1 and Windows-1252 encoding declarations."
        : "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.";

    internal static readonly SearchValues<byte> XmlWhitespaceBytes = SearchValues.Create(" \t\r\n"u8);
    internal static readonly SearchValues<char> XmlWhitespaceChars = SearchValues.Create(" \t\r\n");
    internal static readonly SearchValues<byte> AttrSpecialBytes = SearchValues.Create([(byte)'&', (byte)'\r', (byte)'\n', (byte)'\t']);
    internal static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXmlSpace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXmlSpace(char c) =>
        c is ' ' or '\t' or '\r' or '\n';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> TrimXmlSpace(ReadOnlySpan<byte> span)
    {
        int start = 0;
        while (start < span.Length && IsXmlSpace(span[start])) start++;
        int end = span.Length;
        while (end > start && IsXmlSpace(span[end - 1])) end--;
        return span[start..end];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> TrimEndXmlSpace(ReadOnlySpan<byte> span)
    {
        int end = span.Length;
        while (end > 0 && IsXmlSpace(span[end - 1])) end--;
        return span[..end];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsAllXmlSpace(ReadOnlySpan<char> span) =>
        !span.IsEmpty && span.IndexOfAnyExcept(XmlWhitespaceChars) < 0;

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

    internal static bool TryDecodeXmlUtf8(ReadOnlySpan<byte> bytes, out string text)
    {
        int firstNonFast = bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
        if (firstNonFast < 0)
        {
            // The range check proved every byte is ASCII. Widen one byte per
            // character without asking the UTF-8 decoder to count them again.
            text = Encoding.Latin1.GetString(bytes);
            return true;
        }
        ReadOnlySpan<byte> tail = bytes.Slice(firstNonFast);
        if (!Utf8.IsValid(tail) || !HasNoForbiddenXmlBytes(tail))
        {
            text = string.Empty;
            return false;
        }
        text = Encoding.UTF8.GetString(bytes);
        return true;
    }

    internal static bool TryDecodePredefinedEntity(ReadOnlySpan<byte> body, out char ch)
    {
        switch (body.Length)
        {
            case 2:
                if (body[1] == (byte)'t')
                {
                    if (body[0] == (byte)'l') { ch = '<'; return true; }
                    if (body[0] == (byte)'g') { ch = '>'; return true; }
                }
                break;
            case 3:
                if (body[0] == (byte)'a' && body[1] == (byte)'m' && body[2] == (byte)'p')
                {
                    ch = '&';
                    return true;
                }
                break;
            case 4:
                if (body.SequenceEqual("quot"u8)) { ch = '"'; return true; }
                if (body.SequenceEqual("apos"u8)) { ch = '\''; return true; }
                break;
        }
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

    internal static bool TryAppendEntityUtf8(ReadOnlySpan<byte> entity, Span<byte> dest, ref int written)
    {
        if (entity.IsEmpty) return false;
        if (entity[0] == (byte)'#')
        {
            if (!TryDecodeCharacterReference(entity[1..], out int scalar))
                return false;
            var rune = new Rune(scalar);
            written += rune.EncodeToUtf8(dest[written..]);
            return true;
        }
        if (TryDecodePredefinedEntity(entity, out char ch))
        {
            dest[written++] = (byte)ch;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Single-pass UTF-8 decode + XML line-ending / attribute-whitespace normalization +
    /// predefined/numeric entity expansion. Callers must ensure <paramref name="utf8"/> contains
    /// valid XML 1.0 UTF-8 bytes prior to calling. Returns <see langword="false"/> on malformed
    /// or unrecognized entity references.
    /// </summary>
    internal static bool TryDecodeAndUnescapeUtf8(ReadOnlySpan<byte> utf8, bool isAttribute, out string value)
    {
        if (utf8.IsEmpty)
        {
            value = string.Empty;
            return true;
        }
        int firstSpecial = isAttribute
            ? utf8.IndexOfAny(AttrSpecialBytes)
            : utf8.IndexOfAny((byte)'&', (byte)'\r');
        if (firstSpecial < 0)
        {
            value = Encoding.UTF8.GetString(utf8);
            return true;
        }

        char[]? rented = utf8.Length > 256 ? ArrayPool<char>.Shared.Rent(utf8.Length) : null;
        Span<char> dest = rented is not null ? rented.AsSpan(0, utf8.Length) : stackalloc char[utf8.Length];
        try
        {
            int written = 0;
            int i = 0;
            while (i < utf8.Length)
            {
                int rel = i == 0
                    ? firstSpecial
                    : (isAttribute
                        ? utf8.Slice(i).IndexOfAny(AttrSpecialBytes)
                        : utf8.Slice(i).IndexOfAny((byte)'&', (byte)'\r'));
                int segEnd = rel < 0 ? utf8.Length : i + rel;
                if (segEnd > i)
                {
                    ReadOnlySpan<byte> seg = utf8.Slice(i, segEnd - i);
                    if (Ascii.ToUtf16(seg, dest.Slice(written), out int asciiWritten) == OperationStatus.Done)
                        written += asciiWritten;
                    else
                        written += Encoding.UTF8.GetChars(seg, dest.Slice(written));
                    i = segEnd;
                }
                if (i >= utf8.Length) break;

                byte b = utf8[i];
                if (b == (byte)'\r')
                {
                    dest[written++] = isAttribute ? ' ' : '\n';
                    i += (i + 1 < utf8.Length && utf8[i + 1] == (byte)'\n') ? 2 : 1;
                }
                else if (isAttribute && b is (byte)'\n' or (byte)'\t')
                {
                    dest[written++] = ' ';
                    i++;
                }
                else
                {
                    int semiRel = utf8.Slice(i + 1).IndexOf((byte)';');
                    if (semiRel < 0 || !TryAppendEntity(utf8.Slice(i + 1, semiRel), dest, ref written))
                    {
                        value = string.Empty;
                        return false;
                    }
                    i = i + 1 + semiRel + 1;
                }
            }
            value = written == 0 ? string.Empty : new string(dest.Slice(0, written));
            return true;
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Normalizes line endings (and optional attribute whitespace) and optionally expands predefined
    /// and numeric XML 1.0 entity references from UTF-8 into UTF-8 <paramref name="destination"/>.
    /// Throws <see cref="FormatException"/> on unterminated, unrecognized, or illegal entity/character references.
    /// </summary>
    internal static int UnescapeToUtf8(ReadOnlySpan<byte> raw, bool expandEntities, bool isAttribute, Span<byte> destination)
    {
        int dst = 0;
        for (int i = 0; i < raw.Length;)
        {
            byte b = raw[i];
            if (expandEntities && b == (byte)'&')
            {
                int semi = raw[(i + 1)..].IndexOf((byte)';');
                if (semi < 0 || !TryAppendEntityUtf8(raw.Slice(i + 1, semi), destination, ref dst))
                    ThrowHelper.ThrowFormatException("Invalid or unrecognized XML entity or character reference.");
                i += semi + 2;
                continue;
            }
            if (b == (byte)'\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == (byte)'\n') i++;
                destination[dst++] = isAttribute ? (byte)' ' : (byte)'\n';
                i++;
                continue;
            }
            if (isAttribute && b is (byte)'\t' or (byte)'\n')
            {
                destination[dst++] = (byte)' ';
                i++;
                continue;
            }
            destination[dst++] = b;
            i++;
        }
        return dst;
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

    internal static bool IsValidXmlVersion(ReadOnlySpan<char> value) =>
        value.Length >= 3 && value[0] == '1' && value[1] == '.' && !value[2..].ContainsAnyExceptInRange('0', '9');

    internal static bool IsValidXmlVersion(ReadOnlySpan<byte> value) =>
        value.Length >= 3 && value[0] == (byte)'1' && value[1] == (byte)'.' && !value[2..].ContainsAnyExceptInRange((byte)'0', (byte)'9');

    internal static bool IsValidXmlEncodingName(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || !char.IsAsciiLetter(value[0])) return false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        }
        return true;
    }

    internal static bool IsValidXmlEncodingName(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty || !Ascii.IsValid(value[0]) || !char.IsAsciiLetter((char)value[0])) return false;
        for (int i = 1; i < value.Length; i++)
        {
            byte b = value[i];
            if (!(b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'.' or (byte)'_' or (byte)'-'))
                return false;
        }
        return true;
    }

    internal static bool TryParseXmlBoolean(ReadOnlySpan<byte> trimmed, out bool value)
    {
        if (trimmed.SequenceEqual("true"u8) || trimmed.SequenceEqual("1"u8)) { value = true; return true; }
        if (trimmed.SequenceEqual("false"u8) || trimmed.SequenceEqual("0"u8)) { value = false; return true; }
        value = false;
        return false;
    }

    internal static bool TryParseXmlDecimal(ReadOnlySpan<byte> trimmed, out decimal value)
    {
        // XSD xs:decimal forbids scientific notation ('e'/'E').
        if (trimmed.IsEmpty || trimmed.IndexOfAny((byte)'e', (byte)'E') >= 0) { value = 0; return false; }
        return Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length;
    }

    internal static bool TryParseXmlDouble(ReadOnlySpan<byte> trimmed, out double value)
    {
        if (trimmed.IsEmpty) { value = 0; return false; }
        if (trimmed.SequenceEqual("INF"u8)) { value = double.PositiveInfinity; return true; }
        if (trimmed.SequenceEqual("-INF"u8)) { value = double.NegativeInfinity; return true; }
        if (trimmed.SequenceEqual("NaN"u8)) { value = double.NaN; return true; }
        // Reject non-XSD case-insensitive "infinity"/"inf"/"nan" accepted by Utf8Parser.
        if (IsNonFiniteTokenPrefix(trimmed)) { value = 0; return false; }
        return Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length;
    }

    internal static bool TryParseXmlSingle(ReadOnlySpan<byte> trimmed, out float value)
    {
        if (trimmed.IsEmpty) { value = 0; return false; }
        if (trimmed.SequenceEqual("INF"u8)) { value = float.PositiveInfinity; return true; }
        if (trimmed.SequenceEqual("-INF"u8)) { value = float.NegativeInfinity; return true; }
        if (trimmed.SequenceEqual("NaN"u8)) { value = float.NaN; return true; }
        // Reject non-XSD case-insensitive "infinity"/"inf"/"nan" accepted by Utf8Parser.
        if (IsNonFiniteTokenPrefix(trimmed)) { value = 0; return false; }
        return Utf8Parser.TryParse(trimmed, out value, out int consumed) && consumed == trimmed.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFiniteTokenPrefix(ReadOnlySpan<byte> trimmed) =>
        trimmed[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
        (trimmed.Length > 1 && trimmed[0] is (byte)'+' or (byte)'-' && trimmed[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n');
}
