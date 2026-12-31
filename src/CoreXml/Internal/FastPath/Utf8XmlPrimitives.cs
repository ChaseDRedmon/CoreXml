using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Internal;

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
    internal static readonly SearchValues<byte> SafeElementNoCdataAscii = CreateSafeAscii(allowTabAndLf: true, excludeRightBracket: true);
    internal static readonly SearchValues<byte> SafeElementAscii = CreateSafeAscii(allowTabAndLf: true, excludeRightBracket: false);
    internal static readonly SearchValues<byte> SafeAttributeAscii = CreateSafeAscii(allowTabAndLf: false, excludeRightBracket: false);
    internal static readonly SearchValues<byte> PlainXmlAscii = CreatePlainXmlAscii();
    internal static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static SearchValues<byte> CreateSafeAscii(bool allowTabAndLf, bool excludeRightBracket)
    {
        StackBuffer128<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        int n = 0;
        if (allowTabAndLf)
        {
            buf[n++] = (byte)'\t';
            buf[n++] = (byte)'\n';
        }
        for (int b = 0x20; b <= 0x7F; b++)
        {
            if (b == '&') continue;
            if (excludeRightBracket && b == ']') continue;
            buf[n++] = (byte)b;
        }
        return SearchValues.Create(buf[..n]);
    }

    private static SearchValues<byte> CreatePlainXmlAscii()
    {
        StackBuffer128<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        int n = 0;
        buf[n++] = (byte)'\t';
        buf[n++] = (byte)'\n';
        buf[n++] = (byte)'\r';
        for (int b = 0x20; b <= 0x7F; b++)
            buf[n++] = (byte)b;
        return SearchValues.Create(buf[..n]);
    }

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
        while (start < span.Length && IsXmlSpace(span[start]))
        {
            if (++start == 3 && span.Length >= 32)
            {
                int offset = XmlByteScan.IndexOfNonSpace(span[start..]);
                if (offset < 0) return span[span.Length..];
                start += offset;
                break;
            }
        }
        return TrimEndXmlSpace(span[start..]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> TrimEndXmlSpace(ReadOnlySpan<byte> span)
    {
        int end = span.Length;
        while (end > 0 && IsXmlSpace(span[end - 1]))
        {
            if (--end == span.Length - 3 && end >= 32)
            {
                end = XmlByteScan.LastIndexOfNonSpace(span[..end]) + 1;
                break;
            }
        }
        return span[..end];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsAllXmlSpace(ReadOnlySpan<char> span) =>
        !span.IsEmpty && XmlCharacterScan.IndexOfNonSpace(span) < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLegalXmlByte(byte b) =>
        b >= 0x20 || b == 0x9 || b == 0xA || b == 0xD;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsLegalXmlByte(byte b, bool xml11) =>
        xml11 ? (b >= 0x20 && b != 0x7F) || b == 0x9 || b == 0xA || b == 0xD
              : b >= 0x20 || b == 0x9 || b == 0xA || b == 0xD;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXmlChar(int scalar) =>
        scalar is 0x9 or 0xA or 0xD
            or >= 0x20 and <= 0xD7FF
            or >= 0xE000 and <= 0xFFFD
            or >= 0x10000 and <= 0x10FFFF;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXml11Char(int scalar) =>
        scalar is >= 0x1 and <= 0xD7FF
            or >= 0xE000 and <= 0xFFFD
            or >= 0x10000 and <= 0x10FFFF;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXml11RestrictedChar(int scalar) =>
        scalar is >= 0x1 and <= 0x8 or 0xB or 0xC or >= 0xE and <= 0x1F
            or >= 0x7F and <= 0x84 or >= 0x86 and <= 0x9F;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsXml11LiteralChar(int scalar) =>
        IsXml11Char(scalar) && !IsXml11RestrictedChar(scalar);

    internal static bool HasOnlyValidXmlChars(ReadOnlySpan<char> value)
    {
        int start = value.Length < Vector64<ushort>.Count
            ? 0
            : XmlCharacterScan.ValidPrefixLength(value);
        for (int i = start; i < value.Length; i++)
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

    internal static bool HasNoForbiddenXmlBytes(ReadOnlySpan<byte> bytes) =>
        XmlByteScan.HasNoForbiddenXmlBytes(bytes);

    internal static bool IsValidXmlUtf8(ReadOnlySpan<byte> bytes)
    {
        int firstNonFast = bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
        if (firstNonFast < 0) return true;
        ReadOnlySpan<byte> tail = bytes[firstNonFast..];
        return Utf8.IsValid(tail) && HasNoForbiddenXmlBytes(tail);
    }

    internal static bool TryDecodeXmlUtf8(ReadOnlySpan<byte> bytes, out string text)
    {
        if (bytes.IsEmpty)
        {
            text = string.Empty;
            return true;
        }
        int firstNonFast = bytes.IndexOfAnyExcept(PlainXmlAscii);
        if (firstNonFast < 0)
        {
            // Every byte is validated XML 1.0 ASCII. Widen one byte per
            // character without asking the UTF-8 decoder to count or re-validate.
            text = Encoding.Latin1.GetString(bytes);
            return true;
        }
        ReadOnlySpan<byte> tail = bytes[firstNonFast..];
        if (!HasNoForbiddenXmlBytes(tail))
        {
            text = string.Empty;
            return false;
        }
        return TryTranscodeUtf8WithAsciiPrefix(bytes, firstNonFast, out text);
    }

    internal static string DecodeValidatedUtf8(ReadOnlySpan<byte> validUtf8, int asciiPrefixLength = 0)
    {
        if (validUtf8.IsEmpty)
            return string.Empty;
        if (asciiPrefixLength >= validUtf8.Length)
            return Encoding.Latin1.GetString(validUtf8);
        _ = TryTranscodeUtf8WithAsciiPrefix(validUtf8, asciiPrefixLength, out string text);
        return text;
    }

    private static bool TryTranscodeUtf8WithAsciiPrefix(ReadOnlySpan<byte> bytes, int asciiPrefixLength, out string text)
    {
        if (bytes.Length <= 64)
        {
            StackBuffer64<char> smallStorage = default;
            return TryTranscodeUtf8WithAsciiPrefixInto(bytes, asciiPrefixLength, smallStorage.AsSpan(), out text);
        }
        return TryTranscodeUtf8WithAsciiPrefixLarge(bytes, asciiPrefixLength, out text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryTranscodeUtf8WithAsciiPrefixLarge(ReadOnlySpan<byte> bytes, int asciiPrefixLength, out string text)
    {
        char[]? rented = bytes.Length > 512 ? ArrayPool<char>.Shared.Rent(bytes.Length) : null;
        StackBuffer512<char> dstStorage = default;
        Span<char> dst = rented is not null ? rented.AsSpan(0, bytes.Length) : dstStorage.AsSpan();
        try
        {
            return TryTranscodeUtf8WithAsciiPrefixInto(bytes, asciiPrefixLength, dst, out text);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryTranscodeUtf8WithAsciiPrefixInto(ReadOnlySpan<byte> bytes, int asciiPrefixLength, Span<char> dst, out string text)
    {
        if (asciiPrefixLength > 0)
            Ascii.ToUtf16(bytes[..asciiPrefixLength], dst, out _);
        if (Utf8.ToUtf16(bytes[asciiPrefixLength..], dst[asciiPrefixLength..], out _, out int tailChars, replaceInvalidSequences: false) != OperationStatus.Done)
        {
            text = string.Empty;
            return false;
        }
        int totalChars = asciiPrefixLength + tailChars;
        text = totalChars == 0 ? string.Empty : new string(dst[..totalChars]);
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

    internal static bool TryDecodeCharacterReference(ReadOnlySpan<byte> digits, out int scalar) =>
        TryDecodeCharacterReference(digits, xml11: false, out scalar);

    internal static bool TryDecodeCharacterReference(ReadOnlySpan<byte> digits, bool xml11, out int scalar)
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
        return xml11 ? IsXml11Char(scalar) : IsXmlChar(scalar);
    }

    internal static bool TryDecodeLeadingCharacterReference(
        ReadOnlySpan<byte> span,
        ref SequenceReader<byte> cursor,
        bool isSequence,
        bool xml11,
        out int scalar,
        out int spanConsumed)
    {
        scalar = 0;
        spanConsumed = 0;
        if (!isSequence)
        {
            if (span.Length < 4 || span[0] != (byte)'&' || span[1] != (byte)'#')
                return false;

            int pos = 2;
            bool hex = span[pos] == (byte)'x';
            if (hex) pos++;

            bool sawDigit = false;
            int val = 0;
            while (pos < span.Length)
            {
                byte b = span[pos];
                if (b == (byte)';')
                {
                    if (!sawDigit) return false;
                    if (!(xml11 ? IsXml11Char(val) : IsXmlChar(val))) return false;
                    scalar = val;
                    spanConsumed = pos + 1;
                    return true;
                }

                if (hex)
                {
                    int d = b switch
                    {
                        >= (byte)'0' and <= (byte)'9' => b - '0',
                        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                        _ => -1,
                    };
                    if (d < 0) return false;
                    val = (val << 4) | d;
                }
                else
                {
                    if (b is < (byte)'0' or > (byte)'9') return false;
                    val = val * 10 + (b - '0');
                }

                if (val > 0x10FFFF) return false;
                sawDigit = true;
                pos++;
            }

            return false;
        }

        if (!cursor.TryRead(out byte amp) || amp != (byte)'&' ||
            !cursor.TryRead(out byte hash) || hash != (byte)'#' ||
            !cursor.TryRead(out byte first))
        {
            return false;
        }

        bool seqHex = first == (byte)'x';
        bool seqSawDigit = false;
        int seqVal = 0;
        byte current = first;
        bool hasCurrent = !seqHex;

        while (true)
        {
            if (!hasCurrent && !cursor.TryRead(out current))
                return false;
            hasCurrent = false;

            if (current == (byte)';')
            {
                if (!seqSawDigit) return false;
                if (!(xml11 ? IsXml11Char(seqVal) : IsXmlChar(seqVal))) return false;
                scalar = seqVal;
                return true;
            }

            if (seqHex)
            {
                int d = current switch
                {
                    >= (byte)'0' and <= (byte)'9' => current - '0',
                    >= (byte)'a' and <= (byte)'f' => current - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => current - 'A' + 10,
                    _ => -1,
                };
                if (d < 0) return false;
                seqVal = (seqVal << 4) | d;
            }
            else
            {
                if (current is < (byte)'0' or > (byte)'9') return false;
                seqVal = seqVal * 10 + (current - '0');
            }

            if (seqVal > 0x10FFFF) return false;
            seqSawDigit = true;
        }
    }

    internal static bool IsValidEntityBody(ReadOnlySpan<byte> body, bool xml11 = false)
    {
        if (body.IsEmpty) return false;
        if (body[0] == (byte)'#')
            return TryDecodeCharacterReference(body[1..], xml11, out _);
        return TryDecodePredefinedEntity(body, out _);
    }

    internal static bool TryAppendEntity(ReadOnlySpan<byte> entity, Span<char> dest, ref int written)
    {
        if (entity.IsEmpty) return false;
        if (entity[0] == (byte)'#')
        {
            if (!TryDecodeCharacterReference(entity[1..], out int value))
                return false;
            written += new Rune(value).EncodeToUtf16(dest[written..]);
            return true;
        }
        if (TryDecodePredefinedEntity(entity, out char ch))
        {
            dest[written++] = ch;
            return true;
        }
        return false;
    }

    internal static bool TryAppendEntityUtf8(ReadOnlySpan<byte> entity, Span<byte> dest, ref int written, bool xml11 = false)
    {
        if (entity.IsEmpty) return false;
        if (entity[0] == (byte)'#')
        {
            if (!TryDecodeCharacterReference(entity[1..], xml11, out int scalar))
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

    internal static bool TryDecodeElementTextUtf8(ReadOnlySpan<byte> utf8, out string value)
    {
        if (utf8.IsEmpty)
        {
            value = string.Empty;
            return true;
        }
        int firstSpecial = utf8.IndexOfAnyExcept(SafeElementNoCdataAscii);
        if (firstSpecial < 0)
        {
            value = Encoding.Latin1.GetString(utf8);
            return true;
        }
        return TryDecodeAndUnescapeXmlUtf8(utf8, firstSpecial, isAttribute: false, rejectCdataClose: true, out value);
    }

    internal static bool TryDecodeAttributeTextUtf8(ReadOnlySpan<byte> utf8, out string value)
    {
        if (utf8.IsEmpty)
        {
            value = string.Empty;
            return true;
        }
        int firstSpecial = utf8.IndexOfAnyExcept(SafeAttributeAscii);
        if (firstSpecial < 0)
        {
            value = Encoding.Latin1.GetString(utf8);
            return true;
        }
        return TryDecodeAndUnescapeXmlUtf8(utf8, firstSpecial, isAttribute: true, rejectCdataClose: false, out value);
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
        int firstSpecial = utf8.IndexOfAnyExcept(isAttribute ? SafeAttributeAscii : SafeElementAscii);
        if (firstSpecial < 0)
        {
            value = Encoding.Latin1.GetString(utf8);
            return true;
        }
        return TryDecodeAndUnescapeXmlUtf8(utf8, firstSpecial, isAttribute, rejectCdataClose: false, out value);
    }

    /// <summary>
    /// Fused single-pass XML 1.0 UTF-8 validation, optional <c>]]&gt;</c> rejection, line-ending / attribute-whitespace
    /// normalization, and predefined/numeric entity expansion starting at <paramref name="firstSpecial"/> (where
    /// <c>utf8[..firstSpecial]</c> is already verified safe ASCII).
    /// </summary>
    internal static bool TryDecodeAndUnescapeXmlUtf8(
        ReadOnlySpan<byte> utf8,
        int firstSpecial,
        bool isAttribute,
        bool rejectCdataClose,
        out string value,
        bool rejectLt = false)
    {
        if ((uint)firstSpecial >= (uint)utf8.Length)
        {
            value = utf8.IsEmpty ? string.Empty : Encoding.Latin1.GetString(utf8);
            return true;
        }

        byte stopByte = utf8[firstSpecial];
        if (stopByte < 0x20 && stopByte is not ((byte)'\r' or (byte)'\n' or (byte)'\t'))
        {
            value = string.Empty;
            return false;
        }
        if (rejectLt && stopByte == (byte)'<')
        {
            value = string.Empty;
            return false;
        }

        // Fast non-ASCII path when there are no entities, CRs, attribute whitespace, or CDATA ']]>' triggers.
        if (stopByte >= 0x80)
        {
            ReadOnlySpan<byte> tail = utf8[firstSpecial..];
            bool hasUnescapeTrigger = isAttribute
                ? (XmlByteScan.IndexOfAttributeSpecial(tail) >= 0 || (rejectLt && tail.IndexOf((byte)'<') >= 0))
                : (rejectCdataClose
                    ? tail.IndexOfAny((byte)'&', (byte)'\r', (byte)']') >= 0
                    : tail.IndexOfAny((byte)'&', (byte)'\r') >= 0);
            if (!hasUnescapeTrigger)
            {
                if (!HasNoForbiddenXmlBytes(tail))
                {
                    value = string.Empty;
                    return false;
                }
                return TryTranscodeUtf8WithAsciiPrefix(utf8, firstSpecial, out value);
            }
        }

        if (utf8.Length <= 32)
        {
            StackBuffer32<char> smallStorage = default;
            return TryDecodeAndUnescapeXmlUtf8Into(utf8, firstSpecial, isAttribute, rejectCdataClose, rejectLt, smallStorage.AsSpan(), out value);
        }
        return TryDecodeAndUnescapeXmlUtf8Large(utf8, firstSpecial, isAttribute, rejectCdataClose, rejectLt, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDecodeAndUnescapeXmlUtf8Large(
        ReadOnlySpan<byte> utf8,
        int firstSpecial,
        bool isAttribute,
        bool rejectCdataClose,
        bool rejectLt,
        out string value)
    {
        char[]? rented = utf8.Length > 256 ? ArrayPool<char>.Shared.Rent(utf8.Length) : null;
        StackBuffer256<char> destStorage = default;
        Span<char> dest = rented is not null ? rented.AsSpan(0, utf8.Length) : destStorage.AsSpan();
        try
        {
            return TryDecodeAndUnescapeXmlUtf8Into(utf8, firstSpecial, isAttribute, rejectCdataClose, rejectLt, dest, out value);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
        }
    }

    private static bool TryDecodeAndUnescapeXmlUtf8Into(
        ReadOnlySpan<byte> utf8,
        int firstSpecial,
        bool isAttribute,
        bool rejectCdataClose,
        bool rejectLt,
        Span<char> dest,
        out string value)
    {
        if (firstSpecial > 0)
            Ascii.ToUtf16(utf8[..firstSpecial], dest, out _);
        int written = firstSpecial;
        int i = firstSpecial;
        SearchValues<byte> safeSet = isAttribute
            ? SafeAttributeAscii
            : (rejectCdataClose ? SafeElementNoCdataAscii : SafeElementAscii);

        while (i < utf8.Length)
        {
            // Inline up to 16 safe ASCII bytes so dense entity runs avoid per-entity SearchValues/Ascii.ToUtf16 overhead.
            int asciiRun = 0;
            if (!isAttribute)
            {
                while (i < utf8.Length && asciiRun < 16)
                {
                    byte c = utf8[i];
                    if (c >= 0x20 && c <= 0x7F)
                    {
                        if (c == (byte)'&') break;
                        if (rejectCdataClose && c == (byte)']' && i + 2 < utf8.Length && utf8[i + 1] == (byte)']' && utf8[i + 2] == (byte)'>')
                        {
                            value = string.Empty;
                            return false;
                        }
                        dest[written++] = (char)c;
                        i++;
                        asciiRun++;
                        continue;
                    }
                    if (c is (byte)'\n' or (byte)'\t')
                    {
                        dest[written++] = (char)c;
                        i++;
                        asciiRun++;
                        continue;
                    }
                    break;
                }
            }
            else
            {
                while (i < utf8.Length && asciiRun < 16)
                {
                    byte c = utf8[i];
                    if (c >= 0x20 && c <= 0x7F && c != (byte)'&')
                    {
                        if (rejectLt && c == (byte)'<')
                        {
                            value = string.Empty;
                            return false;
                        }
                        dest[written++] = (char)c;
                        i++;
                        asciiRun++;
                        continue;
                    }
                    break;
                }
            }

            if (asciiRun == 16)
            {
                if (utf8.Length - i < 16)
                    continue;
                ReadOnlySpan<byte> rest = utf8[i..];
                int bulk = rest.IndexOfAnyExcept(safeSet);
                if (bulk < 0) bulk = rest.Length;
                if (bulk > 0)
                {
                    if (rejectLt && rest[..bulk].IndexOf((byte)'<') >= 0)
                    {
                        value = string.Empty;
                        return false;
                    }
                    Ascii.ToUtf16(rest[..bulk], dest[written..], out _);
                    written += bulk;
                    i += bulk;
                }
            }

            if (i >= utf8.Length) break;

            byte b = utf8[i];
            if (b == (byte)'&')
            {
                ReadOnlySpan<byte> rem = utf8[(i + 1)..];
                if (rem.Length >= 4)
                {
                    uint u32 = BinaryPrimitives.ReadUInt32LittleEndian(rem);
                    if (u32 == 0x3B706D61u) // "amp;"
                    {
                        dest[written++] = '&';
                        i += 5;
                        continue;
                    }
                    if ((u32 & 0x00FFFFFFu) == 0x003B746Cu) // "lt;"
                    {
                        dest[written++] = '<';
                        i += 4;
                        continue;
                    }
                    if ((u32 & 0x00FFFFFFu) == 0x003B7467u) // "gt;"
                    {
                        dest[written++] = '>';
                        i += 4;
                        continue;
                    }
                    if (rem.Length >= 5 && rem[4] == (byte)';')
                    {
                        if (u32 == 0x746F7571u) // "quot;"
                        {
                            dest[written++] = '"';
                            i += 6;
                            continue;
                        }
                        if (u32 == 0x736F7061u) // "apos;"
                        {
                            dest[written++] = '\'';
                            i += 6;
                            continue;
                        }
                    }
                }
                else if (rem.Length == 3 && rem[2] == (byte)';' && rem[1] == (byte)'t')
                {
                    if (rem[0] == (byte)'l') { dest[written++] = '<'; i += 4; continue; }
                    if (rem[0] == (byte)'g') { dest[written++] = '>'; i += 4; continue; }
                }

                int semiRel = rem.IndexOf((byte)';');
                if (semiRel < 0 || !TryAppendEntity(rem[..semiRel], dest, ref written))
                {
                    value = string.Empty;
                    return false;
                }
                i += 2 + semiRel;
            }
            else if (b == (byte)']')
            {
                if (rejectCdataClose && i + 2 < utf8.Length && utf8[i + 1] == (byte)']' && utf8[i + 2] == (byte)'>')
                {
                    value = string.Empty;
                    return false;
                }
                dest[written++] = ']';
                i++;
            }
            else if (b == (byte)'\r')
            {
                dest[written++] = isAttribute ? ' ' : '\n';
                i += (i + 1 < utf8.Length && utf8[i + 1] == (byte)'\n') ? 2 : 1;
            }
            else if (b is (byte)'\n' or (byte)'\t')
            {
                dest[written++] = isAttribute ? ' ' : (char)b;
                i++;
            }
            else if (b >= 0x80)
            {
                if (Rune.DecodeFromUtf8(utf8[i..], out Rune rune, out int consumed) != OperationStatus.Done ||
                    !IsXmlChar(rune.Value))
                {
                    value = string.Empty;
                    return false;
                }
                if (rune.Value <= 0xFFFF)
                    dest[written++] = (char)rune.Value;
                else
                    written += rune.EncodeToUtf16(dest[written..]);
                i += consumed;
            }
            else
            {
                value = string.Empty;
                return false;
            }
        }

        value = written == 0 ? string.Empty : new string(dest[..written]);
        return true;
    }

    /// <summary>
    /// Normalizes line endings (and optional attribute whitespace) and optionally expands predefined
    /// and numeric XML 1.0 entity references from UTF-8 into UTF-8 <paramref name="destination"/>.
    /// Throws <see cref="FormatException"/> on unterminated, unrecognized, or illegal entity/character references.
    /// </summary>
    internal static int UnescapeToUtf8(ReadOnlySpan<byte> raw, bool expandEntities, bool isAttribute, Span<byte> destination, bool xml11 = false)
    {
        int dst = 0;
        int plain = 0;
        int threshold = 4;
        for (int i = 0; i < raw.Length;)
        {
            byte b = raw[i++];
            if (expandEntities && b == (byte)'&')
            {
                plain = 0;
                ReadOnlySpan<byte> name = raw[i..];
                if (!name.IsEmpty && name[0] != '#')
                {
                    if (name.StartsWith("amp;"u8)) { destination[dst++] = (byte)'&'; i += 4; continue; }
                    if (name.StartsWith("lt;"u8)) { destination[dst++] = (byte)'<'; i += 3; continue; }
                    if (name.StartsWith("gt;"u8)) { destination[dst++] = (byte)'>'; i += 3; continue; }
                    if (name.StartsWith("quot;"u8)) { destination[dst++] = (byte)'"'; i += 5; continue; }
                    if (name.StartsWith("apos;"u8)) { destination[dst++] = (byte)'\''; i += 5; continue; }
                }
                int semi = raw[i..].IndexOf((byte)';');
                if (semi < 0 || !TryAppendEntityUtf8(raw.Slice(i, semi), destination, ref dst, xml11))
                    ThrowHelper.ThrowFormatException("Invalid or unrecognized XML entity or character reference.");
                i += semi + 1;
                continue;
            }
            if (b == (byte)'\r')
            {
                plain = 0;
                if (i < raw.Length && raw[i] == (byte)'\n') i++;
                else if (xml11 && i + 1 < raw.Length && raw[i] == 0xC2 && raw[i + 1] == 0x85) i += 2;
                destination[dst++] = isAttribute ? (byte)' ' : (byte)'\n';
                continue;
            }
            if (xml11)
            {
                if (b == 0xC2 && i < raw.Length && raw[i] == 0x85)
                {
                    plain = 0;
                    i++;
                    destination[dst++] = isAttribute ? (byte)' ' : (byte)'\n';
                    continue;
                }
                if (b == 0xE2 && i + 1 < raw.Length && raw[i] == 0x80 && raw[i + 1] == 0xA8)
                {
                    plain = 0;
                    i += 2;
                    destination[dst++] = isAttribute ? (byte)' ' : (byte)'\n';
                    continue;
                }
            }
            if (isAttribute && b is (byte)'\t' or (byte)'\n')
            {
                plain = 0;
                destination[dst++] = (byte)' ';
                continue;
            }
            destination[dst++] = b;
            if (xml11 || ++plain != threshold || raw.Length - i < 16) continue;

            // Copy entire plain runs. Span.CopyTo permits the segmented reader
            // to compact a normalized value in place without an extra rental.
            ReadOnlySpan<byte> rest = raw[i..];
            int next = isAttribute ? XmlByteScan.IndexOfAttributeSpecial(rest)
                : expandEntities ? rest.IndexOfAny((byte)'&', (byte)'\r') : rest.IndexOf((byte)'\r');
            if (next < 0)
            {
                rest.CopyTo(destination[dst..]);
                return dst + rest.Length;
            }
            // Delay the next search after a short run of ordinary bytes.
            threshold = next < 8 ? 12 : 4;
            rest[..next].CopyTo(destination[dst..]);
            i += next;
            dst += next;
            plain = 0;
        }
        return dst;
    }

    // XML 1.0 leaves NEL, LS and PS alone. Only CR and CRLF become LF.
    // XML 1.1 additionally normalizes CR+NEL, NEL (U+0085), and LS (U+2028) to LF without collapsing CR+LS.
    internal static string NormalizeLineEndings(string value, bool xml11 = false)
    {
        if (xml11)
        {
            int first11 = value.AsSpan().IndexOfAny('\r', '\u0085', '\u2028');
            if (first11 < 0) return value;
            var sb = new StringBuilder(value.Length);
            sb.Append(value, 0, first11);
            for (int i = first11; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\r')
                {
                    sb.Append('\n');
                    if (i + 1 < value.Length && value[i + 1] is '\n' or '\u0085')
                        i++;
                }
                else if (c is '\u0085' or '\u2028')
                {
                    sb.Append('\n');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
        int first = value.IndexOf('\r', StringComparison.Ordinal);
        if (first < 0) return value;
        int pairs = XmlCharacterScan.CountCrLf(value.AsSpan(first));
        if (pairs == 0) return value.Replace('\r', '\n');
        return string.Create(value.Length - pairs, (value, first), static (destination, state) =>
        {
            var (source, start) = state;
            source.AsSpan(0, start).CopyTo(destination);
            int pos = start, written = start;
            // In dense CRLF input, avoid a new span search for every few characters.
            if (source.Length - destination.Length > (source.Length - start) / 16)
            {
                while (pos < source.Length)
                {
                    char c = source[pos++];
                    if (c == '\r')
                    {
                        c = '\n';
                        if (pos < source.Length && source[pos] == '\n') pos++;
                    }
                    destination[written++] = c;
                }
                return;
            }
            while (pos < source.Length)
            {
                if (source[pos] == '\r')
                {
                    destination[written++] = '\n';
                    if (++pos < source.Length && source[pos] == '\n') pos++;
                    continue;
                }
                int length = source.AsSpan(pos).IndexOf('\r');
                if (length < 0)
                {
                    source.AsSpan(pos).CopyTo(destination[written..]);
                    return;
                }
                source.AsSpan(pos, length).CopyTo(destination[written..]);
                pos += length;
                written += length;
            }
        });
    }

    internal static bool IsValidXmlVersion(ReadOnlySpan<char> value) =>
        value.Length >= 3 && value[0] == '1' && value[1] == '.' && !value[2..].ContainsAnyExceptInRange('0', '9');

    internal static bool IsValidXmlVersion(ReadOnlySpan<byte> value) =>
        value.Length >= 3 && value[0] == (byte)'1' && value[1] == (byte)'.' && !value[2..].ContainsAnyExceptInRange((byte)'0', (byte)'9');

    private static readonly SearchValues<char> s_encNameChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._-");
    private static readonly SearchValues<byte> s_encNameBytes =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._-"u8);

    internal static bool IsValidXmlEncodingName(ReadOnlySpan<char> value) =>
        !value.IsEmpty && char.IsAsciiLetter(value[0]) && !value[1..].ContainsAnyExcept(s_encNameChars);

    internal static bool IsValidXmlEncodingName(ReadOnlySpan<byte> value) =>
        !value.IsEmpty && char.IsAsciiLetter((char)value[0]) && !value[1..].ContainsAnyExcept(s_encNameBytes);

    /// <summary>Returns <see langword="true"/> if <paramref name="utf8"/> equals <paramref name="utf16"/> with zero heap allocations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Utf8EqualsUtf16(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> utf16)
    {
        // Every non-ASCII scalar needs more UTF-8 bytes than UTF-16 code units,
        // so an equal-length match must be entirely ASCII.
        if (utf8.Length == utf16.Length) return Ascii.Equals(utf8, utf16);
        if (utf8.Length < utf16.Length || Ascii.IsValid(utf16)) return false;
        return Utf8EqualsUtf16Slow(utf8, utf16);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Utf8EqualsUtf16Slow(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> utf16)
    {
        int bytePos = 0;
        StackBuffer4<byte> runeStorage = default;
        Span<byte> runeBytes = runeStorage.AsSpan();
        int i = 0;
        while (i < utf16.Length)
        {
            if (Rune.DecodeFromUtf16(utf16[i..], out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            if (!rune.TryEncodeToUtf8(runeBytes, out int len))
                return false;
            if (bytePos + len > utf8.Length)
                return false;
            if (!utf8.Slice(bytePos, len).SequenceEqual(runeBytes[..len]))
                return false;
            bytePos += len;
            i += consumed;
        }
        return bytePos == utf8.Length;
    }

    /// <summary>Compares two UTF-8 byte spans using ordinal case-insensitive semantics (ASCII fast path with Unicode <see cref="StringComparison.OrdinalIgnoreCase"/> fallback).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool EqualsIgnoreCaseAsciiOrUtf8(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.SequenceEqual(right))
            return true;
        if (left.Length == right.Length && Ascii.EqualsIgnoreCase(left, right))
            return true;
        if (Ascii.IsValid(left) && Ascii.IsValid(right))
            return false;
        return EqualsIgnoreCaseUtf8Slow(left, right);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool EqualsIgnoreCaseUtf8Slow(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        char[]? rentedLeft = left.Length > 256 ? ArrayPool<char>.Shared.Rent(left.Length) : null;
        char[]? rentedRight = right.Length > 256 ? ArrayPool<char>.Shared.Rent(right.Length) : null;
        StackBuffer256<char> leftStorage = default;
        StackBuffer256<char> rightStorage = default;
        try
        {
            Span<char> leftBuf = rentedLeft is not null ? rentedLeft.AsSpan(0, left.Length) : leftStorage.AsSpan();
            Span<char> rightBuf = rentedRight is not null ? rentedRight.AsSpan(0, right.Length) : rightStorage.AsSpan();
            if (Utf8.ToUtf16(left, leftBuf, out _, out int leftChars, replaceInvalidSequences: false) != OperationStatus.Done ||
                Utf8.ToUtf16(right, rightBuf, out _, out int rightChars, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                return false;
            }
            return leftBuf[..leftChars].Equals(rightBuf[..rightChars], StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (rentedLeft is not null) ZeroingArrayPool.Return(rentedLeft);
            if (rentedRight is not null) ZeroingArrayPool.Return(rentedRight);
        }
    }

    /// <summary>Compares a UTF-8 byte span against a UTF-16 char span using ordinal case-insensitive semantics.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Utf8EqualsUtf16IgnoreCase(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> utf16)
    {
        if (utf8.Length == utf16.Length && Ascii.EqualsIgnoreCase(utf8, utf16))
            return true;
        if (Ascii.IsValid(utf8) && Ascii.IsValid(utf16))
            return false;
        return Utf8EqualsUtf16IgnoreCaseSlow(utf8, utf16);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Utf8EqualsUtf16IgnoreCaseSlow(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> utf16)
    {
        char[]? rented = utf8.Length > 256 ? ArrayPool<char>.Shared.Rent(utf8.Length) : null;
        StackBuffer256<char> storage = default;
        try
        {
            Span<char> buf = rented is not null ? rented.AsSpan(0, utf8.Length) : storage.AsSpan();
            if (Utf8.ToUtf16(utf8, buf, out _, out int chars, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return buf[..chars].Equals(utf16, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (rented is not null) ZeroingArrayPool.Return(rented);
        }
    }
}
