using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal enum FastScalarKind : byte
{
    None = 0,
    String,
    Boolean,
    Byte,
    SByte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Single,
    Double,
    Decimal,
    Guid,
    DateTime,
    DateTimeOffset,
    TimeSpan,
    ByteArray,
    Enum,
    Char,
    Half,
    Int128,
    UInt128,
    DateOnly,
    TimeOnly,
    XmlHexBinary,
    MemoryByte,
    ReadOnlyMemoryByte,
    Uri,
    Version,
    ExtendedEnum,
    DataContractEnum,
    DataContractDateTimeOffset,
    ExtendedNumeric,
    BigInteger,
    Rune,
    IPAddress,
    IPNetwork,
    IPEndPoint,
    TimeZoneInfo,
    CultureInfo,
    Complex,
    ArraySegmentByte,
    XmlQualifiedName,
    XmlExpandedName
}

internal enum FastPropKind : byte
{
    ScalarElement,
    NestedElement,
    ScalarArray,
    ScalarList,
    NestedArray,
    NestedList,
    LeafConverter,
    ScalarDictionary,
    NestedDictionary,
    CollectionDictionary,
    IgnoredWhenReading,
    ChoiceElement,
    ChoiceCollection,
    ArrayItemRulesCollection
}

internal enum FastChoiceTargetKind : byte
{
    None = 0,
    Scalar = 1,
    Nested = 2,
    LeafConverter = 3,
    Collection = 4,
    Dictionary = 5,
    NestedArrayItemLevel = 6,
}

internal enum FastCollectionKind : byte
{
    None = 0,
    Array = 1,
    ExactList = 2,
    ListInterface = 3,
    ObjectModelCollection = 4,
    HashSet = 5,
    ImmutableArray = 6,
    ReadOnlyCollection = 7,
    FrozenSet = 8,
    Dictionary = 9,
    DictionaryInterface = 10,
    FrozenDictionary = 11,
    ImmutableDictionary = 12,
}

internal enum FastDiscriminatorMode : byte
{
    None = 0,
    XsiType = 1,
    Custom = 2,
}

internal enum FastMemberIgnoreMode : byte
{
    InheritOptions = 0,     // !IsRequired && IgnoreCondition is null
    NeverIgnore = 1,        // IsRequired || IgnoreCondition is XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenReading
    WhenWritingNull = 2,    // !IsRequired && IgnoreCondition == XmlIgnoreCondition.WhenWritingNull
    WhenWritingDefault = 3, // !IsRequired && IgnoreCondition == XmlIgnoreCondition.WhenWritingDefault
    AlwaysOmit = 4,         // !IsRequired && IgnoreCondition == XmlIgnoreCondition.WhenWriting
}

internal static class ReflectionFastCommon
{
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    internal const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static XmlTypeInfo? TryResolveChildTypeInfoNoSideEffects(Type childType, XmlSerializerOptions options, bool allowPreserveInitOnly = false)
    {
        if (options.TryGetCachedTypeInfo(childType, out XmlTypeInfo? cached))
            return cached;
        if (options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            try
            {
                var info = ctx.GetTypeInfo(childType);
                return info?.Type == childType ? info : null;
            }
            catch { return null; }
        }
        if (options.TypeInfoResolver is DataContractXmlTypeInfoResolver dc)
        {
            try { return dc.TryGetTypeInfoNoSideEffects(childType); }
            catch { return null; }
        }
        // An unconfigured cold reflection lookup cannot reproduce PropertyNamingPolicy
        // contracts. Let normal resolution populate the cache without probing user policies.
        if (options.PropertyNamingPolicy is not null ||
            (!allowPreserveInitOnly && options.PreserveInitOnlyPropertyDefaults)) return null;
        if (options.TypeInfoResolver is null)
        {
            if (!XmlSerializerOptions.IsReflectionContractDiscoveryEnabled) return null;
            try
            {
                return (options.PreserveInitOnlyPropertyDefaults || options.InferClosedTypePolymorphism)
                    ? ReflectionXmlTypeInfoResolver.GetTypeInfoWithOptions(childType, options)
                    : ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(childType);
            }
            catch { return null; }
        }
        if (options.TypeInfoResolver is ReflectionXmlTypeInfoResolver r)
        {
            try
            {
                return (options.PreserveInitOnlyPropertyDefaults || options.InferClosedTypePolymorphism)
                    ? ReflectionXmlTypeInfoResolver.GetTypeInfoWithOptions(childType, options)
                    : r.GetTypeInfo(childType);
            }
            catch { return null; }
        }
        return null;
    }

