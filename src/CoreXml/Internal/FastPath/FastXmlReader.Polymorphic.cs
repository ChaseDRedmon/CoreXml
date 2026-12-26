using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

public ref partial struct FastXmlReader
{
    /// <summary>Returns the resolved namespace URI of the current opening tag (or <see langword="null"/> for the empty namespace).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly string? CurrentElementNamespaceUri()
    {
        if (!HasNamespacePrefix)
            return NamespaceUri;
        if (_lastNameLength <= 0 || _lastNameStart + _lastNameLength > _bytes.Length)
            return null;
        return TryResolvePrefixedTagCore(_bytes.Slice(_lastNameStart, _lastNameLength), out _, out string? ns) ? ns : null;
    }

    /// <summary>Returns <see langword="true"/> when <c>xsi:type</c> on the current opening tag was already consumed by a union discriminator.</summary>
    internal readonly bool IsConsumedXsiTypeAtCurrentDepth =>
        _consumedDiscriminatorDepth == _scopeDepth && _consumedDiscriminatorMode == FastDiscriminatorMode.XsiType;

    /// <summary>Marks the current opening tag's discriminator attribute as consumed so <see cref="XmlUnmappedMemberHandling.Disallow"/> accepts it without leaking to children or siblings.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MarkConsumedDiscriminator(FastDiscriminatorMode mode, byte[]? localUtf8 = null, string? namespaceUri = null)
    {
        _consumedDiscriminatorDepth = _scopeDepth;
        _consumedDiscriminatorMode = mode;
        _consumedDiscriminatorLocalUtf8 = localUtf8;
        _consumedDiscriminatorNamespace = namespaceUri;
    }

    private readonly bool IsConsumedPrefixedDiscriminator(
        ReadOnlySpan<byte> prefix,
        ReadOnlySpan<byte> local,
        Dictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>>? xsiPrefixLookup)
    {
        if (_consumedDiscriminatorMode == FastDiscriminatorMode.XsiType)
        {
            return _activeXsiCount > 0 &&
                   xsiPrefixLookup is { } lookup &&
                   local.SequenceEqual("type"u8) &&
                   IsXsiPrefix(lookup, prefix);
        }
        if (_consumedDiscriminatorMode == FastDiscriminatorMode.None)
        {
            return local.SequenceEqual("type"u8) &&
                   TryLookupPrefix(prefix, out string? uri) &&
                   string.Equals(uri, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal);
        }
        if (_consumedDiscriminatorMode == FastDiscriminatorMode.Custom &&
            !string.IsNullOrEmpty(_consumedDiscriminatorNamespace) &&
            _consumedDiscriminatorLocalUtf8 is { } discLocal &&
            local.SequenceEqual(discLocal))
        {
            return TryLookupPrefix(prefix, out string? uri) &&
                   string.Equals(uri, _consumedDiscriminatorNamespace, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>Returns <see langword="true"/> when the current opening tag carries an <c>xsi:type</c> attribute (matching any prefix bound to XMLSchema-instance).</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool HasXsiTypeAttribute()
    {
        if (StructuralError || !HasAttributes || _activeXsiCount == 0 || _xsiPrefixMap is null)
            return false;
        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) continue;
            if (name.Length > 5 &&
                name.Slice(name.Length - 5).SequenceEqual(":type"u8) &&
                IsXsiPrefix(prefixLookup, name.Slice(0, name.Length - 5)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when a nil element carries any discriminator attribute forbidden by the active
    /// polymorphism configuration (configured discriminator or alternative <c>xsi:type</c> / <c>stx:type</c>).
    /// </summary>
    internal readonly bool HasForbiddenNilDiscriminator(bool isPolymorphicRoot) =>
        HasForbiddenNilDiscriminator(
            DiscriminatorMode == FastDiscriminatorMode.XsiType,
            DiscriminatorMode == FastDiscriminatorMode.Custom ? DiscriminatorLocalUtf8 : default,
            DiscriminatorMode == FastDiscriminatorMode.Custom ? DiscriminatorNamespace : null,
            isPolymorphicRoot);

    /// <summary>
    /// Returns <see langword="true"/> when a nil element carries any discriminator attribute forbidden by the supplied
    /// polymorphism configuration (configured discriminator or alternative <c>xsi:type</c> / <c>stx:type</c>).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool HasForbiddenNilDiscriminator(
        bool useXsiType,
        ReadOnlySpan<byte> customLocalNameUtf8,
        string? customNamespaceUri,
        bool isPolymorphicRoot)
    {
        if (StructuralError)
            return true;
        if (!HasAttributes)
            return false;
        bool isCustom = !useXsiType && !customLocalNameUtf8.IsEmpty;
        if (!useXsiType && !isCustom && !isPolymorphicRoot)
            return false;

        int i = _attrStart;
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;
        bool checkXsiType = useXsiType || isCustom;
        bool checkStxType = (!useXsiType && !isCustom && isPolymorphicRoot) || isCustom;
        bool checkCustomUnqualified = isCustom && string.IsNullOrEmpty(customNamespaceUri);
        bool checkCustomPrefixed = isCustom && !string.IsNullOrEmpty(customNamespaceUri);

        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0 || Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;
            int colon = name.IndexOf((byte)':');
            if (colon < 0)
            {
                if (checkCustomUnqualified && name.SequenceEqual(customLocalNameUtf8))
                    return true;
                continue;
            }
            if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                if (checkXsiType && prefixLookup is { } lookup && loc.SequenceEqual("type"u8) && IsXsiPrefix(lookup, pfx))
                    return true;
                if (checkStxType && loc.SequenceEqual("type"u8) &&
                    TryLookupPrefix(pfx, out string? stxUri) &&
                    string.Equals(stxUri, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal))
                    return true;
                if (checkCustomPrefixed && loc.SequenceEqual(customLocalNameUtf8) &&
                    TryLookupPrefix(pfx, out string? customUri) &&
                    string.Equals(customUri, customNamespaceUri, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the current opening tag carries any non-namespace attribute other than
    /// the allowed <c>xsi:nil</c>, <c>xsi:type</c>, or custom/default discriminator attribute.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool HasOtherAttributes(
        bool allowXsiNil,
        bool allowXsiType,
        ReadOnlySpan<byte> allowedCustomLocalUtf8,
        string? allowedCustomNamespaceUri)
    {
        if (StructuralError)
            return true;
        if (!HasAttributes)
            return false;

        int i = _attrStart;
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;
        bool allowCustomUnqualified = !allowedCustomLocalUtf8.IsEmpty && string.IsNullOrEmpty(allowedCustomNamespaceUri);
        bool allowCustomPrefixed = !allowedCustomLocalUtf8.IsEmpty && !string.IsNullOrEmpty(allowedCustomNamespaceUri);

        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) return true;
            if (Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;

            int colon = name.IndexOf((byte)':');
            if (colon < 0)
            {
                if (allowCustomUnqualified && name.SequenceEqual(allowedCustomLocalUtf8))
                    continue;
                return true;
            }
            if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                if ((allowXsiNil || allowXsiType) && prefixLookup is { } lookup && IsXsiPrefix(lookup, pfx))
                {
                    if (allowXsiNil && loc.SequenceEqual("nil"u8))
                        continue;
                    if (allowXsiType && loc.SequenceEqual("type"u8))
                        continue;
                }
                if (allowCustomPrefixed && loc.SequenceEqual(allowedCustomLocalUtf8) &&
                    TryLookupPrefix(pfx, out string? customUri) &&
                    string.Equals(customUri, allowedCustomNamespaceUri, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the current opening tag carries any non-namespace attribute not matched
    /// by <paramref name="allowedUnqualifiedNames"/>, optional <c>xml:lang</c>, or the consumed polymorphic discriminator.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public readonly bool HasUnmappedAttributes(
        ReadOnlySpan<string> allowedUnqualifiedNames,
        bool ignoreCase,
        bool allowXmlLang,
        bool allowXsiType,
        ReadOnlySpan<byte> allowedCustomLocalUtf8,
        string? allowedCustomNamespaceUri)
    {
        if (StructuralError)
            return true;
        if (!HasAttributes)
            return false;

        int i = _attrStart;
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;
        bool allowCustomUnqualified = !allowedCustomLocalUtf8.IsEmpty && string.IsNullOrEmpty(allowedCustomNamespaceUri);
        bool allowCustomPrefixed = !allowedCustomLocalUtf8.IsEmpty && !string.IsNullOrEmpty(allowedCustomNamespaceUri);

        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) return true;
            if (Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;

            int colon = name.IndexOf((byte)':');
            if (colon < 0)
            {
                if (allowCustomUnqualified && name.SequenceEqual(allowedCustomLocalUtf8))
                    continue;
                bool matched = false;
                for (int a = 0; a < allowedUnqualifiedNames.Length; a++)
                {
                    if (ignoreCase ? IsNameIgnoreCase(name, allowedUnqualifiedNames[a]) : IsName(name, allowedUnqualifiedNames[a]))
                    {
                        matched = true;
                        break;
                    }
                }
                if (matched)
                    continue;
                return true;
            }
            if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                if (allowXmlLang && pfx.SequenceEqual("xml"u8) && loc.SequenceEqual("lang"u8))
                    continue;
                if (allowXsiType && prefixLookup is { } lookup && loc.SequenceEqual("type"u8) && IsXsiPrefix(lookup, pfx))
                    continue;
                if (allowCustomPrefixed && loc.SequenceEqual(allowedCustomLocalUtf8) &&
                    TryLookupPrefix(pfx, out string? customUri) &&
                    string.Equals(customUri, allowedCustomNamespaceUri, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// Reads and validates an <c>xsi:type</c> discriminator attribute on the current opening tag in a single UTF-8 pass.
    /// Splits optional <c>prefix:localName</c>, validates Fourth Edition NCNames, resolves <c>prefix</c> against the
    /// active namespace table before <c>PopNamespace()</c>, and sets <see cref="StructuralError"/> on malformed,
    /// duplicate, or undeclared-prefix values.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadXsiTypeDiscriminator(out bool found, out string? localName, out string? namespaceUri)
    {
        found = false;
        localName = null;
        namespaceUri = null;
        if (StructuralError)
            return false;
        if (!HasAttributes || _activeXsiCount == 0 || _xsiPrefixMap is null)
            return true;

        int i = _attrStart;
        var prefixLookup = _xsiPrefixMap.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0) continue;
            if (name.Length > 5 &&
                name.Slice(name.Length - 5).SequenceEqual(":type"u8) &&
                IsXsiPrefix(prefixLookup, name.Slice(0, name.Length - 5)))
            {
                if (found)
                {
                    StructuralError = true;
                    return false;
                }
                int valStart = SkipWhitespace(equals + 1, _attrEnd);
                if (valStart >= _attrEnd || (_bytes[valStart] != (byte)'\'' && _bytes[valStart] != (byte)'"'))
                {
                    StructuralError = true;
                    return false;
                }
                byte quote = _bytes[valStart];
                int valEnd = IndexOf(quote, valStart + 1);
                if (valEnd < 0 || valEnd > _attrEnd)
                {
                    StructuralError = true;
                    return false;
                }
                string decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                if (StructuralError || decoded.Length == 0)
                {
                    StructuralError = true;
                    return false;
                }

                int colon = decoded.IndexOf(':', StringComparison.Ordinal);
                if (colon >= 0)
                {
                    if (colon == 0 || colon == decoded.Length - 1)
                    {
                        StructuralError = true;
                        return false;
                    }
                    ReadOnlySpan<char> pfxSpan = decoded.AsSpan(0, colon);
                    ReadOnlySpan<char> locSpan = decoded.AsSpan(colon + 1);
                    if (!XmlName.IsValidNCName(pfxSpan, Xml10Edition.Fourth) ||
                        !XmlName.IsValidNCName(locSpan, Xml10Edition.Fourth) ||
                        !TryLookupNamespacePrefixChars(pfxSpan, out string? resolvedNs))
                    {
                        StructuralError = true;
                        return false;
                    }
                    localName = locSpan.ToString();
                    namespaceUri = resolvedNs;
                }
                else
                {
                    if (!XmlName.IsValidNCName(decoded.AsSpan(), Xml10Edition.Fourth))
                    {
                        StructuralError = true;
                        return false;
                    }
                    localName = decoded;
                    namespaceUri = null;
                }
                found = true;
            }
        }
        return !StructuralError;
    }

    /// <summary>
    /// Reads and validates a configured custom discriminator attribute (or the default root-only
    /// <c>{urn:system-text-xml:polymorphism:v1}type</c> attribute) on the current opening tag in a single UTF-8 pass.
    /// Rejects alternative discriminators (<c>xsi:type</c> and non-configured <c>stx:type</c>) when
    /// <paramref name="rejectAlternativeDiscriminators"/> is <see langword="true"/>, and enforces Fourth Edition NCName
    /// tokens (case-sensitive ordinal).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadCustomDiscriminator(
        ReadOnlySpan<byte> localNameUtf8,
        string namespaceUri,
        bool rejectAlternativeDiscriminators,
        out bool found,
        out string? token)
    {
        ArgumentNullException.ThrowIfNull(namespaceUri);
        found = false;
        token = null;
        if (StructuralError)
            return false;
        if (!HasAttributes)
            return true;

        bool isUnqualified = namespaceUri.Length == 0;
        bool isStxDefault = !isUnqualified &&
            localNameUtf8.SequenceEqual("type"u8) &&
            string.Equals(namespaceUri, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal);
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;

        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0 || Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;

            int colon = name.IndexOf((byte)':');
            bool matched = false;
            if (colon < 0)
            {
                matched = isUnqualified && name.SequenceEqual(localNameUtf8);
            }
            else if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                if (rejectAlternativeDiscriminators)
                {
                    if (prefixLookup is { } lookup && loc.SequenceEqual("type"u8) && IsXsiPrefix(lookup, pfx))
                    {
                        StructuralError = true;
                        return false;
                    }
                    if (!isStxDefault && loc.SequenceEqual("type"u8) &&
                        TryLookupPrefix(pfx, out string? altUri) &&
                        string.Equals(altUri, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal))
                    {
                        StructuralError = true;
                        return false;
                    }
                }
                if (!isUnqualified && loc.SequenceEqual(localNameUtf8) &&
                    TryLookupPrefix(pfx, out string? attrUri) &&
                    string.Equals(attrUri, namespaceUri, StringComparison.Ordinal))
                {
                    matched = true;
                }
            }

            if (matched)
            {
                if (found)
                {
                    StructuralError = true;
                    return false;
                }
                int valStart = SkipWhitespace(equals + 1, _attrEnd);
                if (valStart >= _attrEnd || (_bytes[valStart] != (byte)'\'' && _bytes[valStart] != (byte)'"'))
                {
                    StructuralError = true;
                    return false;
                }
                byte quote = _bytes[valStart];
                int valEnd = IndexOf(quote, valStart + 1);
                if (valEnd < 0 || valEnd > _attrEnd)
                {
                    StructuralError = true;
                    return false;
                }
                string decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                if (StructuralError || decoded.Length == 0 || !XmlName.IsValidNCName(decoded.AsSpan(), Xml10Edition.Fourth))
                {
                    StructuralError = true;
                    return false;
                }
                token = decoded;
                found = true;
            }
        }
        return !StructuralError;
    }

    /// <summary>
    /// Reads a union discriminator attribute on the current opening tag
    /// (supporting <c>xsi:type</c>, unqualified custom attributes, and prefixed namespace-qualified attributes) and marks
    /// it consumed on this element scope so <see cref="XmlUnmappedMemberHandling.Disallow"/> accepts it.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryReadUnionDiscriminatorAttribute(
        bool useXsiType,
        byte[] localNameUtf8,
        string namespaceUri,
        out string? token)
    {
        ArgumentNullException.ThrowIfNull(localNameUtf8);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        token = null;
        if (StructuralError || !HasAttributes)
            return false;

        bool isUnqualified = !useXsiType && namespaceUri.Length == 0;
        var prefixLookup = _activeXsiCount > 0 ? _xsiPrefixMap?.GetAlternateLookup<ReadOnlySpan<char>>() : null;
        if (useXsiType && prefixLookup is null)
            return false;

        bool found = false;
        int i = _attrStart;
        while (i < _attrEnd)
        {
            i = SkipWhitespace(i, _attrEnd);
            if (i >= _attrEnd) break;
            int next = NextAttributeToken(i, out ReadOnlySpan<byte> name, out int equals);
            i = next;
            if (equals < 0 || Utf8XmlLexical.IsNamespaceDeclarationName(name))
                continue;

            bool matched = false;
            int colon = name.IndexOf((byte)':');
            if (useXsiType)
            {
                if (colon > 0)
                {
                    ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                    ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                    if (loc.SequenceEqual("type"u8) && IsXsiPrefix(prefixLookup!.Value, pfx))
                        matched = true;
                }
            }
            else if (isUnqualified)
            {
                matched = colon < 0 && name.SequenceEqual(localNameUtf8);
            }
            else if (colon > 0)
            {
                ReadOnlySpan<byte> pfx = name.Slice(0, colon);
                ReadOnlySpan<byte> loc = name.Slice(colon + 1);
                if (loc.SequenceEqual(localNameUtf8) &&
                    TryLookupPrefix(pfx, out string? attrUri) &&
                    string.Equals(attrUri, namespaceUri, StringComparison.Ordinal))
                {
                    matched = true;
                }
            }

            if (matched)
            {
                if (found)
                {
                    StructuralError = true;
                    return false;
                }
                int valStart = SkipWhitespace(equals + 1, _attrEnd);
                if (valStart >= _attrEnd || (_bytes[valStart] != (byte)'\'' && _bytes[valStart] != (byte)'"'))
                {
                    StructuralError = true;
                    return false;
                }
                byte quote = _bytes[valStart];
                int valEnd = IndexOf(quote, valStart + 1);
                if (valEnd < 0 || valEnd > _attrEnd)
                {
                    StructuralError = true;
                    return false;
                }
                string decoded = DecodeAttributeValue(_bytes.Slice(valStart + 1, valEnd - valStart - 1));
                if (StructuralError || decoded.Length == 0)
                {
                    StructuralError = true;
                    return false;
                }
                token = decoded;
                found = true;
            }
        }

        if (!found || StructuralError)
            return false;

        if (useXsiType)
        {
            MarkConsumedDiscriminator(FastDiscriminatorMode.XsiType);
        }
        else if (string.Equals(namespaceUri, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal) &&
                 localNameUtf8.SequenceEqual("type"u8))
        {
            MarkConsumedDiscriminator(FastDiscriminatorMode.None);
        }
        else
        {
            MarkConsumedDiscriminator(FastDiscriminatorMode.Custom, localNameUtf8, namespaceUri);
        }
        return true;
    }
}
