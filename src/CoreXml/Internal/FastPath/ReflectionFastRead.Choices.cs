using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    internal sealed class FastReadChoiceBranch
    {
        internal readonly XmlChoiceBranch SourceBranch;
        internal readonly XmlChoiceIdentifierInfo? Identifier;
        internal readonly FastReadProp ValueProp;
        internal readonly bool IsNullable;
        internal readonly object? IdentifierValue;

        internal FastReadChoiceBranch(
            XmlChoiceBranch sourceBranch,
            XmlChoiceIdentifierInfo? identifier,
            FastReadProp valueProp)
        {
            SourceBranch = sourceBranch;
            Identifier = identifier;
            ValueProp = valueProp;
            IsNullable = sourceBranch.IsNullable;
            IdentifierValue = sourceBranch.IdentifierValue;
        }
    }

    internal sealed class FastReadArrayItemBranch
    {
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly string NamespaceUri;
        internal readonly bool IsNullableRule;
        internal readonly bool IsUntypedDefault;
        internal readonly Type TargetItemType;
        internal readonly FastReadProp? ValueProp;
        internal readonly FastReadArrayItemLevel? NestedLevel;

        internal FastReadArrayItemBranch(
            string name,
            string namespaceUri,
            bool isNullableRule,
            bool isUntypedDefault,
            Type targetItemType,
            FastReadProp? valueProp,
            FastReadArrayItemLevel? nestedLevel)
        {
            Name = name;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            NamespaceUri = namespaceUri;
            IsNullableRule = isNullableRule;
            IsUntypedDefault = isUntypedDefault;
            TargetItemType = targetItemType;
            ValueProp = valueProp;
            NestedLevel = nestedLevel;
        }
    }

    internal sealed class FastReadArrayItemLevel
    {
        internal readonly CollectionShape Shape;
        internal readonly FastCollectionKind CollectionKind;
        internal readonly FastReadArrayItemBranch[] TypedBranches;
        internal readonly FastReadArrayItemBranch? DefaultBranch;
        internal readonly string FallbackItemName;
        internal readonly byte[] FallbackItemNameUtf8;
        internal readonly string FallbackItemNamespace;
        internal readonly FastReadProp? FallbackValueProp;
        internal readonly bool HasRules;

        internal FastReadArrayItemLevel(
            CollectionShape shape,
            FastCollectionKind collectionKind,
            FastReadArrayItemBranch[] typedBranches,
            FastReadArrayItemBranch? defaultBranch,
            string fallbackItemName,
            string fallbackItemNamespace,
            FastReadProp? fallbackValueProp)
        {
            Shape = shape;
            CollectionKind = collectionKind;
            TypedBranches = typedBranches;
            DefaultBranch = defaultBranch;
            FallbackItemName = fallbackItemName;
            FallbackItemNameUtf8 = Encoding.UTF8.GetBytes(fallbackItemName);
            FallbackItemNamespace = fallbackItemNamespace;
            FallbackValueProp = fallbackValueProp;
            HasRules = typedBranches.Length > 0 || defaultBranch is not null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastReadArrayItemBranch? MatchOrdinal(ReadOnlySpan<byte> localName, string? ns)
        {
            FastReadArrayItemBranch[] typed = TypedBranches;
            for (int i = 0; i < typed.Length; i++)
            {
                FastReadArrayItemBranch b = typed[i];
                if (localName.SequenceEqual(b.NameUtf8) && NamespaceEquals(ns, b.NamespaceUri))
                    return b;
            }
            if (DefaultBranch is { } def &&
                localName.SequenceEqual(def.NameUtf8) &&
                NamespaceEquals(ns, def.NamespaceUri))
            {
                return def;
            }
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastReadArrayItemBranch? MatchOrdinal(string localName, string ns)
        {
            FastReadArrayItemBranch[] typed = TypedBranches;
            for (int i = 0; i < typed.Length; i++)
            {
                FastReadArrayItemBranch b = typed[i];
                if (string.Equals(localName, b.Name, StringComparison.Ordinal) &&
                    string.Equals(ns, b.NamespaceUri, StringComparison.Ordinal))
                {
                    return b;
                }
            }
            if (DefaultBranch is { } def &&
                string.Equals(localName, def.Name, StringComparison.Ordinal) &&
                string.Equals(ns, def.NamespaceUri, StringComparison.Ordinal))
            {
                return def;
            }
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Unified Deferred Value Staging (Choices, ArrayItemRules, Unions)
    // -------------------------------------------------------------------------

    private enum PendingValueKind : byte
    {
        Direct = 0,
        PendingObject = 1,
        NestedCollection = 2,
        PendingDictionary = 3,
        LeafConverter = 4,
        PendingArrayItemCollection = 5,
    }

    private readonly struct PendingValue
    {
        internal readonly PendingValueKind Kind;
        internal readonly object? DirectValue;
        internal readonly PendingObject? Child;
        internal readonly CollectionShape? Shape;
        internal readonly List<PendingObject?>? ChildItems;
        internal readonly PendingDictionary? ChildDictionary;
        internal readonly PendingArrayItemCollection? ArrayItemCollection;
        internal readonly FastReadProp? Prop;
        internal readonly int SliceStart;
        internal readonly int SliceLength;
        internal readonly KeyValuePair<string, string>[]? AncestorNamespaces;
        internal readonly int ElementDepth;

        private PendingValue(
            PendingValueKind kind,
            object? directValue = null,
            PendingObject? child = null,
            CollectionShape? shape = null,
            List<PendingObject?>? childItems = null,
            PendingDictionary? childDictionary = null,
            PendingArrayItemCollection? arrayItemCollection = null,
            FastReadProp? prop = null,
            int sliceStart = 0,
            int sliceLength = 0,
            KeyValuePair<string, string>[]? ancestorNamespaces = null,
            int elementDepth = 0)
        {
            Kind = kind;
            DirectValue = directValue;
            Child = child;
            Shape = shape;
            ChildItems = childItems;
            ChildDictionary = childDictionary;
            ArrayItemCollection = arrayItemCollection;
            Prop = prop;
            SliceStart = sliceStart;
            SliceLength = sliceLength;
            AncestorNamespaces = ancestorNamespaces;
            ElementDepth = elementDepth;
        }

        internal static PendingValue Direct(object? value) => new(PendingValueKind.Direct, directValue: value);
        internal static PendingValue ForObject(PendingObject child) => new(PendingValueKind.PendingObject, child: child);
        internal static PendingValue ForNestedCollection(CollectionShape shape, List<PendingObject?> items) => new(PendingValueKind.NestedCollection, shape: shape, childItems: items);
        internal static PendingValue ForDictionary(PendingDictionary dict) => new(PendingValueKind.PendingDictionary, childDictionary: dict);
        internal static PendingValue ForArrayItemCollection(PendingArrayItemCollection col) => new(PendingValueKind.PendingArrayItemCollection, arrayItemCollection: col);
        internal static PendingValue ForLeafConverter(FastReadProp prop, int sliceStart, int sliceLength, KeyValuePair<string, string>[]? ancestorNs, int elementDepth) =>
            new(PendingValueKind.LeafConverter, prop: prop, sliceStart: sliceStart, sliceLength: sliceLength, ancestorNamespaces: ancestorNs, elementDepth: elementDepth);
    }

    private sealed class PendingArrayItemCollection(CollectionShape shape)
    {
        internal readonly CollectionShape Shape = shape;
        internal readonly List<PendingValue> Items = [];
    }

    private sealed class PendingChoiceElementBox(FastReadProp branchProp, in PendingValue value)
    {
        internal readonly FastReadProp BranchProp = branchProp;
        internal readonly PendingValue Value = value;
    }

    private sealed class PendingChoiceCollectionItemBox(int slot, FastReadProp branchProp, in PendingValue value)
    {
        internal readonly int Slot = slot;
        internal readonly FastReadProp BranchProp = branchProp;
        internal readonly PendingValue Value = value;
    }

    // -------------------------------------------------------------------------
    // Shared Synthetic Value Reader Builder (Choices, ArrayItemRules, Unions)
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadProp? TryBuildValueReadProp(
        Type targetType,
        string elemName,
        string elemNs,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        int baseDepth,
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
        bool isSetNullable = true)
    {
        if (!ReflectionFastCommon.IsSafeName(elemName, out bool name4e) || !ReflectionFastCommon.IsSafeNamespace(elemNs))
            return null;
        valid4e &= name4e;

        Type actualType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        bool isNullableValueType = actualType != targetType;

        if (!ReflectionFastCommon.TryFindNonFastElementConverter(targetType, options, out bool hasConverter, allowNested))
            return null;
        if (hasConverter)
        {
            XmlConverter? conv;
            try { conv = options.FindConverter(targetType); }
            catch { return null; }
            if (conv is null || !ReflectionFastCommon.IsEligibleLeafConverter(conv))
                return null;
            hasLeafConverters = true;
            requiresDeferredMaterialization = true;
            if (requiredMaxDepth < baseDepth) requiredMaxDepth = baseDepth;
            return new FastReadProp(
                FastPropKind.LeafConverter,
                FastScalarKind.None,
                isNullableValueType,
                elemName,
                elemNs,
                setter: null,
                autoProp: null,
                clrField: null,
                memberType: targetType,
                itemType: targetType,
                childPlan: null,
                itemName: "Item",
                itemNamespace: string.Empty,
                propIndex: 0,
                isSetNullable: isSetNullable,
                leafConverter: conv);
        }

        FastScalarKind scalarKind = ReflectionFastCommon.GetScalarKind(actualType, session.UseDataContractEnums, session.UseDataContractDateTimeOffset);
        if (scalarKind != FastScalarKind.None)
        {
            int depthNeeded = baseDepth;
            if (scalarKind == FastScalarKind.DataContractDateTimeOffset)
            {
                hasDateTimeOffset = true;
                depthNeeded++;
            }
            else if (scalarKind == FastScalarKind.DateTimeOffset)
            {
                hasDateTimeOffset = true;
            }
            if (scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum)
                hasEnums = true;
            if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;

            return new FastReadProp(
                FastPropKind.ScalarElement,
                scalarKind,
                isNullableValueType,
                elemName,
                elemNs,
                setter: null,
                autoProp: null,
                clrField: null,
                memberType: targetType,
                itemType: targetType,
                childPlan: null,
                itemName: "Item",
                itemNamespace: string.Empty,
                propIndex: 0,
                isSetNullable: isSetNullable);
        }

        if (Scalar.IsSupported(targetType) || Scalar.IsSupported(actualType))
            return null;

        if (ReflectionFastCommon.TryClassifyCollectionType(targetType, out FastCollectionKind colKind, out Type elemType))
        {
            FastReadProp? colProp = TryBuildInnerCollectionReadProp(
                targetType, colKind, elemType, options, allowNested, session,
                colBaseDepth: baseDepth,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision,
                propName: elemName, propNs: elemNs);
            return colProp;
        }

        if (ReflectionFastCommon.TryClassifyDictionaryType(targetType, out FastCollectionKind dictKind, out Type dictValType))
        {
            return TryBuildDictionaryReadProp(
                targetType, dictKind, dictValType, elemName, elemNs,
                setter: null, autoProp: null, clrField: null, propIndex: 0, paramSlot: -1,
                isSetNullable: isSetNullable, hasDefaultValue: false, defaultValue: null,
                options, allowNested, session,
                baseDepth: baseDepth, nestingDepth: 0,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        }

        if (!allowNested || !ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualType, options))
            return null;

        FastReadPlan? cp = ResolveChildPlan(actualType, options, session);
        if (cp is null)
            return null;

        MergeChildPlanReadFlags(
            cp,
            ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        int depthNeededObj = (baseDepth - 1) + cp.RequiredMaxDepth;
        if (requiredMaxDepth < depthNeededObj) requiredMaxDepth = depthNeededObj;

        return new FastReadProp(
            FastPropKind.NestedElement,
            FastScalarKind.None,
            isNullableValueType,
            elemName,
            elemNs,
            setter: null,
            autoProp: null,
            clrField: null,
            memberType: targetType,
            itemType: targetType,
            childPlan: cp,
            itemName: "Item",
            itemNamespace: string.Empty,
            propIndex: 0,
            isSetNullable: isSetNullable);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MergeChildPlanReadFlags(
        FastReadPlan cp,
        ref bool valid4e,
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
        valid4e &= cp.ValidForFourthEdition;
        hasNestedChildren = true;
        hasDateTimeOffset |= cp.HasDateTimeOffset;
        hasEnums |= cp.HasEnums;
        hasIsReference |= cp.HasIsReference;
        hasDisallowInGraph |= cp.HasDisallowInGraph;
        requiresDeferredMaterialization |= cp.RequiresDeferredMaterialization;
        hasLeafConverters |= cp.HasLeafConverters;
        hasCaseInsensitiveCollision |= cp.HasCaseInsensitiveCollisionInGraph;
        hasPolymorphismInGraph |= cp.HasPolymorphismInGraph;
        hasUnionInGraph |= cp.HasUnionInGraph;
        hasXsiTypeUnionInGraph |= cp.HasXsiTypeUnionInGraph;
        isCyclicGraph |= cp.IsCyclicGraph;
        hasDiscriminatorCiCollision |= cp.HasDiscriminatorCaseInsensitiveCollision;
    }

    // -------------------------------------------------------------------------
    // Choice Property Plan Builder
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryBuildChoiceReadProps(
        XmlPropertyInfo p,
        int propIndex,
        int paramSlot,
        int unwrappedSlot,
        bool isParameterized,
        PropertyInfo? autoProp,
        FieldInfo? clrField,
        Type ownerType,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        List<FastReadProp> elems,
        Dictionary<string, HashSet<string>> elemNamesByNsCI,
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
        ref bool hasChoiceIdentifierCollections)
    {
        XmlChoiceInfo choice = p.ChoiceInfo!;
        if (choice.Branches.Length == 0)
            return false;
        // Parameterized contracts in the general engine do not apply companion [XmlChoiceIdentifier]
        // setters during gathered construction; decline cleanly to preserve exact oracle parity.
        if (isParameterized && choice.Identifier is not null)
            return false;

        CollectionShape? colShape = null;
        if (choice.IsCollection)
        {
            colShape = TryGetCollectionShapeSafe(options, p.PropertyType);
            if (colShape is null)
                return false;
            if (choice.Identifier is { IsCollection: true, CompleteCollection: null })
                return false;
        }

        // Preserve 100% single-execution purity when writing companion [XmlChoiceIdentifier]
        // (which may be a custom property setter or struct mutation) or when owner is a struct.
        if (choice.Identifier is not null || ownerType.IsValueType)
            requiresDeferredMaterialization = true;
        if (choice.IsCollection && choice.Identifier is not null)
            hasChoiceIdentifierCollections = true;

        XmlChoiceBranch[] branches = choice.Branches;
        for (int b = 0; b < branches.Length; b++)
        {
            XmlChoiceBranch src = branches[b];
            if (!ReflectionFastCommon.IsSafeName(src.Name, out bool branch4e) ||
                !ReflectionFastCommon.IsSafeNamespace(src.NamespaceUri))
            {
                return false;
            }
            valid4e &= branch4e;

            if (!elemNamesByNsCI.TryGetValue(src.NamespaceUri, out HashSet<string>? nsSet))
            {
                nsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                elemNamesByNsCI[src.NamespaceUri] = nsSet;
            }
            if (!nsSet.Add(src.Name))
                hasCaseInsensitiveCollision = true;

            FastReadProp? valueProp = TryBuildValueReadProp(
                src.Type,
                src.Name,
                src.NamespaceUri,
                options,
                allowNested,
                session,
                baseDepth: 2,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision,
                isSetNullable: choice.IsCollection || p.IsSetNullable);
            if (valueProp is null)
                return false;

            var choiceBranch = new FastReadChoiceBranch(src, choice.Identifier, valueProp);
            elems.Add(new FastReadProp(
                choice.IsCollection ? FastPropKind.ChoiceCollection : FastPropKind.ChoiceElement,
                FastScalarKind.None,
                isNullable: src.IsNullable,
                name: src.Name,
                namespaceUri: src.NamespaceUri,
                setter: p.Set,
                autoProp: autoProp,
                clrField: clrField,
                memberType: p.PropertyType,
                itemType: src.Type,
                childPlan: valueProp.ChildPlan,
                itemName: src.Name,
                itemNamespace: src.NamespaceUri,
                propIndex: propIndex,
                isUnwrapped: choice.IsCollection,
                paramSlot: paramSlot,
                collectionKind: FastCollectionKind.None,
                isSetNullable: p.IsSetNullable,
                hasDefaultValue: p.HasDefaultValue,
                defaultValue: p.DefaultValue,
                leafConverter: null,
                collectionShape: colShape,
                valueProp: valueProp,
                isCollectionNullable: p.IsCollectionNullable,
                unwrappedSlot: choice.IsCollection ? unwrappedSlot : -1,
                choiceBranch: choiceBranch));
        }

        return true;
    }

    // -------------------------------------------------------------------------
    // Heterogeneous [XmlArrayItem] Collection Plan Builder
    // -------------------------------------------------------------------------

    private const int MaxArrayItemNestingDepth = 4;

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadProp? TryBuildArrayItemRulesReadProp(
        XmlPropertyInfo p,
        int propIndex,
        int paramSlot,
        PropertyInfo? autoProp,
        FieldInfo? clrField,
        bool usePropNameAsItem,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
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
        if (p.IsUnwrappedCollection || p.CollectionItemRules is not { Length: > 0 } rules)
            return null;

        Type propType = p.PropertyType;
        if (!ReflectionFastCommon.TryClassifyCollectionType(propType, out FastCollectionKind colKind, out Type elemType))
            return null;

        string? fallbackItemName = p.CollectionItemName ?? (usePropNameAsItem ? p.Name : null);
        string? fallbackItemNs = p.CollectionItemNamespace ?? (usePropNameAsItem ? p.NamespaceUri : null);

        FastReadArrayItemLevel? rootLevel = TryBuildArrayItemReadLevel(
            propType, colKind, elemType,
            fallbackItemName, fallbackItemNs,
            rules, nestingLevel: 0,
            options, allowNested, session,
            baseDepth: 3,
            ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        if (rootLevel is null)
            return null;

        if (requiredMaxDepth < 2) requiredMaxDepth = 2;

        return new FastReadProp(
            FastPropKind.ArrayItemRulesCollection,
            FastScalarKind.None,
            isNullable: false,
            name: p.Name,
            namespaceUri: p.NamespaceUri,
            setter: p.Set,
            autoProp: autoProp,
            clrField: clrField,
            memberType: propType,
            itemType: elemType,
            childPlan: null,
            itemName: fallbackItemName ?? "Item",
            itemNamespace: fallbackItemNs ?? string.Empty,
            propIndex: propIndex,
            isUnwrapped: false,
            paramSlot: paramSlot,
            collectionKind: colKind,
            isSetNullable: p.IsSetNullable,
            hasDefaultValue: p.HasDefaultValue,
            defaultValue: p.DefaultValue,
            leafConverter: null,
            collectionShape: rootLevel.Shape,
            valueProp: null,
            isCollectionNullable: p.IsCollectionNullable,
            unwrappedSlot: -1,
            choiceBranch: null,
            arrayItemLevel: rootLevel);
    }

    private static bool HasReadRuleAtOrAboveLevel(XmlCollectionItemRule[] rules, int level)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            if (rules[i].NestingLevel >= level)
                return true;
        }
        return false;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadArrayItemLevel? TryBuildArrayItemReadLevel(
        Type collectionType,
        FastCollectionKind colKind,
        Type declaredItemType,
        string? fallbackItemName,
        string? fallbackItemNs,
        XmlCollectionItemRule[] rules,
        int nestingLevel,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        int baseDepth,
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
        if (nestingLevel > MaxArrayItemNestingDepth)
            return null;

        CollectionShape? shape = TryGetCollectionShapeSafe(options, collectionType);
        if (shape is null)
            return null;

        if (colKind is FastCollectionKind.FrozenSet or FastCollectionKind.HashSet &&
            !ReflectionFastCommon.HasDefaultObjectEquality(declaredItemType))
        {
            requiresDeferredMaterialization = true;
        }

        string effectiveFallbackName = (nestingLevel == 0 ? fallbackItemName : null) ?? "Item";
        string effectiveFallbackNs = (nestingLevel == 0 ? fallbackItemNs : null) ?? string.Empty;
        if (!ReflectionFastCommon.IsSafeName(effectiveFallbackName, out bool fb4e) ||
            !ReflectionFastCommon.IsSafeNamespace(effectiveFallbackNs))
        {
            return null;
        }
        valid4e &= fb4e;

        bool hasDeeperRules = HasReadRuleAtOrAboveLevel(rules, nestingLevel + 1);
        var typedList = new List<FastReadArrayItemBranch>();
        FastReadArrayItemBranch? defaultBranch = null;

        for (int i = 0; i < rules.Length; i++)
        {
            XmlCollectionItemRule rule = rules[i];
            if (rule.NestingLevel != nestingLevel)
                continue;

            Type targetType = rule.ItemType ?? declaredItemType;
            string ruleName;
            if (rule.ElementName is not null)
            {
                ruleName = rule.ElementName;
            }
            else if (rule.ItemType is null)
            {
                ruleName = effectiveFallbackName;
            }
            else if (!ReflectionFastCommon.TryResolveCollectionRuleDefaultName(rule.ItemType, options, out ruleName))
            {
                return null;
            }
            if (string.IsNullOrEmpty(ruleName))
                return null;
            string ruleNs = rule.NamespaceUri ?? effectiveFallbackNs;

            if (!ReflectionFastCommon.IsSafeName(ruleName, out bool rule4e) ||
                !ReflectionFastCommon.IsSafeNamespace(ruleNs))
            {
                return null;
            }
            valid4e &= rule4e;

            FastReadArrayItemBranch? builtBranch = TryBuildArrayItemReadBranch(
                ruleName, ruleNs, rule.IsNullable, isUntypedDefault: rule.ItemType is null,
                targetType, rules, nestingLevel, hasDeeperRules,
                options, allowNested, session, baseDepth,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            if (builtBranch is null)
                return null;

            if (rule.ItemType is null)
            {
                defaultBranch ??= builtBranch;
            }
            else
            {
                typedList.Add(builtBranch);
            }
        }

        if (typedList.Count > 0 || defaultBranch is not null)
        {
            return new FastReadArrayItemLevel(
                shape, colKind, typedList.ToArray(), defaultBranch,
                effectiveFallbackName, effectiveFallbackNs, fallbackValueProp: null);
        }

        // No rules explicitly declared at this nesting level, but deeper rules exist (e.g. NestingLevel = 1 on int[][]).
        FastReadArrayItemBranch? fallbackBranch = TryBuildArrayItemReadBranch(
            effectiveFallbackName, effectiveFallbackNs, isNullableRule: true, isUntypedDefault: true,
            declaredItemType, rules, nestingLevel, hasDeeperRules,
            options, allowNested, session, baseDepth,
            ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        if (fallbackBranch is null)
            return null;

        if (fallbackBranch.NestedLevel is not null)
        {
            return new FastReadArrayItemLevel(
                shape, colKind, typedBranches: [], defaultBranch: fallbackBranch,
                effectiveFallbackName, effectiveFallbackNs, fallbackValueProp: null);
        }

        return new FastReadArrayItemLevel(
            shape, colKind, typedBranches: [], defaultBranch: null,
            effectiveFallbackName, effectiveFallbackNs, fallbackValueProp: fallbackBranch.ValueProp);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadArrayItemBranch? TryBuildArrayItemReadBranch(
        string name,
        string ns,
        bool isNullableRule,
        bool isUntypedDefault,
        Type targetType,
        XmlCollectionItemRule[] rules,
        int nestingLevel,
        bool hasDeeperRules,
        XmlSerializerOptions options,
        bool allowNested,
        PlanBuildSession session,
        int baseDepth,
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
        if (hasDeeperRules && ReflectionFastCommon.TryClassifyCollectionType(targetType, out FastCollectionKind subColKind, out Type subElemType))
        {
            FastReadArrayItemLevel? nestedLevel = TryBuildArrayItemReadLevel(
                targetType, subColKind, subElemType,
                fallbackItemName: null, fallbackItemNs: null,
                rules, nestingLevel + 1,
                options, allowNested, session,
                baseDepth: baseDepth + 1,
                ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                ref isCyclicGraph, ref hasDiscriminatorCiCollision);
            if (nestedLevel is null)
                return null;
            if (requiredMaxDepth < baseDepth) requiredMaxDepth = baseDepth;
            return new FastReadArrayItemBranch(name, ns, isNullableRule, isUntypedDefault, targetType, valueProp: null, nestedLevel: nestedLevel);
        }

        FastReadProp? valueProp = TryBuildValueReadProp(
            targetType, name, ns, options, allowNested, session, baseDepth,
            ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
        if (valueProp is null)
            return null;

        return new FastReadArrayItemBranch(name, ns, isNullableRule, isUntypedDefault, targetType, valueProp: valueProp, nestedLevel: null);
    }

    // -------------------------------------------------------------------------
    // Immediate FastXmlReader Execution (Choices & ArrayItemRules)
    // -------------------------------------------------------------------------

    private static bool TryReadValuePropImmediate(FastReadProp valueProp, bool allowNil, ref FastXmlReader r, out object? value)
    {
        value = null;
        if (valueProp.Kind == FastPropKind.LeafConverter)
            return false;

        if (valueProp.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (!allowNil || r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                return false;
            if (valueProp.ChildPlan?.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(valueProp.ChildPlan, valueProp.MemberType, valueProp.IsNullableValueType, out value))
                    return false;
                return r.TryConsumeNilElementBody();
            }
            if (valueProp.MemberType.IsValueType && !valueProp.IsNullableValueType)
                return false;
            if (!r.TryConsumeNilElementBody())
                return false;
            value = null;
            return true;
        }
        if (r.StructuralError)
            return false;

        if (valueProp.Kind == FastPropKind.ScalarElement)
            return TryReadScalarElementBoxed(valueProp.Scalar, valueProp.ActualType, ref r, out value);
        if (valueProp.Kind == FastPropKind.NestedElement)
            return ReadObjectDispatch(valueProp.ChildPlan!, ref r, out value);
        if (valueProp.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            return TryReadScalarCollectionWithShape(valueProp, ref r, out value);
        if (ReflectionFastCommon.IsDictionaryPropKind(valueProp.Kind))
            return TryReadDictionaryWithShape(valueProp, ref r, out value);
        return TryReadNestedCollectionWithShape(valueProp, ref r, out value);
    }

    private static bool ReadChoiceElementInterpreted(FastReadProp p, object target, ref FastXmlReader r)
    {
        FastReadChoiceBranch branch = p.ChoiceBranch!;
        if (!TryReadValuePropImmediate(branch.ValueProp, branch.IsNullable, ref r, out object? val))
            return false;
        if (val is null && r.RespectNullableAnnotations && !p.IsSetNullable)
            return false;
        p.Setter!(target, val);
        if (branch.Identifier is { Set: not null } idInfo)
            idInfo.Set(target, branch.IdentifierValue!);
        return true;
    }

    private static bool TryReadChoiceCollectionItemInterpreted(
        FastReadProp p, ref object? builder, ref List<object>? idList, ref FastXmlReader r)
    {
        FastReadChoiceBranch branch = p.ChoiceBranch!;
        if (!TryReadValuePropImmediate(branch.ValueProp, branch.IsNullable, ref r, out object? item))
            return false;
        CollectionShape shape = p.CollectionShape!;
        builder ??= shape.Create!();
        AddToCollectionBuilder(shape, builder, item);
        if (branch.Identifier is not null)
            (idList ??= []).Add(branch.IdentifierValue!);
        return true;
    }

    private static bool TryReadArrayItemLevelInterpreted(FastReadArrayItemLevel level, ref FastXmlReader r, out object? result)
    {
        result = null;
        CollectionShape shape = level.Shape;
        object builder = shape.Create!();
        if (r.IsSelfClosing)
        {
            result = CompleteCollectionBuilder(shape, builder);
            return true;
        }

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs))
                return false;

            if (level.HasRules)
            {
                FastReadArrayItemBranch? branch = level.MatchOrdinal(localName, elemNs);
                if (branch is null)
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                    continue;
                }

                object? item;
                if (branch.NestedLevel is { } nestedLevel)
                {
                    if (r.HasDisallowedRoutineElementAttributes()) return false;
                    if (r.HasAttributes && r.IsNilElement())
                    {
                        if (!branch.IsNullableRule || branch.TargetItemType.IsValueType || r.StructuralError || !r.TryConsumeNilElementBody())
                            return false;
                        item = null;
                    }
                    else if (r.StructuralError || !TryReadArrayItemLevelInterpreted(nestedLevel, ref r, out item))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!TryReadValuePropImmediate(branch.ValueProp!, branch.IsNullableRule, ref r, out item))
                        return false;
                }

                AddToCollectionBuilder(shape, builder, item);
            }
            else
            {
                if (!localName.SequenceEqual(level.FallbackItemNameUtf8) || !NamespaceEquals(elemNs, level.FallbackItemNamespace))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                    continue;
                }
                if (!TryReadValuePropImmediate(level.FallbackValueProp!, allowNil: true, ref r, out object? item))
                    return false;
                AddToCollectionBuilder(shape, builder, item);
            }
        }

        result = CompleteCollectionBuilder(shape, builder);
        return true;
    }

    // -------------------------------------------------------------------------
    // Deferred / AOT-Safe FastXmlReader Execution (Choices & ArrayItemRules)
    // -------------------------------------------------------------------------

    private static bool TryReadPendingValueProp(FastReadProp valueProp, bool allowNil, ref FastXmlReader r, out PendingValue pending)
    {
        pending = default;
        if (valueProp.Kind == FastPropKind.LeafConverter)
        {
            if (r.HasAttributes && r.IsNilElement())
            {
                if (!allowNil || r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                    return false;
                if (valueProp.MemberType.IsValueType && !valueProp.IsNullableValueType)
                    return false;
                if (!r.TryConsumeNilElementBody())
                    return false;
                pending = PendingValue.Direct(null);
                return true;
            }
            if (r.StructuralError) return false;
            if (!r.TryCaptureCurrentElementSlice(out int sliceStart, out int sliceLength, out KeyValuePair<string, string>[]? ancestorNs, out int elemDepth))
                return false;
            pending = PendingValue.ForLeafConverter(valueProp, sliceStart, sliceLength, ancestorNs, elemDepth);
            return true;
        }

        if (valueProp.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (!allowNil || r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                return false;
            if (valueProp.ChildPlan?.UnionTable is not null)
            {
                if (!TryStageNilForChildPlan(valueProp.ChildPlan, valueProp.MemberType, valueProp.IsNullableValueType, out PendingObject? nilUnionPending))
                    return false;
                if (!r.TryConsumeNilElementBody())
                    return false;
                pending = nilUnionPending is not null ? PendingValue.ForObject(nilUnionPending) : PendingValue.Direct(null);
                return true;
            }
            if (valueProp.MemberType.IsValueType && !valueProp.IsNullableValueType)
                return false;
            if (!r.TryConsumeNilElementBody())
                return false;
            pending = PendingValue.Direct(null);
            return true;
        }
        if (r.StructuralError) return false;

        if (valueProp.Kind == FastPropKind.ScalarElement)
        {
            if (!TryReadScalarElementBoxed(valueProp.Scalar, valueProp.ActualType, ref r, out object? val))
                return false;
            pending = PendingValue.Direct(val);
            return true;
        }

        if (valueProp.Kind == FastPropKind.NestedElement)
        {
            if (!ReadPendingObject(valueProp.ChildPlan!, ref r, out PendingObject? child))
                return false;
            pending = PendingValue.ForObject(child!);
            return true;
        }

        if (valueProp.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
        {
            if (!TryReadScalarCollectionWithShape(valueProp, ref r, out object? col))
                return false;
            pending = PendingValue.Direct(col);
            return true;
        }

        if (valueProp.Kind == FastPropKind.ScalarDictionary)
        {
            if (!TryReadDictionaryWithShape(valueProp, ref r, out object? dict))
                return false;
            pending = PendingValue.Direct(dict);
            return true;
        }

        if (valueProp.Kind is FastPropKind.NestedDictionary or FastPropKind.CollectionDictionary)
        {
            if (!TryReadPendingDictionary(valueProp, ref r, out PendingDictionary? pendingDict))
                return false;
            pending = PendingValue.ForDictionary(pendingDict!);
            return true;
        }

        if (!TryReadNestedPendingCollection(valueProp, ref r, out List<PendingObject?>? items))
            return false;
        pending = PendingValue.ForNestedCollection(valueProp.CollectionShape!, items!);
        return true;
    }

    private static bool TryReadPendingArrayItemLevel(
        FastReadArrayItemLevel level, ref FastXmlReader r, out PendingArrayItemCollection? staged)
    {
        staged = new PendingArrayItemCollection(level.Shape);
        if (r.IsSelfClosing)
            return true;

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { staged = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs))
            {
                staged = null;
                return false;
            }

            if (level.HasRules)
            {
                FastReadArrayItemBranch? branch = level.MatchOrdinal(localName, elemNs);
                if (branch is null)
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { staged = null; return false; }
                    continue;
                }

                PendingValue itemVal;
                if (branch.NestedLevel is { } nestedLevel)
                {
                    if (r.HasDisallowedRoutineElementAttributes()) { staged = null; return false; }
                    if (r.HasAttributes && r.IsNilElement())
                    {
                        if (!branch.IsNullableRule || branch.TargetItemType.IsValueType || r.StructuralError || !r.TryConsumeNilElementBody())
                        {
                            staged = null;
                            return false;
                        }
                        itemVal = PendingValue.Direct(null);
                    }
                    else if (r.StructuralError || !TryReadPendingArrayItemLevel(nestedLevel, ref r, out PendingArrayItemCollection? subCol))
                    {
                        staged = null;
                        return false;
                    }
                    else
                    {
                        itemVal = PendingValue.ForArrayItemCollection(subCol!);
                    }
                }
                else
                {
                    if (!TryReadPendingValueProp(branch.ValueProp!, branch.IsNullableRule, ref r, out itemVal))
                    {
                        staged = null;
                        return false;
                    }
                }

                staged.Items.Add(itemVal);
            }
            else
            {
                if (!localName.SequenceEqual(level.FallbackItemNameUtf8) || !NamespaceEquals(elemNs, level.FallbackItemNamespace))
                {
                    if (!r.TrySkipCollectionUnknownElement(tag)) { staged = null; return false; }
                    continue;
                }
                if (!TryReadPendingValueProp(level.FallbackValueProp!, allowNil: true, ref r, out PendingValue itemVal))
                {
                    staged = null;
                    return false;
                }
                staged.Items.Add(itemVal);
            }
        }

        return true;
    }

    private static object? MaterializePendingValue(in PendingValue pv, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options) => pv.Kind switch
    {
        PendingValueKind.Direct => pv.DirectValue,
        PendingValueKind.PendingObject => MaterializePendingObject(pv.Child!, utf8Xml, options),
        PendingValueKind.NestedCollection => MaterializeNestedCollection(pv.Shape!, pv.ChildItems!, utf8Xml, options),
        PendingValueKind.PendingDictionary => MaterializePendingDictionary(pv.ChildDictionary!, utf8Xml, options),
        PendingValueKind.PendingArrayItemCollection => MaterializePendingArrayItemCollection(pv.ArrayItemCollection!, utf8Xml, options),
        PendingValueKind.LeafConverter => ExecuteLeafConverterRead(
            pv.Prop!, utf8Xml, pv.SliceStart, pv.SliceLength, pv.AncestorNamespaces, pv.ElementDepth, options),
        _ => null,
    };

    private static object MaterializePendingArrayItemCollection(
        PendingArrayItemCollection pending, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options)
    {
        CollectionShape shape = pending.Shape;
        object builder = shape.Create!();
        List<PendingValue> items = pending.Items;
        for (int i = 0; i < items.Count; i++)
        {
            PendingValue item = items[i];
            AddToCollectionBuilder(shape, builder, MaterializePendingValue(in item, utf8Xml, options));
        }
        return CompleteCollectionBuilder(shape, builder);
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Execution (Choices & ArrayItemRules)
    // -------------------------------------------------------------------------

    private static object? ReadValuePropFromCoreReader(
        FastReadProp valueProp, bool allowNil, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        if (currentDepth >= maxDepth)
            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

        if (CoreXmlFastHelper.IsNilElement(reader))
        {
            if (!allowNil)
                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, valueProp.MemberType);
            if (valueProp.ChildPlan?.UnionTable is not null)
                return ReadNilUnionFromCoreReader(valueProp.ChildPlan, valueProp.MemberType, reader, options);
            if (valueProp.MemberType.IsValueType && !valueProp.IsNullableValueType)
                CoreXmlFastHelper.ThrowNullCannotRepresent(reader, valueProp.MemberType);
            ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
            CoreXmlFastHelper.ConsumeNilElement(reader);
            return null;
        }

        return ReadMatchedElementFromCoreReader(valueProp, reader, currentDepth, maxDepth, options);
    }

    private static void ReadChoiceElementFromCoreReader(
        FastReadProp p, object instance, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        FastReadChoiceBranch branch = p.ChoiceBranch!;
        object? val = ReadValuePropFromCoreReader(branch.ValueProp, branch.IsNullable, reader, currentDepth, maxDepth, options);
        if (val is null && options.RespectNullableAnnotations && !p.IsSetNullable)
            CoreXmlFastHelper.ThrowError(reader, $"Member '{p.Name}' does not allow a null input.");
        p.Setter!(instance, val);
        if (branch.Identifier is { Set: not null } idInfo)
            idInfo.Set(instance, branch.IdentifierValue!);
    }

    private static object? ReadChoiceCollectionItemFromCoreReader(
        FastReadProp p, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        FastReadChoiceBranch branch = p.ChoiceBranch!;
        return ReadValuePropFromCoreReader(branch.ValueProp, branch.IsNullable, reader, currentDepth, maxDepth, options);
    }

    private static object ReadArrayItemLevelFromCoreReader(
        FastReadArrayItemLevel level, CoreXmlReader reader, int currentDepth, int maxDepth, XmlSerializerOptions options)
    {
        CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);
        CollectionShape shape = level.Shape;
        object builder = shape.Create!();
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty)
        {
            while (reader.NodeType != CoreXmlNodeType.EndElement)
            {
                if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");

                if (reader.NodeType == CoreXmlNodeType.Element)
                {
                    if (level.HasRules)
                    {
                        FastReadArrayItemBranch? branch = level.MatchOrdinal(reader.LocalName, reader.NamespaceURI);
                        if (branch is null)
                        {
                            XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                            continue;
                        }
                        if (currentDepth + 1 >= maxDepth)
                            XmlSerializer.ThrowDepthExceeded(reader, maxDepth);

                        object? item;
                        if (branch.NestedLevel is { } nestedLevel)
                        {
                            if (CoreXmlFastHelper.IsNilElement(reader))
                            {
                                if (!branch.IsNullableRule || branch.TargetItemType.IsValueType)
                                    CoreXmlFastHelper.ThrowNullCannotRepresent(reader, branch.TargetItemType);
                                ValidateCoreReaderNilDiscriminator(reader, options, isPolymorphicRoot: false);
                                CoreXmlFastHelper.ConsumeNilElement(reader);
                                item = null;
                            }
                            else
                            {
                                item = ReadArrayItemLevelFromCoreReader(nestedLevel, reader, currentDepth + 1, maxDepth, options);
                            }
                        }
                        else
                        {
                            item = ReadValuePropFromCoreReader(branch.ValueProp!, branch.IsNullableRule, reader, currentDepth + 1, maxDepth, options);
                        }

                        AddToCollectionBuilder(shape, builder, item);
                    }
                    else
                    {
                        if (!string.Equals(reader.LocalName, level.FallbackItemName, StringComparison.Ordinal) ||
                            !string.Equals(reader.NamespaceURI, level.FallbackItemNamespace, StringComparison.Ordinal))
                        {
                            XmlSerializer.SkipBounded(reader, currentDepth + 1, maxDepth);
                            continue;
                        }
                        object? item = ReadValuePropFromCoreReader(level.FallbackValueProp!, allowNil: true, reader, currentDepth + 1, maxDepth, options);
                        AddToCollectionBuilder(shape, builder, item);
                    }
                    continue;
                }

                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
                {
                    if (!CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value))
                        CoreXmlFastHelper.ThrowError(reader, "Unexpected text in a collection element.");
                }
                if (!reader.Read())
                    CoreXmlFastHelper.ThrowError(reader, "Unexpected end of XML.");
            }
            reader.ReadEndElement();
        }
        return CompleteCollectionBuilder(shape, builder);
    }

    // -------------------------------------------------------------------------
    // Cycle Propagation & Precompilation for Choices & ArrayItemRules
    // -------------------------------------------------------------------------

    private static bool PropagateArrayItemLevelReadFlags(
        FastReadPlan parent, FastReadArrayItemLevel level, Func<FastReadPlan, FastReadPlan, bool> propagateFn)
    {
        bool changed = false;
        FastReadArrayItemBranch[] typed = level.TypedBranches;
        for (int i = 0; i < typed.Length; i++)
            changed |= PropagateArrayItemBranchReadFlags(parent, typed[i], propagateFn);
        if (level.DefaultBranch is { } def)
            changed |= PropagateArrayItemBranchReadFlags(parent, def, propagateFn);
        if (level.FallbackValueProp is { } fb)
            changed |= PropagatePropReadFlags(parent, fb, propagateFn);
        return changed;
    }

    private static bool PropagateArrayItemBranchReadFlags(
        FastReadPlan parent, FastReadArrayItemBranch branch, Func<FastReadPlan, FastReadPlan, bool> propagateFn)
    {
        if (branch.NestedLevel is { } nested)
            return PropagateArrayItemLevelReadFlags(parent, nested, propagateFn);
        return branch.ValueProp is { } vp && PropagatePropReadFlags(parent, vp, propagateFn);
    }

    private static bool PropagatePropReadFlags(
        FastReadPlan parent, FastReadProp prop, Func<FastReadPlan, FastReadPlan, bool> propagateFn)
    {
        bool changed = false;
        if (prop.ChildPlan is { } cp)
            changed |= propagateFn(parent, cp);
        if (prop.ArrayItemLevel is { } level)
            changed |= PropagateArrayItemLevelReadFlags(parent, level, propagateFn);
        for (FastReadProp? cur = prop.ValueProp; cur is not null; cur = cur.ValueProp)
        {
            if (cur.ChildPlan is { } vcp)
                changed |= propagateFn(parent, vcp);
            if (cur.ArrayItemLevel is { } vl)
                changed |= PropagateArrayItemLevelReadFlags(parent, vl, propagateFn);
        }
        return changed;
    }

    private static void PrecompileArrayItemLevelChildReadPlans(FastReadArrayItemLevel level)
    {
        FastReadArrayItemBranch[] typed = level.TypedBranches;
        for (int i = 0; i < typed.Length; i++)
        {
            if (typed[i].NestedLevel is { } nl)
                PrecompileArrayItemLevelChildReadPlans(nl);
            else if (typed[i].ValueProp?.ChildPlan is { } cp)
                PrecompileChildReadPlanTree(cp);
        }
        if (level.DefaultBranch is { } def)
        {
            if (def.NestedLevel is { } nl)
                PrecompileArrayItemLevelChildReadPlans(nl);
            else if (def.ValueProp?.ChildPlan is { } cp)
                PrecompileChildReadPlanTree(cp);
        }
        if (level.FallbackValueProp?.ChildPlan is { } fcp)
            PrecompileChildReadPlanTree(fcp);
    }
}
