using System.Diagnostics.CodeAnalysis;

namespace System.Text.Xml;

/// <summary>
/// Represents an XML namespace URI with ergonomic <c>ns + "LocalName"</c> composition into <see cref="XmlExpandedName"/>,
/// mirroring <c>System.Xml.Linq.XNamespace</c> without a <c>System.Xml.Linq</c> dependency.
/// </summary>
public readonly struct XmlNamespace : IEquatable<XmlNamespace>
{
    private readonly string? _namespaceName;

    private XmlNamespace(string namespaceName) => _namespaceName = namespaceName;

    /// <summary>Gets the empty XML namespace (<c>""</c>).</summary>
    public static XmlNamespace None => default;

    /// <summary>Gets the reserved XML namespace (<c>http://www.w3.org/XML/1998/namespace</c>).</summary>
    public static XmlNamespace Xml { get; } = new("http://www.w3.org/XML/1998/namespace");

    /// <summary>Gets the reserved XMLNS namespace (<c>http://www.w3.org/2000/xmlns/</c>).</summary>
    public static XmlNamespace Xmlns { get; } = new("http://www.w3.org/2000/xmlns/");

    /// <summary>Gets the namespace URI string, or <see cref="string.Empty"/> for <see cref="None"/>.</summary>
    public string NamespaceName => _namespaceName ?? string.Empty;

    /// <summary>Gets a value indicating whether this represents the empty namespace.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_namespaceName);

    /// <summary>Gets an <see cref="XmlNamespace"/> for the specified namespace URI.</summary>
    public static XmlNamespace Get(string namespaceName)
    {
        ArgumentNullException.ThrowIfNull(namespaceName);
        if (namespaceName.Length == 0)
            return None;
        if (string.Equals(namespaceName, Xml._namespaceName, StringComparison.Ordinal))
            return Xml;
        if (string.Equals(namespaceName, Xmlns._namespaceName, StringComparison.Ordinal))
            return Xmlns;
        return new XmlNamespace(namespaceName);
    }

    /// <summary>Combines this namespace with a local name to produce an <see cref="XmlExpandedName"/>.</summary>
    public XmlExpandedName GetName(string localName)
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        return new XmlExpandedName(localName, NamespaceName);
    }

    /// <summary>Implicitly converts a namespace URI string (or <see langword="null"/>) to an <see cref="XmlNamespace"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate XmlNamespace.Get(string) is provided.")]
    public static implicit operator XmlNamespace(string? namespaceName) =>
        string.IsNullOrEmpty(namespaceName) ? None : Get(namespaceName);

    /// <summary>Combines an <see cref="XmlNamespace"/> and a local name into an <see cref="XmlExpandedName"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate XmlNamespace.GetName(string) is provided.")]
    public static XmlExpandedName operator +(XmlNamespace ns, string localName) => ns.GetName(localName);

    /// <inheritdoc/>
    public bool Equals(XmlNamespace other) =>
        string.Equals(NamespaceName, other.NamespaceName, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is XmlNamespace other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(NamespaceName);

    /// <inheritdoc/>
    public override string ToString() => NamespaceName;

    /// <summary>Determines whether two <see cref="XmlNamespace"/> values have the same ordinal URI.</summary>
    public static bool operator ==(XmlNamespace left, XmlNamespace right) => left.Equals(right);

    /// <summary>Determines whether two <see cref="XmlNamespace"/> values have different ordinal URIs.</summary>
    public static bool operator !=(XmlNamespace left, XmlNamespace right) => !left.Equals(right);
}
