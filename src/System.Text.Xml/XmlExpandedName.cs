namespace System.Text.Xml;

/// <summary>An immutable XML local name and namespace URI, compared ordinally.</summary>
/// <remarks>Prefixes are lexical context, not expanded-name identity. This value does not
/// validate names: the selected XML operation or metadata constructor performs validation.</remarks>
public sealed record XmlExpandedName
{
    public XmlExpandedName(string? name, string? namespaceUri = null)
    {
        Name = name ?? string.Empty;
        Namespace = namespaceUri ?? string.Empty;
    }

    public string Name { get; }
    public string Namespace { get; }
    public bool IsEmpty => Name.Length == 0 && Namespace.Length == 0;

    public override string ToString() => Namespace.Length == 0 ? Name : Namespace + ":" + Name;
}
