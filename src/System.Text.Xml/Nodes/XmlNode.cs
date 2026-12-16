namespace System.Text.Xml.Nodes;

/// <summary>
/// A child node in an ordered XML subtree. Concrete node kinds are
/// <see cref="XmlElementNode"/>, <see cref="XmlTextNode"/>, <see cref="XmlCDataNode"/>,
/// <see cref="XmlCommentNode"/>, and <see cref="XmlProcessingInstructionNode"/>.
/// </summary>
public abstract class XmlNode
{
    private protected XmlNode() { }

    /// <summary>Writes the node in the current writer context using normal XML escaping.</summary>
    public abstract void WriteTo(CoreXmlWriter writer);

    /// <summary>Writes the node to a low-level <see cref="Utf8XmlWriter"/>.</summary>
    public abstract void WriteTo(Utf8XmlWriter writer);

    internal static void ValidateName(string localName, string namespaceUri, string prefix, bool attribute)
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

    internal static void ValidateLexicalLiteral(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        Utf8XmlWriter.ValidateCharacters(value);
        if (value.Contains('\r', StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("Literal lexical data cannot contain carriage return (CR).", paramName);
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

    internal XmlTextNode(string value, bool trusted) => Value = value;

    /// <summary>The unescaped text.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteString(Value);
    }

    /// <inheritdoc/>
    public override void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Text(Value);
    }
}

/// <summary>An immutable CDATA section node.</summary>
public sealed class XmlCDataNode : XmlNode
{
    /// <summary>Creates an XML CDATA section node.</summary>
    public XmlCDataNode(string value)
    {
        ValidateLexicalLiteral(value, nameof(value));
        if (value.Contains("]]>", StringComparison.Ordinal))
            ThrowHelper.ThrowArgumentException("CDATA cannot contain ']]>'.", nameof(value));
        Value = value;
    }

    internal XmlCDataNode(string value, bool trusted) => Value = value;

    /// <summary>The literal CDATA content.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteCData(Value);
    }

    /// <inheritdoc/>
    public override void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.CData(Value);
    }
}

/// <summary>An immutable XML comment node.</summary>
public sealed class XmlCommentNode : XmlNode
{
    /// <summary>Creates an XML comment node.</summary>
    public XmlCommentNode(string value)
    {
        ValidateLexicalLiteral(value, nameof(value));
        if (value.Contains("--", StringComparison.Ordinal) || (value.Length > 0 && value[^1] == '-'))
            ThrowHelper.ThrowArgumentException("XML comments cannot contain '--' or end with '-'.", nameof(value));
        Value = value;
    }

    internal XmlCommentNode(string value, bool trusted) => Value = value;

    /// <summary>The comment text.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteComment(Value);
    }

    /// <inheritdoc/>
    public override void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Comment(Value);
    }
}

/// <summary>An immutable XML processing instruction node.</summary>
public sealed class XmlProcessingInstructionNode : XmlNode
{
    /// <summary>Creates an XML processing instruction node.</summary>
    public XmlProcessingInstructionNode(string target, string data = "")
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Internal.XmlNameCharacters.IsNCName(target, fourthEdition: false))
            ThrowHelper.ThrowArgumentException("Expected an XML processing instruction target without colons.", nameof(target));
        if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
            ThrowHelper.ThrowArgumentException("The processing instruction target 'xml' is reserved.", nameof(target));
        ValidateLexicalLiteral(data, nameof(data));
        if (data.Contains("?>", StringComparison.Ordinal) ||
            (data.Length != 0 && data[0] is ' ' or '\t' or '\n' or '\r'))
            ThrowHelper.ThrowArgumentException("Processing instruction data cannot contain '?>' or start with XML whitespace.", nameof(data));
        Target = target;
        Data = data;
    }

    internal XmlProcessingInstructionNode(string target, string data, bool trusted)
    {
        Target = target;
        Data = data;
    }

    /// <summary>The processing instruction target name.</summary>
    public string Target { get; }

    /// <summary>The processing instruction data.</summary>
    public string Data { get; }

    /// <inheritdoc/>
    public override void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteProcessingInstruction(Target, Data);
    }

    /// <inheritdoc/>
    public override void WriteTo(Utf8XmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.ProcessingInstruction(Target, Data);
    }
}

/// <summary>An immutable named attribute. Use <see cref="XmlElementNode.SetAttribute"/> on the containing element to add or replace it.</summary>
public sealed class XmlAttributeNode
{
    // Prefixed namespace bindings referenced as QName tokens in this attribute's value (if any).
    // Ordinary constructed attributes have none.
    internal Dictionary<string, string>? Bindings { get; init; }

    /// <summary>Creates an attribute. Supply a prefix for a nonempty namespace; declarations are managed separately.</summary>
    public XmlAttributeNode(string localName, string value, string namespaceUri = "", string prefix = "")
    {
        XmlNode.ValidateName(localName, namespaceUri, prefix, attribute: true);
        ArgumentNullException.ThrowIfNull(value);
        Utf8XmlWriter.ValidateCharacters(value);
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Prefix = prefix;
        Value = value;
    }

    internal XmlAttributeNode(string localName, string value, string namespaceUri, string prefix, bool trusted)
    {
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
    public void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteAttributeString(Prefix, LocalName, NamespaceUri, Value);
    }
}
