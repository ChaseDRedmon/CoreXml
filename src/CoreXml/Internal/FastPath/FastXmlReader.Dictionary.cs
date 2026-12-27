using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace CoreXml.Internal;

public ref partial struct FastXmlReader
{
    /// <summary>
    /// Single-pass fused fast path for the canonical dictionary entry open tag <c>&lt;Entry key="..."&gt;</c>
    /// (empty namespace, single unqualified <c>key</c> attribute, non-self-closing). Validates depth, tag
    /// syntax, UTF-8/entity well-formedness, and decodes <paramref name="key"/> in one scan without mutating
    /// reader state when the upcoming markup does not match the canonical shape.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadFastDictionaryEntryOpenTag([NotNullWhen(true)] out string? key)
    {
        key = null;
        if (StructuralError || IsSelfClosing || !string.IsNullOrEmpty(NamespaceUri))
            return false;

        int i = _i;
        int len = _bytes.Length;
        while (i < len && IsWhitespace(_bytes[i]))
            i++;

        // Minimum canonical shape: <Entry key=""> (14 bytes)
        if (len - i < 14 || !_bytes.Slice(i, 11).SequenceEqual("<Entry key="u8))
            return false;

        byte quote = _bytes[i + 11];
        if (quote is not ((byte)'"' or (byte)'\''))
            return false;

        int valStart = i + 12;
        int closeRel = _bytes[valStart..].IndexOf(quote);
        if (closeRel < 0)
            return false;

        int close = valStart + closeRel;
        if (close + 1 >= len || _bytes[close + 1] != (byte)'>')
            return false;

        int maxDepth = _maxDepth > 0 ? _maxDepth : 64;
        if (_scopeDepth + 1 > maxDepth)
            return false;

        ReadOnlySpan<byte> valSpan = _bytes.Slice(valStart, closeRel);
        string decoded;
        if (valSpan.IsEmpty)
        {
            decoded = string.Empty;
        }
        else
        {
            int firstSpecial = valSpan.IndexOfAnyExcept(Utf8XmlPrimitives.SafeAttributeAscii);
            if (firstSpecial < 0)
            {
                if (valSpan.IndexOf((byte)'<') >= 0)
                    return false;
                decoded = Encoding.Latin1.GetString(valSpan);
            }
            else
            {
                if (firstSpecial > 0 && valSpan[..firstSpecial].IndexOf((byte)'<') >= 0)
                    return false;
                if (!Utf8XmlPrimitives.TryDecodeAndUnescapeXmlUtf8(valSpan, firstSpecial, isAttribute: true, rejectCdataClose: false, out decoded, rejectLt: true))
                    return false;
            }
        }

        _attrStart = i + 7;
        _attrEnd = close + 1;
        _i = close + 2;
        _scopeDepth++;
        _consumedDiscriminatorDepth = 0;
        HasAttributes = true;
        HasNamespacePrefix = false;
        IsSelfClosing = false;
        _lastNameStart = i + 1;
        _lastNameLength = 5;
        PushName(i + 1, 5);
        key = decoded;
        return true;
    }

    /// <summary>
    /// Fast path for canonical <c>&lt;Value&gt;</c> open tag inside a dictionary <c>&lt;Entry&gt;</c>
    /// (empty namespace, no attributes, non-self-closing). Returns <see langword="false"/> without mutating
    /// reader state when the upcoming markup does not match the canonical shape.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadSimpleDictionaryValueOpenTag()
    {
        if (StructuralError || IsSelfClosing || !string.IsNullOrEmpty(NamespaceUri))
            return false;

        int i = _i;
        int len = _bytes.Length;
        while (i < len && IsWhitespace(_bytes[i]))
            i++;

        if (len - i < 7 || !_bytes.Slice(i, 7).SequenceEqual("<Value>"u8))
            return false;

        int maxDepth = _maxDepth > 0 ? _maxDepth : 64;
        if (_scopeDepth + 1 > maxDepth)
            return false;

        _attrStart = i + 6;
        _attrEnd = i + 6;
        _i = i + 7;
        _scopeDepth++;
        _consumedDiscriminatorDepth = 0;
        HasAttributes = false;
        HasNamespacePrefix = false;
        IsSelfClosing = false;
        _lastNameStart = i + 1;
        _lastNameLength = 5;
        PushName(i + 1, 5);
        return true;
    }

    /// <summary>
    /// Fast path for canonical <c>&lt;/Entry&gt;</c> closing tag when no namespace state is active.
    /// Returns <see langword="false"/> without mutating reader state if the upcoming markup differs.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadSimpleDictionaryEntryCloseTag()
    {
        if (StructuralError || IsSelfClosing || _hasNamespaceState || _scopeDepth <= 0)
            return false;

        int i = _i;
        int len = _bytes.Length;
        while (i < len && IsWhitespace(_bytes[i]))
            i++;

        if (len - i < 8 || !_bytes.Slice(i, 8).SequenceEqual("</Entry>"u8))
            return false;

        if (!NameMatchesTop("Entry"u8))
            return false;

        PopName();
        _scopeDepth--;
        _i = i + 8;
        HasAttributes = false;
        HasNamespacePrefix = false;
        return true;
    }

    /// <summary>
    /// Validates the attribute region of a dictionary <c>&lt;Entry&gt;</c> element (rejecting <c>xsi:nil</c>,
    /// enforcing <paramref name="disallowUnmapped"/> for unknown attributes) and decodes the required unqualified
    /// <c>key</c> attribute value.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadDictionaryEntryKey([NotNullWhen(true)] out string? key, bool disallowUnmapped = false)
    {
        key = null;
        if (StructuralError || !HasAttributes)
            return false;

        int i = _attrStart;
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;
        bool foundKey = false;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) return false;
            if (name.SequenceEqual("xmlns"u8) || Utf8XmlLexical.IsPrefixedNamespaceDeclarationName(name))
                continue;
            int colon = name.IndexOf((byte)':');
            if (colon >= 0)
            {
                // xsi:nil (even xsi:nil="false") is never allowed on <Entry>, regardless of UnmappedMemberHandling.
                if (colon > 0 && prefixLookup is { } lookup &&
                    name[(colon + 1)..].SequenceEqual("nil"u8) &&
                    IsXsiPrefix(lookup, name[..colon]))
                {
                    return false;
                }
                if (disallowUnmapped)
                    return false;
                continue;
            }
            if (name.SequenceEqual("key"u8))
            {
                int valStart = SkipWhitespace(equals + 1, _attrEnd);
                if (valStart >= _attrEnd || (_bytes[valStart] != (byte)'\'' && _bytes[valStart] != (byte)'"'))
                    return false;
                byte quote = _bytes[valStart];
                int relEnd = _bytes[(valStart + 1).._attrEnd].IndexOf(quote);
                if (relEnd < 0)
                    return false;
                string decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, relEnd));
                if (StructuralError)
                    return false;
                key = decoded;
                foundKey = true;
                continue;
            }
            if (disallowUnmapped)
                return false;
        }
        return foundKey && !StructuralError;
    }
}
