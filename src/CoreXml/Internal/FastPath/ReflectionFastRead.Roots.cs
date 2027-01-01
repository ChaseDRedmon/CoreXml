using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    internal delegate bool RootCollectionFastReader(FastReadProp prop, ref FastXmlReader r, out object? result);

    internal sealed class FastRootReadEntry
    {
        internal readonly bool IsScalar;
        internal readonly bool AllowNil;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasDateTimeOffset;
        internal readonly bool UseDataContractDateTimeOffset;
        internal readonly bool HasEnums;
        internal readonly bool UseDataContractEnums;
        internal readonly bool HasIsReference;
        internal readonly bool RequiresDeferredMaterialization;
        internal readonly bool HasLeafConverters;
        internal readonly bool HasCaseInsensitiveCollisionInGraph;
        internal readonly bool HasPolymorphismInGraph;
        internal readonly bool HasXsiTypeUnionInGraph;
        internal readonly bool IsCyclicGraph;
        internal readonly bool HasDiscriminatorCaseInsensitiveCollision;
        internal readonly FastReadProp Prop;
        internal readonly RootCollectionFastReader? FastCollectionReader;

        internal FastRootReadEntry(
            bool isScalar,
            bool allowNil,
            bool valid4e,
            int requiredMaxDepth,
            bool hasDateTimeOffset,
            bool useDataContractDateTimeOffset,
            bool hasEnums,
            bool useDataContractEnums,
            bool hasIsReference,
            FastReadProp prop,
            RootCollectionFastReader? fastCollectionReader,
            bool requiresDeferredMaterialization = false,
            bool hasLeafConverters = false,
            bool hasCaseInsensitiveCollisionInGraph = false,
            bool hasPolymorphismInGraph = false,
            bool hasXsiTypeUnionInGraph = false,
            bool isCyclicGraph = false,
            bool hasDiscriminatorCaseInsensitiveCollision = false)
        {
            IsScalar = isScalar;
            AllowNil = allowNil;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasDateTimeOffset = hasDateTimeOffset;
            UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
            HasEnums = hasEnums;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            RequiresDeferredMaterialization = requiresDeferredMaterialization;
            HasLeafConverters = hasLeafConverters;
            HasCaseInsensitiveCollisionInGraph = hasCaseInsensitiveCollisionInGraph;
            HasPolymorphismInGraph = hasPolymorphismInGraph;
            HasXsiTypeUnionInGraph = hasXsiTypeUnionInGraph;
            IsCyclicGraph = isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCaseInsensitiveCollision;
            Prop = prop;
            FastCollectionReader = fastCollectionReader;
        }
    }

    private static readonly ConcurrentDictionary<(Type Type, bool IsDataContract, bool UseDcEnums, bool UseDcDto), FastRootReadEntry?> s_rootScalarReadCache = new();
    private static readonly ConditionalWeakTable<XmlSerializerContext, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_contextRootCollectionReadCache = [];
    private static readonly ConditionalWeakTable<DataContractXmlTypeInfoResolver, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_dcRootCollectionReadCache = [];
    private static readonly ConditionalWeakTable<XmlSerializerOptions, ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>> s_optionsScopedRootCollectionReadCache = [];
    private static readonly ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object> s_globalRootCollectionReadCache = new();

    internal static int GetOptionsScopedRootCacheCountForTest(XmlSerializerOptions options) =>
        s_optionsScopedRootCollectionReadCache.TryGetValue(options, out ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>? cache) ? cache.Count : 0;

    internal static FastRootReadEntry? TryGetCachedOptionsScopedRootEntryForTest(XmlSerializerOptions options, Type returnType)
    {
        if (!s_optionsScopedRootCollectionReadCache.TryGetValue(options, out ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object>? cache))
            return null;
        if (!ReflectionFastCommon.CanUseFastReadOptions(options, out bool hasDcDto, out bool hasDcEnum, out _))
            return null;
        return cache.TryGetValue((returnType, hasDcEnum, hasDcDto), out object? cached) && cached is FastRootReadEntry entry
            ? entry
            : null;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootReadEntry? GetOrBuildCachedRootCollectionReadEntry(
        ConcurrentDictionary<(Type Type, bool UseDcEnums, bool UseDcDto), object> cache,
        Type returnType,
        FastCollectionKind colKind,
        Type elemType,
        bool isDictionary,
        XmlSerializerOptions options,
        bool requireCachedPlan,
        bool hasDcEnum,
        bool hasDcDto,
        bool optionsScoped = false)
    {
        var key = (returnType, hasDcEnum, hasDcDto);
        if (cache.TryGetValue(key, out object? cached))
            return ReferenceEquals(cached, s_ineligibleSentinel) ? null : (FastRootReadEntry)cached;

        FastRootReadEntry? built = isDictionary
            ? BuildRootDictionaryReadEntry(returnType, colKind, elemType, options, rootInfo: null, requireCachedPlan, hasDcEnum, hasDcDto, optionsScoped, out bool cacheable)
            : BuildRootCollectionReadEntry(returnType, colKind, elemType, options, rootInfo: null, requireCachedPlan, hasDcEnum, hasDcDto, optionsScoped, out cacheable);
        if (cacheable)
        {
            object toCache = (object?)built ?? s_ineligibleSentinel;
            if (!cache.TryAdd(key, toCache) && cache.TryGetValue(key, out object? winner))
                return ReferenceEquals(winner, s_ineligibleSentinel) ? null : (FastRootReadEntry)winner;
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeRootScalarOrCollectionSpan(
        ReadOnlySpan<byte> utf8Xml,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        out object? value,
        bool allowLeafConverters = true)
    {
        value = null;
        if (!TryGetEligibleRootReadEntry(returnType, options, rootInfo, requireCachedPlan: false, out FastRootReadEntry? entry))
            return false;
        if (!allowLeafConverters && entry!.HasLeafConverters)
            return false;
        return TryDeserializeSpanWithRootEntry(utf8Xml, entry!, options, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryDeserializeRootCollectionSpanInterpretedDeferred(
        ReadOnlySpan<byte> utf8Xml,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool hasDcDto,
        bool hasDcEnum,
        out object? value)
    {
        value = null;
        Type actualType = Nullable.GetUnderlyingType(returnType) ?? returnType;
        if (Scalar.IsSupported(returnType) || Scalar.IsSupported(actualType))
            return false;

        bool isDictionary = false;
        if (!ReflectionFastCommon.TryClassifyCollectionType(returnType, out FastCollectionKind colKind, out Type elemType))
        {
            if (!ReflectionFastCommon.TryClassifyDictionaryType(returnType, out colKind, out elemType))
                return false;
            isDictionary = true;
        }

        FastRootReadEntry? entry = isDictionary
            ? BuildRootDictionaryReadEntry(returnType, colKind, elemType, options, rootInfo, requireCachedPlan: false, hasDcEnum, hasDcDto, optionsScoped: true, out _, forceDeferred: true)
            : BuildRootCollectionReadEntry(returnType, colKind, elemType, options, rootInfo, requireCachedPlan: false, hasDcEnum, hasDcDto, optionsScoped: true, out _, forceDeferred: true);
        if (entry is null)
            return false;
        if (entry.HasDateTimeOffset && entry.UseDataContractDateTimeOffset != hasDcDto)
            return false;
        if (entry.HasEnums && entry.UseDataContractEnums != hasDcEnum)
            return false;
        if (options.PreservesReferences && entry.HasIsReference)
            return false;
        if (options.PropertyNameCaseInsensitive && (entry.HasCaseInsensitiveCollisionInGraph || entry.HasDiscriminatorCaseInsensitiveCollision))
            return false;
        if (options.MaxDepth < (entry.IsCyclicGraph ? 1 : entry.RequiredMaxDepth))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !entry.ValidForFourthEdition)
            return false;
        return TryDeserializeSpanWithRootEntry(utf8Xml, entry, options, out value);
    }

    private static bool TryDeserializeSpanWithRootEntry(
        ReadOnlySpan<byte> utf8Xml,
        FastRootReadEntry entry,
        XmlSerializerOptions options,
        out object? value)
    {
        value = null;
        if (XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options) != XmlByteRouteKind.FastUtf8Eligible)
            return false;
        if (utf8Xml.Length > options.MaxCharactersFromEntities && utf8Xml.IndexOf((byte)'&') >= 0)
            return false;
        if (!(entry.HasPolymorphismInGraph || entry.HasXsiTypeUnionInGraph) && options.UseXsiTypeDiscriminator && ContainsPrefixedAttributeName(utf8Xml, ":type"u8))
            return false;
        if (options.PreservesReferences &&
            (ContainsPrefixedAttributeName(utf8Xml, ":Id"u8) || ContainsPrefixedAttributeName(utf8Xml, ":Ref"u8)))
            return false;

        FastDiscriminatorMode discMode = ReflectionFastCommon.GetDiscriminatorMode(options);
        var r = new FastXmlReader(
            utf8Xml,
            options.MaxDepth,
            disallowUnmappedOptions: options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow,
            propertyNameCaseInsensitive: options.PropertyNameCaseInsensitive,
            respectNullableAnnotations: options.RespectNullableAnnotations,
            applyDefaultValuesOnRead: options.ApplyDefaultValuesOnRead,
            respectRequiredConstructorParameters: options.RespectRequiredConstructorParameters,
            discriminatorMode: discMode,
            discriminatorLocalUtf8: options.DiscriminatorLocalUtf8,
            discriminatorNamespace: options.TypeDiscriminatorAttribute?.Namespace);
        ReadOnlySpan<byte> rawRootName = r.SkipRootOpenTag();
        if (!r.TryResolveElementTag(rawRootName, out ReadOnlySpan<byte> rootName, out string? rootNs))
            return false;

        FastReadProp p = entry.Prop;
        if (!rootName.SequenceEqual(p.NameUtf8) || !NamespaceEquals(rootNs, p.NamespaceUri))
            return false;

        if (r.HasDisallowedRoutineElementAttributes())
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (!entry.AllowNil || r.StructuralError || !r.TryConsumeNilElementBody() || !r.AtDocumentEnd())
                return false;
            value = null;
            return true;
        }
        if (r.StructuralError)
            return false;

        if (entry.RequiresDeferredMaterialization)
        {
            if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
            {
                if (!TryReadPendingDictionary(p, ref r, out PendingDictionary? pendingDict) || r.StructuralError || !r.AtDocumentEnd())
                    return false;
                if (entry.HasLeafConverters)
                {
                    long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
                    try { value = MaterializePendingDictionary(pendingDict!, utf8Xml, options); }
                    finally { FastConverterBridge.EndElementNodeBudget(prevBudget); }
                }
                else
                {
                    value = MaterializePendingDictionary(pendingDict!, utf8Xml, options);
                }
                return true;
            }
            if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                if (!TryReadScalarCollectionWithShape(p, ref r, out object? scalarCol) || r.StructuralError || !r.AtDocumentEnd())
                    return false;
                value = scalarCol;
                return true;
            }
            if (!TryReadNestedPendingCollection(p, ref r, out List<PendingObject?>? pendingItems) || r.StructuralError || !r.AtDocumentEnd())
                return false;
            if (entry.HasLeafConverters)
            {
                long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
                try { value = MaterializeNestedCollection(p.CollectionShape!, pendingItems!, utf8Xml, options); }
                finally { FastConverterBridge.EndElementNodeBudget(prevBudget); }
            }
            else
            {
                value = MaterializeNestedCollection(p.CollectionShape!, pendingItems!, utf8Xml, options);
            }
            return true;
        }

        object? parsed;
        if (entry.IsScalar)
        {
            if (!TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out parsed))
                return false;
        }
        else
        {
            if (!entry.FastCollectionReader!(p, ref r, out parsed))
                return false;
        }

        if (r.StructuralError || !r.AtDocumentEnd())
            return false;

        if (r.DeferredConverterReads is { Count: > 0 } deferred)
            ReplayDeferredConverterReads(deferred, utf8Xml, options);

        value = parsed;
        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligibleRootReadEntry(
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool requireCachedPlan,
        out FastRootReadEntry? entry)
    {
        entry = null;
        if (!ReflectionFastCommon.CanUseFastReadOptions(options, out bool hasDcDto, out bool hasDcEnum, out bool hasCustomConverters))
            return false;

        Type actualType = Nullable.GetUnderlyingType(returnType) ?? returnType;
        FastScalarKind rootScalar = ReflectionFastCommon.GetScalarKind(actualType, hasDcEnum, hasDcDto);
        if (rootScalar != FastScalarKind.None)
        {
            if (hasCustomConverters)
                return false;
            FastRootReadEntry? resolvedScalar;
            if (rootInfo is null)
            {
                if (options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext))
                    return false;
                if (ReflectionFastCommon.HasDisallowedRootConverter(returnType, options, rootInfo: null, rootScalar))
                    return false;
                bool isDc = options.TypeInfoResolver is IDataContractMetadataProvider;
                resolvedScalar = s_rootScalarReadCache.GetOrAdd(
                    (returnType, isDc, hasDcEnum, hasDcDto),
                    _ => BuildRootScalarReadEntry(returnType, actualType, rootScalar, options, rootInfo: null, hasDcEnum, hasDcDto));
            }
            else
            {
                resolvedScalar = BuildRootScalarReadEntry(returnType, actualType, rootScalar, options, rootInfo, hasDcEnum, hasDcDto);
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

        if (Scalar.IsSupported(returnType) || Scalar.IsSupported(actualType))
            return false;

        bool isDictionary = false;
        if (!ReflectionFastCommon.TryClassifyCollectionType(returnType, out FastCollectionKind colKind, out Type elemType))
        {
            if (!ReflectionFastCommon.TryClassifyDictionaryType(returnType, out colKind, out elemType))
                return false;
            isDictionary = true;
        }

        bool optionsScoped = hasCustomConverters ||
            options.UseCollectionPropertyNameAsItemName ||
            options.PreserveInitOnlyPropertyDefaults ||
            options.UsesNestedDiscriminator ||
            options.InferClosedTypePolymorphism ||
            options.UnionClassifiers.Count > 0 ||
            options.PropertyNameCaseInsensitive;
        bool canCacheBase = rootInfo is null &&
            options.PropertyNamingPolicy is null &&
            options.FindConverter(returnType, rootInfo: null) is null;
        bool canCacheRootCol = canCacheBase && !optionsScoped;
        bool canCacheOptionsScopedRootCol = canCacheBase && optionsScoped && options.IsReadOnly &&
            options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext;

        FastRootReadEntry? resolvedCol;
        if (canCacheOptionsScopedRootCol)
        {
            resolvedCol = GetOrBuildCachedRootCollectionReadEntry(
                s_optionsScopedRootCollectionReadCache.GetOrCreateValue(options), returnType, colKind, elemType, isDictionary, options, requireCachedPlan, hasDcEnum, hasDcDto, optionsScoped: true);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            resolvedCol = GetOrBuildCachedRootCollectionReadEntry(
                s_contextRootCollectionReadCache.GetOrCreateValue(ctx), returnType, colKind, elemType, isDictionary, options, requireCachedPlan, hasDcEnum, hasDcDto);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is DataContractXmlTypeInfoResolver dcResolver)
        {
            resolvedCol = GetOrBuildCachedRootCollectionReadEntry(
                s_dcRootCollectionReadCache.GetOrCreateValue(dcResolver), returnType, colKind, elemType, isDictionary, options, requireCachedPlan, hasDcEnum, hasDcDto);
        }
        else if (canCacheRootCol && options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver)
        {
            resolvedCol = GetOrBuildCachedRootCollectionReadEntry(
                s_globalRootCollectionReadCache, returnType, colKind, elemType, isDictionary, options, requireCachedPlan, hasDcEnum, hasDcDto);
        }
        else
        {
            resolvedCol = isDictionary
                ? BuildRootDictionaryReadEntry(returnType, colKind, elemType, options, rootInfo, requireCachedPlan, hasDcEnum, hasDcDto, optionsScoped, out _)
                : BuildRootCollectionReadEntry(returnType, colKind, elemType, options, rootInfo, requireCachedPlan, hasDcEnum, hasDcDto, optionsScoped, out _);
        }

        if (resolvedCol is null)
            return false;
        if (resolvedCol.HasDateTimeOffset && resolvedCol.UseDataContractDateTimeOffset != hasDcDto)
            return false;
        if (resolvedCol.HasEnums && resolvedCol.UseDataContractEnums != hasDcEnum)
            return false;
        if (options.PreservesReferences && resolvedCol.HasIsReference)
            return false;
        if (options.PropertyNameCaseInsensitive && (resolvedCol.HasCaseInsensitiveCollisionInGraph || resolvedCol.HasDiscriminatorCaseInsensitiveCollision))
            return false;
        if (options.MaxDepth < (resolvedCol.IsCyclicGraph ? 1 : resolvedCol.RequiredMaxDepth))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !resolvedCol.ValidForFourthEdition)
            return false;

        entry = resolvedCol;
        return true;
    }

    private static FastRootReadEntry? BuildRootScalarReadEntry(
        Type returnType,
        Type actualType,
        FastScalarKind scalarKind,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool useDcEnums,
        bool useDcDto)
    {
        if (!ReflectionFastCommon.TryResolveFastRootScalarOrCollectionName(
                returnType, options, rootInfo, isWrite: false, out string rootName, out string rootNs, out bool valid4e, scalarKind))
        {
            return null;
        }

        bool isNullable = Nullable.GetUnderlyingType(returnType) is not null;
        bool allowNil = !returnType.IsValueType || isNullable;
        bool hasDto = scalarKind is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
        bool hasEnums = scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
        var prop = new FastReadProp(
            FastPropKind.ScalarElement,
            scalarKind,
            isNullable,
            rootName,
            rootNs,
            setter: null,
            autoProp: null,
            clrField: null,
            memberType: returnType,
            itemType: returnType,
            childPlan: null,
            itemName: "Item",
            itemNamespace: string.Empty,
            propIndex: 0);

        return new FastRootReadEntry(
            isScalar: true,
            allowNil: allowNil,
            valid4e: valid4e,
            requiredMaxDepth: scalarKind == FastScalarKind.DataContractDateTimeOffset ? 2 : 1,
            hasDateTimeOffset: hasDto,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: hasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: false,
            prop: prop,
            fastCollectionReader: null);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootReadEntry? BuildRootCollectionReadEntry(
        Type returnType,
        FastCollectionKind colKind,
        Type elemType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool requireCachedPlan,
        bool useDcEnums,
        bool useDcDto,
        bool optionsScoped,
        out bool cacheable,
        bool forceDeferred = false)
    {
        cacheable = !forceDeferred;
        if (!ReflectionFastCommon.TryResolveFastRootScalarOrCollectionName(
                returnType, options, rootInfo, isWrite: false, out string rootName, out string rootNs, out bool valid4e))
        {
            return null;
        }
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter) || hasElemConverter)
            return null;

        CollectionShape? colShape = TryGetCollectionShapeSafe(options, returnType);
        if (colShape is null && (forceDeferred || !RuntimeFeature.IsDynamicCodeSupported))
            return null;

        string itemName = "Item";
        string itemNs = string.Empty;
        if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
            dcProvider.TryGetCollectionItemInfo(returnType, elemType, out string dcItemName, out string dcItemNs))
        {
            itemName = dcItemName;
            itemNs = dcItemNs;
        }

        if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs))
            return null;
        valid4e &= item4e;

        bool isArray = colKind == FastCollectionKind.Array;
        bool allowNil = colKind != FastCollectionKind.ImmutableArray;
        Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
        bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
        FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDcEnums, useDcDto);
        if (itemScalar != FastScalarKind.None)
        {
            bool hasDto = itemScalar is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
            bool hasEnums = itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
            var prop = new FastReadProp(
                isArray ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                itemScalar,
                nullableItem,
                rootName,
                rootNs,
                setter: null,
                autoProp: null,
                clrField: null,
                memberType: returnType,
                itemType: elemType,
                childPlan: null,
                itemName: itemName,
                itemNamespace: itemNs,
                propIndex: 0,
                collectionKind: colKind,
                collectionShape: colShape);

            RootCollectionFastReader? fastReader = (!forceDeferred && RuntimeFeature.IsDynamicCodeSupported)
                ? TryBindScalarRootCollectionReader(colKind, itemScalar, elemType, actualItem, nullableItem)
                : static (p, ref r, out res) => TryReadScalarCollectionWithShape(p, ref r, out res);
            if (fastReader is null)
                return null;

            return new FastRootReadEntry(
                isScalar: false,
                allowNil: allowNil,
                valid4e: valid4e,
                requiredMaxDepth: itemScalar == FastScalarKind.DataContractDateTimeOffset ? 3 : 2,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: false,
                prop: prop,
                fastCollectionReader: fastReader,
                requiresDeferredMaterialization: forceDeferred);
        }

        if (Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return null;

        bool allowNested = rootInfo is null
            ? ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true)
            : options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext;
        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            return null;

        bool childInfoCached = options.TryGetCachedTypeInfo(actualItem, out XmlTypeInfo? childInfo);
        if (!childInfoCached)
        {
            if (requireCachedPlan)
            {
                cacheable = false;
                return null;
            }
            childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options, allowPreserveInitOnly: true);
        }
        if (childInfo is null)
        {
            cacheable = false;
            return null;
        }

        // Never insert ephemeral/uncached XmlTypeInfo instances into s_optionsScopedReadPlans.
        // Also never cache a polymorphic or union nested item plan under s_optionsScopedReadPlans.
        bool isPolyOrUnionChild = childInfo.PolymorphicBase is not null || childInfo.IsUnion;
        FastReadPlan? cp = forceDeferred
            ? BuildPlan(childInfo, options, allowNested: true, useDcEnums, useDcDto, optionsScoped: true, forceDeferred: true, isDocumentRoot: false)
            : (optionsScoped || isPolyOrUnionChild)
                ? (childInfoCached && !isPolyOrUnionChild
                    ? GetOrBuildOptionsScopedPlan(childInfo, options, allowNested: true, useDcEnums, useDcDto, isDocumentRoot: false)
                    : BuildPlan(childInfo, options, allowNested: true, useDcEnums, useDcDto, optionsScoped: true, isDocumentRoot: false))
                : (childInfoCached
                    ? GetOrBuildPlan(childInfo, options, allowNested: true, useDcEnums, useDcDto, isDocumentRoot: false)
                    : BuildPlan(childInfo, options, allowNested: true, useDcEnums, useDcDto, optionsScoped: false, isDocumentRoot: false));
        if (cp is null)
            return null;
        if (!optionsScoped && (cp.HasUnionInGraph || cp.HasPolymorphismInGraph))
            cacheable = false;

        if (!cp.RequiresDeferredMaterialization && RuntimeFeature.IsDynamicCodeSupported)
            PrecompileChildReadPlanTree(cp);

        valid4e &= cp.ValidForFourthEdition;
        bool deferredRoot = forceDeferred ||
            cp.RequiresDeferredMaterialization ||
            !RuntimeFeature.IsDynamicCodeSupported ||
            (colKind is FastCollectionKind.FrozenSet or FastCollectionKind.HashSet && !ReflectionFastCommon.HasDefaultObjectEquality(elemType));
        if (deferredRoot && colShape is null)
            return null;

        var nestedProp = new FastReadProp(
            isArray ? FastPropKind.NestedArray : FastPropKind.NestedList,
            FastScalarKind.None,
            isNullable: nullableItem,
            rootName,
            rootNs,
            setter: null,
            autoProp: null,
            clrField: null,
            memberType: returnType,
            itemType: elemType,
            childPlan: cp,
            itemName: itemName,
            itemNamespace: itemNs,
            propIndex: 0,
            collectionKind: colKind,
            collectionShape: colShape);

        RootCollectionFastReader? nestedFastReader = deferredRoot
            ? null
            : BindNestedRootCollectionReader(colKind, actualItem, nullableItem);

        return new FastRootReadEntry(
            isScalar: false,
            allowNil: allowNil,
            valid4e: valid4e,
            requiredMaxDepth: 1 + cp.RequiredMaxDepth,
            hasDateTimeOffset: cp.HasDateTimeOffset,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: cp.HasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: cp.HasIsReference,
            prop: nestedProp,
            fastCollectionReader: nestedFastReader,
            requiresDeferredMaterialization: deferredRoot,
            hasLeafConverters: cp.HasLeafConverters,
            hasCaseInsensitiveCollisionInGraph: cp.HasCaseInsensitiveCollisionInGraph,
            hasPolymorphismInGraph: cp.HasPolymorphismInGraph,
            hasXsiTypeUnionInGraph: cp.HasXsiTypeUnionInGraph,
            isCyclicGraph: cp.IsCyclicGraph,
            hasDiscriminatorCaseInsensitiveCollision: cp.HasDiscriminatorCaseInsensitiveCollision);
    }

    [RequiresDynamicCode("Binds closed generic root scalar collection reader.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualItem is verified as a value type before closing struct-constrained root readers.")]
    private static RootCollectionFastReader? TryBindScalarRootCollectionReader(
        FastCollectionKind colKind,
        FastScalarKind itemScalar,
        Type elemType,
        Type actualItem,
        bool nullableItem)
    {
        if (itemScalar == FastScalarKind.String)
        {
            return colKind == FastCollectionKind.Array
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    bool ok = TryReadStringArrayElem(p, ref r, out string?[]? arr);
                    res = arr;
                    return ok;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadStringListElem(p, ref r, out List<string?>? list) || list is null)
                    {
                        res = null;
                        return false;
                    }
                    res = FinalizeTypedListRoot(p.CollectionKind, list);
                    return true;
                };
        }
        if (itemScalar == FastScalarKind.ByteArray)
        {
            return colKind == FastCollectionKind.Array
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    bool ok = TryReadByteArrayArrayElem(p, ref r, out byte[]?[]? arr);
                    res = arr;
                    return ok;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadByteArrayListElem(p, ref r, out List<byte[]?>? list) || list is null)
                    {
                        res = null;
                        return false;
                    }
                    res = FinalizeTypedListRoot(p.CollectionKind, list);
                    return true;
                };
        }
        if (itemScalar == FastScalarKind.Uri)
        {
            return colKind == FastCollectionKind.Array
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    bool ok = TryReadUriArrayElem(p, ref r, out Uri?[]? arr);
                    res = arr;
                    return ok;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadUriListElem(p, ref r, out List<Uri?>? list) || list is null)
                    {
                        res = null;
                        return false;
                    }
                    res = FinalizeTypedListRoot(p.CollectionKind, list);
                    return true;
                };
        }
        if (itemScalar == FastScalarKind.Version)
        {
            return colKind == FastCollectionKind.Array
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    bool ok = TryReadVersionArrayElem(p, ref r, out Version?[]? arr);
                    res = arr;
                    return ok;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadVersionListElem(p, ref r, out List<Version?>? list) || list is null)
                    {
                        res = null;
                        return false;
                    }
                    res = FinalizeTypedListRoot(p.CollectionKind, list);
                    return true;
                };
        }
        if (ReflectionFastCommon.IsReferenceScalar(itemScalar))
        {
            string refMethodName = colKind == FastCollectionKind.Array
                ? nameof(ReadRootRefScalarArray)
                : nameof(ReadRootRefScalarList);
            return typeof(ReflectionFastRead)
                .GetMethod(refMethodName, BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualItem)
                .CreateDelegate<RootCollectionFastReader>();
        }

        if (itemScalar == FastScalarKind.DataContractDateTimeOffset)
        {
            if (nullableItem)
            {
                return colKind == FastCollectionKind.Array
                    ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                    {
                        bool ok = TryReadNullableDataContractDateTimeOffsetArrayElem(p, ref r, out DateTimeOffset?[]? arr);
                        res = arr;
                        return ok;
                    }
                    : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                    {
                        if (!TryReadNullableDataContractDateTimeOffsetListElem(p, ref r, out List<DateTimeOffset?>? list) || list is null)
                        {
                            res = null;
                            return false;
                        }
                        res = FinalizeTypedListRoot(p.CollectionKind, list);
                        return true;
                    };
            }
            return colKind == FastCollectionKind.Array
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    bool ok = TryReadDataContractDateTimeOffsetArrayElem(p, ref r, out DateTimeOffset[]? arr);
                    res = arr;
                    return ok;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadDataContractDateTimeOffsetListElem(p, ref r, out List<DateTimeOffset>? list) || list is null)
                    {
                        res = null;
                        return false;
                    }
                    res = FinalizeTypedListRoot(p.CollectionKind, list);
                    return true;
                };
        }

        if (!actualItem.IsValueType)
            return null;

        bool isDcEnum = itemScalar == FastScalarKind.DataContractEnum;
        string methodName = nullableItem
            ? colKind == FastCollectionKind.Array
                ? (isDcEnum ? nameof(ReadRootNullableDataContractEnumArray) : nameof(ReadRootNullableScalarArray))
                : (isDcEnum ? nameof(ReadRootNullableDataContractEnumList) : nameof(ReadRootNullableScalarList))
            : colKind == FastCollectionKind.Array
                ? (isDcEnum ? nameof(ReadRootDataContractEnumArray) : nameof(ReadRootScalarArray))
                : (isDcEnum ? nameof(ReadRootDataContractEnumList) : nameof(ReadRootScalarList));

        return typeof(ReflectionFastRead)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualItem)
            .CreateDelegate<RootCollectionFastReader>();
    }

    [RequiresDynamicCode("Binds closed generic root nested collection reader.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualItem is verified as class or value type before closing constrained root collection readers.")]
    private static RootCollectionFastReader BindNestedRootCollectionReader(FastCollectionKind colKind, Type actualItem, bool nullableItem)
    {
        string methodName = actualItem.IsValueType
            ? (colKind == FastCollectionKind.Array
                ? (nullableItem ? nameof(ReadRootNestedNullableStructArray) : nameof(ReadRootNestedStructArray))
                : (nullableItem ? nameof(ReadRootNestedNullableStructList) : nameof(ReadRootNestedStructList)))
            : (colKind == FastCollectionKind.Array
                ? nameof(ReadRootNestedArray)
                : nameof(ReadRootNestedList));
        return typeof(ReflectionFastRead)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualItem)
            .CreateDelegate<RootCollectionFastReader>();
    }

    private static object FinalizeTypedListRoot<T>(FastCollectionKind kind, List<T> list) => kind switch
    {
        FastCollectionKind.ObjectModelCollection => new Collection<T>(list),
        FastCollectionKind.HashSet => new HashSet<T>(list),
        FastCollectionKind.ImmutableArray => ImmutableCollectionsMarshal.AsImmutableArray(list.Count == 0 ? [] : list.ToArray()),
        FastCollectionKind.ReadOnlyCollection => list.Count == 0 ? ReadOnlyCollection<T>.Empty : new ReadOnlyCollection<T>(list),
        FastCollectionKind.FrozenSet => list.Count == 0 ? FrozenSet<T>.Empty : FrozenSet.ToFrozenSet(list),
        _ => list,
    };

    private static bool ReadRootScalarArray<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        bool ok = TryReadScalarArrayElem<T>(p, ref r, out T[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootRefScalarArray<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : class
    {
        bool ok = TryReadRefScalarArrayElem<T>(p, ref r, out T?[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootRefScalarList<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : class
    {
        if (!TryReadRefScalarListElem<T>(p, ref r, out List<T?>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootDataContractEnumArray<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        bool ok = TryReadDataContractEnumArrayElem<T>(p, ref r, out T[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootNullableScalarArray<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        bool ok = TryReadNullableScalarArrayElem<T>(p, ref r, out T?[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootNullableDataContractEnumArray<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        bool ok = TryReadNullableDataContractEnumArrayElem<T>(p, ref r, out T?[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootScalarList<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        if (!TryReadScalarListElem<T>(p, ref r, out List<T>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootDataContractEnumList<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        if (!TryReadDataContractEnumListElem<T>(p, ref r, out List<T>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootNullableScalarList<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        if (!TryReadNullableScalarListElem<T>(p, ref r, out List<T?>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootNullableDataContractEnumList<T>(FastReadProp p, ref FastXmlReader r, out object? res) where T : struct
    {
        if (!TryReadNullableDataContractEnumListElem<T>(p, ref r, out List<T?>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootNestedArray<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : class
    {
        bool ok = TryReadNestedArrayElem<TItem>(p, p.ChildPlan!, ref r, out TItem[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootNestedList<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : class
    {
        if (!TryReadNestedListElem<TItem>(p, p.ChildPlan!, ref r, out List<TItem>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootNestedStructArray<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        bool ok = TryReadNestedStructArrayElem<TItem>(p, p.ChildPlan!, ref r, out TItem[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootNestedStructList<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        if (!TryReadNestedStructListElem<TItem>(p, p.ChildPlan!, ref r, out List<TItem>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }

    private static bool ReadRootNestedNullableStructArray<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        bool ok = TryReadNestedNullableStructArrayElem<TItem>(p, p.ChildPlan!, ref r, out TItem?[]? arr);
        res = arr;
        return ok;
    }

    private static bool ReadRootNestedNullableStructList<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        if (!TryReadNestedNullableStructListElem<TItem>(p, p.ChildPlan!, ref r, out List<TItem?>? list) || list is null)
        {
            res = null;
            return false;
        }
        res = FinalizeTypedListRoot(p.CollectionKind, list);
        return true;
    }
}
