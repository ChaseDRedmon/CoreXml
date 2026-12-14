using System.Text.Xml.Nodes;

namespace System.Text.Xml.Serialization.Metadata;

// Store a single optional descriptor on type metadata. No wildcard list or
// state is allocated for a document until an actual unmatched value arrives.
internal sealed record XmlWildcardInfo(
    Func<object, List<XmlElementNode>?>? GetElements = null,
    Action<object, List<XmlElementNode>>? SetElements = null,
    Func<object, List<XmlAttributeNode>?>? GetAttributes = null,
    Action<object, List<XmlAttributeNode>>? SetAttributes = null);

public partial class XmlTypeInfo
{
    internal XmlWildcardInfo? Wildcards { get; }
    internal bool HasOverflowMembers => ExtensionData is not null || Wildcards is not null;

    private XmlTypeInfo(XmlTypeInfo source, XmlWildcardInfo wildcards) : this(source)
    {
        if (!Type.IsClass || CreateObject is null || IsUnion || PolymorphicBase is not null ||
            CreateObjectWithArgs is not null || Converter is not null || ExtensionData is not null)
            throw new InvalidOperationException("XML wildcards require an ordinary class without an extension-data member.");
        if (UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException("XML wildcards cannot be combined with Disallow.");
        Wildcards = wildcards;
        SerializeHandler = null;
    }

    /// <summary>Returns a copy that captures unrecognized elements in encounter order.</summary>
    public XmlTypeInfo WithAnyElements(Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        if (Wildcards?.GetElements is not null)
            throw new InvalidOperationException("A type can have only one XML element wildcard.");
        return new XmlTypeInfo(this, (Wildcards ?? new XmlWildcardInfo()) with { GetElements = get, SetElements = set });
    }

    /// <summary>Returns a copy that captures unrecognized ordinary attributes by expanded name.</summary>
    public XmlTypeInfo WithAnyAttributes(Func<object, List<XmlAttributeNode>?> get, Action<object, List<XmlAttributeNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        if (Wildcards?.GetAttributes is not null)
            throw new InvalidOperationException("A type can have only one XML attribute wildcard.");
        return new XmlTypeInfo(this, (Wildcards ?? new XmlWildcardInfo()) with { GetAttributes = get, SetAttributes = set });
    }
}

public sealed partial class XmlTypeInfo<T>
{
    /// <summary>Returns a typed copy bound to an element wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyElements(Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set) =>
        new(base.WithAnyElements(get, set));

    /// <summary>Returns a typed copy bound to an attribute wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyAttributes(Func<object, List<XmlAttributeNode>?> get, Action<object, List<XmlAttributeNode>> set) =>
        new(base.WithAnyAttributes(get, set));
}
