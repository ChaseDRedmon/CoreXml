namespace System.Text.Xml.Serialization.Metadata;

/// <summary>Composition of XML contract resolvers; does not add implicit reflection fallback.</summary>
public static class XmlTypeInfoResolver
{
    /// <summary>Snapshots registrations in order. Null entries are ignored; a null array is rejected.</summary>
    public static IXmlTypeInfoResolver Combine(params IXmlTypeInfoResolver?[] resolvers)
    {
        ArgumentNullException.ThrowIfNull(resolvers);
        return Combine((ReadOnlySpan<IXmlTypeInfoResolver?>)resolvers);
    }

    /// <summary>Snapshots registrations in order, ignoring null entries and flattening combined resolvers.</summary>
    /// <remarks>Children are not cloned, frozen or synchronized. Install the result on separate options to
    /// compose contexts. Direct queries are not cached; the serializer's existing per-options cache also
    /// caches failures. Caller storage must not change during this call. Callback cycles are unsupported.</remarks>
    public static IXmlTypeInfoResolver Combine(params ReadOnlySpan<IXmlTypeInfoResolver?> resolvers)
    {
        var chain = new List<IXmlTypeInfoResolver>();
        foreach (var resolver in resolvers)
            if (resolver is CombinedResolver combined) chain.AddRange(combined.Resolvers);
            else if (resolver is not null) chain.Add(resolver);
        return new CombinedResolver(chain.ToArray());
    }

    private sealed class CombinedResolver(IXmlTypeInfoResolver[] resolvers) : IXmlTypeInfoResolver
    {
        internal readonly IXmlTypeInfoResolver[] Resolvers = resolvers;

        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            foreach (var resolver in Resolvers)
                if (resolver.GetTypeInfo(type) is { } info) return info;
            return null;
        }
    }
}