    internal static bool AreConvertersFastPathCompatible(
        XmlSerializerOptions options,
        out bool hasDataContractDateTimeOffsetConverter,
        out bool hasDataContractEnumConverter)
    {
        hasDataContractDateTimeOffsetConverter = false;
        hasDataContractEnumConverter = false;
        IList<XmlConverter> converters = options.Converters;
        int count = converters.Count;
        if (count == 0)
            return true;
        bool sawDto = false;
        bool sawNullDto = false;
        for (int i = 0; i < count; i++)
        {
            XmlConverter c = converters[i];
            if (ReferenceEquals(c, DataContractDateTimeOffsetConverter.Instance))
            {
                sawDto = true;
            }
            else if (ReferenceEquals(c, DataContractNullableDateTimeOffsetConverter.Instance))
            {
                sawNullDto = true;
            }
            else if (ReferenceEquals(c, DataContractEnumConverterFactory.Instance))
            {
                hasDataContractEnumConverter = true;
            }
            else if (!ReferenceEquals(c, DataContractDictionaryConverterFactory.Instance))
            {
                return false;
            }
        }
        if (sawDto != sawNullDto)
            return false;
        hasDataContractDateTimeOffsetConverter = sawDto;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool AnalyzeConverters(
        XmlSerializerOptions options,
        out bool hasDataContractDateTimeOffsetConverter,
        out bool hasDataContractEnumConverter,
        out bool hasCustomConverters)
    {
        uint flags = options.FastPathFlags;
        if ((flags & XmlFastPathOptionFlags.ConvertersSafeForFastPath) == 0)
        {
            hasDataContractDateTimeOffsetConverter = false;
            hasDataContractEnumConverter = false;
            hasCustomConverters = false;
            return false;
        }
        hasDataContractDateTimeOffsetConverter = (flags & XmlFastPathOptionFlags.HasDataContractDateTimeOffset) != 0;
        hasDataContractEnumConverter = (flags & XmlFastPathOptionFlags.HasDataContractEnumConverter) != 0;
        hasCustomConverters = (flags & XmlFastPathOptionFlags.HasCustomConverters) != 0;
        return true;
    }

    internal static bool AnalyzeConvertersCore(
        IList<XmlConverter> converters,
        out bool hasDataContractDateTimeOffsetConverter,
        out bool hasDataContractEnumConverter,
        out bool hasCustomConverters)
    {
        hasDataContractDateTimeOffsetConverter = false;
        hasDataContractEnumConverter = false;
        hasCustomConverters = false;
        int count = converters.Count;
        if (count == 0)
            return true;
        bool sawDto = false;
        bool sawNullDto = false;
        for (int i = 0; i < count; i++)
        {
            XmlConverter c = converters[i];
            if (ReferenceEquals(c, DataContractDateTimeOffsetConverter.Instance))
            {
                sawDto = true;
            }
            else if (ReferenceEquals(c, DataContractNullableDateTimeOffsetConverter.Instance))
            {
                sawNullDto = true;
            }
            else if (ReferenceEquals(c, DataContractEnumConverterFactory.Instance))
            {
                hasDataContractEnumConverter = true;
            }
            else if (!ReferenceEquals(c, DataContractDictionaryConverterFactory.Instance))
            {
                // Direct XmlConverter subclasses outside XmlConverter<T> / XmlConverterFactory can override Type
                // with observable side effects on uncached scans; decline fast path to preserve exact dispatch seams.
                if (c is not XmlConverterFactory && !IsSealedTypedConverter(c))
                    return false;
                hasCustomConverters = true;
            }
        }
        if (sawDto != sawNullDto)
            return false;
        hasDataContractDateTimeOffsetConverter = sawDto;
        return true;
    }

    private static bool IsSealedTypedConverter(XmlConverter converter)
    {
        for (Type? t = converter.GetType().BaseType; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(XmlConverter<>))
                return true;
        }
        return false;
    }

