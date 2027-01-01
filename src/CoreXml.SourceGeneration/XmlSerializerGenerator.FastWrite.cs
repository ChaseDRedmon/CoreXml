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
        out HashSet<INamedTypeSymbol> cyclicWriteModels,
        Dictionary<INamedTypeSymbol, string>? bailoutReasons = null)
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
            else if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                bailoutReasons[model] = reason;
        }

        void PruneUnreferenced()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var model in supported.ToArray())
                {
                    if (!AreAllWriteReferencedModelsEligible(coreAssembly, module, model, supported, extendedWriteScalars, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans, out INamedTypeSymbol? ineligibleChild))
                    {
                        supported.Remove(model);
                        if (bailoutReasons is not null && ineligibleChild is not null && !bailoutReasons.ContainsKey(model))
                            bailoutReasons[model] = FormatCascadedBailoutReason(ineligibleChild, bailoutReasons);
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
                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                    bailoutReasons[model] = "static write depth exceeds default MaxDepth (64)";
                depthPruned = true;
            }
        }
        if (depthPruned)
        {
            PruneUnreferenced();
            cyclicWriteModels.IntersectWith(supported);
        }
        return [.. models.Where(m => supported.Contains(m))];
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
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans,
        out INamedTypeSymbol? ineligibleChild)
    {
        ineligibleChild = null;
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
                            ineligibleChild = childNamed;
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
                {
                    ineligibleChild = pp.DerivedEntries[i].DerivedType;
                    return false;
                }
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
                        ineligibleChild = childNamed;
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

    private static void EmitRootOpenTag(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr, bool hasQNameAttrs = false, string vVar = "__v")
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            string valArg = StructWriteParamMod(coreAssembly, m) + vVar;
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
            if (hasQNameAttrs)
                w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {valArg}, {Literal(rootNs)}, {ignoreDefaultExpr}, ref __qScope, ref __qSyn);");
            else
                w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {valArg}, {ignoreDefaultExpr});");
            if (nsSuffix.Length != 0)
                w.WriteLine($"sb.Write({Utf8BytesExpr(nsSuffix + ">", supportsUtf8Literals)});");
            else
                w.WriteLine("sb.WriteByte((byte)'>');");
        }
        else
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + nsSuffix + ">", supportsUtf8Literals)});");
        }
    }

    private static void EmitRootCloseTag(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals) =>
        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + GetFastRoot(coreAssembly, m) + ">", supportsUtf8Literals)});");

    private static void EmitRootSelfCloseTag(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr, bool hasQNameAttrs = false, string vVar = "__v")
    {
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            string valArg = StructWriteParamMod(coreAssembly, m) + vVar;
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
            if (hasQNameAttrs)
                w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {valArg}, {Literal(rootNs)}, {ignoreDefaultExpr}, ref __qScope, ref __qSyn);");
            else
                w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {valArg}, {ignoreDefaultExpr});");
            w.WriteLine($"sb.Write({Utf8BytesExpr(nsSuffix + " />", supportsUtf8Literals)});");
        }
        else
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + nsSuffix + " />", supportsUtf8Literals)});");
        }
    }

    private static void EmitNestedElementOpen(SourceWriter w, string xmlName, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol nested, string sourceExpr, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string? childNs, bool supportsUtf8Literals, bool callerInQNameScope, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, string scopeVar = "__qScope", string synVar = "__qSyn")
    {
        _ = callerInQNameScope;
        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
        if (HasAttributeProperties(coreAssembly, nested))
        {
            string argExpr = StructWriteParamMod(coreAssembly, nested) + sourceExpr;
            if (HasQNameAttribute(coreAssembly, module, nested, contextPreserveInitOnly, contextPropertyNamingPolicy))
                w.WriteLine($"AppendAttributes{FastMethodName(nested)}(ref sb, {argExpr}, {Literal(childNs ?? "")}, ignoreDefault, ref {scopeVar}, ref {synVar});");
            else
                w.WriteLine($"AppendAttributes{FastMethodName(nested)}(ref sb, {argExpr}, ignoreDefault);");
        }
        if (nsModels.Contains(model))
            w.WriteLine($"if ({NamespaceCondition(childNs)}) sb.Write({Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)});");
    }

    private static void EmitIdentityGuard(SourceWriter w, string sourceExpr, INamedTypeSymbol model, string localName = "__ident")
    {
        if (model.TypeKind == TypeKind.Struct) return;
        var full = FormatTypeNoTupleNames(model);
        w.WriteLine($"global::System.Object? {localName} = {sourceExpr};");
        w.WriteLine($"if ({localName} is not null && {localName}.GetType() != typeof({full})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
    }

    private static void EmitQNameWriteScopeHelpers(SourceWriter w, bool supportsUtf8Literals)
    {
        string xmlnsPfx = Utf8BytesExpr(" xmlns:", supportsUtf8Literals);
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        using (w.TypeDeclaration("private struct __QNameScope"))
        {
            w.WriteLine("public readonly global::CoreXml.Xml10Edition Edition;");
            w.WriteLine("private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
            w.WriteLine("public __QNameScope(global::CoreXml.Xml10Edition edition) { Edition = edition; _syn = null; }");
            w.WriteLine("public readonly int Count => _syn?.Count ?? 0;");
            w.WriteLine("public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
            using (w.Method("public readonly string? TryLookup(string ns, string defaultNs)"))
            {
                w.WriteLine("if (ns.Length == 0) return string.Empty;");
                w.WriteLine("if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    w.WriteLine("for (int i = s.Count - 1; i >= 0; i--)");
                    using (w.IndentScope())
                        w.WriteLine("if (string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) return s[i].Key;");
                }
                w.WriteLine("return defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null;");
            }
            using (w.Method("public readonly string Alloc(ref int idx)"))
            {
                using (w.While("true"))
                {
                    w.WriteLine("idx = checked(idx + 1);");
                    w.WriteLine("string cand = \"q\" + idx.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
                    w.WriteLine("bool taken = false;");
                    using (w.If("_syn is { Count: > 0 } s"))
                    {
                        w.WriteLine("for (int i = s.Count - 1; i >= 0; i--)");
                        using (w.IndentScope())
                            w.WriteLine("if (string.Equals(s[i].Key, cand, global::System.StringComparison.Ordinal)) { taken = true; break; }");
                    }
                    w.WriteLine("if (!taken) return cand;");
                }
            }
            w.WriteLine("public void Push(string pfx, string ns) => (_syn ??= new()).Add(new(pfx, ns));");
        }
        using (w.Method("private static void __ValidateQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition)"))
        {
            w.WriteLine("if (localName.Length == 0) throw new global::System.ArgumentException(\"A qualified name with a non-empty namespace must have a non-empty local name.\", \"localName\");");
            w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(localName, edition)) throw new global::System.ArgumentException(\"'\" + localName + \"' is not a valid XML NCName.\", \"localName\");");
            w.WriteLine("if (string.Equals(ns, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) throw new global::System.ArgumentException(\"The reserved xmlns namespace URI cannot qualify an XML qualified name.\", \"ns\");");
            using (w.For("int __i = 0; __i < ns.Length; __i++"))
            {
                w.WriteLine("char __c = ns[__i];");
                using (w.If("char.IsHighSurrogate(__c)"))
                {
                    w.WriteLine("if (__i + 1 >= ns.Length || !char.IsLowSurrogate(ns[++__i]))");
                    using (w.IndentScope())
                        w.WriteLine("throw new global::System.ArgumentException(\"Namespace URI contains an unpaired surrogate character.\", \"ns\");");
                }
                using (w.ElseIf("char.IsLowSurrogate(__c) || (__c < 0x20 && __c is not ('\\t' or '\\n' or '\\r')) || __c is '\\uFFFE' or '\\uFFFF'"))
                {
                    w.WriteLine("throw new global::System.ArgumentException(\"Namespace URI contains an invalid XML character.\", \"ns\");");
                }
            }
        }
        using (w.Method("private static void __WriteQNameAttrInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> attrPrefix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { sb.Write(attrPrefix); sb.WriteByte((byte)'\"'); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            using (w.If("__pfx is null"))
            {
                w.WriteLine("__pfx = scope.Alloc(ref synIdx);");
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
                w.WriteLine("scope.Push(__pfx, ns);");
            }
            w.WriteLine("sb.Write(attrPrefix);");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
            w.WriteLine("sb.WriteByte((byte)'\"');");
        }
        using (w.Method("private static void __WriteQNameElemInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, global::System.ReadOnlySpan<byte> closeTag, global::System.ReadOnlySpan<byte> emptyTag, string localName, string ns, bool isEmpty, string elemDefaultNs, in __QNameScope scope)"))
        {
            w.WriteLine("if (isEmpty) { sb.Write(emptyTag); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            w.WriteLine("string? __synPfx = null;");
            w.WriteLine("if (__pfx is null) { int __si = 0; __pfx = scope.Alloc(ref __si); __synPfx = __pfx; }");
            w.WriteLine("sb.Write(openPrefix);");
            using (w.If("__synPfx is not null"))
            {
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __synPfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
            }
            w.WriteLine("if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
            w.WriteLine("sb.WriteByte((byte)'>');");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
            w.WriteLine("sb.Write(closeTag);");
        }
        using (w.Method("private static void __WriteQNameTextInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nsSuffix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { if (!nsSuffix.IsEmpty) sb.Write(nsSuffix); sb.WriteByte((byte)'>'); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            using (w.If("__pfx is null"))
            {
                w.WriteLine("__pfx = scope.Alloc(ref synIdx);");
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
                w.WriteLine("scope.Push(__pfx, ns);");
            }
            w.WriteLine("if (!nsSuffix.IsEmpty) sb.Write(nsSuffix);");
            w.WriteLine("sb.WriteByte((byte)'>');");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        }
    }

    private static void EmitWriteMethod(SourceWriter w, INamedTypeSymbol model, int modelIndex, IAssemblySymbol coreAssembly, IModuleSymbol module,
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
            using (w.Method($"private void Serialize{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramMod}{full} o, global::System.ReadOnlySpan<byte> __nsSuffix, string __elemDefaultNs, ref __QNameScope __qScope, ref int __qSyn)"))
            {
                EmitIdentityGuard(w, "o", model);
                var propAccess = FormatFastMemberAccess(model, qTextMember, "o");
                string nullGetterThrow = !qTextMember.IsGetNullable
                    ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{qTextMember.XmlName}' does not allow a null getter result.") + "); "
                    : "";
                w.WriteLine($"var __tx = {propAccess}; if (__tx is null) {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(qTextMember.XmlName)}); }}");
                w.WriteLine("__WriteQNameTextInScope(ref sb, __nsSuffix, __tx.Name, __tx.Namespace, __tx.IsEmpty, __elemDefaultNs, ref __qScope, ref __qSyn);");
            }
            return;
        }
        bool inQNameScope = qNameScopeModels.Contains(model);
        bool isCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(model);
        bool hasDepth = supportIndentation || isCyclic;
        string depthParam = hasDepth ? ", int depth" : "";
        string nsParam = nsModels.Contains(model) ? ", string? parentNs" : "";
        string qScopeParam = inQNameScope ? ", ref __QNameScope __qScope" : "";
        using (w.Method($"private void Serialize{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramMod}{full} o{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault{qScopeParam})"))
        {
            EmitIdentityGuard(w, "o", model);
            if (isCyclic)
                w.WriteLine("if (depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
            bool trackCycle = isCyclic && model.TypeKind == TypeKind.Class && HasNonScalarWriteMembers(coreAssembly, module, model, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
            if (trackCycle)
                w.WriteLine("__qScope.PushCycle(o);");
            using (trackCycle ? w.Try() : SourceWriter.BlockScope.NoOp)
            {
                bool hasTextMember = textMember is not null;
                if (!hasTextMember && supportIndentation)
                    w.WriteLine("bool __wrote = false;");
                var elemMembers = hasTextMember
                    ? []
                    : GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
                for (int i = 0; i < elemMembers.Length; i++)
                    EmitWriteProperty(w, coreAssembly, module, elemMembers[i], writeModels, nsModels, qNameScopeModels, leafConverters, dictWritePlans, model, modelIndex, i, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans, arrayItemWritePlans);
                if (textMember is { } tm)
                    EmitWriteText(w, coreAssembly, model, tm, supportsUtf8Literals, contextType);
                if (!hasTextMember && supportIndentation)
                    w.WriteLine("if (Options.WriteIndented && __wrote) AppendLayout(ref sb, depth);");
            }
            if (trackCycle)
            {
                using (w.Finally())
                    w.WriteLine("__qScope.PopCycle();");
            }
        }
    }

    private static void EmitWriteText(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol model, in FastMember member, bool supportsUtf8Literals, INamedTypeSymbol? contextType)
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
                w.WriteLine($"AppendEscaped(ref sb, {propAccess});");
            else
            {
                w.WriteIndented("");
                EmitWriteScalarValue(w, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.AppendLine();
            }
        }
        else if (IsNullableValueType(member.Type))
        {
            string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, t, "__tx.Value");
            bool emptyEnumCheck = t is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan, contextType) && enumTextPlan is not null && enumTextPlan.CanFormatEmpty;
            string emptyMsg = Literal($"Empty nullable text '{member.XmlName}' would read as null; use an element member.");
            if (member.IsRequired)
            {
                w.WriteLine($"var __tx = {propAccess}; if (__tx is null) {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(member.XmlName)}); }}");
                if (emptyCond is not null)
                    w.WriteLine($"if ({emptyCond}) throw new global::CoreXml.XmlProcessingException({emptyMsg});");
                if (emptyEnumCheck)
                {
                    w.WriteIndented("int __txStart = sb.Length; ");
                    EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    w.AppendLine($" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException({emptyMsg});");
                }
                else
                {
                    w.WriteIndented("");
                    EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    w.AppendLine();
                }
            }
            else if (emptyEnumCheck)
            {
                w.WriteIndented($"var __tx = {propAccess}; if (__tx is not null) {{ int __txStart = sb.Length; ");
                EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.Append($" if (sb.Length == __txStart) throw new global::CoreXml.XmlProcessingException({emptyMsg}); }}");
                if (nullGetterThrow.Length > 0) w.Append($" else {{ {nullGetterThrow}}}");
                w.AppendLine();
            }
            else if (emptyCond is not null)
            {
                w.WriteIndented($"var __tx = {propAccess}; if (__tx is not null) {{ if ({emptyCond}) throw new global::CoreXml.XmlProcessingException({emptyMsg}); ");
                EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.Append(" }");
                if (nullGetterThrow.Length > 0) w.Append($" else {{ {nullGetterThrow}}}");
                w.AppendLine();
            }
            else
            {
                w.WriteIndented($"var __tx = {propAccess}; if (__tx is not null) {{ ");
                EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.Append(" }");
                if (nullGetterThrow.Length > 0) w.Append($" else {{ {nullGetterThrow}}}");
                w.AppendLine();
            }
        }
        else
        {
            w.WriteLine($"var __tx = {propAccess}; if (__tx is null) {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(member.XmlName)}); }}");
            if (t is IArrayTypeSymbol textArr && IsByteArray(textArr))
                w.WriteLine("sb.WriteBase64((global::System.ReadOnlySpan<byte>)__tx);");
            else if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                w.WriteLine("AppendEscaped(ref sb, __tx);");
            else
            {
                w.WriteIndented("");
                EmitWriteScalarValue(w, coreAssembly, member.Type, "__tx", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.AppendLine();
            }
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
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        string valExpr,
        string xmlName,
        string teVar,
        bool supportsUtf8Literals)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            w.WriteLine($"if ({valExpr}.Length > 0) {{ AppendEscaped(ref sb, {valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsUriType(namedScalar))
        {
            w.WriteLine($"if ({valExpr}.OriginalString.Length > 0) {{ AppendEscaped(ref sb, {valExpr}.OriginalString); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsXmlHexBinaryType(namedScalar))
        {
            w.WriteLine($"if (!{valExpr}.Bytes.IsEmpty) {{ sb.WriteHex({valExpr}.Bytes); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsMemoryByteType(namedScalar))
        {
            w.WriteLine($"if (!{valExpr}.IsEmpty) {{ sb.WriteBase64((global::System.ReadOnlyMemory<byte>){valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsReadOnlyMemoryByteType(namedScalar))
        {
            w.WriteLine($"if (!{valExpr}.IsEmpty) {{ sb.WriteBase64({valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsArraySegmentByteType(namedScalar))
        {
            w.WriteLine($"if ({valExpr}.Count > 0) {{ sb.WriteBase64({valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsCultureInfoType(namedScalar))
        {
            w.WriteLine($"if ({valExpr}.Name.Length > 0) {{ sb.WriteFormat({valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsTimeZoneInfoType(namedScalar))
        {
            w.WriteLine($"if ({valExpr}.Id.Length > 0) {{ sb.WriteFormat({valExpr}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (namedScalar.TypeKind == TypeKind.Enum)
        {
            w.WriteLine($"__WriteEnumUtf8_{FastMethodName(namedScalar)}(ref sb, {valExpr});");
            w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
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

    private static void EmitWriteAttributes(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, bool supportsUtf8Literals, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType)
    {
        var full = FormatTypeNoTupleNames(model);
        var simple = FastMethodName(model);
        string paramMod = StructWriteParamMod(coreAssembly, model);
        var attrs = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (attrs.Length == 0) return;
        bool hasQNameAttrs = HasQNameAttribute(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        string sig = hasQNameAttrs
            ? $"private void AppendAttributes{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramMod}{full} o, string __elemDefaultNs, bool ignoreDefault, ref __QNameScope __qScope, ref int __qSyn)"
            : $"private void AppendAttributes{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramMod}{full} o, bool ignoreDefault)";
        using (w.Method(sig))
        {
            var core = CoreAssemblyCache.Get(coreAssembly);
            for (int i = 0; i < attrs.Length; i++)
            {
                var attr = attrs[i];
                var propAccess = FormatFastMemberAccess(model, attr, "o");
                if (attr.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                {
                    w.WriteLine($"_ = {propAccess};");
                    continue;
                }
                var xmlName = attr.FastAttrName;
                var t = UnwrapNullable(coreAssembly, attr.Type);
                bool canBeNull = attr.Type.IsReferenceType || IsNullableValueType(attr.Type);
                bool isRequired = attr.IsRequired;
                var local = "__a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string unwrappedLocal = IsNullableValueType(attr.Type) ? local + ".Value" : local;
                string nonNullGuard = WriteElementNonNullDefaultGuard(attr, unwrappedLocal, t as INamedTypeSymbol, canBeNull);

                void EmitAttrBody()
                {
                    if (t is INamedTypeSymbol qAttrNamed && core.IsQualifiedNameType(qAttrNamed))
                    {
                        w.WriteLine($"__WriteQNameAttrInScope(ref sb, {Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals)}, {local}.Name, {local}.Namespace, {local}.IsEmpty, __elemDefaultNs, ref __qScope, ref __qSyn);");
                    }
                    else
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals)});");
                        if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                            w.WriteLine($"AppendEscapedAttr(ref sb, {local});");
                        else if (t is INamedTypeSymbol uriScalar && core.IsUriType(uriScalar))
                            w.WriteLine($"AppendEscapedAttr(ref sb, {local}.OriginalString);");
                        else
                        {
                            w.WriteIndented("");
                            EmitWriteScalarValue(w, coreAssembly, attr.Type, local, supportsUtf8Literals, isAttribute: true, contextType: contextType);
                            w.AppendLine();
                        }
                        w.WriteLine("sb.WriteByte((byte)'\"');");
                    }
                }

                if (canBeNull)
                {
                    w.WriteLine($"var {local} = {propAccess};");
                    if (isRequired)
                    {
                        using (w.If($"{local} is null"))
                        {
                            if (!attr.IsGetNullable)
                                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{attr.XmlName}' does not allow a null getter result.")});");
                            w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull({Literal(xmlName)});");
                        }
                        using (nonNullGuard.Length > 0 ? w.If(nonNullGuard) : w.Block())
                            EmitAttrBody();
                    }
                    else if (nonNullGuard.Length > 0)
                    {
                        using (w.If($"{local} is not null && ({nonNullGuard})"))
                            EmitAttrBody();
                    }
                    else
                    {
                        using (w.If($"{local} is not null"))
                            EmitAttrBody();
                    }
                }
                else
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var {local} = {propAccess};");
                        using (nonNullGuard.Length > 0 ? w.If(nonNullGuard) : SourceWriter.BlockScope.NoOp)
                            EmitAttrBody();
                    }
                }
            }
        }
    }

    private static void EmitNullElement(SourceWriter w, in FastMember member, INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals, bool supportIndentation, bool useScopedNil = false, bool checkCyclicChildDepth = false)
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is null) return;
        using (cond.Length > 0 ? w.If(cond) : SourceWriter.BlockScope.NoOp)
        {
            if (!member.IsGetNullable)
                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
            if (checkCyclicChildDepth)
                w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
            if (useScopedNil)
            {
                string parentNsArg = nsModels.Contains(model) ? "parentNs" : "null";
                w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(member.XmlName, supportsUtf8Literals)}, {NamespaceArgument(member.NamespaceOrNull)}, {parentNsArg}, in __qScope);");
            }
            else
            {
                EmitNilElement(w, member.XmlName, member.NamespaceOrNull, model, nsModels, supportsUtf8Literals);
                w.AppendLine();
            }
            if (supportIndentation)
                w.WriteLine("__wrote = true;");
        }
    }

    private static void EmitUnwrappedNullGuard(SourceWriter w, in FastMember member)
    {
        string? cond = ElementNullWriteCondition(member);
        bool needNullableCheck = cond is not null && !member.IsGetNullable;
        if (!needNullableCheck && !member.IsRequired) return;
        using (w.Else())
        {
            if (needNullableCheck)
            {
                if (cond!.Length > 0)
                    w.WriteLine($"if ({cond} && Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                else
                    w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
            }
            if (member.IsRequired)
                w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
        }
    }

    private static void EmitScopedOpenTag(SourceWriter w, string xmlName, string childNs, bool modelHasNs, bool supportsUtf8Literals, string dpVar, string? teVar)
    {
        w.WriteLine($"string? {dpVar} = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty({Literal(childNs)}) : null;");
        w.WriteLine($"if ({dpVar} is not null) {{ sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + xmlName, supportsUtf8Literals)}); }}");
        w.WriteIndented($"else {{ sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
        if (modelHasNs)
            w.Append($" if ({NamespaceCondition(childNs)}) sb.Write({Utf8BytesExpr(" xmlns=\"" + EscapeXmlAttribute(childNs) + "\"", supportsUtf8Literals)});");
        w.AppendLine(" }");
        if (teVar is not null)
            w.WriteLine($"int {teVar} = sb.Length;");
        w.WriteLine("sb.WriteByte((byte)'>');");
    }

    private static void EmitScopedCloseTag(SourceWriter w, string xmlName, bool supportsUtf8Literals, string dpVar) =>
        w.WriteLine($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + xmlName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");

    private static void EmitWriteSelfClosingScalarBodyScoped(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        string valExpr,
        string xmlName,
        string teVar,
        string dpVar,
        bool supportsUtf8Literals)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        void AppendCloseInline() =>
            w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + xmlName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
        if (namedScalar.SpecialType == SpecialType.System_String)
        {
            w.WriteIndented($"if ({valExpr}.Length > 0) {{ AppendEscaped(ref sb, {valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsUriType(namedScalar))
        {
            w.WriteIndented($"if ({valExpr}.OriginalString.Length > 0) {{ AppendEscaped(ref sb, {valExpr}.OriginalString); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsXmlHexBinaryType(namedScalar))
        {
            w.WriteIndented($"if (!{valExpr}.Bytes.IsEmpty) {{ sb.WriteHex({valExpr}.Bytes); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsMemoryByteType(namedScalar))
        {
            w.WriteIndented($"if (!{valExpr}.IsEmpty) {{ sb.WriteBase64((global::System.ReadOnlyMemory<byte>){valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsReadOnlyMemoryByteType(namedScalar))
        {
            w.WriteIndented($"if (!{valExpr}.IsEmpty) {{ sb.WriteBase64({valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsArraySegmentByteType(namedScalar))
        {
            w.WriteIndented($"if ({valExpr}.Count > 0) {{ sb.WriteBase64({valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsCultureInfoType(namedScalar))
        {
            w.WriteIndented($"if ({valExpr}.Name.Length > 0) {{ sb.WriteFormat({valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (core.IsTimeZoneInfoType(namedScalar))
        {
            w.WriteIndented($"if ({valExpr}.Id.Length > 0) {{ sb.WriteFormat({valExpr}); "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
        else if (namedScalar.TypeKind == TypeKind.Enum)
        {
            w.WriteLine($"__WriteEnumUtf8_{FastMethodName(namedScalar)}(ref sb, {valExpr});");
            w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ "); AppendCloseInline(); w.AppendLine(" }");
            w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
        }
    }

    private static void EmitWriteProperty(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, LeafConverterRegistry leafConverters, DictWritePlanTable dictWritePlans, INamedTypeSymbol model, int modelIndex, int memberIndex, bool supportIndentation, bool supportsUtf8Literals, bool canUsePropItem, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null, ArrayItemPlanTable? arrayItemWritePlans = null)
    {
        bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool usePolyScope = hasPolyWrite && callerInQNameScope;
        bool isCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(model);
        var propAccess = FormatFastMemberAccess(model, member, "o");
        var writeMode = member.WriteIgnoreMode;
        if (writeMode == GenIgnoreWriteMode.AlwaysOmit)
        {
            w.WriteLine($"_ = {propAccess};");
            return;
        }
        if (member.IsChoice)
        {
            EmitChoiceWriteMember(w, coreAssembly, module, model, modelIndex, member, memberIndex,
                new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default), nsModels, qNameScopeModels,
                dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, supportIndentation,
                supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
            return;
        }
        if (member.HasComplexArrayRules && arrayItemWritePlans is not null && arrayItemWritePlans.TryGet(model, member.Symbol, out var arrLevel0) && arrLevel0 is not null)
        {
            EmitArrayItemWriteMember(w, coreAssembly, model, member, memberIndex, arrLevel0, nsModels, qNameScopeModels, hasPolyWrite, supportIndentation, supportsUtf8Literals);
            return;
        }
        if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, member.Type, out var lcEntry) && lcEntry is not null)
        {
            if (usePolyScope)
                w.WriteLine("if (__qScope.HasSyntheticBindings || __qScope.XsiInScope) { __qScope.DeclinedCollision = true; return; }");
            string fullType = FormatTypeNoTupleNames(member.Type);
            string parentNsArg = nsModels.Contains(model) ? "(parentNs ?? \"\")" : "\"\"";
            bool hasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model));
            string depthArg = hasDepth ? "depth + 1" : "1";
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
                w.WriteLine($"if ({call}) __wrote = true;");
            else
                w.WriteLine($"_ = {call};");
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
            w.WriteLine($"var {local} = {propAccess};");
            using (w.If($"{local} is null"))
            {
                EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
            }
            using (w.Else())
            {
                if (isCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (dynamicChildPrefix)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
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
                    w.WriteLine($"__WriteQNameElemInScope(ref sb, {openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, {local}.Name, {local}.Namespace, {local}.IsEmpty, {elemDefaultNsLit}, in __qScope);");
                }
                else
                {
                    string writeMethod = core.IsXmlQualifiedNameType(qNameScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                    w.WriteLine($"sb.{writeMethod}({openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, {local}, {elemDefaultNsLit}, null, Options.XmlEdition);");
                }
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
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
                w.WriteLine($"var {local} = {propAccess};");
                using (w.If($"{local} is null"))
                {
                    EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                }
                using (nonNullGuard.Length > 0 ? w.ElseIf(nonNullGuard) : w.Else())
                {
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (dynamicChildPrefix)
                    {
                        EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, selfClosingEmpty ? teVar : null);
                        if (selfClosingEmpty)
                        {
                            EmitWriteSelfClosingScalarBodyScoped(w, coreAssembly, namedScalar, unwrappedLocal, xmlName, teVar, dpVar, supportsUtf8Literals);
                        }
                        else
                        {
                            w.WriteIndented("");
                            EmitWriteScalarValue(w, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            w.AppendLine();
                            EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                        }
                    }
                    else
                    {
                        EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                        if (selfClosingEmpty)
                        {
                            EmitWriteSelfClosingScalarBody(w, coreAssembly, namedScalar, unwrappedLocal, xmlName, teVar, supportsUtf8Literals);
                        }
                        else
                        {
                            w.WriteIndented("");
                            EmitWriteScalarValue(w, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            w.AppendLine();
                            w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string condExpr = WriteElementNonNullDefaultGuard(member, local, namedScalar, canBeNull: false);
                if (condExpr.Length == 0)
                {
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (dynamicChildPrefix)
                    {
                        if (selfClosingEmpty)
                        {
                            w.WriteLine($"var {local} = {propAccess};");
                            EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar);
                            EmitWriteSelfClosingScalarBodyScoped(w, coreAssembly, namedScalar, local, xmlName, teVar, dpVar, supportsUtf8Literals);
                        }
                        else
                        {
                            EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, null);
                            w.WriteIndented("");
                            EmitWriteScalarValue(w, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            w.AppendLine();
                            EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                        }
                    }
                    else if (selfClosingEmpty)
                    {
                        w.WriteLine($"var {local} = {propAccess};");
                        EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                        EmitWriteSelfClosingScalarBody(w, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals);
                    }
                    else
                    {
                        EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals);
                        w.WriteIndented("");
                        EmitWriteScalarValue(w, coreAssembly, member.Type, propAccess, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                        w.AppendLine();
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
                else
                {
                    w.WriteLine($"var {local} = {propAccess};");
                    using (w.If(condExpr))
                    {
                        if (isCyclic)
                            w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        if (dynamicChildPrefix)
                        {
                            EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, selfClosingEmpty ? teVar : null);
                            if (selfClosingEmpty)
                            {
                                EmitWriteSelfClosingScalarBodyScoped(w, coreAssembly, namedScalar, local, xmlName, teVar, dpVar, supportsUtf8Literals);
                            }
                            else
                            {
                                w.WriteIndented("");
                                EmitWriteScalarValue(w, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                                w.AppendLine();
                                EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                            }
                        }
                        else
                        {
                            EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, selfClosingEmpty ? teVar : null);
                            if (selfClosingEmpty)
                            {
                                EmitWriteSelfClosingScalarBody(w, coreAssembly, namedScalar, local, xmlName, teVar, supportsUtf8Literals);
                            }
                            else
                            {
                                w.WriteIndented("");
                                EmitWriteScalarValue(w, coreAssembly, member.Type, local, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                                w.AppendLine();
                                w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                            }
                        }
                        if (supportIndentation)
                            w.WriteLine("__wrote = true;");
                    }
                }
            }
        }
        else if (IsByteArray(t))
        {
            var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            w.WriteLine($"var {local} = {propAccess};");
            using (w.If($"{local} is null"))
            {
                EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
            }
            using (w.Else())
            {
                if (isCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (dynamicChildPrefix)
                {
                    EmitScopedOpenTag(w, xmlName, childNs!, nsModels.Contains(model), supportsUtf8Literals, dpVar, teVar);
                    using (w.If($"{local}.Length > 0"))
                    {
                        w.WriteLine($"sb.WriteBase64((global::System.ReadOnlySpan<byte>){local});");
                        EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                    }
                    w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                }
                else
                {
                    EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                    w.WriteLine($"if ({local}.Length > 0) {{ sb.WriteBase64((global::System.ReadOnlySpan<byte>){local}); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
                    w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                }
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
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
                w.WriteLine($"var {local} = {propAccess};");
                if (uStruct && !uNullableStruct)
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    w.WriteLine($"__WriteUnion_{FastMethodName(nested)}(ref sb, in {local}, {Utf8BytesExpr(xmlName, supportsUtf8Literals)}, {NamespaceArgument(childNs)}, {parentNsExpr}, false, {nestedDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                    w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
                else
                {
                    using (w.If($"{local} is null"))
                    {
                        EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: true, checkCyclicChildDepth: isCyclic);
                    }
                    using (w.Else())
                    {
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        string uArg = uNullableStruct ? "in " + local + "v" : local;
                        if (uNullableStruct)
                            w.WriteLine($"var {local}v = {local}.Value;");
                        w.WriteLine($"__WriteUnion_{FastMethodName(nested)}(ref sb, {uArg}, {Utf8BytesExpr(xmlName, supportsUtf8Literals)}, {NamespaceArgument(childNs)}, {parentNsExpr}, false, {nestedDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        if (supportIndentation)
                            w.WriteLine("__wrote = true;");
                    }
                }
                return;
            }
            if (nestedIsPoly)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string parentNsExpr = nsModels.Contains(model) ? "parentNs" : "null";
                w.WriteLine($"var {local} = {propAccess};");
                using (w.If($"{local} is null"))
                {
                    EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: true, checkCyclicChildDepth: isCyclic);
                }
                using (w.Else())
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    using (w.If("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                    {
                        w.WriteLine($"__WritePoly_{FastMethodName(nested)}(ref sb, {local}, {Utf8BytesExpr(xmlName, supportsUtf8Literals)}, {NamespaceArgument(childNs)}, {parentNsExpr}, false, {nestedDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                    using (w.Else())
                    {
                        if (IsAbstractOrInterface(nested))
                        {
                            w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        }
                        else
                        {
                            string nFull = FormatTypeNoTupleNames(nested);
                            w.WriteLine($"if (((global::System.Object){local}).GetType() != typeof({nFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                            w.WriteLine($"__WritePoly_{FastMethodName(nested)}(ref sb, {local}, {Utf8BytesExpr(xmlName, supportsUtf8Literals)}, {NamespaceArgument(childNs)}, {parentNsExpr}, false, {nestedDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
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

                void EmitNullableTextNestedBody()
                {
                    EmitIdentityGuard(w, cnValVar, nested, "__idT");
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (dynamicChildPrefix)
                        w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (childInQNameScope)
                    {
                        if (callerInQNameScope)
                        {
                            w.WriteLine($"int {childSavVar} = __qScope.Count;");
                            if (hasPolyWrite) w.WriteLine($"int {childHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                        }
                        else
                            w.WriteLine($"var {childScopeVar} = new __QNameScope(Options.XmlEdition);");
                        if (childHasQNameAttrs)
                            w.WriteLine($"int {childSynVar} = 0;");
                    }
                    using (w.If($"{FormatFastPropertyAccess(nested, childTextMember, cnValVar)} is not null"))
                    {
                        EmitNestedElementOpen(w, xmlName, coreAssembly, module, nested, cnValVar, nsModels, model, childNs, supportsUtf8Literals, callerInQNameScope, contextPreserveInitOnly, contextPropertyNamingPolicy, childScopeVar, childSynVar);
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(nested)}(ref sb, {nestedArgPrefix}{cnValVar}{(nestedHasDepth ? ", " + nestedDepthExpr : "")}{(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "")}, ignoreNull, ignoreDefault{(childInQNameScope ? ", ref " + childScopeVar : "")});");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }
                    using (w.Else())
                    {
                        if (!ctm.IsGetNullable)
                            w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{ctm.XmlName}' does not allow a null getter result.")});");
                        EmitNestedElementOpen(w, xmlName, coreAssembly, module, nested, cnValVar, nsModels, model, childNs, supportsUtf8Literals, callerInQNameScope, contextPreserveInitOnly, contextPropertyNamingPolicy, childScopeVar, childSynVar);
                        w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    }
                    if (childInQNameScope && callerInQNameScope)
                    {
                        w.WriteLine($"__qScope.Restore({childSavVar});");
                        if (hasPolyWrite) w.WriteLine($"__qScope.HistoryCount = {childHstVar};");
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }

                if (nestedIsStruct && !nestedIsNullableVal)
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var {cnVar} = {propAccess};");
                        EmitNullableTextNestedBody();
                    }
                }
                else if (nestedIsStruct)
                {
                    cnValVar = cnVar + "v";
                    w.WriteLine($"var {cnVar} = {propAccess};");
                    using (w.If($"!{cnVar}.HasValue"))
                        EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                    using (w.Else())
                    {
                        w.WriteLine($"var {cnValVar} = {cnVar}.Value;");
                        EmitNullableTextNestedBody();
                    }
                }
                else
                {
                    w.WriteLine($"var {cnVar} = {propAccess};");
                    using (w.If($"{cnVar} is null"))
                        EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                    using (w.Else())
                        EmitNullableTextNestedBody();
                }
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string valLocal = local;

                void EmitNormalNestedBody()
                {
                    EmitIdentityGuard(w, valLocal, nested, "__idG");
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (childInQNameScope)
                    {
                        if (callerInQNameScope)
                        {
                            w.WriteLine($"int {childSavVar} = __qScope.Count;");
                            if (hasPolyWrite) w.WriteLine($"int {childHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                        }
                        else
                            w.WriteLine($"var {childScopeVar} = new __QNameScope(Options.XmlEdition);");
                        if (childHasQNameAttrs || childHasQNameText)
                            w.WriteLine($"int {childSynVar} = 0;");
                    }
                    if (dynamicChildPrefix)
                    {
                        w.WriteLine($"string? {dpVar} = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty({Literal(childNs!)}) : null;");
                        w.WriteLine($"if ({dpVar} is not null) {{ sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + xmlName, supportsUtf8Literals)}); }}");
                        w.WriteLine($"else sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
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
                            w.WriteLine($"AppendAttributes{FastMethodName(nested)}(ref sb, {nestedArgPrefix}{valLocal}, {childDefaultNsExpr}, ignoreDefault, ref {childScopeVar}, ref {childSynVar});");
                        else
                            w.WriteLine($"AppendAttributes{FastMethodName(nested)}(ref sb, {nestedArgPrefix}{valLocal}, ignoreDefault);");
                    }
                    if (childHasQNameText)
                    {
                        string nsDeclExpr = nsModels.Contains(model)
                            ? "(" + (dynamicChildPrefix ? dpVar + " is null && " : "") + NamespaceCondition(childNs) + " ? " + Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)"
                            : "global::System.ReadOnlySpan<byte>.Empty";
                        w.WriteLine($"Serialize{FastMethodName(nested)}(ref sb, {nestedArgPrefix}{valLocal}, {nsDeclExpr}, {childDefaultNsExpr}, ref {childScopeVar}, ref {childSynVar});");
                        if (dynamicChildPrefix)
                            EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                        else
                            w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        if (nsModels.Contains(model))
                            w.WriteLine($"if ({(dynamicChildPrefix ? dpVar + " is null && " : "")}{NamespaceCondition(childNs)}) sb.Write({Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)});");
                        if (!childHasText)
                            w.WriteLine("int __te = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(nested)}(ref sb, {nestedArgPrefix}{valLocal}{(nestedHasDepth ? ", " + nestedDepthExpr : "")}{(nsModels.Contains(nested) ? ", " + childParentNsPassExpr : "")}, ignoreNull, ignoreDefault{(childInQNameScope ? ", ref " + childScopeVar : "")});");
                        if (usePolyScope && childInQNameScope)
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        if (childHasText)
                        {
                            if (dynamicChildPrefix)
                                EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                            else
                                w.WriteLine($"sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                        }
                        else if (dynamicChildPrefix)
                        {
                            using (w.If("sb.Length > __te + 1"))
                                EmitScopedCloseTag(w, xmlName, supportsUtf8Literals, dpVar);
                            w.WriteLine($"else {{ sb.Length = __te; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                        else
                        {
                            w.WriteLine($"if (sb.Length > __te + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                            w.WriteLine($"else {{ sb.Length = __te; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }
                    if (childInQNameScope && callerInQNameScope)
                    {
                        w.WriteLine($"__qScope.Restore({childSavVar});");
                        if (hasPolyWrite) w.WriteLine($"__qScope.HistoryCount = {childHstVar};");
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }

                if (nestedIsStruct && !nestedIsNullableVal)
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var {local} = {propAccess};");
                        EmitNormalNestedBody();
                    }
                }
                else if (nestedIsStruct)
                {
                    valLocal = local + "v";
                    w.WriteLine($"var {local} = {propAccess};");
                    using (w.If($"!{local}.HasValue"))
                        EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                    using (w.Else())
                    {
                        w.WriteLine($"var {valLocal} = {local}.Value;");
                        EmitNormalNestedBody();
                    }
                }
                else
                {
                    w.WriteLine($"var {local} = {propAccess};");
                    using (w.If($"{local} is null"))
                        EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                    using (w.Else())
                        EmitNormalNestedBody();
                }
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
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                if (isNullableImm)
                {
                    w.WriteLine($"var {cvVar} = {propAccess};");
                    using (w.If($"{cvVar}.HasValue"))
                    {
                        w.WriteLine($"var {immVar} = {cvVar}.Value; if ({immVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                        EmitWriteUnwrappedCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, immVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    }
                    EmitUnwrappedNullGuard(w, member);
                }
                else if (isImm)
                {
                    w.WriteLine($"var {cvVar} = {propAccess}; if ({cvVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    EmitWriteUnwrappedCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                }
                else
                {
                    w.WriteLine($"var {cvVar} = {propAccess};");
                    using (w.If($"{cvVar} is not null"))
                    {
                        EmitWriteUnwrappedCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    }
                    EmitUnwrappedNullGuard(w, member);
                }
                return;
            }
            var teVar = "__teC" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var itemWroteVar = "__itemWrote" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string colHstVar = "__qCHst" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (isNullableImm)
            {
                w.WriteLine($"var {cvVar} = {propAccess};");
                using (w.If($"!{cvVar}.HasValue"))
                {
                    EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                }
                using (w.Else())
                {
                    if (dynamicChildPrefix)
                        w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                    w.WriteLine($"var {immVar} = {cvVar}.Value; if ({immVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (usePolyScope) w.WriteLine($"int {colHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                    EmitWriteCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, immVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    if (usePolyScope) w.WriteLine($"__qScope.HistoryCount = {colHstVar}; if (__qScope.DeclinedCollision) return;");
                    w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
            }
            else if (isImm)
            {
                if (dynamicChildPrefix)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                w.WriteLine($"var {cvVar} = {propAccess}; if ({cvVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                if (isCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                if (usePolyScope) w.WriteLine($"int {colHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) w.WriteLine($"__qScope.HistoryCount = {colHstVar}; if (__qScope.DeclinedCollision) return;");
                w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
            else if (canBeNull)
            {
                w.WriteLine($"var {cvVar} = {propAccess};");
                using (w.If($"{cvVar} is null"))
                {
                    EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
                }
                using (w.Else())
                {
                    if (dynamicChildPrefix)
                        w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                    if (isCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (usePolyScope) w.WriteLine($"int {colHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                    EmitWriteCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    if (usePolyScope) w.WriteLine($"__qScope.HistoryCount = {colHstVar}; if (__qScope.DeclinedCollision) return;");
                    w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
            }
            else
            {
                if (dynamicChildPrefix)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                if (isCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                if (usePolyScope) w.WriteLine($"int {colHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, model, supportIndentation, propAccess, itemWroteVar, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                if (usePolyScope) w.WriteLine($"__qScope.HistoryCount = {colHstVar}; if (__qScope.DeclinedCollision) return;");
                w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
        }
        else if (dictWritePlans.TryGet(member.Type, callerInQNameScope, out var dictPlan) && dictPlan is not null)
        {
            var dvVar = "__dv" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var teVar = "__teD" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string dictHstVar = "__qDHst" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            bool entryNeedsEmptyNs = member.Namespace.Length != 0;
            bool dictHasDepth = supportIndentation || dictPlan.HasCyclicValue;
            string dictDepthExpr = (supportIndentation || isCyclic) ? "depth + 1" : "1";
            w.WriteLine($"var {dvVar} = {propAccess};");
            using (w.If($"{dvVar} is null"))
            {
                EmitNullElement(w, member, model, nsModels, supportsUtf8Literals, supportIndentation, useScopedNil: usePolyScope, checkCyclicChildDepth: isCyclic);
            }
            using (w.Else())
            {
                if (dynamicChildPrefix)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(childNs!)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                if (isCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                if (usePolyScope) w.WriteLine($"int {dictHstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitOpenTag(w, member, nsModels, model, supportsUtf8Literals, teVar);
                w.WriteLine($"__WriteDict_{dictPlan.Id}(ref sb, {dvVar}{(dictHasDepth ? ", " + dictDepthExpr : "")}{(entryNeedsEmptyNs ? ", true" : ", false")}, ignoreNull, ignoreDefault{(dictPlan.InQNameScope ? ", ref __qScope" : "")});");
                if (usePolyScope) w.WriteLine($"__qScope.HistoryCount = {dictHstVar}; if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                    w.WriteLine($"if (sb.Length > {teVar} + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, depth + 1); sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)}); }}");
                else
                    w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
        }
    }

    private static void EmitWriteCollection(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals, bool canUsePropItem, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null, HashSet<INamedTypeSymbol>? cyclicWriteModels = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
    {
        if (supportIndentation)
            w.WriteLine($"bool {itemWroteVar} = false;");
        bool callerInQNameScope = qNameScopeModels.Contains(model);
        bool callerIsCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(model);
        bool callerHasDepth = supportIndentation || callerIsCyclic;
        bool variesByOption = canUsePropItem &&
            ((member.ArrayItemElementName is null && !string.Equals(member.XmlName, "Item", StringComparison.Ordinal)) ||
             (member.ArrayItemNamespace is null && member.Namespace.Length != 0));
        if (variesByOption)
        {
            using (w.If("Options.UseCollectionPropertyNameAsItemName"))
                EmitWriteCollectionLoop(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, callerIsCyclic, sourceExpr, itemWroteVar, supportsUtf8Literals,
                    member.ArrayItemElementName ?? member.XmlName, member.ArrayItemNamespace ?? member.Namespace, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            using (w.Else())
                EmitWriteCollectionLoop(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, callerIsCyclic, sourceExpr, itemWroteVar, supportsUtf8Literals,
                    member.ArrayItemElementName ?? "Item", member.ArrayItemNamespace ?? "", contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        }
        else
        {
            EmitWriteCollectionLoop(w, coreAssembly, module, member, writeModels, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, callerIsCyclic, sourceExpr, itemWroteVar, supportsUtf8Literals,
                member.ArrayItemElementName ?? "Item", member.ArrayItemNamespace ?? "", contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        }
        if (supportIndentation)
            w.WriteLine($"if (Options.WriteIndented && {itemWroteVar}) AppendLayout(ref sb, depth + 1);");
    }

    private static void EmitWriteCollectionLoop(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, HashSet<INamedTypeSymbol> qNameScopeModels, bool callerInQNameScope, bool supportIndentation, bool callerHasDepth, bool callerIsCyclic, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals,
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
            w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(itemNsValue)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
        {
            using (w.ForEach($"var __it in {sourceExpr}"))
            {
                if (callerIsCyclic)
                    w.WriteLine("if (depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                EmitWriteScalarCollectionItem(w, coreAssembly, itemType, itemNamed, itemName, itemNsAttr, itemNsOrNull, dynamicNs: false, supportsUtf8Literals, contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope, scopedParentNsExpr: propNsArg);
                if (supportIndentation)
                    w.WriteLine($"{itemWroteVar} = true;");
            }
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
                using (w.ForEach($"var __it in {sourceExpr}"))
                {
                    if (callerIsCyclic)
                        w.WriteLine("if (depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                    if (uStruct && !uNullStruct)
                    {
                        w.WriteLine("var __itv = __it;");
                        w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, in __itv, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                    else
                    {
                        using (w.If("__it is null"))
                            w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, in __qScope);");
                        using (w.Else())
                        {
                            string uArg = uNullStruct ? "in __itv" : "__it";
                            if (uNullStruct) w.WriteLine("var __itv = __it.Value;");
                            w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, {uArg}, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine($"{itemWroteVar} = true;");
                }
                return;
            }
            if (itemIsPoly)
            {
                using (w.ForEach($"var __it in {sourceExpr}"))
                {
                    if (callerIsCyclic)
                        w.WriteLine("if (depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                    using (w.If("__it is null"))
                        w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, in __qScope);");
                    using (w.ElseIf("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                    {
                        w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                    using (w.Else())
                    {
                        if (IsAbstractOrInterface(nn))
                        {
                            w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        }
                        else
                        {
                            w.WriteLine($"if (((global::System.Object)__it).GetType() != typeof({FormatTypeNoTupleNames(nn)})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                            w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine($"{itemWroteVar} = true;");
                }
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
            using (w.ForEach($"var __it in {sourceExpr}"))
            {
                if (callerIsCyclic)
                    w.WriteLine("if (depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                string itValVar = "__it";

                void EmitItemBody()
                {
                    EmitIdentityGuard(w, itValVar, nn, "__idI");
                    if (itemInQNameScope)
                    {
                        if (callerInQNameScope)
                        {
                            w.WriteLine("int __qISav = __qScope.Count;");
                            if (hasPolyWrite) w.WriteLine("int __qIHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                        }
                        else
                            w.WriteLine("var __qIScope = new __QNameScope(Options.XmlEdition);");
                        if (itemHasQNameAttrs || itemHasQNameText)
                            w.WriteLine("int __qISyn = 0;");
                    }
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)});");
                    if (HasAttributeProperties(coreAssembly, nn))
                    {
                        if (itemHasQNameAttrs)
                            w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, {Literal(itemNsValue)}, ignoreDefault, ref {itemScopeVar}, ref __qISyn);");
                        else
                            w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, ignoreDefault);");
                    }
                    if (itemHasQNameText)
                    {
                        string itemNsSpan = emitItemNsAttr ? Utf8BytesExpr(itemNsAttr, supportsUtf8Literals) : "global::System.ReadOnlySpan<byte>.Empty";
                        w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, {itemNsSpan}, {Literal(itemNsValue)}, ref {itemScopeVar}, ref __qISyn);");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        if (emitItemNsAttr)
                            w.WriteLine($"sb.Write({Utf8BytesExpr(itemNsAttr, supportsUtf8Literals)});");
                        if (!itemHasText)
                            w.WriteLine("int __tei = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}{(itemHasDepth ? ", " + itemDepthExpr : "")}{(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "")}, ignoreNull, ignoreDefault{(itemInQNameScope ? ", ref " + itemScopeVar : "")});");
                        if (usePolyScope && itemInQNameScope)
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        if (itemHasText)
                            w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                        else
                        {
                            w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                            w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }
                    if (itemInQNameScope && callerInQNameScope)
                    {
                        w.WriteLine("__qScope.Restore(__qISav);");
                        if (hasPolyWrite) w.WriteLine("__qScope.HistoryCount = __qIHst;");
                    }
                }

                if (itemIsStruct && !itemIsNullableVal)
                {
                    using (w.Block())
                    {
                        if (itemNeedsCopy)
                        {
                            itValVar = "__itv";
                            w.WriteLine("var __itv = __it;");
                        }
                        EmitItemBody();
                    }
                }
                else if (itemIsStruct)
                {
                    itValVar = "__itv";
                    using (w.If("!__it.HasValue"))
                    {
                        if (usePolyScope)
                            w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, in __qScope);");
                        else
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)});");
                    }
                    using (w.Else())
                    {
                        w.WriteLine("var __itv = __it.Value;");
                        EmitItemBody();
                    }
                }
                else
                {
                    using (w.If("__it is null"))
                    {
                        if (usePolyScope)
                            w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {propNsArg}, in __qScope);");
                        else
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)});");
                    }
                    using (w.Else())
                        EmitItemBody();
                }
                if (supportIndentation)
                    w.WriteLine($"{itemWroteVar} = true;");
            }
        }
    }

    private static void EmitWriteUnwrappedCollection(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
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
        bool callerIsCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(model);
        bool callerHasDepth = supportIndentation || callerIsCyclic;
        var nsAttrLiteral = " xmlns=\"" + (itemNsOrNull is null ? "" : EscapeXmlAttribute(itemNsOrNull)) + "\"";
        string parentNsExpr = modelHasNs ? "parentNs" : "null";

        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
        {
            using (w.ForEach($"var __it in {sourceExpr}"))
            {
                if (callerIsCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                EmitWriteScalarCollectionItem(w, coreAssembly, itemType, itemNamed, itemName, modelHasNs ? nsAttrLiteral : "", itemNsOrNull, dynamicNs: modelHasNs, supportsUtf8Literals, contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope, scopedParentNsExpr: parentNsExpr);
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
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
                using (w.ForEach($"var __it in {sourceExpr}"))
                {
                    if (callerIsCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    if (uStruct && !uNullStruct)
                    {
                        w.WriteLine("var __itv = __it;");
                        w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, in __itv, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                    else
                    {
                        using (w.If("__it is null"))
                            w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, in __qScope);");
                        using (w.Else())
                        {
                            string uArg = uNullStruct ? "in __itv" : "__it";
                            if (uNullStruct) w.WriteLine("var __itv = __it.Value;");
                            w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, {uArg}, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
                return;
            }
            if (itemIsPoly)
            {
                using (w.ForEach($"var __it in {sourceExpr}"))
                {
                    if (callerIsCyclic)
                        w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    using (w.If("__it is null"))
                        w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, in __qScope);");
                    using (w.ElseIf("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                    {
                        w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                    using (w.Else())
                    {
                        if (IsAbstractOrInterface(nn))
                        {
                            w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        }
                        else
                        {
                            w.WriteLine($"if (((global::System.Object)__it).GetType() != typeof({FormatTypeNoTupleNames(nn)})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                            w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, false, {itemDepthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        }
                    }
                    if (supportIndentation)
                        w.WriteLine("__wrote = true;");
                }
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
            using (w.ForEach($"var __it in {sourceExpr}"))
            {
                if (callerIsCyclic)
                    w.WriteLine("if (depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                string itValVar = "__it";

                void EmitItemBody()
                {
                    EmitIdentityGuard(w, itValVar, nn, "__idI");
                    if (itemInQNameScope)
                    {
                        if (callerInQNameScope)
                        {
                            w.WriteLine("int __qUSav = __qScope.Count;");
                            if (hasPolyWrite) w.WriteLine("int __qUHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                        }
                        else
                            w.WriteLine("var __qUScope = new __QNameScope(Options.XmlEdition);");
                        if (itemHasQNameAttrs || itemHasQNameText)
                            w.WriteLine("int __qUSyn = 0;");
                    }
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)});");
                    if (HasAttributeProperties(coreAssembly, nn))
                    {
                        if (itemHasQNameAttrs)
                            w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, {Literal(itemNsOrNull ?? "")}, ignoreDefault, ref {itemScopeVar}, ref __qUSyn);");
                        else
                            w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, ignoreDefault);");
                    }
                    if (itemHasQNameText)
                    {
                        string nsSpanExpr = modelHasNs
                            ? "(" + NamespaceCondition(itemNsOrNull) + " ? " + Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)"
                            : "global::System.ReadOnlySpan<byte>.Empty";
                        w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, {nsSpanExpr}, {Literal(itemNsOrNull ?? "")}, ref {itemScopeVar}, ref __qUSyn);");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        if (modelHasNs)
                            w.WriteLine($"if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                        if (!itemHasText)
                            w.WriteLine("int __tei = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}{(itemHasDepth ? ", " + itemDepthExpr : "")}{(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "")}, ignoreNull, ignoreDefault{(itemInQNameScope ? ", ref " + itemScopeVar : "")});");
                        if (usePolyScope && itemInQNameScope)
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        if (itemHasText)
                            w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                        else
                        {
                            w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                            w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }
                    if (itemInQNameScope && callerInQNameScope)
                    {
                        w.WriteLine("__qScope.Restore(__qUSav);");
                        if (hasPolyWrite) w.WriteLine("__qScope.HistoryCount = __qUHst;");
                    }
                }

                void EmitNilUnwrapped()
                {
                    if (usePolyScope)
                        w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {parentNsExpr}, in __qScope);");
                    else if (modelHasNs)
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    else
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                }

                if (itemIsStruct && !itemIsNullableVal)
                {
                    using (w.Block())
                    {
                        if (itemNeedsCopy)
                        {
                            itValVar = "__itv";
                            w.WriteLine("var __itv = __it;");
                        }
                        EmitItemBody();
                    }
                }
                else if (itemIsStruct)
                {
                    itValVar = "__itv";
                    using (w.If("!__it.HasValue"))
                        EmitNilUnwrapped();
                    using (w.Else())
                    {
                        w.WriteLine("var __itv = __it.Value;");
                        EmitItemBody();
                    }
                }
                else
                {
                    using (w.If("__it is null"))
                        EmitNilUnwrapped();
                    using (w.Else())
                        EmitItemBody();
                }
                if (supportIndentation)
                    w.WriteLine("__wrote = true;");
            }
        }
    }

    private static void EmitWriteScalarCollectionItem(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        ITypeSymbol itemNamed,
        string itemName,
        string nsAttrLiteral,
        string? itemNsOrNull,
        bool dynamicNs,
        bool supportsUtf8Literals,
        INamedTypeSymbol? contextType = null,
        bool inQNameScope = false,
        bool scopedNil = false,
        string scopedParentNsExpr = "null")
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        void AppendOpenTag()
        {
            if (dynamicNs)
                w.Append($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.WriteByte((byte)'>'); ");
            else
                w.Append($"sb.Write({Utf8BytesExpr("<" + itemName + nsAttrLiteral + ">", supportsUtf8Literals)}); ");
        }
        void AppendEmptyTag()
        {
            if (dynamicNs)
                w.Append($"{{ sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            else
                w.Append($"sb.Write({Utf8BytesExpr("<" + itemName + nsAttrLiteral + " />", supportsUtf8Literals)});");
        }
        void AppendNilTag()
        {
            if (scopedNil)
                w.Append($"__WriteNilScoped(ref sb, {Utf8BytesExpr(itemName, supportsUtf8Literals)}, {NamespaceArgument(itemNsOrNull)}, {scopedParentNsExpr}, in __qScope);");
            else if (dynamicNs)
                w.Append($"{{ sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            else
                w.Append($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)});");
        }

        if (IsByteArray(itemNamed))
        {
            w.WriteIndented("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            w.AppendLine($"sb.WriteBase64((global::System.ReadOnlySpan<byte>)__it); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else if (__it is not null) ");
            AppendEmptyTag();
            w.AppendLine();
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
            return;
        }

        var named = (INamedTypeSymbol)itemNamed;
        if (named.SpecialType == SpecialType.System_String)
        {
            w.WriteIndented("if (__it is { Length: > 0 }) { ");
            AppendOpenTag();
            w.AppendLine($"AppendEscaped(ref sb, __it); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else if (__it is not null) ");
            AppendEmptyTag();
            w.AppendLine();
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
            return;
        }
        if (core.IsUriType(named))
        {
            w.WriteIndented("if (__it is not null && __it.OriginalString.Length > 0) { ");
            AppendOpenTag();
            w.AppendLine($"AppendEscaped(ref sb, __it.OriginalString); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else if (__it is not null) ");
            AppendEmptyTag();
            w.AppendLine();
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
            return;
        }
        if (core.IsVersionType(named) || core.IsIPAddressType(named) || core.IsIPEndPointType(named))
        {
            w.WriteIndented("if (__it is not null) { ");
            AppendOpenTag();
            w.AppendLine($"sb.WriteFormat(__it); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
            return;
        }
        if (core.IsCultureInfoType(named))
        {
            w.WriteIndented("if (__it is not null && __it.Name.Length > 0) { ");
            AppendOpenTag();
            w.AppendLine($"sb.WriteFormat(__it); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else if (__it is not null) ");
            AppendEmptyTag();
            w.AppendLine();
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
            return;
        }
        if (core.IsTimeZoneInfoType(named))
        {
            w.WriteIndented("if (__it is not null && __it.Id.Length > 0) { ");
            AppendOpenTag();
            w.AppendLine($"sb.WriteFormat(__it); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
            w.WriteIndented("else if (__it is not null) ");
            AppendEmptyTag();
            w.AppendLine();
            w.WriteIndented("else ");
            AppendNilTag();
            w.AppendLine();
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
            w.WriteIndented("if (__it is null) ");
            AppendNilTag();
            w.AppendLine();
            if (inQNameScope)
            {
                w.WriteLine($"else __WriteQNameElemInScope(ref sb, {openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, __it.Name, __it.Namespace, __it.IsEmpty, {itemDefaultNsLit}, in __qScope);");
            }
            else
            {
                string writeMethod = core.IsXmlQualifiedNameType(named) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                w.WriteLine($"else sb.{writeMethod}({openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, __it, {itemDefaultNsLit}, null, Options.XmlEdition);");
            }
            return;
        }

        bool isNullableVal = IsNullableValueType(itemType);
        string valExpr = isNullableVal ? "__itv" : "__it";

        void EmitValueBody()
        {
            if (core.IsXmlHexBinaryType(named))
            {
                w.WriteIndented($"if (!{valExpr}.Bytes.IsEmpty) {{ ");
                AppendOpenTag();
                w.AppendLine($"sb.WriteHex({valExpr}.Bytes); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
                w.WriteIndented("else ");
                AppendEmptyTag();
                w.AppendLine();
            }
            else if (core.IsMemoryByteType(named))
            {
                w.WriteIndented($"if (!{valExpr}.IsEmpty) {{ ");
                AppendOpenTag();
                w.AppendLine($"sb.WriteBase64((global::System.ReadOnlyMemory<byte>){valExpr}); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
                w.WriteIndented("else ");
                AppendEmptyTag();
                w.AppendLine();
            }
            else if (core.IsReadOnlyMemoryByteType(named))
            {
                w.WriteIndented($"if (!{valExpr}.IsEmpty) {{ ");
                AppendOpenTag();
                w.AppendLine($"sb.WriteBase64({valExpr}); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
                w.WriteIndented("else ");
                AppendEmptyTag();
                w.AppendLine();
            }
            else if (core.IsArraySegmentByteType(named))
            {
                w.WriteIndented($"if ({valExpr}.Count > 0) {{ ");
                AppendOpenTag();
                w.AppendLine($"sb.WriteBase64({valExpr}); sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); }}");
                w.WriteIndented("else ");
                AppendEmptyTag();
                w.AppendLine();
            }
            else if (named.TypeKind == TypeKind.Enum &&
                     TryAnalyzeFastEnum(coreAssembly, named, out var itemEnumPlan, contextType) &&
                     itemEnumPlan is not null &&
                     itemEnumPlan.CanFormatEmpty)
            {
                w.WriteIndented("{ ");
                if (dynamicNs)
                    w.Append($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); ");
                else
                    w.Append($"sb.Write({Utf8BytesExpr("<" + itemName + nsAttrLiteral, supportsUtf8Literals)}); ");
                w.Append($"int __teItem = sb.Length; sb.WriteByte((byte)'>'); __WriteEnumUtf8_{FastMethodName(named)}(ref sb, {valExpr}); ");
                w.Append($"if (sb.Length > __teItem + 1) sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)}); ");
                w.AppendLine($"else {{ sb.Length = __teItem; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }} }}");
            }
            else
            {
                w.WriteIndented("");
                AppendOpenTag();
                EmitWriteScalarValue(w, coreAssembly, named, valExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                w.AppendLine($" sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
            }
        }

        if (isNullableVal)
        {
            w.WriteIndented("if (!__it.HasValue) ");
            AppendNilTag();
            w.AppendLine();
            using (w.Else())
            {
                w.WriteLine("var __itv = __it.Value;");
                EmitValueBody();
            }
        }
        else
        {
            EmitValueBody();
        }
    }

    private static void EmitWriteScalarValue(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol type, string valueExpr, bool supportsUtf8Literals, bool isAttribute = false, INamedTypeSymbol? contextType = null)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is not INamedTypeSymbol named) throw new InvalidOperationException("Unsupported scalar type in fast serializer.");
        var expr = (!SymbolEqualityComparer.Default.Equals(t, type) && t.IsValueType) ? valueExpr + ".Value" : valueExpr;
        if (named.TypeKind == TypeKind.Enum)
        {
            bool useAttrHelper = isAttribute &&
                TryAnalyzeFastEnum(coreAssembly, named, out var attrPlan, contextType) &&
                attrPlan is not null &&
                attrPlan.HasAttrSpecificEscapes;
            w.Append($"{(useAttrHelper ? "__WriteEnumAttrUtf8_" : "__WriteEnumUtf8_")}{FastMethodName(named)}(ref sb, {expr});");
            return;
        }
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                w.Append($"sb.Write({expr} ? {Utf8BytesExpr("true", supportsUtf8Literals)} : {Utf8BytesExpr("false", supportsUtf8Literals)});");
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
                w.Append($"sb.WriteFormat({expr});");
                return;
            default:
            {
                var core = CoreAssemblyCache.Get(coreAssembly);
                if (core.IsUriType(named))
                {
                    w.Append($"AppendEscaped(ref sb, {expr}.OriginalString);");
                    return;
                }
                if (core.IsXmlHexBinaryType(named))
                {
                    w.Append($"sb.WriteHex({expr}.Bytes);");
                    return;
                }
                if (core.IsMemoryByteType(named))
                {
                    w.Append($"sb.WriteBase64((global::System.ReadOnlyMemory<byte>){expr});");
                    return;
                }
                if (core.IsReadOnlyMemoryByteType(named))
                {
                    w.Append($"sb.WriteBase64({expr});");
                    return;
                }
                if (core.IsArraySegmentByteType(named))
                {
                    w.Append($"sb.WriteBase64({expr});");
                    return;
                }
                if (core.IsRuneType(named) || core.IsTimeZoneInfoType(named) || core.IsCultureInfoType(named))
                {
                    w.Append($"sb.WriteFormat({expr}{(isAttribute ? ", true);" : ");")}");
                    return;
                }
                if (core.IsBigIntegerType(named) || core.IsIPAddressType(named) || core.IsIPNetworkType(named) ||
                    core.IsIPEndPointType(named) || core.IsComplexType(named))
                {
                    w.Append($"sb.WriteFormat({expr});");
                    return;
                }
                if (core.IsNet11ExtendedNumeric(named))
                {
                    w.Append($"sb.WriteExtendedNumeric({expr});");
                    return;
                }
                if (core.IsVersionType(named))
                {
                    w.Append($"sb.WriteFormat({expr});");
                    return;
                }
                if (named.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() is "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid"
                    or "System.Half" or "System.Int128" or "System.UInt128" or "System.DateOnly" or "System.TimeOnly")
                {
                    w.Append($"sb.WriteFormat({expr});");
                    return;
                }
                throw new InvalidOperationException($"'{named.ToDisplayString()}' is not a fast-write scalar; it falls back to the reflection writer.");
            }
        }
    }

    private static string EmitScalarParse(IAssemblySymbol coreAssembly, ITypeSymbol type, string textExpr = "r.ReadText()")
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is not INamedTypeSymbol named) throw new InvalidOperationException("Unsupported scalar type in fast deserializer.");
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
        SourceWriter w,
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

        using (w.If($"type == typeof({full})"))
        {
            if ((cyclicWriteModels is not null && RootContainsCyclicModel(coreAssembly, module, rootType, cyclicWriteModels)) ||
                (choiceOrArrayColModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, choiceOrArrayColModels)))
                w.WriteLine($"if (Options.IgnoreReferenceCycles) {failRet}");
            if (unionCiCollisionWriteModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, unionCiCollisionWriteModels))
                w.WriteLine($"if (Options.PropertyNameCaseInsensitive) {failRet}");
            if (polyAttrConflicts is { Count: > 0 })
                EmitPolyAttrConflictCheck(w, CollectRootEntryPolyAttrConflicts(coreAssembly, module, rootType, polyAttrConflicts), failRet);

            void EmitWithBuffer(Action emitBody)
            {
                if (emitStreamingOverloads)
                {
                    emitBody();
                    w.WriteReturn("true");
                }
                else
                {
                    w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                    w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                    using (w.Try())
                    {
                        emitBody();
                        w.WriteLine("bytes = sb.ToArray();");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                    {
                        w.WriteLine("sb.Dispose();");
                    }
                }
            }

            if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
            {
                var itemNamed = UnwrapNullable(coreAssembly, itemType);
                if (itemNamed is INamedTypeSymbol itemModel && modelsWithNonNullableImmutableArray.Contains(itemModel))
                    w.WriteLine($"if (__ignoreDefault) {failRet}");

                using (w.If("value is null"))
                {
                    if (canBeNull)
                    {
                        EmitWithBuffer(() =>
                        {
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                        });
                    }
                    else
                    {
                        w.WriteLine(failRet);
                    }
                }
                using (w.Else())
                {
                    var unwrappedCol = UnwrapNullable(coreAssembly, rootType);
                    string colFull = unwrappedCol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedNullableFormat);
                    w.WriteLine($"if (value is not {colFull} __vc) {failRet}");
                    if (colKind == FastCollectionKind.ImmutableArray)
                        w.WriteLine("if (__vc.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");

                    EmitWithBuffer(() =>
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                        w.WriteLine("int __teR = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        if (supportIndentation)
                            w.WriteLine("bool __itemWroteR = false;");

                        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
                        {
                            using (w.ForEach("var __it in __vc"))
                            {
                                if (supportIndentation)
                                    w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                                EmitWriteScalarCollectionItem(w, coreAssembly, itemType, itemNamed, "Item", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, contextType);
                                if (supportIndentation)
                                    w.WriteLine("__itemWroteR = true;");
                            }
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
                                w.WriteLine("var __qRScope = new __QNameScope(Options.XmlEdition);");
                                using (w.ForEach("var __it in __vc"))
                                {
                                    if (supportIndentation)
                                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                                    if (uStruct && !uNullStruct)
                                    {
                                        w.WriteLine("var __itv = __it;");
                                        w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, in __itv, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                                        w.WriteLine($"if (__qRScope.DeclinedCollision) {failRet}");
                                    }
                                    else
                                    {
                                        using (w.If("__it is null"))
                                            w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, in __qRScope);");
                                        using (w.Else())
                                        {
                                            string uArg = uNullStruct ? "in __itv" : "__it";
                                            if (uNullStruct) w.WriteLine("var __itv = __it.Value;");
                                            w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, {uArg}, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                                            w.WriteLine($"if (__qRScope.DeclinedCollision) {failRet}");
                                        }
                                    }
                                    if (supportIndentation)
                                        w.WriteLine("__itemWroteR = true;");
                                }
                            }
                            else if (itemIsPoly)
                            {
                                w.WriteLine("var __qRScope = new __QNameScope(Options.XmlEdition);");
                                using (w.ForEach("var __it in __vc"))
                                {
                                    if (supportIndentation)
                                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                                    using (w.If("__it is null"))
                                        w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, in __qRScope);");
                                    using (w.ElseIf("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                                    {
                                        w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                                        w.WriteLine($"if (__qRScope.DeclinedCollision) {failRet}");
                                    }
                                    using (w.Else())
                                    {
                                        if (IsAbstractOrInterface(nn))
                                        {
                                            w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                                        }
                                        else
                                        {
                                            w.WriteLine($"if (((global::System.Object)__it).GetType() != typeof({FormatTypeNoTupleNames(nn)})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                                            w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, __it, {Utf8BytesExpr("Item", supportsUtf8Literals)}, null, null, false, 1, __ignoreNull, __ignoreDefault, ref __qRScope);");
                                            w.WriteLine($"if (__qRScope.DeclinedCollision) {failRet}");
                                        }
                                    }
                                    if (supportIndentation)
                                        w.WriteLine("__itemWroteR = true;");
                                }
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
                                using (w.ForEach("var __it in __vc"))
                                {
                                    if (supportIndentation)
                                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, 1);");
                                    string itValVar = "__it";

                                    void EmitRootItemBody()
                                    {
                                        EmitIdentityGuard(w, itValVar, nn, "__idI");
                                        if (itemInQNameScope)
                                        {
                                            w.WriteLine("var __qRScope = new __QNameScope(Options.XmlEdition);");
                                            if (hasPolyWrite) w.WriteLine("__qRScope.HistoryCount++;");
                                            if (itemHasQNameAttrs || itemHasQNameText)
                                                w.WriteLine("int __qRSyn = 0;");
                                        }
                                        w.WriteLine($"sb.Write({Utf8BytesExpr("<Item", supportsUtf8Literals)});");
                                        if (HasAttributeProperties(coreAssembly, nn))
                                        {
                                            if (itemHasQNameAttrs)
                                                w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, \"\", __ignoreDefault, ref __qRScope, ref __qRSyn);");
                                            else
                                                w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, __ignoreDefault);");
                                        }
                                        if (itemHasQNameText)
                                        {
                                            w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}, global::System.ReadOnlySpan<byte>.Empty, \"\", ref __qRScope, ref __qRSyn);");
                                            w.WriteLine($"sb.Write({Utf8BytesExpr("</Item>", supportsUtf8Literals)});");
                                        }
                                        else
                                        {
                                            if (!itemHasText)
                                                w.WriteLine("int __tei = sb.Length;");
                                            w.WriteLine("sb.WriteByte((byte)'>');");
                                            w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {itemArgPrefix}{itValVar}{(itemHasDepth ? ", 1" : "")}{(nsModels.Contains(nn) ? ", null" : "")}, __ignoreNull, __ignoreDefault{(itemInQNameScope ? ", ref __qRScope" : "")});");
                                            if (hasPolyWrite && itemInQNameScope)
                                                w.WriteLine($"if (__qRScope.DeclinedCollision) {failRet}");
                                            if (itemHasText)
                                                w.WriteLine($"sb.Write({Utf8BytesExpr("</Item>", supportsUtf8Literals)});");
                                            else
                                            {
                                                w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</Item>", supportsUtf8Literals)});");
                                                w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                                            }
                                        }
                                    }

                                    if (itemIsStruct && !itemIsNullableVal)
                                    {
                                        using (w.Block())
                                        {
                                            if (itemNeedsCopy)
                                            {
                                                itValVar = "__itv";
                                                w.WriteLine("var __itv = __it;");
                                            }
                                            EmitRootItemBody();
                                        }
                                    }
                                    else if (itemIsStruct)
                                    {
                                        itValVar = "__itv";
                                        using (w.If("!__it.HasValue"))
                                            w.WriteLine($"sb.Write({Utf8BytesExpr("<Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                                        using (w.Else())
                                        {
                                            w.WriteLine("var __itv = __it.Value;");
                                            EmitRootItemBody();
                                        }
                                    }
                                    else
                                    {
                                        using (w.If("__it is null"))
                                            w.WriteLine($"sb.Write({Utf8BytesExpr("<Item xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                                        using (w.Else())
                                            EmitRootItemBody();
                                    }
                                    if (supportIndentation)
                                        w.WriteLine("__itemWroteR = true;");
                                }
                            }
                        }

                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented && __itemWroteR) AppendLayout(ref sb, 0);");
                        w.WriteLine($"if (sb.Length > __teR + 1) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __teR; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    });
                }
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
                        w.WriteLine($"if (__ignoreDefault) {failRet}");
                        break;
                    }
                }
                using (w.If("value is null"))
                {
                    EmitWithBuffer(() =>
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                    });
                }
                using (w.Else())
                {
                    w.WriteLine($"if (value is not {rootDictPlan.ParamDisplay} __vd) {failRet}");
                    EmitWithBuffer(() =>
                    {
                        if (rootDictPlan.InQNameScope)
                            w.WriteLine("var __qScope = new __QNameScope(Options.XmlEdition);");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                        w.WriteLine("int __teR = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        bool rootDictHasDepth = supportIndentation || rootDictPlan.HasCyclicValue;
                        w.WriteLine($"__WriteDict_{rootDictPlan.Id}(ref sb, __vd{(rootDictHasDepth ? ", 0" : "")}, false, __ignoreNull, __ignoreDefault{(rootDictPlan.InQNameScope ? ", ref __qScope" : "")});");
                        if (hasPolyWrite && rootDictPlan.InQNameScope)
                            w.WriteLine($"if (__qScope.DeclinedCollision) {failRet}");
                        if (supportIndentation)
                            w.WriteLine($"if (sb.Length > __teR + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, 0); sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)}); }}");
                        else
                            w.WriteLine($"if (sb.Length > __teR + 1) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __teR; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    });
                }
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                string unwrappedFull = FormatTypeNoTupleNames(unwrapped);
                var core = CoreAssemblyCache.Get(coreAssembly);
                using (w.If("value is null"))
                {
                    if (canBeNull)
                    {
                        EmitWithBuffer(() =>
                        {
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                        });
                    }
                    else
                    {
                        w.WriteLine(failRet);
                    }
                }
                using (w.Else())
                {
                    if (unwrapped is INamedTypeSymbol ipRoot && core.IsIPAddressType(ipRoot))
                    {
                        w.WriteLine($"if (value is not global::System.Net.IPAddress __sv || (value.GetType() != typeof(global::System.Net.IPAddress) && (!value.GetType().IsNested || value.GetType().DeclaringType != typeof(global::System.Net.IPAddress)))) {failRet}");
                    }
                    else
                    {
                        w.WriteLine($"if (value.GetType() != typeof({unwrappedFull})) {failRet}");
                        w.WriteLine($"var __sv = ({unwrappedFull})value;");
                    }

                    EmitWithBuffer(() =>
                    {
                        if (IsByteArray(unwrapped))
                        {
                            w.WriteLine($"if (__sv.Length > 0) {{ sb.Write({Utf8BytesExpr("<" + rootName + ">", supportsUtf8Literals)}); sb.WriteBase64((global::System.ReadOnlySpan<byte>)__sv); sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)}); }}");
                            w.WriteLine($"else sb.Write({Utf8BytesExpr("<" + rootName + " />", supportsUtf8Literals)});");
                        }
                        else if (unwrapped is INamedTypeSymbol qRoot && core.IsQualifiedNameType(qRoot))
                        {
                            string writeMethod = core.IsXmlQualifiedNameType(qRoot) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                            w.WriteLine($"sb.{writeMethod}({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)}, global::System.ReadOnlySpan<byte>.Empty, {Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)}, {Utf8BytesExpr("<" + rootName + " />", supportsUtf8Literals)}, __sv, \"\", null, Options.XmlEdition);");
                        }
                        else if (unwrapped is INamedTypeSymbol namedScalar)
                        {
                            if (IsSelfClosingEmptyScalar(coreAssembly, namedScalar, contextType))
                            {
                                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                                w.WriteLine("int __teR = sb.Length;");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                EmitWriteSelfClosingScalarBody(w, coreAssembly, namedScalar, "__sv", rootName, "__teR", supportsUtf8Literals);
                            }
                            else
                            {
                                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + ">", supportsUtf8Literals)});");
                                w.WriteIndented("");
                                EmitWriteScalarValue(w, coreAssembly, namedScalar, "__sv", supportsUtf8Literals, isAttribute: false, contextType: contextType);
                                w.AppendLine();
                                w.WriteLine($"sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                            }
                        }
                    });
                }
            }
        }
    }

    private sealed class DictWritePlan
    {
        public int Id { get; }
        public ITypeSymbol DictType { get; }
        public FastDictionaryKind Kind { get; }
        public ITypeSymbol ValueType { get; }
        public string ParamDisplay { get; }
        public bool InQNameScope { get; }
        public bool HasCyclicValue { get; set; }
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
        private readonly Dictionary<(string Key, bool InQNameScope), DictWritePlan> _byKey = [];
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

            void MarkCyclicDepth(DictWritePlan p)
            {
                for (DictWritePlan? cur = p; cur is not null && !cur.HasCyclicValue; cur = cur.InnerDictPlan)
                    cur.HasCyclicValue = true;
            }

            DictWritePlan Register(ITypeSymbol dictType, bool inQNameScope, bool ownerIsCyclic)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue((key, inQNameScope), out var existing))
                {
                    if (ownerIsCyclic)
                        MarkCyclicDepth(existing);
                    return existing;
                }
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var dictKind, out var valType);
                bool hasCyclic = ownerIsCyclic || (cyclicWriteModels is not null && RootContainsCyclicModel(coreAssembly, module, dictType, cyclicWriteModels));
                DictWritePlan? innerPlan = TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _)
                    ? Register(valType, inQNameScope, hasCyclic)
                    : null;
                var plan = new DictWritePlan(table.Plans.Count, dictType, dictKind, valType, key, inQNameScope, hasCyclic, innerPlan);
                table._byKey[(key, inQNameScope)] = plan;
                table.Plans.Add(plan);
                return plan;
            }

            void ScanTypeForDict(ITypeSymbol type, bool inScope, bool ownerIsCyclic, int depth = 0)
            {
                if (depth > MaxNestedFastDictionaryValueDepth + 2) return;
                if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out _))
                {
                    Register(type, inScope, ownerIsCyclic);
                    return;
                }
                if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var it))
                    ScanTypeForDict(it, inScope, ownerIsCyclic, depth + 1);
            }

            foreach (var m in writeModels)
            {
                bool inScope = qNameScopeModels.Contains(m);
                bool ownerIsCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(m);
                if (activeUnionWritePlans is not null && activeUnionWritePlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        ScanTypeForDict(up.Cases[ci].NonNullCaseType, inScope: true, ownerIsCyclic);
                    continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter) continue;
                    if (elem.ChoicePlan is { } cp)
                    {
                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                            ScanTypeForDict(cp.Branches[bi].BranchType, inScope, ownerIsCyclic);
                        continue;
                    }
                    if (elem.ArrayItemRules.Length > 0)
                    {
                        for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                            if (elem.ArrayItemRules[ri].ItemType is { } rt) ScanTypeForDict(rt, inScope, ownerIsCyclic);
                    }
                    ScanTypeForDict(elem.Type, inScope, ownerIsCyclic);
                }
            }
            foreach (var rootType in fastWriteRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType, inQNameScope: hasPolyWrite && RootUsesPolyWriteScope(coreAssembly, module, rootType, qNameScopeModels), ownerIsCyclic: false);
            }
            return table;
        }

        public void EmitHelpers(
            SourceWriter w,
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
                using (w.Method("private static string __TransformDictKey(string rawKey, global::CoreXml.XmlNamingPolicy keyPolicy, ref global::System.Collections.Generic.HashSet<string>? seenKeys)"))
                {
                    w.WriteLine("global::System.ArgumentNullException.ThrowIfNull(rawKey, \"key\");");
                    w.WriteLine("string converted = keyPolicy.ConvertName(rawKey) ?? throw new global::System.InvalidOperationException(\"The dictionary key naming policy returned null.\");");
                    w.WriteLine("seenKeys ??= new global::System.Collections.Generic.HashSet<string>(global::System.StringComparer.Ordinal);");
                    w.WriteLine("if (!seenKeys.Add(converted)) throw new global::CoreXml.XmlProcessingException(\"Dictionary key naming policy produced a duplicate key.\");");
                    w.WriteLine("return converted;");
                }
            }
            for (int i = 0; i < Plans.Count; i++)
                EmitWriteHelper(w, Plans[i], coreAssembly, module, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, canDictKeyPolicy, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        }

        private static void EmitWriteHelper(
            SourceWriter w,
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
            string depthParam = hasDepth ? ", int dictDepth" : "";
            string qScopeParam = plan.InQNameScope ? ", ref __QNameScope __qScope" : "";
            using (w.Method($"private void __WriteDict_{plan.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {plan.ParamDisplay} __dict{depthParam}, bool __entryNeedsEmptyNs, bool ignoreNull, bool ignoreDefault{qScopeParam})"))
            {
                if (canDictKeyPolicy)
                {
                    w.WriteLine("var __kp = Options.DictionaryKeyPolicy;");
                    w.WriteLine("global::System.Collections.Generic.HashSet<string>? __seenKeys = null;");
                }
                using (w.ForEach("var __kv in __dict"))
                {
                    w.WriteLine("string __k = __kv.Key;");
                    if (canDictKeyPolicy)
                    {
                        if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                            w.WriteLine("else if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                        }
                        else
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                        }
                    }
                    else if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                    {
                        w.WriteLine("if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                    }
                    if (plan.HasCyclicValue)
                        w.WriteLine("if (dictDepth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
                    if (usePolyScope)
                        w.WriteLine("int __qEHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<Entry key=\"", supportsUtf8Literals)});");
                    w.WriteLine("if (__k.Length != 0) AppendEscapedAttr(ref sb, __k);");
                    w.WriteLine($"sb.Write(__entryNeedsEmptyNs ? {Utf8BytesExpr("\" xmlns=\"\">", supportsUtf8Literals)} : {Utf8BytesExpr("\">", supportsUtf8Literals)});");
                    if (plan.HasCyclicValue)
                        w.WriteLine("if (dictDepth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2);");
                    w.WriteLine("var __dv = __kv.Value;");

                    if (plan.InnerDictPlan is { } innerDict)
                    {
                        if (usePolyScope)
                            w.WriteLine($"if (__dv is null) __WriteNilScoped(ref sb, {Utf8BytesExpr("Value", supportsUtf8Literals)}, null, null, in __qScope);");
                        else
                            w.WriteLine($"if (__dv is null) sb.Write({Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                        using (w.Else())
                        {
                            if (usePolyScope) w.WriteLine("int __qVHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<Value", supportsUtf8Literals)});");
                            w.WriteLine("int __teV = sb.Length;");
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            w.WriteLine($"__WriteDict_{innerDict.Id}(ref sb, __dv{((supportIndentation || innerDict.HasCyclicValue) ? ", dictDepth + 2" : "")}, false, ignoreNull, ignoreDefault{(innerDict.InQNameScope ? ", ref __qScope" : "")});");
                            if (usePolyScope) w.WriteLine("__qScope.HistoryCount = __qVHst; if (__qScope.DeclinedCollision) { __qScope.HistoryCount = __qEHst; return; }");
                            if (supportIndentation)
                                w.WriteLine($"if (sb.Length > __teV + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2); sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)}); }}");
                            else
                                w.WriteLine($"if (sb.Length > __teV + 1) sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)});");
                            w.WriteLine($"else {{ sb.Length = __teV; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
                    {
                        EmitWriteDictNestedCollectionValue(w, plan.ValueType, colKind, colItem, coreAssembly, module, writeModels, nsModels, qNameScopeModels, plan.InQNameScope, supportIndentation, hasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans, checkCyclicDepth: plan.HasCyclicValue);
                    }
                    else
                    {
                        var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                        if (IsByteArray(valUnwrapped) || (valUnwrapped is INamedTypeSymbol ns && IsWriteSupportedScalarOrEnum(coreAssembly, ns, extendedWriteScalars: true, contextType)))
                        {
                            w.WriteLine("var __it = __dv;");
                            EmitWriteScalarCollectionItem(w, coreAssembly, plan.ValueType, valUnwrapped, "Value", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, contextType, inQNameScope: plan.InQNameScope, scopedNil: usePolyScope);
                        }
                        else if (valUnwrapped is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
                        {
                            EmitWriteDictModelValue(w, NormalizeTupleNamedType(rawNn), IsNullableValueType(plan.ValueType), coreAssembly, module, nsModels, qNameScopeModels, plan.InQNameScope, supportIndentation, hasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, "Value", hasDepth ? "dictDepth + 2" : "2", "__dv", activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                        }
                    }

                    if (usePolyScope)
                        w.WriteLine("__qScope.HistoryCount = __qEHst; if (__qScope.DeclinedCollision) return;");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</Entry>", supportsUtf8Literals)});");
                }
            }
        }

        public static void EmitWriteDictModelValue(
            SourceWriter w,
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
            string elemName,
            string depthExpr,
            string valVar,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
        {
            _ = callerHasDepth;
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
            bool usePolyScope = hasPolyWrite && callerInQNameScope;
            if (activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(nn))
            {
                bool uStruct = nn.TypeKind == TypeKind.Struct;
                if (uStruct && !isNullableValueType)
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var __udv = {valVar};");
                        w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, in __udv, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, false, {depthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                }
                else
                {
                    w.WriteLine($"if ({valVar} is null) __WriteNilScoped(ref sb, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, in __qScope);");
                    using (w.Else())
                    {
                        string uArg = isNullableValueType ? "in __udv" : valVar;
                        if (isNullableValueType) w.WriteLine($"var __udv = {valVar}.Value;");
                        w.WriteLine($"__WriteUnion_{FastMethodName(nn)}(ref sb, {uArg}, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, false, {depthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                }
                return;
            }
            if (activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(nn))
            {
                w.WriteLine($"if ({valVar} is null) __WriteNilScoped(ref sb, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, in __qScope);");
                using (w.ElseIf("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                {
                    w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, {valVar}, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, false, {depthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                    w.WriteLine("if (__qScope.DeclinedCollision) return;");
                }
                using (w.Else())
                {
                    if (IsAbstractOrInterface(nn))
                    {
                        w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    }
                    else
                    {
                        w.WriteLine($"if (((global::System.Object){valVar}).GetType() != typeof({FormatTypeNoTupleNames(nn)})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        w.WriteLine($"__WritePoly_{FastMethodName(nn)}(ref sb, {valVar}, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, false, {depthExpr}, ignoreNull, ignoreDefault, ref __qScope);");
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    }
                }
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

            void EmitModelBody()
            {
                EmitIdentityGuard(w, effectiveVar, nn, "__idD");
                if (itemInQNameScope)
                {
                    if (callerInQNameScope)
                    {
                        w.WriteLine("int __qDSav = __qScope.Count;");
                        if (hasPolyWrite) w.WriteLine("int __qDHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    }
                    else
                        w.WriteLine("var __qDScope = new __QNameScope(Options.XmlEdition);");
                    if (itemHasQNameAttrs || itemHasQNameText)
                        w.WriteLine("int __qDSyn = 0;");
                }
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)});");
                if (HasAttributeProperties(coreAssembly, nn))
                {
                    if (itemHasQNameAttrs)
                        w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {argPrefix}{effectiveVar}, \"\", ignoreDefault, ref {itemScopeVar}, ref __qDSyn);");
                    else
                        w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {argPrefix}{effectiveVar}, ignoreDefault);");
                }
                if (itemHasQNameText)
                {
                    w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {argPrefix}{effectiveVar}, global::System.ReadOnlySpan<byte>.Empty, \"\", ref {itemScopeVar}, ref __qDSyn);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine("int __tei = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {argPrefix}{effectiveVar}{(itemHasDepth ? ", " + depthExpr : "")}{(nsModels.Contains(nn) ? ", null" : "")}, ignoreNull, ignoreDefault{(itemInQNameScope ? ", ref " + itemScopeVar : "")});");
                    if (usePolyScope && itemInQNameScope)
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    if (itemHasText && !IsNullableValueType(GetTextMember(coreAssembly, nn)!.Type))
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    else
                    {
                        w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                }
                if (itemInQNameScope && callerInQNameScope)
                {
                    w.WriteLine("__qScope.Restore(__qDSav);");
                    if (hasPolyWrite) w.WriteLine("__qScope.HistoryCount = __qDHst;");
                }
            }

            if (isStruct && !isNullableValueType)
            {
                using (w.Block())
                {
                    if (needsCopy)
                    {
                        effectiveVar = valVar + "v";
                        w.WriteLine($"var {effectiveVar} = {valVar};");
                    }
                    EmitModelBody();
                }
            }
            else if (isStruct)
            {
                effectiveVar = valVar + "v";
                if (usePolyScope)
                    w.WriteLine($"if (!{valVar}.HasValue) __WriteNilScoped(ref sb, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, in __qScope);");
                else
                    w.WriteLine($"if (!{valVar}.HasValue) sb.Write({Utf8BytesExpr("<" + elemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                using (w.Else())
                {
                    w.WriteLine($"var {effectiveVar} = {valVar}.Value;");
                    EmitModelBody();
                }
            }
            else
            {
                if (usePolyScope)
                    w.WriteLine($"if ({valVar} is null) __WriteNilScoped(ref sb, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, null, null, in __qScope);");
                else
                    w.WriteLine($"if ({valVar} is null) sb.Write({Utf8BytesExpr("<" + elemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                using (w.Else())
                    EmitModelBody();
            }
        }

        public static void EmitWriteDictNestedCollectionValue(
            SourceWriter w,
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
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null,
            bool checkCyclicDepth = false)
        {
            bool hasPolyWrite = (activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 });
            bool usePolyScope = hasPolyWrite && callerInQNameScope;
            bool isImm = colKind == FastCollectionKind.ImmutableArray;
            bool isNullableImm = isImm && IsNullableValueType(colType);

            void EmitSeqBody(string seqVar)
            {
                if (usePolyScope) w.WriteLine("int __qVHst = __qScope.HistoryCount; __qScope.HistoryCount++;");
                w.WriteLine($"sb.Write({Utf8BytesExpr("<Value", supportsUtf8Literals)});");
                w.WriteLine("int __teV = sb.Length;");
                w.WriteLine("sb.WriteByte((byte)'>');");
                var itemNamed = UnwrapNullable(coreAssembly, itemType);
                if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
                {
                    using (w.ForEach($"var __it in {seqVar}"))
                    {
                        if (checkCyclicDepth)
                            w.WriteLine("if (dictDepth + 3 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 3);");
                        EmitWriteScalarCollectionItem(w, coreAssembly, itemType, itemNamed, "Item", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, contextType, inQNameScope: callerInQNameScope, scopedNil: usePolyScope);
                    }
                }
                else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
                {
                    using (w.ForEach($"var __it in {seqVar}"))
                    {
                        if (checkCyclicDepth)
                            w.WriteLine("if (dictDepth + 3 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 3);");
                        EmitWriteDictModelValue(w, NormalizeTupleNamedType(rawNn), IsNullableValueType(itemType), coreAssembly, module, nsModels, qNameScopeModels, callerInQNameScope, supportIndentation, callerHasDepth, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, "Item", callerHasDepth ? "dictDepth + 3" : "3", "__it", activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
                    }
                }
                if (usePolyScope) w.WriteLine("__qScope.HistoryCount = __qVHst; if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                    w.WriteLine($"if (sb.Length > __teV + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2); sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)}); }}");
                else
                    w.WriteLine($"if (sb.Length > __teV + 1) sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)});");
                w.WriteLine($"else {{ sb.Length = __teV; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            }

            if (isNullableImm)
            {
                if (usePolyScope)
                    w.WriteLine($"if (!__dv.HasValue) __WriteNilScoped(ref sb, {Utf8BytesExpr("Value", supportsUtf8Literals)}, null, null, in __qScope);");
                else
                    w.WriteLine($"if (!__dv.HasValue) sb.Write({Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                using (w.Else())
                {
                    w.WriteLine("var __cval = __dv.Value; if (__cval.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    EmitSeqBody("__cval");
                }
            }
            else if (isImm)
            {
                using (w.Block())
                {
                    w.WriteLine("if (__dv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    EmitSeqBody("__dv");
                }
            }
            else
            {
                if (usePolyScope)
                    w.WriteLine($"if (__dv is null) __WriteNilScoped(ref sb, {Utf8BytesExpr("Value", supportsUtf8Literals)}, null, null, in __qScope);");
                else
                    w.WriteLine($"if (__dv is null) sb.Write({Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                using (w.Else())
                    EmitSeqBody("__dv");
            }
        }
    }
}
