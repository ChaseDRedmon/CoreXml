using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.AspNetCore;

internal enum CollectionStatus : byte
{
    NotCollection = 0,
    Supported = 1,
    Unsupported = 2
}

internal static class SystemTextXmlValidation
{
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    internal static XmlSerializerContext? ResolveContext(SystemTextXmlOptions? options, XmlSerializerOptions serializerOptions)
    {
        if (options?.SerializerContext is { } explicitContext)
        {
            return explicitContext;
        }

        if (serializerOptions.TypeInfoResolver is XmlSerializerContext implicitContext
            && ReferenceEquals(serializerOptions, implicitContext.Options))
        {
            return implicitContext;
        }

        return null;
    }

    internal static bool IsValidRootType(Type type) =>
        type != typeof(void)
        && !type.IsByRef
        && !type.IsPointer
        && !type.IsByRefLike
        && !type.IsFunctionPointer
        && !type.ContainsGenericParameters;

    internal static bool IsSupportedScalar(Type type) => Scalar.IsSupported(type);

    private sealed record CollectionInfo(CollectionStatus Status, Type? ItemType);
    private static readonly ConditionalWeakTable<Type, CollectionInfo> s_collections = new();

    internal static CollectionStatus InspectCollection(Type type, out Type? itemType)
    {
        if (IsSupportedScalar(type))
        {
            itemType = null;
            return CollectionStatus.NotCollection;
        }

        // Only CLR shape is invariant. Converter factories and contract checks remain per negotiation.
        CollectionInfo info = s_collections.GetValue(type, static t =>
        {
            CollectionStatus status = InspectCollectionCore(t, out Type? item);
            return new CollectionInfo(status, item);
        });
        itemType = info.ItemType;
        return info.Status;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "InspectCollection checks parameterless constructors on concrete collection types rooted by source-generated DynamicDependency or reflection-annotated callers.")]
    private static CollectionStatus InspectCollectionCore(Type type, out Type? itemType)
    {
        itemType = null;
        if (Nullable.GetUnderlyingType(type) is { IsGenericType: true } underlying
            && underlying.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
        {
            type = underlying;
        }

        if (type.IsArray)
        {
            if (type.GetArrayRank() != 1 || !type.IsSZArray)
            {
                return CollectionStatus.Unsupported;
            }
            itemType = type.GetElementType();
            return CollectionStatus.Supported;
        }

        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(IImmutableList<>)
                || def == typeof(IImmutableQueue<>)
                || def == typeof(IImmutableStack<>)
                || def == typeof(IImmutableSet<>)
                || def == typeof(ImmutableList<>)
                || def == typeof(ImmutableHashSet<>)
                || def == typeof(ImmutableSortedSet<>)
                || def == typeof(ImmutableQueue<>)
                || def == typeof(ImmutableStack<>)
                || def == typeof(ImmutableArray<>)
                || def == typeof(LinkedList<>)
                || def == typeof(HashSet<>)
                || def == typeof(SortedSet<>)
                || def == typeof(ISet<>)
                || def == typeof(IReadOnlySet<>)
                || def == typeof(Queue<>)
                || def == typeof(Stack<>)
                || def == typeof(ConcurrentQueue<>)
                || def == typeof(ConcurrentStack<>))
            {
                itemType = type.GetGenericArguments()[0];
                return CollectionStatus.Supported;
            }

            if (def == typeof(IImmutableDictionary<,>)
                || def == typeof(ImmutableDictionary<,>)
                || def == typeof(ImmutableSortedDictionary<,>))
            {
                Type[] args = type.GetGenericArguments();
                if (args[0] != typeof(string))
                {
                    return CollectionStatus.Unsupported;
                }
                itemType = args[1];
                return CollectionStatus.Supported;
            }
        }

        Type? dictionary = null;
        Type? enumerable = null;
        if (type.IsGenericType)
        {
            Type definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>)) dictionary = type;
            if (definition == typeof(IEnumerable<>)) enumerable = type;
        }
        if (dictionary is null)
        {
            foreach (Type iface in type.GetInterfaces())
            {
                if (!iface.IsGenericType) continue;
                Type definition = iface.GetGenericTypeDefinition();
                if (definition == typeof(IDictionary<,>))
                {
                    dictionary = iface;
                    break;
                }
                if (definition == typeof(IEnumerable<>)) enumerable ??= iface;
            }
        }
        if (dictionary is null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            dictionary = type;
        }

        if (dictionary is not null)
        {
            Type[] args = dictionary.GetGenericArguments();
            if (args[0] != typeof(string))
            {
                return CollectionStatus.Unsupported;
            }

            if (type.IsInterface)
            {
                if (!IsDictionaryConcreteInterface(type))
                {
                    return CollectionStatus.Unsupported;
                }
            }
            else if (!typeof(IDictionary).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CollectionStatus.Unsupported;
            }

            itemType = args[1];
            return CollectionStatus.Supported;
        }

        if (enumerable is not null)
        {
            Type elementType = enumerable.GetGenericArguments()[0];
            if (type.IsInterface)
            {
                if (!IsListConcreteInterface(type))
                {
                    return CollectionStatus.Unsupported;
                }
            }
            else if (!typeof(IList).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CollectionStatus.Unsupported;
            }

            itemType = elementType;
            return CollectionStatus.Supported;
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            return CollectionStatus.Unsupported;
        }

        return CollectionStatus.NotCollection;
    }

    internal static bool IsConcurrentQueueOrStack(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        Type def = type.GetGenericTypeDefinition();
        return def == typeof(ConcurrentQueue<>) || def == typeof(ConcurrentStack<>);
    }

    internal static bool IsDefaultRootNameValidForEdition(Type type, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
        {
            return true;
        }

        string name = (Nullable.GetUnderlyingType(type) ?? type).Name;
        if (type.IsArray)
        {
            name = "Array";
        }
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
        {
            name = name[..tick];
        }

        return IsFourthEditionNCName(name);
    }

    internal static bool IsEditionValidTypeInfo(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
        {
            return true;
        }

        if (!IsFourthEditionNCName(info.RootName.Name))
        {
            return false;
        }

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.Kind != XmlMemberKind.Text && !IsFourthEditionNCName(property.Name))
            {
                return false;
            }

            if (property.CollectionItemName is { } itemName && !IsFourthEditionNCName(itemName))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool HasUnconvertibleObjectMember(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (HasConverter(options, typeof(object)))
        {
            return false;
        }

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.IgnoreCondition is XmlIgnoreCondition.Always or XmlIgnoreCondition.WhenWriting)
            {
                continue;
            }

            if (HasConverter(options, property.PropertyType))
            {
                continue;
            }

            if (property.PropertyType == typeof(object))
            {
                return true;
            }

            if (InspectCollection(property.PropertyType, out Type? itemType) == CollectionStatus.Supported
                && itemType == typeof(object))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDictionaryConcreteInterface(Type iface)
    {
        if (iface == typeof(IDictionary) || iface == typeof(ICollection) || iface == typeof(IEnumerable))
            return true;
        if (!iface.IsGenericType) return false;
        Type def = iface.GetGenericTypeDefinition();
        return def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>) ||
               def == typeof(ICollection<>) || def == typeof(IReadOnlyCollection<>) || def == typeof(IEnumerable<>);
    }

    private static bool IsListConcreteInterface(Type iface)
    {
        if (iface == typeof(IList) || iface == typeof(ICollection) || iface == typeof(IEnumerable))
            return true;
        if (!iface.IsGenericType) return false;
        Type def = iface.GetGenericTypeDefinition();
        return def == typeof(IList<>) || def == typeof(IReadOnlyList<>) ||
               def == typeof(ICollection<>) || def == typeof(IReadOnlyCollection<>) || def == typeof(IEnumerable<>);
    }

    internal static bool HasConverter(XmlSerializerOptions options, Type type)
    {
        var converters = options.Converters;
        for (int i = 0; i < converters.Count; i++)
        {
            var converter = converters[i];
            if (converter is XmlConverterFactory factory)
            {
                if (factory.CanConvert(type))
                {
                    return true;
                }
            }
            else if (converter.Type == type)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsFourthEditionNCName(string name) =>
        Internal.XmlNameCharacters.IsFourthEditionNCName(name);
}
