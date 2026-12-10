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
        if (raw.IndexOfAny(Utf8XmlPrimitives.AttrSpecialBytes) < 0)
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
    private static bool IsWhitespace(byte c) => Utf8XmlPrimitives.IsXmlSpace(c);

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
            if (IsWhitespace(b) || b is (byte)'>' or (byte)'/') break;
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
                if (!XmlNameCharacters.TryValidateUtf8QName(name, fourthEdition: true, out int colon))
                {
                    StructuralError = true;
                }
                else if (colon >= 0)
                {
                    ReadOnlySpan<byte> prefixBytes = name.Slice(0, colon);
                    if (!prefixBytes.SequenceEqual("xml"u8))
                    {
                        if (!IsPrefixInScope(prefixBytes)) StructuralError = true;
                        prefixedCount++;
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
