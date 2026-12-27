using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private const int MaxFastArrayItemNestingDepth = 4;

    internal sealed class FastWriteChoiceBranch
    {
        internal readonly XmlChoiceBranch SourceBranch;
        internal readonly FastWriteProp ElementProp;

        internal FastWriteChoiceBranch(XmlChoiceBranch sourceBranch, FastWriteProp elementProp)
        {
            SourceBranch = sourceBranch;
            ElementProp = elementProp;
        }
    }

    internal sealed class FastWriteChoiceInfo
    {
        internal readonly XmlChoiceInfo SourceChoice;
        internal readonly bool IsCollection;
        internal readonly XmlChoiceIdentifierInfo? Identifier;
        internal readonly FastWriteChoiceBranch[] Branches;
        internal readonly Dictionary<Type, FastWriteChoiceBranch>? ByRuntimeType;
        internal readonly Dictionary<object, FastWriteChoiceBranch>? ByIdentifierValue;
        internal readonly bool HasPolymorphicBranch;

        internal FastWriteChoiceInfo(XmlChoiceInfo sourceChoice, FastWriteChoiceBranch[] branches)
        {
            SourceChoice = sourceChoice;
            IsCollection = sourceChoice.IsCollection;
            Identifier = sourceChoice.Identifier;
            Branches = branches;

            if (sourceChoice.ByIdentifierValue is not null)
            {
                var byId = new Dictionary<object, FastWriteChoiceBranch>(branches.Length);
                for (int i = 0; i < branches.Length; i++)
                    byId[branches[i].SourceBranch.IdentifierValue!] = branches[i];
                ByIdentifierValue = byId;
            }
            if (sourceChoice.ByRuntimeType is not null)
            {
                var byType = new Dictionary<Type, FastWriteChoiceBranch>(branches.Length);
                for (int i = 0; i < branches.Length; i++)
                    byType[branches[i].SourceBranch.ActualType] = branches[i];
                ByRuntimeType = byType;
            }

            bool hasPoly = false;
            for (int i = 0; i < branches.Length; i++)
            {
                if (branches[i].ElementProp.ChildPlan?.PolymorphicTable is not null)
                {
                    hasPoly = true;
                    break;
                }
            }
            HasPolymorphicBranch = hasPoly;
        }

        internal FastWriteChoiceBranch ResolveWriteBranch(object? value, object? identifierValue, XmlSerializerOptions? options)
        {
            if (ByIdentifierValue is not null)
            {
                FastWriteChoiceBranch? idBranch = null;
                if (identifierValue is null || !ByIdentifierValue.TryGetValue(identifierValue, out idBranch))
                    ThrowHelper.ThrowInvalidOperationException($"Choice identifier value '{identifierValue ?? "(null)"}' does not match any declared choice branch.");
                if (value is not null)
                    VerifyAllowedRuntimeType(idBranch, value, options);
                return idBranch;
            }

            if (value is null)
            {
                if (Branches.Length == 1 && Branches[0].SourceBranch.IsNullable)
                    return Branches[0];
                ThrowHelper.ThrowInvalidOperationException("Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].");
            }

            Type runtimeType = value.GetType();
            if (ByRuntimeType is not null && ByRuntimeType.TryGetValue(runtimeType, out FastWriteChoiceBranch? direct))
                return direct;

            if (HasPolymorphicBranch && options is not null && options.UsesNestedDiscriminator)
            {
                for (int i = 0; i < Branches.Length; i++)
                {
                    FastWriteChoiceBranch candidate = Branches[i];
                    if (candidate.ElementProp.ChildPlan?.PolymorphicTable is not null &&
                        candidate.SourceBranch.ActualType.IsAssignableFrom(runtimeType))
                    {
                        return candidate;
                    }
                }
            }

            ThrowHelper.ThrowNotSupportedException($"Runtime type '{runtimeType}' is not an allowlisted XML choice branch.");
            return null;
        }

        internal bool TryResolveWriteBranchNoThrow(object? value, object? identifierValue, XmlSerializerOptions? options, out FastWriteChoiceBranch? resolved)
        {
            resolved = null;
            if (ByIdentifierValue is not null)
            {
                if (identifierValue is null || !ByIdentifierValue.TryGetValue(identifierValue, out FastWriteChoiceBranch? idBranch))
                    return false;
                if (value is not null && !IsAllowedRuntimeType(idBranch, value, options))
                    return false;
                resolved = idBranch;
                return true;
            }

            if (value is null)
            {
                if (Branches.Length == 1 && Branches[0].SourceBranch.IsNullable)
                {
                    resolved = Branches[0];
                    return true;
                }
                return false;
            }

            Type runtimeType = value.GetType();
            if (ByRuntimeType is not null && ByRuntimeType.TryGetValue(runtimeType, out FastWriteChoiceBranch? direct))
            {
                resolved = direct;
                return true;
            }

            if (HasPolymorphicBranch && options is not null && options.UsesNestedDiscriminator)
            {
                for (int i = 0; i < Branches.Length; i++)
                {
                    FastWriteChoiceBranch candidate = Branches[i];
                    if (candidate.ElementProp.ChildPlan?.PolymorphicTable is not null &&
                        candidate.SourceBranch.ActualType.IsAssignableFrom(runtimeType))
                    {
                        resolved = candidate;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsAllowedRuntimeType(FastWriteChoiceBranch branch, object value, XmlSerializerOptions? options)
        {
            Type runtimeType = value.GetType();
            if (runtimeType == branch.SourceBranch.ActualType)
                return true;
            if (options is not null && options.UsesNestedDiscriminator &&
                branch.ElementProp.ChildPlan?.PolymorphicTable is not null &&
                branch.SourceBranch.ActualType.IsAssignableFrom(runtimeType))
                return true;
            return false;
        }

        private static void VerifyAllowedRuntimeType(FastWriteChoiceBranch branch, object value, XmlSerializerOptions? options)
        {
            if (!IsAllowedRuntimeType(branch, value, options))
                ThrowHelper.ThrowNotSupportedException($"Runtime type '{value.GetType()}' does not match selected XML choice branch '{branch.SourceBranch.Name}' ({branch.SourceBranch.Type}).");
        }
    }

    internal sealed class FastWriteArrayItemBranch
    {
        internal readonly string ElementName;
        internal readonly string ElementNamespace;
        internal readonly Type TargetType;
        internal readonly Type ActualType;
        internal readonly bool IsNullableRule;
        internal readonly bool IsTypedRule;
        internal readonly FastWriteProp ElementProp;

        internal FastWriteArrayItemBranch(
            string elementName,
            string elementNamespace,
            Type targetType,
            bool isNullableRule,
            bool isTypedRule,
            FastWriteProp elementProp)
        {
            ElementName = elementName;
            ElementNamespace = elementNamespace;
            TargetType = targetType;
            ActualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            IsNullableRule = isNullableRule;
            IsTypedRule = isTypedRule;
            ElementProp = elementProp;
        }
    }

    internal sealed class FastWriteArrayItemLevel
    {
        internal readonly int NestingLevel;
        internal readonly Type DeclaredItemType;
        internal readonly Type DeclaredActualType;
        internal readonly FastCollectionKind CollectionKind;
        internal readonly FastWriteArrayItemBranch[] Branches;
        internal readonly FastWriteArrayItemBranch? DefaultBranch;
        internal readonly FastWriteArrayItemBranch? NullWriteBranch;
        internal readonly bool HasTypedRules;

        internal FastWriteArrayItemLevel(
            int nestingLevel,
            Type declaredItemType,
            FastCollectionKind collectionKind,
            FastWriteArrayItemBranch[] branches,
            FastWriteArrayItemBranch? defaultBranch,
            FastWriteArrayItemBranch? nullWriteBranch,
            bool hasTypedRules)
        {
            NestingLevel = nestingLevel;
            DeclaredItemType = declaredItemType;
            DeclaredActualType = Nullable.GetUnderlyingType(declaredItemType) ?? declaredItemType;
            CollectionKind = collectionKind;
            Branches = branches;
            DefaultBranch = defaultBranch;
            NullWriteBranch = nullWriteBranch;
            HasTypedRules = hasTypedRules;
        }

        internal FastWriteArrayItemBranch? ResolveItemBranch(object? item, out bool skipNull)
        {
            if (item is null)
            {
                if (NullWriteBranch is null)
                {
                    skipNull = true;
                    return null;
                }
                skipNull = false;
                return NullWriteBranch;
            }

            skipNull = false;
            if (HasTypedRules)
            {
                Type runtimeType = item.GetType();
                FastWriteArrayItemBranch[] branches = Branches;
                for (int i = 0; i < branches.Length; i++)
                {
                    FastWriteArrayItemBranch b = branches[i];
                    if (b.IsTypedRule && b.ActualType == runtimeType)
                        return b;
                }
                if (DefaultBranch is not null && runtimeType == DeclaredActualType)
                    return DefaultBranch;

                ThrowHelper.ThrowNotSupportedException(
                    string.Create(CultureInfo.InvariantCulture, $"Collection item runtime type '{runtimeType}' is not declared by [XmlArrayItem] at nesting level {NestingLevel}."));
            }

            return DefaultBranch ?? Branches[0];
        }

        internal bool TryResolveItemBranchNoThrow(object? item, out FastWriteArrayItemBranch? branch, out bool skipNull)
        {
            if (item is null)
            {
                if (NullWriteBranch is null)
                {
                    skipNull = true;
                    branch = null;
                    return true;
                }
                skipNull = false;
                branch = NullWriteBranch;
                return !branch.TargetType.IsValueType || Nullable.GetUnderlyingType(branch.TargetType) is not null;
            }

            skipNull = false;
            if (HasTypedRules)
            {
                Type runtimeType = item.GetType();
                FastWriteArrayItemBranch[] branches = Branches;
                for (int i = 0; i < branches.Length; i++)
                {
                    FastWriteArrayItemBranch b = branches[i];
                    if (b.IsTypedRule && b.ActualType == runtimeType)
                    {
                        branch = b;
                        return true;
                    }
                }
                if (DefaultBranch is not null && runtimeType == DeclaredActualType)
                {
                    branch = DefaultBranch;
                    return true;
                }
                branch = null;
                return false;
            }

            branch = DefaultBranch ?? Branches[0];
            return true;
        }
    }

    // -------------------------------------------------------------------------
    // Shared Synthetic Element Builder (used by Choices, ArrayItemRules, Unions)
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteProp? TryBuildValueWriteProp(
        string elemName,
        string elemNs,
        Type declaredType,
        string parentDefaultNs,
        bool xsiPrebound,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        int baseDepth,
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
        ref int requiredMaxDepth,
        XmlCollectionItemRule[]? nestedCollectionRules = null,
        int nestedCollectionLevel = 0)
    {
        if (!ReflectionFastCommon.IsSafeName(elemName, out bool name4e) || !ReflectionFastCommon.IsSafeNamespace(elemNs))
            return null;
        valid4e &= name4e;
        if (elemNs.Length != 0)
        {
            hasNamespaces = true;
            hasNonEmptyChildElementNamespaces = true;
        }

        PrefixBindingTable? prefixes = session.Prefixes;
        string elemPrefix = prefixes?.ResolveElementPrefix(elemNs, parentDefaultNs) ?? string.Empty;
        string elemChildDefaultNs = elemPrefix.Length != 0 ? parentDefaultNs : elemNs;

        Type actualType = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        bool isNullableValueType = actualType != declaredType;

        if (!ReflectionFastCommon.TryFindNonFastElementConverter(declaredType, options, out bool hasConverter, allowNested))
            return null;
        if (hasConverter)
        {
            XmlConverter? conv = null;
            try { conv = options.FindConverter(declaredType); }
            catch { return null; }
            if (conv is null || !ReflectionFastCommon.IsEligibleLeafConverter(conv))
                return null;
            hasLeafConverters = true;
            if (requiredMaxDepth < baseDepth) requiredMaxDepth = baseDepth;
            return new FastWriteProp(
                FastPropKind.LeafConverter, FastScalarKind.None, isNullableValueType,
                static o => o, null, null, actualType, declaredType, elemName, elemNs, null, "Item", "", 0,
                isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: "", xsiPrebound: xsiPrebound,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore, isRequired: false, isGetNullable: true,
                leafConverter: conv);
        }

        FastScalarKind scalarKind = ReflectionFastCommon.GetScalarKind(actualType, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
        if (scalarKind != FastScalarKind.None)
        {
            int depthNeeded = baseDepth;
            if (scalarKind == FastScalarKind.DataContractDateTimeOffset)
            {
                if (prefixes is not null && prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, elemChildDefaultNs).Length != 0)
                    return null;
                hasDateTimeOffset = true;
                hasNamespaces = true;
                hasNonEmptyChildElementNamespaces = true;
                depthNeeded++;
            }
            else if (scalarKind == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;

            return new FastWriteProp(
                FastPropKind.ScalarElement, scalarKind, isNullableValueType,
                static o => o, null, null, actualType, declaredType, elemName, elemNs, null, "Item", "", 0,
                isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: "", xsiPrebound: xsiPrebound,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore, isRequired: false, isGetNullable: true);
        }

        if (Scalar.IsSupported(declaredType) || Scalar.IsSupported(actualType))
            return null;

        if (ReflectionFastCommon.TryClassifyCollectionType(declaredType, out FastCollectionKind colKind, out Type elemType))
        {
            if (colKind == FastCollectionKind.ImmutableArray)
                hasImmutableArray = true;

            if (nestedCollectionRules is not null && HasAnyRuleAtOrAboveLevel(nestedCollectionRules, nestedCollectionLevel))
            {
                FastWriteArrayItemLevel? nestedLevel = TryBuildArrayItemWriteLevel(
                    declaredType, colKind, elemType, fallbackItemName: null, fallbackItemNs: null,
                    nestedCollectionRules, nestedCollectionLevel, elemChildDefaultNs, xsiPrebound,
                    options, allowNested, session, baseDepth + 1,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                if (nestedLevel is null)
                    return null;
                hasCollections = true;
                if (requiredMaxDepth < baseDepth) requiredMaxDepth = baseDepth;
                return new FastWriteProp(
                    FastPropKind.ArrayItemRulesCollection, FastScalarKind.None, isNullable: false,
                    static o => o, null, null, declaredType, declaredType, elemName, elemNs, null, "Item", "", 0,
                    isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: "", xsiPrebound: xsiPrebound,
                    ignoreMode: FastMemberIgnoreMode.NeverIgnore, collectionKind: colKind, itemType: elemType,
                    isRequired: false, isGetNullable: true, arrayItemLevel: nestedLevel);
            }

            if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConv, allowNested) || hasElemConv)
                return null;

            string itemName = "Item";
            string itemNs = string.Empty;
            if (options.TypeInfoResolver is IDataContractMetadataProvider dcProvider &&
                dcProvider.TryGetCollectionItemInfo(declaredType, elemType, out string dcItemName, out string dcItemNs))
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
            string itemPrefix = prefixes?.ResolveElementPrefix(itemNs, elemChildDefaultNs) ?? string.Empty;
            string itemChildDefaultNs = itemPrefix.Length != 0 ? elemChildDefaultNs : itemNs;

            Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
            bool nullableItem = actualItem != elemType;
            FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
            if (itemScalar != FastScalarKind.None)
            {
                int depthNeeded = baseDepth + 1;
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
                hasCollections = true;
                return new FastWriteProp(
                    colKind == FastCollectionKind.Array ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                    itemScalar, nullableItem,
                    static o => o, null, null, declaredType, declaredType, elemName, elemNs, null, itemName, itemNs, 0,
                    isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: itemPrefix, xsiPrebound: xsiPrebound,
                    ignoreMode: FastMemberIgnoreMode.NeverIgnore, collectionKind: colKind, itemType: elemType,
                    isRequired: false, isGetNullable: true);
            }

            if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
                return null;
            if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
            {
                XmlTypeInfo? itemInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options);
                if (itemInfo is null) return null;
                FastWritePlan? cp = (prefixes is not null || session.OptionsScoped || xsiPrebound || session.PolymorphicDepth > 0 || session.UnionDepth > 0 || itemInfo.IsUnion)
                    ? BuildPlan(itemInfo, options, allowNested: true, session, itemChildDefaultNs, isDocumentRoot: false, xsiPrebound)
                    : GetOrBuildPlan(itemInfo, options, allowNested: true, session, session.UseDataContractEnums, session.UseDataContractDateTimeOffset, isDocumentRoot: false);
                if (cp is null) return null;
                MergeChildWriteFlags(cp, baseDepth + cp.RequiredMaxDepth,
                    ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                    ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                    ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                    ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                    ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                hasCollections = true;
                return new FastWriteProp(
                    colKind == FastCollectionKind.Array ? FastPropKind.NestedArray : FastPropKind.NestedList,
                    FastScalarKind.None, nullableItem,
                    static o => o, null, null, declaredType, declaredType, elemName, elemNs, cp, itemName, itemNs, 0,
                    isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: itemPrefix, xsiPrebound: xsiPrebound,
                    ignoreMode: FastMemberIgnoreMode.NeverIgnore, collectionKind: colKind, itemType: elemType,
                    isRequired: false, isGetNullable: true);
            }
            return null;
        }

        if (ReflectionFastCommon.TryClassifyDictionaryType(declaredType, out FastCollectionKind dictKind, out Type dictValType))
        {
            return TryBuildDictionaryWriteProp(
                declaredType, dictKind, dictValType, static o => o, null, null,
                elemName, elemNs, elemPrefix, elemChildDefaultNs, 0, xsiPrebound, FastMemberIgnoreMode.NeverIgnore,
                isRequired: false, isGetNullable: true, hasDefaultValue: false, defaultValue: null, defaultValueTest: null,
                options, allowNested, session, baseDepth, nestingDepth: 0,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
        }

        if (!allowNested)
            return null;
        if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualType, options))
        {
            XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualType, options);
            if (childInfo is null) return null;
            FastWritePlan? cp = (prefixes is not null || session.OptionsScoped || xsiPrebound || session.PolymorphicDepth > 0 || session.UnionDepth > 0 || childInfo.IsUnion)
                ? BuildPlan(childInfo, options, allowNested: true, session, elemChildDefaultNs, isDocumentRoot: false, xsiPrebound)
                : GetOrBuildPlan(childInfo, options, allowNested: true, session, session.UseDataContractEnums, session.UseDataContractDateTimeOffset, isDocumentRoot: false);
            if (cp is null) return null;
            MergeChildWriteFlags(cp, baseDepth - 1 + cp.RequiredMaxDepth,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            return new FastWriteProp(
                FastPropKind.NestedElement, FastScalarKind.None, isNullableValueType,
                static o => o, null, null, actualType, declaredType, elemName, elemNs, cp, "Item", "", 0,
                isUnwrapped: false, propPrefix: elemPrefix, itemPrefix: "", xsiPrebound: xsiPrebound,
                ignoreMode: FastMemberIgnoreMode.NeverIgnore, isRequired: false, isGetNullable: true);
        }

        return null;
    }

    private static void MergeChildWriteFlags(
        FastWritePlan cp,
        int depthNeeded,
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
        valid4e &= cp.ValidForFourthEdition;
        hasNamespaces |= cp.HasNamespaces;
        hasNestedChildren = true;
        hasCollections |= cp.HasCollections;
        hasDictionaries |= cp.HasDictionaries;
        hasTextProp |= cp.HasTextProp;
        allAutoProps &= cp.AllAutoProperties;
        hasRequiredAttributes |= cp.HasRequiredAttributes;
        hasExplicitNeverIgnoreCondition |= cp.HasExplicitNeverIgnoreCondition;
        hasDateTimeOffset |= cp.HasDateTimeOffset;
        hasEnums |= cp.HasEnums;
        hasIsReference |= cp.HasIsReference;
        hasImmutableArray |= cp.HasImmutableArray;
        hasNonNullableStructProp |= cp.HasNonNullableStructProperty;
        hasLeafConverters |= cp.HasLeafConverters;
        hasDefaultValues |= cp.HasDefaultValues;
        hasQNameAttributes |= cp.HasQNameAttributes;
        hasNonEmptyChildElementNamespaces |= cp.HasNonEmptyChildElementNamespaces;
        hasPolymorphismInGraph |= cp.HasPolymorphismInGraph;
        hasUnionInGraph |= cp.HasUnionInGraph;
        isCyclicGraph |= cp.IsCyclicGraph;
        hasDiscriminatorCiCollision |= cp.HasDiscriminatorCaseInsensitiveCollision;
        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
    }

    // -------------------------------------------------------------------------
    // Pillar 1: Choice Write Plan Builder
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteProp? TryBuildChoiceWriteProp(
        XmlPropertyInfo p,
        XmlChoiceInfo choice,
        System.Reflection.PropertyInfo? autoProp,
        System.Reflection.FieldInfo? clrField,
        string bodyDefaultNs,
        int litBase,
        bool xsiPrebound,
        FastMemberIgnoreMode ignoreMode,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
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
        if (choice.Identifier is not null)
            allAutoProps = false;

        FastCollectionKind colKind = FastCollectionKind.None;
        Type itemType = p.PropertyType;
        if (choice.IsCollection)
        {
            if (!ReflectionFastCommon.TryClassifyCollectionType(p.PropertyType, out colKind, out itemType))
                return null;
            if (colKind == FastCollectionKind.ImmutableArray)
            {
                if (ignoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                    return null;
                hasImmutableArray = true;
            }
            hasCollections = true;
        }

        XmlChoiceBranch[] srcBranches = choice.Branches;
        var builtBranches = new FastWriteChoiceBranch[srcBranches.Length];
        for (int b = 0; b < srcBranches.Length; b++)
        {
            XmlChoiceBranch br = srcBranches[b];
            FastWriteProp? branchElem = TryBuildValueWriteProp(
                br.Name, br.NamespaceUri, br.Type, bodyDefaultNs, xsiPrebound,
                options, allowNested, session, baseDepth: 2,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
            if (branchElem is null)
                return null;
            builtBranches[b] = new FastWriteChoiceBranch(br, branchElem);
        }

        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
        var choiceInfo = new FastWriteChoiceInfo(choice, builtBranches);
        return new FastWriteProp(
            choice.IsCollection ? FastPropKind.ChoiceCollection : FastPropKind.ChoiceElement,
            FastScalarKind.None, p.IsNullableValueType,
            p.Get, autoProp, clrField, p.ActualType, p.PropertyType, p.Name, p.NamespaceUri,
            childPlan: null, itemName: "Item", itemNs: "", literalBase: litBase,
            isUnwrapped: choice.IsCollection, propPrefix: "", itemPrefix: "", xsiPrebound: xsiPrebound,
            ignoreMode: ignoreMode, collectionKind: colKind, itemType: itemType,
            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest,
            choiceInfo: choiceInfo);
    }

    // -------------------------------------------------------------------------
    // Pillar 2: Heterogeneous / Ruled [XmlArrayItem] Write Plan Builder
    // -------------------------------------------------------------------------

    private static bool HasAnyRuleAtOrAboveLevel(XmlCollectionItemRule[] rules, int nestingLevel)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            if (rules[i].NestingLevel >= nestingLevel)
                return true;
        }
        return false;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryResolveCollectionRuleDefaultName(Type itemType, XmlSerializerOptions options, out string resolvedName) =>
        ReflectionFastCommon.TryResolveCollectionRuleDefaultName(itemType, options, out resolvedName);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteProp? TryBuildArrayItemRulesWriteProp(
        XmlPropertyInfo p,
        XmlCollectionItemRule[] rules,
        System.Reflection.PropertyInfo? autoProp,
        System.Reflection.FieldInfo? clrField,
        string propPrefix,
        string propChildDefaultNs,
        int litBase,
        bool xsiPrebound,
        FastMemberIgnoreMode ignoreMode,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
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
        if (p.IsUnwrappedCollection)
            return null;
        if (!ReflectionFastCommon.TryClassifyCollectionType(p.PropertyType, out FastCollectionKind colKind, out Type elemType))
            return null;
        if (colKind == FastCollectionKind.ImmutableArray)
        {
            if (ignoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                return null;
            hasImmutableArray = true;
        }

        string? fallbackItemName = p.CollectionItemName ?? (options.UseCollectionPropertyNameAsItemName ? p.Name : null);
        string? fallbackItemNs = p.CollectionItemNamespace ?? (options.UseCollectionPropertyNameAsItemName ? p.NamespaceUri : null);

        FastWriteArrayItemLevel? level0 = TryBuildArrayItemWriteLevel(
            p.PropertyType, colKind, elemType, fallbackItemName, fallbackItemNs,
            rules, nestingLevel: 0, propChildDefaultNs, xsiPrebound,
            options, allowNested, session, baseDepth: 3,
            ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
            ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
            ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
            ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
        if (level0 is null)
            return null;

        hasCollections = true;
        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
        return new FastWriteProp(
            FastPropKind.ArrayItemRulesCollection, FastScalarKind.None, isNullable: false,
            p.Get, autoProp, clrField, p.PropertyType, p.PropertyType, p.Name, p.NamespaceUri,
            childPlan: null, itemName: "Item", itemNs: "", literalBase: litBase,
            isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: xsiPrebound,
            ignoreMode: ignoreMode, collectionKind: colKind, itemType: elemType,
            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest,
            isCollectionNullable: p.IsCollectionNullable, arrayItemLevel: level0);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWriteArrayItemLevel? TryBuildArrayItemWriteLevel(
        Type collectionType,
        FastCollectionKind colKind,
        Type declaredItemType,
        string? fallbackItemName,
        string? fallbackItemNs,
        XmlCollectionItemRule[] rules,
        int nestingLevel,
        string containerDefaultNs,
        bool xsiPrebound,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        int baseDepth,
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
        if (nestingLevel > MaxFastArrayItemNestingDepth)
            return null;

        var levelRules = new List<XmlCollectionItemRule>();
        XmlCollectionItemRule? defaultRule = null;
        bool hasTypedRules = false;
        for (int i = 0; i < rules.Length; i++)
        {
            XmlCollectionItemRule r = rules[i];
            if (r.NestingLevel != nestingLevel) continue;
            levelRules.Add(r);
            if (r.ItemType is null) defaultRule = r;
            else hasTypedRules = true;
        }

        if (levelRules.Count == 0)
        {
            string elemName = (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
            string elemNs = (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
            FastWriteProp? synthProp = TryBuildValueWriteProp(
                elemName, elemNs, declaredItemType, containerDefaultNs, xsiPrebound,
                options, allowNested, session, baseDepth,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth,
                nestedCollectionRules: rules, nestedCollectionLevel: nestingLevel + 1);
            if (synthProp is null)
                return null;
            var synthBranch = new FastWriteArrayItemBranch(elemName, elemNs, declaredItemType, isNullableRule: true, isTypedRule: false, synthProp);
            return new FastWriteArrayItemLevel(nestingLevel, declaredItemType, colKind, [synthBranch], synthBranch, synthBranch, hasTypedRules: false);
        }

        // Compute exact null write rule matching XmlSerializer.Collections.cs:54-83.
        XmlCollectionItemRule? nullSourceRule = defaultRule ?? (levelRules.Count == 1 ? levelRules[0] : null);
        if (nullSourceRule is null)
        {
            for (int i = 0; i < levelRules.Count; i++)
            {
                if (levelRules[i].IsNullable)
                {
                    nullSourceRule = levelRules[i];
                    break;
                }
            }
        }

        var branches = new FastWriteArrayItemBranch[levelRules.Count];
        FastWriteArrayItemBranch? builtDefault = null;
        FastWriteArrayItemBranch? builtNull = null;
        for (int i = 0; i < levelRules.Count; i++)
        {
            XmlCollectionItemRule r = levelRules[i];
            Type targetType = r.ItemType ?? declaredItemType;
            string elemName;
            if (r.ElementName is not null)
            {
                elemName = r.ElementName;
            }
            else if (r.ItemType is not null)
            {
                if (!TryResolveCollectionRuleDefaultName(r.ItemType, options, out elemName))
                    return null;
            }
            else
            {
                elemName = (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
            }
            string elemNs = r.NamespaceUri ?? (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;

            FastWriteProp? branchElem = TryBuildValueWriteProp(
                elemName, elemNs, targetType, containerDefaultNs, xsiPrebound,
                options, allowNested, session, baseDepth,
                ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth,
                nestedCollectionRules: rules, nestedCollectionLevel: nestingLevel + 1);
            if (branchElem is null)
                return null;

            var branch = new FastWriteArrayItemBranch(elemName, elemNs, targetType, r.IsNullable, r.ItemType is not null, branchElem);
            branches[i] = branch;
            if (ReferenceEquals(r, defaultRule))
                builtDefault = branch;
            if (ReferenceEquals(r, nullSourceRule) && r.IsNullable)
                builtNull = branch;
        }

        return new FastWriteArrayItemLevel(nestingLevel, declaredItemType, colKind, branches, builtDefault, builtNull, hasTypedRules);
    }

    // -------------------------------------------------------------------------
    // Direct UTF-8 Buffer Writers for Choices & ArrayItemRules
    // -------------------------------------------------------------------------

    private static bool WriteChoicePropertyToBuffer(
        FastWriteProp p, object owner, object? member, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return false;
        FastWriteChoiceInfo choice = p.ChoiceInfo!;

        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return false;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return false;
                default:
                    if (p.IsRequired)
                        ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                    return false;
            }
        }

        if (p.ShouldOmitNonNull(member, ignoreDefault))
            return false;

        if (!choice.IsCollection)
        {
            object? idVal = choice.Identifier?.Get(owner);
            FastWriteChoiceBranch branch = choice.ResolveWriteBranch(member, idVal, options);
            return WriteSingleElementInterpreted(branch.ElementProp, owner, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
        }

        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType);

        scope.PushActiveCycleRef(member);
        try
        {
            List<object>? idValues = choice.Identifier is { } idInfo ? XmlChoiceInfo.ReadIdentifierValues(idInfo.Get(owner)) : null;
            int idx = 0;
            bool wrote = false;
            foreach (object? item in (IEnumerable)member)
            {
                object? idVal = null;
                if (idValues is not null)
                {
                    if (idx >= idValues.Count)
                        ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has fewer elements than the choice collection.");
                    idVal = idValues[idx];
                }
                FastWriteChoiceBranch branch = choice.ResolveWriteBranch(item, idVal, options);
                if (WriteSingleElementInterpreted(branch.ElementProp, owner, item, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope))
                    wrote = true;
                if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                idx++;
            }
            if (idValues is not null && idx != idValues.Count)
                ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has more elements than the choice collection.");
            return wrote;
        }
        finally
        {
            scope.PopActiveCycleRef();
        }
    }

    private static bool WriteArrayItemRulesCollectionToBuffer(
        FastWriteProp p, object collectionObj, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref QNameWriteScope scope)
    {
        if (options is not null && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        FastWriteArrayItemLevel level = p.ArrayItemLevel!;

        if (indented && depth >= 0) AppendLayout(ref sb, options, depth + 1);
        int savedHistory = scope.HistoryCount;
        if (depth >= 0) scope.HistoryCount++;
        bool trackCycle = !collectionObj.GetType().IsValueType;
        if (trackCycle) scope.PushActiveCycleRef(collectionObj);

        try
        {
            int beforeOpen = sb.Length;
            WriteOpenTag(ref sb, p, sameNs);
            int afterOpen = sb.Length;
            bool wroteAny = false;
            int itemParentDepth = depth + 1;

            if (level.CollectionKind == FastCollectionKind.Array)
            {
                var arr = (Array)collectionObj;
                int count = arr.Length;
                for (int i = 0; i < count; i++)
                {
                    object? item = arr.GetValue(i);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    WriteSingleElementInterpreted(branch!.ElementProp, collectionObj, item, ref sb, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                    wroteAny = true;
                }
            }
            else if (p.IsExactList(collectionObj))
            {
                var list = (IList)collectionObj;
                int count = list.Count;
                for (int i = 0; i < count; i++)
                {
                    object? item = list[i];
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    WriteSingleElementInterpreted(branch!.ElementProp, collectionObj, item, ref sb, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                    wroteAny = true;
                }
            }
            else
            {
                foreach (object? item in (IEnumerable)collectionObj)
                {
                    ValidateListItem(level.DeclaredItemType, item);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    WriteSingleElementInterpreted(branch!.ElementProp, collectionObj, item, ref sb, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, ref scope);
                    if (scope.DeclinedCollision || sb.Declined) { scope.DeclinedCollision = true; sb.Declined = true; return true; }
                    wroteAny = true;
                }
            }

            if (wroteAny)
            {
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(p.CloseTag);
            }
            else
            {
                sb.Length = beforeOpen;
                sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            }
            return true;
        }
        finally
        {
            if (trackCycle) scope.PopActiveCycleRef();
            scope.HistoryCount = savedHistory;
        }
    }

    // -------------------------------------------------------------------------
    // CoreXmlWriter Support for Choices & ArrayItemRules
    // -------------------------------------------------------------------------

    private static bool WriteChoicePropertyToCoreWriter(
        FastWriteProp p, object owner, object? member, CoreXmlWriter writer, int depth,
        XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return false;
        FastWriteChoiceInfo choice = p.ChoiceInfo!;

        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return false;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return false;
                default:
                    if (p.IsRequired)
                        ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                    return false;
            }
        }

        if (p.ShouldOmitNonNull(member, ignoreDefault))
            return false;

        if (!choice.IsCollection)
        {
            object? idVal = choice.Identifier?.Get(owner);
            FastWriteChoiceBranch branch = choice.ResolveWriteBranch(member, idVal, options);
            return WriteSingleElementToCoreWriter(branch.ElementProp, owner, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
        }

        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType);

        if (activeCycles is not null)
        {
            for (int i = 0; i < activeCycles.Count; i++)
            {
                if (ReferenceEquals(activeCycles[i], member))
                    ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
            }
        }
        (activeCycles ??= []).Add(member);
        bool wroteAny = false;
        try
        {
            List<object>? idValues = choice.Identifier is { } idInfo ? XmlChoiceInfo.ReadIdentifierValues(idInfo.Get(owner)) : null;
            int idx = 0;
            foreach (object? item in (IEnumerable)member)
            {
                object? idVal = null;
                if (idValues is not null)
                {
                    if (idx >= idValues.Count)
                        ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has fewer elements than the choice collection.");
                    idVal = idValues[idx];
                }
                FastWriteChoiceBranch branch = choice.ResolveWriteBranch(item, idVal, options);
                if (WriteSingleElementToCoreWriter(branch.ElementProp, owner, item, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                    wroteAny = true;
                idx++;
            }
            if (idValues is not null && idx != idValues.Count)
                ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has more elements than the choice collection.");
            return wroteAny;
        }
        finally
        {
            activeCycles!.RemoveAt(activeCycles.Count - 1);
        }
    }

    private static void WriteArrayItemRulesCollectionToCoreWriter(
        FastWriteProp p, object collectionObj, CoreXmlWriter writer, int depth,
        XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (options is not null && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        FastWriteArrayItemLevel level = p.ArrayItemLevel!;
        bool trackCycle = !collectionObj.GetType().IsValueType;
        if (trackCycle)
        {
            if (activeCycles is not null)
            {
                for (int i = 0; i < activeCycles.Count; i++)
                {
                    if (ReferenceEquals(activeCycles[i], collectionObj))
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                }
            }
            (activeCycles ??= []).Add(collectionObj);
        }
        try
        {
            bool indented = options is { WriteIndented: true };
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            writer.WriteStartElement(p.Name, p.NamespaceUri);
            int itemParentDepth = depth + 1;
            bool wroteItem = false;

            if (level.CollectionKind == FastCollectionKind.Array)
            {
                var arr = (Array)collectionObj;
                for (int i = 0; i < arr.Length; i++)
                {
                    object? item = arr.GetValue(i);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    if (WriteSingleElementToCoreWriter(branch!.ElementProp, collectionObj, item, writer, itemParentDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                        wroteItem = true;
                }
            }
            else if (p.IsExactList(collectionObj))
            {
                var list = (IList)collectionObj;
                for (int i = 0; i < list.Count; i++)
                {
                    object? item = list[i];
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    if (WriteSingleElementToCoreWriter(branch!.ElementProp, collectionObj, item, writer, itemParentDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                        wroteItem = true;
                }
            }
            else
            {
                foreach (object? item in (IEnumerable)collectionObj)
                {
                    ValidateListItem(level.DeclaredItemType, item);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    if (WriteSingleElementToCoreWriter(branch!.ElementProp, collectionObj, item, writer, itemParentDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                        wroteItem = true;
                }
            }

            if (indented && wroteItem) XmlSerializer.WriteLayoutForSlot(writer, itemParentDepth, options!);
            writer.WriteEndElement();
        }
        finally
        {
            if (trackCycle) activeCycles!.RemoveAt(activeCycles.Count - 1);
        }
    }

    // -------------------------------------------------------------------------
    // Chunked Streaming Support for Choices & ArrayItemRules
    // -------------------------------------------------------------------------

    private static async ValueTask<bool> WriteChoicePropertyStreamingAsync(
        StreamingStage stage, FastWriteProp p, object owner, object? member, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        bool parentWrote, QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
            return parentWrote;
        FastWriteChoiceInfo choice = p.ChoiceInfo!;

        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return parentWrote;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return parentWrote;
                default:
                    if (p.IsRequired)
                        ThrowHelper.ThrowXmlProcessingException($"Required member '{p.Name}' is null.");
                    return parentWrote;
            }
        }

        if (p.ShouldOmitNonNull(member, ignoreDefault))
            return parentWrote;

        if (!choice.IsCollection)
        {
            object? idVal = choice.Identifier?.Get(owner);
            FastWriteChoiceBranch branch = choice.ResolveWriteBranch(member, idVal, options);
            return await WriteSingleElementStreamingAsync(
                stage, branch.ElementProp, owner, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, parentWrote, scope, cancellationToken).ConfigureAwait(false);
        }

        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType);

        scope.PushActiveCycleRef(member);
        try
        {
            List<object>? idValues = choice.Identifier is { } idInfo ? XmlChoiceInfo.ReadIdentifierValues(idInfo.Get(owner)) : null;
            int idx = 0;
            bool wrote = parentWrote;
            foreach (object? item in (IEnumerable)member)
            {
                if (stage.Sink.IsCompleted) return wrote;
                cancellationToken.ThrowIfCancellationRequested();
                object? idVal = null;
                if (idValues is not null)
                {
                    if (idx >= idValues.Count)
                        ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has fewer elements than the choice collection.");
                    idVal = idValues[idx];
                }
                FastWriteChoiceBranch branch = choice.ResolveWriteBranch(item, idVal, options);
                wrote = await WriteSingleElementStreamingAsync(
                    stage, branch.ElementProp, owner, item, parentNs, depth, options, indented, ignoreNull, ignoreDefault, wrote, scope, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
                idx++;
            }
            if (idValues is not null && idx != idValues.Count)
                ThrowHelper.ThrowInvalidOperationException($"Choice identifier collection for '{p.Name}' has more elements than the choice collection.");
            return wrote;
        }
        finally
        {
            scope.PopActiveCycleRef();
        }
    }

    private static async ValueTask WriteArrayItemRulesCollectionStreamingAsync(
        StreamingStage stage, FastWriteProp p, object collectionObj, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
        FastWriteArrayItemLevel level = p.ArrayItemLevel!;

        if (indented) WriteLayoutToStage(stage, options, depth + 1);
        stage.WriteBytes(p.OpenPrefix);
        if (!sameNs) stage.WriteBytes(p.NsDecl);

        int savedHistory = scope.HistoryCount;
        if (depth >= 0) scope.HistoryCount++;
        bool wroteAny = false;
        int itemParentDepth = depth + 1;
        bool trackCycle = !collectionObj.GetType().IsValueType;
        if (trackCycle) scope.PushActiveCycleRef(collectionObj);

        try
        {
            if (level.CollectionKind == FastCollectionKind.Array)
            {
                var arr = (Array)collectionObj;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    object? item = arr.GetValue(i);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    wroteAny = await WriteSingleElementStreamingAsync(
                        stage, branch!.ElementProp, collectionObj, item, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, wroteAny, scope, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                }
            }
            else if (p.IsExactList(collectionObj))
            {
                var list = (IList)collectionObj;
                for (int i = 0; i < list.Count; i++)
                {
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    object? item = list[i];
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    wroteAny = await WriteSingleElementStreamingAsync(
                        stage, branch!.ElementProp, collectionObj, item, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, wroteAny, scope, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                }
            }
            else
            {
                foreach (object? item in (IEnumerable)collectionObj)
                {
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidateListItem(level.DeclaredItemType, item);
                    FastWriteArrayItemBranch? branch = level.ResolveItemBranch(item, out bool skipNull);
                    if (skipNull) continue;
                    wroteAny = await WriteSingleElementStreamingAsync(
                        stage, branch!.ElementProp, collectionObj, item, containerDefaultNs, itemParentDepth, options, indented, ignoreNull, ignoreDefault, wroteAny, scope, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                }
            }

            if (stage.Sink.IsCompleted) return;
            if (wroteAny)
            {
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                stage.WriteBytes(p.CloseTag);
            }
            else
            {
                stage.WriteSpan(" />"u8);
            }
        }
        finally
        {
            if (trackCycle) scope.PopActiveCycleRef();
            scope.HistoryCount = savedHistory;
        }
    }

    // -------------------------------------------------------------------------
    // Budget Estimation Helpers (Fail-Closed Without Throwing)
    // -------------------------------------------------------------------------

    private static bool EstimateChoiceWithinBudget(FastWriteProp p, object instance, ref int remaining, int budgetDepth)
    {
        if (budgetDepth > 64) return false;
        FastWriteChoiceInfo choice = p.ChoiceInfo!;
        if (choice.Identifier is not null)
            return false; // Identifier getter may have side effects or mismatch; stream/buffer directly.

        object? member = p.Getter(instance);
        if (member is null) return !p.IsRequired;

        if (!choice.IsCollection)
        {
            if (!choice.TryResolveWriteBranchNoThrow(member, null, options: null, out FastWriteChoiceBranch? branch))
                return false;
            return EstimateSinglePropValueWithinBudget(branch!.ElementProp, member, ref remaining, budgetDepth + 1);
        }

        if (!p.IsExactCountableCollection(member) || member is not ICollection col)
            return false;
        int count;
        try { count = col.Count; }
        catch (InvalidOperationException) { return false; }
        if (count > 256) return false;
        foreach (object? item in col)
        {
            if (!choice.TryResolveWriteBranchNoThrow(item, null, options: null, out FastWriteChoiceBranch? branch))
                return false;
            if (!EstimateSinglePropValueWithinBudget(branch!.ElementProp, item, ref remaining, budgetDepth + 1))
                return false;
        }
        return true;
    }

    private static bool EstimateArrayItemRulesWithinBudget(FastWriteProp p, object collectionObj, ref int remaining, int budgetDepth)
    {
        if (budgetDepth > 64) return false;
        FastWriteArrayItemLevel level = p.ArrayItemLevel!;
        if (!p.IsExactCountableCollection(collectionObj) || collectionObj is not ICollection col)
            return false;
        int count;
        try { count = col.Count; }
        catch (InvalidOperationException) { return false; }
        if (count > 256) return false;
        foreach (object? item in col)
        {
            if (!level.TryResolveItemBranchNoThrow(item, out FastWriteArrayItemBranch? branch, out bool skipNull))
                return false;
            if (skipNull) continue;
            if (!EstimateSinglePropValueWithinBudget(branch!.ElementProp, item, ref remaining, budgetDepth + 1))
                return false;
        }
        return true;
    }

    private static bool EstimateSinglePropValueWithinBudget(FastWriteProp p, object? val, ref int remaining, int budgetDepth)
    {
        if (budgetDepth > 64) return false;
        int elemOpenClose = Math.Max(p.OpenTag.Length, p.OpenPrefix.Length + p.NsDecl.Length + 1) + p.CloseTag.Length;
        int elemNil = Math.Max(p.NilTag.Length, p.NilWithNsTag.Length);
        int elemOverhead = Math.Max(elemOpenClose, elemNil);
        if (elemOverhead > remaining) return false;
        remaining -= elemOverhead;

        if (val is null) return true;
        if (p.Kind == FastPropKind.ScalarElement)
            return TryEstimateScalarMaxBytes(p.Scalar, p.ActualType, val, isAttribute: false, ref remaining);
        if (p.Kind == FastPropKind.NestedElement)
        {
            FastWritePlan? cp = p.ChildPlan;
            if (cp is null) return false;
            if (cp.PolymorphicTable is null && cp.UnionTable is null && val.GetType() != cp.Type)
                return false;
            return EstimateWithinBudget(cp, val, ref remaining, budgetDepth + 1);
        }
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
            return EstimateArrayItemRulesWithinBudget(p, val, ref remaining, budgetDepth + 1);
        return false;
    }

    // -------------------------------------------------------------------------
    // Cycle & Collision Helpers for Choices & ArrayItemRules
    // -------------------------------------------------------------------------

    private static bool PropagateChoiceAndRuleWriteFlags(FastWritePlan parent, FastWriteProp e, Func<FastWritePlan, FastWritePlan, bool> propagateFn)
    {
        bool changed = false;
        if (e.ChoiceInfo is { } choice)
        {
            FastWriteChoiceBranch[] branches = choice.Branches;
            for (int b = 0; b < branches.Length; b++)
                changed |= PropagateFromPropWriteFlags(parent, branches[b].ElementProp, propagateFn);
        }
        if (e.ArrayItemLevel is { } level)
        {
            changed |= PropagateFromArrayItemLevelWriteFlags(parent, level, propagateFn);
        }
        return changed;
    }

    private static bool PropagateFromArrayItemLevelWriteFlags(FastWritePlan parent, FastWriteArrayItemLevel level, Func<FastWritePlan, FastWritePlan, bool> propagateFn)
    {
        bool changed = false;
        FastWriteArrayItemBranch[] branches = level.Branches;
        for (int b = 0; b < branches.Length; b++)
            changed |= PropagateFromPropWriteFlags(parent, branches[b].ElementProp, propagateFn);
        return changed;
    }

    private static bool PropagateFromPropWriteFlags(FastWritePlan parent, FastWriteProp prop, Func<FastWritePlan, FastWritePlan, bool> propagateFn)
    {
        bool changed = false;
        if (prop.ChildPlan is { } cp)
            changed |= propagateFn(parent, cp);
        for (FastWriteProp? cur = prop.ValueProp; cur is not null; cur = cur.ValueProp)
        {
            if (cur.ChildPlan is { } vcp)
                changed |= propagateFn(parent, vcp);
        }
        if (prop.ArrayItemLevel is { } nestedLevel)
            changed |= PropagateFromArrayItemLevelWriteFlags(parent, nestedLevel, propagateFn);
        return changed;
    }

    private static void PrecompileChoiceAndRuleChildPlans(FastWriteProp p)
    {
        if (p.ChoiceInfo is { } choice)
        {
            FastWriteChoiceBranch[] branches = choice.Branches;
            for (int i = 0; i < branches.Length; i++)
            {
                if (branches[i].ElementProp.ChildPlan is { } cp)
                    PrecompileChildWritePlanTree(cp);
            }
        }
        if (p.ArrayItemLevel is { } level)
        {
            PrecompileArrayItemLevelChildPlans(level);
        }
    }

    private static void PrecompileArrayItemLevelChildPlans(FastWriteArrayItemLevel level)
    {
        FastWriteArrayItemBranch[] branches = level.Branches;
        for (int i = 0; i < branches.Length; i++)
        {
            FastWriteProp ep = branches[i].ElementProp;
            if (ep.ChildPlan is { } cp)
                PrecompileChildWritePlanTree(cp);
            if (ep.ArrayItemLevel is { } nested)
                PrecompileArrayItemLevelChildPlans(nested);
        }
    }
}
