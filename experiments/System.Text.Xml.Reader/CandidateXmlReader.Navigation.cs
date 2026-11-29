// Portions adapted from .NET runtime. Licensed under the MIT license.
// See DOTNET-LICENSE.txt and PROVENANCE.md in this directory.

using System.Xml;

#if XML_EXPERIMENTAL_READER
namespace System.Text.Xml.Experimental.Reader;
#else
namespace System.Text.Xml.Internal.Reader;
#endif

internal sealed partial class CandidateXmlReader : global::System.Xml.XmlReader, IXmlLineInfo, IXmlNamespaceResolver
{
    private Node? _attributeValueNode;
    private int _valueOffset;
    private int _attributePartIndex = -1;

    public override XmlNodeType NodeType => _attributeValueNode?.Type ?? (_attributeIndex >= 0 ? XmlNodeType.Attribute : _node.Type);
    public override string Name => _attributeValueNode?.Name ?? (_attributeIndex >= 0 ? CurrentAttribute.Name : _node.Name);
    public override string LocalName => _attributeValueNode?.LocalName ?? (_attributeIndex >= 0 ? CurrentAttribute.LocalName : _node.LocalName);
    public override string Prefix => _attributeValueNode?.Prefix ?? (_attributeIndex >= 0 ? CurrentAttribute.Prefix : _node.Prefix);
    public override string NamespaceURI => _attributeValueNode?.NamespaceUri ?? (_attributeIndex >= 0 ? CurrentAttribute.NamespaceUri : _node.NamespaceUri);
    private string CurrentValue => _attributeValueNode?.Value ?? (_attributeIndex >= 0 ? CurrentAttribute.Value : _node.Value);
    public override string Value
    {
        get
        {
            CheckCompleteAttributeValue();
            string value = CurrentValue;
            if (_valueOffset == 0) return value;
            if (_namespaceLookupPending) GuardNavigation();
            value = value[_valueOffset..];
            if (_attributeValueNode is not null) _attributeValueNode = _attributeValueNode with { Value = value };
            else if (_attributeIndex >= 0) _node.Attributes[_attributeIndex] = CurrentAttribute with { Value = value };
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
            throw new NotSupportedException("An attribute containing unresolved references has no complete value; use ReadAttributeValue.");
        return attribute.Value;
    }

    internal void CheckTypedContentConversion()
    {
        if (_namespaceLookupPending) GuardNavigation();
    }

    public override object ReadContentAs(Type returnType, IXmlNamespaceResolver? namespaceResolver)
    {
        CheckTypedContentConversion();
        if (returnType != typeof(XmlQualifiedName) && returnType != typeof(XmlQualifiedName[]))
            return base.ReadContentAs(returnType, namespaceResolver);

        return ReadQNameContentAs(returnType, namespaceResolver,
            contentType => base.ReadContentAs(contentType, namespaceResolver));
    }

    internal object ReadQNameContentAs(Type returnType, IXmlNamespaceResolver? namespaceResolver, Func<Type, object> collectContent)
    {
        // Reject resolver reentry before even the guarded wrapper collects content.
        CheckTypedContentConversion();
        // The caller supplies inherited node checks/collection, not compound inner navigation.
        // ReadElementContentAs dispatches here before leaving the element's scope.
        object content = collectContent(returnType == typeof(XmlQualifiedName) ? typeof(string) : typeof(string[]));
        try
        {
            if (content is string value)
                return ParseQName(value, namespaceResolver, trim: true);

            return ParseQNames((string[])content, namespaceResolver);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException)
        {
            throw new XmlProcessingException($"Content cannot be converted to the type {returnType}.", error, LineNumber, LinePosition);
        }
    }

    // The normalized public wrapper supplies already collected lexical content. Raw/private
    // readers retain ReadQNameContentAs's inherited collection and exception contract.
    internal object ParseQNameContent(string value, Type returnType, IXmlNamespaceResolver? namespaceResolver, bool emptyElement = false)
    {
        CheckTypedContentConversion();
        if (returnType == typeof(XmlQualifiedName))
        {
            // Empty element conversion occurs after leaving its scope, without wrapping.
            if (emptyElement)
                throw new FormatException("The empty string '' is not a valid name.");
            return ParseQName(value, namespaceResolver, trim: true);
        }

        // XML S only, not Unicode whitespace; individual tokens must not be trimmed.
        return ParseQNames(value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries), namespaceResolver);
    }

