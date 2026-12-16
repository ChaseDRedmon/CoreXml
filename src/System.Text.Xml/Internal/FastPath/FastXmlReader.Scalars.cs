using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace System.Text.Xml.Internal;

public ref partial struct FastXmlReader
{
    private enum SimpleReadStatus : byte
    {
        Ok = 0,
        UseTextFallback = 1,
        Error = 2,
        SpacedBase64 = 3
    }

    private SimpleReadStatus TryReadSimpleElementUtf8(out ReadOnlySpan<byte> trimmed, bool base64 = false)
    {
        int start = _i;
        int lt = _bytes.Slice(start).IndexOf((byte)'<');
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
        // All Base64 symbols are above '&'. Search once for both references
        // and whitespace on the common path of unwrapped Base64.
        int special = base64 ? raw.IndexOfAnyInRange((byte)0, (byte)'&') : raw.IndexOf((byte)'&');
        if (special >= 0 && (!base64 || raw[special..].Contains((byte)'&')))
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
            if (Utf8XmlPrimitives.TryParseXmlBoolean(s, out value))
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
            if (Utf8XmlPrimitives.TryParseXmlDouble(s, out value))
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
            if (Utf8XmlPrimitives.TryParseXmlSingle(s, out value))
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
            if (Utf8XmlPrimitives.TryParseXmlDecimal(s, out value))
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
        Span<byte> block = stackalloc byte[Math.Min(span.Length, BlockSize)];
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

    private static bool TryDecodeCompactBase64Utf8(ReadOnlySpan<byte> utf8, out byte[] value)
    {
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
            if (s.Length <= 68 && Ascii.IsValid(s) && Utf8XmlPrimitives.HasNoForbiddenXmlBytes(s))
            {
                Span<char> chars = stackalloc char[s.Length];
                for (int k = 0; k < s.Length; k++) chars[k] = (char)s[k];
                if (Guid.TryParse(chars, out value))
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
}
