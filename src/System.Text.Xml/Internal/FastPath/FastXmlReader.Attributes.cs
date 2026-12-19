using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace System.Text.Xml.Internal;

public ref partial struct FastXmlReader
{
    /// <summary>Returns the value of the named attribute on the most recently read opening tag, unescaped and with
    /// literal whitespace normalized to space (XML attribute-value normalization), or <see langword="null"/> if absent.</summary>
    public string? ReadAttribute(string name) => ReadAttributeCore(name, suffix: default);

    private string? ReadAttributeCore(string name, ReadOnlySpan<byte> suffix)
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int nameStart = i;
            i = SkipAttributeName(i);
            int afterName = i;
            int eq = afterName;
            eq = SkipWhitespace(eq, _attrEnd);
            bool hasEquals = eq < _attrEnd && _bytes[eq] == (byte)'=';
            ReadOnlySpan<byte> attrName = _bytes.Slice(nameStart, afterName - nameStart);
            bool matched = hasEquals && (suffix.IsEmpty
                ? IsName(attrName, name)
                : attrName.Length > suffix.Length && attrName.Slice(attrName.Length - suffix.Length).SequenceEqual(suffix) && IsName(attrName.Slice(0, attrName.Length - suffix.Length), name));
            if (matched)
            {
                int valStart = eq + 1;
                valStart = SkipWhitespace(valStart, _attrEnd);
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
                i = SkipWhitespace(i, _attrEnd);
                if (i < _attrEnd && (_bytes[i] == (byte)'\'' || _bytes[i] == (byte)'"'))
                {
                    byte quote = _bytes[i];
                    int valEnd = IndexOf(quote, i + 1);
                    i = valEnd < 0 ? _attrEnd : valEnd + 1;
                }
                else
                {
                    i = SkipUnquotedValue(i);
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
        if (XmlByteScan.IndexOfAttributeSpecial(raw) < 0)
            return TryDecodeValue(raw, out var decoded) ? decoded : "";
        if (!IsValidXmlUtf8(raw) || !Utf8XmlPrimitives.TryDecodeAndUnescapeUtf8(raw, isAttribute: true, out string result))
        {
            StructuralError = true;
            return "";
        }
        return result;
    }

    /// <summary>Returns true if the most recently read opening tag carries a nil attribute in the xsi namespace
    /// (http://www.w3.org/2001/XMLSchema-instance) with a true boolean value.</summary>
    public bool IsNilElement()
    {
        if (StructuralError || _activeXsiCount == 0 || _xsiPrefixMap is null) return false;
        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> attrName, out int equals);
            if (equals >= 0 && attrName.Length > 4 && attrName.Slice(attrName.Length - 4).SequenceEqual(":nil"u8))
            {
                ReadOnlySpan<byte> prefixBytes = attrName.Slice(0, attrName.Length - 4);
                if (IsXsiPrefix(prefixLookup, prefixBytes))
                {
                    int valStart = SkipWhitespace(equals + 1, _attrEnd);
                    if (valStart < _attrEnd && (_bytes[valStart] == (byte)'\'' || _bytes[valStart] == (byte)'"'))
                    {
                        byte quote = _bytes[valStart];
                        int valEnd = IndexOf(quote, valStart + 1);
                        if (valEnd >= 0 && valEnd <= _attrEnd)
                        {
                            string nil = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                            if (StructuralError) return false;
                            if (!FastScalar.TryParseBoolean(nil, out bool isNil))
                            {
                                StructuralError = true;
                                return false;
                            }
                            if (isNil) return true;
                        }
                    }
                }
            }
            i = next;
        }
        return false;
    }

    private static bool IsXsiPrefix(Dictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>> prefixLookup, ReadOnlySpan<byte> prefixBytes)
    {
        if (prefixBytes.IsEmpty) return false;
        char[]? rented = prefixBytes.Length > 256 ? ArrayPool<char>.Shared.Rent(prefixBytes.Length) : null;
        Span<char> chars = rented is not null ? rented : stackalloc char[256];
        try
        {
            if (System.Text.Unicode.Utf8.ToUtf16(prefixBytes, chars, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return prefixLookup.TryGetValue(chars[..written], out bool isXsi) && isXsi;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private void PushXsiPrefixes()
    {
        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (IsPrefixedNamespaceDeclaration(name) && equals >= 0)
            {
                var pfxBytes = name.Slice(6);
                if (pfxBytes.SequenceEqual("xml"u8)) { i = next; continue; }
                if (!TryDecodeValue(pfxBytes, out var prefix)) { i = next; continue; }
                int v = equals + 1;
                v = SkipWhitespace(v, _attrEnd);
                if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
                {
                    byte quote = _bytes[v];
                    int valEnd = IndexOf(quote, v + 1);
                    if (valEnd >= 0 && valEnd <= _attrEnd)
                    {
                        var valSpan = _bytes.Slice(v + 1, valEnd - v - 1);
                        if (!TryDecodeValue(valSpan, out var uri)) { i = next; continue; }
                        bool isXsi = string.Equals(uri, XsiNamespace, StringComparison.Ordinal);
                        bool prevIsXsi = false;
                        bool hadPrev = _xsiPrefixMap is not null && _xsiPrefixMap.TryGetValue(prefix, out prevIsXsi);
                        if (isXsi || hadPrev)
                        {
                            _hasNamespaceState = true;
                            _xsiPrefixMap ??= new Dictionary<string, bool>(StringComparer.Ordinal);
                            _xsiPrefixMap[prefix] = isXsi;
                            (_xsiUndo ??= new()).Add((_scopeDepth, prefix, hadPrev, prevIsXsi));
                            if (isXsi && !prevIsXsi)
                                _activeXsiCount++;
                            else if (!isXsi && prevIsXsi)
                                _activeXsiCount--;
                        }
                    }
                }
            }
            i = next;
        }
    }

    private static bool IsPrefixedNamespaceDeclaration(ReadOnlySpan<byte> name) =>
        name.Length > 6 && name.Slice(0, 6).SequenceEqual("xmlns:"u8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhitespace(byte c) => Utf8XmlPrimitives.IsXmlSpace(c);

    // Avoid starting a vector search for zero or one separator. Include both
    // checked bytes in the first block when the suffix fits exactly one vector.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int SkipWhitespace(int i, int end)
    {
        if (i >= end || !IsWhitespace(_bytes[i])) return i;
        if (i + 1 == end || !IsWhitespace(_bytes[i + 1])) return i + 1;
        if (end - i < 16)
        {
            i += 2;
            while (i < end && IsWhitespace(_bytes[i])) i++;
            return i;
        }
        int offset = XmlByteScan.IndexOfNonSpace(_bytes[i..end]);
        return offset < 0 ? end : i + offset;
    }

    private readonly int SkipAttributeName(int i)
    {
        // A short suffix cannot fill even a 128-bit byte vector.
        if (_attrEnd - i < 16)
        {
            while (i < _attrEnd && _bytes[i] != (byte)'=' && !IsWhitespace(_bytes[i])) i++;
            return i;
        }
        int offset = XmlByteScan.IndexOfAttributeNameEnd(_bytes[i.._attrEnd]);
        return offset < 0 ? _attrEnd : i + offset;
    }

    // Preserve the scanner's recovery position on malformed, unquoted values.
    private readonly int SkipUnquotedValue(int i)
    {
        if (i >= _attrEnd) return i;
        int offset = XmlByteScan.IndexOfSpace(_bytes[i.._attrEnd]);
        return offset < 0 ? _attrEnd : i + offset;
    }

    /// <summary>Returns true if <paramref name="name"/> equals <paramref name="expected"/> without allocating.</summary>
    public static bool IsName(ReadOnlySpan<byte> name, string expected)
    {
        // Every non-ASCII scalar needs more UTF-8 bytes than UTF-16 units,
        // so an equal-length match must be entirely ASCII.
        if (name.Length == expected.Length) return Ascii.Equals(name, expected);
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
        int nameLength = XmlByteScan.IndexOfOpenNameEnd(_bytes[nameStart..]);
        if (nameLength <= 0) return TruncatedOpenTag();
        ReadOnlySpan<byte> name = _bytes.Slice(nameStart, nameLength);
        bool hasNs = name.Contains((byte)':');
        int pos = nameStart + nameLength;
        pos = SkipWhitespace(pos, _bytes.Length);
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
        _lastNameLength = nameLength;
        if (!selfClosing) PushName(nameStart, nameLength);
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
            if (_xsiUndo is { Count: > 0 })
            {
                while (_xsiUndo.Count > 0 && _xsiUndo[^1].Depth == _scopeDepth)
                {
                    var (_, prefix, hadPrev, prevIsXsi) = _xsiUndo[^1];
                    _xsiUndo.RemoveAt(_xsiUndo.Count - 1);
                    bool curIsXsi = _xsiPrefixMap![prefix];
                    if (hadPrev)
                    {
                        _xsiPrefixMap[prefix] = prevIsXsi;
                        if (prevIsXsi && !curIsXsi) _activeXsiCount++;
                        else if (!prevIsXsi && curIsXsi) _activeXsiCount--;
                    }
                    else
                    {
                        _xsiPrefixMap.Remove(prefix);
                        if (curIsXsi) _activeXsiCount--;
                    }
                }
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
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out var name, out int equals);
            if (equals >= 0 && name.SequenceEqual("xmlns"u8))
            {
                int valStart = equals + 1;
                valStart = SkipWhitespace(valStart, _attrEnd);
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
        i = SkipAttributeName(i);
        name = _bytes.Slice(start, i - start);
        int k = i;
        k = SkipWhitespace(k, _attrEnd);
        if (k >= _attrEnd || _bytes[k] != (byte)'=')
        {
            equals = -1;
            return i > start ? i : start + 1;
        }
        equals = k;
        int v = k + 1;
        v = SkipWhitespace(v, _attrEnd);
        if (v < _attrEnd && (_bytes[v] == (byte)'\'' || _bytes[v] == (byte)'"'))
        {
            byte quote = _bytes[v];
            int valEnd = IndexOf(quote, v + 1);
            return valEnd < 0 ? _attrEnd : valEnd + 1;
        }
        v = SkipUnquotedValue(v);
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
        const int MaxAttributesPerTag = 256;
        hasDefaultNs = false;
        hasPrefixedNs = false;
        // Pass one (only if 'xmlns:' appears in the attribute region): collect this tag's own declared prefixes.
        int i = _attrStart;
        if (_bytes.Slice(_attrStart, _attrEnd - _attrStart).IndexOf("xmlns:"u8) >= 0)
        {
            int pass1Count = 0;
            while (i < _attrEnd)
            {
                i = SkipWhitespace(i, _attrEnd);
                if (i >= _attrEnd) break;
                if (++pass1Count > MaxAttributesPerTag)
                {
                    StructuralError = true;
                    return false;
                }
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
        int attrCount = 0;
        i = _attrStart;
        while (i < _attrEnd)
        {
            int beforeWhitespace = i;
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            if (++attrCount > MaxAttributesPerTag)
            {
                StructuralError = true;
                return false;
            }
            if (anyToken && i == beforeWhitespace) StructuralError = true;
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
                if (!XmlNameCharacters.TryValidateUtf8QName(name, fourthEdition: true, out int colon))
                {
                    StructuralError = true;
                }
                else if (colon >= 0)
                {
                    ReadOnlySpan<byte> prefixBytes = name.Slice(0, colon);
                    if (!prefixBytes.SequenceEqual("xml"u8))
                    {
                        if (!StructuralError && !IsPrefixInScope(prefixBytes)) StructuralError = true;
                        if (++prefixedCount >= 2) StructuralError = true;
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
                v = SkipWhitespace(v, _attrEnd);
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

    private static bool IsValidFourthEditionUtf8NCName(ReadOnlySpan<byte> utf8) =>
        XmlNameCharacters.IsUtf8NCName(utf8, fourthEdition: true);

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
            if (!Utf8XmlPrimitives.IsValidEntityBody(val.Slice(refStart, semi))) return false;
            i = refStart + semi + 1;
        }
        return true;
    }
}
