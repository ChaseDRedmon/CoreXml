using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool IsByteArray(ITypeSymbol type) =>
        type is IArrayTypeSymbol array && array.IsSZArray && array.ElementType.SpecialType == SpecialType.System_Byte;

    private static bool CanEmitFastBase64Write(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastBase64Write", static asm =>
        {
            var buffer = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer");
            if (buffer is not INamedTypeSymbol bufferType) return false;
            return bufferType.GetMembers("WriteBase64").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol span &&
                string.Equals(span.OriginalDefinition.ToDisplayString(), "System.ReadOnlySpan<T>", StringComparison.Ordinal) &&
                span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        });

    private static List<INamedTypeSymbol> ComputeWriteSupportedModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextInferClosed = false,
        bool contextPreserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        INamedTypeSymbol? contextType = null,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null) =>
        ComputeWriteSupportedModels(coreAssembly, module, models, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans, out _);

    private static List<INamedTypeSymbol> ComputeWriteSupportedModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextInferClosed,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans,
        out HashSet<INamedTypeSymbol> cyclicWriteModels)
    {
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        bool fastBase64 = CanEmitFastBase64Write(coreAssembly);
        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            var reason = IsWriteLocallySupportedModel(coreAssembly, module, modelSet, model, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans);
            if (reason is null)
                supported.Add(model);
        }

        void PruneUnreferenced()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var model in supported.ToArray())
                {
                    if (!AreAllWriteReferencedModelsEligible(coreAssembly, module, model, supported, extendedWriteScalars, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans))
                    {
                        supported.Remove(model);
                        changed = true;
                    }
                }
            }
        }

        PruneUnreferenced();
        cyclicWriteModels = FilterCyclesAndComputeCyclicWriteModels(coreAssembly, module, supported, polyPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, unionPlans);

        var depthMemo = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        const int DefaultMaxDepth = 64;
        bool depthPruned = false;
        foreach (var model in supported.ToArray())
        {
            if (cyclicWriteModels.Contains(model))
                continue;
            if (ComputeStaticMaxWriteDepth(coreAssembly, module, model, supported, depthMemo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans) > DefaultMaxDepth)
            {
                supported.Remove(model);
                depthPruned = true;
            }
        }
        if (depthPruned)
        {
            PruneUnreferenced();
            cyclicWriteModels.IntersectWith(supported);
        }
        return models.Where(m => supported.Contains(m)).ToList();
    }

    private static bool AreAllWriteReferencedModelsEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> supported,
        bool extendedWriteScalars,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
        {
            for (int ci = 0; ci < up.Cases.Length; ci++)
            {
                var uLeaves = new List<ITypeSymbol>(1);
                CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                for (int li = 0; li < uLeaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawChildNamed)
                    {
                        INamedTypeSymbol childNamed = NormalizeTupleNamedType(rawChildNamed);
                        if (IsFastEligibleModelKind(coreAssembly, module, childNamed) &&
                            !IsWriteSupportedScalarOrEnum(coreAssembly, childNamed, extendedWriteScalars, contextType) &&
                            !supported.Contains(childNamed))
                        {
                            return false;
                        }
                    }
                }
            }
            return true;
        }
        if (polyPlans is not null && polyPlans.TryGetValue(model, out var pp))
        {
            for (int i = 0; i < pp.DerivedEntries.Length; i++)
            {
                if (!supported.Contains(pp.DerivedEntries[i].DerivedType))
                    return false;
            }
        }
        if (IsAbstractOrInterface(model))
            return true;
        if (GetTextMember(coreAssembly, model) is not null)
            return true;
        foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                continue;
            var leaves = new List<ITypeSymbol>(1);
            CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
            for (int li = 0; li < leaves.Count; li++)
            {
                var childType = UnwrapNullable(coreAssembly, leaves[li]);
                if (childType is INamedTypeSymbol rawChildNamed)
                {
                    INamedTypeSymbol childNamed = NormalizeTupleNamedType(rawChildNamed);
                    if (IsFastEligibleModelKind(coreAssembly, module, childNamed) &&
                        !IsWriteSupportedScalarOrEnum(coreAssembly, childNamed, extendedWriteScalars, contextType) &&
                        !supported.Contains(childNamed))
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithNonNullableImmutableArray(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        bool contextPreserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var result = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in writeModels)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode != GenIgnoreWriteMode.Inherit || elem.IsLeafConverter)
                    continue;
                if (!IsNullableValueType(elem.Type) &&
                    TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out _) &&
                    colKind == FastCollectionKind.ImmutableArray)
                {
                    result.Add(m);
                    break;
                }
                if (!IsNullableValueType(elem.Type) &&
                    !elem.HasDefaultValue &&
                    elem.Type is INamedTypeSymbol structElem &&
                    structElem.TypeKind == TypeKind.Struct &&
                    writeSet.Contains(NormalizeTupleNamedType(structElem)))
                {
                    result.Add(m);
                    break;
                }
                if (elem.IsChoice && elem.ChoicePlan is { IsCollection: false } &&
                    !elem.Type.IsReferenceType && !IsNullableValueType(elem.Type) &&
                    !elem.HasDefaultValue &&
                    (elem.Type is not INamedTypeSymbol chValNamed || !CanEmitNonDefaultCondition(chValNamed)))
                {
                    result.Add(m);
                    break;
                }
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in writeModels)
            {
                if (result.Contains(m)) continue;
                if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                {
                    bool matchedUnion = false;
                    for (int ci = 0; ci < up.Cases.Length && !matchedUnion; ci++)
                    {
                        var uLeaves = new List<ITypeSymbol>(1);
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                        for (int li = 0; li < uLeaves.Count; li++)
                        {
                            if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawChildModel)
                            {
                                var childModel = NormalizeTupleNamedType(rawChildModel);
                                if (writeSet.Contains(childModel) && result.Contains(childModel))
                                {
                                    result.Add(m);
                                    changed = true;
                                    matchedUnion = true;
                                    break;
                                }
                            }
                        }
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                {
                    bool matchedPoly = false;
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (writeSet.Contains(dm) && result.Contains(dm))
                        {
                            result.Add(m);
                            changed = true;
                            matchedPoly = true;
                            break;
                        }
                    }
                    if (matchedPoly) continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                        continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                    bool matched = false;
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                        if (child is INamedTypeSymbol rawChildModel)
                        {
                            INamedTypeSymbol childModel = NormalizeTupleNamedType(rawChildModel);
                            if (writeSet.Contains(childModel) && result.Contains(childModel))
                            {
                                result.Add(m);
                                changed = true;
                                matched = true;
                                break;
                            }
                        }
                    }
                    if (matched) break;
                }
            }
        }
        return result;
    }

    private static int ComputeStaticTypeWriteDepth(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        HashSet<INamedTypeSymbol> supported,
        Dictionary<INamedTypeSymbol, int> memo,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        int nestingDepth = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (nestingDepth > MaxNestedFastDictionaryValueDepth + 2)
            return 65;
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var dictValType))
            return 2 + ComputeStaticTypeWriteDepth(coreAssembly, module, dictValType, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, nestingDepth + 1, polyPlans, unionPlans);
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            return 1 + ComputeStaticTypeWriteDepth(coreAssembly, module, itemType, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, nestingDepth + 1, polyPlans, unionPlans);
        var unwrapped = UnwrapNullable(coreAssembly, type);
        if (IsByteArray(unwrapped))
            return 1;
        if (unwrapped is INamedTypeSymbol nested)
        {
            nested = NormalizeTupleNamedType(nested);
            if (IsFastEligibleModelKind(coreAssembly, module, nested) && supported.Contains(nested))
                return ComputeStaticMaxWriteDepth(coreAssembly, module, nested, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans);
        }
        return 1;
    }

    private static int ComputeStaticMaxWriteDepth(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> supported,
        Dictionary<INamedTypeSymbol, int> memo,
        bool contextPreserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (memo.TryGetValue(model, out int cached))
            return cached;

        memo[model] = 65; // Guard against unexpected cycles.
        if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
        {
            int maxU = 1;
            for (int ci = 0; ci < up.Cases.Length; ci++)
            {
                int cd = ComputeStaticTypeWriteDepth(coreAssembly, module, up.Cases[ci].NonNullCaseType, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
                int total = up.Representation == 0 ? 1 + cd : cd;
                if (total > maxU) maxU = total;
            }
            memo[model] = maxU;
            return maxU;
        }
        int maxChildDepth = 0;
        if (!IsAbstractOrInterface(model))
        {
            foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    continue;

                int propDepth = 1;
                if (elem.IsLeafConverter)
                {
                    propDepth = 1;
                }
                else if (elem.ChoicePlan is { } cp)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        int bd = ComputeStaticTypeWriteDepth(coreAssembly, module, cp.Branches[bi].BranchType, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
                        if (bd > propDepth) propDepth = bd;
                    }
                }
                else if (elem.HasComplexArrayRules)
                {
                    int maxRuleDepth = 1;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                    int maxLevel = 0;
                    for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                        if (elem.ArrayItemRules[ri].NestingLevel > maxLevel) maxLevel = elem.ArrayItemRules[ri].NestingLevel;
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        int ld = ComputeStaticTypeWriteDepth(coreAssembly, module, leaves[li], supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
                        if (ld > maxRuleDepth) maxRuleDepth = ld;
                    }
                    propDepth = 1 + maxLevel + maxRuleDepth;
                }
                else if (TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var itemType))
                {
                    int itemDepth = ComputeStaticTypeWriteDepth(coreAssembly, module, itemType, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
                    propDepth = elem.IsUnwrapped ? itemDepth : 1 + itemDepth;
                }
                else
                {
                    propDepth = ComputeStaticTypeWriteDepth(coreAssembly, module, elem.Type, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
                }

                if (propDepth > maxChildDepth)
                    maxChildDepth = propDepth;
            }
        }

        int totalDepth = 1 + maxChildDepth;
        if (polyPlans is not null && polyPlans.TryGetValue(model, out var pp))
        {
            for (int i = 0; i < pp.DerivedEntries.Length; i++)
            {
                var dm = pp.DerivedEntries[i].DerivedType;
                if (supported.Contains(dm))
                {
                    int dDepth = ComputeStaticMaxWriteDepth(coreAssembly, module, dm, supported, memo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans);
                    if (dDepth > totalDepth)
                        totalDepth = dDepth;
                }
            }
        }
        memo[model] = totalDepth;
        return totalDepth;
    }

    private static string? IsWriteLocallySupportedModel(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model,
        bool extendedWriteScalars,
        bool fastBase64,
        bool contextInferClosed = false,
        bool contextPreserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        INamedTypeSymbol? contextType = null,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (IsCSharpUnion(module, model))
        {
            if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
                return IsUnionWriteLocallySupported(coreAssembly, module, modelSet, model, up, extendedWriteScalars, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans);
            return "model is a C# union without extracted plan";
        }
        PolymorphicPlan? polyPlan = null;
        bool isPoly = polyPlans is not null && polyPlans.TryGetValue(model, out polyPlan);
        if (isPoly)
        {
            if (!CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastWrite)
                return "polymorphic fast write unsupported on this CoreXml";
            for (int i = 0; i < polyPlan!.DerivedEntries.Length; i++)
            {
                var de = polyPlan.DerivedEntries[i];
                if (!modelSet.Contains(de.DerivedType) || !XmlNameCharacters.IsNCName(de.Token) ||
                    IsUnsupportedFastNamespace(GetRootNamespace(coreAssembly, de.DerivedType)))
                    return "polymorphic derived entry is ineligible";
            }
            if (IsAbstractOrInterface(model))
                return IsPolymorphicBaseShellEligible(coreAssembly, module, model, contextType)
                    ? null
                    : "polymorphic base shell is ineligible";
        }
        else if (IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed))
        {
            return "model is polymorphic";
        }
        if (HasUnsupportedIncludedMembersForFastPath(coreAssembly, model, isRead: false)) return "model has unsupported XmlIncludeMember";
        if (HasAnyP7FFeature(coreAssembly, module, model, contextPropertyNamingPolicy,
            allowExtendedNumerics: CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastWriteScalars,
            allowFastNamingAndIgnore: true,
            allowLeafConverters: CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge,
            allowFastDefaultValues: true,
            allowChoices: CoreAssemblyCache.Get(coreAssembly).CanEmitChoiceFastWrite,
            allowComplexArrayRules: CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastWrite)) return "model uses P7F naming/ignore/converter/extension/numeric contracts";
        if (!IsFastEligibleModelKind(coreAssembly, module, model) || model.IsAbstract || model.TypeKind == TypeKind.Interface ||
            IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType) ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return "model is not an accessible non-abstract concrete class or supported struct";
        var rootNs = GetRootNamespace(coreAssembly, model);
        if (IsUnsupportedFastNamespace(rootNs))
            return "model has an unsupported root namespace";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        if (IsGenericValueTupleMetadataName(model))
        {
            foreach (var vtField in GetValueTupleFields(model))
            {
                if (IsWriteLocallySupportedType(coreAssembly, module, modelSet, vtField.Type, extendedWriteScalars, fastBase64, contextType) is not null)
                    return $"field '{vtField.Name}' type is unsupported";
            }
            return null;
        }
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var mappedFields = GetFastFieldsForModel(coreAssembly, model);
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (ReadableProperties(coreAssembly, model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
                mappedFields.Any(f => GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) != 1))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.GetMethod is null) return $"property '{textMember.Name}' has no getter";
            if (IsShadowedByDerivedMember(model, textMember) && !IsAccessibleTypeTree(textMember.ContainingType, contextType))
                return $"property '{textMember.Name}' declaring type is not accessible";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            int? textEffCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, textMember, isText: true, IsEffectivelyRequired(coreAssembly, module, model, textMember, contextPreserveInitOnly), typeIgnore);
            if (textEffCond is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, textMember, "Text") is { } textArrayItemError) return textArrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, textMember, "Text") is { } textUnwrappedError) return textUnwrappedError;
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            bool textIsByteArray = fastBase64 && tt is IArrayTypeSymbol textArr && IsByteArray(textArr);
            if (!textIsByteArray && !(tt is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars, contextType)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue;
            if (string.Equals(kind, "Text", StringComparison.Ordinal)) continue;
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !string.Equals(kind, "Attribute", StringComparison.Ordinal)) return $"property '{p.Name}' is not an element or attribute member";
            if (string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnsupportedFastNamespace(GetNamespace(coreAssembly, p)))
                return $"property '{p.Name}' has an unsupported namespace";
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal) && GetNamespace(coreAssembly, p).Length != 0 && !IsXmlLanguage(coreAssembly, model, p, contextPropertyNamingPolicy)) return $"property '{p.Name}' has a namespace";
            if (p.GetMethod is null) return $"property '{p.Name}' has no getter";
            if (IsShadowedByDerivedMember(model, p) && !IsAccessibleTypeTree(p.ContainingType, contextType))
                return $"property '{p.Name}' declaring type is not accessible";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            bool isRequired = IsEffectivelyRequired(coreAssembly, module, model, p, contextPreserveInitOnly);
            int? effCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, p, isText: false, isRequired, typeIgnore);
            if (!CanGenerateIgnoreCondition(effCond)) return $"property '{p.Name}' has an ignore condition";
            var writeMode = ComputeGenIgnoreWriteMode(isRequired, effCond);
            if (writeMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            if (string.Equals(kind, "Element", StringComparison.Ordinal))
            {
                var fm = BuildFastPropertyMember(coreAssembly, module, model, p, kind, typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy);
                if (fm.IsChoice)
                {
                    if (IsChoiceWriteLocallySupported(coreAssembly, module, modelSet, model, fm, extendedWriteScalars, fastBase64, contextType) is { } chErr)
                        return $"property '{p.Name}': {chErr}";
                    continue;
                }
                if (fm.HasComplexArrayRules)
                {
                    if (IsComplexArrayWriteLocallySupported(coreAssembly, module, modelSet, fm, extendedWriteScalars, fastBase64, contextType) is { } arrErr)
                        return $"property '{p.Name}': {arrErr}";
                    continue;
                }
            }
            if (GetArrayItemError(coreAssembly, module, p, kind) is { } arrayItemError) return arrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, p, kind) is { } unwrappedError) return unwrappedError;
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars, contextType)))
                    return $"property '{p.Name}' type is unsupported: attribute members must be scalars";
                continue;
            }
            if (CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge &&
                !IsUnwrappedElement(coreAssembly, p) &&
                !GetArrayItem(coreAssembly, p, out _, out _) &&
                IsEligibleFastLeafConverterMember(coreAssembly, p, p.Type))
            {
                if (!IsAccessibleTypeTree(p.Type, contextType))
                    return $"property '{p.Name}' leaf converter type is not accessible";
                continue;
            }
            if (writeMode == GenIgnoreWriteMode.WhenWritingDefault &&
                !IsNullableValueType(p.Type) &&
                TryClassifyFastCollection(coreAssembly, module, p.Type, out var pColKind, out _) &&
                pColKind == FastCollectionKind.ImmutableArray)
                return $"property '{p.Name}' has WhenWritingDefault on non-nullable ImmutableArray";
            if (writeMode == GenIgnoreWriteMode.WhenWritingDefault &&
                !IsNullableValueType(p.Type) &&
                p.Type is INamedTypeSymbol pStruct && pStruct.TypeKind == TypeKind.Struct &&
                modelSet.Contains(NormalizeTupleNamedType(pStruct)))
                return $"property '{p.Name}' has WhenWritingDefault on non-nullable struct";
            if (IsWriteLocallySupportedType(coreAssembly, module, modelSet, p.Type, extendedWriteScalars, fastBase64, contextType) is not null) return $"property '{p.Name}' type is unsupported";
        }
        foreach (var f in mappedFields)
        {
            int? fCond = GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _);
            if (fCond == 1) continue;
            if (!CanGenerateIgnoreCondition(fCond)) return $"field '{f.Name}' has an ignore condition";
            if (fCond == 3 && !f.Type.IsReferenceType && !IsNullableValueType(f.Type))
                return $"field '{f.Name}' does not support WhenWritingNull on a non-nullable value type";
            string fNs = IsExplicitlyIncludedField(coreAssembly, f) ? IncludedFieldNamespace(coreAssembly, f) : FieldNamespace(coreAssembly, f);
            if (IsUnsupportedFastNamespace(fNs))
                return $"field '{f.Name}' has an unsupported namespace";
            if (f.DeclaredAccessibility != Accessibility.Public)
                return $"field '{f.Name}' is not a public field";
            if (IsShadowedByDerivedField(model, f) && !IsAccessibleTypeTree(f.ContainingType, contextType))
                return $"field '{f.Name}' declaring type is not accessible";
            if (IsObsolete(f)) return $"field '{f.Name}' is obsolete";
            var fWriteMode = ComputeGenIgnoreWriteMode(isRequired: false, fCond);
            if (fWriteMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            {
                var ffm = BuildFastFieldMember(coreAssembly, module, model, f, typeIgnore, contextPropertyNamingPolicy, isIncluded: IsExplicitlyIncludedField(coreAssembly, f));
                if (ffm.IsChoice)
                {
                    if (IsChoiceWriteLocallySupported(coreAssembly, module, modelSet, model, ffm, extendedWriteScalars, fastBase64, contextType) is { } fChErr)
                        return $"field '{f.Name}': {fChErr}";
                    continue;
                }
                if (ffm.HasComplexArrayRules)
                {
                    if (IsComplexArrayWriteLocallySupported(coreAssembly, module, modelSet, ffm, extendedWriteScalars, fastBase64, contextType) is { } fArrErr)
                        return $"field '{f.Name}': {fArrErr}";
                    continue;
                }
            }
            if (GetFieldArrayItem(coreAssembly, f, out var fItemName, out var fItemNs))
            {
                if (!CanEmitCollectionItemMetadata(coreAssembly))
                    return $"field '{f.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
                if (!TryClassifyFastCollection(coreAssembly, module, f.Type, out _, out _))
                    return $"field '{f.Name}' has XmlArrayItem on a non-collection field";
                if (fItemName is not null && !XmlNameCharacters.IsNCName(fItemName))
                    return $"field '{f.Name}' has an invalid XmlArrayItem ElementName";
                if (fItemNs is not null && IsUnsupportedFastNamespace(fItemNs))
                    return $"field '{f.Name}' has an unsupported XmlArrayItem Namespace";
            }
            if (CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge &&
                !GetFieldArrayItem(coreAssembly, f, out _, out _) &&
                IsEligibleFastLeafConverterMember(coreAssembly, f, f.Type))
            {
                if (!IsAccessibleTypeTree(f.Type, contextType))
                    return $"field '{f.Name}' leaf converter type is not accessible";
                continue;
            }
            if (fWriteMode == GenIgnoreWriteMode.WhenWritingDefault &&
                !IsNullableValueType(f.Type) &&
                TryClassifyFastCollection(coreAssembly, module, f.Type, out var fColKind, out _) &&
                fColKind == FastCollectionKind.ImmutableArray)
                return $"field '{f.Name}' has WhenWritingDefault on non-nullable ImmutableArray";
            if (fWriteMode == GenIgnoreWriteMode.WhenWritingDefault &&
                !IsNullableValueType(f.Type) &&
                f.Type is INamedTypeSymbol fStruct && fStruct.TypeKind == TypeKind.Struct &&
                modelSet.Contains(NormalizeTupleNamedType(fStruct)))
                return $"field '{f.Name}' has WhenWritingDefault on non-nullable struct";
            if (IsWriteLocallySupportedType(coreAssembly, module, modelSet, f.Type, extendedWriteScalars, fastBase64, contextType) is not null)
                return $"field '{f.Name}' type is unsupported";
        }
        return null;
    }

    private static string? IsWriteLocallySupportedType(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol type,
        bool extendedWriteScalars,
        bool fastBase64,
        INamedTypeSymbol? contextType = null)
    {
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            return IsWriteLocallySupportedCollectionItem(coreAssembly, module, modelSet, itemType, extendedWriteScalars, fastBase64, contextType);
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var dictValType))
            return IsWriteLocallySupportedDictionaryValue(coreAssembly, module, modelSet, dictValType, extendedWriteScalars, fastBase64, nestingDepth: 0, contextType);
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (IsByteArray(array))
                return fastBase64 ? null : "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return "array type '" + type.ToDisplayString() + "' is not a supported one-dimensional SZ array";
        }
        if (type is INamedTypeSymbol named)
        {
            named = NormalizeTupleNamedType(named);
            if (IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "type '" + type.ToDisplayString() + "' is not a supported scalar, collection, or registered model";
    }

    private static string? IsWriteLocallySupportedCollectionItem(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol itemType,
        bool extendedWriteScalars,
        bool fastBase64,
        INamedTypeSymbol? contextType = null)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            return fastBase64 ? null : "byte[] collection item is not supported without WriteBase64";
        if (unwrapped is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "collection item type '" + itemType.ToDisplayString() + "' is not a supported scalar or registered model";
    }

    private static string? IsWriteLocallySupportedDictionaryValue(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol valueType,
        bool extendedWriteScalars,
        bool fastBase64,
        int nestingDepth,
        INamedTypeSymbol? contextType = null)
    {
        if (nestingDepth > MaxNestedFastDictionaryValueDepth)
            return "dictionary value nesting exceeds fast-path depth limit";
        if (TryClassifyFastCollection(coreAssembly, module, valueType, out _, out var colItem))
            return IsWriteLocallySupportedCollectionItem(coreAssembly, module, modelSet, colItem, extendedWriteScalars, fastBase64, contextType);
        if (TryClassifyFastDictionary(coreAssembly, module, valueType, out _, out var innerVal))
            return IsWriteLocallySupportedDictionaryValue(coreAssembly, module, modelSet, innerVal, extendedWriteScalars, fastBase64, nestingDepth + 1, contextType);
        var unwrapped = UnwrapNullable(coreAssembly, valueType);
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            return fastBase64 ? null : "byte[] dictionary value is not supported without WriteBase64";
        if (unwrapped is INamedTypeSymbol named)
        {
            named = NormalizeTupleNamedType(named);
            if (IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "dictionary value type '" + valueType.ToDisplayString() + "' is not supported by fast write";
    }

    private static void EmitRootOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr, bool hasQNameAttrs = false, string vVar = "__v")
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            string valArg = StructWriteParamMod(coreAssembly, m) + vVar;
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (hasQNameAttrs)
                b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, ").Append(valArg).Append(", ").Append(Literal(rootNs)).Append(", ").Append(ignoreDefaultExpr).Append(", ref __qScope, ref __qSyn);");
            else
                b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, ").Append(valArg).Append(", ").Append(ignoreDefaultExpr).Append(");");
            b.AppendLine();
            if (nsSuffix.Length != 0)
            {
                b.Append("sb.Write(").Append(Utf8BytesExpr(nsSuffix + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
            }
            else
            {
                b.Append("sb.WriteByte((byte)'>');");
                b.AppendLine();
            }
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + nsSuffix + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitRootCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals)
    {
        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + GetFastRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
        b.AppendLine();
    }

    private static void EmitRootSelfCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr, bool hasQNameAttrs = false, string vVar = "__v")
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            string valArg = StructWriteParamMod(coreAssembly, m) + vVar;
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (hasQNameAttrs)
                b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, ").Append(valArg).Append(", ").Append(Literal(rootNs)).Append(", ").Append(ignoreDefaultExpr).Append(", ref __qScope, ref __qSyn);");
            else
                b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, ").Append(valArg).Append(", ").Append(ignoreDefaultExpr).Append(");");
            b.AppendLine();
            b.Append("sb.Write(").Append(Utf8BytesExpr(nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitNestedElementOpen(StringBuilder b, string xmlName, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol nested, string sourceExpr, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string? childNs, string indent, bool supportsUtf8Literals, bool callerInQNameScope, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, string scopeVar = "__qScope", string synVar = "__qSyn")
    {
        b.Append(indent).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
        b.AppendLine();
        if (HasAttributeProperties(coreAssembly, nested))
        {
            string argExpr = StructWriteParamMod(coreAssembly, nested) + sourceExpr;
            if (HasQNameAttribute(coreAssembly, module, nested, contextPreserveInitOnly, contextPropertyNamingPolicy))
                b.Append(indent).Append("AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(argExpr).Append(", ").Append(Literal(childNs ?? "")).Append(", ignoreDefault, ref ").Append(scopeVar).Append(", ref ").Append(synVar).Append(");");
            else
                b.Append(indent).Append("AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(argExpr).Append(", ignoreDefault);");
            b.AppendLine();
        }
        if (nsModels.Contains(model))
        {
            b.Append(indent).Append("if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitIdentityGuard(StringBuilder b, string sourceExpr, INamedTypeSymbol model, string localName = "__ident")
    {
        if (model.TypeKind == TypeKind.Struct) return;
        var full = FormatTypeNoTupleNames(model);
        b.Append("global::System.Object? ").Append(localName).Append(" = ").Append(sourceExpr).Append(';');
        b.AppendLine();
        b.Append("if (").Append(localName).Append(" is not null && ").Append(localName).Append(".GetType() != typeof(").Append(full).Append(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        b.AppendLine();
    }

    private static void EmitQNameWriteScopeHelpers(StringBuilder b, bool supportsUtf8Literals)
    {
        string xmlnsPfx = Utf8BytesExpr(" xmlns:", supportsUtf8Literals);
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        b.AppendLine("private struct __QNameScope {");
        b.AppendLine("    public readonly global::CoreXml.Xml10Edition Edition;");
        b.AppendLine("    private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
        b.AppendLine("    public __QNameScope(global::CoreXml.Xml10Edition edition) { Edition = edition; _syn = null; }");
        b.AppendLine("    public readonly int Count => _syn?.Count ?? 0;");
        b.AppendLine("    public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
        b.AppendLine("    public readonly string? TryLookup(string ns, string defaultNs) {");
        b.AppendLine("        if (ns.Length == 0) return string.Empty;");
        b.AppendLine("        if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--)");
        b.AppendLine("                if (string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) return s[i].Key;");
        b.AppendLine("        }");
        b.AppendLine("        return defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null;");
        b.AppendLine("    }");
        b.AppendLine("    public readonly string Alloc(ref int idx) {");
        b.AppendLine("        while (true) {");
        b.AppendLine("            idx = checked(idx + 1);");
        b.AppendLine("            string cand = \"q\" + idx.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
        b.AppendLine("            bool taken = false;");
        b.AppendLine("            if (_syn is { Count: > 0 } s) {");
        b.AppendLine("                for (int i = s.Count - 1; i >= 0; i--)");
        b.AppendLine("                    if (string.Equals(s[i].Key, cand, global::System.StringComparison.Ordinal)) { taken = true; break; }");
        b.AppendLine("            }");
        b.AppendLine("            if (!taken) return cand;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("    public void Push(string pfx, string ns) => (_syn ??= new()).Add(new(pfx, ns));");
        b.AppendLine("}");
        b.AppendLine("private static void __ValidateQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition) {");
        b.AppendLine("    if (localName.Length == 0) throw new global::System.ArgumentException(\"A qualified name with a non-empty namespace must have a non-empty local name.\", \"localName\");");
        b.AppendLine("    if (!global::CoreXml.XmlName.IsValidNCName(localName, edition)) throw new global::System.ArgumentException(\"'\" + localName + \"' is not a valid XML NCName.\", \"localName\");");
        b.AppendLine("    if (string.Equals(ns, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) throw new global::System.ArgumentException(\"The reserved xmlns namespace URI cannot qualify an XML qualified name.\", \"ns\");");
        b.AppendLine("    for (int __i = 0; __i < ns.Length; __i++) {");
        b.AppendLine("        char __c = ns[__i];");
        b.AppendLine("        if (char.IsHighSurrogate(__c)) {");
        b.AppendLine("            if (__i + 1 >= ns.Length || !char.IsLowSurrogate(ns[++__i]))");
        b.AppendLine("                throw new global::System.ArgumentException(\"Namespace URI contains an unpaired surrogate character.\", \"ns\");");
        b.AppendLine("        } else if (char.IsLowSurrogate(__c) || (__c < 0x20 && __c is not ('\\t' or '\\n' or '\\r')) || __c is '\\uFFFE' or '\\uFFFF') {");
        b.AppendLine("            throw new global::System.ArgumentException(\"Namespace URI contains an invalid XML character.\", \"ns\");");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameAttrInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> attrPrefix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { sb.Write(attrPrefix); sb.WriteByte((byte)'\"'); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    if (__pfx is null) {");
        b.AppendLine("        __pfx = scope.Alloc(ref synIdx);");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("        scope.Push(__pfx, ns);");
        b.AppendLine("    }");
        b.AppendLine("    sb.Write(attrPrefix);");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("    sb.WriteByte((byte)'\"');");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameElemInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, global::System.ReadOnlySpan<byte> closeTag, global::System.ReadOnlySpan<byte> emptyTag, string localName, string ns, bool isEmpty, string elemDefaultNs, in __QNameScope scope) {");
        b.AppendLine("    if (isEmpty) { sb.Write(emptyTag); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    string? __synPfx = null;");
        b.AppendLine("    if (__pfx is null) { int __si = 0; __pfx = scope.Alloc(ref __si); __synPfx = __pfx; }");
        b.AppendLine("    sb.Write(openPrefix);");
        b.AppendLine("    if (__synPfx is not null) {");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __synPfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("    }");
        b.AppendLine("    if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
        b.AppendLine("    sb.WriteByte((byte)'>');");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("    sb.Write(closeTag);");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameTextInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nsSuffix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { if (!nsSuffix.IsEmpty) sb.Write(nsSuffix); sb.WriteByte((byte)'>'); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    if (__pfx is null) {");
        b.AppendLine("        __pfx = scope.Alloc(ref synIdx);");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("        scope.Push(__pfx, ns);");
        b.AppendLine("    }");
        b.AppendLine("    if (!nsSuffix.IsEmpty) sb.Write(nsSuffix);");
        b.AppendLine("    sb.WriteByte((byte)'>');");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("}");
    }

    private static void EmitWriteMethod(StringBuilder b, INamedTypeSymbol model, int modelIndex, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, LeafConverterRegistry leafConverters, DictWritePlanTable dictWritePlans, bool supportIndentation, bool supportsUtf8Literals, bool canUsePropItem, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null, ArrayItemPlanTable? arrayItemWritePlans = null)
    {
        var full = FormatTypeNoTupleNames(model);
        var simple = FastMethodName(model);
        string paramMod = StructWriteParamMod(coreAssembly, model);
        var textMember = GetFastTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        bool hasQNameText = textMember is { } qtm && IsQNameSymbol(coreAssembly, qtm.Type);
        if (hasQNameText && textMember is { } qTextMember)
        {
            b.Append("private void Serialize").Append(simple)
                .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramMod).Append(full)
                .AppendLine(" o, global::System.ReadOnlySpan<byte> __nsSuffix, string __elemDefaultNs, ref __QNameScope __qScope, ref int __qSyn) {");
            EmitIdentityGuard(b, "o", model);
            var propAccess = FormatFastMemberAccess(model, qTextMember, "o");
            string nullGetterThrow = !qTextMember.IsGetNullable
                ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{qTextMember.XmlName}' does not allow a null getter result.") + "); "
                : "";
            b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is null) { ").Append(nullGetterThrow)
                .Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(qTextMember.XmlName)).AppendLine("); }");
            b.AppendLine("__WriteQNameTextInScope(ref sb, __nsSuffix, __tx.Name, __tx.Namespace, __tx.IsEmpty, __elemDefaultNs, ref __qScope, ref __qSyn);");
            b.AppendLine("}");
            return;
        }
        bool inQNameScope = qNameScopeModels.Contains(model);
        bool isCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(model);
        bool hasDepth = supportIndentation || isCyclic;
        b.Append("private void Serialize").Append(simple).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramMod).Append(full).Append(" o");
        if (hasDepth) b.Append(", int depth");
        if (nsModels.Contains(model)) b.Append(", string? parentNs");
        b.Append(", bool ignoreNull, bool ignoreDefault");
        if (inQNameScope) b.Append(", ref __QNameScope __qScope");
        b.Append(") {");
        b.AppendLine();
        EmitIdentityGuard(b, "o", model);
        if (isCyclic)
            b.AppendLine("if (depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        bool trackCycle = isCyclic && model.TypeKind == TypeKind.Class && HasNonScalarWriteMembers(coreAssembly, module, model, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (trackCycle)
        {
            b.AppendLine("__qScope.PushCycle(o);");
            b.AppendLine("try {");
        }
        bool hasTextMember = textMember is not null;
        if (!hasTextMember && supportIndentation)
        {
            b.Append("bool __wrote = false;");
            b.AppendLine();
        }
        var elemMembers = hasTextMember
            ? []
            : GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        for (int i = 0; i < elemMembers.Length; i++)
            EmitWriteProperty(b, coreAssembly, module, elemMembers[i], writeModels, nsModels, qNameScopeModels, leafConverters, dictWritePlans, model, modelIndex, i, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans, arrayItemWritePlans);
        if (textMember is { } tm)
            EmitWriteText(b, coreAssembly, model, tm, supportsUtf8Literals, contextType);
        if (!hasTextMember && supportIndentation)
        {
            b.Append("if (Options.WriteIndented && __wrote) AppendLayout(ref sb, depth);");
            b.AppendLine();
        }
        if (trackCycle)
            b.AppendLine("} finally { __qScope.PopCycle(); }");
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitWriteText(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol model, in FastMember member, bool supportsUtf8Literals, INamedTypeSymbol? contextType)
    {
        var propAccess = FormatFastMemberAccess(model, member, "o");
        var t = UnwrapNullable(coreAssembly, member.Type);
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
        string nullGetterThrow = !member.IsGetNullable
            ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{member.XmlName}' does not allow a null getter result.") + "); "
            : "";
        if (!canBeNull)
        {
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, ").Append(propAccess).Append(");");
            else
                EmitWriteScalarValue(b, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
            b.AppendLine();
        }
        else if (IsNullableValueType(member.Type))
        {
            string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, t, "__tx.Value");
            bool emptyEnumCheck = t is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan, contextType) && enumTextPlan is not null && enumTextPlan.CanFormatEmpty;
            string emptyMsg = Literal($"Empty nullable text '{member.XmlName}' would read as null; use an element member.");
            if (member.IsRequired)
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is null) { ").Append(nullGetterThrow)
                    .Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(member.XmlName)).Append("); }");
                b.AppendLine();
                if (emptyCond is not null)
                {
                    b.Append("if (").Append(emptyCond).Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append(");");
                    b.AppendLine();
                }
                if (emptyEnumCheck)
                {
                    b.Append("int __txStart = sb.Length; ");
                    EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    b.Append(" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append(");");
                }
                else
                {
                    EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                }
            }
            else if (emptyEnumCheck)
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) { int __txStart = sb.Length; ");
                EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                b.Append(" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); }");
                if (nullGetterThrow.Length > 0) b.Append(" else { ").Append(nullGetterThrow).Append('}');
            }
            else if (emptyCond is not null)
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) { if (").Append(emptyCond)
                    .Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); ");
                EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                b.Append(" }");
                if (nullGetterThrow.Length > 0) b.Append(" else { ").Append(nullGetterThrow).Append('}');
            }
            else
            {
                b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is not null) { ");
                EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                b.Append(" }");
                if (nullGetterThrow.Length > 0) b.Append(" else { ").Append(nullGetterThrow).Append('}');
            }
            b.AppendLine();
        }
        else
        {
            b.Append("var __tx = ").Append(propAccess).Append("; if (__tx is null) { ").Append(nullGetterThrow)
                .Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(member.XmlName)).Append("); }");
            b.AppendLine();
            if (t is IArrayTypeSymbol textArr && IsByteArray(textArr))
                b.Append("sb.WriteBase64((global::System.ReadOnlySpan<byte>)__tx);");
            else if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, __tx);");
            else
                EmitWriteScalarValue(b, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
            b.AppendLine();
        }
    }

    private static bool HasAttributeProperties(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasAttributeProperties;

    private static bool HasReadableBoolOption(IAssemblySymbol coreAssembly, string propertyName) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("BoolOption:" + propertyName, asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers(propertyName).OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.Type.SpecialType == SpecialType.System_Boolean &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitCollectionItemOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseCollectionPropertyNameAsItemName");

    private static bool CanEmitRespectRequiredConstructorParametersOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "RespectRequiredConstructorParameters");

    private static bool CanEmitXsiTypeDiscriminatorOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseXsiTypeDiscriminator");

    private static bool CanEmitTypeDiscriminatorAttributeOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:TypeDiscriminatorAttribute", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("TypeDiscriminatorAttribute").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitNamespacesOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:Namespaces", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("Namespaces").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitReferenceHandlerOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:ReferenceHandler", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("ReferenceHandler").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitXopResolverOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:XopResolver", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("XopResolver").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool CanEmitXmlVersionOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Option:XmlVersion", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            var property = optionsType.GetMembers("XmlVersion").OfType<IPropertySymbol>().FirstOrDefault();
            return property is not null && !property.IsStatic && !property.IsIndexer &&
                property.DeclaredAccessibility == Accessibility.Public &&
                property.GetMethod is not null && !property.GetMethod.IsStatic &&
                property.GetMethod.DeclaredAccessibility == Accessibility.Public;
        });

    private static bool HasFastCollectionProperty(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models, IEnumerable<ITypeSymbol>? rootEntries = null)
    {
        foreach (var model in models)
        {
            foreach (var p in ReadableProperties(coreAssembly, model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
                    return true;
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
            foreach (var f in MappedFields(coreAssembly, model))
            {
                if (GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1) continue;
                if (TryClassifyFastCollection(coreAssembly, module, f.Type, out _, out _))
                    return true;
            }
        }
        if (rootEntries is not null)
        {
            foreach (var root in rootEntries)
            {
                if (TryClassifyFastCollection(coreAssembly, module, root, out _, out _))
                    return true;
            }
        }
        return false;
    }

    private static bool HasFastXsiTypeSensitiveModel(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models, IEnumerable<ITypeSymbol>? rootEntries = null)
    {
        foreach (var model in models)
        {
            if (HasAttributeProperties(coreAssembly, model))
                return true;
            foreach (var p in ReadableProperties(coreAssembly, model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                if (IsEligibleFastLeafConverterMember(coreAssembly, p, p.Type))
                    return true;
                if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _) ||
                    TryClassifyFastDictionary(coreAssembly, module, p.Type, out _, out _))
                    return true;
                var unwrapped = UnwrapNullable(coreAssembly, p.Type);
                if (unwrapped is INamedTypeSymbol named &&
                    IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(named)) && named.SpecialType != SpecialType.System_String && !IsScalar(coreAssembly, named))
                    return true;
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
            foreach (var f in GetFastFieldsForModel(coreAssembly, model))
            {
                if (!IsGenericValueTupleMetadataName(model) && GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1) continue;
                if (!IsGenericValueTupleMetadataName(model) && IsEligibleFastLeafConverterMember(coreAssembly, f, f.Type))
                    return true;
                if (TryClassifyFastCollection(coreAssembly, module, f.Type, out _, out _) ||
                    TryClassifyFastDictionary(coreAssembly, module, f.Type, out _, out _))
                    return true;
                var unwrapped = UnwrapNullable(coreAssembly, f.Type);
                if (unwrapped is INamedTypeSymbol named &&
                    IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(named)) && named.SpecialType != SpecialType.System_String && !IsScalar(coreAssembly, named))
                    return true;
            }
        }
        if (rootEntries is not null)
        {
            foreach (var root in rootEntries)
            {
                if (TryClassifyFastCollection(coreAssembly, module, root, out _, out _) ||
                    TryClassifyFastDictionary(coreAssembly, module, root, out _, out _))
                    return true;
            }
        }
        return false;
    }

    private static bool CanEmitCollectionItemMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCollectionItemMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithCollectionItem").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
        });

    private static bool GetArrayItem(IAssemblySymbol coreAssembly, IPropertySymbol property, out string? elementName, out string? namespaceUri)
    {
        var pf = PropertyFactsCache.Get(property, coreAssembly);
        elementName = pf.ArrayItemElementName;
        namespaceUri = pf.ArrayItemNamespace;
        return pf.HasArrayItem;
    }

    private static string? GetArrayItemError(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p, string kind)
    {
        if (!GetArrayItem(coreAssembly, p, out var itemName, out var itemNs))
            return null;
        if (!CanEmitCollectionItemMetadata(coreAssembly))
            return $"property '{p.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return $"property '{p.Name}' has XmlArrayItem on a non-element member";
        if (!TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
            return $"property '{p.Name}' has XmlArrayItem on a non-collection property";
        if (itemName is not null && !XmlNameCharacters.IsNCName(itemName))
            return $"property '{p.Name}' has an invalid XmlArrayItem ElementName";
        if (itemNs is not null && IsUnsupportedFastNamespace(itemNs))
            return $"property '{p.Name}' has an unsupported XmlArrayItem Namespace";
        return null;
    }

    private static bool IsUnsupportedFastNamespace(string ns) =>
        ns.Length != 0 && (
            string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
            ns.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF'));

    private static bool CanEmitUnwrappedCollectionMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitUnwrappedCollectionMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithUnwrappedCollection").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 0);
        });

    private static bool IsUnwrappedElement(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        PropertyFactsCache.Get(property, coreAssembly).IsUnwrapped;

    private static string? GetUnwrappedCollectionError(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p, string kind)
    {
        if (!IsUnwrappedElement(coreAssembly, p))
            return null;
        if (!CanEmitUnwrappedCollectionMetadata(coreAssembly))
            return $"property '{p.Name}' has IsUnwrapped on a core assembly without WithUnwrappedCollection";
        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return $"property '{p.Name}' has IsUnwrapped on a non-element member";
        if (Find(coreAssembly, p, ArrayItem) is not null)
            return $"property '{p.Name}' cannot combine IsUnwrapped with XmlArrayItem";
        if (!TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _))
            return $"property '{p.Name}' has IsUnwrapped on a non-collection property";
        return null;
    }

    private static bool CanEmitIndentation(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitIndentation", static asm =>
        {
            var options = CoreAssemblyCache.Get(asm).GetType("CoreXml.XmlSerializerOptions");
            if (options is not INamedTypeSymbol optionsType) return false;
            (string Name, SpecialType Type)[] shapes =
            [
                ("IndentCharacter", SpecialType.System_Char),
                ("IndentSize", SpecialType.System_Int32),
                ("NewLine", SpecialType.System_String),
            ];
            foreach (var (name, expected) in shapes)
            {
                var property = optionsType.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
                if (property is null || property.IsStatic || property.IsIndexer ||
                    property.Type.SpecialType != expected ||
                    property.DeclaredAccessibility != Accessibility.Public ||
                    property.GetMethod is null || property.GetMethod.IsStatic ||
                    property.GetMethod.DeclaredAccessibility != Accessibility.Public)
                    return false;
            }
            return true;
        });

    private static bool HasStringAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasStringAttribute;

    private static bool HasEscapedAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        if (HasStringAttribute(coreAssembly, model))
            return true;
        var core = CoreAssemblyCache.Get(coreAssembly);
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            if (string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) &&
                UnwrapNullable(coreAssembly, p.Type) is INamedTypeSymbol named &&
                core.IsUriType(named))
            {
                return true;
            }
        }
        return false;
    }

    private static string? TryGetEmptyValueScalarCondition(IAssemblySymbol coreAssembly, ITypeSymbol unwrappedType, string valueExpr)
    {
        if (unwrappedType is not INamedTypeSymbol named) return null;
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (core.IsXmlHexBinaryType(named)) return valueExpr + ".Bytes.IsEmpty";
        if (core.IsMemoryByteType(named) || core.IsReadOnlyMemoryByteType(named)) return valueExpr + ".IsEmpty";
        if (core.IsArraySegmentByteType(named)) return valueExpr + ".Count == 0";
        return null;
    }

    private static bool IsSelfClosingEmptyScalar(IAssemblySymbol coreAssembly, INamedTypeSymbol named, INamedTypeSymbol? contextType = null)
    {
        if (named.SpecialType == SpecialType.System_String) return true;
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (core.IsVariableLengthExtendedFastScalar(named) ||
            core.IsArraySegmentByteType(named) ||
            core.IsCultureInfoType(named) ||
            core.IsTimeZoneInfoType(named))
            return true;
        return named.TypeKind == TypeKind.Enum && TryAnalyzeFastEnum(coreAssembly, named, out var plan, contextType) && plan is not null && plan.CanFormatEmpty;
    }

    private static void EmitWriteSelfClosingScalarBody(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        string valExpr,
        string xmlName,
        string teVar,
        bool supportsUtf8Literals,
        string indent)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsUriType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".OriginalString.Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append(".OriginalString); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsXmlHexBinaryType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".Bytes.IsEmpty) { sb.WriteHex(").Append(valExpr).Append(".Bytes); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsArraySegmentByteType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Count > 0) { sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsCultureInfoType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Name.Length > 0) { sb.WriteFormat(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsTimeZoneInfoType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Id.Length > 0) { sb.WriteFormat(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append(indent).Append("__WriteEnumUtf8_").Append(FastMethodName(namedScalar)).Append("(ref sb, ").Append(valExpr).Append(");");
            b.AppendLine();
            b.Append(indent).Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else
        {
            throw new InvalidOperationException($"'{namedScalar.ToDisplayString()}' is not a self-closing empty scalar.");
        }
    }

    private static bool CanEmitNonDefaultCondition(INamedTypeSymbol named)
    {
        if (named.TypeKind == TypeKind.Enum)
            return true;
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return true;
        }
        if (named.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            named.OriginalDefinition.MetadataName is "Memory`1" or "ReadOnlyMemory`1" or "ArraySegment`1" &&
            named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return true;
        }
        string display = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        return display is
            "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid" or
            "System.Half" or "System.Int128" or "System.UInt128" or "System.DateOnly" or "System.TimeOnly" or
            "CoreXml.XmlHexBinary" or "System.Numerics.BFloat16" or "System.Numerics.Decimal32" or
            "System.Numerics.Decimal64" or "System.Numerics.Decimal128" or "System.Numerics.BigInteger" or
            "System.Text.Rune" or "System.Net.IPNetwork" or "System.Numerics.Complex";
    }

    private static string NonDefaultCondition(string expr, INamedTypeSymbol named)
    {
        if (named.TypeKind == TypeKind.Enum)
            return expr + " != default(" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                return expr;
            case SpecialType.System_Char:
                return expr + " != '\\0'";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return expr + " != 0";
            case SpecialType.System_Single:
                return expr + " != 0f";
            case SpecialType.System_Double:
                return expr + " != 0d";
            case SpecialType.System_Decimal:
                return expr + " != 0m";
        }
        if (named.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            named.OriginalDefinition.MetadataName is "Memory`1" or "ReadOnlyMemory`1" &&
            named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return "!" + expr + ".Equals(default)";
        }
        if (named.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            string.Equals(named.OriginalDefinition.MetadataName, "ArraySegment`1", StringComparison.Ordinal) &&
            named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return expr + ".Array is not null";
        }
        string display = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        return display switch
        {
            "System.DateTime" => expr + " != default(global::System.DateTime)",
            "System.DateTimeOffset" => expr + " != default(global::System.DateTimeOffset)",
            "System.TimeSpan" => expr + " != default(global::System.TimeSpan)",
            "System.Guid" => expr + " != default(global::System.Guid)",
            "System.Half" => expr + " != default(global::System.Half)",
            "System.Int128" => expr + " != default(global::System.Int128)",
            "System.UInt128" => expr + " != default(global::System.UInt128)",
            "System.DateOnly" => expr + " != default(global::System.DateOnly)",
            "System.TimeOnly" => expr + " != default(global::System.TimeOnly)",
            "CoreXml.XmlHexBinary" => "!" + expr + ".Bytes.IsEmpty",
            "System.Numerics.BFloat16" => expr + " != default(global::System.Numerics.BFloat16)",
            "System.Numerics.Decimal32" => expr + " != default(global::System.Numerics.Decimal32)",
            "System.Numerics.Decimal64" => expr + " != default(global::System.Numerics.Decimal64)",
            "System.Numerics.Decimal128" => expr + " != default(global::System.Numerics.Decimal128)",
            "System.Numerics.BigInteger" => "!" + expr + ".IsZero",
            "System.Text.Rune" => expr + ".Value != 0",
            "System.Net.IPNetwork" => "!" + expr + ".Equals(default)",
            "System.Numerics.Complex" => "(" + expr + ".Real != 0.0 || " + expr + ".Imaginary != 0.0)",
            _ => throw new InvalidOperationException($"Unsupported default check for '{display}'.")
        };
    }

    private static string WriteElementNonNullDefaultGuard(in FastMember member, string unwrappedValExpr, INamedTypeSymbol? namedScalar, bool canBeNull)
    {
        if (member.WriteIgnoreMode is GenIgnoreWriteMode.NeverIgnore or GenIgnoreWriteMode.WhenWritingNull)
            return "";
        bool isAlwaysWhenDefault = member.WriteIgnoreMode == GenIgnoreWriteMode.WhenWritingDefault;
        if (member.HasDefaultValue)
        {
            if (member.DefaultValue.IsNull)
                return "";
            string notMatch = "!(" + member.DefaultValue.MatchCondition(unwrappedValExpr) + ")";
            return isAlwaysWhenDefault ? notMatch : "!ignoreDefault || " + notMatch;
        }
        if (canBeNull || namedScalar is null)
            return "";
        string nonDef = NonDefaultCondition(unwrappedValExpr, namedScalar);
        return isAlwaysWhenDefault ? nonDef : "!ignoreDefault || " + nonDef;
    }

    private static string? ElementNullWriteCondition(in FastMember member)
    {
        bool hasNonNullDefault = member.HasDefaultValue && !member.DefaultValue.IsNull;
        return member.WriteIgnoreMode switch
        {
            GenIgnoreWriteMode.AlwaysOmit => null,
            GenIgnoreWriteMode.WhenWritingNull => null,
            GenIgnoreWriteMode.WhenWritingDefault => hasNonNullDefault ? "" : null,
            GenIgnoreWriteMode.NeverIgnore => "",
            _ => hasNonNullDefault
                ? "!Options.IgnoreNullValues && (int)Options.DefaultIgnoreCondition != 3"
                : "!ignoreNull",
        };
    }

    private static void EmitWriteAttributes(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, bool supportsUtf8Literals, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType)
    {
        var full = FormatTypeNoTupleNames(model);
        var simple = FastMethodName(model);
        string paramMod = StructWriteParamMod(coreAssembly, model);
        var attrs = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (attrs.Length == 0) return;
        bool hasQNameAttrs = HasQNameAttribute(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (hasQNameAttrs)
            b.Append("private void AppendAttributes").Append(simple).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramMod).Append(full).AppendLine(" o, string __elemDefaultNs, bool ignoreDefault, ref __QNameScope __qScope, ref int __qSyn) {");
        else
            b.Append("private void AppendAttributes").Append(simple).Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramMod).Append(full).AppendLine(" o, bool ignoreDefault) {");
        var core = CoreAssemblyCache.Get(coreAssembly);
        for (int i = 0; i < attrs.Length; i++)
        {
            var attr = attrs[i];
            var propAccess = FormatFastMemberAccess(model, attr, "o");
            if (attr.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
            {
                b.Append("_ = ").Append(propAccess).Append(';').AppendLine();
                continue;
            }
            var xmlName = attr.FastAttrName;
            var t = UnwrapNullable(coreAssembly, attr.Type);
            bool canBeNull = attr.Type.IsReferenceType || IsNullableValueType(attr.Type);
            bool isRequired = attr.IsRequired;
            var local = "__a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string unwrappedLocal = IsNullableValueType(attr.Type) ? local + ".Value" : local;
            string nonNullGuard = WriteElementNonNullDefaultGuard(attr, unwrappedLocal, t as INamedTypeSymbol, canBeNull);
            var body = new StringBuilder();
            if (t is INamedTypeSymbol qAttrNamed && core.IsQualifiedNameType(qAttrNamed))
            {
                body.Append("__WriteQNameAttrInScope(ref sb, ").Append(Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals))
                    .Append(", ").Append(local).Append(".Name, ").Append(local).Append(".Namespace, ").Append(local)
                    .Append(".IsEmpty, __elemDefaultNs, ref __qScope, ref __qSyn);");
            }
            else
            {
                body.Append("sb.Write(").Append(Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals)).Append("); ");
                if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                    body.Append("AppendEscapedAttr(ref sb, ").Append(local).Append(");");
                else if (t is INamedTypeSymbol uriScalar && core.IsUriType(uriScalar))
                    body.Append("AppendEscapedAttr(ref sb, ").Append(local).Append(".OriginalString);");
                else
                    EmitWriteScalarValue(body, coreAssembly, attr.Type, local, supportsUtf8Literals, isAttribute: true, contextType: contextType);
                body.Append(" sb.WriteByte((byte)'\"');");
            }
            if (canBeNull)
            {
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; ");
                if (isRequired)
                {
                    b.Append("if (").Append(local).Append(" is null) { ");
                    if (!attr.IsGetNullable)
                        b.Append("if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{attr.XmlName}' does not allow a null getter result.")).Append("); ");
                    b.Append("global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(").Append(Literal(xmlName)).Append("); } ");
                    if (nonNullGuard.Length > 0)
                        b.Append("if (").Append(nonNullGuard).Append(") { ").Append(body).Append(" }");
                    else
                        b.Append("{ ").Append(body).Append(" }");
                }
                else if (nonNullGuard.Length > 0)
                {
                    b.Append("if (").Append(local).Append(" is not null && (").Append(nonNullGuard).Append(")) { ").Append(body).Append(" }");
                }
                else
                {
                    b.Append("if (").Append(local).Append(" is not null) { ").Append(body).Append(" }");
                }
            }
            else if (nonNullGuard.Length == 0)
            {
                b.Append("{ var ").Append(local).Append(" = ").Append(propAccess).Append("; ").Append(body).Append(" }");
            }
            else
            {
                b.Append("{ var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(nonNullGuard).Append(") { ").Append(body).Append(" } }");
            }
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitNullElement(StringBuilder b, in FastMember member, INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals, bool supportIndentation, bool useScopedNil = false)
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is null) return;
        if (cond.Length > 0)
        {
            b.Append("    if (").Append(cond).Append(") {");
            b.AppendLine();
        }
        if (!member.IsGetNullable)
        {
            b.Append("    if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(")
                .Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).Append(");");
            b.AppendLine();
        }
        if (supportIndentation)
        {
            b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            b.AppendLine();
        }
        if (useScopedNil)
        {
            string parentNsArg = nsModels.Contains(model) ? "parentNs" : "null";
            b.Append("    __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(member.XmlName, supportsUtf8Literals))
                .Append(", ").Append(NamespaceArgument(member.NamespaceOrNull)).Append(", ").Append(parentNsArg).Append(", in __qScope);");
        }
        else
        {
            EmitNilElement(b, member.XmlName, member.NamespaceOrNull, model, nsModels, supportsUtf8Literals);
        }
        b.AppendLine();
        if (supportIndentation)
        {
            b.Append("    __wrote = true;");
            b.AppendLine();
        }
        if (cond.Length > 0)
        {
            b.Append("    }");
            b.AppendLine();
        }
    }

    private static void EmitUnwrappedNullGuard(StringBuilder b, in FastMember member)
    {
        string? cond = ElementNullWriteCondition(member);
        bool needNullableCheck = cond is not null && !member.IsGetNullable;
        if (!needNullableCheck && !member.IsRequired) return;
        b.Append(" else { ");
        if (needNullableCheck)
        {
            if (cond!.Length > 0)
                b.Append("if (").Append(cond).Append(" && Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).Append("); ");
            else
                b.Append("if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).Append("); ");
        }
        if (member.IsRequired)
            b.Append("global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull(").Append(Literal(member.XmlName)).Append("); ");
        b.Append('}');
    }

    private static void EmitScopedOpenTag(StringBuilder b, string xmlName, string childNs, bool modelHasNs, bool supportsUtf8Literals, string dpVar, string? teVar, string indent)
    {
        b.Append(indent).Append("string? ").Append(dpVar).Append(" = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(").Append(Literal(childNs)).AppendLine(") : null;");
        b.Append(indent).Append("if (").Append(dpVar).Append(" is not null) { sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + xmlName, supportsUtf8Literals)).AppendLine("); }");
        b.Append(indent).Append("else { sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
        if (modelHasNs)
            b.Append(" if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(childNs) + "\"", supportsUtf8Literals)).Append(");");
        b.AppendLine(" }");
        if (teVar is not null)
            b.Append(indent).Append("int ").Append(teVar).AppendLine(" = sb.Length;");
        b.Append(indent).AppendLine("sb.WriteByte((byte)'>');");
    }

    private static void EmitScopedCloseTag(StringBuilder b, string xmlName, bool supportsUtf8Literals, string dpVar, string indent)
    {
        b.Append(indent).Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + xmlName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
    }

    private static void EmitWriteSelfClosingScalarBodyScoped(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        string valExpr,
        string xmlName,
        string teVar,
        string dpVar,
        bool supportsUtf8Literals,
        string indent)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        void AppendCloseInline()
        {
            b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + xmlName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
        }
        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsUriType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".OriginalString.Length > 0) { AppendEscaped(ref sb, ").Append(valExpr).Append(".OriginalString); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsXmlHexBinaryType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".Bytes.IsEmpty) { sb.WriteHex(").Append(valExpr).Append(".Bytes); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append(indent).Append("if (!").Append(valExpr).Append(".IsEmpty) { sb.WriteBase64(").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsArraySegmentByteType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Count > 0) { sb.WriteBase64(").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsCultureInfoType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Name.Length > 0) { sb.WriteFormat(").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (core.IsTimeZoneInfoType(namedScalar))
        {
            b.Append(indent).Append("if (").Append(valExpr).Append(".Id.Length > 0) { sb.WriteFormat(").Append(valExpr).Append("); "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
        else if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append(indent).Append("__WriteEnumUtf8_").Append(FastMethodName(namedScalar)).Append("(ref sb, ").Append(valExpr).AppendLine(");");
            b.Append(indent).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { "); AppendCloseInline(); b.AppendLine(" }");
            b.Append(indent).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
        }
    }

    private static void EmitWriteProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, LeafConverterRegistry leafConverters, DictWritePlanTable dictWritePlans, INamedTypeSymbol model, int modelIndex, int memberIndex, bool supportIndentation, bool supportsUtf8Literals, bool canUsePropItem, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null, ArrayItemPlanTable? arrayItemWritePlans = null)
    {
        bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool usePolyScope = hasPolyWrite && callerInQNameScope;
        var propAccess = FormatFastMemberAccess(model, member, "o");
        var writeMode = member.WriteIgnoreMode;
        if (writeMode == GenIgnoreWriteMode.AlwaysOmit)
        {
            b.Append("_ = ").Append(propAccess).Append(';').AppendLine();
            return;
        }
        if (member.IsChoice)
        {
            EmitChoiceWriteMember(new SourceWriter(b), coreAssembly, module, model, modelIndex, member, memberIndex,
                new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default), nsModels, qNameScopeModels,
                dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, supportIndentation,
                supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
            return;
        }
        if (member.HasComplexArrayRules && arrayItemWritePlans is not null && arrayItemWritePlans.TryGet(model, member.Symbol, out var arrLevel0) && arrLevel0 is not null)
        {
            EmitArrayItemWriteMember(new SourceWriter(b), coreAssembly, model, member, memberIndex, arrLevel0, nsModels, qNameScopeModels, hasPolyWrite, supportIndentation, supportsUtf8Literals);
            return;
        }
        if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, member.Type, out var lcEntry) && lcEntry is not null)
        {
            if (usePolyScope)
                b.AppendLine("if (__qScope.HasSyntheticBindings || __qScope.XsiInScope) { __qScope.DeclinedCollision = true; return; }");
            string fullType = FormatTypeNoTupleNames(member.Type);
            string parentNsArg = nsModels.Contains(model) ? "(parentNs ?? \"\")" : "\"\"";
            string depthArg = supportIndentation ? "depth + 1" : "1";
            string condArg = member.EffectiveIgnoreCondition is { } ec ? ConditionLiteral(ec) : "null";
            string defValArg = member.HasDefaultValue ? member.DefaultValue.BoxedExpr : "null";
            string call = "global::CoreXml.Internal.FastConverterBridge.TryWriteLeafWithConverter(ref sb, " +
                lcEntry.AccessExpr + ", " + propAccess + ", typeof(" + fullType + "), " +
                Literal(member.XmlName) + ", " + Literal(member.Namespace) + ", " + parentNsArg + ", " +
                depthArg + ", Options, " + condArg + ", " +
                (member.IsRequired ? "true" : "false") + ", " +
                (member.IsGetNullable ? "true" : "false") + ", " +
                (member.HasDefaultValue ? "true" : "false") + ", " +
                defValArg + ", null, " +
                (supportIndentation ? "Options.WriteIndented" : "false") + ")";
            if (supportIndentation)
                b.Append("if (").Append(call).AppendLine(") __wrote = true;");
            else
                b.Append("_ = ").Append(call).AppendLine(";");
            return;
        }
        var xmlName = member.XmlName;
        var t = UnwrapNullable(coreAssembly, member.Type);
        bool canBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
        var childNs = member.NamespaceOrNull;
        var core = CoreAssemblyCache.Get(coreAssembly);
        bool dynamicChildPrefix = usePolyScope && childNs is not null;
        string dpVar = "__dp" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (t is INamedTypeSymbol qNameScalar && core.IsQualifiedNameType(qNameScalar))
        {
            var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
            b.AppendLine();
            EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
            b.Append("} else {");
            b.AppendLine();
            if (dynamicChildPrefix)
                b.Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            string openPrefixExpr = Utf8BytesExpr("<" + xmlName, supportsUtf8Literals);
            string closeTagExpr = Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals);
            string elemDefaultNsLit = Literal(childNs ?? "");
            string nsDeclExpr;
            string emptyTagExpr;
            if (nsModels.Contains(model))
            {
                string nsAttr = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
                nsDeclExpr = "(" + NamespaceCondition(childNs) + " ? " + Utf8BytesExpr(nsAttr, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)";
                emptyTagExpr = "(" + NamespaceCondition(childNs) + " ? " + Utf8BytesExpr("<" + xmlName + nsAttr + " />", supportsUtf8Literals) + " : " + Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals) + ")";
            }
            else
            {
                nsDeclExpr = "global::System.ReadOnlySpan<byte>.Empty";
                emptyTagExpr = Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals);
            }
            if (callerInQNameScope)
            {
                b.Append("    __WriteQNameElemInScope(ref sb, ").Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", ")
                    .Append(local).Append(".Name, ").Append(local).Append(".Namespace, ").Append(local).Append(".IsEmpty, ")
                    .Append(elemDefaultNsLit).AppendLine(", in __qScope);");
            }
            else
            {
                string writeMethod = core.IsXmlQualifiedNameType(qNameScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                b.Append("    sb.").Append(writeMethod).Append('(').Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", ").Append(local).Append(", ")
                    .Append(elemDefaultNsLit).AppendLine(", null, Options.XmlEdition);");
            }
            if (supportIndentation)
            {
                b.Append("    __wrote = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            bool selfClosingEmpty = IsSelfClosingEmptyScalar(coreAssembly, namedScalar, contextType);
            var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (canBeNull)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string unwrappedLocal = IsNullableValueType(member.Type) ? local + ".Value" : local;
                string nonNullGuard = WriteElementNonNullDefaultGuard(member, unwrappedLocal, namedScalar, canBeNull: true);
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                b.Append(nonNullGuard.Length > 0 ? "} else if (" + nonNullGuard + ") {" : "} else {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (dynamicChildPrefix)
                {
                    EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, selfClosingEmpty ? teVar : null, "    ");
                    if (selfClosingEmpty)
                    {
                        EmitWriteSelfClosingScalarBodyScoped(b, coreAssembly, namedScalar, unwrappedLocal, xmlName, teVar, dpVar, supportsUtf8Literals, "    ");
                        b.AppendLine();
                    }
                    else
                    {
                        b.Append("    ");
                        EmitWriteScalarValue(b, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                        b.AppendLine();
                        EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "    ");
                    }
                }
                else
                {
                    b.Append("    ");
                    EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                    if (selfClosingEmpty)
                    {
                        EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, unwrappedLocal, xmlName, teVar, supportsUtf8Literals, "    ");
                    }
                    else
                    {
                        b.Append("    ");
                        EmitWriteScalarValue(b, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                        b.AppendLine();
                        b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    }
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string condExpr = WriteElementNonNullDefaultGuard(member, local, namedScalar, canBeNull: false);
                if (condExpr.Length == 0)
                {
                    if (supportIndentation)
                    {
                        b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        b.AppendLine();
                    }
                    if (dynamicChildPrefix)
                    {
                        if (selfClosingEmpty)
                        {
                            b.Append("var ").Append(local).Append(" = ").Append(propAccess).AppendLine(";");
                            EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar, "");
                            EmitWriteSelfClosingScalarBodyScoped(b, coreAssembly, namedScalar, local, xmlName, teVar, dpVar, supportsUtf8Literals, "");
                            b.AppendLine();
                        }
                        else
                        {
                            EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, null, "");
                            EmitWriteScalarValue(b, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            b.AppendLine();
                            EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "");
                        }
                    }
                    else if (selfClosingEmpty)
                    {
                        b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append(';');
                        b.AppendLine();
                        EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                        EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals, "");
                        b.AppendLine();
                    }
                    else
                    {
                        EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals);
                        EmitWriteScalarValue(b, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                        b.AppendLine();
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                        b.AppendLine();
                    }
                    if (supportIndentation)
                    {
                        b.Append("__wrote = true;");
                        b.AppendLine();
                    }
                }
                else
                {
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(condExpr).Append(") {");
                    b.AppendLine();
                    if (supportIndentation)
                    {
                        b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        b.AppendLine();
                    }
                    if (dynamicChildPrefix)
                    {
                        EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, selfClosingEmpty ? teVar : null, "    ");
                        if (selfClosingEmpty)
                        {
                            EmitWriteSelfClosingScalarBodyScoped(b, coreAssembly, namedScalar, local, xmlName, teVar, dpVar, supportsUtf8Literals, "    ");
                            b.AppendLine();
                        }
                        else
                        {
                            b.Append("    ");
                            EmitWriteScalarValue(b, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            b.AppendLine();
                            EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "    ");
                        }
                    }
                    else
                    {
                        EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                        if (selfClosingEmpty)
                        {
                            EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals, "    ");
                            b.AppendLine();
                        }
                        else
                        {
                            EmitWriteScalarValue(b, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            b.AppendLine();
                            b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                            b.AppendLine();
                        }
                    }
                    if (supportIndentation)
                    {
                        b.Append("    __wrote = true;");
                        b.AppendLine();
                    }
                    b.Append('}');
                    b.AppendLine();
                }
            }
        }
        else if (IsByteArray(t))
        {
            var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).Append(" is null) {");
            b.AppendLine();
            EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
            b.Append("} else {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (dynamicChildPrefix)
            {
                EmitScopedOpenTag(b, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar, "    ");
                b.Append("    if (").Append(local).Append(".Length > 0) { sb.WriteBase64((global::System.ReadOnlySpan<byte>)").Append(local).AppendLine(");");
                EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "        ");
                b.AppendLine("    }");
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
            }
            else
            {
                b.Append("    ");
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                b.Append("    if (").Append(local).Append(".Length > 0) { sb.WriteBase64((global::System.ReadOnlySpan<byte>)").Append(local).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
            }
            if (supportIndentation)
            {
                b.Append("    __wrote = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && writeModels.Contains(NormalizeTupleNamedType(rawNested)))
        {
            INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
            bool nestedIsUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nested);
            bool nestedIsPoly = activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nested);
            bool nestedHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(nested));
            string nestedDepthExpr = (supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model))) ? "depth + 1" : "1";
            if (nestedIsUnion)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string parentNsExpr = nsModels.Contains(model) ? "parentNs" : "null";
                bool uStruct = nested.TypeKind == TypeKind.Struct;
                bool uNullableStruct = uStruct && IsNullableValueType(member.Type);
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).AppendLine(";");
                if (uStruct && !uNullableStruct)
                {
                    if (supportIndentation)
                        b.AppendLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.Append("__WriteUnion_").Append(FastMethodName(nested)).Append("(ref sb, in ").Append(local).Append(", ")
                        .Append(Utf8BytesExpr(xmlName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(childNs)).Append(", ")
                        .Append(parentNsExpr).Append(", false, ").Append(nestedDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("if (__qScope.DeclinedCollision) return;");
                    if (supportIndentation)
                        b.AppendLine("__wrote = true;");
                }
                else
                {
                    b.Append("if (").Append(local).AppendLine(" is null) {");
                    EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: true);
                    b.AppendLine("} else {");
                    if (supportIndentation)
                        b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    string uArg = uNullableStruct ? "in " + local + "v" : local;
                    if (uNullableStruct)
                        b.Append("    var ").Append(local).Append("v = ").Append(local).AppendLine(".Value;");
                    b.Append("    __WriteUnion_").Append(FastMethodName(nested)).Append("(ref sb, ").Append(uArg).Append(", ")
                        .Append(Utf8BytesExpr(xmlName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(childNs)).Append(", ")
                        .Append(parentNsExpr).Append(", false, ").Append(nestedDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("    if (__qScope.DeclinedCollision) return;");
                    if (supportIndentation)
                        b.AppendLine("    __wrote = true;");
                    b.AppendLine("}");
                }
                return;
            }
            if (nestedIsPoly)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string parentNsExpr = nsModels.Contains(model) ? "parentNs" : "null";
                b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).AppendLine(" is null) {");
                EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: true);
                b.AppendLine("} else {");
                if (supportIndentation)
                    b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine("    if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append("        __WritePoly_").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(", ")
                    .Append(Utf8BytesExpr(xmlName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(childNs)).Append(", ")
                    .Append(parentNsExpr).Append(", false, ").Append(nestedDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                b.AppendLine("    } else {");
                if (IsAbstractOrInterface(nested))
                {
                    b.AppendLine("        global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    string nFull = FormatTypeNoTupleNames(nested);
                    b.Append("        if (((global::System.Object)").Append(local).Append(").GetType() != typeof(").Append(nFull).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append("        __WritePoly_").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(", ")
                        .Append(Utf8BytesExpr(xmlName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(childNs)).Append(", ")
                        .Append(parentNsExpr).Append(", false, ").Append(nestedDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                }
                b.AppendLine("    }");
                if (supportIndentation)
                    b.AppendLine("    __wrote = true;");
                b.AppendLine("}");
                return;
            }
            bool nestedIsStruct = nested.TypeKind == TypeKind.Struct;
            bool nestedIsNullableVal = IsNullableValueType(member.Type);
            string nestedArgPrefix = StructWriteParamMod(coreAssembly, nested);
            var childTextFastMember = GetFastTextMember(coreAssembly, module, nested, contextPreserveInitOnly, contextPropertyNamingPolicy);
            var childTextMember = childTextFastMember?.Property;
            var childHasText = childTextMember is not null;
            bool childHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nested, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool childHasQNameText = HasQNameTextMember(coreAssembly, module, nested, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool childInQNameScope = qNameScopeModels.Contains(nested);
            string childScopeVar = callerInQNameScope ? "__qScope" : "__qCScope" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string childSynVar = "__qCSyn" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string childSavVar = "__qSav" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string childHstVar = "__qHst" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (childTextFastMember is { } ctm && childTextMember is not null && IsNullableValueType(childTextMember.Type) && !ctm.IsRequired)
            {
                var cnVar = "__cn" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string cnValVar = cnVar;
                if (nestedIsStruct && !nestedIsNullableVal)
                {
                    b.Append("{ var ").Append(cnVar).Append(" = ").Append(propAccess).AppendLine(";");
                }
                else if (nestedIsStruct)
                {
                    cnValVar = cnVar + "v";
                    b.Append("var ").Append(cnVar).Append(" = ").Append(propAccess).Append("; if (!").Append(cnVar).AppendLine(".HasValue) {");
                    EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                    b.Append("} else { var ").Append(cnValVar).Append(" = ").Append(cnVar).AppendLine(".Value;");
                }
                else
                {
                    b.Append("var ").Append(cnVar).Append(" = ").Append(propAccess).Append("; if (").Append(cnVar).AppendLine(" is null) {");
                    EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                    b.AppendLine("} else {");
                }
                EmitIdentityGuard(b, cnValVar, nested, "__idT");
                if (dynamicChildPrefix)
                    b.Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (childInQNameScope)
                {
                    if (callerInQNameScope)
                    {
                        b.Append("    int ").Append(childSavVar).AppendLine(" = __qScope.Count;");
                        if (hasPolyWrite) b.Append("    int ").Append(childHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    }
                    else
                        b.Append("    var ").Append(childScopeVar).AppendLine(" = new __QNameScope(Options.XmlEdition);");
                    if (childHasQNameAttrs)
                        b.Append("    int ").Append(childSynVar).AppendLine(" = 0;");
                }
                b.Append("    if (").Append(FormatFastPropertyAccess(nested, childTextMember, cnValVar)).Append(" is not null) {");
                b.AppendLine();
                EmitNestedElementOpen(b, xmlName, coreAssembly, module, nested, cnValVar, nsModels, model, childNs, "    ", supportsUtf8Literals, callerInQNameScope, contextPreserveInitOnly, contextPropertyNamingPolicy, childScopeVar, childSynVar);
                b.Append("    sb.WriteByte((byte)'>');");
                b.AppendLine();
                b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(nestedArgPrefix).Append(cnValVar).Append(nestedHasDepth ? ", " + nestedDepthExpr : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(", ignoreNull, ignoreDefault").Append(childInQNameScope ? ", ref " + childScopeVar : "").Append(");");
                b.AppendLine();
                b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    } else {");
                b.AppendLine();
                if (!ctm.IsGetNullable)
                {
                    b.Append("    if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{ctm.XmlName}' does not allow a null getter result.")).Append(");");
                    b.AppendLine();
                }
                EmitNestedElementOpen(b, xmlName, coreAssembly, module, nested, cnValVar, nsModels, model, childNs, "    ", supportsUtf8Literals, callerInQNameScope, contextPreserveInitOnly, contextPropertyNamingPolicy, childScopeVar, childSynVar);
                b.Append("    sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    }");
                b.AppendLine();
                if (childInQNameScope && callerInQNameScope)
                {
                    b.Append("    __qScope.Restore(").Append(childSavVar).AppendLine(");");
                    if (hasPolyWrite) b.Append("    __qScope.HistoryCount = ").Append(childHstVar).AppendLine(";");
                }
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string valLocal = local;
                if (nestedIsStruct && !nestedIsNullableVal)
                {
                    b.Append("{ var ").Append(local).Append(" = ").Append(propAccess).AppendLine(";");
                }
                else if (nestedIsStruct)
                {
                    valLocal = local + "v";
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (!").Append(local).AppendLine(".HasValue) {");
                    EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                    b.Append("} else { var ").Append(valLocal).Append(" = ").Append(local).AppendLine(".Value;");
                }
                else
                {
                    b.Append("var ").Append(local).Append(" = ").Append(propAccess).Append("; if (").Append(local).AppendLine(" is null) {");
                    EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                    b.AppendLine("} else {");
                }
                EmitIdentityGuard(b, valLocal, nested, "__idG");
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (childInQNameScope)
                {
                    if (callerInQNameScope)
                    {
                        b.Append("    int ").Append(childSavVar).AppendLine(" = __qScope.Count;");
                        if (hasPolyWrite) b.Append("    int ").Append(childHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    }
                    else
                        b.Append("    var ").Append(childScopeVar).AppendLine(" = new __QNameScope(Options.XmlEdition);");
                    if (childHasQNameAttrs || childHasQNameText)
                        b.Append("    int ").Append(childSynVar).AppendLine(" = 0;");
                }
                if (dynamicChildPrefix)
                {
                    b.Append("    string? ").Append(dpVar).Append(" = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") : null;");
                    b.Append("    if (").Append(dpVar).Append(" is not null) { sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + xmlName, supportsUtf8Literals)).AppendLine("); }");
                    b.Append("    else sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).AppendLine(");");
                }
                else
                {
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                string childDefaultNsExpr = dynamicChildPrefix
                    ? "(" + dpVar + " is not null ? " + (nsModels.Contains(model) ? "(parentNs ?? \"\")" : "\"\"") + " : " + Literal(childNs!) + ")"
                    : Literal(childNs ?? "");
                string childParentNsPassExpr = dynamicChildPrefix
                    ? "(" + dpVar + " is not null ? " + (nsModels.Contains(model) ? "parentNs" : "null") + " : " + NamespaceArgument(childNs) + ")"
                    : NamespaceArgument(childNs);
                if (HasAttributeProperties(coreAssembly, nested))
                {
                    if (childHasQNameAttrs)
                        b.Append("    AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(nestedArgPrefix).Append(valLocal).Append(", ").Append(childDefaultNsExpr).Append(", ignoreDefault, ref ").Append(childScopeVar).Append(", ref ").Append(childSynVar).AppendLine(");");
                    else
                        b.Append("    AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(nestedArgPrefix).Append(valLocal).AppendLine(", ignoreDefault);");
                }
                if (childHasQNameText)
                {
                    string nsDeclExpr = nsModels.Contains(model)
                        ? "(" + (dynamicChildPrefix ? dpVar + " is null && " : "") + NamespaceCondition(childNs) + " ? " + Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)"
                        : "global::System.ReadOnlySpan<byte>.Empty";
                    b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(nestedArgPrefix).Append(valLocal).Append(", ").Append(nsDeclExpr).Append(", ")
                        .Append(childDefaultNsExpr).Append(", ref ").Append(childScopeVar).Append(", ref ").Append(childSynVar).AppendLine(");");
                    if (dynamicChildPrefix)
                        EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "    ");
                    else
                        b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
                }
                else
                {
                    if (nsModels.Contains(model))
                    {
                        b.Append("    if (").Append(dynamicChildPrefix ? dpVar + " is null && " : "").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)).Append(");");
                        b.AppendLine();
                    }
                    if (!childHasText)
                    {
                        b.Append("    int __te = sb.Length;");
                        b.AppendLine();
                    }
                    b.Append("    sb.WriteByte((byte)'>');");
                    b.AppendLine();
                    b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(nestedArgPrefix).Append(valLocal).Append(nestedHasDepth ? ", " + nestedDepthExpr : "").Append(nsModels.Contains(nested) ? ", " + childParentNsPassExpr : "").Append(", ignoreNull, ignoreDefault").Append(childInQNameScope ? ", ref " + childScopeVar : "").Append(");");
                    b.AppendLine();
                    if (usePolyScope && childInQNameScope)
                        b.Append("    if (__qScope.DeclinedCollision) return;").AppendLine();
                    if (childHasText)
                    {
                        if (dynamicChildPrefix)
                            EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "    ");
                        else
                            b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");").AppendLine();
                    }
                    else
                    {
                        if (dynamicChildPrefix)
                        {
                            b.AppendLine("    if (sb.Length > __te + 1) {");
                            EmitScopedCloseTag(b, xmlName, supportsUtf8Literals, dpVar, "        ");
                            b.AppendLine("    }");
                            b.Append("    else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                        }
                        else
                        {
                            b.Append("    if (sb.Length > __te + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                            b.AppendLine();
                            b.Append("    else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                            b.AppendLine();
                        }
                    }
                }
                if (childInQNameScope && callerInQNameScope)
                {
                    b.Append("    __qScope.Restore(").Append(childSavVar).AppendLine(");");
                    if (hasPolyWrite) b.Append("    __qScope.HistoryCount = ").Append(childHstVar).AppendLine(";");
                }
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
        }
        else if (TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out _))
        {
            bool isImm = colKind == FastCollectionKind.ImmutableArray;
            bool isNullableImm = isImm && IsNullableValueType(member.Type);
            var cvVar = "__cv" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var immVar = "__imm" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (member.IsUnwrapped)
            {
                if (dynamicChildPrefix)
                    b.Append("if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                if (isNullableImm)
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".HasValue) {");
                    b.AppendLine();
                    b.Append("var ").Append(immVar).Append(" = ").Append(cvVar).Append(".Value; if (").Append(immVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, immVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    b.Append('}');
                    EmitUnwrappedNullGuard(b, member);
                    b.AppendLine();
                }
                else if (isImm)
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                }
                else
                {
                    b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(" is not null) {");
                    b.AppendLine();
                    EmitWriteUnwrappedCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    b.Append('}');
                    EmitUnwrappedNullGuard(b, member);
                    b.AppendLine();
                }
                return;
            }
            var teVar = "__teC" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var itemWroteVar = "__itemWrote" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string colHstVar = "__qCHst" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (isNullableImm)
            {
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (!").Append(cvVar).Append(".HasValue) {");
                b.AppendLine();
                EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                b.Append("} else {");
                b.AppendLine();
                if (dynamicChildPrefix)
                    b.Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                b.Append("    var ").Append(immVar).Append(" = ").Append(cvVar).Append(".Value; if (").Append(immVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (usePolyScope) b.Append("    int ").Append(colHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                b.Append("    ");
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, immVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) b.Append("    __qScope.HistoryCount = ").Append(colHstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else if (isImm)
            {
                if (dynamicChildPrefix)
                    b.Append("if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (usePolyScope) b.Append("int ").Append(colHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) b.Append("__qScope.HistoryCount = ").Append(colHstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
                b.Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
            else if (canBeNull)
            {
                b.Append("var ").Append(cvVar).Append(" = ").Append(propAccess).Append("; if (").Append(cvVar).Append(" is null) {");
                b.AppendLine();
                EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
                b.Append("} else {");
                b.AppendLine();
                if (dynamicChildPrefix)
                    b.Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (usePolyScope) b.Append("    int ").Append(colHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                b.Append("    ");
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) b.Append("    __qScope.HistoryCount = ").Append(colHstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else
            {
                if (dynamicChildPrefix)
                    b.Append("if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                if (usePolyScope) b.Append("int ").Append(colHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, propAccess, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) b.Append("__qScope.HistoryCount = ").Append(colHstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
                b.Append("if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
        }
        else if (dictWritePlans.TryGet(member.Type, callerInQNameScope, out var dictPlan) && dictPlan is not null)
        {
            var dvVar = "__dv" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var teVar = "__teD" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string dictHstVar = "__qDHst" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool entryNeedsEmptyNs = member.Namespace.Length != 0;
            bool dictHasDepth = supportIndentation || dictPlan.HasCyclicValue;
            string dictDepthExpr = (supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model))) ? "depth + 1" : "1";
            b.Append("var ").Append(dvVar).Append(" = ").Append(propAccess).Append("; if (").Append(dvVar).Append(" is null) {");
            b.AppendLine();
            EmitNullElement(b, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope);
            b.Append("} else {");
            b.AppendLine();
            if (dynamicChildPrefix)
                b.Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(childNs!)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            if (usePolyScope) b.Append("    int ").Append(dictHstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
            b.Append("    ");
            EmitOpenTag(b, member, nsModels, model, supportsUtf8Literals, teVar);
            b.Append("    __WriteDict_").Append(dictPlan.Id).Append("(ref sb, ").Append(dvVar)
                .Append(dictHasDepth ? ", " + dictDepthExpr : "")
                .Append(entryNeedsEmptyNs ? ", true" : ", false")
                .Append(", ignoreNull, ignoreDefault")
                .Append(dictPlan.InQNameScope ? ", ref __qScope" : "")
                .AppendLine(");");
            if (usePolyScope) b.Append("    __qScope.HistoryCount = ").Append(dictHstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
            if (supportIndentation)
            {
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) { if (Options.WriteIndented) AppendLayout(ref sb, depth + 1); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine("); }");
            }
            else
            {
                b.Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).AppendLine(");");
            }
            b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            if (supportIndentation)
            {
                b.Append("    __wrote = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
    }

    private static void EmitWriteCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals, bool canUsePropItem, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
    {
        if (supportIndentation)
        {
            b.Append("bool ").Append(itemWroteVar).Append(" = false;");
            b.AppendLine();
        }
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool callerHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model));
        bool variesByOption = canUsePropItem &&
            ((member.ArrayItemElementName is null && !string.Equals(member.XmlName, "Item", StringComparison.Ordinal)) ||
             (member.ArrayItemNamespace is null && member.Namespace.Length != 0));
        if (variesByOption)
        {
            b.AppendLine("if (Options.UseCollectionPropertyNameAsItemName) {");
            EmitWriteCollectionLoop(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, sourceExpr, itemWroteVar, supportsUtf8Literals,
                member.ArrayItemElementName ?? member.XmlName, member.ArrayItemNamespace ?? member.Namespace, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            b.AppendLine("} else {");
            EmitWriteCollectionLoop(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, sourceExpr, itemWroteVar, supportsUtf8Literals,
                member.ArrayItemElementName ?? "Item", member.ArrayItemNamespace ?? "", contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            b.AppendLine("}");
        }
        else
        {
            EmitWriteCollectionLoop(b, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, sourceExpr, itemWroteVar, supportsUtf8Literals,
                member.ArrayItemElementName ?? "Item", member.ArrayItemNamespace ?? "", contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        }
        if (supportIndentation)
        {
            b.Append("if (Options.WriteIndented && ").Append(itemWroteVar).Append(") AppendLayout(ref sb, depth + 1);");
            b.AppendLine();
        }
    }

    private static void EmitWriteCollectionLoop(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, bool callerInQNameScope, bool supportIndentation, bool callerHasDepth, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals,
        string itemName, string itemNsValue, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
    {
        bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        bool usePolyScope = hasPolyWrite && callerInQNameScope;
        TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var propNs = member.Namespace;
        var itemNsOrNull = itemNsValue.Length == 0 ? null : itemNsValue;
        var emitItemNsAttr = !string.Equals(itemNsValue, propNs, StringComparison.Ordinal);
        var itemNsAttr = emitItemNsAttr ? " xmlns=\"" + EscapeXmlAttribute(itemNsValue) + "\"" : "";
        string propNsArg = propNs.Length == 0 ? "null" : Literal(propNs);
        if (usePolyScope && itemNsValue.Length != 0)
            b.Append("if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(itemNsValue)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
        {
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, itemName, itemNsAttr, itemNsOrNull, dynamicNs: false, supportsUtf8Literals, "    ", contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope, scopedParentNsExpr: propNsArg);
            if (supportIndentation)
            {
                b.Append("    ").Append(itemWroteVar).Append(" = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
        {
            INamedTypeSymbol nn = NormalizeTupleNamedType(rawNn);
            bool itemIsUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nn);
            bool itemIsPoly = activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nn);
            string itemDepthExpr = callerHasDepth ? "depth + 2" : "2";
            if (itemIsUnion)
            {
                bool uStruct = nn.TypeKind == TypeKind.Struct;
                bool uNullStruct = uStruct && IsNullableValueType(itemType);
                b.Append("foreach (var __it in ").Append(sourceExpr).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                if (uStruct && !uNullStruct)
                {
                    b.AppendLine("    var __itv = __it;");
                    b.Append("    __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, in __itv, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("    if (__qScope.DeclinedCollision) return;");
                }
                else
                {
                    b.AppendLine("    if (__it is null) {");
                    b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).AppendLine(", in __qScope);");
                    b.AppendLine("    } else {");
                    string uArg = uNullStruct ? "in __itv" : "__it";
                    if (uNullStruct) b.AppendLine("        var __itv = __it.Value;");
                    b.Append("        __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(uArg).Append(", ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                    b.AppendLine("    }");
                }
                if (supportIndentation)
                    b.Append("    ").Append(itemWroteVar).AppendLine(" = true;");
                b.AppendLine("}");
                return;
            }
            if (itemIsPoly)
            {
                b.Append("foreach (var __it in ").Append(sourceExpr).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine("    if (__it is null) {");
                b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).AppendLine(", in __qScope);");
                b.AppendLine("    } else if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append("        __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                    .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                b.AppendLine("    } else {");
                if (IsAbstractOrInterface(nn))
                {
                    b.AppendLine("        global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    b.Append("        if (((global::System.Object)__it).GetType() != typeof(").Append(FormatTypeNoTupleNames(nn)).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append("        __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                }
                b.AppendLine("    }");
                if (supportIndentation)
                    b.Append("    ").Append(itemWroteVar).AppendLine(" = true;");
                b.AppendLine("}");
                return;
            }
            bool itemHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(nn));
            bool itemIsStruct = nn.TypeKind == TypeKind.Struct;
            bool itemIsNullableVal = IsNullableValueType(itemType);
            string itemArgPrefix = StructWriteParamMod(coreAssembly, nn);
            bool itemNeedsCopy = itemIsStruct && !itemIsNullableVal && HasNonReadOnlyStructGetter(coreAssembly, nn);
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            bool itemHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemHasQNameText = HasQNameTextMember(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemInQNameScope = qNameScopeModels.Contains(nn);
            string itemScopeVar = callerInQNameScope ? "__qScope" : "__qIScope";
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            string itValVar = "__it";
            if (itemIsStruct && !itemIsNullableVal)
            {
                if (itemNeedsCopy)
                {
                    itValVar = "__itv";
                    b.AppendLine("    { var __itv = __it;");
                }
                else
                {
                    b.AppendLine("    {");
                }
            }
            else if (itemIsStruct)
            {
                itValVar = "__itv";
                b.AppendLine("    if (!__it.HasValue) {");
                if (usePolyScope)
                    b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).AppendLine(", in __qScope);");
                else
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("    } else { var __itv = __it.Value;");
            }
            else
            {
                b.AppendLine("    if (__it is null) {");
                if (usePolyScope)
                    b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(propNsArg).AppendLine(", in __qScope);");
                else
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("    } else {");
            }
            EmitIdentityGuard(b, itValVar, nn, "__idI");
            if (itemInQNameScope)
            {
                if (callerInQNameScope)
                {
                    b.AppendLine("        int __qISav = __qScope.Count;");
                    if (hasPolyWrite) b.AppendLine("        int __qIHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                }
                else
                    b.AppendLine("        var __qIScope = new __QNameScope(Options.XmlEdition);");
                if (itemHasQNameAttrs || itemHasQNameText)
                    b.AppendLine("        int __qISyn = 0;");
            }
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                if (itemHasQNameAttrs)
                    b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(", ").Append(Literal(itemNsValue)).Append(", ignoreDefault, ref ").Append(itemScopeVar).AppendLine(", ref __qISyn);");
                else
                    b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).AppendLine(", ignoreDefault);");
            }
            if (itemHasQNameText)
            {
                string itemNsSpan = emitItemNsAttr ? Utf8BytesExpr(itemNsAttr, supportsUtf8Literals) : "global::System.ReadOnlySpan<byte>.Empty";
                b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(", ").Append(itemNsSpan).Append(", ").Append(Literal(itemNsValue)).Append(", ref ").Append(itemScopeVar).AppendLine(", ref __qISyn);");
                b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine(");");
            }
            else
            {
                if (emitItemNsAttr)
                {
                    b.Append("        sb.Write(").Append(Utf8BytesExpr(itemNsAttr, supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (!itemHasText)
                {
                    b.Append("        int __tei = sb.Length;");
                    b.AppendLine();
                }
                b.Append("        sb.WriteByte((byte)'>');");
                b.AppendLine();
                b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(itemHasDepth ? ", " + itemDepthExpr : "").Append(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "").Append(", ignoreNull, ignoreDefault").Append(itemInQNameScope ? ", ref " + itemScopeVar : "").Append(");");
                b.AppendLine();
                if (usePolyScope && itemInQNameScope)
                    b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                if (itemHasText)
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                else
                {
                    b.Append("        if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("        else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                }
                b.AppendLine();
            }
            if (itemInQNameScope && callerInQNameScope)
            {
                b.AppendLine("        __qScope.Restore(__qISav);");
                if (hasPolyWrite) b.AppendLine("        __qScope.HistoryCount = __qIHst;");
            }
            b.Append("    }");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    ").Append(itemWroteVar).Append(" = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
    }

    private static void EmitWriteUnwrappedCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, bool supportsUtf8Literals, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
    {
        bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var itemName = member.XmlName;
        var itemNsOrNull = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(model);
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool usePolyScope = hasPolyWrite && callerInQNameScope;
        bool callerHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model));
        var nsAttrLiteral = " xmlns=\"" + (itemNsOrNull is null ? "" : EscapeXmlAttribute(itemNsOrNull)) + "\"";
        string parentNsExpr = modelHasNs ? "parentNs" : "null";

        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
        {
            b.Append("    foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, itemName, modelHasNs ? nsAttrLiteral : "", itemNsOrNull, dynamicNs: modelHasNs, supportsUtf8Literals, "        ", contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope, scopedParentNsExpr: parentNsExpr);
            if (supportIndentation)
            {
                b.Append("        __wrote = true;");
                b.AppendLine();
            }
            b.Append("    }");
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
        {
            INamedTypeSymbol nn = NormalizeTupleNamedType(rawNn);
            bool itemIsUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nn);
            bool itemIsPoly = activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nn);
            string itemDepthExpr = callerHasDepth ? "depth + 1" : "1";
            if (itemIsUnion)
            {
                bool uStruct = nn.TypeKind == TypeKind.Struct;
                bool uNullStruct = uStruct && IsNullableValueType(itemType);
                b.Append("    foreach (var __it in ").Append(sourceExpr).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                if (uStruct && !uNullStruct)
                {
                    b.AppendLine("        var __itv = __it;");
                    b.Append("        __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, in __itv, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("        if (__qScope.DeclinedCollision) return;");
                }
                else
                {
                    b.AppendLine("        if (__it is null) {");
                    b.Append("            __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).AppendLine(", in __qScope);");
                    b.AppendLine("        } else {");
                    string uArg = uNullStruct ? "in __itv" : "__it";
                    if (uNullStruct) b.AppendLine("            var __itv = __it.Value;");
                    b.Append("            __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(uArg).Append(", ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("            if (__qScope.DeclinedCollision) return;");
                    b.AppendLine("        }");
                }
                if (supportIndentation)
                    b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
                return;
            }
            if (itemIsPoly)
            {
                b.Append("    foreach (var __it in ").Append(sourceExpr).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine("        if (__it is null) {");
                b.Append("            __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).AppendLine(", in __qScope);");
                b.AppendLine("        } else if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append("            __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                    .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                b.AppendLine("            if (__qScope.DeclinedCollision) return;");
                b.AppendLine("        } else {");
                if (IsAbstractOrInterface(nn))
                {
                    b.AppendLine("            global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    b.Append("            if (((global::System.Object)__it).GetType() != typeof(").Append(FormatTypeNoTupleNames(nn)).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append("            __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ")
                        .Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).Append(", false, ").Append(itemDepthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.AppendLine("            if (__qScope.DeclinedCollision) return;");
                }
                b.AppendLine("        }");
                if (supportIndentation)
                    b.AppendLine("        __wrote = true;");
                b.AppendLine("    }");
                return;
            }
            bool itemHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(nn));
            bool itemIsStruct = nn.TypeKind == TypeKind.Struct;
            bool itemIsNullableVal = IsNullableValueType(itemType);
            string itemArgPrefix = StructWriteParamMod(coreAssembly, nn);
            bool itemNeedsCopy = itemIsStruct && !itemIsNullableVal && HasNonReadOnlyStructGetter(coreAssembly, nn);
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            bool itemHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemHasQNameText = HasQNameTextMember(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemInQNameScope = qNameScopeModels.Contains(nn);
            string itemScopeVar = callerInQNameScope ? "__qScope" : "__qUScope";
            b.Append("    foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                b.AppendLine();
            }
            string itValVar = "__it";
            if (itemIsStruct && !itemIsNullableVal)
            {
                if (itemNeedsCopy)
                {
                    itValVar = "__itv";
                    b.AppendLine("        { var __itv = __it;");
                }
                else
                {
                    b.AppendLine("        {");
                }
            }
            else if (itemIsStruct)
            {
                itValVar = "__itv";
                b.AppendLine("        if (!__it.HasValue) {");
                if (usePolyScope)
                    b.Append("            __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).AppendLine(", in __qScope);");
                else if (modelHasNs)
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                else
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        } else { var __itv = __it.Value;");
            }
            else
            {
                b.AppendLine("        if (__it is null) {");
                if (usePolyScope)
                    b.Append("            __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(parentNsExpr).AppendLine(", in __qScope);");
                else if (modelHasNs)
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                else
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        } else {");
            }
            EmitIdentityGuard(b, itValVar, nn, "__idI");
            if (itemInQNameScope)
            {
                if (callerInQNameScope)
                {
                    b.AppendLine("            int __qUSav = __qScope.Count;");
                    if (hasPolyWrite) b.AppendLine("            int __qUHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                }
                else
                    b.AppendLine("            var __qUScope = new __QNameScope(Options.XmlEdition);");
                if (itemHasQNameAttrs || itemHasQNameText)
                    b.AppendLine("            int __qUSyn = 0;");
            }
            b.Append("            sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                if (itemHasQNameAttrs)
                    b.Append("            AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(", ").Append(Literal(itemNsOrNull ?? "")).Append(", ignoreDefault, ref ").Append(itemScopeVar).AppendLine(", ref __qUSyn);");
                else
                    b.Append("            AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).AppendLine(", ignoreDefault);");
            }
            if (itemHasQNameText)
            {
                string nsSpanExpr = modelHasNs
                    ? "(" + NamespaceCondition(itemNsOrNull) + " ? " + Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)"
                    : "global::System.ReadOnlySpan<byte>.Empty";
                b.Append("            Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(", ").Append(nsSpanExpr).Append(", ").Append(Literal(itemNsOrNull ?? "")).Append(", ref ").Append(itemScopeVar).AppendLine(", ref __qUSyn);");
                b.Append("            sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).AppendLine(");");
            }
            else
            {
                if (modelHasNs)
                {
                    b.Append("            if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (!itemHasText)
                {
                    b.Append("            int __tei = sb.Length;");
                    b.AppendLine();
                }
                b.Append("            sb.WriteByte((byte)'>');");
                b.AppendLine();
                b.Append("            Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).Append(itemHasDepth ? ", " + itemDepthExpr : "").Append(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "").Append(", ignoreNull, ignoreDefault").Append(itemInQNameScope ? ", ref " + itemScopeVar : "").Append(");");
                b.AppendLine();
                if (usePolyScope && itemInQNameScope)
                    b.AppendLine("            if (__qScope.DeclinedCollision) return;");
                if (itemHasText)
                    b.Append("            sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                else
                {
                    b.Append("            if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("            else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                }
                b.AppendLine();
            }
            if (itemInQNameScope && callerInQNameScope)
            {
                b.AppendLine("            __qScope.Restore(__qUSav);");
                if (hasPolyWrite) b.AppendLine("            __qScope.HistoryCount = __qUHst;");
            }
            b.Append("        }");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("        __wrote = true;");
                b.AppendLine();
            }
            b.Append("    }");
            b.AppendLine();
        }
    }

    private static void EmitWriteScalarCollectionItem(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        ITypeSymbol itemNamed,
        string itemName,
        string nsAttrLiteral,
        string? itemNsOrNull,
        bool dynamicNs,
        bool supportsUtf8Literals,
        string indent,
        INamedTypeSymbol? contextType = null,
        bool inQNameScope = false,
        bool scopedNil = false,
        string scopedParentNsExpr = "null")
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        void AppendOpenTag()
        {
            if (dynamicNs)
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.WriteByte((byte)'>'); ");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral + ">", supportsUtf8Literals)).Append("); ");
        }
        void AppendEmptyTag()
        {
            if (dynamicNs)
                b.Append("{ sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral + " />", supportsUtf8Literals)).Append(");");
        }
        void AppendNilTag()
        {
            if (scopedNil)
                b.Append("__WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(itemName, supportsUtf8Literals)).Append(", ").Append(NamespaceArgument(itemNsOrNull)).Append(", ").Append(scopedParentNsExpr).Append(", in __qScope);");
            else if (dynamicNs)
                b.Append("{ sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)).Append(");");
        }

        if (IsByteArray(itemNamed))
        {
            b.Append(indent).Append("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64((global::System.ReadOnlySpan<byte>)__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }

        var named = (INamedTypeSymbol)itemNamed;
        if (named.SpecialType == SpecialType.System_String)
        {
            b.Append(indent).Append("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            b.Append("AppendEscaped(ref sb, __it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsUriType(named))
        {
            b.Append(indent).Append("if (__it is not null && __it.OriginalString.Length > 0) { ");
            AppendOpenTag();
            b.Append("AppendEscaped(ref sb, __it.OriginalString); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsVersionType(named) || core.IsIPAddressType(named) || core.IsIPEndPointType(named))
        {
            b.Append(indent).Append("if (__it is not null) { ");
            AppendOpenTag();
            b.Append("sb.WriteFormat(__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsCultureInfoType(named))
        {
            b.Append(indent).Append("if (__it is not null && __it.Name.Length > 0) { ");
            AppendOpenTag();
            b.Append("sb.WriteFormat(__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsTimeZoneInfoType(named))
        {
            b.Append(indent).Append("if (__it is not null && __it.Id.Length > 0) { ");
            AppendOpenTag();
            b.Append("sb.WriteFormat(__it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(indent).Append("else if (__it is not null) ");
            AppendEmptyTag();
            b.AppendLine();
            b.Append(indent).Append("else ");
            AppendNilTag();
            b.AppendLine();
            return;
        }
        if (core.IsQualifiedNameType(named))
        {
            string openPrefixExpr = Utf8BytesExpr("<" + itemName, supportsUtf8Literals);
            string closeTagExpr = Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals);
            string itemDefaultNsLit = Literal(itemNsOrNull ?? "");
            string nsDeclExpr;
            string emptyTagExpr;
            if (dynamicNs)
            {
                nsDeclExpr = "(" + NamespaceCondition(itemNsOrNull) + " ? " + Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)";
                emptyTagExpr = "(" + NamespaceCondition(itemNsOrNull) + " ? " + Utf8BytesExpr("<" + itemName + nsAttrLiteral + " />", supportsUtf8Literals) + " : " + Utf8BytesExpr("<" + itemName + " />", supportsUtf8Literals) + ")";
            }
            else
            {
                nsDeclExpr = nsAttrLiteral.Length != 0 ? Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals) : "global::System.ReadOnlySpan<byte>.Empty";
                emptyTagExpr = Utf8BytesExpr("<" + itemName + nsAttrLiteral + " />", supportsUtf8Literals);
            }
            b.Append(indent).Append("if (__it is null) ");
            AppendNilTag();
            b.AppendLine();
            if (inQNameScope)
            {
                b.Append(indent).Append("else __WriteQNameElemInScope(ref sb, ").Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", __it.Name, __it.Namespace, __it.IsEmpty, ")
                    .Append(itemDefaultNsLit).AppendLine(", in __qScope);");
            }
            else
            {
                string writeMethod = core.IsXmlQualifiedNameType(named) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                b.Append(indent).Append("else sb.").Append(writeMethod).Append('(').Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", __it, ")
                    .Append(itemDefaultNsLit).AppendLine(", null, Options.XmlEdition);");
            }
            return;
        }

        bool isNullableVal = IsNullableValueType(itemType);
        string valExpr = isNullableVal ? "__itv" : "__it";
        string bodyIndent = isNullableVal ? indent + "    " : indent;
        if (isNullableVal)
        {
            b.Append(indent).Append("if (!__it.HasValue) ");
            AppendNilTag();
            b.AppendLine();
            b.Append(indent).Append("else { var __itv = __it.Value;");
            b.AppendLine();
        }

        if (core.IsXmlHexBinaryType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".Bytes.IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteHex(").Append(valExpr).Append(".Bytes); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (core.IsMemoryByteType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (core.IsReadOnlyMemoryByteType(named))
        {
            b.Append(bodyIndent).Append("if (!").Append(valExpr).Append(".IsEmpty) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (core.IsArraySegmentByteType(named))
        {
            b.Append(bodyIndent).Append("if (").Append(valExpr).Append(".Count > 0) { ");
            AppendOpenTag();
            b.Append("sb.WriteBase64(").Append(valExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
            b.AppendLine();
            b.Append(bodyIndent).Append("else ");
            AppendEmptyTag();
            b.AppendLine();
        }
        else if (named.TypeKind == TypeKind.Enum &&
                 TryAnalyzeFastEnum(coreAssembly, named, out var itemEnumPlan, contextType) &&
                 itemEnumPlan is not null &&
                 itemEnumPlan.CanFormatEmpty)
        {
            b.Append(bodyIndent).Append("{ ");
            if (dynamicNs)
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append("); if (").Append(NamespaceCondition(itemNsOrNull)).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)).Append("); ");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + itemName + nsAttrLiteral, supportsUtf8Literals)).Append("); ");
            b.Append("int __teItem = sb.Length; sb.WriteByte((byte)'>'); __WriteEnumUtf8_").Append(FastMethodName(named)).Append("(ref sb, ").Append(valExpr).Append("); ");
            b.Append("if (sb.Length > __teItem + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); ");
            b.Append("else { sb.Length = __teItem; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); } }");
            b.AppendLine();
        }
        else
        {
            b.Append(bodyIndent);
            AppendOpenTag();
            EmitWriteScalarValue(b, coreAssembly, named, valExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
            b.Append(" sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }

        if (isNullableVal)
        {
            b.Append(indent).Append('}');
            b.AppendLine();
        }
    }

    private static void EmitWriteScalarValue(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol type, string valueExpr, bool supportsUtf8Literals, bool isAttribute = false, INamedTypeSymbol? contextType = null)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast serializer.");
        var expr = (!SymbolEqualityComparer.Default.Equals(t, type) && t.IsValueType) ? valueExpr + ".Value" : valueExpr;
        if (named.TypeKind == TypeKind.Enum)
        {
            bool useAttrHelper = isAttribute &&
                TryAnalyzeFastEnum(coreAssembly, named, out var attrPlan, contextType) &&
                attrPlan is not null &&
                attrPlan.HasAttrSpecificEscapes;
            b.Append(useAttrHelper ? "__WriteEnumAttrUtf8_" : "__WriteEnumUtf8_")
                .Append(FastMethodName(named)).Append("(ref sb, ").Append(expr).Append(");");
            return;
        }
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("sb.Write(").Append(expr).Append(" ? ").Append(Utf8BytesExpr("true", supportsUtf8Literals)).Append(" : ").Append(Utf8BytesExpr("false", supportsUtf8Literals)).Append(");");
                return;
            case SpecialType.System_Char:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                b.Append("sb.WriteFormat(").Append(expr).Append(");");
                return;
            default:
            {
                var core = CoreAssemblyCache.Get(coreAssembly);
                if (core.IsUriType(named))
                {
                    b.Append("AppendEscaped(ref sb, ").Append(expr).Append(".OriginalString);");
                    return;
                }
                if (core.IsXmlHexBinaryType(named))
                {
                    b.Append("sb.WriteHex(").Append(expr).Append(".Bytes);");
                    return;
                }
                if (core.IsMemoryByteType(named))
                {
                    b.Append("sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(expr).Append(");");
                    return;
                }
                if (core.IsReadOnlyMemoryByteType(named))
                {
                    b.Append("sb.WriteBase64(").Append(expr).Append(");");
                    return;
                }
                if (core.IsArraySegmentByteType(named))
                {
                    b.Append("sb.WriteBase64(").Append(expr).Append(");");
                    return;
                }
                if (core.IsRuneType(named) || core.IsTimeZoneInfoType(named) || core.IsCultureInfoType(named))
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(isAttribute ? ", true);" : ");");
                    return;
                }
                if (core.IsBigIntegerType(named) || core.IsIPAddressType(named) || core.IsIPNetworkType(named) ||
                    core.IsIPEndPointType(named) || core.IsComplexType(named))
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                if (core.IsNet11ExtendedNumeric(named))
                {
                    b.Append("sb.WriteExtendedNumeric(").Append(expr).Append(");");
                    return;
                }
                if (core.IsVersionType(named))
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                if (named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() is "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid"
                    or "System.Half" or "System.Int128" or "System.UInt128" or "System.DateOnly" or "System.TimeOnly")
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                throw new InvalidOperationException($"'{named.ToDisplayString()}' is not a fast-write scalar; it falls back to the reflection writer.");
            }
        }
    }

    private static string EmitScalarParse(IAssemblySymbol coreAssembly, ITypeSymbol type, string textExpr = "r.ReadText()")
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast deserializer.");
        var text = textExpr;
        switch (named.SpecialType)
        {
            case SpecialType.System_String: return text;
            case SpecialType.System_Boolean: return "global::CoreXml.Internal.FastScalar.ParseBoolean(" + text + ")";
            case SpecialType.System_Char: return "global::CoreXml.Internal.FastScalar.ParseChar(" + text + ")";
            case SpecialType.System_Byte: return "global::CoreXml.Internal.FastScalar.ParseByte(" + text + ")";
            case SpecialType.System_SByte: return "global::CoreXml.Internal.FastScalar.ParseSByte(" + text + ")";
            case SpecialType.System_Int16: return "global::CoreXml.Internal.FastScalar.ParseInt16(" + text + ")";
            case SpecialType.System_UInt16: return "global::CoreXml.Internal.FastScalar.ParseUInt16(" + text + ")";
            case SpecialType.System_Int32: return "global::CoreXml.Internal.FastScalar.ParseInt32(" + text + ")";
            case SpecialType.System_UInt32: return "global::CoreXml.Internal.FastScalar.ParseUInt32(" + text + ")";
            case SpecialType.System_Int64: return "global::CoreXml.Internal.FastScalar.ParseInt64(" + text + ")";
            case SpecialType.System_UInt64: return "global::CoreXml.Internal.FastScalar.ParseUInt64(" + text + ")";
            case SpecialType.System_Single: return "global::CoreXml.Internal.FastScalar.ParseSingle(" + text + ")";
            case SpecialType.System_Double: return "global::CoreXml.Internal.FastScalar.ParseDouble(" + text + ")";
            case SpecialType.System_Decimal: return "global::CoreXml.Internal.FastScalar.ParseDecimal(" + text + ")";
            default: break;
        }
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (core.IsXmlHexBinaryType(named))
            return "global::CoreXml.Internal.FastScalar.ParseHexBinary(" + text + ")";
        if (core.IsMemoryByteType(named))
            return "global::CoreXml.Internal.FastScalar.ParseMemoryByte(" + text + ")";
        if (core.IsReadOnlyMemoryByteType(named))
            return "global::CoreXml.Internal.FastScalar.ParseReadOnlyMemoryByte(" + text + ")";
        if (core.IsArraySegmentByteType(named))
            return "global::CoreXml.Internal.FastScalar.ParseArraySegmentByte(" + text + ")";
        if (core.IsBigIntegerType(named))
            return "global::CoreXml.Internal.FastScalar.ParseBigInteger(" + text + ")";
        if (core.IsRuneType(named))
            return "global::CoreXml.Internal.FastScalar.ParseRune(" + text + ")";
        if (core.IsIPAddressType(named))
            return "global::CoreXml.Internal.FastScalar.ParseIPAddress(" + text + ")";
        if (core.IsIPNetworkType(named))
            return "global::CoreXml.Internal.FastScalar.ParseIPNetwork(" + text + ")";
        if (core.IsIPEndPointType(named))
            return "global::CoreXml.Internal.FastScalar.ParseIPEndPoint(" + text + ")";
        if (core.IsTimeZoneInfoType(named))
            return "global::CoreXml.Internal.FastScalar.ParseTimeZoneInfo(" + text + ")";
        if (core.IsCultureInfoType(named))
            return "global::CoreXml.Internal.FastScalar.ParseCultureInfo(" + text + ")";
        if (core.IsComplexType(named))
            return "global::CoreXml.Internal.FastScalar.ParseComplex(" + text + ")";
        if (core.IsNet11ExtendedNumeric(named))
            return "global::CoreXml.Internal.FastScalar.ParseExtendedNumeric<" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(" + text + ")";
        if (core.IsUriType(named))
            return "global::CoreXml.Internal.FastScalar.ParseUri(" + text + ")";
        if (core.IsVersionType(named))
            return "global::CoreXml.Internal.FastScalar.ParseVersion(" + text + ")";
        var name = named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        return name switch
        {
            "System.DateTime" => "global::CoreXml.Internal.FastScalar.ParseDateTime(" + text + ")",
            "System.DateTimeOffset" => "global::CoreXml.Internal.FastScalar.ParseDateTimeOffset(" + text + ")",
            "System.TimeSpan" => "global::CoreXml.Internal.FastScalar.ParseTimeSpan(" + text + ")",
            "System.Guid" => "global::CoreXml.Internal.FastScalar.ParseGuid(" + text + ")",
            "System.Half" => "global::CoreXml.Internal.FastScalar.ParseHalf(" + text + ")",
            "System.Int128" => "global::CoreXml.Internal.FastScalar.ParseInt128(" + text + ")",
            "System.UInt128" => "global::CoreXml.Internal.FastScalar.ParseUInt128(" + text + ")",
            "System.DateOnly" => "global::CoreXml.Internal.FastScalar.ParseDateOnly(" + text + ")",
            "System.TimeOnly" => "global::CoreXml.Internal.FastScalar.ParseTimeOnly(" + text + ")",
            _ => throw new InvalidOperationException("Unsupported scalar type in fast deserializer."),
        };
    }

    private static List<ITypeSymbol> ComputeFastWriteRootEntries(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<ITypeSymbol> rootEntries,
        Dictionary<ITypeSymbol, int> requests,
        HashSet<INamedTypeSymbol> writeModelSet,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        bool fastBase64 = CanEmitFastBase64Write(coreAssembly);
        var depthMemo = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var result = new List<ITypeSymbol>();
        foreach (var rootType in rootEntries)
        {
            if (requests.TryGetValue(rootType, out int mode) && mode != 0)
                continue;
            if (HasAnnotatedGenericModelType(module, rootType))
                continue;
            if (TryClassifyFastCollection(coreAssembly, module, rootType, out _, out var itemType))
            {
                var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                if (IsByteArray(itemUnwrapped))
                {
                    if (fastBase64) result.Add(rootType);
                }
                else if (itemUnwrapped is INamedTypeSymbol rawItemNamed)
                {
                    INamedTypeSymbol itemNamed = NormalizeTupleNamedType(rawItemNamed);
                    if (IsWriteSupportedScalarOrEnum(coreAssembly, itemNamed, extendedWriteScalars, contextType))
                    {
                        result.Add(rootType);
                    }
                    else if (IsFastEligibleModelKind(coreAssembly, module, itemNamed) && writeModelSet.Contains(itemNamed) &&
                        ((cyclicWriteModels is not null && cyclicWriteModels.Contains(itemNamed)) ||
                         ComputeStaticMaxWriteDepth(coreAssembly, module, itemNamed, writeModelSet, depthMemo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans) <= 63))
                    {
                        result.Add(rootType);
                    }
                }
            }
            else if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out var dictValType))
            {
                if (IsFastWriteRootDictionaryValueEligible(coreAssembly, module, dictValType, writeModelSet, extendedWriteScalars, fastBase64, depth: 0, contextType) &&
                    ((cyclicWriteModels is not null && RootContainsCyclicModel(coreAssembly, module, rootType, cyclicWriteModels)) ||
                     ComputeStaticTypeWriteDepth(coreAssembly, module, rootType, writeModelSet, depthMemo, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans) <= 64))
                {
                    result.Add(rootType);
                }
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                if (IsByteArray(unwrapped))
                {
                    if (fastBase64) result.Add(rootType);
                }
                else if (unwrapped is INamedTypeSymbol named && IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars, contextType))
                {
                    result.Add(rootType);
                }
            }
        }
        return result;
    }

    private static bool IsFastWriteRootDictionaryValueEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valType,
        HashSet<INamedTypeSymbol> writeModelSet,
        bool extendedWriteScalars,
        bool fastBase64,
        int depth,
        INamedTypeSymbol? contextType)
    {
        if (depth > MaxNestedFastDictionaryValueDepth)
            return false;
        if (TryClassifyFastCollection(coreAssembly, module, valType, out _, out var colItem))
        {
            var colItemUnwrapped = UnwrapNullable(coreAssembly, colItem);
            if (IsByteArray(colItemUnwrapped)) return fastBase64;
            return colItemUnwrapped is INamedTypeSymbol rawCn &&
                (IsWriteSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawCn), extendedWriteScalars, contextType) ||
                 (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawCn)) && writeModelSet.Contains(NormalizeTupleNamedType(rawCn))));
        }
        if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out var innerVal))
            return IsFastWriteRootDictionaryValueEligible(coreAssembly, module, innerVal, writeModelSet, extendedWriteScalars, fastBase64, depth + 1, contextType);
        var unwrapped = UnwrapNullable(coreAssembly, valType);
        if (IsByteArray(unwrapped)) return fastBase64;
        return unwrapped is INamedTypeSymbol rawNamed &&
            (IsWriteSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawNamed), extendedWriteScalars, contextType) ||
             (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNamed)) && writeModelSet.Contains(NormalizeTupleNamedType(rawNamed))));
    }

    private static void EmitFastWriteRootEntryDispatch(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        DictWritePlanTable dictWritePlans,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool emitStreamingOverloads,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
        HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null,
        HashSet<INamedTypeSymbol>? unionCiCollisionWriteModels = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        string full = FormatTypeNoTupleNames(rootType);
        string rootName = GetRootScalarOrCollectionWireName(coreAssembly, rootType);
        bool canBeNull = rootType.IsReferenceType || IsNullableValueType(rootType);
        string failRet = emitStreamingOverloads ? "return false;" : "{ bytes = null; return false; }";

        b.Append("if (type == typeof(").Append(full).AppendLine(")) {");
        if ((cyclicWriteModels is not null && RootContainsCyclicModel(coreAssembly, module, rootType, cyclicWriteModels)) ||
            (choiceOrArrayColModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, choiceOrArrayColModels)))
            b.Append("if (Options.IgnoreReferenceCycles) ").AppendLine(failRet);
        if (unionCiCollisionWriteModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, unionCiCollisionWriteModels))
            b.Append("if (Options.PropertyNameCaseInsensitive) ").AppendLine(failRet);
        if (polyAttrConflicts is { Count: > 0 })
            EmitPolyAttrConflictCheck(new SourceWriter(b), CollectRootEntryPolyAttrConflicts(coreAssembly, module, rootType, polyAttrConflicts), failRet);

        void EmitBeginBuffer()
        {
            if (!emitStreamingOverloads)
            {
                b.AppendLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                b.AppendLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(__init.AsSpan());");
                b.AppendLine("try {");
            }
        }

        void EmitEndBuffer()
        {
            if (emitStreamingOverloads)
            {
                b.AppendLine("return true;");
            }
            else
            {
                b.AppendLine("bytes = sb.ToArray();");
                b.AppendLine("return true;");
                b.AppendLine("} finally { sb.Dispose(); }");
            }
        }

        if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
        {
            var itemNamed = UnwrapNullable(coreAssembly, itemType);
            if (itemNamed is INamedTypeSymbol itemModel && modelsWithNonNullableImmutableArray.Contains(itemModel))
                b.Append("if (__ignoreDefault) ").AppendLine(failRet);

            b.AppendLine("if (value is null) {");
            if (canBeNull)
            {
                EmitBeginBuffer();
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                EmitEndBuffer();
            }
            else
            {
                b.AppendLine(failRet);
            }
            b.AppendLine("} else {");

            var unwrappedCol = UnwrapNullable(coreAssembly, rootType);
            string colFull = unwrappedCol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedNullableFormat);
            b.Append("if (value is not ").Append(colFull).Append(" __vc) ").AppendLine(failRet);
            if (colKind == FastCollectionKind.ImmutableArray)
                b.AppendLine("if (__vc.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");

            EmitBeginBuffer();
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("int __teR = sb.Length;");
            b.AppendLine("sb.WriteByte((byte)'>');");
            if (supportIndentation)
                b.AppendLine("bool __itemWroteR = false;");

            if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
            {
                b.AppendLine("foreach (var __it in __vc) {");
                if (supportIndentation)
                    b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, "Item", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, "    ", contextType);
                if (supportIndentation)
                    b.AppendLine("    __itemWroteR = true;");
                b.AppendLine("}");
            }
            else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
            {
                INamedTypeSymbol nn = NormalizeTupleNamedType(rawNn);
                bool itemIsUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nn);
                bool itemIsPoly = activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nn);
                bool itemHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(nn));
                if (itemIsUnion)
                {
                    bool uStruct = nn.TypeKind == TypeKind.Struct;
                    bool uNullStruct = uStruct && IsNullableValueType(itemType);
                    b.AppendLine("var __qRScope = new __QNameScope(Options.XmlEdition);");
                    b.AppendLine("foreach (var __it in __vc) {");
                    if (supportIndentation)
                        b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                    if (uStruct && !uNullStruct)
                    {
                        b.AppendLine("    var __itv = __it;");
                        b.Append("    __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, in __itv, ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                        b.Append("    if (__qRScope.DeclinedCollision) ").AppendLine(failRet);
                    }
                    else
                    {
                        b.AppendLine("    if (__it is null) {");
                        b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, in __qRScope);");
                        b.AppendLine("    } else {");
                        string uArg = uNullStruct ? "in __itv" : "__it";
                        if (uNullStruct) b.AppendLine("        var __itv = __it.Value;");
                        b.Append("        __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(uArg).Append(", ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                        b.Append("        if (__qRScope.DeclinedCollision) ").AppendLine(failRet);
                        b.AppendLine("    }");
                    }
                    if (supportIndentation)
                        b.AppendLine("    __itemWroteR = true;");
                    b.AppendLine("}");
                }
                else if (itemIsPoly)
                {
                    b.AppendLine("var __qRScope = new __QNameScope(Options.XmlEdition);");
                    b.AppendLine("foreach (var __it in __vc) {");
                    if (supportIndentation)
                        b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                    b.AppendLine("    if (__it is null) {");
                    b.Append("        __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, in __qRScope);");
                    b.AppendLine("    } else if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                    b.Append("        __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                    b.Append("        if (__qRScope.DeclinedCollision) ").AppendLine(failRet);
                    b.AppendLine("    } else {");
                    if (IsAbstractOrInterface(nn))
                    {
                        b.AppendLine("        global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    }
                    else
                    {
                        b.Append("        if (((global::System.Object)__it).GetType() != typeof(").Append(FormatTypeNoTupleNames(nn)).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        b.Append("        __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, __it, ").Append(Utf8BytesExpr("Item", supportsUtf8Literals)).AppendLine(", null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                        b.Append("        if (__qRScope.DeclinedCollision) ").AppendLine(failRet);
                    }
                    b.AppendLine("    }");
                    if (supportIndentation)
                        b.AppendLine("    __itemWroteR = true;");
                    b.AppendLine("}");
                }
                else
                {
                    bool itemIsStruct = nn.TypeKind == TypeKind.Struct;
                    bool itemIsNullableVal = IsNullableValueType(itemType);
                    string itemArgPrefix = StructWriteParamMod(coreAssembly, nn);
                    bool itemNeedsCopy = itemIsStruct && !itemIsNullableVal && HasNonReadOnlyStructGetter(coreAssembly, nn);
                    var itemHasText = GetTextMember(coreAssembly, nn) is not null;
                    bool itemHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    bool itemHasQNameText = HasQNameTextMember(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    bool itemInQNameScope = qNameScopeModels.Contains(nn);
                    b.AppendLine("foreach (var __it in __vc) {");
                    if (supportIndentation)
                        b.AppendLine("    if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                    string itValVar = "__it";
                    if (itemIsStruct && !itemIsNullableVal)
                    {
                        if (itemNeedsCopy)
                        {
                            itValVar = "__itv";
                            b.AppendLine("    { var __itv = __it;");
                        }
                        else
                        {
                            b.AppendLine("    {");
                        }
                    }
                    else if (itemIsStruct)
                    {
                        itValVar = "__itv";
                        b.AppendLine("    if (!__it.HasValue) {");
                        b.Append("        sb.Write(").Append(Utf8BytesExpr("<Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                        b.AppendLine("    } else { var __itv = __it.Value;");
                    }
                    else
                    {
                        b.AppendLine("    if (__it is null) {");
                        b.Append("        sb.Write(").Append(Utf8BytesExpr("<Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                        b.AppendLine("    } else {");
                    }
                    EmitIdentityGuard(b, itValVar, nn, "__idI");
                    if (itemInQNameScope)
                    {
                        b.AppendLine("        var __qRScope = new __QNameScope(Options.XmlEdition);");
                        if (hasPolyWrite) b.AppendLine("        __qRScope.HistoryCount++;");
                        if (itemHasQNameAttrs || itemHasQNameText)
                            b.AppendLine("        int __qRSyn = 0;");
                    }
                    b.Append("        sb.Write(").Append(Utf8BytesExpr("<Item", supportsUtf8Literals)).AppendLine(");");
                    if (HasAttributeProperties(coreAssembly, nn))
                    {
                        if (itemHasQNameAttrs)
                            b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).AppendLine(", \"\", __ignoreDefault, ref __qRScope, ref __qRSyn);");
                        else
                            b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).AppendLine(", __ignoreDefault);");
                    }
                    if (itemHasQNameText)
                    {
                        b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar).AppendLine(", global::System.ReadOnlySpan<byte>.Empty, \"\", ref __qRScope, ref __qRSyn);");
                        b.Append("        sb.Write(").Append(Utf8BytesExpr("</Item>", supportsUtf8Literals)).AppendLine(");");
                    }
                    else
                    {
                        if (!itemHasText)
                            b.AppendLine("        int __tei = sb.Length;");
                        b.AppendLine("        sb.WriteByte((byte)'>');");
                        b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(itemArgPrefix).Append(itValVar)
                            .Append(itemHasDepth ? ", 1" : "")
                            .Append(nsModels.Contains(nn) ? ", null" : "")
                            .Append(", __ignoreNull, __ignoreDefault")
                            .Append(itemInQNameScope ? ", ref __qRScope" : "")
                            .AppendLine(");");
                        if (hasPolyWrite && itemInQNameScope)
                            b.Append("        if (__qRScope.DeclinedCollision) ").AppendLine(failRet);
                        if (itemHasText)
                            b.Append("        sb.Write(").Append(Utf8BytesExpr("</Item>", supportsUtf8Literals)).AppendLine(");");
                        else
                        {
                            b.Append("        if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</Item>", supportsUtf8Literals)).AppendLine(");");
                            b.Append("        else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                        }
                    }
                    b.AppendLine("    }");
                    if (supportIndentation)
                        b.AppendLine("    __itemWroteR = true;");
                    b.AppendLine("}");
                }
            }

            if (supportIndentation)
                b.AppendLine("if (Options.WriteIndented && __itemWroteR) AppendLayout(ref sb, 0);");
            b.Append("if (sb.Length > __teR + 1) sb.Write(").Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).AppendLine(");");
            b.Append("else { sb.Length = __teR; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            EmitEndBuffer();
            b.AppendLine("}");
        }
        else if (dictWritePlans.TryGet(rootType, inQNameScope: hasPolyWrite && RootUsesPolyWriteScope(coreAssembly, module, rootType, qNameScopeModels), out var rootDictPlan) && rootDictPlan is not null)
        {
            var rootLeaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, rootType, rootLeaves);
            for (int li = 0; li < rootLeaves.Count; li++)
            {
                if (UnwrapNullable(coreAssembly, rootLeaves[li]) is INamedTypeSymbol leafModel &&
                    modelsWithNonNullableImmutableArray.Contains(leafModel))
                {
                    b.Append("if (__ignoreDefault) ").AppendLine(failRet);
                    break;
                }
            }
            b.AppendLine("if (value is null) {");
            EmitBeginBuffer();
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
            EmitEndBuffer();
            b.AppendLine("} else {");
            b.Append("if (value is not ").Append(rootDictPlan.ParamDisplay).Append(" __vd) ").AppendLine(failRet);
            EmitBeginBuffer();
            if (rootDictPlan.InQNameScope)
                b.AppendLine("var __qScope = new __QNameScope(Options.XmlEdition);");
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("int __teR = sb.Length;");
            b.AppendLine("sb.WriteByte((byte)'>');");
            bool rootDictHasDepth = supportIndentation || rootDictPlan.HasCyclicValue;
            b.Append("__WriteDict_").Append(rootDictPlan.Id).Append("(ref sb, __vd")
                .Append(rootDictHasDepth ? ", 0" : "")
                .Append(", false, __ignoreNull, __ignoreDefault")
                .Append(rootDictPlan.InQNameScope ? ", ref __qScope" : "")
                .AppendLine(");");
            if (hasPolyWrite && rootDictPlan.InQNameScope)
                b.Append("if (__qScope.DeclinedCollision) ").AppendLine(failRet);
            if (supportIndentation)
                b.Append("if (sb.Length > __teR + 1) { if (Options.WriteIndented) AppendLayout(ref sb, 0); sb.Write(").Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).AppendLine("); }");
            else
                b.Append("if (sb.Length > __teR + 1) sb.Write(").Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).AppendLine(");");
            b.Append("else { sb.Length = __teR; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            EmitEndBuffer();
            b.AppendLine("}");
        }
        else
        {
            var unwrapped = UnwrapNullable(coreAssembly, rootType);
            string unwrappedFull = FormatTypeNoTupleNames(unwrapped);
            var core = CoreAssemblyCache.Get(coreAssembly);
            b.AppendLine("if (value is null) {");
            if (canBeNull)
            {
                EmitBeginBuffer();
                b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                EmitEndBuffer();
            }
            else
            {
                b.AppendLine(failRet);
            }
            b.AppendLine("} else {");
            if (unwrapped is INamedTypeSymbol ipRoot && core.IsIPAddressType(ipRoot))
            {
                b.Append("if (value is not global::System.Net.IPAddress __sv || (value.GetType() != typeof(global::System.Net.IPAddress) && (!value.GetType().IsNested || value.GetType().DeclaringType != typeof(global::System.Net.IPAddress)))) ")
                    .AppendLine(failRet);
            }
            else
            {
                b.Append("if (value.GetType() != typeof(").Append(unwrappedFull).Append(")) ").AppendLine(failRet);
                b.Append("var __sv = (").Append(unwrappedFull).AppendLine(")value;");
            }

            EmitBeginBuffer();
            if (IsByteArray(unwrapped))
            {
                b.Append("if (__sv.Length > 0) { sb.Write(").Append(Utf8BytesExpr("<" + rootName + ">", supportsUtf8Literals))
                    .Append("); sb.WriteBase64((global::System.ReadOnlySpan<byte>)__sv); sb.Write(")
                    .Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).AppendLine("); }");
                b.Append("else sb.Write(").Append(Utf8BytesExpr("<" + rootName + " />", supportsUtf8Literals)).AppendLine(");");
            }
            else if (unwrapped is INamedTypeSymbol qRoot && core.IsQualifiedNameType(qRoot))
            {
                string writeMethod = core.IsXmlQualifiedNameType(qRoot) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                b.Append("sb.").Append(writeMethod).Append('(')
                    .Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).Append(", global::System.ReadOnlySpan<byte>.Empty, ")
                    .Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).Append(", ")
                    .Append(Utf8BytesExpr("<" + rootName + " />", supportsUtf8Literals))
                    .AppendLine(", __sv, \"\", null, Options.XmlEdition);");
            }
            else if (unwrapped is INamedTypeSymbol namedScalar)
            {
                if (IsSelfClosingEmptyScalar(coreAssembly, namedScalar, contextType))
                {
                    b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName, supportsUtf8Literals)).AppendLine(");");
                    b.AppendLine("int __teR = sb.Length;");
                    b.AppendLine("sb.WriteByte((byte)'>');");
                    EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, "__sv", rootName, "__teR", supportsUtf8Literals, "");
                    b.AppendLine();
                }
                else
                {
                    b.Append("sb.Write(").Append(Utf8BytesExpr("<" + rootName + ">", supportsUtf8Literals)).AppendLine(");");
                    EmitWriteScalarValue(b, coreAssembly, namedScalar, "__sv", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    b.AppendLine();
                    b.Append("sb.Write(").Append(Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)).AppendLine(");");
                }
            }
            EmitEndBuffer();
            b.AppendLine("}");
        }
        b.AppendLine("}");
    }

    private sealed class DictWritePlan
    {
        public int Id { get; }
        public ITypeSymbol DictType { get; }
        public FastDictionaryKind Kind { get; }
        public ITypeSymbol ValueType { get; }
        public string ParamDisplay { get; }
        public bool InQNameScope { get; }
        public bool HasCyclicValue { get; }
        public DictWritePlan? InnerDictPlan { get; }

        public DictWritePlan(
            int id,
            ITypeSymbol dictType,
            FastDictionaryKind kind,
            ITypeSymbol valueType,
            string paramDisplay,
            bool inQNameScope,
            bool hasCyclicValue,
            DictWritePlan? innerDictPlan)
        {
            Id = id;
            DictType = dictType;
            Kind = kind;
            ValueType = valueType;
            ParamDisplay = paramDisplay;
            InQNameScope = inQNameScope;
            HasCyclicValue = hasCyclicValue;
            InnerDictPlan = innerDictPlan;
        }
    }

    private sealed class DictWritePlanTable
    {
        private readonly Dictionary<(string Key, bool InQNameScope), DictWritePlan> _byKey = new();
        public List<DictWritePlan> Plans { get; } = [];

        private static string KeyFor(ITypeSymbol dictType) =>
            FormatTypeNoTupleNames(dictType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);

        public bool TryGet(ITypeSymbol dictType, bool inQNameScope, out DictWritePlan? plan) =>
            _byKey.TryGetValue((KeyFor(dictType), inQNameScope), out plan);

        public static DictWritePlanTable Build(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> writeModels,
            List<ITypeSymbol> fastWriteRoots,
            HashSet<INamedTypeSymbol> qNameScopeModels,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            var table = new DictWritePlanTable();
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });

            DictWritePlan Register(ITypeSymbol dictType, bool inQNameScope)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue((key, inQNameScope), out var existing))
                    return existing;
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var dictKind, out var valType);
                DictWritePlan? innerPlan = TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _)
                    ? Register(valType, inQNameScope)
                    : null;
                bool hasCyclic = cyclicWriteModels is not null && RootContainsCyclicModel(coreAssembly, module, dictType, cyclicWriteModels);
                var plan = new DictWritePlan(table.Plans.Count, dictType, dictKind, valType, key, inQNameScope, hasCyclic, innerPlan);
                table._byKey[(key, inQNameScope)] = plan;
                table.Plans.Add(plan);
                return plan;
            }

            void ScanTypeForDict(ITypeSymbol type, bool inScope, int depth = 0)
            {
                if (depth > MaxNestedFastDictionaryValueDepth + 2) return;
                if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out _))
                {
                    Register(type, inScope);
                    return;
                }
                if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var it))
                    ScanTypeForDict(it, inScope, depth + 1);
            }

            foreach (var m in writeModels)
            {
                bool inScope = qNameScopeModels.Contains(m);
                if (activeUnionWritePlans is not null && activeUnionWritePlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        ScanTypeForDict(up.Cases[ci].NonNullCaseType, inScope: true);
                    continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter) continue;
                    if (elem.ChoicePlan is { } cp)
                    {
                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                            ScanTypeForDict(cp.Branches[bi].BranchType, inScope);
                        continue;
                    }
                    if (elem.ArrayItemRules.Length > 0)
                    {
                        for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                            if (elem.ArrayItemRules[ri].ItemType is { } rt) ScanTypeForDict(rt, inScope);
                    }
                    ScanTypeForDict(elem.Type, inScope);
                }
            }
            foreach (var rootType in fastWriteRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType, inQNameScope: hasPolyWrite && RootUsesPolyWriteScope(coreAssembly, module, rootType, qNameScopeModels));
            }
            return table;
        }

        public void EmitHelpers(
            StringBuilder b,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> writeModels,
            HashSet<INamedTypeSymbol> nsModels,
            HashSet<INamedTypeSymbol> qNameScopeModels,
            bool supportIndentation,
            bool supportsUtf8Literals,
            bool canDictKeyPolicy,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            if (Plans.Count == 0)
                return;
            if (canDictKeyPolicy)
            {
                b.AppendLine("private static string __TransformDictKey(string rawKey, global::CoreXml.XmlNamingPolicy keyPolicy, ref global::System.Collections.Generic.HashSet<string>? seenKeys) {");
                b.AppendLine("    global::System.ArgumentNullException.ThrowIfNull(rawKey, \"key\");");
                b.AppendLine("    string converted = keyPolicy.ConvertName(rawKey) ?? throw new global::System.InvalidOperationException(\"The dictionary key naming policy returned null.\");");
                b.AppendLine("    seenKeys ??= new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);");
                b.AppendLine("    if (!seenKeys.Add(converted)) throw new global::CoreXml.XmlProcessingException(\"Dictionary key naming policy produced duplicate key '\" + converted + \"'.\");");
                b.AppendLine("    return converted;");
                b.AppendLine("}");
            }
            for (int i = 0; i < Plans.Count; i++)
                EmitWriteHelper(b, Plans[i], coreAssembly, module, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, canDictKeyPolicy, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        }

        private static void EmitWriteHelper(
            StringBuilder b,
            DictWritePlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> writeModels,
            HashSet<INamedTypeSymbol> nsModels,
            HashSet<INamedTypeSymbol> qNameScopeModels,
            bool supportIndentation,
            bool supportsUtf8Literals,
            bool canDictKeyPolicy,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
            HashSet<INamedTypeSymbol>? cyclicWriteModels,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
            bool usePolyScope = hasPolyWrite && plan.InQNameScope;
            bool hasDepth = supportIndentation || plan.HasCyclicValue;
            b.Append("private void __WriteDict_").Append(plan.Id)
                .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(plan.ParamDisplay).Append(" __dict")
                .Append(hasDepth ? ", int dictDepth" : "")
                .Append(", bool __entryNeedsEmptyNs, bool ignoreNull, bool ignoreDefault")
                .Append(plan.InQNameScope ? ", ref __QNameScope __qScope" : "")
                .AppendLine(") {");
            if (canDictKeyPolicy)
            {
                b.AppendLine("    var __kp = Options.DictionaryKeyPolicy;");
                b.AppendLine("    global::System.Collections.Generic.HashSet<string>? __seenKeys = null;");
            }
            b.AppendLine("    foreach (var __kv in __dict) {");
            b.AppendLine("        string __k = __kv.Key;");
            if (canDictKeyPolicy)
            {
                if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                {
                    b.AppendLine("        if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                    b.AppendLine("        else if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                }
                else
                {
                    b.AppendLine("        if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                }
            }
            else if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
            {
                b.AppendLine("        if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
            }
            if (supportIndentation)
                b.AppendLine("        if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
            if (usePolyScope)
                b.AppendLine("        int __qEHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<Entry key=\"", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("        if (__k.Length != 0) AppendEscapedAttr(ref sb, __k);");
            b.Append("        sb.Write(__entryNeedsEmptyNs ? ").Append(Utf8BytesExpr("\" xmlns=\"\">", supportsUtf8Literals))
                .Append(" : ").Append(Utf8BytesExpr("\">", supportsUtf8Literals)).AppendLine(");");
            if (supportIndentation)
                b.AppendLine("        if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2);");
            b.AppendLine("        var __dv = __kv.Value;");

            if (plan.InnerDictPlan is { } innerDict)
            {
                if (usePolyScope)
                    b.Append("        if (__dv is null) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr("Value", supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                else
                    b.Append("        if (__dv is null) sb.Write(").Append(Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        else {");
                if (usePolyScope) b.AppendLine("            int __qVHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                b.Append("            sb.Write(").Append(Utf8BytesExpr("<Value", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("            int __teV = sb.Length;");
                b.AppendLine("            sb.WriteByte((byte)'>');");
                b.Append("            __WriteDict_").Append(innerDict.Id).Append("(ref sb, __dv")
                    .Append((supportIndentation || innerDict.HasCyclicValue) ? ", dictDepth + 2" : "")
                    .Append(", false, ignoreNull, ignoreDefault")
                    .Append(innerDict.InQNameScope ? ", ref __qScope" : "")
                    .AppendLine(");");
                if (usePolyScope) b.AppendLine("            __qScope.HistoryCount = __qVHst; if (__qScope.DeclinedCollision) { __qScope.HistoryCount = __qEHst; return; }");
                if (supportIndentation)
                    b.Append("            if (sb.Length > __teV + 1) { if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2); sb.Write(").Append(Utf8BytesExpr("</Value>", supportsUtf8Literals)).AppendLine("); }");
                else
                    b.Append("            if (sb.Length > __teV + 1) sb.Write(").Append(Utf8BytesExpr("</Value>", supportsUtf8Literals)).AppendLine(");");
                b.Append("            else { sb.Length = __teV; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.AppendLine("        }");
            }
            else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
            {
                EmitWriteDictNestedCollectionValue(b, plan.ValueType, colKind, colItem, coreAssembly, module, writeModels, nsModels, qNameScopeModels, plan.InQNameScope, supportIndentation, hasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            }
            else
            {
                var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                if (IsByteArray(valUnwrapped) || (valUnwrapped is INamedTypeSymbol ns && IsWriteSupportedScalarOrEnum(coreAssembly, ns, extendedWriteScalars: true, contextType)))
                {
                    b.AppendLine("        var __it = __dv;");
                    EmitWriteScalarCollectionItem(b, coreAssembly, plan.ValueType, valUnwrapped, "Value", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, "        ", contextType, inQNameScope: plan.InQNameScope, scopedNil: usePolyScope);
                }
                else if (valUnwrapped is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
                {
                    EmitWriteDictModelValue(b, NormalizeTupleNamedType(rawNn), IsNullableValueType(plan.ValueType), coreAssembly, module, nsModels, qNameScopeModels, plan.InQNameScope, supportIndentation, hasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, "        ", "Value", hasDepth ? "dictDepth + 2" : "2", "__dv", activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                }
            }

            if (usePolyScope)
                b.AppendLine("        __qScope.HistoryCount = __qEHst; if (__qScope.DeclinedCollision) return;");
            if (supportIndentation)
                b.AppendLine("        if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("</Entry>", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("    }");
            b.AppendLine("}");
        }

        public static void EmitWriteDictModelValue(
            StringBuilder b,
            INamedTypeSymbol nn,
            bool isNullableValueType,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> nsModels,
            HashSet<INamedTypeSymbol> qNameScopeModels,
            bool callerInQNameScope,
            bool supportIndentation,
            bool callerHasDepth,
            bool supportsUtf8Literals,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            string indent,
            string elemName,
            string depthExpr,
            string valVar,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
            bool usePolyScope = hasPolyWrite && callerInQNameScope;
            if (activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nn))
            {
                bool uStruct = nn.TypeKind == TypeKind.Struct;
                if (uStruct && !isNullableValueType)
                {
                    b.Append(indent).Append("{ var __udv = ").Append(valVar).AppendLine(";");
                    b.Append(indent).Append("    __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, in __udv, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                        .Append(", null, null, false, ").Append(depthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.Append(indent).AppendLine("    if (__qScope.DeclinedCollision) return;");
                    b.Append(indent).AppendLine("}");
                }
                else
                {
                    b.Append(indent).Append("if (").Append(valVar).Append(" is null) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                    b.Append(indent).AppendLine("else {");
                    string uArg = isNullableValueType ? "in __udv" : valVar;
                    if (isNullableValueType) b.Append(indent).Append("    var __udv = ").Append(valVar).AppendLine(".Value;");
                    b.Append(indent).Append("    __WriteUnion_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(uArg).Append(", ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                        .Append(", null, null, false, ").Append(depthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.Append(indent).AppendLine("    if (__qScope.DeclinedCollision) return;");
                    b.Append(indent).AppendLine("}");
                }
                return;
            }
            if (activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nn))
            {
                b.Append(indent).Append("if (").Append(valVar).Append(" is null) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                b.Append(indent).AppendLine("else if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append(indent).Append("    __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(valVar).Append(", ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                    .Append(", null, null, false, ").Append(depthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                b.Append(indent).AppendLine("    if (__qScope.DeclinedCollision) return;");
                b.Append(indent).AppendLine("} else {");
                if (IsAbstractOrInterface(nn))
                {
                    b.Append(indent).AppendLine("    global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    b.Append(indent).Append("    if (((global::System.Object)").Append(valVar).Append(").GetType() != typeof(").Append(FormatTypeNoTupleNames(nn)).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append(indent).Append("    __WritePoly_").Append(FastMethodName(nn)).Append("(ref sb, ").Append(valVar).Append(", ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                        .Append(", null, null, false, ").Append(depthExpr).AppendLine(", ignoreNull, ignoreDefault, ref __qScope);");
                    b.Append(indent).AppendLine("    if (__qScope.DeclinedCollision) return;");
                }
                b.Append(indent).AppendLine("}");
                return;
            }
            bool itemHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(nn));
            bool isStruct = nn.TypeKind == TypeKind.Struct;
            string argPrefix = StructWriteParamMod(coreAssembly, nn);
            bool needsCopy = isStruct && !isNullableValueType && HasNonReadOnlyStructGetter(coreAssembly, nn);
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            bool itemHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemHasQNameText = HasQNameTextMember(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemInQNameScope = qNameScopeModels.Contains(nn);
            string itemScopeVar = callerInQNameScope ? "__qScope" : "__qDScope";
            string effectiveVar = valVar;
            if (isStruct && !isNullableValueType)
            {
                if (needsCopy)
                {
                    effectiveVar = valVar + "v";
                    b.Append(indent).Append("{ var ").Append(effectiveVar).Append(" = ").Append(valVar).AppendLine(";");
                }
                else
                {
                    b.Append(indent).AppendLine("{");
                }
            }
            else if (isStruct)
            {
                effectiveVar = valVar + "v";
                if (usePolyScope)
                    b.Append(indent).Append("if (!").Append(valVar).Append(".HasValue) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                else
                    b.Append(indent).Append("if (!").Append(valVar).Append(".HasValue) sb.Write(").Append(Utf8BytesExpr("<" + elemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.Append(indent).Append("else { var ").Append(effectiveVar).Append(" = ").Append(valVar).AppendLine(".Value;");
            }
            else
            {
                if (usePolyScope)
                    b.Append(indent).Append("if (").Append(valVar).Append(" is null) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                else
                    b.Append(indent).Append("if (").Append(valVar).Append(" is null) sb.Write(").Append(Utf8BytesExpr("<" + elemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.Append(indent).AppendLine("else {");
            }
            b.Append(indent).Append("    ");
            EmitIdentityGuard(b, effectiveVar, nn, "__idD");
            if (itemInQNameScope)
            {
                if (callerInQNameScope)
                {
                    b.Append(indent).AppendLine("    int __qDSav = __qScope.Count;");
                    if (hasPolyWrite) b.Append(indent).AppendLine("    int __qDHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                }
                else
                    b.Append(indent).AppendLine("    var __qDScope = new __QNameScope(Options.XmlEdition);");
                if (itemHasQNameAttrs || itemHasQNameText)
                    b.Append(indent).AppendLine("    int __qDSyn = 0;");
            }
            b.Append(indent).Append("    sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).AppendLine(");");
            if (HasAttributeProperties(coreAssembly, nn))
            {
                if (itemHasQNameAttrs)
                    b.Append(indent).Append("    AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(argPrefix).Append(effectiveVar).Append(", \"\", ignoreDefault, ref ").Append(itemScopeVar).AppendLine(", ref __qDSyn);");
                else
                    b.Append(indent).Append("    AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, ").Append(argPrefix).Append(effectiveVar).AppendLine(", ignoreDefault);");
            }
            if (itemHasQNameText)
            {
                b.Append(indent).Append("    Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(argPrefix).Append(effectiveVar).Append(", global::System.ReadOnlySpan<byte>.Empty, \"\", ref ").Append(itemScopeVar).AppendLine(", ref __qDSyn);");
                b.Append(indent).Append("    sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine(");");
            }
            else
            {
                b.Append(indent).AppendLine("    int __tei = sb.Length;");
                b.Append(indent).AppendLine("    sb.WriteByte((byte)'>');");
                b.Append(indent).Append("    Serialize").Append(FastMethodName(nn)).Append("(ref sb, ").Append(argPrefix).Append(effectiveVar)
                    .Append(itemHasDepth ? ", " + depthExpr : "")
                    .Append(nsModels.Contains(nn) ? ", null" : "")
                    .Append(", ignoreNull, ignoreDefault")
                    .Append(itemInQNameScope ? ", ref " + itemScopeVar : "")
                    .AppendLine(");");
                if (usePolyScope && itemInQNameScope)
                    b.Append(indent).AppendLine("    if (__qScope.DeclinedCollision) return;");
                if (itemHasText && !IsNullableValueType(GetTextMember(coreAssembly, nn)!.Type))
                    b.Append(indent).Append("    sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine(");");
                else
                {
                    b.Append(indent).Append("    if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine(");");
                    b.Append(indent).Append("    else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                }
            }
            if (itemInQNameScope && callerInQNameScope)
            {
                b.Append(indent).AppendLine("    __qScope.Restore(__qDSav);");
                if (hasPolyWrite) b.Append(indent).AppendLine("    __qScope.HistoryCount = __qDHst;");
            }
            b.Append(indent).AppendLine("}");
        }

        public static void EmitWriteDictNestedCollectionValue(
            StringBuilder b,
            ITypeSymbol colType,
            FastCollectionKind colKind,
            ITypeSymbol itemType,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> writeModels,
            HashSet<INamedTypeSymbol> nsModels,
            HashSet<INamedTypeSymbol> qNameScopeModels,
            bool callerInQNameScope,
            bool supportIndentation,
            bool callerHasDepth,
            bool supportsUtf8Literals,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
            bool usePolyScope = hasPolyWrite && callerInQNameScope;
            bool isImm = colKind == FastCollectionKind.ImmutableArray;
            bool isNullableImm = isImm && IsNullableValueType(colType);
            string seqVar;
            if (isNullableImm)
            {
                if (usePolyScope)
                    b.Append("        if (!__dv.HasValue) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr("Value", supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                else
                    b.Append("        if (!__dv.HasValue) sb.Write(").Append(Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        else {");
                b.AppendLine("            var __cval = __dv.Value; if (__cval.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                seqVar = "__cval";
            }
            else if (isImm)
            {
                b.AppendLine("        {");
                b.AppendLine("            if (__dv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                seqVar = "__dv";
            }
            else
            {
                if (usePolyScope)
                    b.Append("        if (__dv is null) __WriteNilScoped(ref sb, ").Append(Utf8BytesExpr("Value", supportsUtf8Literals)).AppendLine(", null, null, in __qScope);");
                else
                    b.Append("        if (__dv is null) sb.Write(").Append(Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("        else {");
                seqVar = "__dv";
            }

            if (usePolyScope) b.AppendLine("            int __qVHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
            b.Append("            sb.Write(").Append(Utf8BytesExpr("<Value", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("            int __teV = sb.Length;");
            b.AppendLine("            sb.WriteByte((byte)'>');");
            var itemNamed = UnwrapNullable(coreAssembly, itemType);
            if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
            {
                b.Append("            foreach (var __it in ").Append(seqVar).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("                if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 3);");
                EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, "Item", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, "                ", contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope);
                b.AppendLine("            }");
            }
            else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
            {
                b.Append("            foreach (var __it in ").Append(seqVar).AppendLine(") {");
                if (supportIndentation)
                    b.AppendLine("                if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 3);");
                EmitWriteDictModelValue(b, NormalizeTupleNamedType(rawNn), IsNullableValueType(itemType), coreAssembly, module, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, "                ", "Item", callerHasDepth ? "dictDepth + 3" : "3", "__it", activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                b.AppendLine("            }");
            }
            if (usePolyScope) b.AppendLine("            __qScope.HistoryCount = __qVHst; if (__qScope.DeclinedCollision) return;");
            if (supportIndentation)
                b.Append("            if (sb.Length > __teV + 1) { if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2); sb.Write(").Append(Utf8BytesExpr("</Value>", supportsUtf8Literals)).AppendLine("); }");
            else
                b.Append("            if (sb.Length > __teV + 1) sb.Write(").Append(Utf8BytesExpr("</Value>", supportsUtf8Literals)).AppendLine(");");
            b.Append("            else { sb.Length = __teV; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            b.AppendLine("        }");
        }
    }
}
