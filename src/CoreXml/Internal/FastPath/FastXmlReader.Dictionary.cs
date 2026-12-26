using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace CoreXml.Internal;

public ref partial struct FastXmlReader
{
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
                    name.Slice(colon + 1).SequenceEqual("nil"u8) &&
                    IsXsiPrefix(lookup, name.Slice(0, colon)))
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
                int valEnd = IndexOf(quote, valStart + 1);
                if (valEnd < 0 || valEnd > _attrEnd)
                    return false;
                string decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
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
