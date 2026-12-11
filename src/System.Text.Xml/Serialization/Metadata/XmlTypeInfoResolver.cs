namespace System.Text.Xml.Serialization.Metadata;

internal interface IOptionsAwareXmlTypeInfoResolver : IXmlTypeInfoResolver
{
    XmlTypeInfo? GetTypeInfo(Type type, XmlSerializerOptions options);
}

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

    /// <summary>Transforms each resolved contract into a complete immutable replacement, in registration order.</summary>
    /// <remarks>Null results from the source skip modifiers. Null or wrong-type replacements throw, not miss.
    /// Direct queries repeat transformations; serializer resolution retains its per-options success/failure cache.
    /// Sources and delegate captures are not cloned or synchronized. Callback cycles remain unsupported.</remarks>
    public static IXmlTypeInfoResolver WithAddedModifier(this IXmlTypeInfoResolver resolver, Func<XmlTypeInfo, XmlTypeInfo> modifier)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(modifier);
        // ponytail: repeated appends cost O(n²); use persistent registration if large chains become a real need.
        return resolver is ModifiedResolver modified
            ? new ModifiedResolver(modified.Source, [.. modified.Modifiers, modifier])
            : new ModifiedResolver(resolver, [modifier]);
    }

    private sealed class ModifiedResolver(IXmlTypeInfoResolver source, Func<XmlTypeInfo, XmlTypeInfo>[] modifiers) : IOptionsAwareXmlTypeInfoResolver
    {
        internal readonly IXmlTypeInfoResolver Source = source;
        internal readonly Func<XmlTypeInfo, XmlTypeInfo>[] Modifiers = modifiers;

        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            return Apply(type, Source.GetTypeInfo(type));
        }

        public XmlTypeInfo? GetTypeInfo(Type type, XmlSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(type);
            return Apply(type, Source is IOptionsAwareXmlTypeInfoResolver aware ? aware.GetTypeInfo(type, options) : Source.GetTypeInfo(type));
        }

        private XmlTypeInfo? Apply(Type type, XmlTypeInfo? info)
        {
            if (info is null) return null;
            if (info.Type != type) throw new InvalidOperationException("Resolver returned metadata for a different type.");
            foreach (var modifier in Modifiers)
            {
                info = modifier(info) ?? throw new InvalidOperationException("An XML type-info modifier returned null.");
                if (info.Type != type) throw new InvalidOperationException("An XML type-info modifier returned metadata for a different type.");
            }
            return info;
        }
    }

    private sealed class CombinedResolver(IXmlTypeInfoResolver[] resolvers) : IOptionsAwareXmlTypeInfoResolver
    {
        internal readonly IXmlTypeInfoResolver[] Resolvers = resolvers;

        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            foreach (var resolver in Resolvers)
                if (resolver.GetTypeInfo(type) is { } info) return info;
            return null;
        }

        public XmlTypeInfo? GetTypeInfo(Type type, XmlSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(type);
            foreach (var resolver in Resolvers)
            {
                XmlTypeInfo? info = resolver is IOptionsAwareXmlTypeInfoResolver aware
                    ? aware.GetTypeInfo(type, options)
                    : resolver.GetTypeInfo(type);
                if (info is not null) return info;
            }
            return null;
        }
    }
}
