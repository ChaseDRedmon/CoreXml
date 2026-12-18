// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

namespace System.Text.Xml.Internal.Reader;

// Intentional ABI migration: owned primitives replace framework reader/line/resolver types.
// Generic QName results are XmlExpandedName (or vectors), not framework QName shapes.
internal sealed partial class StandardXmlReader : global::System.Text.Xml.CoreXmlReader
{
    private Node? _attributeValueNode;
    private string? _chunkedRemainder;
    private int _valueOffset;
    private int _attributePartIndex = -1;

    public override CoreXmlNodeType NodeType => _attributeValueNode?.Type ?? (_attributeIndex >= 0 ? CoreXmlNodeType.Attribute : _node.Type);
    public override string Name => _attributeValueNode?.Name ?? (_attributeIndex >= 0 ? CurrentAttribute.Name : _node.Name);
    public override string LocalName => _attributeValueNode?.LocalName ?? (_attributeIndex >= 0 ? CurrentAttribute.LocalName : _node.LocalName);
    public override string Prefix => _attributeValueNode?.Prefix ?? (_attributeIndex >= 0 ? CurrentAttribute.Prefix : _node.Prefix);
    public override string NamespaceURI => _attributeValueNode?.NamespaceUri ?? (_attributeIndex >= 0 ? CurrentAttribute.NamespaceUri : _node.NamespaceUri);
    private string CurrentValue => _chunkedRemainder ?? _attributeValueNode?.Value ?? (_attributeIndex >= 0 ? CurrentAttribute.Value : _node.Value);
    public override string Value
    {
        get
        {
            CheckCompleteAttributeValue();
            if (_chunkedRemainder is not null && _valueOffset == 0) return _chunkedRemainder;
            string value = CurrentValue;
            if (_valueOffset == 0) return value;
            if (_namespaceLookupPending) GuardNavigation();
            value = value[_valueOffset..];
            if (_attributeValueNode is not null) _attributeValueNode = _attributeValueNode with { Value = value };
            else if (_attributeIndex >= 0) _chunkedRemainder = value;
            else if (ReferenceEquals(_node, _transientNode)) _node.Value = value;
            else _node = _node with { Value = value };
            _valueOffset = 0;
            return value;
        }
    }

    // Incomplete attributes have navigable segments, never a complete flattened value.
    // This observation refusal is nonterminal: callers can still inspect those segments.
    internal void CheckCompleteAttributeValue()
    {
        if (EventObservation && _attributeIndex >= 0 && _attributeValueNode is null)
            _ = CompleteAttributeValue(CurrentAttribute);
    }

    private string CompleteAttributeValue(AttributeNode attribute)
    {
        if (EventObservation && attribute.ValueParts is not null)
            ThrowHelper.ThrowNotSupportedException("An attribute containing unresolved references has no complete value; use ReadAttributeValue.");
        return attribute.Value;
    }

    internal void CheckTypedContentConversion()
    {
        if (_namespaceLookupPending) GuardNavigation();
    }

    // Preserve the raw resolver fence without imposing the public facade's event policy.
    protected override void CheckReaderOperation() => CheckTypedContentConversion();
    protected override void CheckCompositeOperation() => GuardNavigation();

    protected override object ConvertGenericContent(string value, Type returnType,
        ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement)
    {
        CheckTypedContentConversion();
        if (returnType == typeof(XmlExpandedName) || returnType == typeof(XmlExpandedName[]))
            return ParseQNameContent(value, returnType, namespaceResolver, emptyElement);
        return base.ConvertGenericContent(value, returnType, namespaceResolver, emptyElement);
    }

    // Both owned raw helpers and the guarded facade use this lexical conversion.
    // Collection, conversion-error wrapping and element-scope timing belong to the caller.
    internal object ParseQNameContent(string value, Type returnType, ICoreXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        CheckTypedContentConversion();
        if (returnType == typeof(XmlExpandedName))
        {
            // Empty element conversion occurs after leaving its scope, without wrapping.
            if (emptyElement)
                ThrowHelper.ThrowFormatException("The empty string '' is not a valid name.");
            return ParseQName(value.AsSpan().Trim(" \t\r\n"), value, namespaceResolver);
        }

        // XML S only, not Unicode whitespace; individual tokens must not be trimmed.
        ReadOnlySpan<char> text = value;
        var names = new XmlExpandedName[ReaderContentConversion.CountListItems(text)];
        for (int i = 0; i < names.Length; i++)
            names[i] = ParseQName(ReaderContentConversion.NextListItem(ref text), value, namespaceResolver);
        return names;
    }

