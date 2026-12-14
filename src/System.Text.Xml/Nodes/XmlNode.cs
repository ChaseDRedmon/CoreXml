namespace System.Text.Xml.Nodes;

/// <summary>A node in an ordered XML subtree. The node kinds are element, text and attribute.</summary>
public abstract class XmlNode
{
    private protected XmlNode() { }

    /// <summary>Writes the node in the current writer context using normal XML escaping.</summary>
    public abstract void WriteTo(CoreXmlWriter writer);

    private protected static void ValidateName(string localName, string namespaceUri, string prefix, bool attribute)
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(prefix);
        // A Fourth Edition writer still checks its narrower name grammar on output.
        if (!Internal.XmlNameCharacters.IsNCName(localName, fourthEdition: false) ||
            (prefix.Length != 0 && !Internal.XmlNameCharacters.IsNCName(prefix, fourthEdition: false)))
            ThrowHelper.ThrowArgumentException("Expected XML local names without colons.");
        if (Utf8XmlNamespaceScope.InvalidBinding(prefix, namespaceUri) ||
            (attribute && prefix.Length == 0 &&
                (namespaceUri.Length != 0 || string.Equals(localName, "xmlns", StringComparison.Ordinal))))
            ThrowHelper.ThrowArgumentException("Invalid XML name binding. A qualified attribute requires an explicit prefix.");
        Utf8XmlWriter.ValidateCharacters(namespaceUri);
    }
}

/// <summary>An immutable text value. Insert text and elements in their desired order.</summary>
public sealed class XmlTextNode : XmlNode
{
    /// <summary>Creates an XML text node from unescaped character data.</summary>
    public XmlTextNode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Utf8XmlWriter.ValidateCharacters(value);
        Value = value;
    }

    /// <summary>The unescaped text.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteString(Value);
    }
}

/// <summary>An immutable named attribute. Use SetAttribute on the containing element to replace it.</summary>
public sealed class XmlAttributeNode : XmlNode
{
    // All attribute wildcards captured from the same element share this
    // operation-budgeted dictionary. Ordinary constructed attributes have none.
    internal Dictionary<string, string>? Bindings { get; init; }

    /// <summary>Creates an attribute. Supply a prefix for a nonempty namespace; declarations are managed separately.</summary>
    public XmlAttributeNode(string localName, string value, string namespaceUri = "", string prefix = "")
    {
        ValidateName(localName, namespaceUri, prefix, attribute: true);
        ArgumentNullException.ThrowIfNull(value);
        Utf8XmlWriter.ValidateCharacters(value);
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Prefix = prefix;
        Value = value;
    }

    /// <summary>The local name without its prefix.</summary>
    public string LocalName { get; }
    /// <summary>The expanded name's namespace, empty for unqualified attributes.</summary>
    public string NamespaceUri { get; }
    /// <summary>The attribute prefix, empty for an unqualified attribute.</summary>
    public string Prefix { get; }
    /// <summary>The unescaped value.</summary>
    public string Value { get; }

    /// <summary>Writes the attribute to an open start tag.</summary>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteAttributeString(Prefix, LocalName, NamespaceUri, Value);
    }
}
