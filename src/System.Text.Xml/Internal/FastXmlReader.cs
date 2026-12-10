using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace System.Text.Xml.Internal;

/// <summary>Fast, zero-copy XML element reader over a UTF-8 byte span.</summary>
/// <remarks>
/// Parses elements in a single linear pass, bypassing the general <see cref="CoreXmlReader"/> state
/// machine and per-char byte-to-char decoding. It is used by generated one-pass deserializers.
/// When the reader encounters malformed structure, invalid XML 1.0 characters/references, or
/// features the generated deserializer does not handle, it latches <see cref="StructuralError"/> or
/// returns <c>false</c> so the deserializer declines cleanly to the reflection-based path.
/// </remarks>
public ref struct FastXmlReader
{
    [InlineArray(16)]
    private struct NameBuffer16
    {
        private (int Start, int Length) _element;
    }

    private readonly ReadOnlySpan<byte> _bytes;
    private int _i;
    private int _attrStart;
    private int _attrEnd;
    private int _lastNameStart;
    private int _lastNameLength;
    private int _scopeDepth;
    private bool _hasNamespaceState;

    private NameBuffer16 _inlineNames;
    private int _nameCount;
    private List<(int Start, int Length)>? _overflowNames;

    private List<(int Depth, string? Uri)>? _nsEntries;
    private List<(int Depth, string Prefix, bool IsXsi)>? _xsiEntries;
    private List<(int Depth, string Prefix)>? _prefixEntries;

    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    // Duplicate-name detection stays a zero-allocation pairwise scan up to this many tokens per attribute
    // region, then upgrades once to an ordinal hash set (#376 review P2: bounds hostile-input work).
    private const int PairwiseDuplicateCap = 32;

    private static ReadOnlySpan<byte> ReservedXmlNamespace => "http://www.w3.org/XML/1998/namespace"u8;
    private static ReadOnlySpan<byte> ReservedXmlnsNamespace => "http://www.w3.org/2000/xmlns/"u8;

    /// <summary>True if the most recently read opening tag has attributes.</summary>
    public bool HasAttributes { get; private set; }

    /// <summary>True if the most recently read tag name contains a namespace prefix.</summary>
    public bool HasNamespacePrefix { get; private set; }

    /// <summary>The namespace URI of the most recently read opening tag: its own default-namespace declaration (xmlns="uri"), or the inherited namespace of its parent element when it declares none.</summary>
    public string? NamespaceUri { get; private set; }

    /// <summary>True if the most recently read opening tag is self-closing (<c>&lt;Name/&gt;</c>).</summary>
    public bool IsSelfClosing { get; private set; }

    /// <summary>True once the reader has observed malformed structure or XML 1.0 well-formedness violations.
    /// Generated deserializers check it and decline cleanly so reflection surfaces <see cref="XmlProcessingException"/>.</summary>
    public bool StructuralError { get; private set; }

    public FastXmlReader(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _bytes = bytes;
    }

    public FastXmlReader(ReadOnlySpan<byte> bytes)
    {
        _bytes = bytes;
    }

    /// <summary>Skips the root element's opening tag; declines leading XML declarations/PIs/comments to reflection (#409).</summary>
    /// <returns>The root element name. <see cref="HasAttributes"/> / <see cref="HasNamespacePrefix"/> / <see cref="IsSelfClosing"/> describe the root tag.</returns>
    public ReadOnlySpan<byte> SkipRootOpenTag()
    {
        if (_i + 1 < _bytes.Length && _bytes[_i] == (byte)'<' && (_bytes[_i + 1] == (byte)'?' || _bytes[_i + 1] == (byte)'!'))
            return TruncatedOpenTag();
        return ReadOpenTag();
    }

    /// <summary>Advances to the next element, skipping whitespace, well-formed comments, and processing instructions.</summary>
    /// <returns>True for an opening tag (name exposed, cursor just past '>'), false for a closing tag (name exposed), end of input, or unexpected/malformed markup. The flags describe the read tag.</returns>
    public bool NextTag(out ReadOnlySpan<byte> name)
    {
        // A self-closing opening tag pushed a namespace scope that has no matching closing tag to pop it;
        // pop it once here before advancing so the element's prefix declarations do not leak into subsequent siblings.
        if (IsSelfClosing)
        {
            PopNamespace();
            IsSelfClosing = false;
        }
        if (StructuralError)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        // Skip whitespace, comments, and processing instructions between elements.
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (IsWhitespace(c)) { _i++; continue; }
            if (c == (byte)'<' && _i + 1 < _bytes.Length)
            {
                byte next = _bytes[_i + 1];
                if (next == (byte)'!' && IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment())
                    {
                        name = default; HasAttributes = false; HasNamespacePrefix = false;
                        return false;
                    }
                    continue;
                }
                if (next == (byte)'?')
                {
                    if (!TrySkipProcessingInstruction())
                    {
                        name = default; HasAttributes = false; HasNamespacePrefix = false;
                        return false;
                    }
                    continue;
                }
            }
            break;
        }
        if (_i >= _bytes.Length)
        {
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        if (_bytes[_i] != (byte)'<')
        {
            // Unexpected text outside an element — force the deserializer to fall back.
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        if (_i + 1 >= _bytes.Length)
        {
            name = default; return false;
        }
        byte c2 = _bytes[_i + 1];
        if (c2 == (byte)'/')
        {
            int gt = IndexOf((byte)'>', _i + 2);
            if (gt < 0)
            {
                name = default; return false;
            }
            name = CloseName(_i + 2, gt);
            _i = gt + 1;
            HasAttributes = false; HasNamespacePrefix = false;
            PopNamespace();
            if (!NameMatchesTop(name)) StructuralError = true;
            else PopName();
            return false;
        }
        if (c2 == (byte)'?' || c2 == (byte)'!')
        {
            // Declarations or CDATA in an object element sequence are not handled by the generated deserializer — force fallback.
            name = default; HasAttributes = false; HasNamespacePrefix = false;
            return false;
        }
        name = ReadOpenTag();
        return true;
    }

    /// <summary>Reads the text content of the current leaf element (cursor just past its opening tag).</summary>
    public string ReadText()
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
                break; // other <! markup (e.g. <!DOCTYPE) — handled as structural error below
            }
            if (c2 == (byte)'?')
            {
                sawSegments = true;
                if (!TrySkipProcessingInstruction()) break;
                continue;
            }
            break; // the element's closing tag (or unexpected child element)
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
            PopNamespace();
        }

        if (StructuralError) return "";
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
                    if (StructuralError) return "";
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
            if (StructuralError) return "";
            i = segEnd;
        }
        return text.ToString();
    }

    private enum SimpleReadStatus : byte
    {
        Ok = 0,
        UseTextFallback = 1,
        Error = 2
    }

    private SimpleReadStatus TryReadSimpleElementUtf8(out ReadOnlySpan<byte> trimmed)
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
        if (raw.IndexOf((byte)'&') >= 0)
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

        int s = 0;
        while (s < raw.Length && raw[s] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') s++;
        int e = raw.Length;
        while (e > s && raw[e - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') e--;
        trimmed = raw.Slice(s, e - s);
        if (trimmed.IsEmpty)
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
            if (s.SequenceEqual("true"u8) || s.SequenceEqual("1"u8)) { value = true; return true; }
            if (s.SequenceEqual("false"u8) || s.SequenceEqual("0"u8)) { value = false; return true; }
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
            if (s.SequenceEqual("INF"u8)) { value = double.PositiveInfinity; return true; }
            if (s.SequenceEqual("-INF"u8)) { value = double.NegativeInfinity; return true; }
            if (s.SequenceEqual("NaN"u8)) { value = double.NaN; return true; }
            if (!(s[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
                  (s.Length > 1 && s[0] is (byte)'+' or (byte)'-' && s[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n')) &&
                Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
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
            if (s.SequenceEqual("INF"u8)) { value = float.PositiveInfinity; return true; }
            if (s.SequenceEqual("-INF"u8)) { value = float.NegativeInfinity; return true; }
            if (s.SequenceEqual("NaN"u8)) { value = float.NaN; return true; }
            if (!(s[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
                  (s.Length > 1 && s[0] is (byte)'+' or (byte)'-' && s[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n')) &&
                Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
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
            if (s.IndexOfAny((byte)'e', (byte)'E') < 0 &&
                Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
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

    public bool TryReadGuid(out Guid value)
    {
        SimpleReadStatus status = TryReadSimpleElementUtf8(out ReadOnlySpan<byte> s);
        if (status == SimpleReadStatus.Ok)
        {
            if (Utf8Parser.TryParse(s, out value, out int c) && c == s.Length)
                return true;
            if (s.Length == 32 && Utf8Parser.TryParse(s, out value, out c, 'N') && c == s.Length)
                return true;
            if (s.Length <= 68 && Ascii.IsValid(s) && HasNoForbiddenXmlBytes(s))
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

    private readonly int FindNextMarkupInText(int from, int limit)
    {
        int i = from;
        while (i < limit)
        {
            int lt = _bytes.Slice(i, limit - i).IndexOf((byte)'<');
            if (lt < 0) return -1;
            i += lt;
            if (i + 1 < limit)
            {
                byte c2 = _bytes[i + 1];
                if (c2 == (byte)'?' || (c2 == (byte)'!' && (IsCdataAt(i, limit) || IsCommentAt(i, limit))))
                    return i;
            }
            i++;
        }
        return -1;
    }

    /// <summary>True when a '&lt;![CDATA[' section starts exactly at <paramref name="i"/>.</summary>
    private readonly bool IsCdataAt(int i) => IsCdataAt(i, _bytes.Length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsCdataAt(int i, int limit) =>
        i + 9 <= limit && _bytes.Slice(i, 9).SequenceEqual("<![CDATA["u8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsCommentAt(int i, int limit) =>
        i + 4 <= limit && _bytes.Slice(i, 4).SequenceEqual("<!--"u8);

    private bool TrySkipComment()
    {
        if (!IsCommentAt(_i, _bytes.Length))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        int bodyStart = _i + 4;
        int dd = _bytes.Slice(bodyStart).IndexOf("--"u8);
        if (dd < 0 || bodyStart + dd + 2 >= _bytes.Length || _bytes[bodyStart + dd + 2] != (byte)'>' ||
            !IsValidXmlUtf8(_bytes.Slice(bodyStart, dd)))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        _i = bodyStart + dd + 3;
        return true;
    }

    private bool TrySkipProcessingInstruction()
    {
        if (_i + 1 >= _bytes.Length || _bytes[_i] != (byte)'<' || _bytes[_i + 1] != (byte)'?')
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        int pos = _i + 2;
        int targetEnd = pos;
        while (targetEnd < _bytes.Length && !IsWhitespace(_bytes[targetEnd]) && _bytes[targetEnd] != (byte)'?')
            targetEnd++;
        if (targetEnd >= _bytes.Length)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        ReadOnlySpan<byte> target = _bytes.Slice(pos, targetEnd - pos);
        if ((target.Length == 3 && (target[0] | 0x20) == (byte)'x' && (target[1] | 0x20) == (byte)'m' && (target[2] | 0x20) == (byte)'l') ||
            !IsValidFourthEditionUtf8NCName(target))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (_bytes[targetEnd] == (byte)'?')
        {
            if (targetEnd + 1 >= _bytes.Length || _bytes[targetEnd + 1] != (byte)'>')
            {
                StructuralError = true;
                _i = _bytes.Length;
                return false;
            }
            _i = targetEnd + 2;
            return true;
        }
        int bodyStart = targetEnd + 1;
        int piEnd = _bytes.Slice(bodyStart).IndexOf("?>"u8);
        if (piEnd < 0 || !IsValidXmlUtf8(_bytes.Slice(bodyStart, piEnd)))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        _i = bodyStart + piEnd + 2;
        return true;
    }

    /// <summary>Finds the ']]&gt;' terminator at or after <paramref name="from"/>, returning its first byte's index or -1.</summary>
    private readonly int IndexOfCdataEnd(int from)
    {
        int offset = _bytes.Slice(from).IndexOf("]]>"u8);
        return offset < 0 ? -1 : from + offset;
    }

    /// <summary>Decodes one run of literal character data: validates literal XML chars, rejects ']]&gt;', normalizes line endings, and expands references.</summary>
    private string DecodeLiteral(scoped ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOf("]]>"u8) >= 0)
        {
            StructuralError = true;
            return "";
        }
        if (raw.IndexOf((byte)'\r') < 0)
        {
            if (raw.IndexOf((byte)'&') >= 0) return Unescape(raw);
            return TryDecodeValue(raw, out var decoded) ? decoded : "";
        }
        byte[]? rented = raw.Length > 256 ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        try
        {
            Span<byte> scratch = rented is not null ? rented.AsSpan(0, raw.Length) : stackalloc byte[raw.Length];
            int len = NormalizeLineEndingsTo(raw, scratch);
            ReadOnlySpan<byte> literal = scratch.Slice(0, len);
            if (literal.IndexOf((byte)'&') >= 0) return Unescape(literal);
            return TryDecodeValue(literal, out var decoded) ? decoded : "";
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Decodes CDATA section content: literal character data with line endings normalized, never entity-decoded.</summary>
    private string DecodeCdata(scoped ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOf((byte)'\r') < 0)
            return TryDecodeValue(raw, out var decoded) ? decoded : "";

        byte[]? rented = raw.Length > 256 ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        try
        {
            Span<byte> scratch = rented is not null ? rented.AsSpan(0, raw.Length) : stackalloc byte[raw.Length];
            int len = NormalizeLineEndingsTo(raw, scratch);
            return TryDecodeValue(scratch.Slice(0, len), out var decoded) ? decoded : "";
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int NormalizeLineEndingsTo(ReadOnlySpan<byte> raw, Span<byte> dest)
    {
        int j = 0;
        for (int i = 0; i < raw.Length;)
        {
            byte b = raw[i];
            if (b == (byte)'\r')
            {
                dest[j++] = (byte)'\n';
                i += (i + 1 < raw.Length && raw[i + 1] == (byte)'\n') ? 2 : 1;
            }
            else
            {
                dest[j++] = b;
                i++;
            }
        }
        return j;
    }

    /// <summary>True when only whitespace, well-formed comments, and processing instructions remain until end of input: the document's single root element is complete.</summary>
    public bool AtDocumentEnd()
    {
        if (StructuralError) return false;
        while (_i < _bytes.Length)
        {
            byte c = _bytes[_i];
            if (IsWhitespace(c)) { _i++; continue; }
            if (c == (byte)'<' && _i + 1 < _bytes.Length)
            {
                byte c2 = _bytes[_i + 1];
                if (c2 == (byte)'!' && IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment()) return false;
                    continue;
                }
                if (c2 == (byte)'?')
                {
                    if (!TrySkipProcessingInstruction()) return false;
                    continue;
                }
            }
            return false;
        }
        return true;
    }

    private readonly ReadOnlySpan<byte> CloseName(int nameStart, int nameEnd)
    {
        while (nameEnd > nameStart && IsWhitespace(_bytes[nameEnd - 1])) nameEnd--;
        return _bytes.Slice(nameStart, nameEnd - nameStart);
    }

    private void PushName(int start, int length)
    {
        if (_nameCount < 16)
        {
            _inlineNames[_nameCount++] = (start, length);
        }
        else
        {
            (_overflowNames ??= new()).Add((start, length));
            _nameCount++;
        }
    }

    private readonly (int Start, int Length) PeekName() =>
        _nameCount <= 16 ? _inlineNames[_nameCount - 1] : _overflowNames![_overflowNames.Count - 1];

    private void PopName()
    {
        if (_nameCount == 0) return;
        if (_nameCount > 16) _overflowNames!.RemoveAt(_overflowNames.Count - 1);
        _nameCount--;
    }

    private readonly bool NameMatchesTop(scoped ReadOnlySpan<byte> name)
    {
        if (name.Length == 0 || _nameCount == 0) return false;
        var top = PeekName();
        return top.Length > 0 && _bytes.Slice(top.Start, top.Length).SequenceEqual(name);
    }

    /// <summary>Consumes the body of a nil element, accepting self-closing tags and empty or whitespace/comment/PI-only element bodies.</summary>
    public bool TryConsumeNilElementBody()
    {
        if (StructuralError) return false;
        if (IsSelfClosing) return true;
        return !NextTag(out var closeTag) && closeTag.Length > 0 && !StructuralError;
    }

    /// <summary>Skips the current element entirely (cursor just past its opening tag) (#412).</summary>
    public void SkipElement()
    {
        if (_lastNameLength <= 0 || _lastNameStart + _lastNameLength > _bytes.Length)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return;
        }
        TrySkipElementCore(_bytes.Slice(_lastNameStart, _lastNameLength), validateTopName: true);
    }

    /// <summary>Validates and skips the current unknown element and its entire subtree (cursor just past its opening tag).</summary>
    /// <returns><see langword="true"/> when the element and its subtree are well-formed and skipped; <see langword="false"/> to decline to reflection.</returns>
    public bool TrySkipElement(ReadOnlySpan<byte> tagName) =>
        TrySkipElementCore(tagName, validateTopName: true);

    private bool TrySkipElementCore(ReadOnlySpan<byte> tagName, bool validateTopName)
    {
        if (StructuralError || _scopeDepth > 60)
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (validateTopName && !IsValidElementTagName(tagName))
        {
            StructuralError = true;
            _i = _bytes.Length;
            return false;
        }
        if (IsSelfClosing)
        {
            PopNamespace();
            HasAttributes = false;
            HasNamespacePrefix = false;
            IsSelfClosing = false;
            return true;
        }
        int depth = 1;
        while (depth > 0)
        {
            int lt = _i < _bytes.Length ? IndexOf((byte)'<', _i) : -1;
            if (lt < 0 || lt + 1 >= _bytes.Length)
            {
                StructuralError = true;
                _i = _bytes.Length;
                return false;
            }
            if (lt > _i)
            {
                ReadOnlySpan<byte> textSpan = _bytes.Slice(_i, lt - _i);
                if (textSpan.IndexOf("]]>"u8) >= 0 || !IsValidXmlUtf8(textSpan) ||
                    (textSpan.IndexOf((byte)'&') >= 0 && !AreAttributeReferencesValid(textSpan)))
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
            }
            _i = lt;
            byte c2 = _bytes[_i + 1];
            if (c2 == (byte)'/')
            {
                int gt = IndexOf((byte)'>', _i + 2);
                if (gt < 0)
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                var closeName = CloseName(_i + 2, gt);
                if (!NameMatchesTop(closeName))
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                PopName();
                PopNamespace();
                _i = gt + 1;
                depth--;
            }
            else if (c2 == (byte)'!')
            {
                if (IsCommentAt(_i, _bytes.Length))
                {
                    if (!TrySkipComment()) return false;
                }
                else if (IsCdataAt(_i))
                {
                    int contentStart = _i + 9;
                    int close = IndexOfCdataEnd(contentStart);
                    if (close < 0 || !IsValidXmlUtf8(_bytes.Slice(contentStart, close - contentStart)))
                    {
                        StructuralError = true;
                        _i = _bytes.Length;
                        return false;
                    }
                    _i = close + 3;
                }
                else
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
            }
            else if (c2 == (byte)'?')
            {
                if (!TrySkipProcessingInstruction()) return false;
            }
            else
            {
                var childName = ReadOpenTag();
                if (StructuralError || !IsValidElementTagName(childName) || _scopeDepth > 60)
                {
                    StructuralError = true;
                    _i = _bytes.Length;
                    return false;
                }
                if (IsSelfClosing)
                {
                    PopNamespace();
                    IsSelfClosing = false;
                }
                else
                {
                    depth++;
                }
            }
        }
        HasAttributes = false;
        HasNamespacePrefix = false;
        IsSelfClosing = false;
        return true;
    }

    private readonly bool IsValidElementTagName(scoped ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty) return false;
        int colon = name.IndexOf((byte)':');
        if (colon < 0) return IsValidFourthEditionUtf8NCName(name);
        if (colon == 0 || colon == name.Length - 1) return false;
        var prefix = name.Slice(0, colon);
        var local = name.Slice(colon + 1);
        if (!IsValidFourthEditionUtf8NCName(prefix) || !IsValidFourthEditionUtf8NCName(local)) return false;
        if (prefix.SequenceEqual("xmlns"u8) || prefix.SequenceEqual("xml"u8)) return false;
        return IsPrefixInScope(prefix);
    }

    /// <summary>Returns the value of the named attribute on the most recently read opening tag, unescaped and with
    /// literal whitespace normalized to space (XML attribute-value normalization), or <see langword="null"/> if absent.</summary>
    public string? ReadAttribute(string name) => ReadAttributeCore(name, suffix: default);

    private string? ReadAttributeCore(string name, ReadOnlySpan<byte> suffix)
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int nameStart = i;
            while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
            int afterName = i;
            int eq = afterName;
            while (eq < _attrEnd && IsWhitespace(_bytes[eq])) eq++;
            bool hasEquals = eq < _attrEnd && _bytes[eq] == (byte)'=';
            ReadOnlySpan<byte> attrName = _bytes.Slice(nameStart, afterName - nameStart);
            bool matched = hasEquals && (suffix.IsEmpty
                ? IsName(attrName, name)
                : attrName.Length > suffix.Length && attrName.Slice(attrName.Length - suffix.Length).SequenceEqual(suffix) && IsName(attrName.Slice(0, attrName.Length - suffix.Length), name));
            if (matched)
            {
                int valStart = eq + 1;
                while (valStart < _attrEnd && IsWhitespace(_bytes[valStart])) valStart++;
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0 || valEnd > _attrEnd) return null;
                    return DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                }
                return null;
            }
            if (hasEquals)
            {
                i = eq + 1;
                while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
                if (i < _attrEnd && (_bytes[i] == (byte)'\'' || _bytes[i] == (byte)'"'))
                {
                    byte quote = _bytes[i];
                    int valEnd = IndexOf(quote, i + 1);
                    i = valEnd < 0 ? _attrEnd : valEnd + 1;
                }
                else
                {
                    while (i < _attrEnd && !IsWhitespace(_bytes[i])) i++;
                }
            }
            else
            {
                i = afterName > nameStart ? afterName : nameStart + 1;
            }
        }
        return null;
    }

    private string DecodeAttributeValue(ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOfAny((byte)'\r', (byte)'\n', (byte)'\t') < 0)
        {
            if (raw.IndexOf((byte)'&') >= 0) return Unescape(raw);
            return TryDecodeValue(raw, out var decoded) ? decoded : "";
        }
        byte[]? rented = raw.Length > 256 ? ArrayPool<byte>.Shared.Rent(raw.Length) : null;
        try
        {
            Span<byte> scratch = rented is not null ? rented.AsSpan(0, raw.Length) : stackalloc byte[raw.Length];
            int j = 0;
            for (int i = 0; i < raw.Length;)
            {
                byte b = raw[i];
                if (b == (byte)'\r')
                {
                    scratch[j++] = (byte)' ';
                    i += (i + 1 < raw.Length && raw[i + 1] == (byte)'\n') ? 2 : 1;
                }
                else if (b == (byte)'\n' || b == (byte)'\t')
                {
                    scratch[j++] = (byte)' ';
                    i++;
                }
                else
                {
                    scratch[j++] = b;
                    i++;
                }
            }
            ReadOnlySpan<byte> normalized = scratch.Slice(0, j);
            if (normalized.IndexOf((byte)'&') >= 0) return Unescape(normalized);
            return TryDecodeValue(normalized, out var decoded) ? decoded : "";
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Returns true if the most recently read opening tag carries a nil attribute in the xsi namespace
    /// (http://www.w3.org/2001/XMLSchema-instance) with a true boolean value.</summary>
    public bool IsNilElement()
    {
        if (_xsiEntries is null || _xsiEntries.Count == 0) return false;
        for (int idx = _xsiEntries.Count - 1; idx >= 0; idx--)
        {
            var entry = _xsiEntries[idx];
            bool shadowed = false;
            for (int j = idx + 1; j < _xsiEntries.Count; j++)
            {
                if (string.Equals(_xsiEntries[j].Prefix, entry.Prefix, StringComparison.Ordinal)) { shadowed = true; break; }
            }
            if (!shadowed && entry.IsXsi)
            {
                if (ReadAttributeCore(entry.Prefix, ":nil"u8) is string nil)
                {
                    if (!FastScalar.TryParseBoolean(nil, out bool isNil))
                    {
                        StructuralError = true;
                        return false;
                    }
                    if (isNil) return true;
                }
            }
        }
        return false;
    }

    private void PushXsiPrefixes()
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (IsPrefixedNamespaceDeclaration(name) && equals >= 0)
            {
                var pfxBytes = name.Slice(6);
                if (pfxBytes.SequenceEqual("xml"u8)) { i = next; continue; }
                if (!TryDecodeValue(pfxBytes, out var prefix)) { i = next; continue; }
                int v = equals + 1;
                while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
                if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
                {
                    byte quote = _bytes[v];
                    int valEnd = IndexOf(quote, v + 1);
                    if (valEnd >= 0 && valEnd <= _attrEnd)
                    {
                        var valSpan = _bytes.Slice(v + 1, valEnd - v - 1);
                        if (!TryDecodeValue(valSpan, out var uri)) { i = next; continue; }
                        _hasNamespaceState = true;
                        (_xsiEntries ??= new()).Add((_scopeDepth, prefix, string.Equals(uri, XsiNamespace, StringComparison.Ordinal)));
                    }
                }
            }
            i = next;
        }
    }

    private static bool IsPrefixedNamespaceDeclaration(ReadOnlySpan<byte> name) =>
        name.Length > 6 && name.Slice(0, 6).SequenceEqual("xmlns:"u8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespace(byte c) =>
        c == 32 || c == 9 || c == 10 || c == 13;

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> without allocating.</summary>
    public static bool IsName(ReadOnlySpan<byte> name, string expected)
    {
        if (name.Length == expected.Length)
        {
            for (int j = 0; j < name.Length; j++)
            {
                char c = expected[j];
                if (c >= 0x80) return EqualsUtf8(name, expected);
                if (name[j] != c) return false;
            }
            return true;
        }
        if (name.Length < expected.Length || Ascii.IsValid(expected)) return false;
        return EqualsUtf8(name, expected);
    }

    private static bool EqualsUtf8(ReadOnlySpan<byte> utf8, string expected)
    {
        int bytePos = 0;
        Span<byte> runeBytes = stackalloc byte[4];
        ReadOnlySpan<char> chars = expected.AsSpan();
        int i = 0;
        while (i < chars.Length)
        {
            if (Rune.DecodeFromUtf16(chars.Slice(i), out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            if (!rune.TryEncodeToUtf8(runeBytes, out int len)) return false;
            if (bytePos + len > utf8.Length) return false;
            if (!utf8.Slice(bytePos, len).SequenceEqual(runeBytes.Slice(0, len))) return false;
            bytePos += len;
            i += consumed;
        }
        return bytePos == utf8.Length;
    }

    // Parses an opening tag whose '<' is at _i. Returns the tag name; positions the cursor just past '>'.
    private ReadOnlySpan<byte> ReadOpenTag()
    {
        if (_i >= _bytes.Length || _bytes[_i] != (byte)'<')
            return TruncatedOpenTag();

        int nameStart = _i + 1;
        int nameEnd = nameStart;
        bool hasNs = false;
        while (nameEnd < _bytes.Length)
        {
            byte b = _bytes[nameEnd];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'>' || b == (byte)'/') break;
            if (b == (byte)':') hasNs = true;
            nameEnd++;
        }
        if (nameEnd == nameStart) return TruncatedOpenTag();
        ReadOnlySpan<byte> name = _bytes.Slice(nameStart, nameEnd - nameStart);
        int pos = nameEnd;
        while (pos < _bytes.Length && IsWhitespace(_bytes[pos])) pos++;
        bool selfClosing = false;
        int gt;
        if (pos >= _bytes.Length)
        {
            return TruncatedOpenTag();
        }

        if (_bytes[pos] == (byte)'>')
        {
            gt = pos;
        }
        else if (_bytes[pos] == (byte)'/')
        {
            if (pos + 1 >= _bytes.Length) return TruncatedOpenTag();
            selfClosing = _bytes[pos + 1] == (byte)'>';
            gt = IndexOf((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            if (!selfClosing)
            {
                StructuralError = true;
                _i = _bytes.Length;
                return default;
            }
        }
        else
        {
            gt = IndexOfOutsideQuotes((byte)'>', pos);
            if (gt < 0) return TruncatedOpenTag();
            selfClosing = _bytes[gt - 1] == (byte)'/';
        }
        _attrStart = pos;
        _attrEnd = selfClosing ? gt - 1 : gt;
        _i = gt + 1;
        _scopeDepth++;
        bool hasDefaultNs = false;
        bool hasPrefixedNs = false;
        bool hasAttrs = _attrEnd > _attrStart && ValidateAttributeRegion(out hasDefaultNs, out hasPrefixedNs);
        HasAttributes = hasAttrs;
        HasNamespacePrefix = hasNs;
        IsSelfClosing = selfClosing;
        _lastNameStart = nameStart;
        _lastNameLength = nameEnd - nameStart;
        if (!selfClosing) PushName(nameStart, nameEnd - nameStart);
        if (hasDefaultNs && !StructuralError)
        {
            string? own = ReadOwnNamespace();
            if (own is not null)
            {
                _hasNamespaceState = true;
                string? resolved = own.Length == 0 ? null : own;
                (_nsEntries ??= new()).Add((_scopeDepth, resolved));
                NamespaceUri = resolved;
            }
        }
        if (hasPrefixedNs && !StructuralError)
            PushXsiPrefixes();
        return name;
    }

    private ReadOnlySpan<byte> TruncatedOpenTag()
    {
        StructuralError = true;
        _i = _bytes.Length;
        return default;
    }

    private void PopNamespace()
    {
        if (_scopeDepth <= 0) return;
        if (_hasNamespaceState)
        {
            if (_nsEntries is { Count: > 0 } && _nsEntries[^1].Depth == _scopeDepth)
            {
                _nsEntries.RemoveAt(_nsEntries.Count - 1);
                NamespaceUri = _nsEntries.Count > 0 ? _nsEntries[^1].Uri : null;
            }
            if (_xsiEntries is { Count: > 0 })
            {
                while (_xsiEntries.Count > 0 && _xsiEntries[^1].Depth == _scopeDepth)
                    _xsiEntries.RemoveAt(_xsiEntries.Count - 1);
            }
            if (_prefixEntries is { Count: > 0 })
            {
                while (_prefixEntries.Count > 0 && _prefixEntries[^1].Depth == _scopeDepth)
                    _prefixEntries.RemoveAt(_prefixEntries.Count - 1);
            }
        }
        _scopeDepth--;
    }

    private string? ReadOwnNamespace()
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (equals >= 0 && name.SequenceEqual("xmlns"u8))
            {
                int valStart = equals + 1;
                while (valStart < _attrEnd && IsWhitespace(_bytes[valStart])) valStart++;
                if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                {
                    byte quote = _bytes[valStart];
                    int valEnd = IndexOf(quote, valStart + 1);
                    if (valEnd < 0 || valEnd > _attrEnd) return null;
                    if (!TryDecodeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1), out var uri)) return null;
                    return uri;
                }
            }
            i = next;
        }
        return null;
    }

    private readonly int NextAttributeToken(int i, out ReadOnlySpan<byte> name, out int equals)
    {
        int start = i;
        while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
        name = _bytes.Slice(start, i - start);
        int k = i;
        while (k < _attrEnd && IsWhitespace(_bytes[k])) k++;
        if (k >= _attrEnd || _bytes[k] != (byte)'=')
        {
            equals = -1;
            return i > start ? i : start + 1;
        }
        equals = k;
        int v = k + 1;
        while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
        if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
        {
            byte quote = _bytes[v];
            int valEnd = IndexOf(quote, v + 1);
            return valEnd < 0 ? _attrEnd : valEnd + 1;
        }
        while (v < _attrEnd && !IsWhitespace(_bytes[v])) v++;
        return v;
    }

    private readonly bool IsPrefixInScope(scoped ReadOnlySpan<byte> prefixBytes)
    {
        if (_prefixEntries is null) return false;
        for (int i = _prefixEntries.Count - 1; i >= 0; i--)
            if (IsName(prefixBytes, _prefixEntries[i].Prefix)) return true;
        return false;
    }

    private bool ValidateAttributeRegion(out bool hasDefaultNs, out bool hasPrefixedNs)
    {
        hasDefaultNs = false;
        hasPrefixedNs = false;
        // Pass one (only if 'xmlns:' appears in the attribute region): collect this tag's own declared prefixes.
        int i = _attrStart;
        if (_bytes.Slice(_attrStart, _attrEnd - _attrStart).IndexOf("xmlns:"u8) >= 0)
        {
            while (i < _attrEnd)
            {
                while (i < _attrEnd && IsWhitespace(_bytes[i])) i++;
                if (i >= _attrEnd) break;
                int next = NextAttributeToken(i, out var name, out _);
                if (IsPrefixedNamespaceDeclaration(name))
                {
                    var pfxBytes = name.Slice(6);
                    if (IsValidFourthEditionUtf8NCName(pfxBytes) &&
                        !pfxBytes.SequenceEqual("xml"u8) && !pfxBytes.SequenceEqual("xmlns"u8))
                    {
                        _hasNamespaceState = true;
                        (_prefixEntries ??= new()).Add((_scopeDepth, Encoding.UTF8.GetString(pfxBytes)));
                    }
                }
                i = next;
            }
        }

        bool hasNonNamespace = false;
        Span<(int Start, int Length)> seenBuf = stackalloc (int Start, int Length)[PairwiseDuplicateCap];
        int seenCount = 0;
        HashSet<string>? dupSet = null;
        bool anyToken = false;
        int prefixedCount = 0;
        i = _attrStart;
        while (i < _attrEnd)
        {
            int ws = 0;
            while (i < _attrEnd && IsWhitespace(_bytes[i])) { i++; ws++; }
            if (i >= _attrEnd) break;
            if (anyToken && ws == 0) StructuralError = true;
            int tokenStart = i;
            int next = NextAttributeToken(tokenStart, out var name, out int equals);
            anyToken = true;

            if (dupSet is not null)
            {
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else if (seenCount == PairwiseDuplicateCap)
            {
                dupSet = new HashSet<string>(PairwiseDuplicateCap + 1, StringComparer.Ordinal);
                for (int s = 0; s < seenCount; s++)
                    dupSet.Add(Encoding.UTF8.GetString(_bytes.Slice(seenBuf[s].Start, seenBuf[s].Length)));
                if (!dupSet.Add(Encoding.UTF8.GetString(name))) StructuralError = true;
            }
            else
            {
                for (int s = 0; s < seenCount; s++)
                    if (_bytes.Slice(seenBuf[s].Start, seenBuf[s].Length).SequenceEqual(name)) { StructuralError = true; break; }
                seenBuf[seenCount++] = (tokenStart, name.Length);
            }

            bool isNsDecl = IsNamespaceDeclaration(name);
            bool isXmlPrefixDecl = false;
            if (!isNsDecl)
            {
                hasNonNamespace = true;
                if (name.Length == 0)
                {
                    StructuralError = true;
                }
                else
                {
                    int colon = name.IndexOf((byte)':');
                    if (colon < 0)
                    {
                        if (!IsValidFourthEditionUtf8NCName(name)) StructuralError = true;
                    }
                    else if (colon == 0 || colon == name.Length - 1)
                    {
                        StructuralError = true;
                    }
                    else
                    {
                        var prefixBytes = name.Slice(0, colon);
                        var localBytes = name.Slice(colon + 1);
                        if (!IsValidFourthEditionUtf8NCName(prefixBytes) || !IsValidFourthEditionUtf8NCName(localBytes))
                        {
                            StructuralError = true;
                        }
                        else if (!prefixBytes.SequenceEqual("xml"u8))
                        {
                            if (!IsPrefixInScope(prefixBytes)) StructuralError = true;
                            prefixedCount++;
                        }
                    }
                }
            }
            else if (name.Length == 5)
            {
                hasDefaultNs = true;
            }
            else if (name.Length == 6)
            {
                StructuralError = true;
            }
            else
            {
                hasPrefixedNs = true;
                var pfx = name.Slice(6);
                isXmlPrefixDecl = pfx.SequenceEqual("xml"u8);
                if (!isXmlPrefixDecl && (pfx.SequenceEqual("xmlns"u8) || !IsValidFourthEditionUtf8NCName(pfx)))
                    StructuralError = true;
            }

            if (equals < 0)
            {
                StructuralError = true;
            }
            else
            {
                int v = equals + 1;
                while (v < _attrEnd && IsWhitespace(_bytes[v])) v++;
                if (v >= _attrEnd || (_bytes[v] != (byte)'\'' && _bytes[v] != (byte)'"'))
                {
                    StructuralError = true;
                }
                else
                {
                    byte quote = _bytes[v];
                    int close = IndexOf(quote, v + 1);
                    if (close < 0 || close >= _attrEnd)
                    {
                        StructuralError = true;
                    }
                    else
                    {
                        ReadOnlySpan<byte> valSpan = _bytes.Slice(v + 1, close - v - 1);
                        if (isNsDecl)
                        {
                            if (isXmlPrefixDecl)
                            {
                                if (!valSpan.SequenceEqual(ReservedXmlNamespace))
                                    StructuralError = true;
                            }
                            else if (name.Length > 6 && valSpan.Length == 0)
                                StructuralError = true;
                            else if (valSpan.IndexOfAny((byte)'<', (byte)'&') >= 0 || !IsValidXmlUtf8(valSpan))
                                StructuralError = true;
                            else if (valSpan.SequenceEqual(ReservedXmlNamespace) || valSpan.SequenceEqual(ReservedXmlnsNamespace))
                                StructuralError = true;
                        }
                        else
                        {
                            if (valSpan.IndexOf((byte)'<') >= 0 || !IsValidXmlUtf8(valSpan))
                                StructuralError = true;
                            else if (valSpan.IndexOf((byte)'&') >= 0 && !AreAttributeReferencesValid(valSpan))
                                StructuralError = true;
                        }
                    }
                }
            }
            i = next;
        }
        if (prefixedCount >= 2) StructuralError = true;
        return hasNonNamespace;
    }

    private static bool IsNamespaceDeclaration(ReadOnlySpan<byte> name) =>
        name.SequenceEqual("xmlns"u8) || (name.Length >= 6 && name.Slice(0, 6).SequenceEqual("xmlns:"u8));

    private static bool IsValidFourthEditionUtf8NCName(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty) return false;
        for (int i = 0; i < utf8.Length;)
        {
            byte b = utf8[i];
            if (b < 0x80)
            {
                if (b == (byte)':') return false;
                bool ok = i == 0
                    ? (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z') || b == (byte)'_'
                    : (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z') || b == (byte)'_' ||
                      (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'-' || b == (byte)'.';
                if (!ok) return false;
                i++;
                continue;
            }
            if (Rune.DecodeFromUtf8(utf8.Slice(i), out Rune rune, out int consumed) != OperationStatus.Done)
                return false;
            int scalar = rune.Value;
            if (scalar == ':' || !(i == 0 ? XmlNameCharacters.IsFourthEditionStart(scalar) : XmlNameCharacters.IsFourthEditionCharacter(scalar)))
                return false;
            i += consumed;
        }
        return true;
    }

    private static bool AreAttributeReferencesValid(ReadOnlySpan<byte> val)
    {
        int i = 0;
        while (i < val.Length)
        {
            int amp = val.Slice(i).IndexOf((byte)'&');
            if (amp < 0) return true;
            int refStart = i + amp + 1;
            int semi = val.Slice(refStart).IndexOf((byte)';');
            if (semi < 0) return false;
            if (!IsValidCharOrPredefinedRef(val.Slice(refStart, semi))) return false;
            i = refStart + semi + 1;
        }
        return true;
    }

    private static bool IsValidCharOrPredefinedRef(ReadOnlySpan<byte> entity)
    {
        if (entity.SequenceEqual("amp"u8) || entity.SequenceEqual("lt"u8) ||
            entity.SequenceEqual("gt"u8) || entity.SequenceEqual("quot"u8) ||
            entity.SequenceEqual("apos"u8))
            return true;
        if (entity.Length > 1 && entity[0] == (byte)'#')
        {
            bool hex = entity[1] == (byte)'x';
            return TryParseCodePoint(entity.Slice(hex ? 2 : 1), hex, out long v) && IsLegalCodePoint(v);
        }
        return false;
    }

    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Decodes value bytes strictly after XML 1.0 character/UTF-8 validation; invalid input latches StructuralError.</summary>
    private bool TryDecodeValue(scoped ReadOnlySpan<byte> bytes, out string text)
    {
        int firstNonFast = bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
        if (firstNonFast < 0)
        {
            text = Encoding.UTF8.GetString(bytes);
            return true;
        }
        ReadOnlySpan<byte> tail = bytes.Slice(firstNonFast);
        if (!HasNoForbiddenXmlBytes(tail))
        {
            text = "";
            StructuralError = true;
            return false;
        }
        try
        {
            text = s_strictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            StructuralError = true;
            return false;
        }
    }

    private static bool HasNoForbiddenXmlBytes(ReadOnlySpan<byte> bytes)
    {
        // Reject illegal XML 1.0 control bytes (< 0x20 other than TAB/LF/CR) via SIMD range scan.
        ReadOnlySpan<byte> ctrlScan = bytes;
        while (!ctrlScan.IsEmpty)
        {
            int idx = ctrlScan.IndexOfAnyExceptInRange((byte)0x20, (byte)0xFF);
            if (idx < 0) break;
            if (!IsLegalXmlChar(ctrlScan[idx])) return false;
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

    private static bool IsValidXmlUtf8(ReadOnlySpan<byte> bytes)
    {
        int firstNonFast = bytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7F);
        if (firstNonFast < 0) return true;
        ReadOnlySpan<byte> tail = bytes.Slice(firstNonFast);
        return System.Text.Unicode.Utf8.IsValid(tail) && HasNoForbiddenXmlBytes(tail);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int IndexOf(byte b, int from)
    {
        int offset = _bytes.Slice(from).IndexOf(b);
        return offset < 0 ? -1 : from + offset;
    }

    private readonly int IndexOfOutsideQuotes(byte b, int from)
    {
        int i = from;
        while (i < _bytes.Length)
        {
            int offset = _bytes.Slice(i).IndexOfAny(b, (byte)'\'', (byte)'"');
            if (offset < 0) return -1;
            i += offset;
            byte c = _bytes[i];
            if (c == b) return i;
            int end = IndexOf(c, i + 1);
            if (end < 0) return -1;
            i = end + 1;
        }
        return -1;
    }

    private string Unescape(scoped ReadOnlySpan<byte> text)
    {
        int firstAmp = text.IndexOf((byte)'&');
        if (firstAmp < 0) return TryDecodeValue(text, out var plain) ? plain : "";
        if (!IsValidXmlUtf8(text))
        {
            StructuralError = true;
            return "";
        }
        char[]? rented = text.Length > 256 ? ArrayPool<char>.Shared.Rent(text.Length) : null;
        try
        {
            Span<char> dest = rented is not null ? rented.AsSpan(0, text.Length) : stackalloc char[text.Length];
            int written = 0;
            int i = 0;
            int len = text.Length;
            while (i < len)
            {
                byte b = text[i];
                if (b == (byte)'&')
                {
                    int rem = len - i;
                    if (rem >= 4 && text[i + 3] == (byte)';')
                    {
                        byte b1 = text[i + 1], b2 = text[i + 2];
                        if (b1 == (byte)'l' && b2 == (byte)'t') { dest[written++] = '<'; i += 4; continue; }
                        if (b1 == (byte)'g' && b2 == (byte)'t') { dest[written++] = '>'; i += 4; continue; }
                    }
                    else if (rem >= 5 && text[i + 4] == (byte)';' &&
                             text[i + 1] == (byte)'a' && text[i + 2] == (byte)'m' && text[i + 3] == (byte)'p')
                    {
                        dest[written++] = '&'; i += 5; continue;
                    }
                    else if (rem >= 6 && text[i + 5] == (byte)';')
                    {
                        if (text[i + 1] == (byte)'q' && text[i + 2] == (byte)'u' && text[i + 3] == (byte)'o' && text[i + 4] == (byte)'t')
                        { dest[written++] = '"'; i += 6; continue; }
                        if (text[i + 1] == (byte)'a' && text[i + 2] == (byte)'p' && text[i + 3] == (byte)'o' && text[i + 4] == (byte)'s')
                        { dest[written++] = '\''; i += 6; continue; }
                    }
                    int refStart = i + 1;
                    int semi = text.Slice(refStart).IndexOf((byte)';');
                    if (semi < 0 || !TryAppendEntity(dest, ref written, text.Slice(refStart, semi)))
                    {
                        StructuralError = true;
                        return "";
                    }
                    i = refStart + semi + 1;
                }
                else if (b < 0x80)
                {
                    dest[written++] = (char)b;
                    i++;
                }
                else
                {
                    int runStart = i++;
                    while (i < len && text[i] >= 0x80) i++;
                    written += Encoding.UTF8.GetChars(text.Slice(runStart, i - runStart), dest.Slice(written));
                }
            }
            return written == 0 ? "" : new string(dest.Slice(0, written));
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static bool TryAppendEntity(Span<char> dest, ref int written, ReadOnlySpan<byte> entity)
    {
        if (entity.SequenceEqual("amp"u8)) { dest[written++] = '&'; return true; }
        if (entity.SequenceEqual("lt"u8)) { dest[written++] = '<'; return true; }
        if (entity.SequenceEqual("gt"u8)) { dest[written++] = '>'; return true; }
        if (entity.SequenceEqual("quot"u8)) { dest[written++] = '"'; return true; }
        if (entity.SequenceEqual("apos"u8)) { dest[written++] = '\''; return true; }
        if (entity.Length > 1 && entity[0] == (byte)'#')
        {
            bool hex = entity[1] == (byte)'x';
            if (!TryParseCodePoint(entity.Slice(hex ? 2 : 1), hex, out long value) || !IsLegalCodePoint(value))
                return false;
            if (value < 0x10000)
            {
                dest[written++] = (char)value;
                return true;
            }
            dest[written++] = (char)(0xD800 + (int)((value - 0x10000) >> 10));
            dest[written++] = (char)(0xDC00 + (int)((value - 0x10000) & 0x3FF));
            return true;
        }
        return false;
    }

    private static bool TryParseCodePoint(ReadOnlySpan<byte> s, bool hex, out long value)
    {
        if (s.IsEmpty) { value = 0; return false; }
        int radix = hex ? 16 : 10;
        long acc = 0;
        for (int i = 0; i < s.Length; i++)
        {
            byte c = s[i];
            int d;
            if (hex)
            {
                if (c >= (byte)'0' && c <= (byte)'9') d = c - (byte)'0';
                else if (c >= (byte)'a' && c <= (byte)'f') d = c - (byte)'a' + 10;
                else if (c >= (byte)'A' && c <= (byte)'F') d = c - (byte)'A' + 10;
                else { value = 0; return false; }
            }
            else
            {
                if (c >= (byte)'0' && c <= (byte)'9') d = c - (byte)'0';
                else { value = 0; return false; }
            }
            if (acc > (long.MaxValue - d) / radix) { value = 0; return false; }
            acc = acc * radix + d;
        }
        value = acc;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsLegalXmlChar(byte b) => b >= 0x20 || b == 0x9 || b == 0xA || b == 0xD;

    private static bool IsLegalCodePoint(long v) =>
        v == 0x9 || v == 0xA || v == 0xD || (v >= 0x20 && v <= 0xD7FF) || (v >= 0xE000 && v <= 0xFFFD) || (v >= 0x10000 && v <= 0x10FFFF);
}