    private XmlExpandedName ParseQName(ReadOnlySpan<char> name, string value, ICoreXmlNamespaceResolver? namespaceResolver)
    {
        int colon = name.IndexOf(':');
        ReadOnlySpan<char> prefixSpan = colon < 0 ? ReadOnlySpan<char>.Empty : name[..colon];
        ReadOnlySpan<char> localSpan = name[(colon + 1)..];
        // IsNCName also rejects extra colons and malformed surrogate pairs.
        if (!XmlNameCharacters.IsNCName(localSpan, _input.FourthEdition) ||
            (colon >= 0 && !XmlNameCharacters.IsNCName(prefixSpan, _input.FourthEdition)))
            ThrowHelper.ThrowFormatException("The content is not a valid XML qualified name.");

        string? ns;
        if (namespaceResolver is null || ReferenceEquals(namespaceResolver, this))
            ns = LookupNamespace(prefixSpan);
        else
        {
            string prefix = colon < 0 ? string.Empty : prefixSpan.ToString();
            // Fence only caller code, not owned content collection (which navigates).
            _namespaceLookupFailure = null;
            _namespaceLookupPending = true;
            try
            {
                ns = namespaceResolver.LookupNamespace(prefix);
            }
            catch (Exception) when (_namespaceLookupFailure is not null)
            {
                // Prefer the original navigation failure to a resolver's replacement.
                throw _namespaceLookupFailure;
            }
            finally { _namespaceLookupPending = false; }
            // A resolver that swallowed the failure cannot publish a successful result.
            if (_namespaceLookupFailure is { } failure) throw failure;
        }
        if (ns is null || (!prefixSpan.IsEmpty && ns.Length == 0))
            ThrowHelper.ThrowInvalidCastException("The QName has no namespace binding in the supplied context.");
        string localName = colon < 0 && name.Length == value.Length ? value : localSpan.ToString();
        return new XmlExpandedName(localName, ns);
    }

    public override bool CanReadValueChunk => true;
    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        GuardNavigation();
        if (!HasValue) ThrowHelper.ThrowInvalidOperationException("The current node has no value to read in chunks.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (ReadState != CoreXmlReadState.Interactive) return 0;
        CheckCompleteAttributeValue();
        // ponytail: values are already materialized; incremental token scanning is needed to reduce peak memory.
        string value = CurrentValue;
        int read = Math.Min(count, value.Length - _valueOffset);
        if (read > 0 && char.IsHighSurrogate(value[_valueOffset + read - 1]))
        {
            read--;
            if (read == 0)
            {
                var error = new ParserFailure(ParserErrorCode.ValueChunkCapacity,
                    "Not enough space for a surrogate pair.", CurrentLocation);
                FaultReader();
                throw error;
            }
        }
        if (read > 0) value.AsSpan(_valueOffset, read).CopyTo(buffer.AsSpan(index, read));
        _valueOffset += read;
        return read;
    }
    public override int Depth => _attributeValueNode?.Depth ?? (_attributeIndex >= 0 ? _node.Depth + 1 : _node.Depth);
    public override string BaseURI => CurrentLocation.BaseUri ?? string.Empty;
    public override int AttributeCount => _node.Attributes.Count;
    public override bool HasValue => NodeType is CoreXmlNodeType.Attribute or CoreXmlNodeType.Text or CoreXmlNodeType.CDATA
        or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction or CoreXmlNodeType.XmlDeclaration
        or CoreXmlNodeType.DocumentType or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace;
    public override bool IsEmptyElement => NodeType == CoreXmlNodeType.Element && _node.Empty;
    public override bool EOF => _state == CoreXmlReadState.EndOfFile;
    public override CoreXmlReadState ReadState => _input.State == ParserInputState.Error && _state != CoreXmlReadState.Closed ? CoreXmlReadState.Error : _state;
    public override CoreXmlNameTable NameTable => _nameTable;
    public override bool CanResolveEntity => false;
    public override string XmlLang => _elements.Count == 0 ? string.Empty : _elements.Peek().Lang;
    public override CoreXmlSpace XmlSpace => _elements.Count == 0 ? CoreXmlSpace.None : _elements.Peek().Space;
    public override bool IsDefault => !_attributeValue && _attributeIndex >= 0 && CurrentAttribute.Default;
    public override char QuoteChar => !_attributeValue && _attributeIndex >= 0 ? CurrentAttribute.Quote : '"';

