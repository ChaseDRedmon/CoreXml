namespace System.Text.Xml.Serialization;

/// <summary>
/// Captures unmatched elements on a public read-write <see cref="List{T}"/> of <see cref="Nodes.XmlElementNode"/>.
/// Specify <see cref="Name"/> (and optional <see cref="Namespace"/>) to route matching elements into a dedicated bucket;
/// omit them to capture all remaining unmatched elements.
/// </summary>
/// <remarks>Wildcard elements are emitted after declared elements, in bucket and list order.</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
public sealed class XmlAnyElementAttribute : Attribute
{
    /// <summary>Captures all remaining unmatched elements.</summary>
    public XmlAnyElementAttribute() { }

    /// <summary>Captures unmatched elements matching the specified local name in the empty namespace.</summary>
    public XmlAnyElementAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Namespace = string.Empty;
    }

    /// <summary>Captures unmatched elements matching the specified local name and namespace URI.</summary>
    public XmlAnyElementAttribute(string name, string? ns)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Namespace = ns ?? string.Empty;
    }

    /// <summary>Optional local name filter, or <see langword="null"/> for a catch-all bucket.</summary>
    public string? Name { get; }

    /// <summary>Optional namespace URI filter (defaults to empty when <see cref="Name"/> is specified).</summary>
    public string? Namespace { get; }
}

/// <summary>Captures unmatched attributes on a public read-write <see cref="List{T}"/> of <see cref="Nodes.XmlAttributeNode"/>.</summary>
/// <remarks>Namespace declarations and serializer metadata are not ordinary attributes.</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class XmlAnyAttributeAttribute : Attribute;