    private XmlQualifiedName[] ParseQNames(string[] values, IXmlNamespaceResolver? namespaceResolver)
    {
        var names = new XmlQualifiedName[values.Length];
        for (int i = 0; i < values.Length; i++)
            names[i] = ParseQName(values[i], namespaceResolver);
        return names;
    }

    private XmlQualifiedName ParseQName(string value, IXmlNamespaceResolver? namespaceResolver, bool trim = false)
    {
        ReadOnlySpan<char> name = value.AsSpan();
        if (trim) name = name.Trim(" \t\r\n");
        int colon = name.IndexOf(':');
        ReadOnlySpan<char> prefixSpan = colon < 0 ? ReadOnlySpan<char>.Empty : name[..colon];
        ReadOnlySpan<char> localSpan = name[(colon + 1)..];
        // IsNCName also rejects extra colons and malformed surrogate pairs.
        if (!XmlNameCharacters.IsNCName(localSpan, _input.FourthEdition) ||
            (colon >= 0 && !XmlNameCharacters.IsNCName(prefixSpan, _input.FourthEdition)))
            throw new FormatException("The content is not a valid XML qualified name.");

        string prefix = colon < 0 ? string.Empty : prefixSpan.ToString();
        string? ns;
        if (namespaceResolver is null || ReferenceEquals(namespaceResolver, this))
            ns = LookupNamespace(prefix);
        else
        {
            // Fence only caller code, not inherited content collection (which navigates).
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
        if (ns is null || (prefix.Length != 0 && ns.Length == 0))
            throw new InvalidCastException("The QName has no namespace binding in the supplied context.");
        string localName = colon < 0 && name.Length == value.Length ? value : localSpan.ToString();
        return new XmlQualifiedName(localName, ns);
    }

    public override bool CanReadValueChunk => true;
    public override int ReadValueChunk(char[] buffer, int index, int count)
    {
        GuardNavigation();
        if (!HasValue) throw new InvalidOperationException("The current node has no value to read in chunks.");
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        if (ReadState != ReadState.Interactive) return 0;
        CheckCompleteAttributeValue();
        // ponytail: values are already materialized; incremental token scanning is needed to reduce peak memory.
        string value = CurrentValue;
        int read = Math.Min(count, value.Length - _valueOffset);
        value.AsSpan(_valueOffset, read).CopyTo(buffer.AsSpan(index, read));
        if (read > 0 && char.IsHighSurrogate(buffer[index + read - 1]))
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
        _valueOffset += read;
        return read;
    }
    public override int Depth => _attributeValueNode?.Depth ?? (_attributeIndex >= 0 ? _node.Depth + 1 : _node.Depth);
    public override string BaseURI => CurrentLocation.BaseUri ?? string.Empty;
    public override int AttributeCount => _node.Attributes.Count;
    public override bool HasValue => NodeType is XmlNodeType.Attribute or XmlNodeType.Text or XmlNodeType.CDATA
        or XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.XmlDeclaration
        or XmlNodeType.DocumentType or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace;
    public override bool IsEmptyElement => NodeType == XmlNodeType.Element && _node.Empty;
    public override bool EOF => _state == ReadState.EndOfFile;
    public override ReadState ReadState => _input.State == ParserInputState.Error && _state != ReadState.Closed ? ReadState.Error : _state;
    public override XmlNameTable NameTable => _nameTable.Abi;
    public override bool CanResolveEntity => false;
    public override string XmlLang => _elements.Count == 0 ? string.Empty : _elements.Peek().Lang;
    public override XmlSpace XmlSpace => _elements.Count == 0 ? XmlSpace.None : _elements.Peek().Space;
    public override bool IsDefault => !_attributeValue && _attributeIndex >= 0 && CurrentAttribute.Default;
    public override char QuoteChar => !_attributeValue && _attributeIndex >= 0 ? CurrentAttribute.Quote : '"';

    public override string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var attribute in _node.Attributes)
            if (attribute.Name == name) return CompleteAttributeValue(attribute);
        return null;
    }

    public override string? GetAttribute(string name, string? namespaceURI)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var attribute in _node.Attributes)
            if (attribute.LocalName == name && attribute.NamespaceUri == (namespaceURI ?? string.Empty)) return CompleteAttributeValue(attribute);
        return null;
    }

    public override string GetAttribute(int i)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        if (i >= _node.Attributes.Count) throw new ArgumentOutOfRangeException(nameof(i));
        return CompleteAttributeValue(_node.Attributes[i]);
    }

    public override bool MoveToAttribute(string name)
    {
        GuardNavigation();
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
            if (_node.Attributes[i].Name == name) { SelectAttribute(i); return true; }
        return false;
    }

    public override bool MoveToAttribute(string name, string? ns)
    {
        GuardNavigation();
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _node.Attributes.Count; i++)
            if (_node.Attributes[i].LocalName == name && _node.Attributes[i].NamespaceUri == (ns ?? string.Empty)) { SelectAttribute(i); return true; }
        return false;
    }

    public override void MoveToAttribute(int i)
    {
        GuardNavigation();
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        if (i >= _node.Attributes.Count) throw new ArgumentOutOfRangeException(nameof(i));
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
                : new Node(XmlNodeType.Text, Value: part.Value, Depth: _node.Depth + 2, Location: attribute.Location);
            _attributePartIndex = next;
        }
        else
        {
            if (_attributeValue) return false;
            _attributeValueNode = new Node(XmlNodeType.Text, Value: attribute.Value, Depth: _node.Depth + 2, Location: attribute.Location);
        }
        // Navigation restarts immutable segments, even when Value trimmed the materialized remainder.
        _valueOffset = 0;
        _attributeValue = true;
        return true;
    }

    public override string? LookupNamespace(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix == "xml") return "http://www.w3.org/XML/1998/namespace";
        if (prefix == "xmlns") return "http://www.w3.org/2000/xmlns/";
        string? uri = _namespaces.LookupNamespace(prefix);
        return _input.Xml11 && prefix.Length != 0 && uri == "" ? null : uri;
    }

    IDictionary<string, string> IXmlNamespaceResolver.GetNamespacesInScope(XmlNamespaceScope scope)
    {
        var namespaces = _namespaces.GetNamespacesInScope(scope);
        if (_input.Xml11)
            foreach (string prefix in namespaces.Where(binding => binding.Key.Length != 0 && binding.Value.Length == 0)
                .Select(binding => binding.Key).ToArray())
                namespaces.Remove(prefix);
        return namespaces;
    }

    string? IXmlNamespaceResolver.LookupPrefix(string namespaceName)
    {
        // Empty named context entries mask inherited bindings but do not bind a prefix.
        if (_input.Xml11 && namespaceName == "")
            return _namespaces.LookupNamespace("") == "" ? "" : null;
        return _namespaces.LookupPrefix(namespaceName);
    }

    public override void ResolveEntity()
    {
        GuardNavigation();
        throw new InvalidOperationException("Entity resolution is unsupported by this reader.");
    }

    public bool HasLineInfo() => CurrentLocation.Line > 0;
    public int LineNumber => CurrentLocation.Line;
    public int LinePosition => CurrentLocation.Column;

    private AttributeNode CurrentAttribute => _node.Attributes[_attributeIndex];
    private SourceLocation CurrentLocation => _attributeValueNode?.Location ?? (_attributeIndex >= 0 ? CurrentAttribute.Location : _node.Location);
    private void SelectAttribute(int index)
    {
        _attributeIndex = index;
        _attributeValue = false;
        _attributeValueNode = null;
        _attributePartIndex = -1;
        _valueOffset = 0;
    }
}