    public override string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
        {
            var attribute = _node.Attributes[i];
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal)) return CompleteAttributeValue(attribute);
        }
        return null;
    }

    public override string? GetAttribute(string name, string? namespaceURI)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
        {
            var attribute = _node.Attributes[i];
            if (string.Equals(attribute.LocalName, name, StringComparison.Ordinal) && string.Equals(attribute.NamespaceUri, namespaceURI ?? string.Empty, StringComparison.Ordinal)) return CompleteAttributeValue(attribute);
        }
        return null;
    }

    public override string GetAttribute(int i)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(i, _node.Attributes.Count);
        return CompleteAttributeValue(_node.Attributes[i]);
    }

    public override bool MoveToAttribute(string name)
    {
        GuardNavigation();
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
            if (string.Equals(_node.Attributes[i].Name, name, StringComparison.Ordinal)) { SelectAttribute(i); return true; }
        return false;
    }

    public override bool MoveToAttribute(string name, string? ns)
    {
        GuardNavigation();
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
            if (string.Equals(_node.Attributes[i].LocalName, name, StringComparison.Ordinal) && string.Equals(_node.Attributes[i].NamespaceUri, ns ?? string.Empty, StringComparison.Ordinal)) { SelectAttribute(i); return true; }
        return false;
    }

    public override void MoveToAttribute(int i)
    {
        GuardNavigation();
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(i, _node.Attributes.Count);
        SelectAttribute(i);
    }

    public override bool MoveToFirstAttribute()
    {
        GuardNavigation();
        if (_node.Attributes.Count == 0) return false;
        SelectAttribute(0);
        return true;
    }

    public override bool MoveToNextAttribute()
    {
        GuardNavigation();
        int next = _attributeIndex + 1;
        if (next >= _node.Attributes.Count) return false;
        SelectAttribute(next);
        return true;
    }

    public override bool MoveToElement()
    {
        GuardNavigation();
        if (_attributeIndex < 0 && !_attributeValue) return false;
        _attributeIndex = -1;
        _attributeValue = false;
        _attributeValueNode = null;
        _chunkedRemainder = null;
        _attributePartIndex = -1;
        _valueOffset = 0;
        return true;
    }

    public override bool ReadAttributeValue()
    {
        GuardNavigation();
        if (_attributeIndex < 0) return false;
        var attribute = CurrentAttribute;
        if (attribute.ValueParts is { } parts)
        {
            int next = _attributePartIndex + 1;
            if (next >= parts.Count) return false;
            var part = parts[next];
            _attributeValueNode = part.Reference is { } reference ? ReferenceNode(reference, _node.Depth + 2)
                : new Node(CoreXmlNodeType.Text, Value: part.Value, Depth: _node.Depth + 2, Location: attribute.Location);
            _attributePartIndex = next;
        }
        else
        {
            if (_attributeValue) return false;
            _attributeValueNode = new Node(CoreXmlNodeType.Text, Value: attribute.Value, Depth: _node.Depth + 2, Location: attribute.Location);
        }
        // Navigation restarts immutable segments, even when Value trimmed the materialized remainder.
        _chunkedRemainder = null;
        _valueOffset = 0;
        _attributeValue = true;
        return true;
    }

    public override string? LookupNamespace(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.Equals(prefix, "xml", StringComparison.Ordinal)) return "http://www.w3.org/XML/1998/namespace";
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal)) return "http://www.w3.org/2000/xmlns/";
        string? uri = Namespaces.LookupNamespace(prefix);
        return _input.Xml11 && prefix.Length != 0 && uri == "" ? null : uri;
    }

    internal override string? LookupNamespace(ReadOnlySpan<char> prefix)
    {
        if (prefix is "xml") return "http://www.w3.org/XML/1998/namespace";
        if (prefix is "xmlns") return "http://www.w3.org/2000/xmlns/";
        string? uri = Namespaces.LookupNamespace(prefix);
        return _input.Xml11 && !prefix.IsEmpty && uri == "" ? null : uri;
    }

    public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope)
    {
        var namespaces = Namespaces.GetNamespacesInScope(scope);
        if (_input.Xml11 && namespaces.Count > 0)
        {
            List<string>? toRemove = null;
            foreach (KeyValuePair<string, string> binding in namespaces)
            {
                if (binding.Key.Length != 0 && binding.Value.Length == 0)
                    (toRemove ??= new List<string>()).Add(binding.Key);
            }
            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    namespaces.Remove(toRemove[i]);
            }
        }
        return namespaces;
    }

    public override string? LookupPrefix(string namespaceName)
    {
        // Empty named context entries mask inherited bindings but do not bind a prefix.
        if (_input.Xml11 && namespaceName == "")
            return Namespaces.LookupNamespace("") == "" ? "" : null;
        return Namespaces.LookupPrefix(namespaceName);
    }

    public override void ResolveEntity()
    {
        GuardNavigation();
        ThrowHelper.ThrowInvalidOperationException("Entity resolution is unsupported by this reader.");
    }

    public override bool HasLineInfo() => CurrentLocation.Line > 0;
    public override int LineNumber => CurrentLocation.Line;
    public override int LinePosition => CurrentLocation.Column;

    internal bool CurrentAttributeHasValueParts => _attributeIndex >= 0 && CurrentAttribute.ValueParts is not null;
    private AttributeNode CurrentAttribute => _node.Attributes[_attributeIndex];
    private SourceLocation CurrentLocation => _attributeValueNode?.Location ?? (_attributeIndex >= 0 ? CurrentAttribute.Location : _node.Location);
    private void SelectAttribute(int index)
    {
        _attributeIndex = index;
        _attributeValue = false;
        _attributeValueNode = null;
        _chunkedRemainder = null;
        _attributePartIndex = -1;
        _valueOffset = 0;
    }
}
