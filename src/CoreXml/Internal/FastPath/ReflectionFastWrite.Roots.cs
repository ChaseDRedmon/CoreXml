using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private delegate void RootCollectionCompactWriter(
        FastWriteProp prop, object value, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault);

    private sealed class FastRootWriteEntry
    {
        internal readonly bool IsScalar;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasDateTimeOffset;
        internal readonly bool UseDataContractDateTimeOffset;
        internal readonly bool HasEnums;
        internal readonly bool UseDataContractEnums;
        internal readonly bool HasIsReference;
        internal readonly bool HasImmutableArray;
        internal readonly bool HasNonNullableStructProperty;
        internal readonly bool HasDictionaries;
        internal readonly bool HasTextProp;
        internal readonly bool AllAutoProperties;
        internal readonly bool HasRequiredAttributesWithCustomGetter;
        internal readonly bool HasPolymorphismInGraph;
        internal readonly bool IsCyclicGraph;
        internal readonly bool HasDiscriminatorCaseInsensitiveCollision;
        internal readonly FastWriteProp Prop;
        internal readonly RootCollectionCompactWriter? CompactCollectionWriter;
        internal readonly PrefixBindingTable? RootPrefixes;
        internal readonly byte[]? PrefixedRootOpenPrefix;
        internal readonly byte[]? PrefixedRootHoistedDecls;
        internal readonly byte[]? PrefixedRootDeferredDecl;
        internal readonly byte[]? PrefixedRootCloseTag;
        internal readonly byte[]? PrefixedRootNilAttrs;

        internal FastRootWriteEntry(
            bool isScalar,
            bool valid4e,
            int requiredMaxDepth,
            bool hasDateTimeOffset,
            bool useDataContractDateTimeOffset,
            bool hasEnums,
            bool useDataContractEnums,
            bool hasIsReference,
            bool hasImmutableArray,
            bool hasTextProp,
            bool allAutoProperties,
            FastWriteProp prop,
            RootCollectionCompactWriter? compactCollectionWriter,
            PrefixBindingTable? rootPrefixes = null,
            bool hasDictionaries = false,
            bool hasNonNullableStructProperty = false,
            bool hasPolymorphismInGraph = false,
            bool isCyclicGraph = false,
            bool hasDiscriminatorCaseInsensitiveCollision = false,
            bool hasRequiredAttributesWithCustomGetter = false)
        {
            IsScalar = isScalar;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasDateTimeOffset = hasDateTimeOffset;
            UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
            HasEnums = hasEnums;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            HasImmutableArray = hasImmutableArray;
            HasNonNullableStructProperty = hasNonNullableStructProperty;
            HasDictionaries = hasDictionaries;
            HasTextProp = hasTextProp;
            AllAutoProperties = allAutoProperties;
            HasRequiredAttributesWithCustomGetter = hasRequiredAttributesWithCustomGetter;
            HasPolymorphismInGraph = hasPolymorphismInGraph;
            IsCyclicGraph = isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCaseInsensitiveCollision;
            Prop = prop;
            CompactCollectionWriter = compactCollectionWriter;
            RootPrefixes = rootPrefixes;
            if (rootPrefixes is not null)
            {
                string rootQName = rootPrefixes.RootStartPrefix.Length != 0
                    ? rootPrefixes.RootStartPrefix + ":" + prop.Name
                    : prop.Name;
                PrefixedRootOpenPrefix = Encoding.UTF8.GetBytes("<" + rootQName);
                PrefixedRootHoistedDecls = rootPrefixes.RootHoistedDecls.Length == 0 ? [] : Encoding.UTF8.GetBytes(rootPrefixes.RootHoistedDecls);
                PrefixedRootDeferredDecl = rootPrefixes.RootDeferredDecl.Length == 0 ? [] : Encoding.UTF8.GetBytes(rootPrefixes.RootDeferredDecl);
                PrefixedRootCloseTag = Encoding.UTF8.GetBytes("</" + rootQName + ">");
                PrefixedRootNilAttrs = Encoding.UTF8.GetBytes(rootPrefixes.XsiPrebound
                    ? " xsi:nil=\"true\""
                    : " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\"");
            }
        }
    }

    private static readonly ConcurrentDictionary<(Type Type, bool IsDataContract, bool UseDcEnums, bool UseDcDto), FastRootWriteEntry?> s_rootScalarWriteCache = new();
    private static readonly ConditionalWeakTable<XmlSerializerContext, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_contextRootCollectionWriteCache = [];
    private static readonly ConditionalWeakTable<DataContractXmlTypeInfoResolver, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_dcRootCollectionWriteCache = [];
    private static readonly ConditionalWeakTable<XmlSerializerOptions, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_optionsScopedRootCollectionWriteCache = [];
    private static readonly ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object> s_globalRootCollectionWriteCache = new();

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootWriteEntry? GetOrBuildCachedRootCollectionWriteEntry(
        ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object> cache,
        Type type,
        FastCollectionKind colKind,
        Type elemType,
        bool isDictionary,
        XmlSerializerOptions options,
        bool hasDcEnum,
        bool hasDcDto,
        bool optionsScoped = false)
    {
        var key = (type, hasDcEnum, hasDcDto);
        if (cache.TryGetValue(key, out object? cached))
            return ReferenceEquals(cached, s_ineligibleSentinel) ? null : (FastRootWriteEntry)cached;

        FastRootWriteEntry? built = isDictionary
            ? BuildRootDictionaryWriteEntry(type, colKind, elemType, options, rootInfo: null, hasDcEnum, hasDcDto, out bool cacheable, optionsScoped)
            : BuildRootCollectionWriteEntry(type, colKind, elemType, options, rootInfo: null, hasDcEnum, hasDcDto, out cacheable, optionsScoped);
        if (cacheable)
        {
            object toCache = (object?)built ?? s_ineligibleSentinel;
            if (!cache.TryAdd(key, toCache) && cache.TryGetValue(key, out object? winner))
                return ReferenceEquals(winner, s_ineligibleSentinel) ? null : (FastRootWriteEntry)winner;
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TrySerializeRootScalarOrCollectionToBytes(
        object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out byte[]? bytes)
    {
        bytes = null;
        if (!TryGetEligibleRootWriteEntry(value, type, options, rootInfo, requireCountableForStreaming: false, out FastRootWriteEntry? entry))
            return false;

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootScalarOrCollection(entry!, value, options, ref sb))
                return false;
            bytes = sb.ToArray();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TrySerializeRootScalarOrCollectionToString(
        object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out string? xml)
    {
        xml = null;
        if (!TryGetEligibleRootWriteEntry(value, type, options, rootInfo, requireCountableForStreaming: false, out FastRootWriteEntry? entry))
            return false;

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootScalarOrCollection(entry!, value, options, ref sb))
                return false;
            xml = sb.ToUtf16String();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TrySerializeRootScalarOrCollectionToStream(
        Stream stream, object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, bool allowCollections)
    {
        if (!TryGetEligibleRootWriteEntry(value, type, options, rootInfo, requireCountableForStreaming: true, out FastRootWriteEntry? entry))
            return false;
        if (!entry!.IsScalar && !allowCollections)
            return false;

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootScalarOrCollection(entry, value, options, ref sb))
                return false;
            stream.Write(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TrySerializeRootScalarOrCollectionToBufferWriter(
        object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, IBufferWriter<byte> destination)
    {
        if (!TryGetEligibleRootWriteEntry(value, type, options, rootInfo, requireCountableForStreaming: true, out FastRootWriteEntry? entry))
        {
            return false;
        }

        int initialHint = destination is ArrayBufferWriter<byte> { Capacity: 0 } ? 512 : 0;
        Span<byte> destSpan = destination.GetSpan(initialHint);
        if (destSpan.IsEmpty)
            return TrySerializeRootScalarOrCollectionToBufferWriterFallback(entry!, value, options, destination);
        if (destination is XmlPooledBufferWriter { ZeroBuffersOnDispose: true } pooled)
            pooled.RecordScratchExtent(destSpan.Length);
        var sb = new FastUtf8Buffer(destSpan);
        bool committed = false;
        try
        {
            if (!TryWriteRootScalarOrCollection(entry!, value, options, ref sb))
                return false;
            if (!sb.HasGrown)
                destination.Advance(sb.Length);
            else
                sb.CopyTo(destination);
            committed = true;
            return true;
        }
        finally
        {
            if (committed) sb.Dispose();
            else sb.AbortAndDispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializeRootScalarOrCollectionToBufferWriterFallback(
        FastRootWriteEntry entry, object? value, XmlSerializerOptions options, IBufferWriter<byte> destination)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan(), zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootScalarOrCollection(entry, value, options, ref sb))
                return false;
            sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static bool TryWriteRootScalarOrCollection(
        FastRootWriteEntry entry, object? value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        FastWriteProp p = entry.Prop;
        var scope = new QNameWriteScope(
            entry.RootPrefixes,
            options.XmlEdition,
            xsiInScope: entry.RootPrefixes is not null && entry.RootPrefixes.XsiPrebound,
            historyCount: entry.RootPrefixes?.History.Length ?? 1);

        if (entry.IsScalar && entry.RootPrefixes is { } rp)
        {
            sb.WriteBytes(entry.PrefixedRootOpenPrefix!);
            if (entry.PrefixedRootHoistedDecls!.Length != 0) sb.WriteBytes(entry.PrefixedRootHoistedDecls);
            if (value is null)
            {
                sb.WriteBytes(entry.PrefixedRootNilAttrs!);
                if (entry.PrefixedRootDeferredDecl!.Length != 0) sb.WriteBytes(entry.PrefixedRootDeferredDecl);
                sb.Write(" />"u8);
                return true;
            }
            if (ReflectionFastCommon.IsQualifiedNameScalar(p.Scalar))
            {
                UnpackQualifiedName(value, out string localName, out string ns, out bool isEmpty);
                if (isEmpty)
                {
                    if (entry.PrefixedRootDeferredDecl!.Length != 0) sb.WriteBytes(entry.PrefixedRootDeferredDecl);
                    sb.Write(" />"u8);
                    return true;
                }
                FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
                string? qPfx = scope.TryLookupPrefix(ns, rp.RootDefaultNamespace);
                if (qPfx is null)
                {
                    int synIdx = 0;
                    qPfx = scope.AllocateSyntheticPrefix(ref synIdx);
                    sb.Write(" xmlns:"u8);
                    sb.WriteUtf8Name(qPfx);
                    sb.Write("=\""u8);
                    FastXmlEscape.WriteAttribute(ref sb, ns);
                    sb.WriteByte((byte)'"');
                }
                if (entry.PrefixedRootDeferredDecl!.Length != 0) sb.WriteBytes(entry.PrefixedRootDeferredDecl);
                sb.WriteByte((byte)'>');
                if (qPfx.Length != 0)
                {
                    sb.WriteUtf8Name(qPfx);
                    sb.WriteByte((byte)':');
                }
                sb.WriteUtf8Name(localName);
                sb.WriteBytes(entry.PrefixedRootCloseTag!);
                return true;
            }
            if (entry.PrefixedRootDeferredDecl!.Length != 0) sb.WriteBytes(entry.PrefixedRootDeferredDecl);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            int bodyStart = sb.Length;
            WriteScalarValue(p.Scalar, value, ref sb);
            if (sb.Length > bodyStart)
            {
                sb.WriteBytes(entry.PrefixedRootCloseTag!);
            }
            else
            {
                sb.Length = tagEnd;
                sb.Write(" />"u8);
            }
            return true;
        }

        bool sameNs = p.NamespaceUri.Length == 0;
        if (value is null)
        {
            sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return true;
        }

        if (entry.IsScalar)
        {
            WriteScalarElementInterpreted(p, sameNs, value, ref sb, ref scope, parentNs: p.NamespaceUri, depth: 0, options: options, indented: options.WriteIndented);
            return !scope.DeclinedCollision;
        }

        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        if (!options.WriteIndented && entry.CompactCollectionWriter is { } compactWriter)
        {
            compactWriter(p, value, ref sb, options, ignoreNull, ignoreDefault);
            return !sb.Declined;
        }

        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
        {
            WriteDictionaryProperty(p, value, ref sb, parentNs: string.Empty, depth: -1, options, indented: options.WriteIndented, ignoreNull, ignoreDefault, ref scope);
            return !scope.DeclinedCollision && !sb.Declined;
        }

        WriteCollectionProperty(p, value, ref sb, parentNs: string.Empty, depth: -1, options, indented: options.WriteIndented, ignoreNull, ignoreDefault, ref scope);
        return !scope.DeclinedCollision && !sb.Declined;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligibleRootWriteEntry(
        object? value,
        Type type,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool requireCountableForStreaming,
        out FastRootWriteEntry? entry)
    {
        entry = null;
        if (!ReflectionFastCommon.CanUseFastWriteOptions(
                options,
                allowDataContractModes: true,
                rejectNamespacePrefixes: false,
                out bool hasDcDto,
                out bool hasDcEnum,
                out bool hasCustomConverters))
        {
            return false;
        }

        bool canBeNull = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
        if (value is null && !canBeNull)
            return false;

        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        FastScalarKind rootScalar = ReflectionFastCommon.GetScalarKind(actualType, hasDcEnum, hasDcDto);
        if (rootScalar != FastScalarKind.None)
        {
            if (hasCustomConverters)
                return false;
            if (value is not null &&
                value.GetType() != actualType &&
                !(actualType == typeof(IPAddress) && value is IPAddress && value.GetType().IsNested && value.GetType().DeclaringType == typeof(IPAddress)))
            {
                return false;
            }

            FastRootWriteEntry? resolvedScalar;
            if (options.HasNamespacePrefixes)
            {
                if (rootScalar == FastScalarKind.DataContractDateTimeOffset)
                    return false;
                if (options.FrozenNamespaces is not { Count: > 0 } frozenNs)
                    return false;
                if (rootInfo is null &&
                    (options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext) ||
                     ReflectionFastCommon.HasDisallowedRootConverter(type, options, rootInfo: null, rootScalar)))
                    return false;
                resolvedScalar = BuildRootScalarWriteEntry(type, actualType, rootScalar, options, rootInfo, hasDcEnum, hasDcDto, frozenNs);
            }
            else if (rootInfo is null)
            {
                if (options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext))
                    return false;
                if (ReflectionFastCommon.HasDisallowedRootConverter(type, options, rootInfo: null, rootScalar))
                    return false;
                bool isDc = options.TypeInfoResolver is IDataContractMetadataProvider;
                resolvedScalar = s_rootScalarWriteCache.GetOrAdd(
                    (type, isDc, hasDcEnum, hasDcDto),
                    _ => BuildRootScalarWriteEntry(type, actualType, rootScalar, options, rootInfo: null, hasDcEnum, hasDcDto, frozenNs: null));
            }
            else
            {
                resolvedScalar = BuildRootScalarWriteEntry(type, actualType, rootScalar, options, rootInfo, hasDcEnum, hasDcDto, frozenNs: null);
            }

            if (resolvedScalar is null)
                return false;
            if (options.XmlEdition == Xml10Edition.Fourth && !resolvedScalar.ValidForFourthEdition)
                return false;
            if (options.MaxDepth < resolvedScalar.RequiredMaxDepth)
                return false;
            entry = resolvedScalar;
            return true;
        }

        if (options.HasNamespacePrefixes)
            return false;

        if (Scalar.IsSupported(type) || Scalar.IsSupported(actualType))
            return false;

        bool isDictionary = false;
        if (!ReflectionFastCommon.TryClassifyCollectionType(type, out FastCollectionKind colKind, out Type elemType))
        {
            if (!ReflectionFastCommon.TryClassifyDictionaryType(type, out colKind, out elemType))
                return false;
            isDictionary = true;
        }

        if (isDictionary && requireCountableForStreaming && options.DictionaryKeyPolicy is not null)
            return false;

        if (value is not null)
        {
            if (!type.IsInstanceOfType(value))
                return false;
            if (isDictionary)
            {
                if (!ReflectionFastCommon.IsGenuineFastRuntimeDictionary(value))
                    return false;
            }
            else if (requireCountableForStreaming)
            {
                if (colKind is FastCollectionKind.ObjectModelCollection or FastCollectionKind.ReadOnlyCollection)
                    return false;
                if (colKind == FastCollectionKind.ImmutableArray)
                {
                    try { _ = ((ICollection)value).Count; }
                    catch (InvalidOperationException) { return false; }
                }
                else if (colKind == FastCollectionKind.FrozenSet)
                {
                    if (!ReflectionFastCommon.IsGenuineBclFrozenSet(value.GetType()))
                        return false;
                }
                else if (!value.GetType().IsSZArray &&
                         !(value.GetType().IsGenericType &&
                           (value.GetType().GetGenericTypeDefinition() == typeof(List<>) ||
                            value.GetType().GetGenericTypeDefinition() == typeof(HashSet<>))) &&
                         !ReflectionFastCommon.IsGenuineBclFrozenSet(value.GetType()))
                {
                    return false;
                }
            }
        }

        bool needsOptionsScopedRootCol = options.UsesNestedDiscriminator ||
            options.InferClosedTypePolymorphism ||
            options.UnionClassifiers.Count > 0 ||
            options.PropertyNameCaseInsensitive ||
            hasCustomConverters ||
            options.UseCollectionPropertyNameAsItemName ||
            options.PropertyNamingPolicy is not null ||
            options.PreserveInitOnlyPropertyDefaults;
        bool canCacheRootCol = rootInfo is null &&
            !needsOptionsScopedRootCol &&
            options.FindConverter(type, rootInfo: null) is null;
        bool canCacheOptionsScopedRootCol = rootInfo is null &&
            needsOptionsScopedRootCol &&
            options.IsReadOnly &&
            options.PropertyNamingPolicy is null &&
            !options.PreserveInitOnlyPropertyDefaults &&
            options.FindConverter(type, rootInfo: null) is null;

        FastRootWriteEntry? resolvedCol;
        if (canCacheOptionsScopedRootCol)
        {
            resolvedCol = GetOrBuildCachedRootCollectionWriteEntry(
                s_optionsScopedRootCollectionWriteCache.GetOrCreateValue(options), type, colKind, elemType, isDictionary, options, hasDcEnum, hasDcDto, optionsScoped: true);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            resolvedCol = GetOrBuildCachedRootCollectionWriteEntry(
                s_contextRootCollectionWriteCache.GetOrCreateValue(ctx), type, colKind, elemType, isDictionary, options, hasDcEnum, hasDcDto);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is DataContractXmlTypeInfoResolver dcResolver)
        {
            resolvedCol = GetOrBuildCachedRootCollectionWriteEntry(
                s_dcRootCollectionWriteCache.GetOrCreateValue(dcResolver), type, colKind, elemType, isDictionary, options, hasDcEnum, hasDcDto);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver)
        {
            resolvedCol = GetOrBuildCachedRootCollectionWriteEntry(
                s_globalRootCollectionWriteCache, type, colKind, elemType, isDictionary, options, hasDcEnum, hasDcDto);
        }
        else
        {
            resolvedCol = isDictionary
                ? BuildRootDictionaryWriteEntry(type, colKind, elemType, options, rootInfo, hasDcEnum, hasDcDto, out _)
                : BuildRootCollectionWriteEntry(type, colKind, elemType, options, rootInfo, hasDcEnum, hasDcDto, out _);
        }

        if (resolvedCol is null)
            return false;
        if (resolvedCol.HasDateTimeOffset && resolvedCol.UseDataContractDateTimeOffset != hasDcDto)
            return false;
        if (resolvedCol.HasEnums && resolvedCol.UseDataContractEnums != hasDcEnum)
            return false;
        if (options.ReferenceHandler is not null && resolvedCol.HasIsReference)
            return false;
        if ((resolvedCol.HasImmutableArray || resolvedCol.HasNonNullableStructProperty) && options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault)
            return false;
        if (resolvedCol.HasDiscriminatorCaseInsensitiveCollision && options.PropertyNameCaseInsensitive)
            return false;
        if (options.MaxDepth < (resolvedCol.IsCyclicGraph ? 1 : resolvedCol.RequiredMaxDepth))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !resolvedCol.ValidForFourthEdition)
            return false;
        if (requireCountableForStreaming && !resolvedCol.AllAutoProperties)
            return false;
        if (requireCountableForStreaming && resolvedCol.HasDictionaries && options.DictionaryKeyPolicy is not null)
            return false;

        entry = resolvedCol;
        return true;
    }

    private static FastRootWriteEntry? BuildRootScalarWriteEntry(
        Type type,
        Type actualType,
        FastScalarKind scalarKind,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool useDcEnums,
        bool useDcDto,
        XmlSerializerNamespaces? frozenNs)
    {
        if (!ReflectionFastCommon.TryResolveFastRootScalarOrCollectionName(
                type, options, rootInfo, isWrite: true, out string rootName, out string rootNs, out bool valid4e, scalarKind))
        {
            return null;
        }

        PrefixBindingTable? rootPrefixes = null;
        if (frozenNs is not null)
        {
            rootPrefixes = PrefixBindingTable.TryCreate(frozenNs, rootNs);
            if (rootPrefixes is null) return null;
            valid4e &= rootPrefixes.ValidForFourthEdition;
        }

        bool isNullable = Nullable.GetUnderlyingType(type) is not null;
        bool hasDto = scalarKind is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
        bool hasEnums = scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
        var prop = new FastWriteProp(
            FastPropKind.ScalarElement,
            scalarKind,
            isNullable,
            static o => o,
            autoProp: null,
            clrField: null,
            actualType: actualType,
            memberType: type,
            name: rootName,
            namespaceUri: rootNs,
            childPlan: null,
            itemName: "Item",
            itemNs: string.Empty,
            literalBase: 0,
            ignoreMode: FastMemberIgnoreMode.NeverIgnore);

        return new FastRootWriteEntry(
            isScalar: true,
            valid4e: valid4e,
            requiredMaxDepth: scalarKind == FastScalarKind.DataContractDateTimeOffset ? 2 : 1,
            hasDateTimeOffset: hasDto,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: hasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: false,
            hasImmutableArray: false,
            hasTextProp: false,
            allAutoProperties: true,
            prop: prop,
            compactCollectionWriter: null,
            rootPrefixes: rootPrefixes);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootWriteEntry? BuildRootCollectionWriteEntry(
        Type type,
        FastCollectionKind colKind,
        Type elemType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool useDcEnums,
        bool useDcDto,
        out bool cacheable,
        bool optionsScopedCache = false)
    {
        cacheable = true;
        if (!ReflectionFastCommon.TryResolveFastRootScalarOrCollectionName(
                type, options, rootInfo, isWrite: true, out string rootName, out string rootNs, out bool valid4e))
        {
            return null;
        }

        if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter) || hasElemConverter)
            return null;

        string itemName = "Item";
        string itemNs = string.Empty;
        if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
            dcProvider.TryGetCollectionItemInfo(type, elemType, out string dcItemName, out string dcItemNs))
        {
            itemName = dcItemName;
            itemNs = dcItemNs;
        }

        if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs))
            return null;
        valid4e &= item4e;

        bool isArray = colKind == FastCollectionKind.Array;
        Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
        bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
        FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDcEnums, useDcDto);
        if (itemScalar != FastScalarKind.None)
        {
            bool hasDto = itemScalar is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
            bool hasEnums = itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
            var prop = new FastWriteProp(
                isArray ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                itemScalar,
                nullableItem,
                static o => o,
                autoProp: null,
                clrField: null,
                actualType: type,
                memberType: type,
                name: rootName,
                namespaceUri: rootNs,
                childPlan: null,
                itemName: itemName,
                itemNs: itemNs,
                literalBase: 0,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore,
                collectionKind: colKind,
                itemType: elemType);

            RootCollectionCompactWriter? compact = RuntimeFeature.IsDynamicCodeSupported
                ? TryBindScalarRootCollectionWriter(colKind, itemScalar, elemType, actualItem, nullableItem)
                : null;

            return new FastRootWriteEntry(
                isScalar: false,
                valid4e: valid4e,
                requiredMaxDepth: itemScalar == FastScalarKind.DataContractDateTimeOffset ? 3 : 2,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: false,
                hasImmutableArray: false,
                hasTextProp: false,
                allAutoProperties: true,
                prop: prop,
                compactCollectionWriter: compact);
        }

        if (Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return null;

        bool allowNested = rootInfo is null
            ? ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true)
            : options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext;
        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            return null;

        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options);
        if (childInfo is null)
        {
            cacheable = false;
            return null;
        }
        bool optionsScoped = !cacheable || options.UseCollectionPropertyNameAsItemName || options.Converters.Count > 0 ||
            options.UsesNestedDiscriminator || options.InferClosedTypePolymorphism || options.UnionClassifiers.Count > 0 || childInfo.IsUnion;
        FastWritePlan? cp = optionsScoped
            ? BuildPlanEntry(childInfo, options, allowNested: true, prefixes: null, bodyDefaultNs: itemNs, isDocumentRoot: false, useDcEnums, useDcDto, optionsScoped: true)
            : GetOrBuildPlan(childInfo, options, allowNested: true, session: null, useDcEnums, useDcDto, isDocumentRoot: false);
        if (cp is null || (cp.HasQNameAttributes && cp.HasNonEmptyChildElementNamespaces))
            return null;
        if (!optionsScopedCache && (cp.HasUnionInGraph || cp.HasPolymorphismInGraph))
            cacheable = false;

        if (RuntimeFeature.IsDynamicCodeSupported)
            PrecompileChildWritePlanTree(cp);

        valid4e &= cp.ValidForFourthEdition;
        var nestedProp = new FastWriteProp(
            isArray ? FastPropKind.NestedArray : FastPropKind.NestedList,
            FastScalarKind.None,
            isNullable: nullableItem,
            static o => o,
            autoProp: null,
            clrField: null,
            actualType: type,
            memberType: type,
            name: rootName,
            namespaceUri: rootNs,
            childPlan: cp,
            itemName: itemName,
            itemNs: itemNs,
            literalBase: 0,
            ignoreMode: FastMemberIgnoreMode.NeverIgnore,
            collectionKind: colKind,
            itemType: elemType);

        RootCollectionCompactWriter? nestedCompact = RuntimeFeature.IsDynamicCodeSupported &&
            !cp.IsCyclicGraph && !HasPolymorphicDeclinableCollisionRisk(cp)
            ? BindNestedRootCollectionWriter(colKind, actualItem, nullableItem)
            : null;

        return new FastRootWriteEntry(
            isScalar: false,
            valid4e: valid4e,
            requiredMaxDepth: 1 + cp.RequiredMaxDepth,
            hasDateTimeOffset: cp.HasDateTimeOffset,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: cp.HasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: cp.HasIsReference,
            hasImmutableArray: cp.HasImmutableArray,
            hasTextProp: cp.HasTextProp,
            allAutoProperties: cp.AllAutoProperties && !cp.HasRequiredAttributes && !cp.HasLeafConverters,
            prop: nestedProp,
            compactCollectionWriter: nestedCompact,
            hasDictionaries: cp.HasDictionaries,
            hasNonNullableStructProperty: cp.HasNonNullableStructProperty,
            hasPolymorphismInGraph: cp.HasPolymorphismInGraph,
            isCyclicGraph: cp.IsCyclicGraph,
            hasDiscriminatorCaseInsensitiveCollision: cp.HasDiscriminatorCaseInsensitiveCollision,
            hasRequiredAttributesWithCustomGetter: cp.HasRequiredAttributes && !cp.AllAutoProperties);
    }

    [RequiresDynamicCode("Binds closed generic root scalar collection writer.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualItem is verified as a value type before closing struct-constrained root writers.")]
    private static RootCollectionCompactWriter? TryBindScalarRootCollectionWriter(
        FastCollectionKind colKind,
        FastScalarKind itemScalar,
        Type elemType,
        Type actualItem,
        bool nullableItem)
    {
        if (itemScalar == FastScalarKind.String)
        {
            return colKind switch
            {
                FastCollectionKind.Array => static (p, v, ref sb, _, _, _) => WriteStringArrayElementHelper(ref sb, (string?[])v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ExactList => static (p, v, ref sb, _, _, _) => WriteStringListElementHelper(ref sb, (List<string?>)v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ImmutableArray => static (p, v, ref sb, _, _, _) => WriteStringImmutableArrayElementHelper(ref sb, (ImmutableArray<string?>)v, p, string.Empty, ignoreNull: false),
                _ => static (p, v, ref sb, _, _, _) => WriteStringSequenceElementHelper(ref sb, (IEnumerable<string?>)v, p, string.Empty, ignoreNull: false),
            };
        }
        if (itemScalar == FastScalarKind.ByteArray)
        {
            return colKind switch
            {
                FastCollectionKind.Array => static (p, v, ref sb, _, _, _) => WriteByteArrayArrayElementHelper(ref sb, (byte[]?[])v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ExactList => static (p, v, ref sb, _, _, _) => WriteByteArrayListElementHelper(ref sb, (List<byte[]?>)v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ImmutableArray => static (p, v, ref sb, _, _, _) => WriteByteArrayImmutableArrayElementHelper(ref sb, (ImmutableArray<byte[]?>)v, p, string.Empty, ignoreNull: false),
                _ => static (p, v, ref sb, _, _, _) => WriteByteArraySequenceElementHelper(ref sb, (IEnumerable<byte[]?>)v, p, string.Empty, ignoreNull: false),
            };
        }
        if (itemScalar == FastScalarKind.Uri)
        {
            return colKind switch
            {
                FastCollectionKind.Array => static (p, v, ref sb, _, _, _) => WriteUriArrayElementHelper(ref sb, (Uri?[])v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ExactList => static (p, v, ref sb, _, _, _) => WriteUriListElementHelper(ref sb, (List<Uri?>)v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ImmutableArray => static (p, v, ref sb, _, _, _) => WriteUriImmutableArrayElementHelper(ref sb, (ImmutableArray<Uri?>)v, p, string.Empty, ignoreNull: false),
                _ => static (p, v, ref sb, _, _, _) => WriteUriSequenceElementHelper(ref sb, (IEnumerable<Uri?>)v, p, string.Empty, ignoreNull: false),
            };
        }
        if (itemScalar == FastScalarKind.Version)
        {
            return colKind switch
            {
                FastCollectionKind.Array => static (p, v, ref sb, _, _, _) => WriteVersionArrayElementHelper(ref sb, (Version?[])v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ExactList => static (p, v, ref sb, _, _, _) => WriteVersionListElementHelper(ref sb, (List<Version?>)v, p, string.Empty, ignoreNull: false),
                FastCollectionKind.ImmutableArray => static (p, v, ref sb, _, _, _) => WriteVersionImmutableArrayElementHelper(ref sb, (ImmutableArray<Version?>)v, p, string.Empty, ignoreNull: false),
                _ => static (p, v, ref sb, _, _, _) => WriteVersionSequenceElementHelper(ref sb, (IEnumerable<Version?>)v, p, string.Empty, ignoreNull: false),
            };
        }
        if (ReflectionFastCommon.IsReferenceScalar(itemScalar))
        {
            string refMethodName = colKind switch
            {
                FastCollectionKind.Array => nameof(WriteRootRefScalarArray),
                FastCollectionKind.ExactList => nameof(WriteRootRefScalarList),
                FastCollectionKind.ImmutableArray => nameof(WriteRootRefScalarImmutableArray),
                _ => nameof(WriteRootRefScalarSequence),
            };
            return typeof(ReflectionFastWrite)
                .GetMethod(refMethodName, BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualItem)
                .CreateDelegate<RootCollectionCompactWriter>();
        }

        if (!actualItem.IsValueType)
            return null;

        string methodName = nullableItem
            ? colKind switch
            {
                FastCollectionKind.Array => nameof(WriteRootNullableScalarArray),
                FastCollectionKind.ExactList => nameof(WriteRootNullableScalarList),
                FastCollectionKind.ImmutableArray => nameof(WriteRootNullableScalarImmutableArray),
                _ => nameof(WriteRootNullableScalarSequence),
            }
            : colKind switch
            {
                FastCollectionKind.Array => nameof(WriteRootScalarArray),
                FastCollectionKind.ExactList => nameof(WriteRootScalarList),
                FastCollectionKind.ImmutableArray => nameof(WriteRootScalarImmutableArray),
                _ => nameof(WriteRootScalarSequence),
            };

        return typeof(ReflectionFastWrite)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualItem)
            .CreateDelegate<RootCollectionCompactWriter>();
    }

    [RequiresDynamicCode("Binds closed generic root nested collection writer.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualItem is verified as a value type before closing struct-constrained root writers.")]
    private static RootCollectionCompactWriter BindNestedRootCollectionWriter(FastCollectionKind colKind, Type actualItem, bool nullableItem)
    {
        string methodName;
        if (actualItem.IsValueType)
        {
            methodName = nullableItem
                ? colKind switch
                {
                    FastCollectionKind.Array => nameof(WriteRootNestedNullableStructArray),
                    FastCollectionKind.ExactList => nameof(WriteRootNestedNullableStructList),
                    FastCollectionKind.ImmutableArray => nameof(WriteRootNestedNullableStructImmutableArray),
                    _ => nameof(WriteRootNestedNullableStructSequence),
                }
                : colKind switch
                {
                    FastCollectionKind.Array => nameof(WriteRootNestedStructArray),
                    FastCollectionKind.ExactList => nameof(WriteRootNestedStructList),
                    FastCollectionKind.ImmutableArray => nameof(WriteRootNestedStructImmutableArray),
                    _ => nameof(WriteRootNestedStructSequence),
                };
        }
        else
        {
            methodName = colKind switch
            {
                FastCollectionKind.Array => nameof(WriteRootNestedArray),
                FastCollectionKind.ExactList => nameof(WriteRootNestedList),
                FastCollectionKind.ImmutableArray => nameof(WriteRootNestedImmutableArray),
                _ => nameof(WriteRootNestedSequence),
            };
        }
        return typeof(ReflectionFastWrite)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualItem)
            .CreateDelegate<RootCollectionCompactWriter>();
    }

    private static void WriteRootRefScalarArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : class =>
        WriteRefScalarArrayElementHelper(ref sb, (T?[])v, plan: null, p, string.Empty, options, ignoreNull: false);

    private static void WriteRootRefScalarList<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : class =>
        WriteRefScalarListElementHelper(ref sb, (List<T?>)v, plan: null, p, string.Empty, options, ignoreNull: false);

    private static void WriteRootRefScalarImmutableArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : class =>
        WriteRefScalarImmutableArrayElementHelper(ref sb, (ImmutableArray<T?>)v, plan: null, p, string.Empty, options, ignoreNull: false);

    private static void WriteRootRefScalarSequence<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : class =>
        WriteRefScalarSequenceElementHelper(ref sb, (IEnumerable<T?>)v, plan: null, p, string.Empty, options, ignoreNull: false);

    private static void WriteRootScalarArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteScalarArrayElementHelper(ref sb, (T[])v, p, string.Empty, ignoreNull: false);

    private static void WriteRootScalarList<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteScalarListElementHelper(ref sb, (List<T>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootScalarImmutableArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteScalarImmutableArrayElementHelper(ref sb, (ImmutableArray<T>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootScalarSequence<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteScalarSequenceElementHelper(ref sb, (IEnumerable<T>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootNullableScalarArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteNullableScalarArrayElementHelper(ref sb, (T?[])v, p, string.Empty, ignoreNull: false);

    private static void WriteRootNullableScalarList<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteNullableScalarListElementHelper(ref sb, (List<T?>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootNullableScalarImmutableArray<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteNullableScalarImmutableArrayElementHelper(ref sb, (ImmutableArray<T?>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootNullableScalarSequence<T>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where T : struct =>
        WriteNullableScalarSequenceElementHelper(ref sb, (IEnumerable<T?>)v, p, string.Empty, ignoreNull: false);

    private static void WriteRootNestedArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : class =>
        WriteNestedArrayElementHelper(ref sb, (TItem?[])v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedList<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : class =>
        WriteNestedListElementHelper(ref sb, (List<TItem>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedImmutableArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : class =>
        WriteNestedImmutableArrayElementHelper(ref sb, (ImmutableArray<TItem?>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedSequence<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : class =>
        WriteNestedSequenceElementHelper(ref sb, (IEnumerable<TItem?>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedStructArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedStructArrayElementHelper(ref sb, (TItem[])v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedStructList<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedStructListElementHelper(ref sb, (List<TItem>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedStructImmutableArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedStructImmutableArrayElementHelper(ref sb, (ImmutableArray<TItem>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedStructSequence<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedStructSequenceElementHelper(ref sb, (IEnumerable<TItem>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedNullableStructArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedNullableStructArrayElementHelper(ref sb, (TItem?[])v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedNullableStructList<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedNullableStructListElementHelper(ref sb, (List<TItem?>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedNullableStructImmutableArray<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedNullableStructImmutableArrayElementHelper(ref sb, (ImmutableArray<TItem?>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);

    private static void WriteRootNestedNullableStructSequence<TItem>(FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedNullableStructSequenceElementHelper(ref sb, (IEnumerable<TItem?>)v, p, p.ChildPlan!, string.Empty, depth: -1, options, ignoreNull, ignoreDefault);
}
