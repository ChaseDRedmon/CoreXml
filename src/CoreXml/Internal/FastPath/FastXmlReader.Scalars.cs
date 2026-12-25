using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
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
}
