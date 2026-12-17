using System.Diagnostics.CodeAnalysis;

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

    /// <summary>
    /// Parses an expanded name string in either unqualified (<c>"local"</c>) or Clark notation (<c>"{namespaceUri}local"</c>) form.
    /// </summary>
    public static XmlExpandedName Get(string expandedName)
    {
        ArgumentException.ThrowIfNullOrEmpty(expandedName);
        if (expandedName[0] == '{')
        {
            int close = expandedName.AsSpan().LastIndexOf('}');
            if (close < 1 || close == expandedName.Length - 1)
                throw new ArgumentException($"Invalid expanded XML name '{expandedName}'. Expected '{{namespace}}localName'.", nameof(expandedName));
            ReadOnlySpan<char> span = expandedName.AsSpan();
            return new XmlExpandedName(span[(close + 1)..].ToString(), close == 1 ? string.Empty : span.Slice(1, close - 1).ToString());
        }
        return new XmlExpandedName(expandedName, string.Empty);
    }

    /// <summary>Creates an <see cref="XmlExpandedName"/> from an explicit local name and namespace URI.</summary>
    public static XmlExpandedName Get(string localName, string namespaceName)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceName);
        return new XmlExpandedName(localName, namespaceName);
    }

    /// <summary>
    /// Implicitly converts an unqualified local name or Clark-notation (<c>"{namespace}local"</c>) string to an <see cref="XmlExpandedName"/>.
    /// </summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate XmlExpandedName.Get(string) is provided.")]
    [return: NotNullIfNotNull(nameof(expandedName))]
    public static implicit operator XmlExpandedName?(string? expandedName) =>
        expandedName is null ? null : Get(expandedName);

    public override string ToString() => Namespace.Length == 0 ? Name : Namespace + ":" + Name;
}
