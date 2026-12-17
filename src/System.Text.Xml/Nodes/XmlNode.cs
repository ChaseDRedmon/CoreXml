using System.Diagnostics.CodeAnalysis;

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

    /// <summary>
    /// Compares two XML node trees for structural equality (ordinal expanded names ignoring prefixes,
    /// order-independent ordinary attributes ignoring namespace declarations, coalesced adjacent text nodes,
    /// and faithful CDATA, comment, and processing instruction values).
    /// </summary>
    public static bool DeepEquals(XmlNode? left, XmlNode? right) =>
        XmlNodeEquality.DeepEquals(left, right);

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

    /// <summary>Creates an attribute from an <see cref="XmlExpandedName"/> and a typed value formatted with XSD XML scalar rules.</summary>
    public XmlAttributeNode(XmlExpandedName name, object value, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(prefix);
        string effectivePrefix = prefix.Length == 0 && string.Equals(name.Namespace, XmlNamespace.Xml.NamespaceName, StringComparison.Ordinal)
            ? "xml"
            : prefix;
        string formatted = value is string s ? s : Scalar.Format(value, value.GetType());
        XmlNode.ValidateName(name.Name, name.Namespace, effectivePrefix, attribute: true);
        Utf8XmlWriter.ValidateCharacters(formatted);
        LocalName = name.Name;
        NamespaceUri = name.Namespace;
        Prefix = effectivePrefix;
        Value = formatted;
    }

    internal XmlAttributeNode(string localName, string value, string namespaceUri, string prefix, bool trusted)
    {
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Prefix = prefix;
        Value = value;
    }

    /// <summary>Gets the attribute's expanded name (local name and namespace URI).</summary>
    public XmlExpandedName Name => new(LocalName, NamespaceUri);

    /// <summary>The local name without its prefix.</summary>
    public string LocalName { get; }
    /// <summary>The expanded name's namespace, empty for unqualified attributes.</summary>
    public string NamespaceUri { get; }
    /// <summary>The attribute prefix, empty for an unqualified attribute.</summary>
    public string Prefix { get; }
    /// <summary>The unescaped value.</summary>
    public string Value { get; }

    /// <summary>Parses <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public T GetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() =>
        Scalar.Parse<T>(Value);

    /// <summary>Attempts to parse <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public bool TryGetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        [MaybeNullWhen(false)] out T value) =>
        Scalar.TryParse(Value, out value);

    /// <summary>Writes the attribute to an open start tag.</summary>
    public void WriteTo(CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteAttributeString(Prefix, LocalName, NamespaceUri, Value);
    }

    /// <summary>Explicitly converts an attribute to its string value, or <see langword="null"/> if the attribute is <see langword="null"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    [return: NotNullIfNotNull(nameof(attribute))]
    public static explicit operator string?(XmlAttributeNode? attribute) => attribute?.Value;

    /// <summary>Explicitly parses an attribute's value as a <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool>() is provided.")]
    public static explicit operator bool(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<bool>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool?>() is provided.")]
    public static explicit operator bool?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<bool>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as an <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int>() is provided.")]
    public static explicit operator int(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<int>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int?>() is provided.")]
    public static explicit operator int?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<int>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint>() is provided.")]
    public static explicit operator uint(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<uint>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint?>() is provided.")]
    public static explicit operator uint?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<uint>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long>() is provided.")]
    public static explicit operator long(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<long>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long?>() is provided.")]
    public static explicit operator long?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<long>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong>() is provided.")]
    public static explicit operator ulong(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<ulong>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong?>() is provided.")]
    public static explicit operator ulong?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<ulong>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float>() is provided.")]
    public static explicit operator float(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<float>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float?>() is provided.")]
    public static explicit operator float?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<float>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double>() is provided.")]
    public static explicit operator double(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<double>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double?>() is provided.")]
    public static explicit operator double?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<double>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal>() is provided.")]
    public static explicit operator decimal(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<decimal>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal?>() is provided.")]
    public static explicit operator decimal?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<decimal>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime>() is provided.")]
    public static explicit operator DateTime(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<DateTime>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime?>() is provided.")]
    public static explicit operator DateTime?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<DateTime>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset>() is provided.")]
    public static explicit operator DateTimeOffset(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<DateTimeOffset>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset?>() is provided.")]
    public static explicit operator DateTimeOffset?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<DateTimeOffset>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan>() is provided.")]
    public static explicit operator TimeSpan(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<TimeSpan>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan?>() is provided.")]
    public static explicit operator TimeSpan?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<TimeSpan>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid>() is provided.")]
    public static explicit operator Guid(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<Guid>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid?>() is provided.")]
    public static explicit operator Guid?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<Guid>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly>() is provided.")]
    public static explicit operator DateOnly(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<DateOnly>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly?>() is provided.")]
    public static explicit operator DateOnly?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<DateOnly>(attribute.Value);

    /// <summary>Explicitly parses an attribute's value as a <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly>() is provided.")]
    public static explicit operator TimeOnly(XmlAttributeNode attribute) { ArgumentNullException.ThrowIfNull(attribute); return Scalar.Parse<TimeOnly>(attribute.Value); }
    /// <summary>Explicitly parses an attribute's value as a nullable <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly?>() is provided.")]
    public static explicit operator TimeOnly?(XmlAttributeNode? attribute) => attribute is null ? null : Scalar.Parse<TimeOnly>(attribute.Value);
}
