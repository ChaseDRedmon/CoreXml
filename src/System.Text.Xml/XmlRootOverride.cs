using System.Text.Xml.Serialization;

namespace System.Text.Xml;

/// <summary>
/// Per-call root element and inherited namespace overrides for <see cref="XmlSerializer"/> operations.
/// </summary>
/// <remarks>
/// Allows callers such as SOAP/WCF message formatters and envelope pipelines to override the root element's
/// local name and namespace URI, apply an inherited default namespace to unqualified element members across
/// the serialized or deserialized object graph, or emit element contents without writing the outer root tags—
/// without mutating or rebuilding <see cref="Serialization.Metadata.XmlTypeInfo"/> graphs.
/// </remarks>
public readonly record struct XmlRootOverride
{
    /// <summary>
    /// Initializes a new <see cref="XmlRootOverride"/>.
    /// </summary>
    /// <param name="rootName">
    /// Optional override for the root element's local name. When <see langword="null"/>, the type's default
    /// root local name is used. When non-<see langword="null"/>, must be a valid XML NCName for the active XML edition.
    /// </param>
    /// <param name="rootNamespace">
    /// Optional override for the root element's namespace URI. When <see langword="null"/>, the type's default
    /// root namespace URI is used; pass <see cref="string.Empty"/> to force the empty (unqualified) namespace.
    /// </param>
    /// <param name="defaultElementNamespace">
    /// Optional inherited default namespace URI applied to unqualified element members throughout the object
    /// graph (leaving unqualified attributes, text members, and explicitly qualified element members unchanged).
    /// </param>
    /// <param name="omitRootElement">
    /// When <see langword="true"/> on <see cref="CoreXmlWriter"/> serialization, writes only the root element's
    /// attributes, <c>xsi:nil</c>, and child/text content into the caller's already-open element without writing
    /// the outer start or end tags. Not valid for deserialization or string serialization.
    /// </param>
    /// <param name="namespaces">
    /// Optional per-call namespace prefix mappings hoisted onto the root element (or into the caller's open element
    /// when <paramref name="omitRootElement"/> is <see langword="true"/>). Overrides matching prefixes in
    /// <see cref="XmlSerializerOptions.Namespaces"/>.
    /// </param>
    public XmlRootOverride(
        string? rootName = null,
        string? rootNamespace = null,
        string? defaultElementNamespace = null,
        bool omitRootElement = false,
        XmlSerializerNamespaces? namespaces = null)
    {
        RootName = rootName;
        RootNamespace = rootNamespace;
        DefaultElementNamespace = defaultElementNamespace;
        OmitRootElement = omitRootElement;
        Namespaces = namespaces;
    }

    /// <summary>Gets the optional root element local name override.</summary>
    public string? RootName { get; init; }

    /// <summary>Gets the optional root element namespace URI override.</summary>
    public string? RootNamespace { get; init; }

    /// <summary>
    /// Gets the optional inherited default namespace URI applied to unqualified element members
    /// throughout the object graph.
    /// </summary>
    public string? DefaultElementNamespace { get; init; }

    /// <summary>
    /// Gets a value indicating whether serialization omits writing the outer root element start and end tags
    /// (writing attributes, <c>xsi:nil</c>, and element content directly into the caller's open element).
    /// </summary>
    public bool OmitRootElement { get; init; }

    /// <summary>
    /// Gets the optional per-call namespace prefix mappings hoisted onto the root element during serialization.
    /// </summary>
    public XmlSerializerNamespaces? Namespaces { get; init; }

    /// <summary>Gets a value indicating whether no override properties are active.</summary>
    public bool IsDefault =>
        RootName is null &&
        RootNamespace is null &&
        DefaultElementNamespace is null &&
        !OmitRootElement &&
        Namespaces is not { Count: > 0 };
}
