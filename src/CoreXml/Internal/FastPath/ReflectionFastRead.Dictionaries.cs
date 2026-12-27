using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    private const int MaxNestedDictionaryValueDepth = 4;

    private static readonly MethodInfo s_wrapReadOnlyCollectionOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapReadOnlyCollectionOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapFrozenSetOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapFrozenSetOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapFrozenDictionaryOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapFrozenDictionaryOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_wrapImmutableDictionaryOrNull = typeof(ReflectionFastRead).GetMethod(nameof(WrapImmutableDictionaryOrNull), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readByteArrayDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadByteArrayDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readUriDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadUriDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readVersionDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadVersionDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readRefScalarDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadRefScalarDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readScalarDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadScalarDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableScalarDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableScalarDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDataContractEnumDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractEnumDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDataContractEnumDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractEnumDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDcDateTimeOffsetDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDataContractDateTimeOffsetDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNullableDcDateTimeOffsetDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNullableDataContractDateTimeOffsetDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedStructDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedStructDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedNullableStructDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedNullableStructDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readCollectionDictElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadCollectionDictionaryElem), BindingFlags.NonPublic | BindingFlags.Static)!;

    // -------------------------------------------------------------------------
    // Plan Builder Helpers for String-Keyed Dictionaries
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadProp? TryBuildDictionaryReadProp(
        Type dictType,
        FastCollectionKind dictKind,
        Type valueType,
        string propName,
        string propNs,
        Action<object, object?>? setter,
        PropertyInfo? autoProp,
        FieldInfo? clrField,
        int propIndex,
        int paramSlot,
        bool isSetNullable,
        bool hasDefaultValue,
        object? defaultValue,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        int baseDepth,
        int nestingDepth,
        ref bool valid4e,
        ref int requiredMaxDepth,
        ref bool hasNestedChildren,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasDisallowInGraph,
        ref bool requiresDeferredMaterialization,
        ref bool hasLeafConverters,
        ref bool hasCaseInsensitiveCollision,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool hasXsiTypeUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision)
    {
        if (nestingDepth > MaxNestedDictionaryValueDepth)
            return null;
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(valueType, options, out bool hasValConverter, allowNested) || hasValConverter)
            return null;
        CollectionShape? dictShape = TryGetCollectionShapeSafe(options, dictType);
        if (dictShape is null || !dictShape.IsDictionary)
            return null;

        Type actualVal = Nullable.GetUnderlyingType(valueType) ?? valueType;
        bool nullableVal = Nullable.GetUnderlyingType(valueType) is not null;
        FastScalarKind valScalar = ReflectionFastCommon.GetScalarKind(actualVal, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
        if (valScalar != FastScalarKind.None)
        {
            int depthNeeded = baseDepth + 2; // <Dict> (+1 <Entry>, +2 <Value>)
            if (valScalar == FastScalarKind.DataContractDateTimeOffset)
            {
                hasDateTimeOffset = true;
                depthNeeded++;
            }
            else if (valScalar == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (valScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;

            return new FastReadProp(
                FastPropKind.ScalarDictionary,
                valScalar,
                nullableVal,
                propName,
                propNs,
                setter,
                autoProp,
                clrField,
                dictType,
                valueType,
                childPlan: null,
                itemName: "Entry",
                itemNamespace: string.Empty,
                propIndex: propIndex,
                paramSlot: paramSlot,
                collectionKind: dictKind,
                isSetNullable: isSetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                collectionShape: dictShape);
        }

        if (Scalar.IsSupported(valueType) || Scalar.IsSupported(actualVal))
            return null;

        if (ReflectionFastCommon.TryClassifyCollectionType(valueType, out FastCollectionKind innerColKind, out Type innerElemType))
        {
            FastReadProp? innerColProp = TryBuildInnerCollectionReadProp(
                valueType, innerColKind, innerElemType, options, allowNested, session,
                baseDepth + 2,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            if (innerColProp is null)
                return null;

            return new FastReadProp(
                FastPropKind.CollectionDictionary,
                FastScalarKind.None,
                isNullable: false,
                propName,
                propNs,
                setter,
                autoProp,
                clrField,
                dictType,
                valueType,
                childPlan: null,
                itemName: "Entry",
                itemNamespace: string.Empty,
                propIndex: propIndex,
                paramSlot: paramSlot,
                collectionKind: dictKind,
                isSetNullable: isSetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                collectionShape: dictShape,
                valueProp: innerColProp);
        }

        if (ReflectionFastCommon.TryClassifyDictionaryType(valueType, out FastCollectionKind innerDictKind, out Type innerValType))
        {
            FastReadProp? innerDictProp = TryBuildDictionaryReadProp(
                valueType, innerDictKind, innerValType, "Value", string.Empty,
                setter: null, autoProp: null, clrField: null, propIndex: 0, paramSlot: -1,
                isSetNullable: true, hasDefaultValue: false, defaultValue: null,
                options, allowNested, session,
                baseDepth + 2, nestingDepth + 1,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            if (innerDictProp is null)
                return null;

            return new FastReadProp(
                FastPropKind.CollectionDictionary,
                FastScalarKind.None,
                isNullable: false,
                propName,
                propNs,
                setter,
                autoProp,
                clrField,
                dictType,
                valueType,
                childPlan: null,
                itemName: "Entry",
                itemNamespace: string.Empty,
                propIndex: propIndex,
                paramSlot: paramSlot,
                collectionKind: dictKind,
                isSetNullable: isSetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                collectionShape: dictShape,
                valueProp: innerDictProp);
        }

        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualVal, options))
            return null;

        FastReadPlan? cp = ResolveChildPlan(actualVal, options, session);
        if (cp is null)
            return null;

        MergeChildPlanReadFlags(
            cp,
            ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        int objDepthNeeded = baseDepth + 1 + cp.RequiredMaxDepth;
        if (requiredMaxDepth < objDepthNeeded) requiredMaxDepth = objDepthNeeded;

        return new FastReadProp(
            FastPropKind.NestedDictionary,
            FastScalarKind.None,
            isNullable: nullableVal,
            propName,
            propNs,
            setter,
            autoProp,
            clrField,
            dictType,
            valueType,
            childPlan: cp,
            itemName: "Entry",
            itemNamespace: string.Empty,
            propIndex: propIndex,
            paramSlot: paramSlot,
            collectionKind: dictKind,
            isSetNullable: isSetNullable,
            hasDefaultValue: hasDefaultValue,
            defaultValue: defaultValue,
            collectionShape: dictShape);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadProp? TryBuildInnerCollectionReadProp(
        Type colType,
        FastCollectionKind colKind,
        Type elemType,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        int colBaseDepth,
        ref bool valid4e,
        ref int requiredMaxDepth,
        ref bool hasNestedChildren,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasDisallowInGraph,
        ref bool requiresDeferredMaterialization,
        ref bool hasLeafConverters,
        ref bool hasCaseInsensitiveCollision,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool hasXsiTypeUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision,
        string propName = "Value",
        string propNs = "")
    {
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter, allowNested) || hasElemConverter)
            return null;
        CollectionShape? colShape = TryGetCollectionShapeSafe(options, colType);
        if (colShape is null)
            return null;

        string itemName = "Item";
        string itemNs = string.Empty;
        if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
            dcProvider.TryGetCollectionItemInfo(colType, elemType, out string dcItemName, out string dcItemNs))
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
        FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
        if (itemScalar != FastScalarKind.None)
        {
            int depthNeeded = colBaseDepth + 1;
            if (itemScalar == FastScalarKind.DataContractDateTimeOffset)
            {
                hasDateTimeOffset = true;
                depthNeeded++;
            }
            else if (itemScalar == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;

            return new FastReadProp(
                isArray ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                itemScalar,
                nullableItem,
                propName,
                propNs,
                setter: null,
                autoProp: null,
                clrField: null,
                colType,
                elemType,
                childPlan: null,
                itemName,
                itemNs,
                propIndex: 0,
                collectionKind: colKind,
                collectionShape: colShape);
        }

        if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return null;
        if (!ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            return null;

        FastReadPlan? cp = ResolveChildPlan(actualItem, options, session);
        if (cp is null)
            return null;

        if (colKind is FastCollectionKind.FrozenSet or FastCollectionKind.HashSet &&
            !ReflectionFastCommon.HasDefaultObjectEquality(elemType))
            requiresDeferredMaterialization = true;

        MergeChildPlanReadFlags(
            cp,
            ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        int nestedDepthNeeded = colBaseDepth + cp.RequiredMaxDepth;
        if (requiredMaxDepth < nestedDepthNeeded) requiredMaxDepth = nestedDepthNeeded;

        return new FastReadProp(
            isArray ? FastPropKind.NestedArray : FastPropKind.NestedList,
            FastScalarKind.None,
            isNullable: nullableItem,
            propName,
            propNs,
            setter: null,
            autoProp: null,
            clrField: null,
            colType,
            elemType,
            childPlan: cp,
            itemName,
            itemNs,
            propIndex: 0,
            collectionKind: colKind,
            collectionShape: colShape);
    }

    // -------------------------------------------------------------------------
    // Shared FastXmlReader Entry Helpers
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDictionaryValueStart(ref FastXmlReader r)
    {
        if (r.TryReadSimpleDictionaryValueOpenTag())
            return true;
        if (!r.NextTag(out ReadOnlySpan<byte> valTag))
            return false;
        if (!r.TryResolveElementTag(valTag, out ReadOnlySpan<byte> valLocal, out string? valNs))
            return false;
        return valLocal.SequenceEqual("Value"u8) && string.IsNullOrEmpty(valNs);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDictionaryEntryEnd(ref FastXmlReader r)
    {
        if (r.TryReadSimpleDictionaryEntryCloseTag())
            return true;
        if (r.NextTag(out ReadOnlySpan<byte> endTag))
            return false;
        return endTag.Length > 0 && !r.StructuralError;
    }

    // -------------------------------------------------------------------------
    // Interpreted (AOT-Safe) Dictionary Reader & Deferred Pending Dictionary
    // -------------------------------------------------------------------------

    private sealed class PendingDictionary(CollectionShape shape, FastReadProp prop)
    {
        internal readonly CollectionShape Shape = shape;
        internal readonly FastReadProp Prop = prop;
        internal readonly List<(string Key, object? Value)> Entries = [];
    }

    private static bool TryReadPendingDictionary(FastReadProp p, ref FastXmlReader r, out PendingDictionary? pending)
    {
        pending = null;
        var staged = new PendingDictionary(p.CollectionShape!, p);
        if (r.IsSelfClosing)
        {
            pending = staged;
            return true;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs))
                return false;
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions))
                return false;
            if (!seenKeys.Add(key))
                return false; // Duplicate key -> decline for exact diagnostic without running any factory/setter.
            if (!TryReadDictionaryValueStart(ref r))
                return false;

            object? entryVal;
            if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (r.HasDisallowedRoutineElementAttributes()) return false;
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || (!p.IsNullableValueType && !ReflectionFastCommon.IsReferenceScalar(p.Scalar)) || !r.TryConsumeNilElementBody())
                        return false;
                    entryVal = null;
                }
                else if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out entryVal))
                {
                    return false;
                }
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                        return false;
                    if (p.ChildPlan?.UnionTable is not null)
                    {
                        if (!TryStageNilForChildPlan(p.ChildPlan, p.ItemType, p.IsNullableValueType, out PendingObject? nilUnion) || !r.TryConsumeNilElementBody())
                            return false;
                        entryVal = nilUnion;
                    }
                    else
                    {
                        if ((p.ItemType.IsValueType && !p.IsNullableValueType) || !r.TryConsumeNilElementBody())
                            return false;
                        entryVal = null;
                    }
                }
                else if (r.StructuralError || !ReadPendingObject(p.ChildPlan!, ref r, out PendingObject? childPending))
                {
                    return false;
                }
                else
                {
                    entryVal = childPending;
                }
            }
            else // CollectionDictionary
            {
                FastReadProp valProp = p.ValueProp!;
                if (r.HasDisallowedRoutineElementAttributes()) return false;
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || valProp.CollectionKind == FastCollectionKind.ImmutableArray || !r.TryConsumeNilElementBody())
                        return false;
                    entryVal = null;
                }
                else if (r.StructuralError)
                {
                    return false;
                }
                else if (valProp.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
                {
                    if (!TryReadScalarCollectionWithShape(valProp, ref r, out entryVal))
                        return false;
                }
                else if (valProp.Kind is FastPropKind.NestedArray or FastPropKind.NestedList)
                {
                    if (!TryReadNestedPendingCollection(valProp, ref r, out List<PendingObject?>? nestedItems))
                        return false;
                    entryVal = nestedItems;
                }
                else
                {
                    if (!TryReadPendingDictionary(valProp, ref r, out PendingDictionary? innerDict))
                        return false;
                    entryVal = innerDict;
                }
            }

            if (!TryReadDictionaryEntryEnd(ref r))
                return false;
            staged.Entries.Add((key, entryVal));
        }

        pending = staged;
        return true;
    }

    private static object MaterializePendingDictionary(
        PendingDictionary pending, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options)
    {
        CollectionShape shape = pending.Shape;
        FastReadProp prop = pending.Prop;
        object builder = shape.Create!();
        var dict = (IDictionary)builder;
        List<(string Key, object? Value)> entries = pending.Entries;

        for (int i = 0; i < entries.Count; i++)
        {
            (string key, object? rawVal) = entries[i];
            object? materialized;
            if (rawVal is null)
            {
                materialized = null;
            }
            else if (prop.Kind == FastPropKind.NestedDictionary)
            {
                materialized = MaterializePendingObject((PendingObject)rawVal, utf8Xml, options);
            }
            else if (prop.Kind == FastPropKind.CollectionDictionary)
            {
                FastReadProp valProp = prop.ValueProp!;
                if (valProp.Kind is FastPropKind.NestedArray or FastPropKind.NestedList)
                    materialized = MaterializeNestedCollection(valProp.CollectionShape!, (List<PendingObject?>)rawVal, utf8Xml, options);
                else if (ReflectionFastCommon.IsDictionaryPropKind(valProp.Kind))
                    materialized = MaterializePendingDictionary((PendingDictionary)rawVal, utf8Xml, options);
                else
                    materialized = rawVal;
            }
            else
            {
                materialized = rawVal;
            }
            dict.Add(key, materialized);
        }

        return CompleteCollectionBuilder(shape, builder);
    }

    private static bool TryReadDictionaryWithShape(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        CollectionShape shape = p.CollectionShape!;
        object builder = shape.Create!();
        if (r.IsSelfClosing)
        {
            result = CompleteCollectionBuilder(shape, builder);
            return true;
        }

        var dict = (IDictionary)builder;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs))
                return false;
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions))
                return false;
            if (dict.Contains(key))
                return false;
            if (!TryReadDictionaryValueStart(ref r))
                return false;

            object? entryVal;
            if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (r.HasDisallowedRoutineElementAttributes()) return false;
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || (!p.IsNullableValueType && !ReflectionFastCommon.IsReferenceScalar(p.Scalar)) || !r.TryConsumeNilElementBody())
                        return false;
                    entryVal = null;
                }
                else if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out entryVal))
                {
                    return false;
                }
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                        return false;
                    if (p.ChildPlan?.UnionTable is not null)
                    {
                        if (!TryResolveNilForChildPlan(p.ChildPlan, p.ItemType, p.IsNullableValueType, out entryVal) || !r.TryConsumeNilElementBody())
                            return false;
                    }
                    else
                    {
                        if ((p.ItemType.IsValueType && !p.IsNullableValueType) || !r.TryConsumeNilElementBody())
                            return false;
                        entryVal = null;
                    }
                }
                else if (r.StructuralError || !ReadObjectDispatch(p.ChildPlan!, ref r, out entryVal))
                {
                    return false;
                }
            }
            else // CollectionDictionary
            {
                FastReadProp valProp = p.ValueProp!;
                if (r.HasDisallowedRoutineElementAttributes()) return false;
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError || valProp.CollectionKind == FastCollectionKind.ImmutableArray || !r.TryConsumeNilElementBody())
                        return false;
                    entryVal = null;
                }
                else if (r.StructuralError)
                {
                    return false;
                }
                else if (valProp.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
                {
                    if (!TryReadScalarCollectionWithShape(valProp, ref r, out entryVal))
                        return false;
                }
                else if (valProp.Kind is FastPropKind.NestedArray or FastPropKind.NestedList)
                {
                    if (!TryReadNestedCollectionWithShape(valProp, ref r, out entryVal))
                        return false;
                }
                else
                {
                    if (!TryReadDictionaryWithShape(valProp, ref r, out entryVal))
                        return false;
                }
            }

            if (!TryReadDictionaryEntryEnd(ref r))
                return false;
            dict.Add(key, entryVal);
        }

        result = CompleteCollectionBuilder(shape, builder);
        return true;
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Dictionary Support
    // -------------------------------------------------------------------------

    private static object ReadDictionaryFromCoreReader(
        FastReadProp p, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);
        CollectionShape shape = p.CollectionShape!;
        object builder = shape.Create!();
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty)
        {
            var dict = (IDictionary)builder;
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    if (!string.Equals(reader.LocalName, "Entry", StringComparison.Ordinal) ||
                        reader.NamespaceURI.Length != 0)
                    {
                        XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                        continue;
                    }
                    if (currentDepth + 1 >= maxDepth)
                        XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

                    string? key = reader.GetAttribute("key");
                    if (key is null)
                        CoreXmlFastHelper.ThrowError(reader, "A dictionary entry needs a key attribute.");
                    CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: false);
                    if (dict.Contains(key))
                        CoreXmlFastHelper.ThrowError(reader, "Duplicate dictionary key.");
                    if (reader.IsEmptyElement)
                        CoreXmlFastHelper.ThrowError(reader, "A dictionary entry needs one Value element.");

                    reader.ReadStartElement();
                    CoreXmlNodeType valueNode = reader.MoveToContent();
                    if (valueNode != CoreXmlNodeType.Element ||
                        !string.Equals(reader.LocalName, "Value", StringComparison.Ordinal) ||
                        reader.NamespaceURI.Length != 0)
                    {
                        CoreXmlFastHelper.ThrowError(reader, "A dictionary entry needs one Value element.");
                    }

                    int valueDepth = currentDepth + 2;
                    if (valueDepth >= maxDepth)
                        XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

                    object? entryVal;
                    if (CoreXmlFastHelper.IsNilElement(reader))
                    {
                        if (p.Kind == FastPropKind.NestedDictionary && p.ChildPlan?.UnionTable is not null)
                        {
                            entryVal = ReadNilUnionFromCoreReader(p.ChildPlan, p.ItemType, reader, options);
                        }
                        else
                        {
                            if (p.ItemType.IsValueType && !p.IsNullableValueType)
                                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, p.ItemType);
                            ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
                            CoreXmlFastHelper.ConsumeNilElement(reader);
                            entryVal = null;
                        }
                    }
                    else if (p.Kind == FastPropKind.ScalarDictionary)
                    {
                        entryVal = ReadScalarElementFromCoreReader(reader, p.Scalar, p.ItemType, options);
                    }
                    else if (p.Kind == FastPropKind.NestedDictionary)
                    {
                        entryVal = ReadObjectFromCoreReader(p.ChildPlan!, reader, valueDepth, maxDepth, options);
                    }
                    else
                    {
                        entryVal = ReadMatchedElementFromCoreReader(p.ValueProp!, reader, valueDepth, maxDepth, options);
                    }

                    CoreXmlNodeType endNode = reader.MoveToContent();
                    if (endNode != CoreXmlNodeType.EndElement)
                        CoreXmlFastHelper.ThrowError(reader, "A dictionary entry needs exactly one Value.");
                    reader.ReadEndElement();
                    dict.Add(key, entryVal);
                    continue;
                }
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, "Expected a collection item.");
                }
                if (!reader.Read())
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            }
            reader.ReadEndElement();
        }
        return CompleteCollectionBuilder(shape, builder);
    }

    // -------------------------------------------------------------------------
    // Modern Collection & Dictionary Wrappers (Compiled JIT + Roots)
    // -------------------------------------------------------------------------

    private static ReadOnlyCollection<T>? WrapReadOnlyCollectionOrNull<T>(List<T>? list) =>
        list is null ? null : list.Count == 0 ? ReadOnlyCollection<T>.Empty : new ReadOnlyCollection<T>(list);

    private static FrozenSet<T>? WrapFrozenSetOrNull<T>(List<T>? list) =>
        list is null ? null : list.Count == 0 ? FrozenSet<T>.Empty : FrozenSet.ToFrozenSet(list);

    private static FrozenDictionary<string, TValue>? WrapFrozenDictionaryOrNull<TValue>(Dictionary<string, TValue>? dict) =>
        dict is null ? null : dict.Count == 0 ? FrozenDictionary<string, TValue>.Empty : FrozenDictionary.ToFrozenDictionary(dict);

    private static ImmutableDictionary<string, TValue>? WrapImmutableDictionaryOrNull<TValue>(Dictionary<string, TValue>? dict) =>
        dict is null ? null : dict.Count == 0 ? ImmutableDictionary<string, TValue>.Empty : ImmutableDictionary.CreateRange(dict);

    // -------------------------------------------------------------------------
    // Compiled JIT Zero-Boxing Typed Dictionary Readers
    // -------------------------------------------------------------------------

    private static Dictionary<TKey, TValue> CreateDefaultDictionary<TKey, TValue>() where TKey : notnull => [];

    private static bool TryReadStringDictionaryElem(ref FastXmlReader r, out Dictionary<string, string?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, string?> dict = CreateDefaultDictionary<string, string?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadStringElem(ref r, out string? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadByteArrayDictionaryElem(ref FastXmlReader r, out Dictionary<string, byte[]?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, byte[]?> dict = CreateDefaultDictionary<string, byte[]?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadByteArrayElem(ref r, out byte[]? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadUriDictionaryElem(ref FastXmlReader r, out Dictionary<string, Uri?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, Uri?> dict = CreateDefaultDictionary<string, Uri?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadUriElem(ref r, out Uri? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadVersionDictionaryElem(ref FastXmlReader r, out Dictionary<string, Version?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, Version?> dict = CreateDefaultDictionary<string, Version?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadVersionElem(ref r, out Version? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadRefScalarDictionaryElem<TValue>(ref FastXmlReader r, out Dictionary<string, TValue?>? result)
        where TValue : class
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TValue?> dict = CreateDefaultDictionary<string, TValue?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadRefScalarElem(ref r, out TValue? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadScalarDictionaryElem<TValue>(ref FastXmlReader r, out Dictionary<string, TValue>? result)
        where TValue : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TValue> dict = CreateDefaultDictionary<string, TValue>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.TryReadFastDictionaryEntryOpenTag(out string? key))
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
                if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                    continue;
                }
                if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out key, r.DisallowUnmappedOptions))
                {
                    result = null;
                    return false;
                }
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadScalarValue(ref r, out TValue val) || !TryReadDictionaryEntryEnd(ref r) || !dict.TryAdd(key, val))
            {
                result = null;
                return false;
            }
        }
        result = dict;
        return true;
    }

    private static bool TryReadNullableScalarDictionaryElem<TValue>(ref FastXmlReader r, out Dictionary<string, TValue?>? result)
        where TValue : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TValue?> dict = CreateDefaultDictionary<string, TValue?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || r.HasDisallowedRoutineElementAttributes())
            {
                result = null;
                return false;
            }
            TValue? val;
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                val = null;
            }
            else if (r.StructuralError || !TryReadScalarValue(ref r, out TValue nonNull))
            {
                result = null;
                return false;
            }
            else
            {
                val = nonNull;
            }
            if (!TryReadDictionaryEntryEnd(ref r)) { result = null; return false; }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadDataContractEnumDictionaryElem<TValue>(ref FastXmlReader r, out Dictionary<string, TValue>? result)
        where TValue : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TValue> dict = CreateDefaultDictionary<string, TValue>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadDataContractEnumElem(ref r, out TValue val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadNullableDataContractEnumDictionaryElem<TValue>(ref FastXmlReader r, out Dictionary<string, TValue?>? result)
        where TValue : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TValue?> dict = CreateDefaultDictionary<string, TValue?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadNullableDataContractEnumElem(ref r, out TValue? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadDataContractDateTimeOffsetDictionaryElem(ref FastXmlReader r, out Dictionary<string, DateTimeOffset>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, DateTimeOffset> dict = CreateDefaultDictionary<string, DateTimeOffset>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadDataContractDateTimeOffsetElem(ref r, out DateTimeOffset val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadNullableDataContractDateTimeOffsetDictionaryElem(ref FastXmlReader r, out Dictionary<string, DateTimeOffset?>? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, DateTimeOffset?> dict = CreateDefaultDictionary<string, DateTimeOffset?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r) || !TryReadNullableDataContractDateTimeOffsetElem(ref r, out DateTimeOffset? val) || !TryReadDictionaryEntryEnd(ref r))
            {
                result = null;
                return false;
            }
            dict.Add(key, val);
        }
        result = dict;
        return true;
    }

    private static bool TryReadNestedDictionaryElem<TItem>(
        FastReadPlan childPlan, ref FastXmlReader r, out Dictionary<string, TItem?>? result)
        where TItem : class
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TItem?> dict = CreateDefaultDictionary<string, TItem?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r)) { result = null; return false; }

            TItem? item;
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                {
                    result = null;
                    return false;
                }
                if (childPlan.UnionTable is not null)
                {
                    if (!TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) || !r.TryConsumeNilElementBody())
                    {
                        result = null;
                        return false;
                    }
                    item = (TItem?)nilUnion;
                }
                else
                {
                    if (!r.TryConsumeNilElementBody())
                    {
                        result = null;
                        return false;
                    }
                    item = null;
                }
            }
            else if (r.StructuralError || !ReadObjectDispatch(childPlan, ref r, out object? itemObj))
            {
                result = null;
                return false;
            }
            else
            {
                item = (TItem)itemObj!;
            }

            if (!TryReadDictionaryEntryEnd(ref r)) { result = null; return false; }
            dict.Add(key, item);
        }
        result = dict;
        return true;
    }

    private static bool TryReadNestedStructDictionaryElem<TItem>(
        FastReadPlan childPlan, ref FastXmlReader r, out Dictionary<string, TItem>? result)
        where TItem : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TItem> dict = CreateDefaultDictionary<string, TItem>();
        if (r.IsSelfClosing) { result = dict; return true; }

        bool isUnion = childPlan.UnionTable is not null;
        CompiledTypedReader<TItem>? compiled = isUnion ? null : GetOrCompileTypedStructReader<TItem>(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r)) { result = null; return false; }

            TItem item;
            if (r.HasAttributes && r.IsNilElement())
            {
                if (isUnion && !r.StructuralError && !r.HasDisallowedRoutineElementAttributes() &&
                    TryResolveNilForChildPlan(childPlan, typeof(TItem), isNullableValueType: false, out object? nilUnion) &&
                    r.TryConsumeNilElementBody())
                {
                    item = (TItem)nilUnion!;
                }
                else
                {
                    result = null;
                    return false;
                }
            }
            else if (r.StructuralError ||
                     (!isUnion && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute()))
            {
                result = null;
                return false;
            }
            else if (isUnion)
            {
                if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) { result = null; return false; }
                item = (TItem)unionObj!;
            }
            else if (compiled is not null)
            {
                if (!compiled(childPlan, ref r, out item)) { result = null; return false; }
            }
            else
            {
                if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) { result = null; return false; }
                item = (TItem)itemObj!;
            }

            if (!TryReadDictionaryEntryEnd(ref r)) { result = null; return false; }
            dict.Add(key, item);
        }
        result = dict;
        return true;
    }

    private static bool TryReadNestedNullableStructDictionaryElem<TItem>(
        FastReadPlan childPlan, ref FastXmlReader r, out Dictionary<string, TItem?>? result)
        where TItem : struct
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        Dictionary<string, TItem?> dict = CreateDefaultDictionary<string, TItem?>();
        if (r.IsSelfClosing) { result = dict; return true; }

        bool isUnion = childPlan.UnionTable is not null;
        CompiledTypedReader<TItem>? compiled = isUnion ? null : GetOrCompileTypedStructReader<TItem>(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { result = null; return false; }
            if (!localName.SequenceEqual("Entry"u8) || !string.IsNullOrEmpty(elemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? key, r.DisallowUnmappedOptions) || dict.ContainsKey(key))
            {
                result = null;
                return false;
            }
            if (!TryReadDictionaryValueStart(ref r)) { result = null; return false; }

            TItem? item;
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody())
                {
                    result = null;
                    return false;
                }
                item = null;
            }
            else if (r.StructuralError ||
                     (!isUnion && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute()))
            {
                result = null;
                return false;
            }
            else if (isUnion)
            {
                if (!ReadUnionInterpreted(childPlan, ref r, out object? unionObj)) { result = null; return false; }
                item = (TItem)unionObj!;
            }
            else if (compiled is not null)
            {
                if (!compiled(childPlan, ref r, out TItem nonNull)) { result = null; return false; }
                item = nonNull;
            }
            else
            {
                if (!ReadObjectInterpreted(childPlan, ref r, out object? itemObj)) { result = null; return false; }
                item = (TItem)itemObj!;
            }

            if (!TryReadDictionaryEntryEnd(ref r)) { result = null; return false; }
            dict.Add(key, item);
        }
        result = dict;
        return true;
    }

    private static bool TryReadCollectionDictionaryElem(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        if (r.HasDisallowedRoutineElementAttributes()) { result = null; return false; }
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        return TryReadDictionaryWithShape(p, ref r, out result);
    }

    // -------------------------------------------------------------------------
    // Root Dictionary Read Entry Builder & Root Readers
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootReadEntry? BuildRootDictionaryReadEntry(
        Type returnType,
        FastCollectionKind dictKind,
        Type valType,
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
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(valType, options, out bool hasValConverter) || hasValConverter)
            return null;

        CollectionShape? dictShape = TryGetCollectionShapeSafe(options, returnType);
        if (dictShape is null || !dictShape.IsDictionary)
            return null;

        Type actualVal = Nullable.GetUnderlyingType(valType) ?? valType;
        bool nullableVal = Nullable.GetUnderlyingType(valType) is not null;
        FastScalarKind valScalar = ReflectionFastCommon.GetScalarKind(actualVal, useDcEnums, useDcDto);
        if (valScalar != FastScalarKind.None)
        {
            bool hasDto = valScalar is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
            bool hasEnums = valScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
            var prop = new FastReadProp(
                FastPropKind.ScalarDictionary,
                valScalar,
                nullableVal,
                rootName,
                rootNs,
                setter: null,
                autoProp: null,
                clrField: null,
                memberType: returnType,
                itemType: valType,
                childPlan: null,
                itemName: "Entry",
                itemNamespace: string.Empty,
                propIndex: 0,
                collectionKind: dictKind,
                collectionShape: dictShape);

            RootCollectionFastReader? fastReader = (!forceDeferred && RuntimeFeature.IsDynamicCodeSupported)
                ? TryBindScalarRootDictionaryReader(valScalar, actualVal, nullableVal)
                : static (p, ref r, out res) => TryReadDictionaryWithShape(p, ref r, out res);
            if (fastReader is null)
                return null;

            return new FastRootReadEntry(
                isScalar: false,
                allowNil: true,
                valid4e: valid4e,
                requiredMaxDepth: valScalar == FastScalarKind.DataContractDateTimeOffset ? 4 : 3,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: false,
                prop: prop,
                fastCollectionReader: fastReader,
                requiresDeferredMaterialization: forceDeferred);
        }

        if (Scalar.IsSupported(valType) || Scalar.IsSupported(actualVal))
            return null;

        bool allowNested = rootInfo is null
            ? ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true)
            : options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext;

        if (ReflectionFastCommon.TryClassifyCollectionType(valType, out _, out _) ||
            ReflectionFastCommon.TryClassifyDictionaryType(valType, out _, out _))
        {
            if (requireCachedPlan)
            {
                cacheable = false;
                return null;
            }
            int reqDepth = 3;
            bool hasNested = false;
            bool hasDto = false;
            bool hasEnums = false;
            bool hasIsRef = false;
            bool hasDisallow = false;
            bool reqDeferred = !RuntimeFeature.IsDynamicCodeSupported || forceDeferred;
            bool hasLeafConv = false;
            bool hasCiCollision = false;
            bool hasPolyInGraph = false;
            bool hasUnionInGraph = false;
            bool hasXsiTypeUnionInGraph = false;
            bool isCyclic = false;
            bool hasDiscCiCol = false;
            var session = new PlanBuildSession(useDcEnums, useDcDto, optionsScoped, forceDeferred);
            FastReadProp? dictProp = TryBuildDictionaryReadProp(
                returnType, dictKind, valType, rootName, rootNs,
                setter: null, autoProp: null, clrField: null, propIndex: 0, paramSlot: -1,
                isSetNullable: true, hasDefaultValue: false, defaultValue: null,
                options, allowNested, session,
                baseDepth: 1, nestingDepth: 0,
                ref valid4e, ref reqDepth, ref hasNested, ref hasDto, ref hasEnums,
                ref hasIsRef, ref hasDisallow, ref reqDeferred, ref hasLeafConv, ref hasCiCollision,
                ref hasPolyInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclic, ref hasDiscCiCol);
            if (dictProp is null)
                return null;

            if (session.HasCycles)
            {
                session.PropagateCycles();
                isCyclic = true;
                for (int i = 0; i < session.AllPlans.Count; i++)
                {
                    FastReadPlan sp = session.AllPlans[i];
                    valid4e &= sp.ValidForFourthEdition;
                    hasDto |= sp.HasDateTimeOffset;
                    hasEnums |= sp.HasEnums;
                    hasIsRef |= sp.HasIsReference;
                    hasDisallow |= sp.HasDisallowInGraph;
                    reqDeferred |= sp.RequiresDeferredMaterialization;
                    hasLeafConv |= sp.HasLeafConverters;
                    hasCiCollision |= sp.HasCaseInsensitiveCollisionInGraph;
                    hasPolyInGraph |= sp.HasPolymorphismInGraph;
                    hasUnionInGraph |= sp.HasUnionInGraph;
                    hasXsiTypeUnionInGraph |= sp.HasXsiTypeUnionInGraph;
                    hasDiscCiCol |= sp.HasDiscriminatorCaseInsensitiveCollision;
                }
            }

            if (!optionsScoped && (hasUnionInGraph || hasPolyInGraph))
                cacheable = false;

            return new FastRootReadEntry(
                isScalar: false,
                allowNil: true,
                valid4e: valid4e,
                requiredMaxDepth: reqDepth,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: hasIsRef,
                prop: dictProp,
                fastCollectionReader: reqDeferred ? null : static (FastReadProp p, ref FastXmlReader r, out object? res) => TryReadDictionaryWithShape(p, ref r, out res),
                requiresDeferredMaterialization: reqDeferred,
                hasLeafConverters: hasLeafConv,
                hasCaseInsensitiveCollisionInGraph: hasCiCollision,
                hasPolymorphismInGraph: hasPolyInGraph,
                hasXsiTypeUnionInGraph: hasXsiTypeUnionInGraph,
                isCyclicGraph: isCyclic,
                hasDiscriminatorCaseInsensitiveCollision: hasDiscCiCol);
        }

        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualVal, options))
            return null;

        bool childInfoCached = options.TryGetCachedTypeInfo(actualVal, out XmlTypeInfo? childInfo);
        if (!childInfoCached)
        {
            if (requireCachedPlan)
            {
                cacheable = false;
                return null;
            }
            childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualVal, options, allowPreserveInitOnly: true);
        }
        if (childInfo is null)
        {
            cacheable = false;
            return null;
        }

        // Never insert ephemeral/uncached XmlTypeInfo instances into s_optionsScopedReadPlans.
        // Also never cache a root-dictionary nested plan under optionsScoped=true if childInfo is polymorphic or a union.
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
        bool deferredRoot = forceDeferred || cp.RequiresDeferredMaterialization || !RuntimeFeature.IsDynamicCodeSupported;

        var nestedDictProp = new FastReadProp(
            FastPropKind.NestedDictionary,
            FastScalarKind.None,
            isNullable: nullableVal,
            rootName,
            rootNs,
            setter: null,
            autoProp: null,
            clrField: null,
            memberType: returnType,
            itemType: valType,
            childPlan: cp,
            itemName: "Entry",
            itemNamespace: string.Empty,
            propIndex: 0,
            collectionKind: dictKind,
            collectionShape: dictShape);

        RootCollectionFastReader? nestedReader = deferredRoot
            ? null
            : BindNestedRootDictionaryReader(actualVal, nullableVal);

        return new FastRootReadEntry(
            isScalar: false,
            allowNil: true,
            valid4e: valid4e,
            requiredMaxDepth: 2 + cp.RequiredMaxDepth,
            hasDateTimeOffset: cp.HasDateTimeOffset,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: cp.HasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: cp.HasIsReference,
            prop: nestedDictProp,
            fastCollectionReader: nestedReader,
            requiresDeferredMaterialization: deferredRoot,
            hasLeafConverters: cp.HasLeafConverters,
            hasCaseInsensitiveCollisionInGraph: cp.HasCaseInsensitiveCollisionInGraph,
            hasPolymorphismInGraph: cp.HasPolymorphismInGraph,
            hasXsiTypeUnionInGraph: cp.HasXsiTypeUnionInGraph,
            isCyclicGraph: cp.IsCyclicGraph,
            hasDiscriminatorCaseInsensitiveCollision: cp.HasDiscriminatorCaseInsensitiveCollision);
    }

    private static object FinalizeTypedDictionaryRoot<TValue>(FastCollectionKind kind, Dictionary<string, TValue> dict) => kind switch
    {
        FastCollectionKind.FrozenDictionary => dict.Count == 0 ? FrozenDictionary<string, TValue>.Empty : FrozenDictionary.ToFrozenDictionary(dict),
        FastCollectionKind.ImmutableDictionary => dict.Count == 0 ? ImmutableDictionary<string, TValue>.Empty : ImmutableDictionary.CreateRange(dict),
        _ => dict,
    };

    [RequiresDynamicCode("Binds closed generic root scalar dictionary reader.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualVal is verified as a value type before closing struct-constrained root readers.")]
    private static RootCollectionFastReader? TryBindScalarRootDictionaryReader(
        FastScalarKind valScalar, Type actualVal, bool nullableVal)
    {
        if (valScalar == FastScalarKind.String)
        {
            return static (p, ref r, out res) =>
            {
                if (!TryReadStringDictionaryElem(ref r, out Dictionary<string, string?>? dict) || dict is null) { res = null; return false; }
                res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                return true;
            };
        }
        if (valScalar == FastScalarKind.ByteArray)
        {
            return static (p, ref r, out res) =>
            {
                if (!TryReadByteArrayDictionaryElem(ref r, out Dictionary<string, byte[]?>? dict) || dict is null) { res = null; return false; }
                res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                return true;
            };
        }
        if (valScalar == FastScalarKind.Uri)
        {
            return static (p, ref r, out res) =>
            {
                if (!TryReadUriDictionaryElem(ref r, out Dictionary<string, Uri?>? dict) || dict is null) { res = null; return false; }
                res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                return true;
            };
        }
        if (valScalar == FastScalarKind.Version)
        {
            return static (p, ref r, out res) =>
            {
                if (!TryReadVersionDictionaryElem(ref r, out Dictionary<string, Version?>? dict) || dict is null) { res = null; return false; }
                res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                return true;
            };
        }
        if (ReflectionFastCommon.IsReferenceScalar(valScalar))
        {
            return typeof(ReflectionFastRead)
                .GetMethod(nameof(ReadRootRefScalarDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualVal)
                .CreateDelegate<RootCollectionFastReader>();
        }
        if (valScalar == FastScalarKind.DataContractDateTimeOffset)
        {
            return nullableVal
                ? static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadNullableDataContractDateTimeOffsetDictionaryElem(ref r, out Dictionary<string, DateTimeOffset?>? dict) || dict is null) { res = null; return false; }
                    res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                    return true;
                }
                : static (FastReadProp p, ref FastXmlReader r, out object? res) =>
                {
                    if (!TryReadDataContractDateTimeOffsetDictionaryElem(ref r, out Dictionary<string, DateTimeOffset>? dict) || dict is null) { res = null; return false; }
                    res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
                    return true;
                };
        }
        if (!actualVal.IsValueType)
            return null;

        bool isDcEnum = valScalar == FastScalarKind.DataContractEnum;
        string methodName = nullableVal
            ? (isDcEnum ? nameof(ReadRootNullableDataContractEnumDictionary) : nameof(ReadRootNullableScalarDictionary))
            : (isDcEnum ? nameof(ReadRootDataContractEnumDictionary) : nameof(ReadRootScalarDictionary));
        return typeof(ReflectionFastRead)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualVal)
            .CreateDelegate<RootCollectionFastReader>();
    }

    [RequiresDynamicCode("Binds closed generic root nested dictionary reader.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualVal is verified as class or value type before closing constrained root dictionary readers.")]
    private static RootCollectionFastReader BindNestedRootDictionaryReader(Type actualVal, bool nullableVal)
    {
        string methodName = actualVal.IsValueType
            ? (nullableVal ? nameof(ReadRootNestedNullableStructDictionary) : nameof(ReadRootNestedStructDictionary))
            : nameof(ReadRootNestedDictionary);
        return typeof(ReflectionFastRead)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualVal)
            .CreateDelegate<RootCollectionFastReader>();
    }

    private static bool ReadRootRefScalarDictionary<TValue>(FastReadProp p, ref FastXmlReader r, out object? res) where TValue : class
    {
        if (!TryReadRefScalarDictionaryElem<TValue>(ref r, out Dictionary<string, TValue?>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootScalarDictionary<TValue>(FastReadProp p, ref FastXmlReader r, out object? res) where TValue : struct
    {
        if (!TryReadScalarDictionaryElem<TValue>(ref r, out Dictionary<string, TValue>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootNullableScalarDictionary<TValue>(FastReadProp p, ref FastXmlReader r, out object? res) where TValue : struct
    {
        if (!TryReadNullableScalarDictionaryElem<TValue>(ref r, out Dictionary<string, TValue?>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootDataContractEnumDictionary<TValue>(FastReadProp p, ref FastXmlReader r, out object? res) where TValue : struct
    {
        if (!TryReadDataContractEnumDictionaryElem<TValue>(ref r, out Dictionary<string, TValue>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootNullableDataContractEnumDictionary<TValue>(FastReadProp p, ref FastXmlReader r, out object? res) where TValue : struct
    {
        if (!TryReadNullableDataContractEnumDictionaryElem<TValue>(ref r, out Dictionary<string, TValue?>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootNestedDictionary<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : class
    {
        if (!TryReadNestedDictionaryElem<TItem>(p.ChildPlan!, ref r, out Dictionary<string, TItem?>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootNestedStructDictionary<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        if (!TryReadNestedStructDictionaryElem<TItem>(p.ChildPlan!, ref r, out Dictionary<string, TItem>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }

    private static bool ReadRootNestedNullableStructDictionary<TItem>(FastReadProp p, ref FastXmlReader r, out object? res) where TItem : struct
    {
        if (!TryReadNestedNullableStructDictionaryElem<TItem>(p.ChildPlan!, ref r, out Dictionary<string, TItem?>? dict) || dict is null) { res = null; return false; }
        res = FinalizeTypedDictionaryRoot(p.CollectionKind, dict);
        return true;
    }
}
