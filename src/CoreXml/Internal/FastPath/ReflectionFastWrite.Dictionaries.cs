using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private const int MaxNestedWriteDictionaryValueDepth = 4;

    private static readonly byte[] s_dictEntryKeyPrefix = "<Entry key=\""u8.ToArray();
    private static readonly byte[] s_dictEntryCloseValueOpen = "\"><Value>"u8.ToArray();
    private static readonly byte[] s_dictEntryNsCloseValueOpen = "\" xmlns=\"\"><Value>"u8.ToArray();
    private static readonly byte[] s_dictValueCloseEntryClose = "</Value></Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryCloseEmptyValue = "\"><Value /></Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryNsCloseEmptyValue = "\" xmlns=\"\"><Value /></Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryCloseNilValue =
        Encoding.UTF8.GetBytes("\"><Value xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" /></Entry>");
    private static readonly byte[] s_dictEntryNsCloseNilValue =
        Encoding.UTF8.GetBytes("\" xmlns=\"\"><Value xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" /></Entry>");
    private static readonly byte[] s_dictEntryCloseNilValuePrebound = "\"><Value xsi:nil=\"true\" /></Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryNsCloseNilValuePrebound = "\" xmlns=\"\"><Value xsi:nil=\"true\" /></Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryCloseTag = "</Entry>"u8.ToArray();
    private static readonly byte[] s_dictEntryOpenEnd = "\">"u8.ToArray();
    private static readonly byte[] s_dictEntryNsOpenEnd = "\" xmlns=\"\">"u8.ToArray();
    private static readonly byte[] s_dictValueOpenTag = "<Value>"u8.ToArray();
    private static readonly byte[] s_dictValueOpenPrefix = "<Value"u8.ToArray();
    private static readonly byte[] s_dictValueCloseTag = "</Value>"u8.ToArray();
    private static readonly byte[] s_dictValueEmptyTag = "<Value />"u8.ToArray();
    private static readonly byte[] s_dictValueNilTag =
        Encoding.UTF8.GetBytes("<Value xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" />");
    private static readonly byte[] s_dictValueNilTagPrebound = "<Value xsi:nil=\"true\" />"u8.ToArray();

    private static readonly MethodInfo s_writeStringDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeByteArrayDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeUriDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteUriDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeVersionDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteVersionDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeRefScalarDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteRefScalarDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeScalarDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNullableScalarDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedStructDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedStructDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedNullableStructDictElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedNullableStructDictionaryElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;

    // -------------------------------------------------------------------------
    // Dictionary Key Policy & Entry Writing Helpers
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string TransformDictionaryKey(string rawKey, XmlNamingPolicy keyPolicy, ref HashSet<string>? seenKeys)
    {
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
        ArgumentNullException.ThrowIfNull(rawKey, "key");
#pragma warning restore MA0015
        string converted = keyPolicy.ConvertName(rawKey)
            ?? throw new InvalidOperationException("The dictionary key naming policy returned null.");
        seenKeys ??= [with(StringComparer.Ordinal)];
        if (!seenKeys.Add(converted))
            ThrowHelper.ThrowXmlProcessingException("Dictionary key naming policy produced a duplicate key.");
        return converted;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string PrepareDictionaryEntryKeyForWrite(
        object? key, bool allowNullWhenNoPolicy, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys)
    {
        if (keyPolicy is null)
        {
            if (key is null)
            {
                if (allowNullWhenNoPolicy)
                    return string.Empty;
                ArgumentNullException.ThrowIfNull(key);
            }
            return (string)key;
        }
        string? strKey = (string?)key;
        ArgumentNullException.ThrowIfNull(strKey, nameof(key));
        return TransformDictionaryKey(strKey, keyPolicy, ref seenKeys);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDictionaryEntryOpen(ref FastUtf8Buffer sb, string attrKey, bool entryNeedsEmptyNs)
    {
        sb.WriteBytes(s_dictEntryKeyPrefix);
        if (attrKey.Length != 0)
            FastXmlEscape.WriteValidatedAttribute(ref sb, attrKey);
        sb.WriteBytes(entryNeedsEmptyNs ? s_dictEntryNsOpenEnd : s_dictEntryOpenEnd);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte[] GetDictEntryNilCloseBytes(bool entryNeedsEmptyNs, bool xsiPrebound) =>
        entryNeedsEmptyNs
            ? (xsiPrebound ? s_dictEntryNsCloseNilValuePrebound : s_dictEntryNsCloseNilValue)
            : (xsiPrebound ? s_dictEntryCloseNilValuePrebound : s_dictEntryCloseNilValue);

    private static CollectionShape? TryGetWriteCollectionShapeSafe(XmlSerializerOptions options, Type collectionType)
    {
        try
        {
            CollectionShape shape = options.GetCollection(collectionType);
            return shape.ItemType is not null ? shape : null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (MissingMethodException)
        {
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Plan Builder Helpers for String-Keyed Dictionaries
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteProp? TryBuildDictionaryWriteProp(
        Type dictType,
        FastCollectionKind dictKind,
        Type valueType,
        Func<object, object?> getter,
        PropertyInfo? autoProp,
        FieldInfo? clrField,
        string propName,
        string propNs,
        string propPrefix,
        string dictDefaultNs,
        int litBase,
        bool xsiPrebound,
        FastMemberIgnoreMode ignoreMode,
        bool isRequired,
        bool isGetNullable,
        bool hasDefaultValue,
        object? defaultValue,
        Func<object, bool>? defaultValueTest,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        int baseDepth,
        int nestingDepth,
        ref bool valid4e,
        ref bool hasNamespaces,
        ref bool hasNestedChildren,
        ref bool hasCollections,
        ref bool hasDictionaries,
        ref bool hasTextProp,
        ref bool allAutoProps,
        ref bool hasRequiredAttributes,
        ref bool hasExplicitNeverIgnoreCondition,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasImmutableArray,
        ref bool hasNonNullableStructProp,
        ref bool hasLeafConverters,
        ref bool hasDefaultValues,
        ref bool hasQNameAttributes,
        ref bool hasNonEmptyChildElementNamespaces,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision,
        ref int requiredMaxDepth)
    {
        if (nestingDepth > MaxNestedWriteDictionaryValueDepth)
            return null;
        if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit &&
            (!ReflectionFastCommon.TryFindNonFastElementConverter(valueType, options, out bool hasValConverter, allowNested) || hasValConverter))
            return null;

        PrefixBindingTable? prefixes = session.Prefixes;
        bool useDataContractEnums = session.UseDataContractEnums;
        bool useDataContractDateTimeOffset = session.UseDataContractDateTimeOffset;

        CollectionShape? dictShape = TryGetWriteCollectionShapeSafe(options, dictType);
        if (dictShape is null || !dictShape.IsDictionary)
            return null;

        Type actualVal = Nullable.GetUnderlyingType(valueType) ?? valueType;
        bool nullableVal = Nullable.GetUnderlyingType(valueType) is not null;
        FastScalarKind valScalar = ReflectionFastCommon.GetScalarKind(actualVal, useDataContractEnums, useDataContractDateTimeOffset);
        if (valScalar != FastScalarKind.None)
        {
            int depthNeeded = baseDepth + 2;
            if (valScalar == FastScalarKind.DataContractDateTimeOffset)
            {
                if (prefixes is not null && prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, string.Empty).Length != 0)
                    return null;
                hasDateTimeOffset = true;
                hasNamespaces = true;
                hasNonEmptyChildElementNamespaces = true;
                depthNeeded++;
            }
            else if (valScalar == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (valScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
            hasCollections = true;
            hasDictionaries = true;

            return new FastWriteProp(
                FastPropKind.ScalarDictionary,
                valScalar,
                nullableVal,
                getter,
                autoProp,
                clrField,
                actualType: dictType,
                memberType: dictType,
                name: propName,
                namespaceUri: propNs,
                childPlan: null,
                itemName: "Value",
                itemNs: string.Empty,
                literalBase: litBase,
                isUnwrapped: false,
                propPrefix: propPrefix,
                itemPrefix: string.Empty,
                xsiPrebound: xsiPrebound,
                ignoreMode: ignoreMode,
                collectionKind: dictKind,
                itemType: valueType,
                isRequired: isRequired,
                isGetNullable: isGetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                defaultValueTest: defaultValueTest,
                collectionShape: dictShape);
        }

        if (Scalar.IsSupported(valueType) || Scalar.IsSupported(actualVal))
            return null;

        if (ReflectionFastCommon.TryClassifyCollectionType(valueType, out FastCollectionKind innerColKind, out Type innerElemType))
        {
            FastWriteProp? innerColProp = TryBuildInnerCollectionWriteProp(
                valueType, innerColKind, innerElemType, xsiPrebound, options, allowNested, session,
                baseDepth + 2,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp, ref hasLeafConverters,
                ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            if (innerColProp is null)
                return null;

            hasCollections = true;
            hasDictionaries = true;
            return new FastWriteProp(
                FastPropKind.CollectionDictionary,
                FastScalarKind.None,
                isNullable: false,
                getter,
                autoProp,
                clrField,
                actualType: dictType,
                memberType: dictType,
                name: propName,
                namespaceUri: propNs,
                childPlan: null,
                itemName: "Value",
                itemNs: string.Empty,
                literalBase: litBase,
                isUnwrapped: false,
                propPrefix: propPrefix,
                itemPrefix: string.Empty,
                xsiPrebound: xsiPrebound,
                ignoreMode: ignoreMode,
                collectionKind: dictKind,
                itemType: valueType,
                isRequired: isRequired,
                isGetNullable: isGetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                defaultValueTest: defaultValueTest,
                collectionShape: dictShape,
                valueProp: innerColProp);
        }

        if (ReflectionFastCommon.TryClassifyDictionaryType(valueType, out FastCollectionKind innerDictKind, out Type innerValType))
        {
            FastWriteProp? innerDictProp = TryBuildDictionaryWriteProp(
                valueType, innerDictKind, innerValType,
                static o => o, autoProp: null, clrField: null,
                propName: "Value", propNs: string.Empty, propPrefix: string.Empty, dictDefaultNs: string.Empty,
                litBase: 0, xsiPrebound: xsiPrebound, ignoreMode: FastMemberIgnoreMode.NeverIgnore,
                isRequired: false, isGetNullable: true, hasDefaultValue: false, defaultValue: null, defaultValueTest: null,
                options, allowNested, session,
                baseDepth + 2, nestingDepth + 1,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp, ref hasLeafConverters,
                ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            if (innerDictProp is null)
                return null;

            hasCollections = true;
            hasDictionaries = true;
            return new FastWriteProp(
                FastPropKind.CollectionDictionary,
                FastScalarKind.None,
                isNullable: false,
                getter,
                autoProp,
                clrField,
                actualType: dictType,
                memberType: dictType,
                name: propName,
                namespaceUri: propNs,
                childPlan: null,
                itemName: "Value",
                itemNs: string.Empty,
                literalBase: litBase,
                isUnwrapped: false,
                propPrefix: propPrefix,
                itemPrefix: string.Empty,
                xsiPrebound: xsiPrebound,
                ignoreMode: ignoreMode,
                collectionKind: dictKind,
                itemType: valueType,
                isRequired: isRequired,
                isGetNullable: isGetNullable,
                hasDefaultValue: hasDefaultValue,
                defaultValue: defaultValue,
                defaultValueTest: defaultValueTest,
                collectionShape: dictShape,
                valueProp: innerDictProp);
        }

        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualVal, options))
            return null;

        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualVal, options);
        if (childInfo is null)
            return null;

        // Inside <Entry><Value>, active default namespace is always "".
        FastWritePlan? cp = (prefixes is not null || session.OptionsScoped || xsiPrebound || childInfo.PolymorphicBase is not null || childInfo.IsUnion || session.PolymorphicDepth > 0 || session.UnionDepth > 0)
            ? BuildPlan(childInfo, options, allowNested: true, session, bodyDefaultNs: string.Empty, isDocumentRoot: false, xsiPrebound)
            : GetOrBuildPlan(childInfo, options, allowNested: true, session, useDataContractEnums, useDataContractDateTimeOffset, isDocumentRoot: false);
        if (cp is null)
            return null;

        MergeChildWriteFlags(cp, baseDepth + 1 + cp.RequiredMaxDepth,
            ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
            ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
            ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
            ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
        hasCollections = true;
        hasDictionaries = true;

        return new FastWriteProp(
            FastPropKind.NestedDictionary,
            FastScalarKind.None,
            isNullable: nullableVal,
            getter,
            autoProp,
            clrField,
            actualType: dictType,
            memberType: dictType,
            name: propName,
            namespaceUri: propNs,
            childPlan: cp,
            itemName: "Value",
            itemNs: string.Empty,
            literalBase: litBase,
            isUnwrapped: false,
            propPrefix: propPrefix,
            itemPrefix: string.Empty,
            xsiPrebound: xsiPrebound,
            ignoreMode: ignoreMode,
            collectionKind: dictKind,
            itemType: valueType,
            isRequired: isRequired,
            isGetNullable: isGetNullable,
            hasDefaultValue: hasDefaultValue,
            defaultValue: defaultValue,
            defaultValueTest: defaultValueTest,
            collectionShape: dictShape);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteProp? TryBuildInnerCollectionWriteProp(
        Type colType,
        FastCollectionKind colKind,
        Type elemType,
        bool xsiPrebound,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        int colBaseDepth,
        ref bool valid4e,
        ref bool hasNamespaces,
        ref bool hasNestedChildren,
        ref bool hasCollections,
        ref bool hasDictionaries,
        ref bool hasTextProp,
        ref bool allAutoProps,
        ref bool hasRequiredAttributes,
        ref bool hasExplicitNeverIgnoreCondition,
        ref bool hasDateTimeOffset,
        ref bool hasEnums,
        ref bool hasIsReference,
        ref bool hasImmutableArray,
        ref bool hasNonNullableStructProp,
        ref bool hasLeafConverters,
        ref bool hasDefaultValues,
        ref bool hasQNameAttributes,
        ref bool hasNonEmptyChildElementNamespaces,
        ref bool hasPolymorphismInGraph,
        ref bool hasUnionInGraph,
        ref bool isCyclicGraph,
        ref bool hasDiscriminatorCiCollision,
        ref int requiredMaxDepth)
    {
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter, allowNested) || hasElemConverter)
            return null;
        if (colKind == FastCollectionKind.ImmutableArray)
            hasImmutableArray = true;

        PrefixBindingTable? prefixes = session.Prefixes;
        bool useDataContractEnums = session.UseDataContractEnums;
        bool useDataContractDateTimeOffset = session.UseDataContractDateTimeOffset;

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
        if (itemNs.Length != 0)
        {
            hasNamespaces = true;
            hasNonEmptyChildElementNamespaces = true;
        }
        string itemPrefix = prefixes?.ResolveElementPrefix(itemNs, string.Empty) ?? string.Empty;
        string itemChildDefaultNs = itemPrefix.Length != 0 ? string.Empty : itemNs;

        bool isArray = colKind == FastCollectionKind.Array;
        Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
        bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
        FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDataContractEnums, useDataContractDateTimeOffset);
        if (itemScalar != FastScalarKind.None)
        {
            int depthNeeded = colBaseDepth + 1;
            if (itemScalar == FastScalarKind.DataContractDateTimeOffset)
            {
                if (prefixes is not null && prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, itemChildDefaultNs).Length != 0)
                    return null;
                hasDateTimeOffset = true;
                hasNamespaces = true;
                hasNonEmptyChildElementNamespaces = true;
                depthNeeded++;
            }
            else if (itemScalar == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;

            return new FastWriteProp(
                isArray ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                itemScalar,
                nullableItem,
                static o => o,
                autoProp: null,
                clrField: null,
                actualType: colType,
                memberType: colType,
                name: "Value",
                namespaceUri: string.Empty,
                childPlan: null,
                itemName: itemName,
                itemNs: itemNs,
                literalBase: 0,
                isUnwrapped: false,
                propPrefix: string.Empty,
                itemPrefix: itemPrefix,
                xsiPrebound: xsiPrebound,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore,
                collectionKind: colKind,
                itemType: elemType);
        }

        if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return null;
        if (!ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            return null;

        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options);
        if (childInfo is null)
            return null;

        FastWritePlan? cp = (prefixes is not null || session.OptionsScoped || xsiPrebound || childInfo.PolymorphicBase is not null || childInfo.IsUnion || session.PolymorphicDepth > 0 || session.UnionDepth > 0)
            ? BuildPlan(childInfo, options, allowNested: true, session, itemChildDefaultNs, isDocumentRoot: false, xsiPrebound)
            : GetOrBuildPlan(childInfo, options, allowNested: true, session, useDataContractEnums, useDataContractDateTimeOffset, isDocumentRoot: false);
        if (cp is null)
            return null;

        MergeChildWriteFlags(cp, colBaseDepth + cp.RequiredMaxDepth,
            ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
            ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
            ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
            ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
        hasCollections = true;

        return new FastWriteProp(
            isArray ? FastPropKind.NestedArray : FastPropKind.NestedList,
            FastScalarKind.None,
            isNullable: nullableItem,
            static o => o,
            autoProp: null,
            clrField: null,
            actualType: colType,
            memberType: colType,
            name: "Value",
            namespaceUri: string.Empty,
            childPlan: cp,
            itemName: itemName,
            itemNs: itemNs,
            literalBase: 0,
            isUnwrapped: false,
            propPrefix: string.Empty,
            itemPrefix: itemPrefix,
            xsiPrebound: xsiPrebound,
            ignoreMode: FastMemberIgnoreMode.NeverIgnore,
            collectionKind: colKind,
            itemType: elemType);
    }

    // -------------------------------------------------------------------------
    // Interpreted UTF-8 Buffer Dictionary Writer (Compact, Indented, AOT-Safe)
    // -------------------------------------------------------------------------

    private static bool WriteDictionaryProperty(
        FastWriteProp p, object dictObj, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options?.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int dictDepth = depth + 1;
        int entryDepth = dictDepth + 1;
        int valueDepth = dictDepth + 2;
        if (options is not null && dictDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool any = false;
        int savedHistory = scope.HistoryCount;
        if (depth >= 0)
            scope.HistoryCount++;

        try
        {
            if (dictObj is IDictionary nonGenericDict)
            {
                foreach (DictionaryEntry entry in nonGenericDict)
                {
                    string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: true, keyPolicy, ref seenKeys);
                    if (!any)
                    {
                        if (indented && depth >= 0) AppendLayout(ref sb, options, dictDepth);
                        WriteOpenTag(ref sb, p, sameNs);
                        any = true;
                    }
                    WriteDictionaryEntryInterpreted(
                        p, attrKey, entry.Value, entryNeedsEmptyNs, entryDepth, valueDepth,
                        options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                }
            }
            else
            {
                foreach (DictionaryEntry entry in p.CollectionShape!.DictionaryEntries!(dictObj))
                {
                    string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: false, keyPolicy, ref seenKeys);
                    if (!any)
                    {
                        if (indented && depth >= 0) AppendLayout(ref sb, options, dictDepth);
                        WriteOpenTag(ref sb, p, sameNs);
                        any = true;
                    }
                    WriteDictionaryEntryInterpreted(
                        p, attrKey, entry.Value, entryNeedsEmptyNs, entryDepth, valueDepth,
                        options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                }
            }

            if (any)
            {
                if (indented) AppendLayout(ref sb, options, dictDepth);
                sb.WriteBytes(p.CloseTag);
            }
            else
            {
                if (indented && depth >= 0) AppendLayout(ref sb, options, dictDepth);
                sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            }
            return true;
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteDictionaryEntryInterpreted(
        FastWriteProp p, string attrKey, object? entryVal, bool entryNeedsEmptyNs,
        int entryDepth, int valueDepth, XmlSerializerOptions? options, bool indented,
        bool ignoreNull, bool ignoreDefault, ref FastUtf8Buffer sb, ref QNameWriteScope scope)
    {
        if (options is not null && entryDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        int savedHistory = scope.HistoryCount;
        scope.HistoryCount++;
        try
        {
            if (indented) AppendLayout(ref sb, options, entryDepth);
            WriteDictionaryEntryOpen(ref sb, attrKey, entryNeedsEmptyNs);

            if (entryVal is null)
            {
                ValidateListItem(p.ItemType, entryVal);
                if (options is not null && valueDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) AppendLayout(ref sb, options, valueDepth);
                sb.WriteBytes(p.XsiPrebound || scope.XsiInScope ? s_dictValueNilTagPrebound : s_dictValueNilTag);
                if (indented) AppendLayout(ref sb, options, entryDepth);
                sb.WriteBytes(s_dictEntryCloseTag);
                return;
            }

            ValidateListItem(p.ItemType, entryVal);

            if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (options is not null && valueDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) AppendLayout(ref sb, options, valueDepth);
                WriteDictionaryScalarValueElement(p.Scalar, entryVal, valueDepth, options, indented, ref sb, ref scope);
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                if (indented) AppendLayout(ref sb, options, valueDepth);
                WriteNestedItem(p, p.ChildPlan!, entryVal, itemSameNs: true, itemDefaultNs: string.Empty,
                    valueDepth, options, indented, ignoreNull, ignoreDefault, ref sb, ref scope);
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
            }
            else // CollectionDictionary
            {
                FastWriteProp valProp = p.ValueProp!;
                if (ReflectionFastCommon.IsDictionaryPropKind(valProp.Kind))
                    WriteDictionaryProperty(valProp, entryVal, ref sb, string.Empty, entryDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                else
                    WriteCollectionProperty(valProp, entryVal, ref sb, string.Empty, entryDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return; }
            }

            if (indented) AppendLayout(ref sb, options, entryDepth);
            sb.WriteBytes(s_dictEntryCloseTag);
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteDictionaryScalarValueElement(
        FastScalarKind scalar, object val, int valueDepth, XmlSerializerOptions? options, bool indented,
        ref FastUtf8Buffer sb, ref QNameWriteScope scope)
    {
        if (ReflectionFastCommon.IsQualifiedNameScalar(scalar))
        {
            WriteQualifiedNameElementToBuffer(
                ref sb, val, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag,
                s_dictValueEmptyTag, s_dictValueEmptyTag, sameNs: true, elemDefaultNs: string.Empty, ref scope);
            return;
        }
        if (scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            sb.WriteBytes(s_dictValueOpenTag);
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)val, string.Empty, indented, options, valueDepth);
            sb.WriteBytes(s_dictValueCloseTag);
            return;
        }
        if (!ReflectionFastCommon.IsVariableLengthScalar(scalar))
        {
            sb.WriteBytes(s_dictValueOpenTag);
            WriteScalarValue(scalar, val, ref sb);
            sb.WriteBytes(s_dictValueCloseTag);
            return;
        }
        int before = sb.Length;
        sb.WriteBytes(s_dictValueOpenTag);
        int bodyPos = sb.Length;
        WriteScalarValue(scalar, val, ref sb);
        if (sb.Length > bodyPos)
        {
            sb.WriteBytes(s_dictValueCloseTag);
        }
        else
        {
            sb.Length = before;
            sb.WriteBytes(s_dictValueEmptyTag);
        }
    }

    // -------------------------------------------------------------------------
    // Compiled JIT Zero-Boxing Typed Dictionary Writers
    // -------------------------------------------------------------------------

    private static bool HandleNullDictionaryWrite(
        ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
        {
            case NullWriteAction.Omit:
                return true;
            case NullWriteAction.ThrowNullable:
                ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                return true;
            case NullWriteAction.ThrowValueNull:
                ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                return true;
            default:
                sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
                return true;
        }
    }

    private static void WriteStringDictionaryElementHelper(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] emptyClose = entryNeedsEmptyNs ? s_dictEntryNsCloseEmptyValue : s_dictEntryCloseEmptyValue;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);

        if (dictObj is Dictionary<string, string?> exact && exact.GetType() == typeof(Dictionary<string, string?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, string?> kvp in exact)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, string?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, string?> kvp in frozen)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, string?> imm && imm.GetType() == typeof(ImmutableDictionary<string, string?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, string?> kvp in imm)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCompactStringDictEntry(
        ref FastUtf8Buffer sb, string rawKey, string? val, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys,
        byte[] valueOpen, byte[] emptyClose, byte[] nilClose)
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        sb.WriteBytes(s_dictEntryKeyPrefix);
        if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
        if (val is null)
        {
            sb.WriteBytes(nilClose);
        }
        else if (val.Length == 0)
        {
            sb.WriteBytes(emptyClose);
        }
        else
        {
            sb.WriteBytes(valueOpen);
            FastXmlEscape.WriteValidatedText(ref sb, val);
            sb.WriteBytes(s_dictValueCloseEntryClose);
        }
    }

    private static void WriteByteArrayDictionaryElementHelper(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] emptyClose = entryNeedsEmptyNs ? s_dictEntryNsCloseEmptyValue : s_dictEntryCloseEmptyValue;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);

        if (dictObj is Dictionary<string, byte[]?> exact && exact.GetType() == typeof(Dictionary<string, byte[]?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, byte[]?> kvp in exact)
                WriteCompactByteArrayDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, byte[]?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, byte[]?> kvp in frozen)
                WriteCompactByteArrayDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, byte[]?> imm && imm.GetType() == typeof(ImmutableDictionary<string, byte[]?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, byte[]?> kvp in imm)
                WriteCompactByteArrayDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCompactByteArrayDictEntry(
        ref FastUtf8Buffer sb, string rawKey, byte[]? val, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys,
        byte[] valueOpen, byte[] emptyClose, byte[] nilClose)
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        sb.WriteBytes(s_dictEntryKeyPrefix);
        if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
        if (val is null)
            sb.WriteBytes(nilClose);
        else if (val.Length == 0)
            sb.WriteBytes(emptyClose);
        else
        {
            sb.WriteBytes(valueOpen);
            sb.WriteBase64(val);
            sb.WriteBytes(s_dictValueCloseEntryClose);
        }
    }

    private static void WriteUriDictionaryElementHelper(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] emptyClose = entryNeedsEmptyNs ? s_dictEntryNsCloseEmptyValue : s_dictEntryCloseEmptyValue;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);

        if (dictObj is Dictionary<string, Uri?> exact && exact.GetType() == typeof(Dictionary<string, Uri?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Uri?> kvp in exact)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value?.OriginalString, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, Uri?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Uri?> kvp in frozen)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value?.OriginalString, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, Uri?> imm && imm.GetType() == typeof(ImmutableDictionary<string, Uri?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Uri?> kvp in imm)
                WriteCompactStringDictEntry(ref sb, kvp.Key, kvp.Value?.OriginalString, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteVersionDictionaryElementHelper(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);

        if (dictObj is Dictionary<string, Version?> exact && exact.GetType() == typeof(Dictionary<string, Version?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Version?> kvp in exact)
                WriteCompactVersionDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, Version?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Version?> kvp in frozen)
                WriteCompactVersionDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, Version?> imm && imm.GetType() == typeof(ImmutableDictionary<string, Version?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, Version?> kvp in imm)
                WriteCompactVersionDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, nilClose);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCompactVersionDictEntry(
        ref FastUtf8Buffer sb, string rawKey, Version? val, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys,
        byte[] valueOpen, byte[] nilClose)
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        sb.WriteBytes(s_dictEntryKeyPrefix);
        if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
        if (val is null)
            sb.WriteBytes(nilClose);
        else
        {
            sb.WriteBytes(valueOpen);
            sb.WriteFormat(val);
            sb.WriteBytes(s_dictValueCloseEntryClose);
        }
    }

    private static void WriteRefScalarDictionaryElementHelper<TValue>(
        ref FastUtf8Buffer sb, object? dictObj, FastWritePlan? plan, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TValue : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        var scope = new QNameWriteScope(plan?.ActiveRootPrefixes, options.XmlEdition);
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;

        if (dictObj is Dictionary<string, TValue?> exact && exact.GetType() == typeof(Dictionary<string, TValue?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in exact)
                WriteCompactRefScalarDictEntry(ref sb, p, kvp.Key, kvp.Value, entryNeedsEmptyNs, keyPolicy, ref seenKeys, ref scope);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TValue?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in frozen)
                WriteCompactRefScalarDictEntry(ref sb, p, kvp.Key, kvp.Value, entryNeedsEmptyNs, keyPolicy, ref seenKeys, ref scope);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TValue?> imm && imm.GetType() == typeof(ImmutableDictionary<string, TValue?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in imm)
                WriteCompactRefScalarDictEntry(ref sb, p, kvp.Key, kvp.Value, entryNeedsEmptyNs, keyPolicy, ref seenKeys, ref scope);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteCompactRefScalarDictEntry<TValue>(
        ref FastUtf8Buffer sb, FastWriteProp p, string rawKey, TValue? val, bool entryNeedsEmptyNs,
        XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys, ref QNameWriteScope scope)
        where TValue : class
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        WriteDictionaryEntryOpen(ref sb, key, entryNeedsEmptyNs);
        if (val is null)
            sb.WriteBytes(p.XsiPrebound ? s_dictValueNilTagPrebound : s_dictValueNilTag);
        else
            WriteDictionaryScalarValueElement(p.Scalar, val, 0, options: null, indented: false, ref sb, ref scope);
        sb.WriteBytes(s_dictEntryCloseTag);
    }

    private static void WriteScalarDictionaryElementHelper<TValue>(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TValue : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] emptyClose = entryNeedsEmptyNs ? s_dictEntryNsCloseEmptyValue : s_dictEntryCloseEmptyValue;
        bool useDcEnum = p.Scalar == FastScalarKind.DataContractEnum;
        bool useDcDto = p.Scalar == FastScalarKind.DataContractDateTimeOffset;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(p.Scalar);

        if (dictObj is Dictionary<string, TValue> exact && exact.GetType() == typeof(Dictionary<string, TValue>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue> kvp in exact)
                WriteCompactStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TValue> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue> kvp in frozen)
                WriteCompactStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TValue> imm && imm.GetType() == typeof(ImmutableDictionary<string, TValue>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue> kvp in imm)
                WriteCompactStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteNullableScalarDictionaryElementHelper<TValue>(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, string parentNs,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TValue : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        byte[] valueOpen = entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen;
        byte[] emptyClose = entryNeedsEmptyNs ? s_dictEntryNsCloseEmptyValue : s_dictEntryCloseEmptyValue;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);
        bool useDcEnum = p.Scalar == FastScalarKind.DataContractEnum;
        bool useDcDto = p.Scalar == FastScalarKind.DataContractDateTimeOffset;
        bool mayBeEmpty = ReflectionFastCommon.IsVariableLengthScalar(p.Scalar);

        if (dictObj is Dictionary<string, TValue?> exact && exact.GetType() == typeof(Dictionary<string, TValue?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in exact)
                WriteCompactNullableStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TValue?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in frozen)
                WriteCompactNullableStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TValue?> imm && imm.GetType() == typeof(ImmutableDictionary<string, TValue?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TValue?> kvp in imm)
                WriteCompactNullableStructDictEntry(ref sb, kvp.Key, kvp.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, nilClose, useDcEnum, useDcDto, mayBeEmpty);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(rootPrefixes: null, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, 0, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCompactStructDictEntry<TValue>(
        ref FastUtf8Buffer sb, string rawKey, TValue val, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys,
        byte[] valueOpen, byte[] emptyClose, bool useDcEnum, bool useDcDto, bool mayBeEmpty)
        where TValue : struct
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        sb.WriteBytes(s_dictEntryKeyPrefix);
        if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
        if (useDcDto)
        {
            sb.WriteBytes(valueOpen);
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)(object)val, string.Empty, indented: false, options: null, depth: 0);
            sb.WriteBytes(s_dictValueCloseEntryClose);
        }
        else if (!mayBeEmpty)
        {
            sb.WriteBytes(valueOpen);
            WriteScalarValue(ref sb, val);
            sb.WriteBytes(s_dictValueCloseEntryClose);
        }
        else
        {
            int beforeOpen = sb.Length;
            sb.WriteBytes(valueOpen);
            int bodyPos = sb.Length;
            if (useDcEnum) DataContractFastEnum.WriteUtf8(ref sb, val);
            else WriteScalarValue(ref sb, val);
            if (sb.Length > bodyPos) sb.WriteBytes(s_dictValueCloseEntryClose);
            else { sb.Length = beforeOpen; sb.WriteBytes(emptyClose); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteCompactNullableStructDictEntry<TValue>(
        ref FastUtf8Buffer sb, string rawKey, TValue? val, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys,
        byte[] valueOpen, byte[] emptyClose, byte[] nilClose, bool useDcEnum, bool useDcDto, bool mayBeEmpty)
        where TValue : struct
    {
        if (!val.HasValue)
        {
            string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
            sb.WriteBytes(s_dictEntryKeyPrefix);
            if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
            sb.WriteBytes(nilClose);
            return;
        }
        WriteCompactStructDictEntry(ref sb, rawKey, val.Value, keyPolicy, ref seenKeys, valueOpen, emptyClose, useDcEnum, useDcDto, mayBeEmpty);
    }

    private static void WriteNestedDictionaryElementHelper<TItem>(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, FastWritePlan childPlan, string parentNs,
        int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : class
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int valueDepth = depth + 3;
        CompiledBodyWriter? childCompiled = (childPlan.PolymorphicTable is null && childPlan.UnionTable is null) ? childPlan.CompiledBody : null;
        bool useCompiled = childCompiled is not null && childPlan.BodyDefaultNamespace.Length == 0 && !childPlan.HasAttributes && childPlan.TextProp is null;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);

        if (dictObj is Dictionary<string, TItem?> exact && exact.GetType() == typeof(Dictionary<string, TItem?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in exact)
                WriteCompactNestedDictEntry(ref sb, p, childPlan, childCompiled, useCompiled, kvp.Key, kvp.Value, entryNeedsEmptyNs, nilClose, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TItem?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in frozen)
                WriteCompactNestedDictEntry(ref sb, p, childPlan, childCompiled, useCompiled, kvp.Key, kvp.Value, entryNeedsEmptyNs, nilClose, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TItem?> imm && imm.GetType() == typeof(ImmutableDictionary<string, TItem?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in imm)
                WriteCompactNestedDictEntry(ref sb, p, childPlan, childCompiled, useCompiled, kvp.Key, kvp.Value, entryNeedsEmptyNs, nilClose, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        if (sb.Declined) return;
        var scope = new QNameWriteScope(
            childPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: p.XsiPrebound,
            historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, depth));
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref scope);
        if (scope.DeclinedCollision) sb.Declined = true;
    }

    private static void WriteCompactNestedDictEntry<TItem>(
        ref FastUtf8Buffer sb, FastWriteProp p, FastWritePlan childPlan, CompiledBodyWriter? childCompiled, bool useCompiled,
        string rawKey, TItem? item, bool entryNeedsEmptyNs, byte[] nilClose, int valueDepth,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys)
        where TItem : class
    {
        if (sb.Declined) return;
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        if (item is null)
        {
            sb.WriteBytes(s_dictEntryKeyPrefix);
            if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
            sb.WriteBytes(nilClose);
            return;
        }
        if (childPlan.PolymorphicTable is not null)
        {
            WriteDictionaryEntryOpen(ref sb, key, entryNeedsEmptyNs);
            var polyScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, valueDepth - 1));
            WritePolymorphicElementToBuffer(
                childPlan, item, s_dictValueOpenPrefix, [], s_emptyNsDecl, s_dictValueCloseTag,
                string.Empty, string.Empty, includeNsDecl: false, isRoot: false,
                valueDepth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref polyScope);
            if (polyScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            sb.WriteBytes(s_dictEntryCloseTag);
            return;
        }
        if (childPlan.UnionTable is not null)
        {
            WriteDictionaryEntryOpen(ref sb, key, entryNeedsEmptyNs);
            var unionScope = new QNameWriteScope(
                childPlan.ActiveRootPrefixes,
                options.XmlEdition,
                xsiInScope: p.XsiPrebound,
                historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, valueDepth - 1));
            WriteUnionElementToBuffer(
                childPlan, item, s_dictValueOpenPrefix, [], s_emptyNsDecl, s_dictValueCloseTag,
                string.Empty, includeNsDecl: false, isRoot: false,
                valueDepth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref unionScope);
            if (unionScope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            sb.WriteBytes(s_dictEntryCloseTag);
            return;
        }
        if (item.GetType() != childPlan.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();
        if (useCompiled)
        {
            sb.WriteBytes(s_dictEntryKeyPrefix);
            if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
            sb.WriteBytes(entryNeedsEmptyNs ? s_dictEntryNsCloseValueOpen : s_dictEntryCloseValueOpen);
            int bodyStart = sb.Length;
            childCompiled!(childPlan, item, ref sb, string.Empty, valueDepth, options, ignoreNull, ignoreDefault);
            if (sb.Declined) return;
            if (sb.Length > bodyStart) sb.WriteBytes(s_dictValueCloseEntryClose);
            else { sb.Length = bodyStart - 1; sb.Write(" /></Entry>"u8); }
            return;
        }
        WriteDictionaryEntryOpen(ref sb, key, entryNeedsEmptyNs);
        var scope = new QNameWriteScope(
            childPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: p.XsiPrebound,
            historyCount: (childPlan.ActiveRootPrefixes?.History.Length ?? 1) + Math.Max(0, valueDepth - 1));
        WriteNestedItem(p, childPlan, item, itemSameNs: true, itemDefaultNs: string.Empty,
            valueDepth, options, indented: false, ignoreNull, ignoreDefault, ref sb, ref scope);
        if (scope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
        sb.WriteBytes(s_dictEntryCloseTag);
    }

    private static void WriteNestedStructDictionaryElementHelper<TItem>(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, FastWritePlan childPlan, string parentNs,
        int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int valueDepth = depth + 3;
        EnsureCompiledStructWritersForChild<TItem>(childPlan);

        if (dictObj is Dictionary<string, TItem> exact && exact.GetType() == typeof(Dictionary<string, TItem>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem> kvp in exact)
            {
                TItem item = kvp.Value;
                WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TItem> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem> kvp in frozen)
            {
                TItem item = kvp.Value;
                WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TItem> imm && imm.GetType() == typeof(ImmutableDictionary<string, TItem>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem> kvp in imm)
            {
                TItem item = kvp.Value;
                WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteNestedNullableStructDictionaryElementHelper<TItem>(
        ref FastUtf8Buffer sb, object? dictObj, FastWriteProp p, FastWritePlan childPlan, string parentNs,
        int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault)
        where TItem : struct
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        if (dictObj is null)
        {
            HandleNullDictionaryWrite(ref sb, p, sameNs, options, ignoreNull, ignoreDefault);
            return;
        }
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int valueDepth = depth + 3;
        byte[] nilClose = GetDictEntryNilCloseBytes(entryNeedsEmptyNs, p.XsiPrebound);
        EnsureCompiledStructWritersForChild<TItem>(childPlan);

        if (dictObj is Dictionary<string, TItem?> exact && exact.GetType() == typeof(Dictionary<string, TItem?>))
        {
            if (exact.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in exact)
            {
                if (!kvp.Value.HasValue)
                {
                    string key = keyPolicy is null ? kvp.Key : TransformDictionaryKey(kvp.Key, keyPolicy, ref seenKeys);
                    sb.WriteBytes(s_dictEntryKeyPrefix);
                    if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
                    sb.WriteBytes(nilClose);
                }
                else
                {
                    TItem item = kvp.Value.GetValueOrDefault();
                    WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
                }
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is FrozenDictionary<string, TItem?> frozen && ReflectionFastCommon.IsGenuineBclFrozenDictionary(frozen.GetType()))
        {
            if (frozen.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in frozen)
            {
                if (!kvp.Value.HasValue)
                {
                    string key = keyPolicy is null ? kvp.Key : TransformDictionaryKey(kvp.Key, keyPolicy, ref seenKeys);
                    sb.WriteBytes(s_dictEntryKeyPrefix);
                    if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
                    sb.WriteBytes(nilClose);
                }
                else
                {
                    TItem item = kvp.Value.GetValueOrDefault();
                    WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
                }
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }
        if (dictObj is ImmutableDictionary<string, TItem?> imm && imm.GetType() == typeof(ImmutableDictionary<string, TItem?>))
        {
            if (imm.Count == 0) { sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag); return; }
            sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);
            foreach (KeyValuePair<string, TItem?> kvp in imm)
            {
                if (!kvp.Value.HasValue)
                {
                    string key = keyPolicy is null ? kvp.Key : TransformDictionaryKey(kvp.Key, keyPolicy, ref seenKeys);
                    sb.WriteBytes(s_dictEntryKeyPrefix);
                    if (key.Length != 0) FastXmlEscape.WriteValidatedAttribute(ref sb, key);
                    sb.WriteBytes(nilClose);
                }
                else
                {
                    TItem item = kvp.Value.GetValueOrDefault();
                    WriteCompactNestedStructDictEntry(ref sb, childPlan, kvp.Key, in item, entryNeedsEmptyNs, valueDepth, options, ignoreNull, ignoreDefault, keyPolicy, ref seenKeys);
                }
            }
            sb.WriteBytes(p.CloseTag);
            return;
        }

        var scope = new QNameWriteScope(childPlan.ActiveRootPrefixes, options.XmlEdition);
        WriteDictionaryProperty(p, dictObj, ref sb, parentNs, depth, options, indented: false, ignoreNull, ignoreDefault, ref scope);
    }

    private static void WriteCompactNestedStructDictEntry<TItem>(
        ref FastUtf8Buffer sb, FastWritePlan childPlan, string rawKey, in TItem item, bool entryNeedsEmptyNs, int valueDepth,
        XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault, XmlNamingPolicy? keyPolicy, ref HashSet<string>? seenKeys)
        where TItem : struct
    {
        string key = keyPolicy is null ? rawKey : TransformDictionaryKey(rawKey, keyPolicy, ref seenKeys);
        WriteDictionaryEntryOpen(ref sb, key, entryNeedsEmptyNs);
        WriteNestedStructElementCore(
            ref sb, in item, childPlan,
            s_dictValueOpenTag, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag, s_dictValueEmptyTag,
            sameNs: true, childDefaultNs: string.Empty, valueDepth, options, ignoreNull, ignoreDefault);
        sb.WriteBytes(s_dictEntryCloseTag);
    }

    // -------------------------------------------------------------------------
    // CoreXmlWriter Dictionary Support
    // -------------------------------------------------------------------------

    private static void WriteDictionaryToCoreWriter(
        FastWriteProp p, object dictObj, CoreXmlWriter writer, int depth,
        XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (options is not null && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool indented = options is { WriteIndented: true };
        int dictDepth = depth + 1;
        if (indented) XmlSerializer.WriteLayoutForSlot(writer, dictDepth, options!);
        writer.WriteStartElement(p.Name, p.NamespaceUri);
        XmlNamingPolicy? keyPolicy = options?.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int valueDepth = dictDepth + 2;
        Type actualValType = Nullable.GetUnderlyingType(p.ItemType) ?? p.ItemType;
        bool wroteEntry = false;

        if (dictObj is IDictionary nonGenericDict)
        {
            foreach (DictionaryEntry entry in nonGenericDict)
            {
                string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: true, keyPolicy, ref seenKeys);
                WriteDictionaryEntryToCoreWriter(p, attrKey, entry.Value, actualValType, writer, dictDepth, valueDepth, options, indented, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                wroteEntry = true;
            }
        }
        else
        {
            foreach (DictionaryEntry entry in p.CollectionShape!.DictionaryEntries!(dictObj))
            {
                string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: false, keyPolicy, ref seenKeys);
                WriteDictionaryEntryToCoreWriter(p, attrKey, entry.Value, actualValType, writer, dictDepth, valueDepth, options, indented, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                wroteEntry = true;
            }
        }
        if (indented && wroteEntry) XmlSerializer.WriteLayoutForSlot(writer, dictDepth, options!);
        writer.WriteEndElement();
    }

    private static void WriteDictionaryEntryToCoreWriter(
        FastWriteProp p, string attrKey, object? entryVal, Type actualValType,
        CoreXmlWriter writer, int dictDepth, int valueDepth,
        XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (options is not null && dictDepth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (indented) XmlSerializer.WriteLayoutForSlot(writer, dictDepth + 1, options!);
        writer.WriteStartElement("Entry", string.Empty);
        CoreXmlFastHelper.WriteStringAttribute(writer, "key", attrKey);
        if (entryVal is null)
        {
            ValidateListItem(p.ItemType, entryVal);
            if (options is not null && valueDepth >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, valueDepth, options!);
            CoreXmlFastHelper.WriteNilElement(writer, "Value", string.Empty);
        }
        else
        {
            ValidateListItem(p.ItemType, entryVal);
            if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (options is not null && valueDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, valueDepth, options!);
                WriteScalarElementToCoreWriter(writer, "Value", string.Empty, p.Scalar, actualValType, entryVal, options);
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, valueDepth, options!);
                WriteObjectToCoreWriter(p.ChildPlan!, "Value", string.Empty, entryVal, writer, valueDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            }
            else
            {
                FastWriteProp valProp = p.ValueProp!;
                if (ReflectionFastCommon.IsDictionaryPropKind(valProp.Kind))
                    WriteDictionaryToCoreWriter(valProp, entryVal, writer, dictDepth + 1, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                else
                    WriteCollectionToCoreWriter(valProp, entryVal, writer, dictDepth + 1, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            }
        }
        if (indented) XmlSerializer.WriteLayoutForSlot(writer, dictDepth + 1, options!);
        writer.WriteEndElement();
    }

    // -------------------------------------------------------------------------
    // Chunked Streaming UTF-8 Dictionary Support (PipeWriter / Stream)
    // -------------------------------------------------------------------------

    private static async ValueTask WriteDictionaryStreamingAsync(
        StreamingStage stage, FastWriteProp p, object dictObj, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string dictDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        bool entryNeedsEmptyNs = dictDefaultNs.Length != 0;
        XmlNamingPolicy? keyPolicy = options.DictionaryKeyPolicy;
        HashSet<string>? seenKeys = null;
        int dictDepth = depth + 1;
        int entryDepth = dictDepth + 1;
        int valueDepth = dictDepth + 2;
        if (dictDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool any = false;
        int savedHistory = scope.HistoryCount;
        if (depth >= 0)
            scope.HistoryCount++;

        try
        {
            if (dictObj is IDictionary nonGenericDict)
            {
                IDictionaryEnumerator enumerator = nonGenericDict.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        if (stage.Sink.IsCompleted) return;
                        cancellationToken.ThrowIfCancellationRequested();
                        DictionaryEntry entry = enumerator.Entry;
                        string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: true, keyPolicy, ref seenKeys);
                        if (!any)
                        {
                            WriteStreamingDictStart(stage, p, sameNs, depth, dictDepth, options, indented);
                            any = true;
                        }
                        await WriteDictionaryEntryStreamingAsync(
                            stage, p, attrKey, entry.Value, entryNeedsEmptyNs, entryDepth, valueDepth,
                            options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                        if (stage.ShouldFlush)
                        {
                            await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                            if (stage.Sink.IsCompleted) return;
                        }
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            else
            {
                foreach (DictionaryEntry entry in p.CollectionShape!.DictionaryEntries!(dictObj))
                {
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    string attrKey = PrepareDictionaryEntryKeyForWrite(entry.Key, allowNullWhenNoPolicy: false, keyPolicy, ref seenKeys);
                    if (!any)
                    {
                        WriteStreamingDictStart(stage, p, sameNs, depth, dictDepth, options, indented);
                        any = true;
                    }
                    await WriteDictionaryEntryStreamingAsync(
                        stage, p, attrKey, entry.Value, entryNeedsEmptyNs, entryDepth, valueDepth,
                        options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                    }
                }
            }

            if (stage.Sink.IsCompleted) return;
            if (any)
            {
                if (indented) WriteLayoutToStage(stage, options, dictDepth);
                stage.WriteBytes(p.CloseTag);
            }
            else
            {
                if (indented && depth >= 0) WriteLayoutToStage(stage, options, dictDepth);
                stage.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            }
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteStreamingDictStart(
        StreamingStage stage, FastWriteProp p, bool sameNs, int depth, int dictDepth, XmlSerializerOptions options, bool indented)
    {
        if (indented && depth >= 0) WriteLayoutToStage(stage, options, dictDepth);
        if (sameNs)
        {
            stage.WriteBytes(p.OpenTag);
        }
        else
        {
            stage.WriteBytes(p.OpenPrefix);
            stage.WriteBytes(p.NsDecl);
            stage.WriteByte((byte)'>');
        }
    }

    private static async ValueTask WriteDictionaryEntryStreamingAsync(
        StreamingStage stage, FastWriteProp p, string attrKey, object? entryVal, bool entryNeedsEmptyNs,
        int entryDepth, int valueDepth, XmlSerializerOptions options, bool indented,
        bool ignoreNull, bool ignoreDefault, QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (entryDepth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        int savedHistory = scope.HistoryCount;
        scope.HistoryCount++;
        try
        {
            if (indented) WriteLayoutToStage(stage, options, entryDepth);
            WriteDictEntryOpenToStage(stage, attrKey, entryNeedsEmptyNs);

            if (entryVal is null)
            {
                ValidateListItem(p.ItemType, entryVal);
                if (valueDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) WriteLayoutToStage(stage, options, valueDepth);
                stage.WriteBytes(p.XsiPrebound || scope.XsiInScope ? s_dictValueNilTagPrebound : s_dictValueNilTag);
                if (indented) WriteLayoutToStage(stage, options, entryDepth);
                stage.WriteBytes(s_dictEntryCloseTag);
                return;
            }

            ValidateListItem(p.ItemType, entryVal);

            if (p.Kind == FastPropKind.ScalarDictionary)
            {
                if (valueDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) WriteLayoutToStage(stage, options, valueDepth);
                if (p.Scalar is FastScalarKind.String or FastScalarKind.Uri)
                {
                    string str = p.Scalar == FastScalarKind.String ? (string)entryVal : ((Uri)entryVal).OriginalString;
                    if (str.Length == 0)
                        stage.WriteBytes(s_dictValueEmptyTag);
                    else if (str.Length > StreamingStringChunkChars)
                        await WriteLargeStringElementAsync(stage, s_dictValueOpenTag, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag, sameNs: true, str, cancellationToken).ConfigureAwait(false);
                    else
                        WriteDictScalarValueToStage(stage, p.Scalar, entryVal, valueDepth, options, indented, ref scope);
                }
                else if (p.Scalar is FastScalarKind.ByteArray or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.ArraySegmentByte)
                {
                    ReadOnlyMemory<byte> rom = p.Scalar == FastScalarKind.ByteArray
                        ? (byte[])entryVal
                        : p.Scalar == FastScalarKind.MemoryByte
                            ? (Memory<byte>)entryVal
                            : p.Scalar == FastScalarKind.ReadOnlyMemoryByte
                                ? (ReadOnlyMemory<byte>)entryVal
                                : ((ArraySegment<byte>)entryVal).AsMemory();
                    if (rom.IsEmpty)
                        stage.WriteBytes(s_dictValueEmptyTag);
                    else if (rom.Length > StreamingBase64ChunkBytes)
                        await WriteLargeBase64ElementAsync(stage, s_dictValueOpenTag, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag, sameNs: true, rom, cancellationToken).ConfigureAwait(false);
                    else
                        WriteDictScalarValueToStage(stage, p.Scalar, entryVal, valueDepth, options, indented, ref scope);
                }
                else if (p.Scalar == FastScalarKind.BigInteger && ((System.Numerics.BigInteger)entryVal).GetBitLength() > 12_000)
                {
                    await WriteLargeStringElementAsync(stage, s_dictValueOpenTag, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag, sameNs: true, ScalarExtended.FormatBigInteger((System.Numerics.BigInteger)entryVal), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    WriteDictScalarValueToStage(stage, p.Scalar, entryVal, valueDepth, options, indented, ref scope);
                }
            }
            else if (p.Kind == FastPropKind.NestedDictionary)
            {
                FastWritePlan child = p.ChildPlan!;
                if (indented) WriteLayoutToStage(stage, options, valueDepth);
                if (child.PolymorphicTable is not null)
                {
                    await WritePolymorphicElementStreamingAsync(
                        stage, child, entryVal, s_dictValueOpenPrefix, [], s_emptyNsDecl, s_dictValueCloseTag,
                        string.Empty, string.Empty, includeNsDecl: false, isRoot: false,
                        valueDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                }
                else if (child.UnionTable is not null)
                {
                    await WriteUnionElementStreamingAsync(
                        stage, child, entryVal, s_dictValueOpenPrefix, [], s_emptyNsDecl, s_dictValueCloseTag,
                        string.Empty, includeNsDecl: false, isRoot: false,
                        valueDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (entryVal.GetType() != child.Type)
                        XmlThrowHelper.ThrowPolymorphismNotSupported();
                    if (CanWriteFlatSynchronously(child, entryVal, ref scope))
                    {
                        WriteFlatNestedElementToStage(stage, child, entryVal, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag,
                            string.Empty, sameNs: true, valueDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                    }
                    else
                    {
                        await WriteNestedElementStreamingAsync(
                            stage, child, entryVal, s_dictValueOpenPrefix, s_emptyNsDecl, s_dictValueCloseTag,
                            string.Empty, sameNs: true, valueDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            else
            {
                FastWriteProp valProp = p.ValueProp!;
                if (ReflectionFastCommon.IsDictionaryPropKind(valProp.Kind))
                {
                    await WriteDictionaryStreamingAsync(stage, valProp, entryVal, string.Empty, entryDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                }
                else if (valProp.IsDerivedList(entryVal))
                {
                    await WriteDerivedListStreamingAsync(stage, valProp, (IEnumerable)entryVal, string.Empty, entryDepth, options, indented, ignoreNull, ignoreDefault, wrote: true, scope, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await WriteCollectionStreamingAsync(stage, valProp, entryVal, string.Empty, entryDepth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
                }
            }

            if (stage.Sink.IsCompleted) return;
            if (indented) WriteLayoutToStage(stage, options, entryDepth);
            stage.WriteBytes(s_dictEntryCloseTag);
        }
        finally
        {
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WriteDictEntryOpenToStage(StreamingStage stage, string attrKey, bool entryNeedsEmptyNs)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteDictionaryEntryOpen(ref sb, attrKey, entryNeedsEmptyNs);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteDictScalarValueToStage(
        StreamingStage stage, FastScalarKind scalar, object val, int valueDepth,
        XmlSerializerOptions options, bool indented, ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteDictionaryScalarValueElement(scalar, val, valueDepth, options, indented, ref sb, ref scope);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // Root Dictionary Write Entry Builder & Root Writers
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastRootWriteEntry? BuildRootDictionaryWriteEntry(
        Type type,
        FastCollectionKind dictKind,
        Type valType,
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
        if (!ReflectionFastCommon.TryFindNonFastElementConverter(valType, options, out bool hasValConverter) || hasValConverter)
            return null;

        CollectionShape? dictShape = TryGetWriteCollectionShapeSafe(options, type);
        if (dictShape is null || !dictShape.IsDictionary)
            return null;

        Type actualVal = Nullable.GetUnderlyingType(valType) ?? valType;
        bool nullableVal = Nullable.GetUnderlyingType(valType) is not null;
        FastScalarKind valScalar = ReflectionFastCommon.GetScalarKind(actualVal, useDcEnums, useDcDto);
        if (valScalar != FastScalarKind.None)
        {
            bool hasDto = valScalar is FastScalarKind.DateTimeOffset or FastScalarKind.DataContractDateTimeOffset;
            bool hasEnums = valScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum;
            var prop = new FastWriteProp(
                FastPropKind.ScalarDictionary,
                valScalar,
                nullableVal,
                static o => o,
                autoProp: null,
                clrField: null,
                actualType: type,
                memberType: type,
                name: rootName,
                namespaceUri: rootNs,
                childPlan: null,
                itemName: "Value",
                itemNs: string.Empty,
                literalBase: 0,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore,
                collectionKind: dictKind,
                itemType: valType,
                collectionShape: dictShape);

            RootCollectionCompactWriter? compact = RuntimeFeature.IsDynamicCodeSupported
                ? TryBindScalarRootDictionaryWriter(valScalar, actualVal, nullableVal)
                : null;

            return new FastRootWriteEntry(
                isScalar: false,
                valid4e: valid4e,
                requiredMaxDepth: valScalar == FastScalarKind.DataContractDateTimeOffset ? 4 : 3,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: false,
                hasImmutableArray: false,
                hasTextProp: false,
                allAutoProperties: true,
                prop: prop,
                compactCollectionWriter: compact,
                hasDictionaries: true);
        }

        if (Scalar.IsSupported(valType) || Scalar.IsSupported(actualVal))
            return null;

        bool allowNested = rootInfo is null
            ? ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true)
            : options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or DataContractXmlTypeInfoResolver or XmlSerializerContext;

        if (ReflectionFastCommon.TryClassifyCollectionType(valType, out _, out _) ||
            ReflectionFastCommon.TryClassifyDictionaryType(valType, out _, out _))
        {
            bool hasNs = rootNs.Length != 0;
            bool hasNested = false;
            bool hasCols = true;
            bool hasDicts = true;
            bool hasText = false;
            bool allAuto = true;
            bool hasReqAttr = false;
            bool hasExpNever = false;
            bool hasDto = false;
            bool hasEnums = false;
            bool hasIsRef = false;
            bool hasImmArr = false;
            bool hasNonNullStruct = false;
            bool hasLeafConv = false;
            bool hasDefVals = false;
            bool hasQNameAttr = false;
            bool hasNonEmptyChildNs = false;
            bool hasPolyInGraph = false;
            bool isCyclic = false;
            bool hasUnionInGraph = false;
            bool hasDiscCiCol = false;
            int reqDepth = 3;
            bool optionsScoped = options.UseCollectionPropertyNameAsItemName || options.Converters.Count > 0 ||
                options.UsesNestedDiscriminator || options.InferClosedTypePolymorphism || options.UnionClassifiers.Count > 0;
            var session = new PlanWriteBuildSession(prefixes: null, useDcEnums, useDcDto, optionsScoped);
            FastWriteProp? dictProp = TryBuildDictionaryWriteProp(
                type, dictKind, valType, static o => o, autoProp: null, clrField: null,
                rootName, rootNs, string.Empty, rootNs, 0, xsiPrebound: false, FastMemberIgnoreMode.NeverIgnore,
                isRequired: false, isGetNullable: true, hasDefaultValue: false, defaultValue: null, defaultValueTest: null,
                options, allowNested, session, baseDepth: 1, nestingDepth: 0,
                ref valid4e, ref hasNs, ref hasNested, ref hasCols, ref hasDicts, ref hasText, ref allAuto,
                ref hasReqAttr, ref hasExpNever, ref hasDto, ref hasEnums, ref hasIsRef, ref hasImmArr, ref hasNonNullStruct,
                ref hasLeafConv, ref hasDefVals, ref hasQNameAttr, ref hasNonEmptyChildNs,
                ref hasPolyInGraph, ref hasUnionInGraph, ref isCyclic, ref hasDiscCiCol, ref reqDepth);
            if (dictProp is null)
                return null;
            if (session.HasCycles)
            {
                session.PropagateCycles();
                isCyclic = true;
                for (int i = 0; i < session.AllPlans.Count; i++)
                {
                    FastWritePlan sp = session.AllPlans[i];
                    valid4e &= sp.ValidForFourthEdition;
                    hasDto |= sp.HasDateTimeOffset;
                    hasEnums |= sp.HasEnums;
                    hasIsRef |= sp.HasIsReference;
                    hasImmArr |= sp.HasImmutableArray;
                    hasNonNullStruct |= sp.HasNonNullableStructProperty;
                    hasText |= sp.HasTextProp;
                    allAuto &= sp.AllAutoProperties;
                    hasReqAttr |= sp.HasRequiredAttributes;
                    hasLeafConv |= sp.HasLeafConverters;
                    hasQNameAttr |= sp.HasQNameAttributes;
                    hasNonEmptyChildNs |= sp.HasNonEmptyChildElementNamespaces;
                    hasPolyInGraph |= sp.HasPolymorphismInGraph;
                    hasUnionInGraph |= sp.HasUnionInGraph;
                    hasDiscCiCol |= sp.HasDiscriminatorCaseInsensitiveCollision;
                }
            }
            if (hasQNameAttr && hasNonEmptyChildNs)
                return null;
            if (!optionsScopedCache && (hasUnionInGraph || hasPolyInGraph))
                cacheable = false;

            return new FastRootWriteEntry(
                isScalar: false,
                valid4e: valid4e,
                requiredMaxDepth: reqDepth,
                hasDateTimeOffset: hasDto,
                useDataContractDateTimeOffset: useDcDto,
                hasEnums: hasEnums,
                useDataContractEnums: useDcEnums,
                hasIsReference: hasIsRef,
                hasImmutableArray: hasImmArr,
                hasTextProp: hasText,
                allAutoProperties: allAuto && !hasReqAttr && !hasLeafConv,
                prop: dictProp,
                compactCollectionWriter: null,
                hasDictionaries: true,
                hasNonNullableStructProperty: hasNonNullStruct,
                hasPolymorphismInGraph: hasPolyInGraph,
                isCyclicGraph: isCyclic,
                hasDiscriminatorCaseInsensitiveCollision: hasDiscCiCol,
                hasRequiredAttributesWithCustomGetter: hasReqAttr && !allAuto);
        }

        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualVal, options))
            return null;

        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualVal, options);
        if (childInfo is null)
        {
            cacheable = false;
            return null;
        }
        bool childOptionsScoped = options.UseCollectionPropertyNameAsItemName || options.Converters.Count > 0 ||
            options.UsesNestedDiscriminator || options.InferClosedTypePolymorphism || options.UnionClassifiers.Count > 0 || childInfo.IsUnion;
        FastWritePlan? cp = childOptionsScoped
            ? BuildPlanEntry(childInfo, options, allowNested: true, prefixes: null, bodyDefaultNs: string.Empty, isDocumentRoot: false, useDcEnums, useDcDto, optionsScoped: true)
            : GetOrBuildPlan(childInfo, options, allowNested: true, session: null, useDcEnums, useDcDto, isDocumentRoot: false);
        if (cp is null || (cp.HasQNameAttributes && cp.HasNonEmptyChildElementNamespaces))
            return null;
        if (!optionsScopedCache && (cp.HasUnionInGraph || cp.HasPolymorphismInGraph))
            cacheable = false;

        if (RuntimeFeature.IsDynamicCodeSupported)
            PrecompileChildWritePlanTree(cp);

        valid4e &= cp.ValidForFourthEdition;
        var nestedDictProp = new FastWriteProp(
            FastPropKind.NestedDictionary,
            FastScalarKind.None,
            isNullable: nullableVal,
            static o => o,
            autoProp: null,
            clrField: null,
            actualType: type,
            memberType: type,
            name: rootName,
            namespaceUri: rootNs,
            childPlan: cp,
            itemName: "Value",
            itemNs: string.Empty,
            literalBase: 0,
            ignoreMode: FastMemberIgnoreMode.NeverIgnore,
            collectionKind: dictKind,
            itemType: valType,
            collectionShape: dictShape);

        RootCollectionCompactWriter? nestedCompact = RuntimeFeature.IsDynamicCodeSupported &&
            !cp.IsCyclicGraph && !HasPolymorphicDeclinableCollisionRisk(cp)
            ? BindNestedRootDictionaryWriter(actualVal, nullableVal)
            : null;

        return new FastRootWriteEntry(
            isScalar: false,
            valid4e: valid4e,
            requiredMaxDepth: 2 + cp.RequiredMaxDepth,
            hasDateTimeOffset: cp.HasDateTimeOffset,
            useDataContractDateTimeOffset: useDcDto,
            hasEnums: cp.HasEnums,
            useDataContractEnums: useDcEnums,
            hasIsReference: cp.HasIsReference,
            hasImmutableArray: cp.HasImmutableArray,
            hasTextProp: cp.HasTextProp,
            allAutoProperties: cp.AllAutoProperties && !cp.HasRequiredAttributes && !cp.HasLeafConverters,
            prop: nestedDictProp,
            compactCollectionWriter: nestedCompact,
            hasDictionaries: true,
            hasNonNullableStructProperty: cp.HasNonNullableStructProperty,
            hasPolymorphismInGraph: cp.HasPolymorphismInGraph,
            isCyclicGraph: cp.IsCyclicGraph,
            hasDiscriminatorCaseInsensitiveCollision: cp.HasDiscriminatorCaseInsensitiveCollision,
            hasRequiredAttributesWithCustomGetter: cp.HasRequiredAttributes && !cp.AllAutoProperties);
    }

    [RequiresDynamicCode("Binds closed generic root scalar dictionary writer.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualVal is verified as a value type before closing struct-constrained root writers.")]
    private static RootCollectionCompactWriter? TryBindScalarRootDictionaryWriter(
        FastScalarKind valScalar, Type actualVal, bool nullableVal)
    {
        if (valScalar == FastScalarKind.String)
            return static (p, v, ref sb, opt, ignoreNull, ignoreDefault) => WriteStringDictionaryElementHelper(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);
        if (valScalar == FastScalarKind.ByteArray)
            return static (p, v, ref sb, opt, ignoreNull, ignoreDefault) => WriteByteArrayDictionaryElementHelper(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);
        if (valScalar == FastScalarKind.Uri)
            return static (p, v, ref sb, opt, ignoreNull, ignoreDefault) => WriteUriDictionaryElementHelper(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);
        if (valScalar == FastScalarKind.Version)
            return static (p, v, ref sb, opt, ignoreNull, ignoreDefault) => WriteVersionDictionaryElementHelper(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);
        if (ReflectionFastCommon.IsReferenceScalar(valScalar))
        {
            return typeof(ReflectionFastWrite)
                .GetMethod(nameof(WriteRootRefScalarDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualVal)
                .CreateDelegate<RootCollectionCompactWriter>();
        }
        if (!actualVal.IsValueType)
            return null;

        string methodName = nullableVal ? nameof(WriteRootNullableScalarDictionary) : nameof(WriteRootScalarDictionary);
        return typeof(ReflectionFastWrite)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualVal)
            .CreateDelegate<RootCollectionCompactWriter>();
    }

    [RequiresDynamicCode("Binds closed generic root nested dictionary writer.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "actualVal is verified as a value type before closing struct-constrained root dictionary writers.")]
    private static RootCollectionCompactWriter BindNestedRootDictionaryWriter(Type actualVal, bool nullableVal)
    {
        string methodName = actualVal.IsValueType
            ? (nullableVal ? nameof(WriteRootNestedNullableStructDictionary) : nameof(WriteRootNestedStructDictionary))
            : nameof(WriteRootNestedDictionary);
        return typeof(ReflectionFastWrite)
            .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(actualVal)
            .CreateDelegate<RootCollectionCompactWriter>();
    }

    private static void WriteRootRefScalarDictionary<TValue>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TValue : class =>
        WriteRefScalarDictionaryElementHelper<TValue>(ref sb, v, plan: null, p, string.Empty, opt, ignoreNull, ignoreDefault);

    private static void WriteRootScalarDictionary<TValue>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TValue : struct =>
        WriteScalarDictionaryElementHelper<TValue>(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);

    private static void WriteRootNullableScalarDictionary<TValue>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TValue : struct =>
        WriteNullableScalarDictionaryElementHelper<TValue>(ref sb, v, p, string.Empty, opt, ignoreNull, ignoreDefault);

    private static void WriteRootNestedDictionary<TItem>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TItem : class =>
        WriteNestedDictionaryElementHelper<TItem>(ref sb, v, p, p.ChildPlan!, string.Empty, -1, opt, ignoreNull, ignoreDefault);

    private static void WriteRootNestedStructDictionary<TItem>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedStructDictionaryElementHelper<TItem>(ref sb, v, p, p.ChildPlan!, string.Empty, -1, opt, ignoreNull, ignoreDefault);

    private static void WriteRootNestedNullableStructDictionary<TItem>(
        FastWriteProp p, object v, ref FastUtf8Buffer sb, XmlSerializerOptions opt, bool ignoreNull, bool ignoreDefault)
        where TItem : struct =>
        WriteNestedNullableStructDictionaryElementHelper<TItem>(ref sb, v, p, p.ChildPlan!, string.Empty, -1, opt, ignoreNull, ignoreDefault);
}
