using System.Text.Xml.Nodes;

namespace System.Text.Xml.Serialization.Metadata;

internal sealed record XmlWildcardElementFilter(string Name, string Namespace);

internal sealed class XmlWildcardElementBucket(
    Func<object, List<XmlElementNode>?> get,
    Action<object, List<XmlElementNode>> set,
    XmlWildcardElementFilter[]? filters,
    object? getIdentity = null,
    object? setIdentity = null)
{
    internal Func<object, List<XmlElementNode>?> Get { get; } = get;
    internal Action<object, List<XmlElementNode>> Set { get; } = set;
    internal object GetIdentity { get; } = getIdentity ?? get;
    internal object SetIdentity { get; } = setIdentity ?? set;
    internal XmlWildcardElementFilter[]? Filters { get; } = filters;
    internal bool IsCatchAll => Filters is null;

    internal bool MatchesElement(string localName, string namespaceUri, bool caseInsensitive)
    {
        if (Filters is null) return true;
        StringComparison cmp = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (int i = 0; i < Filters.Length; i++)
        {
            if (string.Equals(Filters[i].Name, localName, cmp) &&
                string.Equals(Filters[i].Namespace, namespaceUri, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}

// Store a single optional descriptor on type metadata. No wildcard list or
// state is allocated for a document until an actual unmatched value arrives.
internal sealed class XmlWildcardInfo
{
    internal XmlWildcardElementBucket[] ElementBuckets { get; }
    internal int CatchAllElementBucketIndex { get; }
    internal Func<object, List<XmlAttributeNode>?>? GetAttributes { get; }
    internal Action<object, List<XmlAttributeNode>>? SetAttributes { get; }
    internal bool HasElements => ElementBuckets.Length > 0;
    internal bool HasAttributes => GetAttributes is not null;

    internal XmlWildcardInfo(
        XmlWildcardElementBucket[] elementBuckets,
        int catchAllElementBucketIndex,
        Func<object, List<XmlAttributeNode>?>? getAttributes,
        Action<object, List<XmlAttributeNode>>? setAttributes)
    {
        ElementBuckets = elementBuckets;
        CatchAllElementBucketIndex = catchAllElementBucketIndex;
        GetAttributes = getAttributes;
        SetAttributes = setAttributes;
    }

    internal int MatchElementBucket(string localName, string namespaceUri, bool caseInsensitive)
    {
        StringComparison cmp = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (int i = 0; i < ElementBuckets.Length; i++)
        {
            XmlWildcardElementFilter[]? filters = ElementBuckets[i].Filters;
            if (filters is null) continue;
            for (int j = 0; j < filters.Length; j++)
            {
                if (string.Equals(filters[j].Name, localName, cmp) &&
                    string.Equals(filters[j].Namespace, namespaceUri, StringComparison.Ordinal))
                    return i;
            }
        }
        return CatchAllElementBucketIndex;
    }
}

public partial class XmlTypeInfo
{
    internal XmlWildcardInfo? Wildcards { get; }

    private XmlTypeInfo(XmlTypeInfo source, XmlWildcardInfo wildcards) : this(source)
    {
        if (!Type.IsClass || Type == typeof(object) || Scalar.IsSupported(Type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(Type) ||
            CreateObject is null || IsUnion || PolymorphicBase is not null ||
            CreateObjectWithArgs is not null || Converter is not null || ExtensionData is not null)
            throw new InvalidOperationException("XML wildcards require an ordinary class without an extension-data member.");
        if (UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException("XML wildcards cannot be combined with Disallow.");
        Wildcards = wildcards;
        SerializeHandler = null;
    }

    /// <summary>Returns a copy that captures all remaining unrecognized elements in encounter order.</summary>
    public XmlTypeInfo WithAnyElements(Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return WithAnyElementsCore(filters: null, get, set);
    }

    /// <summary>Returns a copy that captures unrecognized elements matching the specified expanded name.</summary>
    public XmlTypeInfo WithAnyElements(string name, string namespaceUri,
        Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        ValidateWildcardElementFilter(name, namespaceUri);
        return WithAnyElementsCore([new XmlWildcardElementFilter(name, namespaceUri)], get, set);
    }

    /// <summary>Returns a copy that captures unrecognized elements matching any of the specified expanded names.</summary>
    public XmlTypeInfo WithAnyElements(IEnumerable<XmlExpandedName> names,
        Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return WithAnyElementsCore(BuildExpandedNameFilters(names), get, set);
    }

    internal static XmlWildcardElementFilter[] BuildExpandedNameFilters(IEnumerable<XmlExpandedName> names)
    {
        var filters = new List<XmlWildcardElementFilter>();
        foreach (XmlExpandedName expanded in names)
        {
            if (expanded is null)
                ThrowHelper.ThrowArgumentException("Wildcard expanded names cannot contain null entries.", nameof(names));
            ValidateWildcardElementFilter(expanded.Name, expanded.Namespace);
            filters.Add(new XmlWildcardElementFilter(expanded.Name, expanded.Namespace));
        }
        return filters.ToArray();
    }

    internal XmlTypeInfo WithAnyElementsCore(XmlWildcardElementFilter[]? filters,
        Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set,
        object? getIdentity = null, object? setIdentity = null)
    {
        XmlWildcardElementBucket[] existing = Wildcards?.ElementBuckets ?? [];
        int catchAll = Wildcards?.CatchAllElementBucketIndex ?? -1;
        object getKey = getIdentity ?? get;
        object setKey = setIdentity ?? set;

        if (filters is null)
        {
            if (catchAll >= 0)
                throw new InvalidOperationException("A type can have only one catch-all XML element wildcard.");
            for (int i = 0; i < existing.Length; i++)
            {
                if (Equals(existing[i].GetIdentity, getKey) && Equals(existing[i].SetIdentity, setKey))
                    throw new InvalidOperationException("Cannot combine filtered and catch-all XML element wildcards on the same property.");
            }
            var next = new XmlWildcardElementBucket[existing.Length + 1];
            Array.Copy(existing, next, existing.Length);
            next[existing.Length] = new XmlWildcardElementBucket(get, set, filters: null, getKey, setKey);
            return new XmlTypeInfo(this, new XmlWildcardInfo(next, existing.Length, Wildcards?.GetAttributes, Wildcards?.SetAttributes));
        }

        if (filters.Length == 0)
            throw new ArgumentException("At least one element filter is required.", nameof(filters));

        if (catchAll >= 0 && Equals(existing[catchAll].GetIdentity, getKey) && Equals(existing[catchAll].SetIdentity, setKey))
            throw new InvalidOperationException("Cannot combine filtered and catch-all XML element wildcards on the same property.");

        for (int f = 0; f < filters.Length; f++)
        {
            ValidateWildcardElementFilter(filters[f].Name, filters[f].Namespace);
            if (Lookup.ContainsKey((filters[f].Name, filters[f].Namespace, XmlMemberKind.Element)))
                throw new InvalidOperationException($"Wildcard element filter '{{{filters[f].Namespace}}}{filters[f].Name}' duplicates a declared element member.");
            for (int prev = 0; prev < f; prev++)
            {
                if (string.Equals(filters[prev].Name, filters[f].Name, StringComparison.Ordinal) &&
                    string.Equals(filters[prev].Namespace, filters[f].Namespace, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Duplicate wildcard element filter '{{{filters[f].Namespace}}}{filters[f].Name}'.");
            }
            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i].Filters is not { } ef) continue;
                for (int j = 0; j < ef.Length; j++)
                {
                    if (string.Equals(ef[j].Name, filters[f].Name, StringComparison.Ordinal) &&
                        string.Equals(ef[j].Namespace, filters[f].Namespace, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Duplicate wildcard element filter '{{{filters[f].Namespace}}}{filters[f].Name}'.");
                }
            }
        }

        // If the same getter/setter bucket was already registered with a filter, merge the filter into that bucket.
        for (int i = 0; i < existing.Length; i++)
        {
            if (!existing[i].IsCatchAll && Equals(existing[i].GetIdentity, getKey) && Equals(existing[i].SetIdentity, setKey))
            {
                XmlWildcardElementFilter[] existingFilters = existing[i].Filters!;
                var mergedFilters = new XmlWildcardElementFilter[existingFilters.Length + filters.Length];
                Array.Copy(existingFilters, mergedFilters, existingFilters.Length);
                Array.Copy(filters, 0, mergedFilters, existingFilters.Length, filters.Length);
                var updated = (XmlWildcardElementBucket[])existing.Clone();
                updated[i] = new XmlWildcardElementBucket(existing[i].Get, existing[i].Set, mergedFilters, getKey, setKey);
                return new XmlTypeInfo(this, new XmlWildcardInfo(updated, catchAll, Wildcards?.GetAttributes, Wildcards?.SetAttributes));
            }
        }

        var expanded = new XmlWildcardElementBucket[existing.Length + 1];
        Array.Copy(existing, expanded, existing.Length);
        expanded[existing.Length] = new XmlWildcardElementBucket(get, set, filters, getKey, setKey);
        return new XmlTypeInfo(this, new XmlWildcardInfo(expanded, catchAll, Wildcards?.GetAttributes, Wildcards?.SetAttributes));
    }

    private static void ValidateWildcardElementFilter(string name, string namespaceUri)
    {
        if (!Internal.XmlNameCharacters.IsNCName(name, fourthEdition: false))
            ThrowHelper.ThrowArgumentException("Expected an XML local name without colons.", nameof(name));
        Utf8XmlWriter.ValidateCharacters(namespaceUri);
    }

    /// <summary>Returns a copy that captures unrecognized ordinary attributes by expanded name.</summary>
    public XmlTypeInfo WithAnyAttributes(Func<object, List<XmlAttributeNode>?> get, Action<object, List<XmlAttributeNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        if (Wildcards?.GetAttributes is not null)
            throw new InvalidOperationException("A type can have only one XML attribute wildcard.");
        return new XmlTypeInfo(this, new XmlWildcardInfo(
            Wildcards?.ElementBuckets ?? [],
            Wildcards?.CatchAllElementBucketIndex ?? -1,
            get,
            set));
    }
}

public sealed partial class XmlTypeInfo<T>
{
    /// <summary>Returns a typed copy bound to a catch-all element wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyElements(Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set) =>
        new(base.WithAnyElements(get, set));

    /// <summary>Returns a typed copy bound to a filtered element wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyElements(string name, string namespaceUri,
        Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set) =>
        new(base.WithAnyElements(name, namespaceUri, get, set));

    /// <summary>Returns a strongly typed copy bound to a catch-all element wildcard.</summary>
    public XmlTypeInfo<T> WithAnyElements(Func<T, List<XmlElementNode>?> get, Action<T, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return new(base.WithAnyElementsCore(filters: null, o => get((T)o), (o, v) => set((T)o, v), get, set));
    }

    /// <summary>Returns a strongly typed copy bound to a filtered element wildcard.</summary>
    public XmlTypeInfo<T> WithAnyElements(string name, string namespaceUri,
        Func<T, List<XmlElementNode>?> get, Action<T, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return new(base.WithAnyElementsCore([new XmlWildcardElementFilter(name, namespaceUri)], o => get((T)o), (o, v) => set((T)o, v), get, set));
    }

    /// <summary>Returns a typed copy bound to a multi-filter element wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyElements(IEnumerable<XmlExpandedName> names,
        Func<object, List<XmlElementNode>?> get, Action<object, List<XmlElementNode>> set) =>
        new(base.WithAnyElements(names, get, set));

    /// <summary>Returns a strongly typed copy bound to a multi-filter element wildcard.</summary>
    public XmlTypeInfo<T> WithAnyElements(IEnumerable<XmlExpandedName> names,
        Func<T, List<XmlElementNode>?> get, Action<T, List<XmlElementNode>> set)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return new(base.WithAnyElementsCore(BuildExpandedNameFilters(names), o => get((T)o), (o, v) => set((T)o, v), get, set));
    }

    /// <summary>Returns a typed copy bound to an attribute wildcard.</summary>
    public new XmlTypeInfo<T> WithAnyAttributes(Func<object, List<XmlAttributeNode>?> get, Action<object, List<XmlAttributeNode>> set) =>
        new(base.WithAnyAttributes(get, set));

    /// <summary>Returns a strongly typed copy bound to an attribute wildcard.</summary>
    public XmlTypeInfo<T> WithAnyAttributes(Func<T, List<XmlAttributeNode>?> get, Action<T, List<XmlAttributeNode>> set)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        return new(base.WithAnyAttributes(o => get((T)o), (o, v) => set((T)o, v)));
    }
}