    internal static bool IsBuiltInDataContractFastConverter(XmlConverter converter, Type actualType)
    {
        if (ReferenceEquals(converter, DataContractDateTimeOffsetConverter.Instance) ||
            ReferenceEquals(converter, DataContractNullableDateTimeOffsetConverter.Instance))
        {
            return true;
        }
        Type ct = converter.GetType();
        if (ct.IsGenericType)
        {
            Type def = ct.GetGenericTypeDefinition();
            if ((def == typeof(DataContractEnumConverter<>) || def == typeof(DataContractNullableEnumConverter<>)) &&
                actualType.IsEnum && DataContractFastEnum.IsEligible(actualType))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsEligibleLeafConverter(XmlConverter converter, bool allowElementNode = false) =>
        converter is not IDataContractReferenceAwareConverter &&
        (allowElementNode || converter is not Nodes.XmlElementNodeConverter);

    internal static bool TryFindLeafConverter(XmlPropertyInfo prop, XmlSerializerOptions options, bool allowNested, out XmlConverter? converter)
    {
        if (prop.Converter is { } memberConv)
        {
            converter = memberConv;
            return true;
        }
        return TryFindConverterNoSideEffects(prop.PropertyType, prop.ActualType, options, allowNested, out converter);
    }

    internal static bool TryFindNonFastElementConverter(Type elemType, XmlSerializerOptions options, out bool hasConverter, bool allowNested = true)
    {
        Type actual = Nullable.GetUnderlyingType(elemType) ?? elemType;
        if (!TryFindConverterNoSideEffects(elemType, actual, options, allowNested, out XmlConverter? resolved))
        {
            hasConverter = true;
            return false;
        }
        hasConverter = resolved is not null;
        return true;
    }

    private static bool TryFindConverterNoSideEffects(
        Type type,
        Type actualType,
        XmlSerializerOptions options,
        bool allowNested,
        out XmlConverter? converter)
    {
        converter = null;
        try
        {
            // 1. Check options.Converters and (when reflection discovery is active with null/Reflection resolver)
            //    type-level [XmlConverter]. The 1-arg FindConverter overload never invokes custom IXmlTypeInfoResolver.
            XmlConverter? resolved = options.FindConverter(type);
            if (resolved is not null)
            {
                converter = IsBuiltInDataContractFastConverter(resolved, actualType) ? null : resolved;
                return true;
            }

            // 2. For null / ReflectionXmlTypeInfoResolver, step 1 already checked every converter source.
            IXmlTypeInfoResolver? resolver = options.TypeInfoResolver;
            if (resolver is null or ReflectionXmlTypeInfoResolver)
                return true;

            // 3. Built-in framework types (and enums without [XmlConverter]) never consult TypeInfoResolver for converters.
            if (actualType.IsArray || actualType.IsPointer || actualType.IsByRef || actualType == typeof(object) || actualType == typeof(void))
                return true;
            if (Scalar.IsSupported(actualType) && (!actualType.IsEnum || !actualType.IsDefined(typeof(XmlConverterAttribute), inherit: false)))
                return true;
            if (actualType.IsGenericType)
            {
                string? ns = actualType.Namespace;
                if (string.Equals(ns, "System.Collections.Generic", StringComparison.Ordinal) ||
                    string.Equals(ns, "System.Collections.Immutable", StringComparison.Ordinal) ||
                    string.Equals(ns, "System.Collections.Concurrent", StringComparison.Ordinal) ||
                    string.Equals(ns, "System.Collections.ObjectModel", StringComparison.Ordinal) ||
                    string.Equals(ns, "System.Collections.Frozen", StringComparison.Ordinal))
                    return true;
            }

            // 4. When nested resolution is disallowed (operation-local rootInfo or custom resolver), do not probe resolvers.
            if (!allowNested)
                return false;

            // 5. Already-cached contract in options (no resolver call).
            if (options.TryGetCachedTypeInfo(type, out XmlTypeInfo? cachedDirect))
            {
                converter = cachedDirect.Converter is { } c && !IsBuiltInDataContractFastConverter(c, actualType) ? c : null;
                return true;
            }
            if (actualType != type && options.TryGetCachedTypeInfo(actualType, out XmlTypeInfo? cachedActual))
            {
                converter = cachedActual.Converter is { } c && !IsBuiltInDataContractFastConverter(c, actualType) ? c : null;
                return true;
            }

            // 6. Side-effect-free resolvers only.
            if (resolver is XmlSerializerContext ctx)
            {
                XmlTypeInfo? ctxInfo = ctx.GetTypeInfo(actualType);
                converter = ctxInfo?.Converter is { } c && !IsBuiltInDataContractFastConverter(c, actualType) ? c : null;
                return true;
            }
            if (resolver is DataContractXmlTypeInfoResolver dc)
            {
                XmlTypeInfo? dcInfo = dc.TryGetTypeInfoNoSideEffects(actualType);
                converter = dcInfo?.Converter is { } c && !IsBuiltInDataContractFastConverter(c, actualType) ? c : null;
                return true;
            }

            // 7. Custom IXmlTypeInfoResolver: decline fast path without probing resolver.
            return false;
        }
        catch
        {
            converter = null;
            return false;
        }
    }

    internal static bool IsPreserveDataContractIsReference(XmlSerializerOptions options) =>
        ReferenceEquals(options.ReferenceHandler, XmlReferenceHandler.PreserveDataContractIsReference);

    internal static bool AllowsNestedFastResolution(XmlTypeInfo? rootInfo, XmlSerializerOptions options, bool allowDataContractResolver) =>
        rootInfo is null &&
        (options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or XmlSerializerContext ||
         (allowDataContractResolver && options.TypeInfoResolver is DataContractXmlTypeInfoResolver));

    private static readonly object s_boxTrue = true;
    private static readonly object s_boxFalse = false;
    private static readonly ConditionalWeakTable<Type, object> s_supportedStructCache = [];

    internal static bool IsSupportedStructTypeCached(Type type)
    {
        if (!type.IsValueType || type.IsPrimitive || type.IsEnum)
            return false;
        if (s_supportedStructCache.TryGetValue(type, out object? cached))
            return ReferenceEquals(cached, s_boxTrue);
        bool supported = XmlTypeInfo.IsSupportedStructType(type);
        s_supportedStructCache.AddOrUpdate(type, supported ? s_boxTrue : s_boxFalse);
        return supported;
    }

    internal static class TypedStructInfo<T>
    {
        internal static readonly Type? NullableUnderlying = Nullable.GetUnderlyingType(typeof(T));
        internal static readonly Type ActualType = NullableUnderlying ?? typeof(T);
        internal static readonly bool IsNullable = NullableUnderlying is not null;
        internal static readonly bool IsSupportedStruct = IsSupportedStructTypeCached(ActualType);
    }

    [RequiresUnreferencedCode("Checking async enumerable collection shapes may inspect generic interfaces.")]
    [RequiresDynamicCode("Checking collection shapes may construct generic types at runtime.")]
    internal static bool IsEligibleFastObjectOrPolymorphicType(Type type, XmlSerializerOptions options) =>
        (type.IsClass || type.IsInterface || IsSupportedStructTypeCached(type)) &&
        type != typeof(object) &&
        !type.ContainsGenericParameters &&
        !Scalar.IsSupported(type) &&
        !typeof(IEnumerable).IsAssignableFrom(type) &&
        !options.GetCollection(type).IsAsyncEnumerable;

    [RequiresUnreferencedCode("Checking nested child types may inspect generic interfaces.")]
    [RequiresDynamicCode("Checking nested child types may construct generic types at runtime.")]
    internal static bool IsEligibleNestedObjectOrPolymorphicType(Type type, XmlSerializerOptions options) =>
        (type.IsClass || type.IsInterface || IsSupportedStructTypeCached(type)) &&
        type != typeof(object) &&
        !type.ContainsGenericParameters &&
        !typeof(IEnumerable).IsAssignableFrom(type) &&
        !options.GetCollection(type).IsAsyncEnumerable;

    [RequiresUnreferencedCode("Checking async enumerable collection shapes may inspect generic interfaces.")]
    [RequiresDynamicCode("Checking collection shapes may construct generic types at runtime.")]
    internal static bool IsEligibleFastObjectType(Type type, XmlSerializerOptions options) =>
        (type.IsClass || IsSupportedStructTypeCached(type)) &&
        type != typeof(object) &&
        !type.IsAbstract &&
        !Scalar.IsSupported(type) &&
        !typeof(IEnumerable).IsAssignableFrom(type) &&
        !options.GetCollection(type).IsAsyncEnumerable;

    [RequiresUnreferencedCode("Checking nested child types may inspect generic interfaces.")]
    [RequiresDynamicCode("Checking nested child types may construct generic types at runtime.")]
    internal static bool IsEligibleNestedObjectType(Type type, XmlSerializerOptions options) =>
        (type.IsClass || IsSupportedStructTypeCached(type)) &&
        type != typeof(object) &&
        !type.IsAbstract &&
        !typeof(IEnumerable).IsAssignableFrom(type) &&
        !options.GetCollection(type).IsAsyncEnumerable;

    internal static bool IsGenericValueTupleType(Type type)
    {
        if (!type.IsValueType || !type.IsGenericType)
            return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(ValueTuple<>)
            || def == typeof(ValueTuple<,>)
            || def == typeof(ValueTuple<,,>)
            || def == typeof(ValueTuple<,,,>)
            || def == typeof(ValueTuple<,,,,>)
            || def == typeof(ValueTuple<,,,,,>)
            || def == typeof(ValueTuple<,,,,,,>)
            || def == typeof(ValueTuple<,,,,,,,>);
    }

    internal static FastDiscriminatorMode GetDiscriminatorMode(XmlSerializerOptions options) =>
        options.UseXsiTypeDiscriminator
            ? FastDiscriminatorMode.XsiType
            : options.TypeDiscriminatorAttribute is not null
                ? FastDiscriminatorMode.Custom
                : FastDiscriminatorMode.None;

    internal static string GetDiscriminatorLocalName(XmlSerializerOptions options) =>
        options.TypeDiscriminatorAttribute?.Name ?? "type";

    internal static string GetDiscriminatorNamespace(XmlSerializerOptions options) =>
        options.UseXsiTypeDiscriminator
            ? "http://www.w3.org/2001/XMLSchema-instance"
            : options.TypeDiscriminatorAttribute?.Namespace ?? XmlTypeInfo.DiscriminatorNamespace;

    internal static bool HasPolymorphicContractConflict(
        XmlTypeInfo contract,
        XmlSerializerOptions options,
        out bool hasCaseInsensitiveConflict)
    {
        hasCaseInsensitiveConflict = false;
        try
        {
            if (options.FindConverter(contract.Type, contract) is not null)
                return true;
        }
        catch
        {
            return true;
        }

        string discLocal = GetDiscriminatorLocalName(options);
        string discNs = GetDiscriminatorNamespace(options);
        bool usesNested = options.UsesNestedDiscriminator;
        bool hasCustom = options.TypeDiscriminatorAttribute is not null;
        XmlPropertyInfo[] props = contract.PropertyArray;
        for (int i = 0; i < props.Length; i++)
        {
            XmlPropertyInfo p = props[i];
            if (p.Kind != XmlMemberKind.Attribute) continue;
            if (string.Equals(p.NamespaceUri, discNs, StringComparison.Ordinal))
            {
                if (string.Equals(p.Name, discLocal, StringComparison.Ordinal))
                {
                    if (usesNested || string.Equals(discNs, XmlTypeInfo.DiscriminatorNamespace, StringComparison.Ordinal))
                        return true;
                }
                if (string.Equals(p.Name, discLocal, StringComparison.OrdinalIgnoreCase))
                    hasCaseInsensitiveConflict = true;
            }
            if (hasCustom &&
                string.Equals(p.NamespaceUri, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) &&
                string.Equals(p.Name, "type", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool HasRegisteredDerivedType(XmlTypeInfo polyInfo, Type runtimeType)
    {
        if (polyInfo.DerivedTypes is not { Count: > 0 } derived)
            return false;
        foreach (KeyValuePair<string, XmlTypeInfo> entry in derived)
        {
            if (entry.Value.Type == runtimeType)
                return true;
        }
        return false;
    }

    internal static bool IsEligibleFastTypeInfoCore(
        XmlTypeInfo info,
        bool checkSerializeHandler = false,
        bool checkCallbacks = false,
        bool allowPolymorphic = false,
        bool allowUnion = false) =>
        (allowPolymorphic || info.PolymorphicBase is null) &&
        (allowUnion || !info.IsUnion) &&
        (!checkSerializeHandler || info.SerializeHandler is null) &&
        (!checkCallbacks || !info.HasCallbacks) &&
        info.Converter is null &&
        !info.HasOverflowMembers &&
        !info.HasMixedContent;

    internal static bool IsEligibleFastTypeInfo(
        XmlTypeInfo info,
        Type type,
        XmlSerializerOptions options,
        XmlTypeInfo? converterLookupInfo,
        bool checkSerializeHandler = false,
        bool checkCallbacks = false,
        bool skipRootConverterLookup = false,
        bool allowPolymorphic = false,
        bool allowUnion = false) =>
        IsEligibleFastTypeInfoCore(info, checkSerializeHandler, checkCallbacks, allowPolymorphic, allowUnion) &&
        (skipRootConverterLookup || TryHasNoRootConverter(type, options, converterLookupInfo));

    /// <summary>
    /// Resolves the default XML element name for a typed <c>[XmlArrayItem(typeof(...))]</c> rule without
    /// an explicit <c>ElementName</c>, mirroring <c>XmlSerializer.RootName</c> exactly (arrays -> <c>"Array"</c>,
    /// generic arity stripped, DataContract <c>GetRootName</c>, converter check before type info lookup, fail-closed
    /// when child contract resolution returns <see langword="null"/>).
    /// </summary>
    [RequiresUnreferencedCode("Resolving default XML element names for [XmlArrayItem(typeof(...))] types may inspect metadata.")]
    [RequiresDynamicCode("Resolving default XML element names for [XmlArrayItem(typeof(...))] types may inspect metadata.")]
    internal static bool TryResolveCollectionRuleDefaultName(Type itemType, XmlSerializerOptions options, out string resolvedName)
    {
        resolvedName = string.Empty;
        Type actual = Nullable.GetUnderlyingType(itemType) ?? itemType;

        bool hasConverter;
        try { hasConverter = options.FindConverter(itemType) is not null; }
        catch { return false; }

        bool isCollection = false;
        if (!hasConverter && !Scalar.IsSupported(itemType))
        {
            try { isCollection = options.GetCollection(itemType).ItemType is not null; }
            catch { isCollection = false; }
        }

        if (Scalar.IsSupported(itemType) || hasConverter || isCollection)
        {
            if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider)
            {
                resolvedName = dcProvider.GetRootName(itemType).Name;
                return true;
            }
            string name = actual.Name;
            if (itemType.IsArray) name = "Array";
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick >= 0) name = name[..tick];
            resolvedName = XmlNameCharacters.EncodeLocalName(name);
            return true;
        }

        XmlTypeInfo? info = TryResolveChildTypeInfoNoSideEffects(actual, options, allowPreserveInitOnly: true);
        if (info is null)
            return false;
        resolvedName = info.RootName.Name;
        return true;
    }

    internal static bool TryHasNoRootConverter(Type type, XmlSerializerOptions options, XmlTypeInfo? converterLookupInfo)
    {
        try
        {
            return (converterLookupInfo is null ? options.FindConverter(type) : options.FindConverter(type, converterLookupInfo)) is null;
        }
        catch
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanUseFastWriteOptions(
        XmlSerializerOptions options,
        bool allowDataContractModes,
        bool rejectNamespacePrefixes,
        out bool hasDataContractDateTimeOffsetConverter,
        out bool hasDataContractEnumConverter,
        out bool hasCustomConverters)
    {
        uint flags = options.FastPathFlags;
        if (rejectNamespacePrefixes && (flags & XmlFastPathOptionFlags.HasNamespacePrefixes) != 0)
        {
            hasDataContractDateTimeOffsetConverter = false;
            hasDataContractEnumConverter = false;
            hasCustomConverters = false;
            return false;
        }

        if (allowDataContractModes)
        {
            if ((flags & XmlFastPathOptionFlags.FastWriteDataContractEligible) == 0)
            {
                hasDataContractDateTimeOffsetConverter = false;
                hasDataContractEnumConverter = false;
                hasCustomConverters = false;
                return false;
            }
            hasDataContractDateTimeOffsetConverter = (flags & XmlFastPathOptionFlags.HasDataContractDateTimeOffset) != 0;
            hasDataContractEnumConverter = (flags & XmlFastPathOptionFlags.HasDataContractEnumConverter) != 0;
            hasCustomConverters = (flags & XmlFastPathOptionFlags.HasCustomConverters) != 0;
            return true;
        }

        hasDataContractDateTimeOffsetConverter = false;
        hasDataContractEnumConverter = false;
        hasCustomConverters = false;
        return (flags & XmlFastPathOptionFlags.FastWriteStrictEligible) != 0;
    }

    internal static bool CanUseFastWritePlan(
        ReflectionFastWrite.FastWritePlan plan,
        XmlSerializerOptions options,
        bool allowNested,
        bool hasDataContractDateTimeOffsetConverter,
        bool hasDataContractEnumConverter,
        int extraDepth = 0)
    {
        if (plan.HasNestedChildren && !allowNested) return false;
        if ((plan.HasImmutableArray || plan.HasNonNullableStructProperty) && options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault) return false;
        if (plan.HasDateTimeOffset && plan.UseDataContractDateTimeOffset != hasDataContractDateTimeOffsetConverter) return false;
        if (plan.HasEnums && plan.UseDataContractEnums != hasDataContractEnumConverter) return false;
        if (options.ReferenceHandler is not null && plan.HasIsReference) return false;
        if (plan.IsCyclicGraph)
        {
            if (options.MaxDepth < extraDepth + 1) return false;
        }
        else if (options.MaxDepth < extraDepth + plan.RequiredMaxDepth)
        {
            return false;
        }
        if (options.XmlEdition == Xml10Edition.Fourth && !plan.ValidForFourthEdition) return false;
        if (options.PropertyNameCaseInsensitive && plan.HasDiscriminatorCaseInsensitiveCollision) return false;
        return true;
    }

    internal static bool TryClassifyCollectionType(Type type, out FastCollectionKind kind, out Type elemType)
    {
        if (type.IsSZArray)
        {
            if (type == typeof(byte[]))
            {
                kind = FastCollectionKind.None;
                elemType = null!;
                return false;
            }
            kind = FastCollectionKind.Array;
            elemType = type.GetElementType()!;
            return true;
        }

        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(List<>))
            {
                kind = FastCollectionKind.ExactList;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(IList<>) ||
                def == typeof(ICollection<>) ||
                def == typeof(IEnumerable<>) ||
                def == typeof(IReadOnlyList<>) ||
                def == typeof(IReadOnlyCollection<>))
            {
                kind = FastCollectionKind.ListInterface;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(Collection<>))
            {
                kind = FastCollectionKind.ObjectModelCollection;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(HashSet<>) ||
                def == typeof(ISet<>) ||
                def == typeof(IReadOnlySet<>))
            {
                kind = FastCollectionKind.HashSet;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(ImmutableArray<>))
            {
                kind = FastCollectionKind.ImmutableArray;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(ReadOnlyCollection<>))
            {
                kind = FastCollectionKind.ReadOnlyCollection;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
            if (def == typeof(FrozenSet<>))
            {
                kind = FastCollectionKind.FrozenSet;
                elemType = type.GetGenericArguments()[0];
                return true;
            }
        }

        kind = FastCollectionKind.None;
        elemType = null!;
        return false;
    }

    internal static bool TryClassifyDictionaryType(Type type, out FastCollectionKind kind, out Type valueType)
    {
        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            Type[] args = type.GetGenericArguments();
            if (args.Length == 2 && args[0] == typeof(string))
            {
                if (def == typeof(Dictionary<,>))
                {
                    kind = FastCollectionKind.Dictionary;
                    valueType = args[1];
                    return true;
                }
                if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                {
                    kind = FastCollectionKind.DictionaryInterface;
                    valueType = args[1];
                    return true;
                }
                if (def == typeof(FrozenDictionary<,>))
                {
                    kind = FastCollectionKind.FrozenDictionary;
                    valueType = args[1];
                    return true;
                }
                if (def == typeof(ImmutableDictionary<,>) || def == typeof(IImmutableDictionary<,>))
                {
                    kind = FastCollectionKind.ImmutableDictionary;
                    valueType = args[1];
                    return true;
                }
            }
        }

        kind = FastCollectionKind.None;
        valueType = null!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDictionaryPropKind(FastPropKind kind) =>
        kind is FastPropKind.ScalarDictionary or FastPropKind.NestedDictionary or FastPropKind.CollectionDictionary;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDictionaryCollectionKind(FastCollectionKind kind) =>
        kind is FastCollectionKind.Dictionary or FastCollectionKind.DictionaryInterface
            or FastCollectionKind.FrozenDictionary or FastCollectionKind.ImmutableDictionary;

    internal static bool IsGenuineBclFrozenSet(Type runtimeType)
    {
        if (runtimeType.Assembly != typeof(FrozenSet<>).Assembly)
            return false;
        for (Type? cur = runtimeType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(FrozenSet<>))
                return true;
        }
        return false;
    }

    internal static bool IsGenuineBclFrozenDictionary(Type runtimeType)
    {
        if (runtimeType.Assembly != typeof(FrozenDictionary<,>).Assembly)
            return false;
        for (Type? cur = runtimeType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))
                return true;
        }
        return false;
    }

    internal static bool IsGenuineFastRuntimeDictionary(object value)
    {
        Type runtimeType = value.GetType();
        if (runtimeType.IsGenericType)
        {
            Type def = runtimeType.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) || def == typeof(ImmutableDictionary<,>))
                return true;
        }
        return IsGenuineBclFrozenDictionary(runtimeType);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Only checks whether GetHashCode/Equals/IEquatable<T> are overridden from System.Object on JIT purity path.")]
    internal static bool HasDefaultObjectEquality(Type type)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return false;
        if (type.GetMethod(nameof(object.GetHashCode), Type.EmptyTypes)?.DeclaringType != typeof(object) ||
            type.GetMethod(nameof(object.Equals), [typeof(object)])?.DeclaringType != typeof(object))
        {
            return false;
        }
        foreach (Type iface in type.GetInterfaces())
        {
            if (iface.IsGenericType &&
                iface.GetGenericTypeDefinition() == typeof(IEquatable<>) &&
                iface.GetGenericArguments()[0] == type)
            {
                return false;
            }
        }
        return true;
    }

    internal static bool HasDisallowedRootConverter(
        Type type,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        FastScalarKind scalarKind)
    {
        XmlConverter? conv = options.FindConverter(type, rootInfo);
        if (conv is null) return false;
        if (scalarKind == FastScalarKind.DataContractDateTimeOffset &&
            (ReferenceEquals(conv, DataContractDateTimeOffsetConverter.Instance) ||
             ReferenceEquals(conv, DataContractNullableDateTimeOffsetConverter.Instance)))
        {
            return false;
        }
        return true;
    }

    internal static bool TryResolveFastRootScalarOrCollectionName(
        Type type,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool isWrite,
        out string rootName,
        out string rootNs,
        out bool valid4e,
        FastScalarKind scalarKind = FastScalarKind.None)
    {
        rootName = string.Empty;
        rootNs = string.Empty;
        valid4e = false;

        if (rootInfo is not null)
        {
            if (rootInfo.Type != type ||
                rootInfo.IsReference ||
                rootInfo.PolymorphicBase is not null ||
                rootInfo.DerivedTypes is not null ||
                rootInfo.IsUnion ||
                rootInfo.HasCallbacks ||
                rootInfo.UnmappedMemberHandling is not null ||
                rootInfo.Converter is not null ||
                (isWrite && rootInfo.SerializeHandler is not null) ||
                HasDisallowedRootConverter(type, options, rootInfo, scalarKind))
            {
                return false;
            }
            rootName = rootInfo.RootName.Name;
            rootNs = rootInfo.RootName.Namespace;
        }
        else
        {
            if (options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext))
                return false;
            if (HasDisallowedRootConverter(type, options, rootInfo: null, scalarKind))
                return false;
            if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider)
            {
                XmlExpandedName dcName = dcProvider.GetRootName(type);
                rootName = dcName.Name;
                rootNs = dcName.Namespace;
            }
            else
            {
                string name = (Nullable.GetUnderlyingType(type) ?? type).Name;
                if (type.IsArray) name = "Array";
                int tick = name.IndexOf('`', StringComparison.Ordinal);
                if (tick >= 0) name = name[..tick];
                rootName = XmlNameCharacters.EncodeLocalName(name);
                rootNs = string.Empty;
            }
        }

        return IsSafeName(rootName, out valid4e) && IsSafeNamespace(rootNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CanUseFastReadOptions(
        XmlSerializerOptions options,
        out bool hasDataContractDateTimeOffsetConverter,
        out bool hasDataContractEnumConverter,
        out bool hasCustomConverters)
    {
        uint flags = options.FastPathFlags;
        if ((flags & XmlFastPathOptionFlags.FastReadEligible) == 0)
        {
            hasDataContractDateTimeOffsetConverter = false;
            hasDataContractEnumConverter = false;
            hasCustomConverters = false;
            return false;
        }
        hasDataContractDateTimeOffsetConverter = (flags & XmlFastPathOptionFlags.HasDataContractDateTimeOffset) != 0;
        hasDataContractEnumConverter = (flags & XmlFastPathOptionFlags.HasDataContractEnumConverter) != 0;
        hasCustomConverters = (flags & XmlFastPathOptionFlags.HasCustomConverters) != 0;
        return true;
    }

    internal static bool CanUseFastReadPlan(
        ReflectionFastRead.FastReadPlan plan,
        XmlSerializerOptions options,
        bool allowNested,
        bool hasDataContractDateTimeOffsetConverter,
        bool hasDataContractEnumConverter)
    {
        if (plan.HasNestedChildren && !allowNested) return false;
        if (plan.HasDateTimeOffset && plan.UseDataContractDateTimeOffset != hasDataContractDateTimeOffsetConverter) return false;
        if (plan.HasEnums && plan.UseDataContractEnums != hasDataContractEnumConverter) return false;
        if (options.PreservesReferences && plan.HasIsReference) return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !plan.ValidForFourthEdition) return false;
        if (options.PropertyNameCaseInsensitive && (plan.HasCaseInsensitiveCollisionInGraph || plan.HasDiscriminatorCaseInsensitiveCollision)) return false;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsReferenceScalar(FastScalarKind kind) =>
        kind is FastScalarKind.String or FastScalarKind.ByteArray or FastScalarKind.Uri or FastScalarKind.Version
            or FastScalarKind.IPAddress or FastScalarKind.IPEndPoint or FastScalarKind.TimeZoneInfo
            or FastScalarKind.CultureInfo or FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsVariableLengthScalar(FastScalarKind kind) =>
        kind is FastScalarKind.String or FastScalarKind.ByteArray or FastScalarKind.Uri
            or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.XmlHexBinary
            or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum
            or FastScalarKind.BigInteger or FastScalarKind.TimeZoneInfo or FastScalarKind.CultureInfo
            or FastScalarKind.ArraySegmentByte or FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsQualifiedNameScalar(FastScalarKind kind) =>
        kind is FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName;

    internal static FastScalarKind GetScalarKind(Type type, bool useDataContractEnums = false, bool useDataContractDateTimeOffset = false)
    {
        if (type == typeof(string)) return FastScalarKind.String;
        if (type == typeof(bool)) return FastScalarKind.Boolean;
        if (type == typeof(byte)) return FastScalarKind.Byte;
        if (type == typeof(sbyte)) return FastScalarKind.SByte;
        if (type == typeof(short)) return FastScalarKind.Int16;
        if (type == typeof(ushort)) return FastScalarKind.UInt16;
        if (type == typeof(int)) return FastScalarKind.Int32;
        if (type == typeof(uint)) return FastScalarKind.UInt32;
        if (type == typeof(long)) return FastScalarKind.Int64;
        if (type == typeof(ulong)) return FastScalarKind.UInt64;
        if (type == typeof(float)) return FastScalarKind.Single;
        if (type == typeof(double)) return FastScalarKind.Double;
        if (type == typeof(decimal)) return FastScalarKind.Decimal;
        if (type == typeof(Guid)) return FastScalarKind.Guid;
        if (type == typeof(DateTime)) return FastScalarKind.DateTime;
        if (type == typeof(DateTimeOffset)) return useDataContractDateTimeOffset ? FastScalarKind.DataContractDateTimeOffset : FastScalarKind.DateTimeOffset;
        if (type == typeof(TimeSpan)) return FastScalarKind.TimeSpan;
        if (type == typeof(byte[])) return FastScalarKind.ByteArray;
        if (type == typeof(char)) return FastScalarKind.Char;
        if (type == typeof(Half)) return FastScalarKind.Half;
        if (type == typeof(Int128)) return FastScalarKind.Int128;
        if (type == typeof(UInt128)) return FastScalarKind.UInt128;
        if (type == typeof(DateOnly)) return FastScalarKind.DateOnly;
        if (type == typeof(TimeOnly)) return FastScalarKind.TimeOnly;
        if (type == typeof(XmlHexBinary)) return FastScalarKind.XmlHexBinary;
        if (type == typeof(Memory<byte>)) return FastScalarKind.MemoryByte;
        if (type == typeof(ReadOnlyMemory<byte>)) return FastScalarKind.ReadOnlyMemoryByte;
        if (type == typeof(Uri)) return FastScalarKind.Uri;
        if (type == typeof(Version)) return FastScalarKind.Version;
        if (type == typeof(BigInteger)) return FastScalarKind.BigInteger;
        if (type == typeof(Rune)) return FastScalarKind.Rune;
        if (type == typeof(IPAddress)) return FastScalarKind.IPAddress;
        if (type == typeof(IPNetwork)) return FastScalarKind.IPNetwork;
        if (type == typeof(IPEndPoint)) return FastScalarKind.IPEndPoint;
        if (type == typeof(TimeZoneInfo)) return FastScalarKind.TimeZoneInfo;
        if (type == typeof(CultureInfo)) return FastScalarKind.CultureInfo;
        if (type == typeof(Complex)) return FastScalarKind.Complex;
        if (type == typeof(ArraySegment<byte>)) return FastScalarKind.ArraySegmentByte;
        if (type == typeof(XmlQualifiedName)) return FastScalarKind.XmlQualifiedName;
        if (type == typeof(XmlExpandedName)) return FastScalarKind.XmlExpandedName;
        if (NumericCompat.IsExtendedNumeric(type)) return FastScalarKind.ExtendedNumeric;
        if (type.IsEnum && !type.IsDefined(typeof(XmlConverterAttribute), inherit: false))
        {
            if (useDataContractEnums)
                return DataContractFastEnum.IsEligible(type) ? FastScalarKind.DataContractEnum : FastScalarKind.None;
            if (Scalar.TryIsFastPathEligibleEnum(type))
                return FastScalarKind.Enum;
            if (Scalar.TryIsExtendedFastPathEnum(type))
                return FastScalarKind.ExtendedEnum;
        }
        return FastScalarKind.None;
    }

    internal static bool IsSafeName(string name, out bool valid4e)
    {
        valid4e = false;
        if (string.IsNullOrEmpty(name) || !XmlNameCharacters.IsNCName(name.AsSpan())) return false;
        valid4e = XmlNameCharacters.IsFourthEditionNCName(name);
        return true;
    }

    internal static bool IsSafeNamespace(string ns)
    {
        if (ns.Length == 0) return true;
        if (string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal) ||
            string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
            return false;
        ReadOnlySpan<char> span = ns.AsSpan();
        if (!span.ContainsAnyExceptInRange('\x20', '\uD7FF'))
            return true;
        return !span.ContainsAnyInRange('\0', '\x1F') &&
               !span.ContainsAnyInRange('\uD800', '\uDFFF') &&
               !span.ContainsAny('\uFFFE', '\uFFFF');
    }
}
