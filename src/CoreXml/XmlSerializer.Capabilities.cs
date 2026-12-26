using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml;

public static partial class XmlSerializer
{
    private const string XmlnsReservedNamespace = "http://www.w3.org/2000/xmlns/";

    private enum CapabilityCollectionStatus : byte
    {
        NotCollection = 0,
        Supported = 1,
        Unsupported = 2,
    }

    private sealed record CapabilityCollectionInfo(CapabilityCollectionStatus Status, Type? ItemType);

    private static readonly ConditionalWeakTable<Type, CapabilityCollectionInfo> s_capabilityCollections = new();

    /// <summary>
    /// Determines whether <paramref name="type"/> can be serialized with the given <paramref name="options"/>.
    /// </summary>
    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    public static bool CanSerialize(Type? type, XmlSerializerOptions? options = null) =>
        CanSerializeCore(type, options ?? DefaultOptions);

    /// <summary>
    /// Determines whether <paramref name="type"/> can be serialized using the source-generated <paramref name="context"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static bool CanSerialize(Type? type, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CanSerializeCore(type, context.Options);
    }

    /// <summary>
    /// Determines whether a value whose runtime type is <paramref name="runtimeType"/> can be serialized
    /// when declared as <paramref name="declaredType"/> under <paramref name="options"/>.
    /// </summary>
    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    public static bool CanSerialize(Type? declaredType, Type? runtimeType, XmlSerializerOptions? options = null) =>
        CanSerializeRuntimeCore(declaredType, runtimeType, options ?? DefaultOptions);

    /// <summary>
    /// Determines whether a value whose runtime type is <paramref name="runtimeType"/> can be serialized
    /// when declared as <paramref name="declaredType"/> using the source-generated <paramref name="context"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static bool CanSerialize(Type? declaredType, Type? runtimeType, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CanSerializeRuntimeCore(declaredType, runtimeType, context.Options);
    }

    /// <summary>
    /// Determines whether <paramref name="type"/> can be deserialized synchronously with the given <paramref name="options"/>.
    /// </summary>
    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    public static bool CanDeserialize(Type? type, XmlSerializerOptions? options = null) =>
        CanDeserializeCore(type, options ?? DefaultOptions, asyncStreaming: false);

    /// <summary>
    /// Determines whether <paramref name="type"/> can be deserialized synchronously using the source-generated <paramref name="context"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static bool CanDeserialize(Type? type, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CanDeserializeCore(type, context.Options, asyncStreaming: false);
    }

    /// <summary>
    /// Determines whether <paramref name="type"/> can be deserialized via asynchronous streaming
    /// (<see cref="DeserializeAsync{T}(Stream, XmlSerializerOptions?, CancellationToken)"/> /
    /// <see cref="DeserializeAsync(Stream, Type, XmlSerializerOptions?, CancellationToken)"/>) under <paramref name="options"/>.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML contract discovery may require runtime code generation.")]
    public static bool CanDeserializeAsync(Type? type, XmlSerializerOptions? options = null) =>
        CanDeserializeCore(type, options ?? DefaultOptions, asyncStreaming: true);

    /// <summary>
    /// Determines whether <paramref name="type"/> can be deserialized via asynchronous streaming
    /// using the source-generated <paramref name="context"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static bool CanDeserializeAsync(Type? type, XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CanDeserializeCore(type, context.Options, asyncStreaming: true);
    }

    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    private static bool CanSerializeCore(Type? type, XmlSerializerOptions options)
    {
        if (type is null || !IsValidCapabilityRootType(type))
            return false;

        options.MakeReadOnly();
        if (HasMatchingConverter(options, type))
            return IsDefaultRootNameValidForEdition(type, options);

        if (Scalar.IsSupported(type))
            return IsDefaultRootNameValidForEdition(type, options);

        CapabilityCollectionStatus collection = InspectCapabilityCollection(type, out Type? itemType);
        if (collection == CapabilityCollectionStatus.Supported)
        {
            if (itemType == typeof(object) && !HasMatchingConverter(options, typeof(object)))
                return false;
            return IsDefaultRootNameValidForEdition(type, options);
        }
        if (collection == CapabilityCollectionStatus.Unsupported)
            return false;

        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        XmlTypeInfo? info;
        try
        {
            if (!options.TryGetTypeInfo(actualType, out info) || info is null)
                return false;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or XmlProcessingException)
        {
            return false;
        }

        if (!IsEditionValidTypeInfo(info, options))
            return false;

        if (HasUnconvertibleObjectMember(info, options))
            return false;

        return true;
    }

    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    private static bool CanSerializeRuntimeCore(Type? declaredType, Type? runtimeType, XmlSerializerOptions options)
    {
        if (declaredType is null || !IsValidCapabilityRootType(declaredType))
            return false;

        if (runtimeType is null || runtimeType == declaredType)
            return CanSerializeCore(declaredType, options);

        if (!declaredType.IsAssignableFrom(runtimeType))
            return false;

        if (Nullable.GetUnderlyingType(declaredType) == runtimeType)
            return CanSerializeCore(declaredType, options);

        options.MakeReadOnly();
        if (HasMatchingConverter(options, declaredType))
            return IsDefaultRootNameValidForEdition(declaredType, options);

        if (Scalar.IsSupported(declaredType))
            return IsDefaultRootNameValidForEdition(declaredType, options);

        if (InspectCapabilityCollection(declaredType, out Type? itemType) == CapabilityCollectionStatus.Supported)
        {
            if (IsConcurrentQueueOrStack(declaredType))
                return false;
            if (itemType == typeof(object) && !HasMatchingConverter(options, typeof(object)))
                return false;
            return IsDefaultRootNameValidForEdition(declaredType, options);
        }

        try
        {
            if (!options.TryGetTypeInfo(declaredType, out XmlTypeInfo? info) || info is null)
                return false;
            if (!IsEditionValidTypeInfo(info, options) || HasUnconvertibleObjectMember(info, options))
                return false;
            if (info.DerivedTypes is { Count: > 0 } derived)
            {
                foreach (KeyValuePair<string, XmlTypeInfo> entry in derived)
                {
                    if (entry.Value.Type == runtimeType)
                        return IsEditionValidTypeInfo(entry.Value, options) && !HasUnconvertibleObjectMember(entry.Value, options);
                }
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or XmlProcessingException)
        {
            return false;
        }

        return false;
    }

    [RequiresUnreferencedCode("XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("XML contract discovery may require runtime code generation.")]
    private static bool CanDeserializeCore(Type? type, XmlSerializerOptions options, bool asyncStreaming)
    {
        if (type is null || !IsValidCapabilityRootType(type))
            return false;

        options.MakeReadOnly();
        if (options.MaxCharactersInDocument <= 0 || options.MaxCharactersFromEntities <= 0)
            return false;

        if (asyncStreaming && options.AllowDtd)
            return false;

        if (HasMatchingConverter(options, type))
            return !asyncStreaming && IsDefaultRootNameValidForEdition(type, options);

        if (Scalar.IsSupported(type))
            return IsDefaultRootNameValidForEdition(type, options);

        CapabilityCollectionStatus collection = InspectCapabilityCollection(type, out _);
        if (collection == CapabilityCollectionStatus.Supported)
            return IsDefaultRootNameValidForEdition(type, options);
        if (collection == CapabilityCollectionStatus.Unsupported)
            return false;

        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        XmlTypeInfo? info;
        try
        {
            if (!options.TryGetTypeInfo(actualType, out info) || info is null)
                return false;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or XmlProcessingException)
        {
            return false;
        }

        if (string.Equals(info.RootName.Namespace, XmlnsReservedNamespace, StringComparison.Ordinal))
            return false;

        return IsEditionValidTypeInfo(info, options);
    }

    private static bool IsValidCapabilityRootType(Type type) =>
        type != typeof(void)
        && !type.IsByRef
        && !type.IsPointer
        && !type.IsByRefLike
        && !type.IsFunctionPointer
        && !type.ContainsGenericParameters;

    private static CapabilityCollectionStatus InspectCapabilityCollection(Type type, out Type? itemType)
    {
        if (Scalar.IsSupported(type))
        {
            itemType = null;
            return CapabilityCollectionStatus.NotCollection;
        }

        CapabilityCollectionInfo info = s_capabilityCollections.GetValue(type, static t =>
        {
            CapabilityCollectionStatus status = InspectCapabilityCollectionCore(t, out Type? item);
            return new CapabilityCollectionInfo(status, item);
        });
        itemType = info.ItemType;
        return info.Status;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "InspectCapabilityCollectionCore checks parameterless constructors on concrete collection types rooted by source-generated DynamicDependency or reflection-annotated callers.")]
    private static CapabilityCollectionStatus InspectCapabilityCollectionCore(Type type, out Type? itemType)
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
                return CapabilityCollectionStatus.Unsupported;
            itemType = type.GetElementType();
            return CapabilityCollectionStatus.Supported;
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
                || def == typeof(FrozenSet<>)
                || def == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>)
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
                return CapabilityCollectionStatus.Supported;
            }

            if (def == typeof(IImmutableDictionary<,>)
                || def == typeof(ImmutableDictionary<,>)
                || def == typeof(ImmutableSortedDictionary<,>)
                || def == typeof(FrozenDictionary<,>))
            {
                Type[] args = type.GetGenericArguments();
                if (!CollectionShape.IsSupportedDictionaryKey(args[0]))
                    return CapabilityCollectionStatus.Unsupported;
                itemType = args[1];
                return CapabilityCollectionStatus.Supported;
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
            dictionary = type;

        if (dictionary is not null)
        {
            Type[] args = dictionary.GetGenericArguments();
            if (args[0] != typeof(string))
                return CapabilityCollectionStatus.Unsupported;

            if (type.IsInterface)
            {
                if (!IsDictionaryConcreteInterface(type))
                    return CapabilityCollectionStatus.Unsupported;
            }
            else if (!typeof(IDictionary).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CapabilityCollectionStatus.Unsupported;
            }

            itemType = args[1];
            return CapabilityCollectionStatus.Supported;
        }

        if (enumerable is not null)
        {
            Type elementType = enumerable.GetGenericArguments()[0];
            if (type.IsInterface)
            {
                if (!IsListConcreteInterface(type))
                    return CapabilityCollectionStatus.Unsupported;
            }
            else if (!typeof(IList).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CapabilityCollectionStatus.Unsupported;
            }

            itemType = elementType;
            return CapabilityCollectionStatus.Supported;
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
            return CapabilityCollectionStatus.Unsupported;

        return CapabilityCollectionStatus.NotCollection;
    }

    private static bool IsConcurrentQueueOrStack(Type type)
    {
        if (!type.IsGenericType) return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(ConcurrentQueue<>) || def == typeof(ConcurrentStack<>);
    }

    private static bool IsDefaultRootNameValidForEdition(Type type, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
            return true;

        string name = (Nullable.GetUnderlyingType(type) ?? type).Name;
        if (type.IsArray)
            name = "Array";
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
            name = name[..tick];

        return XmlNameCharacters.IsFourthEditionNCName(name);
    }

    private static bool IsEditionValidTypeInfo(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
            return true;

        if (!XmlNameCharacters.IsFourthEditionNCName(info.RootName.Name))
            return false;

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.Kind != XmlMemberKind.Text && !XmlNameCharacters.IsFourthEditionNCName(property.Name))
                return false;

            if (property.CollectionItemName is { } itemName && !XmlNameCharacters.IsFourthEditionNCName(itemName))
                return false;
        }

        return true;
    }

    private static bool HasUnconvertibleObjectMember(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (HasMatchingConverter(options, typeof(object)))
            return false;

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.IgnoreCondition is XmlIgnoreCondition.Always or XmlIgnoreCondition.WhenWriting)
                continue;

            if (HasMatchingConverter(options, property.PropertyType))
                continue;

            if (property.PropertyType == typeof(object))
                return true;

            if (InspectCapabilityCollection(property.PropertyType, out Type? itemType) == CapabilityCollectionStatus.Supported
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

    private static bool HasMatchingConverter(XmlSerializerOptions options, Type type)
    {
        var converters = options.Converters;
        for (int i = 0; i < converters.Count; i++)
        {
            XmlConverter converter = converters[i];
            if (converter is XmlConverterFactory factory)
            {
                if (factory.CanConvert(type))
                    return true;
            }
            else if (converter.Type == type)
            {
                return true;
            }
        }
        return false;
    }
}
