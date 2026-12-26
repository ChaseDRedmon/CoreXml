using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

public ref partial struct FastXmlReader
{
    private enum SimpleReadStatus : byte
    {
        Ok = 0,
        UseTextFallback = 1,
        Error = 2,
        SpacedBase64 = 3
    }

    private SimpleReadStatus TryReadSimpleElementUtf8(out ReadOnlySpan<byte> trimmed, bool base64 = false, bool trim = true)
    {
        int start = _i;
        ReadOnlySpan<byte> remaining = _bytes[start..];
        int special = -1;
        int lt = base64
            ? XmlBase64Whitespace.FindMarkup(remaining, out special)
            : remaining.IndexOf((byte)'<');
        if (lt < 0 || start + lt + 1 >= _bytes.Length)
        {
            StructuralError = true;
            trimmed = default;
            return SimpleReadStatus.Error;
        }
        byte next = _bytes[start + lt + 1];
        if (next != (byte)'/')
        {
            // Comment, PI, or CDATA inside a scalar element: fall back to ReadText() without touching _i.
            if (next is (byte)'!' or (byte)'?')
            {
                trimmed = default;
                return SimpleReadStatus.UseTextFallback;
            }
            StructuralError = true;
            trimmed = default;
            return SimpleReadStatus.Error;
        }
        ReadOnlySpan<byte> raw = _bytes.Slice(start, lt);
        if (base64 ? special >= 0 && raw[special..].Contains((byte)'&') : raw.Contains((byte)'&'))
        {
            // Character/entity references inside a scalar element: fall back to ReadText() without touching _i.
            trimmed = default;
            return SimpleReadStatus.UseTextFallback;
        }
        int closeTagStart = start + lt;
        int gt = IndexOf((byte)'>', closeTagStart + 2);
        if (gt < 0 || !NameMatchesTop(CloseName(closeTagStart + 2, gt)))
        {
            StructuralError = true;
            trimmed = default;
            return SimpleReadStatus.Error;
        }
        PopName();
        PopNamespace();
        _i = gt + 1;

        if (!trim)
        {
            trimmed = raw;
            if (trimmed.IsEmpty)
            {
                StructuralError = true;
                return SimpleReadStatus.Error;
            }
            return SimpleReadStatus.Ok;
        }

        trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
        if (base64 && special >= 0 && (trimmed.Length == raw.Length ||
            trimmed.IndexOfAnyInRange((byte)0, (byte)' ') >= 0))
            return SimpleReadStatus.SpacedBase64;
        if (!base64 && trimmed.IsEmpty)
        {
            StructuralError = true;
            return SimpleReadStatus.Error;
        }
        return SimpleReadStatus.Ok;
    }

    private const NumberStyles UnsignedIntStyles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadByte(out byte value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && byte.TryParse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadSByte(out sbyte value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && sbyte.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadInt16(out short value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && short.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadUInt16(out ushort value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && ushort.TryParse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadUInt32(out uint value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && uint.TryParse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadUInt64(out ulong value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && ulong.TryParse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadTimeSpan(out TimeSpan value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarDuration.TryParseUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = ScalarDuration.Parse(text); return true; }
                catch (Exception ex) when (ex is FormatException or OverflowException) { }
            }
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal bool TryReadEnum<T>(out T value) where T : struct
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> raw, base64: false, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (Scalar.TryParseFastEnumUtf8(raw, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Scalar.TryParseFastEnumText(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal bool TryReadEnumBoxed(Type enumType, [NotNullWhen(true)] out object? value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> raw, base64: false, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (Scalar.TryParseEnumUtf8(raw, enumType, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Scalar.TryParseEnumText(text, enumType, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    public bool TryReadInt32(out int value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    public bool TryReadInt64(out long value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    public bool TryReadBoolean(out bool value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (XmlScalar.TryParseBoolean(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseBoolean(text, out value))
                return true;
        }
        value = false;
        StructuralError = true;
        return false;
    }

    public bool TryReadDouble(out double value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (XmlScalar.TryParseDouble(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = FastScalar.ParseDouble(text); return true; }
                catch (Exception ex) when (ex is FormatException or OverflowException) { }
            }
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    public bool TryReadFloat(out float value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (XmlScalar.TryParseSingle(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = FastScalar.ParseSingle(text); return true; }
                catch (Exception ex) when (ex is FormatException or OverflowException) { }
            }
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    public bool TryReadDecimal(out decimal value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (XmlScalar.TryParseDecimal(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && decimal.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite, System.Globalization.NumberFormatInfo.InvariantInfo, out value))
                return true;
        }
        value = 0;
        StructuralError = true;
        return false;
    }

    public bool TryReadBase64(out byte[] value)
    {
        if (StructuralError)
        {
            value = [];
            return false;
        }
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            value = [];
            return true;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> trimmed, base64: true);
        if (status == SimpleReadStatus.UseTextFallback)
            return TryDecodeBase64String(ReadText(), out value);
        if (status == SimpleReadStatus.Error)
        {
            value = [];
            return false;
        }
        if (trimmed.IsEmpty)
        {
            value = [];
            return true;
        }
        bool valid = status == SimpleReadStatus.Ok
            ? TryDecodeCompactBase64Utf8(trimmed, out value)
            : TryDecodeSpacedBase64Utf8(trimmed, out value);
        if (!valid) StructuralError = true;
        return valid;
    }

    private static bool TryDecodeSpacedBase64Utf8(ReadOnlySpan<byte> span, out byte[] value)
    {
        // Compact short values directly. For larger values, count first so
        // only the final byte array grows with the size of the XML document.
        const int BlockSize = 2048;
        StackBuffer2048<byte> blockStorage = default;
        Span<byte> block = blockStorage.AsSpan(Math.Min(span.Length, BlockSize));
        if (span.Length <= BlockSize)
        {
            int count = XmlBase64Whitespace.RemoveSpacing(span, block);
            // A nonempty trimmed value contains at least one non-space byte.
            return TryDecodeCompactBase64Utf8(block[..count], out value);
        }

        value = [];
        int size = span.Length - XmlBase64Whitespace.WhitespaceCount(span);
        if ((size & 3) != 0 || size < 4) return false;
        int length = (size / 4) * 3;
        if (span[^1] == '=')
        {
            int before = XmlByteScan.LastIndexOfNonSpace(span[..^1]);
            length -= before >= 0 && span[before] == '=' ? 2 : 1;
        }

        byte[] result = new byte[length];
        int carry = 0;
        int output = 0;
        while (!span.IsEmpty)
        {
            int raw = Math.Min(span.Length, block.Length - carry);
            int used = carry + XmlBase64Whitespace.RemoveSpacing(span[..raw], block[carry..]);
            span = span[raw..];
            int aligned = used & ~3;
            carry = used - aligned;
            if (aligned == 0) continue;

            // The caller already trimmed XML whitespace. A padded group
            // cannot be followed by more symbols, even in a later block.
            if (block[aligned - 1] == '=' && (!span.IsEmpty || carry != 0)) return false;
            OperationStatus status = Base64.DecodeFromUtf8(block[..aligned], result.AsSpan(output),
                out int read, out int written);
            if (status != OperationStatus.Done || read != aligned) return false;
            output += written;
            block.Slice(aligned, carry).CopyTo(block);
        }
        if (carry != 0 || output != result.Length) return false;
        value = result;
        return true;
    }

    internal static bool TryDecodeCompactBase64Utf8(ReadOnlySpan<byte> utf8, out byte[] value)
    {
        if (utf8.IsEmpty)
        {
            value = [];
            return true;
        }
        if ((utf8.Length & 3) != 0)
        {
            value = [];
            return false;
        }
        int pad = 0;
        if (utf8[^1] == (byte)'=')
        {
            pad = 1;
            if (utf8[^2] == (byte)'=')
                pad = 2;
        }
        int decodedLen = (utf8.Length / 4) * 3 - pad;
        byte[] result = new byte[decodedLen];
        OperationStatus status = Base64.DecodeFromUtf8(utf8, result, out int consumed, out int written);
        if (status == OperationStatus.Done && consumed == utf8.Length && written == decodedLen)
        {
            value = result;
            return true;
        }
        value = [];
        return false;
    }

    private bool TryDecodeBase64String(string text, out byte[] value)
    {
        if (StructuralError)
        {
            value = [];
            return false;
        }
        try
        {
            value = Convert.FromBase64String(text);
            return true;
        }
        catch (FormatException)
        {
            StructuralError = true;
            value = [];
            return false;
        }
    }

    public bool TryReadGuid(out Guid value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
            if (s.Length == 32 && Utf8Parser.TryParse(s, out value, out c, 'N') && c == s.Length)
                return true;
            if (s.Length <= 68 && Ascii.IsValid(s) && Utf8XmlPrimitives.HasNoForbiddenXmlBytes(s) &&
                Guid.TryParse(s, null, out value))
            {
                return true;
            }
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Guid.TryParse(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    public bool TryReadDateTime(out DateTime value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarCalendar.TryParseDateTimeUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = ScalarCalendar.ParseDateTime(text); return true; }
                catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException) { }
            }
        }
        value = default;
        StructuralError = true;
        return false;
    }

    public bool TryReadDateTimeOffset(out DateTimeOffset value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarCalendar.TryParseDateTimeOffsetUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = ScalarCalendar.ParseDateTimeOffset(text); return true; }
                catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException) { }
            }
        }
        value = default;
        StructuralError = true;
        return false;
    }

    private SimpleReadStatus TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, bool trim)
    {
        int start = _i;
        ReadOnlySpan<byte> remaining = _bytes[start..];
        int lt = remaining.IndexOf((byte)'<');
        if (lt < 0 || start + lt + 1 >= _bytes.Length)
        {
            StructuralError = true;
            raw = default;
            return SimpleReadStatus.Error;
        }
        byte next = _bytes[start + lt + 1];
        if (next != (byte)'/')
        {
            if (next is (byte)'!' or (byte)'?')
            {
                raw = default;
                return SimpleReadStatus.UseTextFallback;
            }
            StructuralError = true;
            raw = default;
            return SimpleReadStatus.Error;
        }
        ReadOnlySpan<byte> slice = _bytes.Slice(start, lt);
        if (slice.IndexOfAnyExcept(Utf8XmlPrimitives.SafeElementNoCdataAscii) >= 0)
        {
            raw = default;
            return SimpleReadStatus.UseTextFallback;
        }
        int closeTagStart = start + lt;
        int gt = IndexOf((byte)'>', closeTagStart + 2);
        if (gt < 0 || !NameMatchesTop(CloseName(closeTagStart + 2, gt)))
        {
            StructuralError = true;
            raw = default;
            return SimpleReadStatus.Error;
        }
        PopName();
        PopNamespace();
        _i = gt + 1;
        raw = trim ? Utf8XmlPrimitives.TrimXmlSpace(slice) : slice;
        return SimpleReadStatus.Ok;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadChar(out char value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (s[0] != (byte)'+' && Utf8Parser.TryParse(s, out ushort u16, out int c) && c == s.Length)
            {
                value = (char)u16;
                return true;
            }
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && ushort.TryParse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo, out ushort u16))
            {
                value = (char)u16;
                return true;
            }
        }
        value = '\0';
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadHalf(out Half value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (TryParseHalfUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && TryParseHalfText(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal static bool TryParseHalfUtf8(ReadOnlySpan<byte> s, out Half value)
    {
        if (s.IsEmpty || s[^1] == 0) { value = default; return false; }
        if (s.SequenceEqual("-INF"u8)) { value = Half.NegativeInfinity; return true; }
        if (s.SequenceEqual("INF"u8)) { value = Half.PositiveInfinity; return true; }
        if (s.SequenceEqual("NaN"u8)) { value = Half.NaN; return true; }
        if (s[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
            (s.Length > 1 && s[0] is (byte)'+' or (byte)'-' && s[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n'))
        {
            value = default;
            return false;
        }
        if (!Half.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, NumberFormatInfo.InvariantInfo, out value))
            return false;
        if (value == Half.Zero && s[0] == (byte)'-')
            value = Half.NegativeZero;
        return true;
    }

    internal static bool TryParseHalfText(string text, out Half value)
    {
        try
        {
            value = Scalar.ParseHalf(text);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            value = default;
            return false;
        }
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadInt128(out Int128 value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (s[^1] != 0 && Int128.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Int128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadUInt128(out UInt128 value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (s[^1] != 0 && UInt128.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && UInt128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadDateOnly(out DateOnly value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (XmlScalar.TryParseDateOnly(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && DateOnly.TryParseExact(text.AsSpan().Trim(" \t\r\n"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadTimeOnly(out TimeOnly value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarCalendar.TryParseTimeOnlyUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError)
            {
                try { value = ScalarCalendar.ParseTimeOnly(text); return true; }
                catch (FormatException) { }
            }
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadHexBinary(out XmlHexBinary value)
    {
        if (StructuralError)
        {
            value = default;
            return false;
        }
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            value = new XmlHexBinary(Array.Empty<byte>());
            return true;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> s, trim: true);
        if (status == SimpleReadStatus.Ok)
        {
            if (TryDecodeHexUtf8(s, out byte[] bytes))
            {
                value = new XmlHexBinary(bytes);
                return true;
            }
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && TryDecodeHexText(text, out byte[] bytes))
            {
                value = new XmlHexBinary(bytes);
                return true;
            }
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal static bool TryDecodeHexUtf8(ReadOnlySpan<byte> hexUtf8, out byte[] bytes)
    {
        if (hexUtf8.IsEmpty)
        {
            bytes = [];
            return true;
        }
        if ((hexUtf8.Length & 1) != 0)
        {
            bytes = [];
            return false;
        }
        byte[] dst = new byte[hexUtf8.Length >> 1];
        for (int i = 0, j = 0; i < hexUtf8.Length; i += 2, j++)
        {
            int hi = HexNibble(hexUtf8[i]);
            int lo = HexNibble(hexUtf8[i + 1]);
            if ((hi | lo) < 0)
            {
                bytes = [];
                return false;
            }
            dst[j] = (byte)((hi << 4) | lo);
        }
        bytes = dst;
        return true;
    }

    internal static bool TryDecodeHexText(string text, out byte[] bytes)
    {
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
        {
            bytes = [];
            return true;
        }
        try
        {
            bytes = Convert.FromHexString(trimmed);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static int HexNibble(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        _ => -1
    };

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadMemoryByte(out Memory<byte> value)
    {
        if (TryReadBase64(out byte[] bytes))
        {
            value = new Memory<byte>(bytes);
            return true;
        }
        value = default;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadReadOnlyMemoryByte(out ReadOnlyMemory<byte> value)
    {
        if (TryReadBase64(out byte[] bytes))
        {
            value = new ReadOnlyMemory<byte>(bytes);
            return true;
        }
        value = default;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadVersion([NotNullWhen(true)] out Version? value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Ascii.IsValid(s) && Utf8XmlPrimitives.HasNoForbiddenXmlBytes(s) && Version.TryParse(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Version.TryParse(text, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    internal bool TryReadExtendedEnum<T>(out T value) where T : struct
    {
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            if (Scalar.TryParseAllEnumUtf8(ReadOnlySpan<byte>.Empty, out value))
                return true;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (Scalar.TryParseAllEnumUtf8(raw, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Scalar.TryParseAllEnumText(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal bool TryReadExtendedEnumBoxed(Type enumType, [NotNullWhen(true)] out object? value)
    {
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            if (Scalar.TryParseAllEnumBoxedUtf8(ReadOnlySpan<byte>.Empty, enumType, out value))
                return true;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (Scalar.TryParseAllEnumBoxedUtf8(raw, enumType, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && Scalar.TryParseAllEnumBoxedText(text, enumType, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    internal bool TryReadDataContractEnum<T>(out T value) where T : struct
    {
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            if (DataContractFastEnum.TryParseUtf8(ReadOnlySpan<byte>.Empty, out value))
                return true;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (DataContractFastEnum.TryParseUtf8(raw, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && DataContractFastEnum.TryParseText(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal bool TryReadDataContractEnumBoxed(Type enumType, [NotNullWhen(true)] out object? value)
    {
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            if (DataContractFastEnum.TryParseBoxedUtf8(ReadOnlySpan<byte>.Empty, enumType, out value))
                return true;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (DataContractFastEnum.TryParseBoxedUtf8(raw, enumType, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && DataContractFastEnum.TryParseBoxedText(text, enumType, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadExtendedNumeric<T>(out T value) where T : struct
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (NumericCompat.TryParseUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && NumericCompat.TryParseValue(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    internal bool TryReadExtendedNumericBoxed(Type actualType, [NotNullWhen(true)] out object? value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (NumericCompat.TryParseBoxedUtf8(s, actualType, out value) && value is not null)
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && NumericCompat.TryParseBoxedSafe(text, actualType, out value) && value is not null)
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    // ---- Modern BCL Scalars & Prefix-Aware Qualified Names ----

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadBigInteger(out BigInteger value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = default;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> raw, base64: false, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (raw.Length > ScalarExtended.MaxBigIntegerRawLength && raw.Contains((byte)'\r'))
            {
                // Raw CRLF may normalize below the character bound; decline cleanly to general path.
                value = default;
                StructuralError = true;
                return false;
            }
            if (FastScalar.TryParseBigIntegerUtf8(raw, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseBigInteger(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadRune(out Rune value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = default;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> raw, base64: false, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (raw.Contains((byte)'\r'))
            {
                if ((raw.Length == 1 && raw[0] == (byte)'\r') ||
                    (raw.Length == 2 && raw[0] == (byte)'\r' && raw[1] == (byte)'\n'))
                {
                    value = new Rune('\n');
                    return true;
                }
            }
            else if (raw.Length <= 4 &&
                     Rune.DecodeFromUtf8(raw, out Rune rune, out int consumed) == OperationStatus.Done &&
                     consumed == raw.Length &&
                     Utf8XmlPrimitives.IsXmlChar(rune.Value))
            {
                value = rune;
                return true;
            }
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseRune(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadIPAddress([NotNullWhen(true)] out IPAddress? value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = null;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarExtended.TryParseStrictIPAddressUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseIPAddress(text, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadIPNetwork(out IPNetwork value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = default;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarExtended.TryParseIPNetworkUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseIPNetwork(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadIPEndPoint([NotNullWhen(true)] out IPEndPoint? value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = null;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (FastScalar.TryParseIPEndPointUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseIPEndPoint(text, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadTimeZoneInfo([NotNullWhen(true)] out TimeZoneInfo? value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = null;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (FastScalar.TryParseTimeZoneInfoUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseTimeZoneInfo(text, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadCultureInfo([NotNullWhen(true)] out CultureInfo? value)
    {
        if (StructuralError)
        {
            value = null;
            return false;
        }
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            value = CultureInfo.InvariantCulture;
            return true;
        }
        SimpleReadStatus status = TryReadSimpleElementAllowEmptyUtf8(out ReadOnlySpan<byte> raw, trim: false);
        if (status == SimpleReadStatus.Ok)
        {
            if (raw.IsEmpty)
            {
                value = CultureInfo.InvariantCulture;
                return true;
            }
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(raw);
            if (FastScalar.TryParseCultureInfoUtf8(trimmed, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseCultureInfo(text, out value))
                return true;
        }
        value = null;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadComplex(out Complex value)
    {
        if (StructuralError || IsSelfClosing)
        {
            value = default;
            StructuralError = true;
            return false;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (ScalarExtended.TryParseComplexUtf8(s, out value))
                return true;
        }
        else if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseComplex(text, out value))
                return true;
        }
        value = default;
        StructuralError = true;
        return false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadArraySegmentByte(out ArraySegment<byte> value)
    {
        if (StructuralError)
        {
            value = default;
            return false;
        }
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            value = new ArraySegment<byte>([]);
            return true;
        }
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> trimmed, base64: true);
        if (status == SimpleReadStatus.UseTextFallback)
        {
            string text = ReadText();
            if (!StructuralError && FastScalar.TryParseArraySegmentByte(text, out value))
                return true;
            value = default;
            StructuralError = true;
            return false;
        }
        if (status == SimpleReadStatus.Error)
        {
            value = default;
            return false;
        }
        if (trimmed.IsEmpty)
        {
            value = new ArraySegment<byte>([]);
            return true;
        }
        bool valid = status == SimpleReadStatus.Ok
            ? TryDecodeStrictCompactBase64Utf8(trimmed, out byte[] bytes)
            : TryDecodeStrictSpacedBase64Utf8(trimmed, out bytes);
        if (!valid)
        {
            value = default;
            StructuralError = true;
            return false;
        }
        value = new ArraySegment<byte>(bytes);
        return true;
    }

    internal static bool TryDecodeStrictCompactBase64Utf8(ReadOnlySpan<byte> utf8, out byte[] value)
    {
        if (utf8.IsEmpty)
        {
            value = [];
            return true;
        }
        if ((utf8.Length & 3) != 0)
        {
            value = [];
            return false;
        }
        // RFC 4648 §3.5: unused trailing bits before '=' padding must be zero on both net10.0 and net11.0.
        if (utf8[^1] == (byte)'=')
        {
            if (utf8[^2] == (byte)'=')
            {
                int v1 = FastScalar.Base64ByteValue(utf8[^3]);
                if (v1 < 0 || (v1 & 0x0F) != 0)
                {
                    value = [];
                    return false;
                }
            }
            else
            {
                int v2 = FastScalar.Base64ByteValue(utf8[^2]);
                if (v2 < 0 || (v2 & 0x03) != 0)
                {
                    value = [];
                    return false;
                }
            }
        }
        return TryDecodeCompactBase64Utf8(utf8, out value);
    }

    internal static bool TryDecodeStrictSpacedBase64Utf8(ReadOnlySpan<byte> span, out byte[] value)
    {
        // Check RFC 4648 §3.5 canonical pad bits on the final non-XML-space quantum before delegating.
        if (span.Length > 0 && span[^1] == (byte)'=')
        {
            int p3 = span.Length - 1;
            int p2 = XmlByteScan.LastIndexOfNonSpace(span[..p3]);
            if (p2 < 0) { value = []; return false; }
            if (span[p2] == (byte)'=')
            {
                int p1 = XmlByteScan.LastIndexOfNonSpace(span[..p2]);
                if (p1 < 0) { value = []; return false; }
                int v1 = FastScalar.Base64ByteValue(span[p1]);
                if (v1 < 0 || (v1 & 0x0F) != 0)
                {
                    value = [];
                    return false;
                }
            }
            else
            {
                int v2 = FastScalar.Base64ByteValue(span[p2]);
                if (v2 < 0 || (v2 & 0x03) != 0)
                {
                    value = [];
                    return false;
                }
            }
        }
        return TryDecodeSpacedBase64Utf8(span, out value);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadQualifiedName([NotNullWhen(true)] out XmlQualifiedName? value)
    {
        if (!TryReadQualifiedNameElementParts(out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? XmlQualifiedName.Empty : new XmlQualifiedName(localName, namespaceUri);
        return true;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadExpandedName([NotNullWhen(true)] out XmlExpandedName? value)
    {
        if (!TryReadQualifiedNameElementParts(out string localName, out string namespaceUri, out bool isEmpty))
        {
            value = null;
            return false;
        }
        value = isEmpty ? Scalar.EmptyExpandedName : new XmlExpandedName(localName, namespaceUri);
        return true;
    }

    private bool TryReadQualifiedNameElementParts(out string localName, out string namespaceUri, out bool isEmpty)
    {
        if (StructuralError)
        {
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        if (IsSelfClosing)
        {
            IsSelfClosing = false;
            PopNamespace();
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = true;
            return true;
        }

        int start = _i;
        ReadOnlySpan<byte> remaining = _bytes[start..];
        int lt = remaining.IndexOf((byte)'<');
        if (lt < 0 || start + lt + 1 >= _bytes.Length)
        {
            StructuralError = true;
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }

        byte next = _bytes[start + lt + 1];
        if (next == (byte)'/')
        {
            ReadOnlySpan<byte> slice = _bytes.Slice(start, lt);
            if (!slice.Contains((byte)'&') && slice.IndexOf("]]>"u8) < 0)
            {
                int closeTagStart = start + lt;
                int gt = IndexOf((byte)'>', closeTagStart + 2);
                if (gt < 0 || !NameMatchesTop(CloseName(closeTagStart + 2, gt)))
                {
                    StructuralError = true;
                    localName = string.Empty;
                    namespaceUri = string.Empty;
                    isEmpty = false;
                    return false;
                }
                // CRITICAL: Resolve QName prefix BEFORE PopNamespace() so element-local xmlns:* declarations remain in scope.
                bool resolved = TryParseQualifiedNamePartsUtf8InScope(slice, out localName, out namespaceUri, out isEmpty);
                PopName();
                PopNamespace();
                _i = gt + 1;
                if (!resolved)
                {
                    StructuralError = true;
                    return false;
                }
                return true;
            }
        }
        else if (next is not ((byte)'!' or (byte)'?'))
        {
            StructuralError = true;
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }

        // Fallback path for comments, PIs, CDATA, or entity references inside the QName element:
        // read text without popping namespace scope, resolve QName while scope is active, then pop scope.
        localName = string.Empty;
        namespaceUri = string.Empty;
        isEmpty = false;
        string text = ReadTextKeepNamespace();
        bool ok = !StructuralError && TryParseQualifiedNamePartsStringInScope(text, out localName, out namespaceUri, out isEmpty);
        PopNamespace();
        if (!ok)
        {
            StructuralError = true;
            localName = string.Empty;
            namespaceUri = string.Empty;
            isEmpty = false;
            return false;
        }
        return true;
    }

    private string ReadTextKeepNamespace()
    {
        int start = _i;
        bool sawSegments = false;
        while (_i < _bytes.Length)
        {
            int lt = IndexOf((byte)'<', _i);
            if (lt < 0) { _i = _bytes.Length; break; }
            _i = lt;
            if (_i + 1 >= _bytes.Length) break;
            byte c2 = _bytes[_i + 1];
            if (c2 == (byte)'!')
            {
                if (IsCdataAt(_i))
                {
                    sawSegments = true;
                    int close = IndexOfCdataEnd(_i + 9);
                    if (close < 0)
                    {
                        StructuralError = true;
                        _i = _bytes.Length;
                        break;
                    }
                    _i = close + 3;
                    continue;
                }
                if (IsCommentAt(_i, _bytes.Length))
                {
                    sawSegments = true;
                    if (!TrySkipComment()) break;
                    continue;
                }
                break;
            }
            if (c2 == (byte)'?')
            {
                sawSegments = true;
                if (!TrySkipProcessingInstruction()) break;
                continue;
            }
            break;
        }
        int end = _i;
        {
            int gt = _i < _bytes.Length ? IndexOf((byte)'>', _i) : -1;
            if (gt < 0 || _i + 1 >= _bytes.Length || _bytes[_i + 1] != (byte)'/')
            {
                StructuralError = true;
            }
            else
            {
                if (!NameMatchesTop(CloseName(_i + 2, gt))) StructuralError = true;
                else PopName();
                _i = gt + 1;
            }
        }

        if (StructuralError) return string.Empty;
        if (!sawSegments) return DecodeLiteral(_bytes.Slice(start, end - start));

        var text = new StringBuilder(end - start);
        int i = start;
        while (i < end)
        {
            if (_bytes[i] == (byte)'<' && i + 1 < end)
            {
                byte b2 = _bytes[i + 1];
                if (b2 == (byte)'!' && IsCdataAt(i, end))
                {
                    int contentStart = i + 9;
                    int close = IndexOfCdataEnd(contentStart);
                    int contentEnd = (close < 0 || close > end) ? end : close;
                    text.Append(DecodeCdata(_bytes.Slice(contentStart, contentEnd - contentStart)));
                    if (StructuralError) return string.Empty;
                    i = (close < 0 || close + 3 > end) ? end : close + 3;
                    continue;
                }
                if (b2 == (byte)'!' && IsCommentAt(i, end))
                {
                    int dd = _bytes.Slice(i + 4, end - (i + 4)).IndexOf("--"u8);
                    i = (dd < 0 || i + 4 + dd + 3 > end) ? end : i + 4 + dd + 3;
                    continue;
                }
                if (b2 == (byte)'?')
                {
                    int piEnd = _bytes.Slice(i + 2, end - (i + 2)).IndexOf("?>"u8);
                    i = (piEnd < 0 || i + 2 + piEnd + 2 > end) ? end : i + 2 + piEnd + 2;
                    continue;
                }
            }
            int nextSpecial = FindNextMarkupInText(i, end);
            int segEnd = nextSpecial < 0 ? end : nextSpecial;
            text.Append(DecodeLiteral(_bytes.Slice(i, segEnd - i)));
            if (StructuralError) return string.Empty;
            i = segEnd;
        }
        return text.ToString();
    }
}
