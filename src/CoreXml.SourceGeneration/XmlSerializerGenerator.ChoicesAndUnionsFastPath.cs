using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const int MaxFastArrayItemNestingDepth = 4;

    // =========================================================================
    // Plan Discovery, Eligibility & Graph Analysis (Unions, Choices, ArrayItems)
    // =========================================================================

    private static Dictionary<INamedTypeSymbol, UnionPlanSpec> BuildUnionPlanMap(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, bool> structuralRequests)
    {
        var map = new Dictionary<INamedTypeSymbol, UnionPlanSpec>(SymbolEqualityComparer.Default);
        for (int i = 0; i < models.Count; i++)
        {
            INamedTypeSymbol m = models[i];
            if (structuralRequests.TryGetValue(m, out bool structural) && structural)
                continue;
            if (!IsCSharpUnion(module, m))
                continue;
            if (TryExtractUnionPlan(coreAssembly, module, m, out UnionPlanSpec? plan, out _, out _) && plan is not null)
                map[m] = plan;
        }
        return map;
    }

    private static Dictionary<INamedTypeSymbol, UnionPlanSpec> FilterActiveUnionPlans(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans,
        IEnumerable<INamedTypeSymbol> activeModels)
    {
        var result = new Dictionary<INamedTypeSymbol, UnionPlanSpec>(SymbolEqualityComparer.Default);
        if (unionPlans is null || unionPlans.Count == 0)
            return result;
        var activeSet = new HashSet<INamedTypeSymbol>(activeModels, SymbolEqualityComparer.Default);
        foreach (var kv in unionPlans)
        {
            if (activeSet.Contains(kv.Key))
                result[kv.Key] = kv.Value;
        }
        // Verify all referenced case models are active (handles filter passes after initial computation).
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var kv in result.ToArray())
            {
                bool ok = true;
                for (int ci = 0; ci < kv.Value.Cases.Length; ci++)
                {
                    var leaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, kv.Value.Cases[ci].NonNullCaseType, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawLeaf)
                        {
                            var leaf = NormalizeTupleNamedType(rawLeaf);
                            if (IsFastEligibleModelKind(coreAssembly, module, leaf) &&
                                !IsWriteSupportedScalarOrEnum(coreAssembly, leaf, extendedWriteScalars: true) &&
                                !activeSet.Contains(leaf))
                            {
                                ok = false;
                                break;
                            }
                        }
                    }
                    if (!ok) break;
                }
                if (!ok)
                {
                    result.Remove(kv.Key);
                    activeSet.Remove(kv.Key);
                    changed = true;
                }
            }
        }
        return result;
    }

    private static bool UnionHasDirectCaseInsensitiveCollision(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        UnionPlanSpec plan,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        if (plan.Representation == 0) // Tagged
        {
            var seenByNs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (int i = 0; i < plan.Cases.Length; i++)
            {
                var c = plan.Cases[i];
                if (!seenByNs.TryGetValue(c.XmlNamespace, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    seenByNs[c.XmlNamespace] = set;
                }
                if (!set.Add(c.XmlName))
                    return true;
            }
            return false;
        }
        if (plan.Representation == 1) // DiscriminatorAttribute
        {
            var seenTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool unqualifiedDisc = plan.DiscriminatorAttributeName is not null && string.IsNullOrEmpty(plan.DiscriminatorNamespace);
            for (int i = 0; i < plan.Cases.Length; i++)
            {
                var c = plan.Cases[i];
                if (!seenTokens.Add(c.XmlName))
                    return true;
                if (unqualifiedDisc && UnwrapNullable(coreAssembly, c.NonNullCaseType) is INamedTypeSymbol rawCase &&
                    !IsAbstractOrInterface(rawCase) && !IsScalar(coreAssembly, rawCase) && rawCase.TypeKind != TypeKind.Enum)
                {
                    var caseModel = NormalizeTupleNamedType(rawCase);
                    foreach (var attr in GetFastAttributeMembers(coreAssembly, module, caseModel, contextPreserveInitOnly, contextPropertyNamingPolicy))
                    {
                        if (attr.Namespace.Length == 0 && !attr.IsXmlLanguage &&
                            string.Equals(attr.XmlName, plan.DiscriminatorAttributeName, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
        }
        return false;
    }

    private static HashSet<INamedTypeSymbol> ComputeUnionCiCollisionWriteModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var flagged = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (activeUnionWritePlans is null || activeUnionWritePlans.Count == 0)
            return flagged;
        foreach (var kv in activeUnionWritePlans)
        {
            if (kv.Value.ClassifierType is null &&
                UnionHasDirectCaseInsensitiveCollision(coreAssembly, module, kv.Value, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                flagged.Add(kv.Key);
            }
        }
        if (flagged.Count == 0)
            return flagged;
        return PropagateModelGraphFlag(coreAssembly, module, writeModels, flagged, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: activePolyWritePlans, unionPlans: activeUnionWritePlans);
    }

    private static string? IsUnionWriteLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model,
        UnionPlanSpec plan,
        bool extendedWriteScalars,
        bool fastBase64,
        bool contextInferClosed,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitUnionFastWrite)
            return "union fast write unsupported on this CoreXml";
        if (IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType))
            return "union type is not accessible or is open generic";
        if (FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
            return "union has a root converter";
        if (HasXmlOnCallback(coreAssembly, model))
            return "union has lifecycle callbacks";
        if (IsUnsupportedFastNamespace(plan.RootNamespace))
            return "union has unsupported root namespace";

        // Unwrapped requires a concrete non-factory classifier (or built-in XmlUnionStructuralClassifier with <=1 scalar case)
        // so Resolve(options) is guaranteed not to throw NotSupportedException at write time.
        bool isBuiltInStructuralClassifier = plan.ClassifierType is not null &&
            CoreAssemblyCache.Get(coreAssembly).GetType(StructuralClassifierType) is { } structuralClsSym &&
            SymbolEqualityComparer.Default.Equals(plan.ClassifierType, structuralClsSym);
        if (plan.Representation == 2 && (plan.ClassifierType is null || (plan.ClassifierIsFactory && !isBuiltInStructuralClassifier)))
            return "unwrapped union without concrete classifier declines to general engine";
        if (plan.ClassifierType is not null && plan.ClassifierIsFactory && !isBuiltInStructuralClassifier)
            return "union with classifier factory declines to general engine";
        int structuralScalarCount = 0;

        string discLocal = plan.DiscriminatorAttributeName ?? "type";
        string discNs = plan.DiscriminatorAttributeName is not null
            ? (plan.DiscriminatorNamespace ?? "")
            : (plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace);
        if (plan.Representation == 1)
        {
            if (!XmlNameCharacters.IsNCName(discLocal) || IsUnsupportedFastNamespace(discNs))
                return "union discriminator attribute name/namespace unsupported";
        }

        for (int i = 0; i < plan.Cases.Length; i++)
        {
            UnionCaseSpec c = plan.Cases[i];
            if (!XmlNameCharacters.IsNCName(c.XmlName) || IsUnsupportedFastNamespace(c.XmlNamespace))
                return $"union case '{c.XmlName}' has invalid name or unsupported namespace";
            if (!IsAccessibleTypeTree(c.NonNullCaseType, contextType))
                return $"union case type '{c.NonNullCaseType}' is not accessible";
            ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
            if (actualCase is INamedTypeSymbol convNamed && FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
                return $"union case '{c.NonNullCaseType}' has a type-level converter";

            if (plan.Representation == 0) // Tagged
            {
                if (IsWriteLocallySupportedType(coreAssembly, module, modelSet, c.NonNullCaseType, extendedWriteScalars, fastBase64, contextType) is { } err)
                    return $"union tagged case '{c.NonNullCaseType}': {err}";
            }
            else // DiscriminatorAttribute (1) or Unwrapped (2)
            {
                if (IsByteArray(actualCase))
                {
                    if (!fastBase64) return "byte[] union case requires WriteBase64";
                    if (isBuiltInStructuralClassifier && ++structuralScalarCount > 1)
                        return "structural classifier rejects multiple unwrapped scalar cases";
                    continue;
                }
                if (actualCase is not INamedTypeSymbol rawNamed)
                    return $"union direct case '{c.NonNullCaseType}' is not a scalar or concrete model";
                INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
                if (IsWriteSupportedScalarOrEnum(coreAssembly, named, extendedWriteScalars, contextType))
                {
                    if (isBuiltInStructuralClassifier && ++structuralScalarCount > 1)
                        return "structural classifier rejects multiple unwrapped scalar cases";
                    continue;
                }
                if (!IsFastEligibleModelKind(coreAssembly, module, named) || !modelSet.Contains(named) ||
                    IsAbstractOrInterface(named) || IsCSharpUnion(module, named))
                    return $"union direct case '{c.NonNullCaseType}' is not a supported concrete model";
                // Decline polymorphic base cases in DiscriminatorAttribute/Unwrapped mode (matching #1389 Regression #9).
                if ((polyPlans is not null && polyPlans.ContainsKey(named)) ||
                    IsPolymorphicCandidate(coreAssembly, module, named, contextInferClosed))
                    return $"union direct case '{c.NonNullCaseType}' is polymorphic";
                if (plan.Representation == 1 && plan.DiscriminatorAttributeName is not null && discNs.Length == 0)
                {
                    foreach (var attr in GetFastAttributeMembers(coreAssembly, module, named, contextPreserveInitOnly, contextPropertyNamingPolicy))
                    {
                        if (attr.Namespace.Length == 0 && !attr.IsXmlLanguage &&
                            string.Equals(attr.XmlName, discLocal, StringComparison.Ordinal))
                            return $"union case '{named.Name}' attribute collides with discriminator '{discLocal}'";
                    }
                }
            }
        }
        return null;
    }

    private static string? IsUnionReadLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model,
        UnionPlanSpec plan,
        bool fastBase64,
        bool contextInferClosed,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitUnionFastRead)
            return "union fast read unsupported on this CoreXml";
        // ActiveClassifier and Unwrapped require subtree capture + replay -> general engine.
        if (plan.ClassifierType is not null || plan.Representation == 2)
            return "union uses classifier or Unwrapped representation";
        if (IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType))
            return "union type is not accessible or is open generic";
        if (FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
            return "union has a root converter";
        if (HasXmlOnCallback(coreAssembly, model))
            return "union has lifecycle callbacks";
        if (IsUnsupportedFastNamespace(plan.RootNamespace))
            return "union has unsupported root namespace";

        string discLocal = plan.DiscriminatorAttributeName ?? "type";
        string discNs = plan.DiscriminatorAttributeName is not null
            ? (plan.DiscriminatorNamespace ?? "")
            : (plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace);
        if (plan.Representation == 1)
        {
            if (!XmlNameCharacters.IsNCName(discLocal) || IsUnsupportedFastNamespace(discNs))
                return "union discriminator attribute name/namespace unsupported";
        }

        for (int i = 0; i < plan.Cases.Length; i++)
        {
            UnionCaseSpec c = plan.Cases[i];
            if (!XmlNameCharacters.IsNCName(c.XmlName) || IsUnsupportedFastNamespace(c.XmlNamespace))
                return $"union case '{c.XmlName}' has invalid name or unsupported namespace";
            if (!IsAccessibleTypeTree(c.NonNullCaseType, contextType))
                return $"union case type '{c.NonNullCaseType}' is not accessible";
            ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
            if (actualCase is INamedTypeSymbol convNamed && FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
                return $"union case '{c.NonNullCaseType}' has a type-level converter";

            if (plan.Representation == 0) // Tagged
            {
                if (IsReadLocallySupportedType(coreAssembly, module, modelSet, c.NonNullCaseType, fastBase64, contextType) is { } err)
                    return $"union tagged case '{c.NonNullCaseType}': {err}";
            }
            else // DiscriminatorAttribute (1)
            {
                if (IsByteArray(actualCase))
                {
                    if (!fastBase64) return "byte[] union case requires TryReadBase64";
                    continue;
                }
                if (actualCase is not INamedTypeSymbol rawNamed)
                    return $"union direct case '{c.NonNullCaseType}' is not a scalar or concrete model";
                INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
                if (IsReadSupportedScalarOrEnum(coreAssembly, named, contextType))
                    continue;
                if (!IsFastEligibleModelKind(coreAssembly, module, named) || !modelSet.Contains(named) ||
                    IsAbstractOrInterface(named) || IsCSharpUnion(module, named))
                    return $"union direct case '{c.NonNullCaseType}' is not a supported concrete model";
                // Decline polymorphic base cases in DiscriminatorAttribute mode (matching #1389 Regression #9).
                if ((polyPlans is not null && polyPlans.ContainsKey(named)) ||
                    IsPolymorphicCandidate(coreAssembly, module, named, contextInferClosed))
                    return $"union direct case '{c.NonNullCaseType}' is polymorphic";
                if (plan.DiscriminatorAttributeName is not null && discNs.Length == 0)
                {
                    foreach (var attr in GetFastAttributeMembers(coreAssembly, module, named, contextPreserveInitOnly, contextPropertyNamingPolicy))
                    {
                        if (attr.Namespace.Length == 0 && !attr.IsXmlLanguage &&
                            string.Equals(attr.XmlName, discLocal, StringComparison.Ordinal))
                            return $"union case '{named.Name}' attribute collides with discriminator '{discLocal}'";
                    }
                }
            }
        }
        return null;
    }

    private static string? IsChoiceWriteLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model,
        in FastMember member,
        bool extendedWriteScalars,
        bool fastBase64,
        INamedTypeSymbol? contextType)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitChoiceFastWrite)
            return "choice fast write unsupported on this CoreXml";
        var cp = member.ChoicePlan;
        if (cp is null)
            return "missing choice plan";
        if (cp.IsCollection)
        {
            if (!TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out _))
                return "choice collection type unsupported";
            if (colKind == FastCollectionKind.ImmutableArray && member.WriteIgnoreMode == GenIgnoreWriteMode.WhenWritingDefault)
                return "choice collection ImmutableArray with WhenWritingDefault unsupported";
        }
        else if (member.WriteIgnoreMode == GenIgnoreWriteMode.WhenWritingDefault &&
            !member.HasDefaultValue &&
            !member.Type.IsReferenceType && !IsNullableValueType(member.Type) &&
            (member.Type is not INamedTypeSymbol chValNamed || !CanEmitNonDefaultCondition(chValNamed)))
        {
            return "single-choice property has WhenWritingDefault on unsupported non-nullable value type";
        }
        if (cp.IdentifierTarget is { } idTarget)
        {
            if (IsObsolete(idTarget))
                return "choice identifier target is obsolete";
            if (idTarget is IPropertySymbol idProp && idProp.GetMethod is not null && IsObsolete(idProp.GetMethod))
                return "choice identifier getter is obsolete";
            if (cp.IdentifierEnumType is null || !IsAccessibleTypeTree(cp.IdentifierEnumType, contextType))
                return "choice identifier enum is inaccessible";
        }
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            if (!XmlNameCharacters.IsNCName(br.Name) || IsUnsupportedFastNamespace(br.NamespaceUri))
                return $"choice branch '{br.Name}' has invalid name or namespace";
            if (!IsAccessibleTypeTree(br.BranchType, contextType))
                return $"choice branch type '{br.BranchType}' is not accessible";
            if (UnwrapNullable(coreAssembly, br.BranchType) is INamedTypeSymbol convNamed &&
                FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
                return $"choice branch '{br.BranchType}' has a type-level converter";
            if (IsWriteLocallySupportedType(coreAssembly, module, modelSet, br.BranchType, extendedWriteScalars, fastBase64, contextType) is { } err)
                return $"choice branch '{br.Name}': {err}";
        }
        return null;
    }

    private static string? IsChoiceReadLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model,
        in FastMember member,
        FastReadConstructionPlan ctorPlan,
        bool fastBase64,
        INamedTypeSymbol? contextType)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitChoiceFastRead)
            return "choice fast read unsupported on this CoreXml";
        var cp = member.ChoicePlan;
        if (cp is null)
            return "missing choice plan";
        // Regression #1 from #1389: decline parameterized constructor with [XmlChoiceIdentifier] on Read.
        if (cp.IdentifierTarget is not null &&
            ctorPlan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer &&
            ctorPlan.Constructor is not null)
            return "parameterized constructor with [XmlChoiceIdentifier] declines to general engine";
        if (cp.IsCollection && !TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out _))
            return "choice collection type unsupported";
        if (cp.IdentifierTarget is { } idTarget)
        {
            if (IsObsolete(idTarget))
                return "choice identifier target is obsolete";
            if (idTarget is IPropertySymbol idProp && idProp.SetMethod is not null && IsObsolete(idProp.SetMethod))
                return "choice identifier setter is obsolete";
            if (cp.IdentifierEnumType is null || !IsAccessibleTypeTree(cp.IdentifierEnumType, contextType))
                return "choice identifier enum is inaccessible";
        }
        for (int bi = 0; bi < cp.Branches.Length; bi++)
        {
            var br = cp.Branches[bi];
            if (!XmlNameCharacters.IsNCName(br.Name) || IsUnsupportedFastNamespace(br.NamespaceUri))
                return $"choice branch '{br.Name}' has invalid name or namespace";
            if (!IsAccessibleTypeTree(br.BranchType, contextType))
                return $"choice branch type '{br.BranchType}' is not accessible";
            if (UnwrapNullable(coreAssembly, br.BranchType) is INamedTypeSymbol convNamed &&
                FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
                return $"choice branch '{br.BranchType}' has a type-level converter";
            if (IsReadLocallySupportedType(coreAssembly, module, modelSet, br.BranchType, fastBase64, contextType) is { } err)
                return $"choice branch '{br.Name}': {err}";
        }
        return null;
    }

    private static bool HasAnyRuleAtOrAboveLevel(GeneratedArrayItemRule[] rules, int nestingLevel)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            if (rules[i].NestingLevel >= nestingLevel)
                return true;
        }
        return false;
    }

    private static string ResolveSymbolArrayItemDefaultName(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol itemType)
    {
        ITypeSymbol actual = UnwrapNullable(coreAssembly, itemType);
        if (actual is IArrayTypeSymbol)
            return "Array";
        if (IsScalar(coreAssembly, actual) || TryCollection(module, actual, out _, out _))
            return XmlNameCharacters.EncodeLocalName(actual.Name);
        if (actual is INamedTypeSymbol named)
            return XmlNameCharacters.EncodeLocalName(GetFastRoot(coreAssembly, NormalizeTupleNamedType(named)));
        return XmlNameCharacters.EncodeLocalName(actual.Name);
    }

    private static string? IsComplexArrayWriteLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        in FastMember member,
        bool extendedWriteScalars,
        bool fastBase64,
        INamedTypeSymbol? contextType)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastWrite)
            return "complex array fast write unsupported on this CoreXml";
        if (member.IsUnwrapped)
            return "unwrapped collection cannot use complex XmlArrayItem rules";
        if (!TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var elemType))
            return "member with XmlArray/XmlArrayItem rules is not a supported fast collection";
        if (colKind == FastCollectionKind.ImmutableArray && member.WriteIgnoreMode == GenIgnoreWriteMode.WhenWritingDefault)
            return "ImmutableArray with WhenWritingDefault unsupported";
        for (int i = 0; i < member.ArrayItemRules.Length; i++)
        {
            if (member.ArrayItemRules[i].NestingLevel < 0 || member.ArrayItemRules[i].NestingLevel > MaxFastArrayItemNestingDepth)
                return "XmlArrayItem nesting level exceeds fast-path depth limit";
        }
        return ValidateArrayItemLevelEligibility(coreAssembly, module, modelSet, elemType, member.ArrayItemRules, nestingLevel: 0, isRead: false, extendedWriteScalars, fastBase64, contextType);
    }

    private static string? IsComplexArrayReadLocallySupported(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        in FastMember member,
        bool fastBase64,
        INamedTypeSymbol? contextType)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastRead)
            return "complex array fast read unsupported on this CoreXml";
        if (member.IsUnwrapped)
            return "unwrapped collection cannot use complex XmlArrayItem rules";
        if (!TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var elemType))
            return "member with XmlArray/XmlArrayItem rules is not a supported fast collection";
        for (int i = 0; i < member.ArrayItemRules.Length; i++)
        {
            if (member.ArrayItemRules[i].NestingLevel < 0 || member.ArrayItemRules[i].NestingLevel > MaxFastArrayItemNestingDepth)
                return "XmlArrayItem nesting level exceeds fast-path depth limit";
        }
        return ValidateArrayItemLevelEligibility(coreAssembly, module, modelSet, elemType, member.ArrayItemRules, nestingLevel: 0, isRead: true, extendedWriteScalars: true, fastBase64, contextType);
    }

    private static string? ValidateArrayItemLevelEligibility(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol declaredItemType,
        GeneratedArrayItemRule[] rules,
        int nestingLevel,
        bool isRead,
        bool extendedWriteScalars,
        bool fastBase64,
        INamedTypeSymbol? contextType)
    {
        if (nestingLevel > MaxFastArrayItemNestingDepth)
            return "XmlArrayItem nesting exceeds limit";

        bool anyAtLevel = false;
        for (int i = 0; i < rules.Length; i++)
        {
            var r = rules[i];
            if (r.NestingLevel != nestingLevel) continue;
            anyAtLevel = true;
            if (r.ElementName is not null && !XmlNameCharacters.IsNCName(r.ElementName))
                return $"XmlArrayItem ElementName '{r.ElementName}' is invalid";
            if (r.NamespaceUri is not null && IsUnsupportedFastNamespace(r.NamespaceUri))
                return "XmlArrayItem Namespace is unsupported";
            ITypeSymbol targetType = r.ItemType ?? declaredItemType;
            if (r.ElementName is null && r.ItemType is not null)
            {
                string defName = ResolveSymbolArrayItemDefaultName(coreAssembly, module, r.ItemType);
                if (!XmlNameCharacters.IsNCName(defName))
                    return $"XmlArrayItem default name '{defName}' is invalid";
            }
            if (!IsAccessibleTypeTree(targetType, contextType))
                return $"XmlArrayItem target type '{targetType}' is not accessible";
            if (UnwrapNullable(coreAssembly, targetType) is INamedTypeSymbol convNamed &&
                FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
                return $"XmlArrayItem target type '{targetType}' has a type-level converter";

            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) &&
                TryClassifyFastCollection(coreAssembly, module, targetType, out _, out var nestedItemType))
            {
                if (ValidateArrayItemLevelEligibility(coreAssembly, module, modelSet, nestedItemType, rules, nestingLevel + 1, isRead, extendedWriteScalars, fastBase64, contextType) is { } subErr)
                    return subErr;
            }
            else
            {
                string? leafErr = isRead
                    ? IsReadLocallySupportedType(coreAssembly, module, modelSet, targetType, fastBase64, contextType)
                    : IsWriteLocallySupportedType(coreAssembly, module, modelSet, targetType, extendedWriteScalars, fastBase64, contextType);
                if (leafErr is not null)
                    return leafErr;
            }
        }

        if (!anyAtLevel)
        {
            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) &&
                TryClassifyFastCollection(coreAssembly, module, declaredItemType, out _, out var nestedItemType))
            {
                return ValidateArrayItemLevelEligibility(coreAssembly, module, modelSet, nestedItemType, rules, nestingLevel + 1, isRead, extendedWriteScalars, fastBase64, contextType);
            }
            return isRead
                ? IsReadLocallySupportedType(coreAssembly, module, modelSet, declaredItemType, fastBase64, contextType)
                : IsWriteLocallySupportedType(coreAssembly, module, modelSet, declaredItemType, extendedWriteScalars, fastBase64, contextType);
        }

        return null;
    }

    private static bool ModelDirectlyHasChoiceOrComplexArrayCollection(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        if (IsAbstractOrInterface(model) || IsCSharpUnion(module, model) || GetTextMember(coreAssembly, model) is not null)
            return false;
        foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            if (elem.IsChoice)
                return true;
            if (elem.HasComplexArrayRules)
                return true;
        }
        return false;
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithChoiceOrComplexArrayCollection(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var flagged = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        for (int i = 0; i < writeModels.Count; i++)
        {
            if (ModelDirectlyHasChoiceOrComplexArrayCollection(coreAssembly, module, writeModels[i], contextPreserveInitOnly, contextPropertyNamingPolicy))
                flagged.Add(writeModels[i]);
        }
        if (flagged.Count == 0)
            return flagged;
        return PropagateModelGraphFlag(coreAssembly, module, writeModels, flagged, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: activePolyWritePlans, unionPlans: activeUnionWritePlans);
    }

    private static bool RootReferencesAnyModelIn(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> set)
    {
        if (set.Count == 0) return false;
        var leaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol rawLeaf &&
                set.Contains(NormalizeTupleNamedType(rawLeaf)))
                return true;
        }
        return false;
    }

    private static bool CanWriteChoiceIdTarget(ISymbol target) => target switch
    {
        IPropertySymbol p => p.SetMethod is not null,
        IFieldSymbol f => !f.IsReadOnly,
        _ => false
    };

    private static string ResolveChoiceIdAccessorSuffix(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        int modelIndex,
        ISymbol choiceMember)
    {
        if (choiceMember is IPropertySymbol prop)
        {
            var metaProps = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
            int pIdx = Array.FindIndex(metaProps, p => SymbolEqualityComparer.Default.Equals(p, prop));
            return string.Create(CultureInfo.InvariantCulture, $"{modelIndex}_P{pIdx}");
        }
        var allFields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        int fIdx = Array.FindIndex(allFields, f => SymbolEqualityComparer.Default.Equals(f, choiceMember));
        return string.Create(CultureInfo.InvariantCulture, $"{modelIndex}_F{fIdx}");
    }

    private static bool ChoiceIdGetNeedsRefReceiver(ISymbol target) => target switch
    {
        IPropertySymbol prop => prop.ContainingType.IsValueType && NeedsUnsafeChoiceTargetGet(prop),
        IFieldSymbol field => field.ContainingType.IsValueType && NeedsUnsafeField(field),
        _ => false
    };

    private static string FormatChoiceIdGetExpr(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        int modelIndex,
        ISymbol choiceMember,
        ISymbol target,
        string receiverExpr)
    {
        string suffix = ResolveChoiceIdAccessorSuffix(coreAssembly, model, modelIndex, choiceMember);
        if (target is IPropertySymbol prop)
        {
            if (NeedsUnsafeChoiceTargetGet(prop))
            {
                string arg = prop.ContainingType.IsValueType ? "ref " + receiverExpr : receiverExpr;
                return "__XmlChoiceIdGet_" + suffix + "(" + arg + ")";
            }
            return FormatFastPropertyAccess(model, prop, receiverExpr);
        }
        var field = (IFieldSymbol)target;
        if (NeedsUnsafeField(field))
        {
            string arg = field.ContainingType.IsValueType ? "ref " + receiverExpr : receiverExpr;
            return "__XmlChoiceIdField_" + suffix + "(" + arg + ")";
        }
        string escaped = Escape(field.Name);
        if (!IsShadowedByDerivedField(model, field))
            return receiverExpr + "." + escaped;
        return "((" + FormatTypeNoTupleNames(field.ContainingType) + ")" + receiverExpr + ")." + escaped;
    }

    private static (string Prefix, string Suffix) FormatChoiceIdSetWrap(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        int modelIndex,
        ISymbol choiceMember,
        ISymbol target,
        string receiverExpr)
    {
        string suffix = ResolveChoiceIdAccessorSuffix(coreAssembly, model, modelIndex, choiceMember);
        if (target is IPropertySymbol prop)
        {
            if (NeedsUnsafeChoiceTargetSet(prop))
            {
                string arg = prop.ContainingType.IsValueType ? "ref " + receiverExpr : receiverExpr;
                return ("__XmlChoiceIdSet_" + suffix + "(" + arg + ", ", ");");
            }
            return (FormatFastPropertyAccess(model, prop, receiverExpr) + " = ", ";");
        }
        var field = (IFieldSymbol)target;
        if (NeedsUnsafeField(field))
        {
            string arg = field.ContainingType.IsValueType ? "ref " + receiverExpr : receiverExpr;
            return ("__XmlChoiceIdField_" + suffix + "(" + arg + ") = ", ";");
        }
        string escaped = Escape(field.Name);
        string access = !IsShadowedByDerivedField(model, field)
            ? receiverExpr + "." + escaped
            : "((" + FormatTypeNoTupleNames(field.ContainingType) + ")" + receiverExpr + ")." + escaped;
        return (access + " = ", ";");
    }

    // =========================================================================
    // ArrayItem Level Plan Table (Shared by FastWrite, CoreWriter, FastRead, CoreReader)
    // =========================================================================

    private sealed class ArrayItemBranchPlan
    {
        public string? ExplicitName { get; }
        public string? ExplicitNs { get; }
        public ITypeSymbol TargetType { get; }
        public ITypeSymbol ActualTargetType { get; }
        public bool IsNullableRule { get; }
        public bool IsTypedRule { get; }
        public ArrayItemLevelPlan? NestedLevel { get; }

        public ArrayItemBranchPlan(
            string? explicitName,
            string? explicitNs,
            ITypeSymbol targetType,
            ITypeSymbol actualTargetType,
            bool isNullableRule,
            bool isTypedRule,
            ArrayItemLevelPlan? nestedLevel)
        {
            ExplicitName = explicitName;
            ExplicitNs = explicitNs;
            TargetType = targetType;
            ActualTargetType = actualTargetType;
            IsNullableRule = isNullableRule;
            IsTypedRule = isTypedRule;
            NestedLevel = nestedLevel;
        }
    }

    private sealed class ArrayItemLevelPlan
    {
        public int Id { get; }
        public int NestingLevel { get; }
        public ITypeSymbol CollectionType { get; }
        public FastCollectionKind ColKind { get; }
        public ITypeSymbol DeclaredItemType { get; }
        public ITypeSymbol DeclaredActualType { get; }
        public string MemberXmlName { get; }
        public string MemberNamespace { get; }
        public string? FallbackRuleName { get; }
        public string? FallbackRuleNs { get; }
        public bool VariesByUsePropItem { get; }
        public ArrayItemBranchPlan[] Branches { get; }
        public int DefaultBranchIndex { get; }
        public int NullWriteBranchIndex { get; }
        public bool HasTypedRules { get; }
        public bool NeedsDispose { get; set; }
        public bool UsesXmlForLeafConv { get; set; }
        public bool NeedsInstanceMaterialize { get; set; }
        public bool InQNameScope { get; set; }
        public bool HasDepth { get; set; }
        public bool UsesQName { get; set; }
        public bool HasCyclic { get; set; }

        public ArrayItemLevelPlan(
            int id,
            int nestingLevel,
            ITypeSymbol collectionType,
            FastCollectionKind colKind,
            ITypeSymbol declaredItemType,
            ITypeSymbol declaredActualType,
            string memberXmlName,
            string memberNamespace,
            string? fallbackRuleName,
            string? fallbackRuleNs,
            bool variesByUsePropItem,
            ArrayItemBranchPlan[] branches,
            int defaultBranchIndex,
            int nullWriteBranchIndex,
            bool hasTypedRules)
        {
            Id = id;
            NestingLevel = nestingLevel;
            CollectionType = collectionType;
            ColKind = colKind;
            DeclaredItemType = declaredItemType;
            DeclaredActualType = declaredActualType;
            MemberXmlName = memberXmlName;
            MemberNamespace = memberNamespace;
            FallbackRuleName = fallbackRuleName;
            FallbackRuleNs = fallbackRuleNs;
            VariesByUsePropItem = variesByUsePropItem;
            Branches = branches;
            DefaultBranchIndex = defaultBranchIndex;
            NullWriteBranchIndex = nullWriteBranchIndex;
            HasTypedRules = hasTypedRules;
        }

        public string ResolveBranchName(ArrayItemBranchPlan br, bool usePropItem)
        {
            if (br.ExplicitName is { } n) return n;
            if (NestingLevel == 0)
                return FallbackRuleName ?? (usePropItem ? MemberXmlName : "Item");
            return "Item";
        }

        public string ResolveBranchNs(ArrayItemBranchPlan br, bool usePropItem)
        {
            if (br.ExplicitNs is { } ns) return ns;
            if (NestingLevel == 0)
                return FallbackRuleNs ?? (usePropItem ? MemberNamespace : "");
            return "";
        }
    }

    private sealed class ArrayItemPlanTable
    {
        private readonly Dictionary<(INamedTypeSymbol Owner, ISymbol Member), ArrayItemLevelPlan> _byMember = new(MemberKeyComparer.Instance);
        public List<ArrayItemLevelPlan> Levels { get; } = [];

        private sealed class MemberKeyComparer : IEqualityComparer<(INamedTypeSymbol Owner, ISymbol Member)>
        {
            public static readonly MemberKeyComparer Instance = new();
            public bool Equals((INamedTypeSymbol Owner, ISymbol Member) x, (INamedTypeSymbol Owner, ISymbol Member) y) =>
                SymbolEqualityComparer.Default.Equals(x.Owner, y.Owner) &&
                SymbolEqualityComparer.Default.Equals(x.Member, y.Member);
            public int GetHashCode((INamedTypeSymbol Owner, ISymbol Member) obj) =>
                HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(obj.Owner), SymbolEqualityComparer.Default.GetHashCode(obj.Member));
        }

        public bool TryGet(INamedTypeSymbol owner, ISymbol member, out ArrayItemLevelPlan? plan) =>
            _byMember.TryGetValue((owner, member), out plan);

        public static ArrayItemPlanTable Build(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> models,
            bool isRead,
            bool canUsePropItem,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            HashSet<INamedTypeSymbol>? structModels = null,
            HashSet<INamedTypeSymbol>? hasBuffers = null,
            HashSet<INamedTypeSymbol>? readSet = null,
            bool canPendingBuffer = false,
            HashSet<INamedTypeSymbol>? leafConvModels = null,
            HashSet<INamedTypeSymbol>? defaultValModels = null,
            HashSet<INamedTypeSymbol>? qNameScopeModels = null,
            HashSet<INamedTypeSymbol>? qNameModels = null,
            HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
            bool supportIndentation = false)
        {
            var table = new ArrayItemPlanTable();
            for (int mi = 0; mi < models.Count; mi++)
            {
                var m = models[mi];
                if (IsAbstractOrInterface(m) || IsCSharpUnion(module, m) || GetTextMember(coreAssembly, m) is not null)
                    continue;
                bool ownerInQScope = qNameScopeModels is not null && qNameScopeModels.Contains(m);
                bool ownerHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(m));
                bool ownerUsesQName = qNameModels is not null && qNameModels.Contains(m);
                bool ownerCyclic = cyclicWriteModels is not null && cyclicWriteModels.Contains(m);
                var elems = GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                for (int ei = 0; ei < elems.Length; ei++)
                {
                    var elem = elems[ei];
                    if (isRead ? elem.IsIgnoredWhenReading : elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                        continue;
                    if (elem.IsChoice || !elem.HasComplexArrayRules || elem.IsUnwrapped)
                        continue;
                    if (!TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out var itemType))
                        continue;
                    var level0 = table.AddLevel(
                        coreAssembly, module, elem.Type, colKind, itemType,
                        elem.XmlName, elem.Namespace, elem.ArrayItemRules, nestingLevel: 0, canUsePropItem,
                        structModels, hasBuffers, readSet, canPendingBuffer, leafConvModels, defaultValModels,
                        ownerInQScope, ownerHasDepth, ownerUsesQName, ownerCyclic);
                    table._byMember[(m, elem.Symbol)] = level0;
                }
            }
            return table;
        }

        private ArrayItemLevelPlan AddLevel(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            ITypeSymbol collectionType,
            FastCollectionKind colKind,
            ITypeSymbol declaredItemType,
            string memberXmlName,
            string memberNamespace,
            GeneratedArrayItemRule[] allRules,
            int nestingLevel,
            bool canUsePropItem,
            HashSet<INamedTypeSymbol>? structModels,
            HashSet<INamedTypeSymbol>? hasBuffers,
            HashSet<INamedTypeSymbol>? readSet,
            bool canPendingBuffer,
            HashSet<INamedTypeSymbol>? leafConvModels,
            HashSet<INamedTypeSymbol>? defaultValModels,
            bool inQNameScope,
            bool hasDepth,
            bool usesQName,
            bool hasCyclic)
        {
            var levelRules = new List<GeneratedArrayItemRule>();
            int defaultRuleIndex = -1;
            bool hasTypedRules = false;
            for (int i = 0; i < allRules.Length; i++)
            {
                var r = allRules[i];
                if (r.NestingLevel != nestingLevel) continue;
                int localIdx = levelRules.Count;
                levelRules.Add(r);
                if (r.ItemType is null) defaultRuleIndex = localIdx;
                else hasTypedRules = true;
            }

            string? fallbackRuleName = nestingLevel == 0 && defaultRuleIndex >= 0 ? levelRules[defaultRuleIndex].ElementName : null;
            string? fallbackRuleNs = nestingLevel == 0 && defaultRuleIndex >= 0 ? levelRules[defaultRuleIndex].NamespaceUri : null;
            bool nameFallbackVaries = nestingLevel == 0 && canUsePropItem && fallbackRuleName is null && !string.Equals(memberXmlName, "Item", StringComparison.Ordinal);
            bool nsFallbackVaries = nestingLevel == 0 && canUsePropItem && fallbackRuleNs is null && memberNamespace.Length != 0;

            int id = Levels.Count;
            Levels.Add(null!); // reserve slot so parent gets smaller Id than nested children

            ArrayItemBranchPlan[] branches;
            int defaultBranchIndex = -1;
            int nullWriteBranchIndex = -1;
            bool variesByUsePropItem = false;

            if (levelRules.Count == 0)
            {
                ArrayItemLevelPlan? nested = null;
                if (HasAnyRuleAtOrAboveLevel(allRules, nestingLevel + 1) &&
                    TryClassifyFastCollection(coreAssembly, module, declaredItemType, out var subKind, out var subItem))
                {
                    nested = AddLevel(coreAssembly, module, declaredItemType, subKind, subItem,
                        memberXmlName, memberNamespace, allRules, nestingLevel + 1, canUsePropItem,
                        structModels, hasBuffers, readSet, canPendingBuffer, leafConvModels, defaultValModels,
                        inQNameScope, hasDepth, usesQName, hasCyclic);
                }
                variesByUsePropItem = nameFallbackVaries || nsFallbackVaries;
                branches = [new ArrayItemBranchPlan(
                    explicitName: null, explicitNs: null, declaredItemType, UnwrapNullable(coreAssembly, declaredItemType),
                    isNullableRule: true, isTypedRule: false, nested)];
                defaultBranchIndex = 0;
                nullWriteBranchIndex = 0;
            }
            else
            {
                int nullSourceRuleIndex = defaultRuleIndex >= 0 ? defaultRuleIndex : (levelRules.Count == 1 ? 0 : -1);
                if (nullSourceRuleIndex < 0)
                {
                    for (int i = 0; i < levelRules.Count; i++)
                    {
                        if (levelRules[i].IsNullable)
                        {
                            nullSourceRuleIndex = i;
                            break;
                        }
                    }
                }
                branches = new ArrayItemBranchPlan[levelRules.Count];
                for (int i = 0; i < levelRules.Count; i++)
                {
                    var r = levelRules[i];
                    ITypeSymbol targetType = r.ItemType ?? declaredItemType;
                    string? expName = r.ElementName is not null
                        ? r.ElementName
                        : (r.ItemType is not null ? ResolveSymbolArrayItemDefaultName(coreAssembly, module, r.ItemType) : null);
                    string? expNs = r.NamespaceUri;
                    if ((nameFallbackVaries && expName is null) || (nsFallbackVaries && expNs is null))
                        variesByUsePropItem = true;

                    ArrayItemLevelPlan? nested = null;
                    if (HasAnyRuleAtOrAboveLevel(allRules, nestingLevel + 1) &&
                        TryClassifyFastCollection(coreAssembly, module, targetType, out var subKind, out var subItem))
                    {
                        nested = AddLevel(coreAssembly, module, targetType, subKind, subItem,
                            memberXmlName, memberNamespace, allRules, nestingLevel + 1, canUsePropItem,
                            structModels, hasBuffers, readSet, canPendingBuffer, leafConvModels, defaultValModels,
                            inQNameScope, hasDepth, usesQName, hasCyclic);
                    }

                    branches[i] = new ArrayItemBranchPlan(
                        expName, expNs, targetType, UnwrapNullable(coreAssembly, targetType),
                        r.IsNullable, r.ItemType is not null, nested);
                    if (i == defaultRuleIndex) defaultBranchIndex = i;
                    if (i == nullSourceRuleIndex && r.IsNullable) nullWriteBranchIndex = i;
                }
            }

            var plan = new ArrayItemLevelPlan(
                id, nestingLevel, collectionType, colKind, declaredItemType, UnwrapNullable(coreAssembly, declaredItemType),
                memberXmlName, memberNamespace, fallbackRuleName, fallbackRuleNs, variesByUsePropItem, branches, defaultBranchIndex, nullWriteBranchIndex, hasTypedRules)
            {
                InQNameScope = inQNameScope,
                HasDepth = hasDepth,
                UsesQName = usesQName,
                HasCyclic = hasCyclic,
            };

            // Compute read flags (NeedsDispose, UsesXmlForLeafConv, NeedsInstanceMaterialize)
            if (structModels is not null && hasBuffers is not null && readSet is not null)
            {
                bool needsDispose = false;
                bool usesXml = false;
                bool needsInst = false;
                for (int bi = 0; bi < branches.Length; bi++)
                {
                    var br = branches[bi];
                    if (br.NestedLevel is { } nl)
                    {
                        if (nl.NeedsDispose) needsDispose = true;
                        if (nl.UsesXmlForLeafConv) usesXml = true;
                        if (nl.NeedsInstanceMaterialize) needsInst = true;
                    }
                    else
                    {
                        if (TypeNeedsPendingDispose(coreAssembly, module, br.TargetType, structModels, hasBuffers, readSet, canPendingBuffer))
                            needsDispose = true;
                        var leaves = new List<ITypeSymbol>(1);
                        CollectNestedFastLeafTypes(coreAssembly, module, br.TargetType, leaves);
                        for (int li = 0; li < leaves.Count; li++)
                        {
                            if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawLeaf)
                            {
                                var leaf = NormalizeTupleNamedType(rawLeaf);
                                if (leafConvModels is not null && leafConvModels.Contains(leaf)) { usesXml = true; needsInst = true; }
                                if (defaultValModels is not null && defaultValModels.Contains(leaf)) needsInst = true;
                            }
                        }
                    }
                }
                plan.NeedsDispose = needsDispose;
                plan.UsesXmlForLeafConv = usesXml;
                plan.NeedsInstanceMaterialize = needsInst;
            }

            Levels[id] = plan;
            return plan;
        }
    }

    // =========================================================================
    // Shared Typed Value Element Emitters (FastWrite, CoreWriter, FastRead, CoreReader)
    // =========================================================================

    private static void EmitWriteTypedValueElement(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valueType,
        string valueExpr,
        string elemName,
        string elemNs,
        string parentNsExpr,
        string depthExpr,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool callerInQNameScope,
        bool hasPolyOrUnionScope,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        DictWritePlanTable dictWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans,
        HashSet<INamedTypeSymbol>? cyclicWriteModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        string uniqueSuffix,
        ArrayItemLevelPlan? nestedArrayLevel = null,
        string? itemWroteStmt = null)
    {
        bool useScoped = hasPolyOrUnionScope && callerInQNameScope;
        string elemNsOrNullArg = elemNs.Length == 0 ? "null" : Literal(elemNs);
        string nsAttrText = " xmlns=\"" + EscapeXmlAttribute(elemNs) + "\"";
        bool parentNsAlwaysNull = string.Equals(parentNsExpr, "null", StringComparison.Ordinal);
        bool nsAlwaysFalse = parentNsAlwaysNull && elemNs.Length == 0;
        bool nsAlwaysTrue = parentNsAlwaysNull && elemNs.Length != 0;
        string nsCondExpr = elemNs.Length == 0
            ? "(" + parentNsExpr + " != null)"
            : "!string.Equals(" + parentNsExpr + ", " + Literal(elemNs) + ", global::System.StringComparison.Ordinal)";
        string dpVar = "__tdp" + uniqueSuffix;
        string teVar = "__tte" + uniqueSuffix;
        string vVar = "__tv" + uniqueSuffix;

        void EmitIndentBeforeOpen()
        {
            if (supportIndentation)
                w.WriteLine($"if (Options.WriteIndented) AppendLayout(ref sb, {depthExpr});");
        }

        void EmitMarkWrote()
        {
            if (itemWroteStmt is not null)
                w.WriteLine(itemWroteStmt);
        }

        void EmitNilSelfClose()
        {
            if (useScoped)
            {
                w.WriteLine($"__WriteNilScoped(ref sb, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, {elemNsOrNullArg}, {parentNsExpr}, in __qScope);");
            }
            else if (nsAlwaysFalse)
            {
                w.WriteLine($"sb.Write({Utf8BytesExpr(NilElementText(elemName), supportsUtf8Literals)});");
            }
            else if (nsAlwaysTrue)
            {
                w.WriteLine($"sb.Write({Utf8BytesExpr(NilElementText(elemName, elemNs), supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"if ({nsCondExpr}) sb.Write({Utf8BytesExpr(NilElementText(elemName, elemNs), supportsUtf8Literals)}); else sb.Write({Utf8BytesExpr(NilElementText(elemName), supportsUtf8Literals)});");
            }
        }

        void EmitDynOpen(bool recordTe, out bool usesDynPfx)
        {
            usesDynPfx = useScoped && elemNs.Length != 0;
            if (usesDynPfx)
            {
                w.WriteLine($"string? {dpVar} = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty({Literal(elemNs)}) : null;");
                w.WriteLine($"if ({dpVar} is not null) {{ sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName, supportsUtf8Literals)}); }}");
                w.WriteIndented($"else {{ sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)}); ");
                if (nsAlwaysTrue)
                    w.Append($"sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                else if (!nsAlwaysFalse)
                    w.Append($"if ({nsCondExpr}) sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                w.AppendLine(" }");
            }
            else if (nsAlwaysFalse)
            {
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)});");
            }
            else if (nsAlwaysTrue)
            {
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + elemName + nsAttrText, supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)}); if ({nsCondExpr}) sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
            }
            if (recordTe)
                w.WriteLine($"int {teVar} = sb.Length;");
            w.WriteLine("sb.WriteByte((byte)'>');");
        }

        void EmitDynClose(bool usesDynPfx)
        {
            if (usesDynPfx)
                EmitScopedCloseTag(w.Builder, elemName, supportsUtf8Literals, dpVar, new string(' ', w.Indentation * 4));
            else
                w.WriteLine($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
        }

        // 0. Nested ArrayItemLevelPlan (jagged collection)
        if (nestedArrayLevel is not null)
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            if (colNullable)
            {
                using (w.If($"{vVar} is null"))
                {
                    EmitNilSelfClose();
                }
                using (w.Else())
                {
                    EmitNestedArrayLevelWriteBody(IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                }
            }
            else
            {
                EmitNestedArrayLevelWriteBody(vVar);
            }
            EmitMarkWrote();
            return;

            void EmitNestedArrayLevelWriteBody(string colExpr)
            {
                if (nestedArrayLevel.ColKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                EmitDynOpen(recordTe: true, out bool dynPfx);
                string parentNonNullExpr = parentNsAlwaysNull
                    ? "string.Empty"
                    : (parentNsExpr.StartsWith('"') ? parentNsExpr : "(" + parentNsExpr + " ?? string.Empty)");
                string nestedArrParentNsArg = dynPfx
                    ? "(" + dpVar + " is not null ? " + parentNonNullExpr + " : " + Literal(elemNs) + ")"
                    : Literal(elemNs);
                w.WriteIndented($"__WriteArrLevel_{nestedArrayLevel.Id}(ref sb, {colExpr}, {nestedArrParentNsArg}");
                if (nestedArrayLevel.HasDepth) w.Append($", {depthExpr}");
                w.Append(", ignoreNull, ignoreDefault");
                if (nestedArrayLevel.InQNameScope) w.Append(", ref __qScope");
                w.AppendLine(");");
                if (useScoped && nestedArrayLevel.InQNameScope)
                    w.WriteLine("if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                {
                    w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, {depthExpr}); ");
                    if (dynPfx)
                        w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    else
                        w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    w.AppendLine(" }");
                }
                else
                {
                    w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ ");
                    if (dynPfx)
                        w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    else
                        w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    w.AppendLine(" }");
                }
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            }
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, valueType);
        bool canBeNull = valueType.IsReferenceType || IsNullableValueType(valueType);
        var core = CoreAssemblyCache.Get(coreAssembly);

        // 1. QName / ExpandedName
        if (t is INamedTypeSymbol qNameScalar && core.IsQualifiedNameType(qNameScalar))
        {
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            using (w.If($"{vVar} is null"))
            {
                EmitNilSelfClose();
            }
            using (w.Else())
            {
                if (useScoped && elemNs.Length != 0)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(elemNs)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                string openPrefixExpr = Utf8BytesExpr("<" + elemName, supportsUtf8Literals);
                string closeTagExpr = Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals);
                string nsDeclExpr = nsAlwaysFalse
                    ? "global::System.ReadOnlySpan<byte>.Empty"
                    : (nsAlwaysTrue
                        ? Utf8BytesExpr(nsAttrText, supportsUtf8Literals)
                        : "(" + nsCondExpr + " ? " + Utf8BytesExpr(nsAttrText, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)");
                string emptyTagExpr = nsAlwaysFalse
                    ? Utf8BytesExpr("<" + elemName + " />", supportsUtf8Literals)
                    : (nsAlwaysTrue
                        ? Utf8BytesExpr("<" + elemName + nsAttrText + " />", supportsUtf8Literals)
                        : "(" + nsCondExpr + " ? " + Utf8BytesExpr("<" + elemName + nsAttrText + " />", supportsUtf8Literals) + " : " + Utf8BytesExpr("<" + elemName + " />", supportsUtf8Literals) + ")");
                if (callerInQNameScope)
                {
                    w.WriteLine($"__WriteQNameElemInScope(ref sb, {openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, {vVar}.Name, {vVar}.Namespace, {vVar}.IsEmpty, {Literal(elemNs)}, in __qScope);");
                }
                else
                {
                    string wm = core.IsXmlQualifiedNameType(qNameScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                    w.WriteLine($"sb.{wm}({openPrefixExpr}, {nsDeclExpr}, {closeTagExpr}, {emptyTagExpr}, {vVar}, {Literal(elemNs)}, null, Options.XmlEdition);");
                }
            }
            EmitMarkWrote();
            return;
        }

        // 2. byte[]
        if (IsByteArray(t))
        {
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            using (w.If($"{vVar} is null"))
            {
                EmitNilSelfClose();
            }
            using (w.Else())
            {
                EmitDynOpen(recordTe: true, out bool dynPfx);
                w.WriteIndented($"if ({vVar}.Length > 0) {{ sb.WriteBase64((global::System.ReadOnlySpan<byte>){vVar}); ");
                if (dynPfx)
                    w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                else
                    w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                w.AppendLine(" }");
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            }
            EmitMarkWrote();
            return;
        }

        // 3. Scalars & Enums
        if (t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            bool selfClosingEmpty = IsSelfClosingEmptyScalar(coreAssembly, namedScalar, contextType);
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            if (canBeNull)
            {
                string unwrappedVar = IsNullableValueType(valueType) ? vVar + ".Value" : vVar;
                using (w.If($"{vVar} is null"))
                {
                    EmitNilSelfClose();
                }
                using (w.Else())
                {
                    EmitScalarBody(unwrappedVar, vVar);
                }
            }
            else
            {
                EmitScalarBody(vVar, vVar);
            }
            EmitMarkWrote();
            return;

            void EmitScalarBody(string unwrappedExpr, string rawVarExpr)
            {
                EmitDynOpen(recordTe: selfClosingEmpty, out bool dynPfx);
                if (selfClosingEmpty)
                {
                    if (dynPfx)
                    {
                        EmitWriteSelfClosingScalarBodyScoped(w.Builder, coreAssembly, namedScalar, unwrappedExpr, elemName, teVar, dpVar, supportsUtf8Literals, new string(' ', w.Indentation * 4));
                        w.AppendLine();
                    }
                    else
                    {
                        EmitWriteSelfClosingScalarBody(w.Builder, coreAssembly, namedScalar, unwrappedExpr, elemName, teVar, supportsUtf8Literals, new string(' ', w.Indentation * 4));
                        w.AppendLine();
                    }
                }
                else
                {
                    w.WriteIndented("");
                    EmitWriteScalarValue(w.Builder, coreAssembly, valueType, rawVarExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    w.AppendLine();
                    EmitDynClose(dynPfx);
                }
            }
        }

        // 4. Dictionary
        if (dictWritePlans.TryGet(valueType, callerInQNameScope, out var dictPlan) && dictPlan is not null)
        {
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            using (w.If($"{vVar} is null"))
            {
                EmitNilSelfClose();
            }
            using (w.Else())
            {
                if (useScoped && elemNs.Length != 0)
                    w.WriteLine($"if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty({Literal(elemNs)}) is not null) {{ __qScope.DeclinedCollision = true; return; }}");
                string hstVar = "__qhD" + uniqueSuffix;
                if (useScoped) w.WriteLine($"int {hstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitDynOpen(recordTe: true, out bool dynPfx);
                bool dictHasDepth = supportIndentation || dictPlan.HasCyclicValue;
                w.WriteLine($"__WriteDict_{dictPlan.Id}(ref sb, {vVar}{(dictHasDepth ? ", " + depthExpr : "")}{(elemNs.Length != 0 ? ", true" : ", false")}, ignoreNull, ignoreDefault{(dictPlan.InQNameScope ? ", ref __qScope" : "")});");
                if (useScoped) w.WriteLine($"__qScope.HistoryCount = {hstVar}; if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                {
                    w.WriteLine($"if (sb.Length > {teVar} + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, {depthExpr}); sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)}); }}");
                }
                else
                {
                    w.WriteLine($"if (sb.Length > {teVar} + 1) sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                }
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            }
            EmitMarkWrote();
            return;
        }

        // 5. Ordinary Collection (e.g. choice branch or union Tagged case of List<T> / T[])
        if (TryClassifyFastCollection(coreAssembly, module, valueType, out var colKind, out var colItemType))
        {
            bool colCanBeNull = valueType.IsReferenceType || IsNullableValueType(valueType);
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            if (colCanBeNull)
            {
                using (w.If($"{vVar} is null"))
                {
                    EmitNilSelfClose();
                }
                using (w.Else())
                {
                    EmitInnerCollectionWrite(IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                }
            }
            else
            {
                EmitInnerCollectionWrite(vVar);
            }
            EmitMarkWrote();
            return;

            void EmitInnerCollectionWrite(string colExpr)
            {
                if (colKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                string hstVar = "__qhC" + uniqueSuffix;
                if (useScoped) w.WriteLine($"int {hstVar} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitDynOpen(recordTe: true, out bool dynPfx);
                string childColParentNsExpr = dynPfx
                    ? "(" + dpVar + " is not null ? " + parentNsExpr + " : " + elemNsOrNullArg + ")"
                    : elemNsOrNullArg;
                string iwVar = "__iwC" + uniqueSuffix;
                if (supportIndentation) w.WriteLine($"bool {iwVar} = false;");
                string itVar = "__itC" + uniqueSuffix;
                using (w.ForEach($"var {itVar} in {colExpr}"))
                {
                    EmitWriteTypedValueElement(
                        w, coreAssembly, module, colItemType, itVar, "Item", "", childColParentNsExpr,
                        "(" + depthExpr + " + 1)", supportIndentation, supportsUtf8Literals, callerInQNameScope,
                        hasPolyOrUnionScope, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                        activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                        contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                        uniqueSuffix + "i", nestedArrayLevel: null,
                        itemWroteStmt: supportIndentation ? iwVar + " = true;" : null);
                }
                if (useScoped) w.WriteLine($"__qScope.HistoryCount = {hstVar}; if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                {
                    w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ if (Options.WriteIndented && {iwVar}) AppendLayout(ref sb, {depthExpr}); ");
                    if (dynPfx)
                        w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    else
                        w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    w.AppendLine(" }");
                }
                else
                {
                    w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ ");
                    if (dynPfx)
                        w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    else
                        w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                    w.AppendLine(" }");
                }
                w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
            }
        }

        // 6. Model, Polymorphic Base, or C# Union
        if (t is INamedTypeSymbol rawModel)
        {
            INamedTypeSymbol model = NormalizeTupleNamedType(rawModel);
            string modelSimple = FastMethodName(model);
            bool isUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(model);
            bool isPoly = activePolyWritePlans is not null && activePolyWritePlans.ContainsKey(model);
            bool isStruct = model.TypeKind == TypeKind.Struct;
            bool isNullableStruct = isStruct && IsNullableValueType(valueType);
            string scopeArg = callerInQNameScope ? "__qScope" : "__qLoc" + uniqueSuffix;

            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitIndentBeforeOpen();
            if (isUnion)
            {
                if (canBeNull)
                {
                    using (w.If($"{vVar} is null"))
                    {
                        EmitNilSelfClose();
                    }
                    using (w.Else())
                    {
                        EmitUnionCall(isNullableStruct ? vVar + ".Value" : vVar);
                    }
                }
                else
                {
                    EmitUnionCall(vVar);
                }
                EmitMarkWrote();
                return;

                void EmitUnionCall(string uExpr)
                {
                    string uArg = uExpr;
                    if (isStruct)
                    {
                        if (isNullableStruct)
                        {
                            w.WriteLine($"var {vVar}u = {uExpr};");
                            uArg = "in " + vVar + "u";
                        }
                        else
                        {
                            uArg = "in " + uExpr;
                        }
                    }
                    if (!callerInQNameScope)
                        w.WriteLine($"var {scopeArg} = new __QNameScope(Options.XmlEdition);");
                    w.WriteLine($"__WriteUnion_{modelSimple}(ref sb, {uArg}, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, {elemNsOrNullArg}, {parentNsExpr}, false, {depthExpr}, ignoreNull, ignoreDefault, ref {scopeArg});");
                    if (callerInQNameScope)
                        w.WriteLine($"if ({scopeArg}.DeclinedCollision) return;");
                }
            }

            if (isPoly)
            {
                using (w.If($"{vVar} is null"))
                {
                    EmitNilSelfClose();
                }
                using (w.Else())
                {
                    if (!callerInQNameScope)
                        w.WriteLine($"var {scopeArg} = new __QNameScope(Options.XmlEdition);");
                    w.WriteLine($"__WritePoly_{modelSimple}(ref sb, {vVar}, {Utf8BytesExpr(elemName, supportsUtf8Literals)}, {elemNsOrNullArg}, {parentNsExpr}, false, {depthExpr}, ignoreNull, ignoreDefault, ref {scopeArg});");
                    if (callerInQNameScope)
                        w.WriteLine($"if ({scopeArg}.DeclinedCollision) return;");
                }
                EmitMarkWrote();
                return;
            }

            // Concrete non-poly, non-union model
            if (canBeNull)
            {
                using (w.If($"{vVar} is null"))
                {
                    EmitNilSelfClose();
                }
                using (w.Else())
                {
                    EmitConcreteModelCall(isNullableStruct ? vVar + ".Value" : vVar);
                }
            }
            else
            {
                EmitConcreteModelCall(vVar);
            }
            EmitMarkWrote();
            return;

            void EmitConcreteModelCall(string mExpr)
            {
                string mVar = mExpr;
                if (isStruct && (isNullableStruct || HasNonReadOnlyStructGetter(coreAssembly, model)))
                {
                    mVar = vVar + "s";
                    w.WriteLine($"var {mVar} = {mExpr};");
                }
                string mArg = StructWriteParamMod(coreAssembly, model) + mVar;
                EmitIdentityGuard(w.Builder, mVar, model, "__id" + uniqueSuffix);

                bool mHasText = GetTextMember(coreAssembly, model) is not null;
                bool mHasQNameAttrs = HasQNameAttribute(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool mHasQNameText = HasQNameTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool mInQScope = qNameScopeModels.Contains(model);
                bool mHasDepth = supportIndentation || (cyclicWriteModels is not null && cyclicWriteModels.Contains(model));
                bool dynPfx = useScoped && elemNs.Length != 0;

                if (mInQScope)
                {
                    if (callerInQNameScope)
                    {
                        w.WriteLine($"int __qSav{uniqueSuffix} = __qScope.Count;");
                        if (hasPolyOrUnionScope) w.WriteLine($"int __qHst{uniqueSuffix} = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    }
                    else
                    {
                        w.WriteLine($"var {scopeArg} = new __QNameScope(Options.XmlEdition);");
                    }
                    if (mHasQNameAttrs || mHasQNameText)
                        w.WriteLine($"int __qSyn{uniqueSuffix} = 0;");
                }

                if (dynPfx)
                {
                    w.WriteLine($"string? {dpVar} = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty({Literal(elemNs)}) : null;");
                    w.WriteLine($"if ({dpVar} is not null) {{ sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName, supportsUtf8Literals)}); }}");
                    w.WriteLine($"else sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + elemName, supportsUtf8Literals)});");
                }

                if (HasAttributeProperties(coreAssembly, model))
                {
                    if (mHasQNameAttrs)
                        w.WriteLine($"AppendAttributes{modelSimple}(ref sb, {mArg}, {Literal(elemNs)}, ignoreDefault, ref {scopeArg}, ref __qSyn{uniqueSuffix});");
                    else
                        w.WriteLine($"AppendAttributes{modelSimple}(ref sb, {mArg}, ignoreDefault);");
                }

                if (mHasQNameText)
                {
                    string nsSpanExpr;
                    if (dynPfx)
                        nsSpanExpr = nsAlwaysTrue
                            ? "(" + dpVar + " is null ? " + Utf8BytesExpr(nsAttrText, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)"
                            : (nsAlwaysFalse
                                ? "global::System.ReadOnlySpan<byte>.Empty"
                                : "(" + dpVar + " is null && " + nsCondExpr + " ? " + Utf8BytesExpr(nsAttrText, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)");
                    else
                        nsSpanExpr = nsAlwaysFalse
                            ? "global::System.ReadOnlySpan<byte>.Empty"
                            : (nsAlwaysTrue
                                ? Utf8BytesExpr(nsAttrText, supportsUtf8Literals)
                                : "(" + nsCondExpr + " ? " + Utf8BytesExpr(nsAttrText, supportsUtf8Literals) + " : global::System.ReadOnlySpan<byte>.Empty)");
                    w.WriteLine($"Serialize{modelSimple}(ref sb, {mArg}, {nsSpanExpr}, {Literal(elemNs)}, ref {scopeArg}, ref __qSyn{uniqueSuffix});");
                    EmitDynClose(dynPfx);
                }
                else
                {
                    if (dynPfx)
                    {
                        if (nsAlwaysTrue)
                            w.WriteLine($"if ({dpVar} is null) sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                        else if (!nsAlwaysFalse)
                            w.WriteLine($"if ({dpVar} is null && {nsCondExpr}) sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                    }
                    else if (nsAlwaysTrue)
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                    }
                    else if (!nsAlwaysFalse)
                    {
                        w.WriteLine($"if ({nsCondExpr}) sb.Write({Utf8BytesExpr(nsAttrText, supportsUtf8Literals)});");
                    }

                    if (!mHasText)
                        w.WriteLine($"int {teVar} = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");

                    string childParentNsArg = dynPfx
                        ? "(" + dpVar + " is not null ? " + parentNsExpr + " : " + elemNsOrNullArg + ")"
                        : elemNsOrNullArg;
                    w.WriteLine($"Serialize{modelSimple}(ref sb, {mArg}{(mHasDepth ? ", " + depthExpr : "")}{(nsModels.Contains(model) ? ", " + childParentNsArg : "")}, ignoreNull, ignoreDefault{(mInQScope ? ", ref " + scopeArg : "")});");
                    if (useScoped && mInQScope)
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                    if (mHasText)
                    {
                        EmitDynClose(dynPfx);
                    }
                    else
                    {
                        w.WriteIndented($"if (sb.Length > {teVar} + 1) {{ ");
                        if (dynPfx)
                            w.Append($"if ({dpVar} is not null) {{ sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {dpVar}); sb.Write({Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)}); }} else sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                        else
                            w.Append($"sb.Write({Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)});");
                        w.AppendLine(" }");
                        w.WriteLine($"else {{ sb.Length = {teVar}; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                }

                if (mInQScope && callerInQNameScope)
                {
                    w.WriteLine($"__qScope.Restore(__qSav{uniqueSuffix});");
                    if (hasPolyOrUnionScope) w.WriteLine($"__qScope.HistoryCount = __qHst{uniqueSuffix};");
                }
            }
        }
    }

    private static void EmitCoreWriteTypedValueElement(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valueType,
        string valueExpr,
        string elemNameExpr,
        string elemNsExpr,
        string depthExpr,
        string writerVar,
        string ignoreNullVar,
        string ignoreDefaultVar,
        string qBaseSynExpr,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        DictCoreWritePlanTable dictCoreWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        HashSet<INamedTypeSymbol>? coreCyclic,
        INamedTypeSymbol? contextType,
        string uniqueSuffix,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        string vVar = "__cwv" + uniqueSuffix;

        if (nestedArrayLevel is not null)
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            w.WriteLine($"var {vVar} = {valueExpr};");
            if (colNullable)
            {
                w.WriteLine($"if ({vVar} is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemNameExpr}, {elemNsExpr}); }}");
                using (w.Else())
                {
                    EmitCoreNestedArrCall(IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                }
            }
            else
            {
                EmitCoreNestedArrCall(vVar);
            }
            return;

            void EmitCoreNestedArrCall(string colExpr)
            {
                if (nestedArrayLevel.ColKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                w.WriteLine($"{writerVar}.WriteStartElement({elemNameExpr}, {elemNsExpr});");
                w.WriteLine($"__WriteCoreArrLevel_{nestedArrayLevel.Id}({writerVar}, {colExpr}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}, ref __activeCycles{(nestedArrayLevel.UsesQName ? ", " + qBaseSynExpr : "")});");
                w.WriteLine($"{writerVar}.WriteEndElement();");
            }
        }

        if (dictCoreWritePlans.TryGet(valueType, out var dictPlan) && dictPlan is not null)
        {
            w.WriteLine($"var {vVar} = {valueExpr};");
            w.WriteLine($"if ({vVar} is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemNameExpr}, {elemNsExpr}); }}");
            using (w.Else())
            {
                w.WriteLine($"{writerVar}.WriteStartElement({elemNameExpr}, {elemNsExpr});");
                w.WriteLine($"__WriteCoreDict_{dictPlan.Id}({writerVar}, {vVar}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{(dictPlan.HasCyclicValue ? ", ref __activeCycles" : "")}{(dictPlan.UsesQName ? ", " + qBaseSynExpr : "")});");
                w.WriteLine($"{writerVar}.WriteEndElement();");
            }
            return;
        }

        if (TryClassifyFastCollection(coreAssembly, module, valueType, out var colKind, out var colItemType))
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            w.WriteLine($"var {vVar} = {valueExpr};");
            if (colNullable)
            {
                w.WriteLine($"if ({vVar} is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemNameExpr}, {elemNsExpr}); }}");
                using (w.Else())
                {
                    EmitCoreInnerCol(IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                }
            }
            else
            {
                EmitCoreInnerCol(vVar);
            }
            return;

            void EmitCoreInnerCol(string colExpr)
            {
                if (colKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine($"if ({colExpr}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                w.WriteLine($"{writerVar}.WriteStartElement({elemNameExpr}, {elemNsExpr});");
                string itVar = "__cit" + uniqueSuffix;
                using (w.ForEach($"var {itVar} in {colExpr}"))
                {
                    EmitCoreWriteTypedValueElement(
                        w, coreAssembly, module, colItemType, itVar, "\"Item\"", "string.Empty",
                        "(" + depthExpr + " + 1)", writerVar, ignoreNullVar, ignoreDefaultVar, qBaseSynExpr,
                        writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                        contextType, uniqueSuffix + "i");
                }
                w.WriteLine($"{writerVar}.WriteEndElement();");
            }
        }

        // Delegate scalars, enums, byte[], structs, classes, polymorphic bases, and unions to EmitCoreWriteCollectionItem!
        using (w.Block())
        {
            w.WriteLine($"var {vVar} = {valueExpr};");
            EmitCoreWriteCollectionItem(w, coreAssembly, valueType, vVar, elemNameExpr, elemNsExpr, writeSet, qNameWriteModels, uniqueSuffix,
                depthExpr: depthExpr, writerVar: writerVar, ignoreNullVar: ignoreNullVar, ignoreDefaultVar: ignoreDefaultVar,
                qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
        }
    }

    private static void EmitReadTypedValueElement(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol targetType,
        bool allowNil,
        string targetVar,
        string? nullFlagVar,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        DictReadPlanTable dictReadPlans,
        ArrayItemPlanTable? arrayItemReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canResolveTag,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        INamedTypeSymbol? contextType,
        string failStmt,
        string uniqueSuffix,
        ArrayItemLevelPlan? nestedArrayLevel = null,
        bool checkRespectNullable = false,
        bool isSetNullable = true)
    {
        bool hasPolyOrUnion = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxArg = hasPolyOrUnion ? ", in __pctx" : "";
        string preValFalse = hasPolyOrUnion ? ", false" : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string nilDisallowGuard = hasPolyOrUnion
            ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
            : "if (__disallowOpt) " + failStmt;
        string consumeNil = canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "(!r.IsSelfClosing || r.StructuralError)";

        if (nestedArrayLevel is not null)
        {
            using (w.If("r.HasAttributes && r.IsNilElement()"))
            {
                if (!allowNil || (targetType.IsValueType && !IsNullableValueType(targetType)))
                {
                    w.WriteLine(failStmt);
                }
                else
                {
                    w.WriteLine(nilDisallowGuard);
                    w.WriteLine($"if ({consumeNil}) {failStmt}");
                    if (nullFlagVar is not null) w.WriteLine($"{nullFlagVar} = true;");
                    else w.WriteLine($"{targetVar} = null!;");
                }
            }
            using (w.Else())
            {
                w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                w.WriteLine($"var __na{uniqueSuffix} = ReadArrLevel_{nestedArrayLevel.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                w.WriteLine($"if (__na{uniqueSuffix} is null) {failStmt}");
                w.WriteLine($"{targetVar} = __na{uniqueSuffix};");
            }
            return;
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, targetType);
        INamedTypeSymbol? covObj = t is INamedTypeSymbol rawCov ? NormalizeTupleNamedType(rawCov) : null;
        bool covIsUnion = covObj is not null && activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(covObj);
        bool covIsPoly = covObj is not null && activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(covObj);
        bool covIsModel = covObj is not null && !covIsUnion && !covIsPoly && IsFastEligibleModelKind(coreAssembly, module, covObj) && readModels.Contains(covObj);
        bool isStructPending = covObj is not null && (covIsModel || covIsUnion) && structModels.Contains(covObj);
        bool isBufField = UsesPendingBuffer(coreAssembly, module, targetType, structModels, canPendingBuffer);
        bool targetCanBeNull = targetType.IsReferenceType || IsNullableValueType(targetType);

        // Nil handling (note: non-nullable struct unions allow xsi:nil="true" when allowNil is true -> Kind = -1!)
        bool isNonNullStructUnion = covIsUnion && covObj is not null && covObj.TypeKind == TypeKind.Struct && !IsNullableValueType(targetType);
        using (w.If("r.HasAttributes && r.IsNilElement()"))
        {
            if (!allowNil || (!targetCanBeNull && !isNonNullStructUnion))
            {
                w.WriteLine(failStmt);
            }
            else
            {
                w.WriteLine(nilDisallowGuard);
                if (checkRespectNullable && !isSetNullable && targetCanBeNull)
                    w.WriteLine($"if (__respectNullable) {failStmt}");
                w.WriteLine($"if ({consumeNil}) {failStmt}");
                if (isNonNullStructUnion)
                {
                    w.WriteLine($"{targetVar} = new Pending{FastMethodName(covObj!)} {{ Kind = -1 }};");
                }
                else if (nullFlagVar is not null)
                {
                    w.WriteLine($"{nullFlagVar} = true;");
                }
                else if (isStructPending)
                {
                    w.WriteLine($"{targetVar} = default;");
                }
                else
                {
                    w.WriteLine($"{targetVar} = null!;");
                }
            }
        }
        using (w.Else())
        {
            if (covIsUnion && covObj is not null)
            {
                string uSimple = FastMethodName(covObj);
                w.WriteLine($"if (r.StructuralError) {failStmt}");
                if (isStructPending)
                {
                    w.WriteLine($"if (!ReadUnion{uSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out {targetVar})) {failStmt}");
                }
                else
                {
                    w.WriteLine($"var __u{uniqueSuffix} = ReadUnion{uSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteLine($"if (__u{uniqueSuffix} is null) {failStmt}");
                    w.WriteLine($"{targetVar} = __u{uniqueSuffix};");
                }
            }
            else if (covIsPoly && covObj is not null)
            {
                w.WriteLine($"if (r.StructuralError) {failStmt}");
                w.WriteLine($"var __p{uniqueSuffix} = ReadPoly{FastMethodName(covObj)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                w.WriteLine($"if (__p{uniqueSuffix} is null) {failStmt}");
                w.WriteLine($"{targetVar} = __p{uniqueSuffix};");
            }
            else if (covIsModel && covObj is not null)
            {
                bool hasAttrs = HasAttributeProperties(coreAssembly, covObj);
                bool hasText = GetTextMember(coreAssembly, covObj) is not null;
                bool allowEmpty = !hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, covObj, contextPreserveInitOnly);
                if (allowEmpty)
                {
                    using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                    {
                        if (HasRequiredCtorParameter(coreAssembly, module, covObj, contextPreserveInitOnly))
                            w.WriteLine($"if (__respectReqCtor) {failStmt}");
                        if (isStructPending)
                            w.WriteLine($"{targetVar} = default;");
                        else
                            w.WriteLine($"{targetVar} = new Pending{FastMethodName(covObj)}();");
                    }
                    using (w.Else())
                    {
                        EmitConcreteReadInner();
                    }
                }
                else
                {
                    EmitConcreteReadInner();
                }

                void EmitConcreteReadInner()
                {
                    if (hasAttrs && !hasText)
                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                    else if (hasAttrs)
                        w.WriteLine($"if (r.IsSelfClosing || r.StructuralError) {failStmt}");
                    else
                        w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");

                    if (isStructPending)
                    {
                        w.WriteLine($"if (!Read{FastMethodName(covObj)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out {targetVar})) {failStmt}");
                    }
                    else
                    {
                        w.WriteLine($"var __m{uniqueSuffix} = Read{FastMethodName(covObj)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                        w.WriteLine($"if (__m{uniqueSuffix} is null) {failStmt}");
                        w.WriteLine($"{targetVar} = __m{uniqueSuffix};");
                    }
                }
            }
            else if (IsByteArray(t))
            {
                w.WriteLine($"if (!r.HasAttributes && r.IsSelfClosing) {targetVar} = global::System.Array.Empty<byte>();");
                using (w.Else())
                {
                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                    w.WriteLine($"if (!r.TryReadBase64(out var __b{uniqueSuffix})) {failStmt}");
                    w.WriteLine($"{targetVar} = __b{uniqueSuffix};");
                }
            }
            else if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
            {
                string? emptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, t, contextType);
                if (emptyExpr is not null)
                {
                    w.WriteLine($"if (!r.HasAttributes && r.IsSelfClosing) {targetVar} = {emptyExpr};");
                    using (w.Else())
                    {
                        EmitScalarReadInner();
                    }
                }
                else
                {
                    EmitScalarReadInner();
                }

                void EmitScalarReadInner()
                {
                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                    if (namedScalar.TypeKind == TypeKind.Enum)
                    {
                        w.WriteLine($"var __t{uniqueSuffix} = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(namedScalar)}(__t{uniqueSuffix}, out var __e{uniqueSuffix})) {failStmt}");
                        w.WriteLine($"{targetVar} = __e{uniqueSuffix};");
                    }
                    else if (CoreAssemblyCache.Get(coreAssembly).IsUriType(namedScalar))
                    {
                        w.WriteLine($"var __t{uniqueSuffix} = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__t{uniqueSuffix}, out var __u{uniqueSuffix})) {failStmt}");
                        w.WriteLine($"{targetVar} = __u{uniqueSuffix};");
                    }
                    else if (canFastScalars && TryGetFastScalarReaderMethod(coreAssembly, targetType) is { } fastRead)
                    {
                        w.WriteLine($"if (!r.{fastRead}(out var __s{uniqueSuffix})) {failStmt}");
                        w.WriteLine($"{targetVar} = __s{uniqueSuffix};");
                    }
                    else
                    {
                        w.WriteLine($"var __t{uniqueSuffix} = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                        w.WriteLine($"{targetVar} = {EmitScalarParse(coreAssembly, targetType, "__t" + uniqueSuffix)};");
                    }
                }
            }
            else if (dictReadPlans.TryGet(targetType, out var dictPlan) && dictPlan is not null)
            {
                w.WriteLine($"if (!r.HasAttributes && r.IsSelfClosing) {targetVar} = new global::System.Collections.Generic.Dictionary<string, {dictPlan.PendingValueDisplay}>();");
                using (w.Else())
                {
                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                    w.WriteLine($"var __d{uniqueSuffix} = __ReadDict_{dictPlan.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteLine($"if (__d{uniqueSuffix} is null) {failStmt}");
                    w.WriteLine($"{targetVar} = __d{uniqueSuffix};");
                }
            }
            else if (TryClassifyFastCollection(coreAssembly, module, targetType, out _, out var colItemType))
            {
                string itemDisplay = CollectionItemDisplay(coreAssembly, module, targetType, readModels, activePolyReadPlans);
                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                {
                    if (isBufField) w.WriteLine($"{targetVar} = default;");
                    else w.WriteLine($"{targetVar} = new global::System.Collections.Generic.List<{itemDisplay}>();");
                }
                using (w.Else())
                {
                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                    if (!isBufField)
                    {
                        w.WriteLine($"var __l{uniqueSuffix} = new global::System.Collections.Generic.List<{itemDisplay}>();");
                        w.WriteLine($"{targetVar} = __l{uniqueSuffix};");
                    }
                    string itTag = "__it" + uniqueSuffix;
                    using (w.While("true"))
                    {
                        w.WriteLine($"if (!r.NextTag(out var {itTag})) {{ if ({itTag}.Length == 0 || r.StructuralError) {failStmt} break; }}");
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag({itTag}, out var __il{uniqueSuffix}, out var __in{uniqueSuffix})) {failStmt}");
                        string cmpTag = canResolveTag ? "__il" + uniqueSuffix : itTag;
                        string cmpNs = canResolveTag ? "__in" + uniqueSuffix : "r.NamespaceUri";
                        string pfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                        w.WriteLine($"if (!{TagEqualsExpr(cmpTag, "Item", supportsUtf8Literals)} || {cmpNs} != null{pfxGuard}) {{ if (__disallowOpt || !r.TrySkipElement({itTag})) {failStmt} continue; }}");
                        string itemValVar = "__iv" + uniqueSuffix;
                        string pendingItemType = PendingType(coreAssembly, module, colItemType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                        bool itemIsStructBuf = isBufField;
                        var colItemUnwrapped = UnwrapNullable(coreAssembly, colItemType);
                        bool itemIsNullableStructModel = IsNullableValueType(colItemType) && colItemUnwrapped is INamedTypeSymbol rawIs && NormalizeTupleNamedType(rawIs).TypeKind == TypeKind.Struct && readModels.Contains(NormalizeTupleNamedType(rawIs));
                        bool itemIsStructPending = itemIsNullableStructModel && structModels.Contains(NormalizeTupleNamedType((INamedTypeSymbol)colItemUnwrapped));
                        w.WriteLine($"{pendingItemType} {itemValVar} = default!;");
                        string? itemNullFlag = null;
                        if (itemIsNullableStructModel)
                        {
                            itemNullFlag = "__inull" + uniqueSuffix;
                            w.WriteLine($"bool {itemNullFlag} = false;");
                        }
                        EmitReadTypedValueElement(
                            w, coreAssembly, module, colItemType, allowNil: true, itemValVar, itemNullFlag,
                            readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                            supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                            emitReqCtor, contextPreserveInitOnly, contextType, failStmt, uniqueSuffix + "i");
                        if (itemIsNullableStructModel)
                        {
                            if (itemIsStructPending)
                                w.WriteLine($"if ({itemNullFlag}) {itemValVar}.__IsNull = true;");
                            else
                                w.WriteLine($"if ({itemNullFlag}) {itemValVar} = null!;");
                        }
                        if (itemIsStructBuf)
                            w.WriteLine($"{targetVar}.AddSlot() = {itemValVar};");
                        else
                            w.WriteLine($"__l{uniqueSuffix}.Add({itemValVar});");
                    }
                    w.WriteLine($"if (r.StructuralError) {failStmt}");
                }
            }
        }
    }

    private static string FormatMaterializeTypedValueExpr(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol targetType,
        string pendingExpr,
        string? nullFlagExpr,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        DictReadPlanTable dictReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        if (nestedArrayLevel is not null)
        {
            string xmlArg = nestedArrayLevel.UsesXmlForLeafConv ? ", __xml" : "";
            string matCall = "MaterializeArrLevel_" + nestedArrayLevel.Id.ToString(CultureInfo.InvariantCulture) + "(" + pendingExpr + xmlArg + ")";
            if (nullFlagExpr is not null)
                return "(" + nullFlagExpr + " ? null! : " + matCall + ")";
            return "(" + pendingExpr + " is null ? null! : " + matCall + ")";
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, targetType);
        if (IsByteArray(t) || (t is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType)))
        {
            bool bang = targetType.IsReferenceType || IsNullableValueType(targetType);
            return pendingExpr + (bang ? "!" : "");
        }
        if (dictReadPlans.TryGet(targetType, out var dp) && dp is not null)
        {
            string xmlArg = dp.NeedsXml ? ", __xml" : "";
            return "(" + pendingExpr + " is null ? null! : __MatDict_" + dp.Id.ToString(CultureInfo.InvariantCulture) + "(" + pendingExpr + xmlArg + "))";
        }
        if (t is INamedTypeSymbol rawModel)
        {
            var model = NormalizeTupleNamedType(rawModel);
            if (IsFastEligibleModelKind(coreAssembly, module, model) && readModels.Contains(model))
            {
                string simple = FastMethodName(model);
                string full = FormatTypeNoTupleNames(model);
                bool isUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(model);
                bool isPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(model);
                bool isStructPending = !isPoly && structModels.Contains(model);
                bool isNullableStruct = model.TypeKind == TypeKind.Struct && IsNullableValueType(targetType);
                string xmlArg = leafConvModels.Contains(model) ? ", __xml" : "";
                string matName = isUnion ? "MaterializeUnion" + simple : (isPoly ? "MaterializePoly" + simple : "Materialize" + simple);
                if (isStructPending)
                {
                    string call = matName + "(in " + pendingExpr + xmlArg + ")";
                    if (nullFlagExpr is not null)
                        return "(" + nullFlagExpr + " ? " + (isNullableStruct ? "(" + full + "?)null" : "null!") + " : " + (isNullableStruct ? "(" + full + "?)" : "") + call + ")";
                    return isNullableStruct ? "(" + full + "?)" + call : call;
                }
                string classCall = matName + "(" + pendingExpr + "!" + xmlArg + ")";
                if (isNullableStruct)
                    return "(" + pendingExpr + " is null ? (" + full + "?)null : (" + full + "?)" + classCall + ")";
                if (targetType.IsReferenceType)
                    return "(" + pendingExpr + " is null ? null! : " + classCall + ")";
                return classCall;
            }
        }
        return pendingExpr + "!";
    }

    private static void EmitMaterializeTypedValueAssign(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol targetType,
        string pendingExpr,
        string? nullFlagExpr,
        string assignPrefix,
        string assignSuffix,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        DictReadPlanTable dictReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType,
        string uniqueSuffix,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        if (nestedArrayLevel is null && TryClassifyFastCollection(coreAssembly, module, targetType, out var colKind, out var colItemType))
        {
            var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
            var itemModel = TryGetCollectionItemModel(coreAssembly, module, UnwrapNullable(coreAssembly, targetType), readSet);
            string itemDisplay = FormatTypeNoTupleNames(colItemType, includeNullable: true);
            bool isBuf = UsesPendingBuffer(coreAssembly, module, targetType, structModels, canPendingBuffer);
            bool isNullableVal = IsNullableValueType(targetType);
            string nullExpr = isNullableVal ? "null" : "null!";

            if (itemModel is null)
            {
                if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ListInterface)
                    w.WriteLine($"{assignPrefix}{pendingExpr}!{assignSuffix}");
                else if (colKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine($"if ({pendingExpr} is null) {assignPrefix}{nullExpr}{assignSuffix} else {assignPrefix}__ToImmutableArray({pendingExpr}){assignSuffix}");
                else
                    w.WriteLine($"{assignPrefix}{pendingExpr} is null ? {nullExpr} : {FormatCoreMaterializeCollectionExpr(pendingExpr, colKind)}{assignSuffix}");
                return;
            }

            string imSimple = FastMethodName(itemModel);
            string imFull = FormatTypeNoTupleNames(itemModel);
            bool imIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemModel);
            bool imIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemModel);
            bool imIsStructPending = !imIsPoly && structModels.Contains(itemModel);
            bool imIsNullableStruct = itemModel.TypeKind == TypeKind.Struct && IsNullableValueType(colItemType);
            string xmlArg = leafConvModels.Contains(itemModel) ? ", __xml" : "";
            string matName = imIsUnion ? "MaterializeUnion" + imSimple : (imIsPoly ? "MaterializePoly" + imSimple : "Materialize" + imSimple);
            string listVar = "__ml" + uniqueSuffix;

            if (isBuf)
            {
                if (nullFlagExpr is not null)
                {
                    w.WriteLine($"if ({nullFlagExpr}) {assignPrefix}{nullExpr}{assignSuffix}");
                    using (w.Else())
                    {
                        EmitBufLoop();
                    }
                }
                else
                {
                    using (w.Block())
                    {
                        EmitBufLoop();
                    }
                }
                return;

                void EmitBufLoop()
                {
                    string jVar = "__j" + uniqueSuffix;
                    w.WriteLine($"var __sp{uniqueSuffix} = {pendingExpr}.Span;");
                    w.WriteLine($"var {listVar} = new global::System.Collections.Generic.List<{itemDisplay}>(__sp{uniqueSuffix}.Length);");
                    using (w.For($"int {jVar} = 0; {jVar} < __sp{uniqueSuffix}.Length; {jVar}++"))
                    {
                        if (imIsNullableStruct)
                            w.WriteLine($"{listVar}.Add(__sp{uniqueSuffix}[{jVar}].__IsNull ? ({imFull}?)null : ({imFull}?){matName}(in __sp{uniqueSuffix}[{jVar}]{xmlArg}));");
                        else
                            w.WriteLine($"{listVar}.Add({matName}(in __sp{uniqueSuffix}[{jVar}]{xmlArg}));");
                    }
                    w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr(listVar, colKind)}{assignSuffix}");
                }
            }
            string jListVar = "__j" + uniqueSuffix;
            string itListVar = "__it" + uniqueSuffix;
            w.WriteLine($"if ({pendingExpr} is null) {assignPrefix}{nullExpr}{assignSuffix}");
            using (w.Else())
            {
                w.WriteLine($"var {listVar} = new global::System.Collections.Generic.List<{itemDisplay}>({pendingExpr}.Count);");
                using (w.For($"int {jListVar} = 0; {jListVar} < {pendingExpr}.Count; {jListVar}++"))
                {
                    w.WriteLine($"var {itListVar} = {pendingExpr}[{jListVar}];");
                    if (imIsStructPending)
                    {
                        if (imIsNullableStruct)
                            w.WriteLine($"{listVar}.Add({itListVar}.__IsNull ? ({imFull}?)null : ({imFull}?){matName}(in {itListVar}{xmlArg}));");
                        else
                            w.WriteLine($"{listVar}.Add({matName}(in {itListVar}{xmlArg}));");
                    }
                    else if (imIsNullableStruct)
                    {
                        w.WriteLine($"{listVar}.Add(({itListVar} is null || {itListVar}.__IsNull) ? ({imFull}?)null : ({imFull}?){matName}({itListVar}{xmlArg}));");
                    }
                    else
                    {
                        w.WriteLine($"{listVar}.Add({itListVar} is null ? null! : {matName}({itListVar}{xmlArg}));");
                    }
                }
                w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr(listVar, colKind)}{assignSuffix}");
            }
            return;
        }

        string expr = FormatMaterializeTypedValueExpr(
            coreAssembly, module, targetType, pendingExpr, nullFlagExpr,
            readModels, structModels, leafConvModels, dictReadPlans,
            activePolyReadPlans, activeUnionReadPlans, canPendingBuffer, contextType, nestedArrayLevel);
        w.WriteLine($"{assignPrefix}{expr}{assignSuffix}");
    }

    private static void EmitCoreReadTypedValueIntoVar(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol targetType,
        bool allowNil,
        string targetVar,
        string depthExpr,
        string readerVar,
        HashSet<INamedTypeSymbol> readSet,
        DictCoreReadPlanTable dictCoreReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans,
        bool emitReqCtor,
        INamedTypeSymbol? contextType,
        string uniqueSuffix,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        bool hasPolyOrUnion = (corePolyPlans is { Count: > 0 }) || (coreUnionPlans is { Count: > 0 });
        string nilDiscCall = hasPolyOrUnion ? "__ValidateCoreNilDiscriminator(" + readerVar + ", false); " : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string targetFull = FormatTypeNoTupleNames(targetType, includeNullable: false);

        w.WriteLine($"if ({depthExpr} >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError({readerVar}, \"XML depth exceeds the limit of 64.\");");

        if (nestedArrayLevel is not null)
        {
            using (w.If($"global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement({readerVar})"))
            {
                if (!allowNil || (targetType.IsValueType && !IsNullableValueType(targetType)))
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent({readerVar}, typeof({targetFull}));");
                else
                    w.WriteLine($"{nilDiscCall}__ValidateScalarAttrsCore({readerVar}, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement({readerVar}); {targetVar} = null!;");
            }
            using (w.Else())
            {
                w.WriteLine($"{targetVar} = __ReadCoreArrLevel_{nestedArrayLevel.Id}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
            }
            return;
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, targetType);
        INamedTypeSymbol? covObj = t is INamedTypeSymbol rawCov ? NormalizeTupleNamedType(rawCov) : null;
        bool covIsUnion = covObj is not null && coreUnionPlans is not null && coreUnionPlans.ContainsKey(covObj);
        bool covIsPoly = covObj is not null && corePolyPlans is not null && corePolyPlans.ContainsKey(covObj);
        bool covIsModel = covObj is not null && !covIsUnion && !covIsPoly && IsFastEligibleModelKind(coreAssembly, module, covObj) && readSet.Contains(covObj);
        bool targetCanBeNull = targetType.IsReferenceType || IsNullableValueType(targetType);
        bool isNonNullStructUnion = covIsUnion && covObj is not null && covObj.TypeKind == TypeKind.Struct && !IsNullableValueType(targetType);

        using (w.If($"global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement({readerVar})"))
        {
            if (!allowNil || (!targetCanBeNull && !isNonNullStructUnion))
            {
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent({readerVar}, typeof({targetFull}));");
            }
            else if (isNonNullStructUnion)
            {
                w.WriteLine($"{targetVar} = __ReadCoreNilUnion_{FastMethodName(covObj!)}({readerVar}, __disallowOpt);");
            }
            else
            {
                w.WriteLine($"{nilDiscCall}__ValidateScalarAttrsCore({readerVar}, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement({readerVar}); {targetVar} = null!;");
            }
        }
        using (w.Else())
        {
            if (covIsUnion && covObj is not null)
            {
                w.WriteLine($"{targetVar} = __ReadCoreUnion_{FastMethodName(covObj)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
            }
            else if (covIsPoly && covObj is not null)
            {
                w.WriteLine($"{targetVar} = __ReadCorePoly_{FastMethodName(covObj)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
            }
            else if (covIsModel && covObj is not null)
            {
                w.WriteLine($"{targetVar} = __ReadCore_{FastMethodName(covObj)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
            }
            else if (dictCoreReadPlans.TryGet(targetType, out var dp) && dp is not null)
            {
                w.WriteLine($"{targetVar} = __ReadCoreDict_{dp.Id}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
            }
            else if (TryClassifyFastCollection(coreAssembly, module, targetType, out var colKind, out var colItemType))
            {
                string itemFull = FormatTypeNoTupleNames(colItemType, includeNullable: true);
                string listVar = "__cl" + uniqueSuffix;
                string skipStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                    ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(" + readerVar + ", " + depthExpr + " + 1, 64);"
                    : readerVar + ".Skip();";
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes({readerVar}, allowNil: true);");
                w.WriteLine($"__ValidateScalarAttrsCore({readerVar}, __disallowOpt);");
                w.WriteLine($"var {listVar} = new global::System.Collections.Generic.List<{itemFull}>();");
                w.WriteLine($"bool __ce{uniqueSuffix} = {readerVar}.IsEmptyElement;");
                w.WriteLine($"{readerVar}.ReadStartElement();");
                using (w.If($"!__ce{uniqueSuffix}"))
                {
                    using (w.While($"{readerVar}.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                    {
                        w.WriteLine($"if ({readerVar}.EOF || {readerVar}.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError({readerVar}, \"Unexpected end of XML.\");");
                        using (w.If($"{readerVar}.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                        {
                            w.WriteLine($"if (!string.Equals({readerVar}.LocalName, \"Item\", global::System.StringComparison.Ordinal) || {readerVar}.NamespaceURI.Length != 0) {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError({readerVar}, \"Unmapped XML member '\" + {readerVar}.Name + \"' is disallowed.\"); {skipStmt} continue; }}");
                            w.WriteLine($"{itemFull} __ci{uniqueSuffix} = default!;");
                            EmitCoreReadTypedValueIntoVar(
                                w, coreAssembly, module, colItemType, allowNil: true, "__ci" + uniqueSuffix,
                                "(" + depthExpr + " + 1)", readerVar, readSet, dictCoreReadPlans,
                                corePolyPlans, coreUnionPlans, emitReqCtor, contextType, uniqueSuffix + "i");
                            w.WriteLine($"{listVar}.Add(__ci{uniqueSuffix});");
                            w.WriteLine("continue;");
                        }
                        using (w.If($"{readerVar}.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                        {
                            w.WriteLine($"if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty({readerVar}.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError({readerVar}, \"Unexpected text in a collection element.\");");
                        }
                        w.WriteLine($"if (!{readerVar}.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError({readerVar}, \"Unexpected end of XML.\");");
                    }
                    w.WriteLine($"{readerVar}.ReadEndElement();");
                }
                w.WriteLine($"{targetVar} = {FormatCoreMaterializeCollectionExpr(listVar, colKind)};");
            }
            else if (IsByteArray(t))
            {
                w.WriteLine($"__ValidateScalarAttrsCore({readerVar}, __disallowOpt);");
                w.WriteLine($"{targetVar} = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64({readerVar});");
            }
            else if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
            {
                w.WriteLine($"__ValidateScalarAttrsCore({readerVar}, __disallowOpt);");
                if (namedScalar.SpecialType == SpecialType.System_String)
                    w.WriteLine($"{targetVar} = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString({readerVar});");
                else
                {
                    w.WriteIndented($"{targetVar} = ");
                    AppendCoreReadDirectScalarExpr(w, coreAssembly, namedScalar, readerVar: readerVar);
                    w.AppendLine(";");
                }
            }
        }
    }

    // =========================================================================
    // Pillar 3: C# [Union] / [XmlUnion] Fast Write, CoreWrite, Read, CoreRead
    // =========================================================================

    private static void EmitUnionWriteSupportHelpers(SourceWriter w, bool hasIUnionStruct, bool supportsUtf8Literals)
    {
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        string xsiTypePfx = Utf8BytesExpr(" xsi:type=\"", supportsUtf8Literals);

        if (hasIUnionStruct)
        {
            w.WriteLine("private static object? __ReadIUnionValue<T>(in T __v) where T : global::System.Runtime.CompilerServices.IUnion => __v.Value;");
            w.WriteLine("private static object? __ReadIUnionValueRef<T>(ref T __v) where T : global::System.Runtime.CompilerServices.IUnion => __v.Value;");
        }

        using (w.Method("private static void __WriteUnionDiscAttrs(ref global::CoreXml.Internal.FastUtf8Buffer sb, bool useXsiType, global::System.ReadOnlySpan<byte> discLocalUtf8, string discNs, global::System.ReadOnlySpan<byte> tokenUtf8, ref __QNameScope scope, out bool emitDeferredXsi, out string? deferredDiscPfx, out string? deferredDiscNs)"))
        {
            w.WriteLine("emitDeferredXsi = false; deferredDiscPfx = null; deferredDiscNs = null;");
            using (w.If("useXsiType"))
            {
                w.WriteLine($"sb.Write({xsiTypePfx}); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
                w.WriteLine("if (!scope.XsiInScope) { emitDeferredXsi = true; scope.XsiInScope = true; scope.HistoryCount++; }");
                w.WriteLine("return;");
            }
            using (w.If("discNs.Length == 0"))
            {
                w.WriteLine($"sb.WriteByte((byte)' '); sb.Write(discLocalUtf8); sb.Write({eqQuote}); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
                w.WriteLine("return;");
            }
            w.WriteLine("string? __discPfx = scope.TryLookupNonEmpty(discNs);");
            w.WriteLine("if (__discPfx is null) { __discPfx = scope.AllocNative(); scope.Push(__discPfx, discNs); deferredDiscPfx = __discPfx; deferredDiscNs = discNs; }");
            w.WriteLine($"sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discPfx); sb.WriteByte((byte)':'); sb.Write(discLocalUtf8); sb.Write({eqQuote}); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        }
    }

    private static void EmitUnionWriteMethod(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        DictWritePlanTable dictWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> activeUnionWritePlans,
        HashSet<INamedTypeSymbol> cyclicWriteModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        string full = FormatTypeNoTupleNames(unionModel);
        string simple = FastMethodName(unionModel);
        bool isStruct = unionModel.TypeKind == TypeKind.Struct;
        bool isCyclic = cyclicWriteModels.Contains(unionModel);
        string paramMod = isStruct ? "in " : "";

        using (w.Method($"private void __WriteUnion_{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {paramMod}{full} o, global::System.ReadOnlySpan<byte> __nameUtf8, string? __elemNs, string? __parentNs, bool __isRoot, int __depth, bool ignoreNull, bool ignoreDefault, ref __QNameScope __qScope)"))
        {
            w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (isCyclic && !isStruct)
                w.WriteLine("__qScope.PushCycle(o);");
            w.WriteLine("int __savedSyn = __qScope.Count;");
            w.WriteLine("bool __savedXsi = __qScope.XsiInScope;");
            w.WriteLine("int __savedHist = __qScope.HistoryCount;");
            w.WriteLine("if (!__isRoot) __qScope.HistoryCount++;");
            using (w.Try())
            {
                w.WriteLine("string __eNs = __elemNs ?? string.Empty;");
                w.WriteLine("string __pNs = __parentNs ?? string.Empty;");
                w.WriteLine("string? __dynPfx = !__isRoot && __eNs.Length != 0 && __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(__eNs) : null;");
                w.WriteLine("bool __includeNsDecl = __dynPfx is null && (__isRoot ? __eNs.Length != 0 : !string.Equals(__eNs, __pNs, global::System.StringComparison.Ordinal));");
                w.WriteLine("string __elemDefaultNs = __dynPfx is not null ? __pNs : __eNs;");
                w.WriteLine("string? __elemDefaultNsOrNull = __elemDefaultNs.Length == 0 ? null : __elemDefaultNs;");

                void EmitNilSelfCloseUnion()
                {
                    w.WriteLine("sb.WriteByte((byte)'<');");
                    w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                    w.WriteLine("sb.Write(__nameUtf8);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals)});");
                    w.WriteLine($"if (!__qScope.XsiInScope) sb.Write({Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)});");
                    w.WriteLine($"if (__includeNsDecl) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }}");
                    w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    w.WriteLine("return;");
                }

                void EmitUnionOpenTag()
                {
                    w.WriteLine("sb.WriteByte((byte)'<');");
                    w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                    w.WriteLine("sb.Write(__nameUtf8);");
                }

                void EmitUnionCloseTag()
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)});");
                    w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                    w.WriteLine("sb.Write(__nameUtf8); sb.WriteByte((byte)'>');");
                }

                void EmitUnionCaseWriteBody(int ci, UnionCaseSpec c, string caseValVar)
                {
                    bool caseCanBeNull = c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType);
                    if (caseCanBeNull)
                    {
                        using (w.If($"{caseValVar} is null"))
                        {
                            if (c.IsNullable)
                            {
                                EmitNilSelfCloseUnion();
                            }
                            else
                            {
                                w.WriteLine($"throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable union case '\" + typeof({FormatTypeNoTupleNames(c.NonNullCaseType)}) + \"' on '\" + typeof({full}) + \"'.\");");
                            }
                        }
                    }

                    if (plan.Representation == 0) // Tagged
                    {
                        EmitUnionOpenTag();
                        w.WriteLine($"if (__includeNsDecl) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }}");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        string actualValExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
                        ITypeSymbol nonNullTarget = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                        EmitWriteTypedValueElement(
                            w, coreAssembly, module, nonNullTarget, actualValExpr, c.XmlName, c.XmlNamespace,
                            "__elemDefaultNsOrNull", "__depth + 1", supportIndentation, supportsUtf8Literals,
                            callerInQNameScope: true, hasPolyOrUnionScope: true, writeSet, nsModels, qNameScopeModels,
                            dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                            contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                            string.Create(CultureInfo.InvariantCulture, $"u{ci}"));
                        w.WriteLine("if (__qScope.DeclinedCollision) return;");
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, __depth);");
                        EmitUnionCloseTag();
                        w.WriteLine("return;");
                        return;
                    }

                    // DiscriminatorAttribute (1) or Unwrapped (2)
                    EmitUnionOpenTag();
                    if (plan.Representation == 1)
                    {
                        if (plan.DiscriminatorAttributeName is not null)
                        {
                            w.WriteLine($"__WriteUnionDiscAttrs(ref sb, false, {Utf8BytesExpr(plan.DiscriminatorAttributeName, supportsUtf8Literals)}, {Literal(plan.DiscriminatorNamespace ?? "")}, {Utf8BytesExpr(c.XmlName, supportsUtf8Literals)}, ref __qScope, out bool __defXsi, out string? __defPfx, out string? __defNs);");
                        }
                        else
                        {
                            string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                            w.WriteLine("bool __uXsi = Options.UseXsiTypeDiscriminator;");
                            w.WriteLine($"__WriteUnionDiscAttrs(ref sb, __uXsi, {Utf8BytesExpr("type", supportsUtf8Literals)}, {Literal(defaultDiscNs)}, {Utf8BytesExpr(c.XmlName, supportsUtf8Literals)}, ref __qScope, out bool __defXsi, out string? __defPfx, out string? __defNs);");
                        }
                    }
                    else
                    {
                        w.WriteLine("const bool __defXsi = false; const string? __defPfx = null; const string? __defNs = null;");
                    }

                    void EmitDeferredDecls()
                    {
                        w.WriteLine("__WriteDeferredPolyDecls(ref sb, __defXsi, __defPfx, __defNs, global::System.ReadOnlySpan<byte>.Empty, false);");
                        w.WriteLine($"if (__includeNsDecl) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }}");
                    }

                    ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                    string nonNullValExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
                    var core = CoreAssemblyCache.Get(coreAssembly);

                    if (actualCase is INamedTypeSymbol qCase && core.IsQualifiedNameType(qCase))
                    {
                        using (w.If($"{nonNullValExpr}.IsEmpty"))
                        {
                            EmitDeferredDecls();
                            w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); return;");
                        }
                        w.WriteLine($"__ValidateQNameWrite({nonNullValExpr}.Name, {nonNullValExpr}.Namespace, __qScope.Edition);");
                        w.WriteLine($"string? __qp = __qScope.TryLookup({nonNullValExpr}.Namespace, __elemDefaultNs);");
                        w.WriteLine($"if (__qp is null) {{ int __qsi = 0; __qp = __qScope.Alloc(ref __qsi); sb.Write({Utf8BytesExpr(" xmlns:", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qp); sb.Write({Utf8BytesExpr("=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, {nonNullValExpr}.Namespace); sb.WriteByte((byte)'\"'); }}");
                        EmitDeferredDecls();
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine("if (__qp.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qp); sb.WriteByte((byte)':'); }");
                        w.WriteLine($"global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {nonNullValExpr}.Name);");
                        EmitUnionCloseTag();
                        w.WriteLine("return;");
                        return;
                    }

                    if (IsByteArray(actualCase))
                    {
                        EmitDeferredDecls();
                        using (w.If($"{nonNullValExpr}.Length > 0"))
                        {
                            w.WriteLine($"sb.WriteByte((byte)'>'); sb.WriteBase64((global::System.ReadOnlySpan<byte>){nonNullValExpr});");
                            EmitUnionCloseTag();
                        }
                        w.WriteLine($"else sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                        w.WriteLine("return;");
                        return;
                    }

                    if (actualCase is INamedTypeSymbol scalarCase && IsWriteSupportedScalarOrEnum(coreAssembly, scalarCase, extendedWriteScalars: true, contextType))
                    {
                        EmitDeferredDecls();
                        w.WriteLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                        if (scalarCase.SpecialType == SpecialType.System_String)
                            w.WriteLine($"if ({nonNullValExpr}.Length > 0) AppendEscaped(ref sb, {nonNullValExpr});");
                        else if (core.IsUriType(scalarCase))
                            w.WriteLine($"if ({nonNullValExpr}.OriginalString.Length > 0) AppendEscaped(ref sb, {nonNullValExpr}.OriginalString);");
                        else if (core.IsXmlHexBinaryType(scalarCase))
                            w.WriteLine($"if (!{nonNullValExpr}.Bytes.IsEmpty) sb.WriteHex({nonNullValExpr}.Bytes);");
                        else if (core.IsMemoryByteType(scalarCase))
                            w.WriteLine($"if (!{nonNullValExpr}.IsEmpty) sb.WriteBase64((global::System.ReadOnlyMemory<byte>){nonNullValExpr});");
                        else if (core.IsReadOnlyMemoryByteType(scalarCase))
                            w.WriteLine($"if (!{nonNullValExpr}.IsEmpty) sb.WriteBase64({nonNullValExpr});");
                        else if (core.IsArraySegmentByteType(scalarCase))
                            w.WriteLine($"if ({nonNullValExpr}.Count > 0) sb.WriteBase64({nonNullValExpr});");
                        else if (core.IsCultureInfoType(scalarCase))
                            w.WriteLine($"if ({nonNullValExpr}.Name.Length > 0) sb.WriteFormat({nonNullValExpr});");
                        else if (core.IsTimeZoneInfoType(scalarCase))
                            w.WriteLine($"if ({nonNullValExpr}.Id.Length > 0) sb.WriteFormat({nonNullValExpr});");
                        else if (scalarCase.TypeKind == TypeKind.Enum)
                            w.WriteLine($"__WriteEnumUtf8_{FastMethodName(scalarCase)}(ref sb, {nonNullValExpr});");
                        else
                        {
                            w.WriteIndented("");
                            EmitWriteScalarValue(w.Builder, coreAssembly, actualCase, nonNullValExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                            w.AppendLine();
                        }
                        using (w.If("sb.Length > __ute + 1"))
                        {
                            EmitUnionCloseTag();
                        }
                        w.WriteLine($"else {{ sb.Length = __ute; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        w.WriteLine("return;");
                        return;
                    }

                    // Concrete model direct body (DiscriminatorAttribute / Unwrapped)
                    INamedTypeSymbol child = NormalizeTupleNamedType((INamedTypeSymbol)actualCase);
                    string childSimple = FastMethodName(child);
                    bool childIsStruct = child.TypeKind == TypeKind.Struct;
                    string childVar = nonNullValExpr;
                    if (childIsStruct && (IsNullableValueType(c.CaseType) || HasNonReadOnlyStructGetter(coreAssembly, child)))
                    {
                        childVar = "__ucs" + ci.ToString(CultureInfo.InvariantCulture);
                        w.WriteLine($"var {childVar} = {nonNullValExpr};");
                    }
                    string childArg = StructWriteParamMod(coreAssembly, child) + childVar;
                    bool childHasAttrs = HasAttributeProperties(coreAssembly, child);
                    bool childHasQNameAttrs = HasQNameAttribute(coreAssembly, module, child, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    bool childHasText = GetTextMember(coreAssembly, child) is not null;
                    bool childHasQNameText = HasQNameTextMember(coreAssembly, module, child, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    bool childInQScope = qNameScopeModels.Contains(child);
                    bool childCyclic = cyclicWriteModels.Contains(child);
                    bool childHasDepth = supportIndentation || childCyclic;
                    bool childBodyTracksCycle = !childHasText && childCyclic && !childIsStruct &&
                        HasNonScalarWriteMembers(coreAssembly, module, child, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    // Prevent double-push: only push caseValue here if Serialize<Child> will NOT push it itself!
                    bool trackCaseHere = !childBodyTracksCycle && (isCyclic || childCyclic) && !childIsStruct;

                    void EmitChildBody()
                    {
                        if (childHasQNameAttrs || childHasQNameText)
                            w.WriteLine("int __qSyn = 0;");
                        if (childHasAttrs)
                        {
                            if (childHasQNameAttrs)
                                w.WriteLine($"AppendAttributes{childSimple}(ref sb, {childArg}, __elemDefaultNs, ignoreDefault, ref __qScope, ref __qSyn);");
                            else
                                w.WriteLine($"AppendAttributes{childSimple}(ref sb, {childArg}, ignoreDefault);");
                        }

                        if (childHasQNameText)
                        {
                            EmitDeferredDecls();
                            w.WriteLine($"Serialize{childSimple}(ref sb, {childArg}, global::System.ReadOnlySpan<byte>.Empty, __elemDefaultNs, ref __qScope, ref __qSyn);");
                            EmitUnionCloseTag();
                        }
                        else if (childHasText)
                        {
                            EmitDeferredDecls();
                            w.WriteLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                            w.WriteLine($"Serialize{childSimple}(ref sb, {childArg}{(childHasDepth ? ", __depth" : "")}{(nsModels.Contains(child) ? ", __elemDefaultNsOrNull" : "")}, ignoreNull, ignoreDefault{(childInQScope ? ", ref __qScope" : "")});");
                            using (w.If("sb.Length > __ute + 1"))
                            {
                                EmitUnionCloseTag();
                            }
                            w.WriteLine($"else {{ sb.Length = __ute; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                        else
                        {
                            EmitDeferredDecls();
                            w.WriteLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                            w.WriteLine($"Serialize{childSimple}(ref sb, {childArg}{(childHasDepth ? ", __depth" : "")}{(nsModels.Contains(child) ? ", __elemDefaultNsOrNull" : "")}, ignoreNull, ignoreDefault{(childInQScope ? ", ref __qScope" : "")});");
                            if (childInQScope)
                                w.WriteLine("if (__qScope.DeclinedCollision) return;");
                            using (w.If("sb.Length > __ute + 1"))
                            {
                                EmitUnionCloseTag();
                            }
                            w.WriteLine($"else {{ sb.Length = __ute; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }

                    if (trackCaseHere)
                    {
                        w.WriteLine($"__qScope.PushCycle({childVar});");
                        using (w.Try())
                        {
                            EmitChildBody();
                        }
                        using (w.Finally())
                        {
                            w.WriteLine("__qScope.PopCycle();");
                        }
                    }
                    else
                    {
                        EmitChildBody();
                    }
                    w.WriteLine("return;");
                }

                // Defensive stack copy for non-readonly struct unions with non-readonly accessors!
                string uRecv = "o";
                if (plan.NeedsDefensiveCopy)
                {
                    w.WriteLine("var __uc = o;");
                    uRecv = "__uc";
                }

                if (!plan.ImplementsIUnion)
                {
                    if (plan.HasHasValue)
                    {
                        using (w.If($"!{uRecv}.HasValue"))
                        {
                            EmitNilSelfCloseUnion();
                        }
                    }
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        string outType = c.TryGetOutTypeDisplay ?? FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                        using (w.If($"{uRecv}.TryGetValue(out {outType} {cVar})"))
                        {
                            EmitUnionCaseWriteBody(ci, c, cVar);
                        }
                    }
                    EmitNilSelfCloseUnion();
                }
                else
                {
                    if (plan.HasPublicValueProperty)
                        w.WriteLine($"object? __uv = {uRecv}.Value;");
                    else if (isStruct && plan.NeedsDefensiveCopy)
                        w.WriteLine($"object? __uv = __ReadIUnionValueRef(ref {uRecv});");
                    else if (isStruct)
                        w.WriteLine($"object? __uv = __ReadIUnionValue(in {uRecv});");
                    else
                        w.WriteLine($"object? __uv = ((global::System.Runtime.CompilerServices.IUnion){uRecv}).Value;");

                    using (w.If("__uv is null"))
                    {
                        EmitNilSelfCloseUnion();
                    }
                    w.WriteLine("global::System.Type __rt = __uv.GetType();");
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        string actualFull = FormatTypeNoTupleNames(UnwrapNullable(coreAssembly, c.NonNullCaseType));
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                        using (w.If($"__rt == typeof({actualFull})"))
                        {
                            w.WriteLine($"var {cVar} = ({actualFull})__uv;");
                            EmitUnionCaseWriteBody(ci, c, cVar);
                        }
                    }
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                        if (actualCase.IsValueType || actualCase.IsSealed) continue;
                        string actualFull = FormatTypeNoTupleNames(actualCase);
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__ca{ci}");
                        using (w.If($"__uv is {actualFull} {cVar}"))
                        {
                            EmitUnionCaseWriteBody(ci, c, cVar);
                        }
                    }
                    w.WriteLine($"throw new global::System.NotSupportedException(\"Union '\" + typeof({full}) + \"' returned undeclared case type '\" + __rt + \"'.\");");
                }
            }
            using (w.Finally())
            {
                w.WriteLine("__qScope.Restore(__savedSyn);");
                w.WriteLine("__qScope.XsiInScope = __savedXsi;");
                w.WriteLine("__qScope.HistoryCount = __savedHist;");
                if (isCyclic && !isStruct)
                    w.WriteLine("__qScope.PopCycle();");
            }
        }
    }

    private static string FormatNonNullOuterType(ITypeSymbol type)
    {
        ITypeSymbol nonNullOuter = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        return FormatTypeNoTupleNames(nonNullOuter, includeNullable: true);
    }

    private static bool TypeCoreWriteNeedsActiveCycles(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valueType,
        DictCoreWritePlanTable dictCoreWritePlans,
        HashSet<INamedTypeSymbol> coreCyclic)
    {
        if (dictCoreWritePlans.TryGet(valueType, out var dp) && dp is not null)
            return dp.HasCyclicValue;
        if (TryClassifyFastCollection(coreAssembly, module, valueType, out _, out var itemType))
            return TypeCoreWriteNeedsActiveCycles(coreAssembly, module, itemType, dictCoreWritePlans, coreCyclic);
        ITypeSymbol t = UnwrapNullable(coreAssembly, valueType);
        return t is INamedTypeSymbol raw && coreCyclic.Contains(NormalizeTupleNamedType(raw));
    }

    private static void EmitUnionCoreWriteMethod(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        DictCoreWritePlanTable dictCoreWritePlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> coreUnionPlans,
        HashSet<INamedTypeSymbol> coreCyclic,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        string full = FormatTypeNoTupleNames(unionModel);
        string simple = FastMethodName(unionModel);
        bool isStruct = unionModel.TypeKind == TypeKind.Struct;
        bool isCyclic = coreCyclic.Contains(unionModel);
        bool usesQName = qNameWriteModels.Contains(unionModel);
        string paramMod = isStruct ? "in " : "";

        bool needsLocalActiveCycles = false;
        if (!isCyclic)
        {
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                ITypeSymbol nonNullTarget = UnwrapNullable(coreAssembly, plan.Cases[ci].NonNullCaseType);
                if (TypeCoreWriteNeedsActiveCycles(coreAssembly, module, nonNullTarget, dictCoreWritePlans, coreCyclic))
                {
                    needsLocalActiveCycles = true;
                    break;
                }
            }
        }

        using (w.Method($"private void __WriteCoreUnion_{simple}(global::CoreXml.CoreXmlWriter w, string __elemName, string __elemNs, {paramMod}{full} o, int __depth, bool ignoreNull, bool ignoreDefault{(isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")}{(usesQName ? ", int __qBaseSyn" : "")})"))
        {
            w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (needsLocalActiveCycles)
                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            else if (isCyclic && !isStruct)
                w.WriteLine("__PushCoreCycle(ref __activeCycles, o);");

            using (w.Try())
            {
                void EmitCoreNilUnion()
                {
                    w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, __elemName, __elemNs);");
                    w.WriteLine("return;");
                }

                void EmitCoreUnionCaseBody(int ci, UnionCaseSpec c, string caseValVar)
                {
                    bool caseCanBeNull = c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType);
                    if (caseCanBeNull)
                    {
                        using (w.If($"{caseValVar} is null"))
                        {
                            if (c.IsNullable)
                            {
                                EmitCoreNilUnion();
                            }
                            else
                            {
                                w.WriteLine($"throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable union case '\" + typeof({FormatTypeNoTupleNames(c.NonNullCaseType)}) + \"' on '\" + typeof({full}) + \"'.\");");
                            }
                        }
                    }

                    w.WriteLine("w.WriteStartElement(__elemName, __elemNs);");
                    string nonNullExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
                    ITypeSymbol nonNullTarget = UnwrapNullable(coreAssembly, c.NonNullCaseType);

                    if (plan.Representation == 0) // Tagged
                    {
                        EmitCoreWriteTypedValueElement(
                            w, coreAssembly, module, nonNullTarget, nonNullExpr, Literal(c.XmlName), Literal(c.XmlNamespace),
                            "__depth + 1", "w", "ignoreNull", "ignoreDefault", usesQName ? "__qBaseSyn" : "0",
                            writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                            contextType, string.Create(CultureInfo.InvariantCulture, $"uc{ci}"));
                        w.WriteLine("w.WriteEndElement();");
                        w.WriteLine("return;");
                        return;
                    }

                    if (plan.Representation == 1) // DiscriminatorAttribute
                    {
                        if (plan.DiscriminatorAttributeName is not null)
                        {
                            string discNs = plan.DiscriminatorNamespace ?? "";
                            if (discNs.Length == 0)
                                w.WriteLine($"w.WriteAttributeString(null, {Literal(plan.DiscriminatorAttributeName)}, string.Empty, {Literal(c.XmlName)});");
                            else
                                w.WriteLine($"w.WriteAttributeString(null, {Literal(plan.DiscriminatorAttributeName)}, {Literal(discNs)}, {Literal(c.XmlName)});");
                        }
                        else
                        {
                            string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                            w.WriteLine($"if (Options.UseXsiTypeDiscriminator) w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", {Literal(c.XmlName)});");
                            if (defaultDiscNs.Length == 0)
                                w.WriteLine($"else w.WriteAttributeString(null, \"type\", string.Empty, {Literal(c.XmlName)});");
                            else
                                w.WriteLine($"else w.WriteAttributeString(null, \"type\", {Literal(defaultDiscNs)}, {Literal(c.XmlName)});");
                        }
                    }

                    var core = CoreAssemblyCache.Get(coreAssembly);
                    if (nonNullTarget is INamedTypeSymbol qCase && core.IsQualifiedNameType(qCase))
                    {
                        w.WriteLine($"if (!{nonNullExpr}.IsEmpty) {{ int __qLeaf = {(usesQName ? "__qBaseSyn" : "0")}; __ValidateCoreQNameWrite({nonNullExpr}.Name, {nonNullExpr}.Namespace, Options.XmlEdition); __EnsureCoreQNamePrefix(w, {nonNullExpr}.Namespace, ref __qLeaf); w.WriteQualifiedName({nonNullExpr}.Name, {nonNullExpr}.Namespace); }}");
                    }
                    else if (IsByteArray(nonNullTarget))
                    {
                        w.WriteLine($"if ({nonNullExpr}.Length > 0) w.WriteBase64({nonNullExpr});");
                    }
                    else if (nonNullTarget is INamedTypeSymbol scalarCase && IsWriteSupportedScalarOrEnum(coreAssembly, scalarCase, extendedWriteScalars: true, contextType))
                    {
                        if (scalarCase.SpecialType == SpecialType.System_String)
                            w.WriteLine($"if ({nonNullExpr}.Length > 0) {{ global::CoreXml.Internal.FastWriteValidation.Validate({nonNullExpr}); w.WriteString({nonNullExpr}); }}");
                        else if (core.IsUriType(scalarCase))
                            w.WriteLine($"if ({nonNullExpr}.OriginalString.Length > 0) {{ global::CoreXml.Internal.FastWriteValidation.Validate({nonNullExpr}.OriginalString); w.WriteString({nonNullExpr}.OriginalString); }}");
                        else if (scalarCase.TypeKind == TypeKind.Enum)
                            w.WriteLine($"{{ string __ues = __FormatEnum_{FastMethodName(scalarCase)}({nonNullExpr}); if (__ues.Length > 0) w.WriteString(__ues); }}");
                        else if (core.IsXmlHexBinaryType(scalarCase))
                            w.WriteLine($"if (!{nonNullExpr}.Bytes.IsEmpty) w.WriteString(__FormatCore_HexBinary({nonNullExpr}));");
                        else if (core.IsMemoryByteType(scalarCase) || core.IsReadOnlyMemoryByteType(scalarCase))
                            w.WriteLine($"if (!{nonNullExpr}.IsEmpty) w.WriteString(__FormatCore_Base64Memory({nonNullExpr}));");
                        else if (core.IsArraySegmentByteType(scalarCase))
                            w.WriteLine($"if ({nonNullExpr}.Count > 0) w.WriteBase64({nonNullExpr}.Array!, {nonNullExpr}.Offset, {nonNullExpr}.Count);");
                        else if (core.IsCultureInfoType(scalarCase))
                            w.WriteLine($"if ({nonNullExpr}.Name.Length > 0) w.WriteString({nonNullExpr}.Name);");
                        else if (core.IsTimeZoneInfoType(scalarCase))
                            w.WriteLine($"if ({nonNullExpr}.Id.Length > 0) w.WriteString({nonNullExpr}.Id);");
                        else
                        {
                            w.WriteIndented("");
                            AppendCoreWriteTextFormatted(w, coreAssembly, scalarCase, nonNullExpr);
                            w.AppendLine();
                        }
                    }
                    else
                    {
                        INamedTypeSymbol child = NormalizeTupleNamedType((INamedTypeSymbol)nonNullTarget);
                        string childSimple = FastMethodName(child);
                        bool childIsStruct = child.TypeKind == TypeKind.Struct;
                        string childVar = nonNullExpr;
                        if (childIsStruct && (IsNullableValueType(c.CaseType) || HasNonReadOnlyStructGetter(coreAssembly, child)))
                        {
                            childVar = "__cucs" + ci.ToString(CultureInfo.InvariantCulture);
                            w.WriteLine($"var {childVar} = {nonNullExpr};");
                        }
                        string childArg = StructWriteParamMod(coreAssembly, child) + childVar;
                        bool childCyclic = coreCyclic.Contains(child);
                        bool childUsesQName = qNameWriteModels.Contains(child);
                        bool childBodyTracksCycle = GetTextMember(coreAssembly, child) is null && childCyclic && !childIsStruct &&
                            HasNonScalarWriteMembers(coreAssembly, module, child, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
                        bool trackCaseHere = !childBodyTracksCycle && (isCyclic || childCyclic) && !childIsStruct;
                        if (trackCaseHere)
                        {
                            w.WriteLine($"__PushCoreCycle(ref __activeCycles, {childVar});");
                            using (w.Try())
                            {
                                w.WriteLine($"__WriteCore_{childSimple}(w, {childArg}, __depth, ignoreNull, ignoreDefault{(childCyclic ? ", ref __activeCycles" : "")}{(childUsesQName ? ", " + (usesQName ? "__qBaseSyn" : "0") : "")});");
                            }
                            using (w.Finally())
                            {
                                w.WriteLine("__PopCoreCycle(__activeCycles);");
                            }
                        }
                        else
                        {
                            w.WriteLine($"__WriteCore_{childSimple}(w, {childArg}, __depth, ignoreNull, ignoreDefault{(childCyclic ? ", ref __activeCycles" : "")}{(childUsesQName ? ", " + (usesQName ? "__qBaseSyn" : "0") : "")});");
                        }
                    }
                    w.WriteLine("w.WriteEndElement();");
                    w.WriteLine("return;");
                }

                string uRecv = "o";
                if (plan.NeedsDefensiveCopy)
                {
                    w.WriteLine("var __uc = o;");
                    uRecv = "__uc";
                }

                if (!plan.ImplementsIUnion)
                {
                    if (plan.HasHasValue)
                    {
                        using (w.If($"!{uRecv}.HasValue"))
                        {
                            EmitCoreNilUnion();
                        }
                    }
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        string outType = c.TryGetOutTypeDisplay ?? FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                        using (w.If($"{uRecv}.TryGetValue(out {outType} {cVar})"))
                        {
                            EmitCoreUnionCaseBody(ci, c, cVar);
                        }
                    }
                    EmitCoreNilUnion();
                }
                else
                {
                    if (plan.HasPublicValueProperty)
                        w.WriteLine($"object? __uv = {uRecv}.Value;");
                    else if (isStruct && plan.NeedsDefensiveCopy)
                        w.WriteLine($"object? __uv = __ReadIUnionValueRef(ref {uRecv});");
                    else if (isStruct)
                        w.WriteLine($"object? __uv = __ReadIUnionValue(in {uRecv});");
                    else
                        w.WriteLine($"object? __uv = ((global::System.Runtime.CompilerServices.IUnion){uRecv}).Value;");

                    using (w.If("__uv is null"))
                    {
                        EmitCoreNilUnion();
                    }
                    w.WriteLine("global::System.Type __rt = __uv.GetType();");
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        string actualFull = FormatTypeNoTupleNames(UnwrapNullable(coreAssembly, c.NonNullCaseType));
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                        using (w.If($"__rt == typeof({actualFull})"))
                        {
                            w.WriteLine($"var {cVar} = ({actualFull})__uv;");
                            EmitCoreUnionCaseBody(ci, c, cVar);
                        }
                    }
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        UnionCaseSpec c = plan.Cases[ci];
                        ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                        if (actualCase.IsValueType || actualCase.IsSealed) continue;
                        string actualFull = FormatTypeNoTupleNames(actualCase);
                        string cVar = string.Create(CultureInfo.InvariantCulture, $"__ca{ci}");
                        using (w.If($"__uv is {actualFull} {cVar}"))
                        {
                            EmitCoreUnionCaseBody(ci, c, cVar);
                        }
                    }
                    w.WriteLine($"throw new global::System.NotSupportedException(\"Union '\" + typeof({full}) + \"' returned undeclared case type '\" + __rt + \"'.\");");
                }
            }
            using (w.Finally())
            {
                if (isCyclic && !isStruct)
                    w.WriteLine("__PopCoreCycle(__activeCycles);");
            }
        }
    }

    private static void EmitUnionPendingType(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> nullableStructColItems,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans)
    {
        string simple = FastMethodName(unionModel);
        bool isStruct = structModels.Contains(unionModel);
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);

        using (w.TypeDeclaration($"{(isStruct ? "private struct Pending" : "private sealed class Pending")}{simple}"))
        {
            w.WriteLine("public int Kind;");
            if (nullableStructColItems.Contains(unionModel))
                w.WriteLine("public bool __IsNull;");

            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                var c = plan.Cases[ci];
                string pType = PendingType(coreAssembly, module, c.CaseType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                bool isBuf = UsesPendingBuffer(coreAssembly, module, c.CaseType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, c.CaseType);
                bool isNestedModel = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && readSet.Contains(NormalizeTupleNamedType(rawNm));
                bool isNestedStruct = isNestedModel && structModels.Contains(NormalizeTupleNamedType((INamedTypeSymbol)unwrapped));
                bool isNestedClassPending = isNestedModel && !isNestedStruct;
                bool isCol = TryClassifyFastCollection(coreAssembly, module, c.CaseType, out _, out _);

                w.WriteIndented($"public {pType} C{ci}");
                if (!isStruct && !isBuf && !isNestedStruct)
                    w.Append($" = {((c.CaseType.IsReferenceType || isCol || isNestedClassPending) ? "null!" : "default")}");
                w.AppendLine(";");
                if (plan.Representation == 0 && c.IsNullable && (isBuf || isNestedStruct) && (c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType)))
                    w.WriteLine($"public bool C{ci}Null;");
            }

            if (hasBuffers.Contains(unionModel))
            {
                using (w.Method("public void Dispose()"))
                {
                    using (w.Switch("Kind"))
                    {
                        for (int ci = 0; ci < plan.Cases.Length; ci++)
                        {
                            var c = plan.Cases[ci];
                            if (!TypeNeedsPendingDispose(coreAssembly, module, c.CaseType, structModels, hasBuffers, readSet, canPendingBuffer))
                                continue;
                            w.WriteIndented($"case {ci + 1}: ");
                            EmitDisposePendingField(w, coreAssembly, module, c.CaseType, "C" + ci.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer);
                            w.AppendLine(" break;");
                        }
                    }
                }
            }
        }
    }

    private static void EmitDisposePendingField(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        string fieldExpr,
        HashSet<INamedTypeSymbol> readSet,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer)
    {
        var unwrapped = UnwrapNullable(coreAssembly, type);
        if (unwrapped is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && hasBuffers.Contains(NormalizeTupleNamedType(rawNested)))
        {
            var nested = NormalizeTupleNamedType(rawNested);
            w.Append($"{fieldExpr}{(structModels.Contains(nested) ? ".Dispose();" : "?.Dispose();")}");
            return;
        }
        if (UsesPendingBuffer(coreAssembly, module, type, structModels, canPendingBuffer))
        {
            var itemModel = TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet);
            if (itemModel is not null && hasBuffers.Contains(itemModel))
            {
                w.Append($"{{ var __ds = {fieldExpr}.MutableSpan; for (int __di = 0; __di < __ds.Length; __di++) __ds[__di].Dispose(); }} ");
            }
            w.Append($"{fieldExpr}.Dispose();");
            return;
        }
        if (TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet) is { } clsItem && hasBuffers.Contains(clsItem))
        {
            w.Append($"if ({fieldExpr} is not null) foreach (var __dx in {fieldExpr}) {(structModels.Contains(clsItem) ? "__dx.Dispose();" : "__dx?.Dispose();")}");
            return;
        }
        if (dictReadPlans.TryGet(type, out var dp) && dp is not null && dp.NeedsDispose)
        {
            w.Append($"if ({fieldExpr} is not null) __DisposeDict_{dp.Id}({fieldExpr});");
        }
    }

    private static void EmitUnionReadMethod(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        ArrayItemPlanTable arrayItemReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> activeUnionReadPlans,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canResolveTag,
        bool canCaseInsensitiveFastRead,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        string simple = FastMethodName(unionModel);
        string pending = "Pending" + simple;
        bool isStruct = structModels.Contains(unionModel);
        bool needsDispose = hasBuffers.Contains(unionModel);
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");

        if (plan.Representation == 1)
        {
            string discLocal = plan.DiscriminatorAttributeName ?? "type";
            byte[] discBytes = Encoding.UTF8.GetBytes(discLocal);
            w.WriteIndented($"private static readonly byte[] __UnionDiscLocal_{simple} = new byte[] {{ ");
            for (int bi = 0; bi < discBytes.Length; bi++)
            {
                if (bi > 0) w.Append(", ");
                w.Append(discBytes[bi]);
            }
            w.AppendLine(" };");
        }

        string sig = isStruct
            ? $"private static bool ReadUnion{simple}(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam}, out {pending} p)"
            : $"private static {pending}? ReadUnion{simple}(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam})";

        using (w.Method(sig))
        {
            if (isStruct)
                w.WriteLine("p = default;");
            else
                w.WriteLine($"var p = new {pending}();");

            void EmitBody()
            {
                w.WriteLine($"if (r.StructuralError) {failStmt}");

                if (plan.Representation == 0) // Tagged
                {
                    w.WriteLine($"if ((__pctx.UseXsiType && r.HasXsiTypeAttribute()) || (__pctx.CustomLocalUtf8 is not null && r.HasForbiddenNilDiscriminator(false, __pctx.CustomLocalUtf8, __pctx.CustomNs, false)) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null)) || r.IsSelfClosing) {failStmt}");
                    using (w.While("true"))
                    {
                        w.WriteLine($"if (!r.NextTag(out var __tag)) {{ if (__tag.Length == 0 || r.StructuralError) {failStmt} break; }}");
                        w.WriteLine($"if (p.Kind != 0) {failStmt}");
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag(__tag, out var __local, out var __ns)) {failStmt}");
                        string tagVar = canResolveTag ? "__local" : "__tag";
                        string nsVar = canResolveTag ? "__ns" : "r.NamespaceUri";
                        string pfxGuard = canResolveTag ? "" : " && !r.HasNamespacePrefix";

                        for (int ci = 0; ci < plan.Cases.Length; ci++)
                        {
                            var c = plan.Cases[ci];
                            string tagCheck = canCaseInsensitiveFastRead
                                ? "(__ignoreCase ? " + TagEqualsIgnoreCaseExpr(tagVar, c.XmlName, supportsUtf8Literals) + " : " + TagEqualsExpr(tagVar, c.XmlName, supportsUtf8Literals) + ")"
                                : TagEqualsExpr(tagVar, c.XmlName, supportsUtf8Literals);
                            string nsCheck = c.XmlNamespace.Length == 0
                                ? nsVar + " == null"
                                : "string.Equals(" + nsVar + ", " + Literal(c.XmlNamespace) + ", global::System.StringComparison.Ordinal)";
                            string cField = "p.C" + ci.ToString(CultureInfo.InvariantCulture);
                            bool isBuf = UsesPendingBuffer(coreAssembly, module, c.CaseType, structModels, canPendingBuffer);
                            var unwrapped = UnwrapNullable(coreAssembly, c.CaseType);
                            bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                            string? nullFlag = c.IsNullable && (isBuf || isNestedStruct) && (c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType)) ? cField + "Null" : null;

                            using (ci == 0 ? w.If($"{tagCheck} && {nsCheck}{pfxGuard}") : w.ElseIf($"{tagCheck} && {nsCheck}{pfxGuard}"))
                            {
                                // Set Kind BEFORE reading so Dispose() cleans up partial inner buffer on failure!
                                w.WriteLine($"p.Kind = {ci + 1};");
                                EmitReadTypedValueElement(
                                    w, coreAssembly, module, c.CaseType, allowNil: c.IsNullable, cField, nullFlag,
                                    readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                    supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                                    emitReqCtor, contextPreserveInitOnly, contextType, failStmt, string.Create(CultureInfo.InvariantCulture, $"ut{ci}"));
                            }
                        }
                        w.WriteLine($"else {failStmt}");
                    }
                    w.WriteLine($"if (r.StructuralError || p.Kind == 0) {failStmt}");
                    w.WriteLine(isStruct ? "return true;" : "return p;");
                }
                else // DiscriminatorAttribute (1)
                {
                    if (plan.DiscriminatorAttributeName is not null)
                    {
                        string discNs = plan.DiscriminatorNamespace ?? "";
                        w.WriteLine("const bool __uUseXsi = false;");
                        w.WriteLine($"string __uDiscNs = {Literal(discNs)};");
                    }
                    else
                    {
                        string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                        w.WriteLine("bool __uUseXsi = __pctx.UseXsiType;");
                        w.WriteLine($"string __uDiscNs = __uUseXsi ? \"http://www.w3.org/2001/XMLSchema-instance\" : {Literal(defaultDiscNs)};");
                    }
                    w.WriteLine($"if (!r.TryReadUnionDiscriminatorAttribute(__uUseXsi, __UnionDiscLocal_{simple}, __uDiscNs, out string? __tok) || __tok is null) {failStmt}");
                    w.WriteLine($"if (!__uUseXsi && __pctx.UseXsiType && r.HasXsiTypeAttribute()) {failStmt}");
                    w.WriteLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        var c = plan.Cases[ci];
                        string cField = "p.C" + ci.ToString(CultureInfo.InvariantCulture);
                        using (ci == 0 ? w.If($"string.Equals(__tok, {Literal(c.XmlName)}, __cmp)") : w.ElseIf($"string.Equals(__tok, {Literal(c.XmlName)}, __cmp)"))
                        {
                            w.WriteLine($"p.Kind = {ci + 1};");

                            ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                            string allowCustomLocal = "__uUseXsi ? global::System.ReadOnlySpan<byte>.Empty : (global::System.ReadOnlySpan<byte>)__UnionDiscLocal_" + simple;
                            string allowCustomNs = "__uUseXsi ? null : __uDiscNs";

                            if (IsByteArray(actualCase))
                            {
                                w.WriteLine($"if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                w.WriteLine($"if (r.IsSelfClosing) {cField} = global::System.Array.Empty<byte>();");
                                w.WriteLine($"else {{ if (!r.TryReadBase64(out var __ub)) {failStmt} {cField} = __ub; }}");
                            }
                            else if (actualCase is INamedTypeSymbol scalarCase && IsReadSupportedScalarOrEnum(coreAssembly, scalarCase, contextType))
                            {
                                w.WriteLine($"if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                string? emptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, actualCase, contextType);
                                if (emptyExpr is not null)
                                {
                                    w.WriteLine($"if (r.IsSelfClosing) {cField} = {emptyExpr};");
                                    using (w.Else())
                                    {
                                        EmitDiscScalarRead();
                                    }
                                }
                                else
                                {
                                    w.WriteLine($"if (r.IsSelfClosing) {failStmt}");
                                    EmitDiscScalarRead();
                                }

                                void EmitDiscScalarRead()
                                {
                                    if (scalarCase.TypeKind == TypeKind.Enum)
                                    {
                                        w.WriteLine("var __ut = r.ReadText();");
                                        w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(scalarCase)}(__ut, out var __ue)) {failStmt}");
                                        w.WriteLine($"{cField} = __ue;");
                                    }
                                    else if (CoreAssemblyCache.Get(coreAssembly).IsUriType(scalarCase))
                                    {
                                        w.WriteLine("var __ut = r.ReadText();");
                                        w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__ut, out var __uu)) {failStmt}");
                                        w.WriteLine($"{cField} = __uu;");
                                    }
                                    else if (canFastScalars && TryGetFastScalarReaderMethod(coreAssembly, c.CaseType) is { } fastRead)
                                    {
                                        w.WriteLine($"if (!r.{fastRead}(out var __us)) {failStmt}");
                                        w.WriteLine($"{cField} = __us;");
                                    }
                                    else
                                    {
                                        w.WriteLine("var __ut = r.ReadText();");
                                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                                        w.WriteLine($"{cField} = {EmitScalarParse(coreAssembly, c.CaseType, "__ut")};");
                                    }
                                }
                            }
                            else
                            {
                                // Concrete model direct body in DiscriminatorAttribute mode!
                                INamedTypeSymbol child = NormalizeTupleNamedType((INamedTypeSymbol)actualCase);
                                string childSimple = FastMethodName(child);
                                bool childStructPending = structModels.Contains(child);
                                var attrs = GetFastAttributeMembers(coreAssembly, module, child, contextPreserveInitOnly, contextPropertyNamingPolicy);
                                var textMember = GetFastTextMember(coreAssembly, module, child, contextPreserveInitOnly, contextPropertyNamingPolicy);
                                int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, child);
                                bool hasXmlLang = Array.Exists(attrs, static a => a.IsXmlLanguage);

                                if (attrs.Length == 0)
                                {
                                    if (modelUnmapped == 1)
                                        w.WriteLine($"if (r.HasOtherAttributes(false, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                    else if (modelUnmapped is null)
                                        w.WriteLine($"if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                }
                                else
                                {
                                    if (modelUnmapped == 1)
                                        w.WriteLine($"if (r.HasUnmappedAttributes(__PolyAttrNames_{childSimple}, __ignoreCase, {(hasXmlLang ? "true" : "false")}, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                    else if (modelUnmapped is null)
                                        w.WriteLine($"if (__disallowOpt && r.HasUnmappedAttributes(__PolyAttrNames_{childSimple}, __ignoreCase, {(hasXmlLang ? "true" : "false")}, __uUseXsi, {allowCustomLocal}, {allowCustomNs})) {failStmt}");
                                }

                                if (attrs.Length == 0 && textMember is null)
                                {
                                    if (!HasEffectiveRequiredMember(coreAssembly, module, child, contextPreserveInitOnly))
                                    {
                                        using (w.If("r.IsSelfClosing"))
                                        {
                                            if (HasRequiredCtorParameter(coreAssembly, module, child, contextPreserveInitOnly))
                                                w.WriteLine($"if (__respectReqCtor) {failStmt}");
                                            if (!childStructPending)
                                                w.WriteLine($"{cField} = new Pending{childSimple}();");
                                            w.WriteLine(isStruct ? "return true;" : "return p;");
                                        }
                                    }
                                    else
                                    {
                                        w.WriteLine($"if (r.IsSelfClosing) {failStmt}");
                                    }
                                }
                                else if (textMember is not null)
                                {
                                    w.WriteLine($"if (r.IsSelfClosing) {failStmt}");
                                }

                                if (childStructPending)
                                {
                                    w.WriteLine($"if (!Read{childSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true, out {cField})) {failStmt}");
                                }
                                else
                                {
                                    w.WriteLine($"var __cm = Read{childSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                                    w.WriteLine($"if (__cm is null) {failStmt}");
                                    w.WriteLine($"{cField} = __cm;");
                                }
                            }
                        }
                    }
                    w.WriteLine($"else {failStmt}");
                    w.WriteLine(isStruct ? "return true;" : "return p;");
                }
            }

            if (needsDispose)
            {
                using (w.Try())
                {
                    EmitBody();
                }
                using (w.Catch())
                {
                    w.WriteLine("p.Dispose(); throw;");
                }
                w.WriteLine("__fail: p.Dispose();");
                w.WriteLine(isStruct ? "p = default; return false;" : "return null;");
            }
            else
            {
                EmitBody();
            }
        }
    }

    private static void EmitUnionMaterializeMethod(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        HashSet<INamedTypeSymbol> defaultValModels,
        DictReadPlanTable dictReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> activeUnionReadPlans,
        bool canPendingBuffer,
        INamedTypeSymbol? contextType)
    {
        string full = FormatTypeNoTupleNames(unionModel);
        string simple = FastMethodName(unionModel);
        bool isStructPending = structModels.Contains(unionModel);
        bool needsXml = leafConvModels.Contains(unionModel);
        bool needsInstance = needsXml || defaultValModels.Contains(unionModel);

        using (w.Method($"{(needsInstance ? "private " : "private static ")}{full} MaterializeUnion{simple}({(isStructPending ? "in Pending" : "Pending")}{simple} p{(needsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "")})"))
        {
            using (w.Switch("p.Kind"))
            {
                // Nil sentinel for non-nullable struct unions!
                if (unionModel.TypeKind == TypeKind.Struct)
                {
                    w.WriteIndented("case -1: return ");
                    if (plan.FirstNullableCase is { } fn)
                        w.Append($"new {full}(({FormatTypeNoTupleNames(fn.CaseType, includeNullable: true)}){(IsNullableValueType(fn.CaseType) ? "null" : "null!")})");
                    else
                        w.Append($"default({full})");
                    w.AppendLine(";");
                }

                for (int ci = 0; ci < plan.Cases.Length; ci++)
                {
                    var c = plan.Cases[ci];
                    string cField = "p.C" + ci.ToString(CultureInfo.InvariantCulture);
                    bool isBuf = UsesPendingBuffer(coreAssembly, module, c.CaseType, structModels, canPendingBuffer);
                    var unwrapped = UnwrapNullable(coreAssembly, c.CaseType);
                    bool isNestedStruct = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm));
                    string? nullFlag = plan.Representation == 0 && c.IsNullable && (isBuf || isNestedStruct) && (c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType)) ? cField + "Null" : null;
                    string caseTypeFull = FormatTypeNoTupleNames(c.CaseType, includeNullable: true);

                    using (w.Case((ci + 1).ToString(CultureInfo.InvariantCulture)))
                    {
                        using (w.Block())
                        {
                            w.WriteLine($"{caseTypeFull} __cv;");
                            EmitMaterializeTypedValueAssign(
                                w, coreAssembly, module, c.CaseType, cField, nullFlag, "__cv = ", ";",
                                readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                                canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"um{ci}"));
                            w.WriteLine($"return new {full}(__cv);");
                        }
                    }
                }
                w.WriteLine("default: throw new global::System.InvalidOperationException(\"Invalid union pending state.\");");
            }
        }
    }

    private static void EmitUnionCoreReadMethod(
        SourceWriter w,
        INamedTypeSymbol unionModel,
        UnionPlanSpec plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> readSet,
        DictCoreReadPlanTable dictCoreReadPlans,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans,
        Dictionary<INamedTypeSymbol, UnionPlanSpec> coreUnionPlans,
        bool emitReqCtor,
        INamedTypeSymbol? contextType)
    {
        string full = FormatTypeNoTupleNames(unionModel);
        string simple = FastMethodName(unionModel);
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";

        // Nil helper for non-nullable struct unions!
        if (unionModel.TypeKind == TypeKind.Struct)
        {
            using (w.Method($"private {full} __ReadCoreNilUnion_{simple}(global::CoreXml.CoreXmlReader r, bool __disallowOpt)"))
            {
                w.WriteLine("__ValidateCoreNilDiscriminator(r, false);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                if (plan.FirstNullableCase is { } fn)
                    w.WriteLine($"return new {full}(({FormatTypeNoTupleNames(fn.CaseType, includeNullable: true)}){(IsNullableValueType(fn.CaseType) ? "null" : "null!")});");
                else
                    w.WriteLine($"return default({full});");
            }
        }

        using (w.Method($"private {full} __ReadCoreUnion_{simple}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam})"))
        {
            w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");

            if (plan.Representation == 0) // Tagged
            {
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine($"if (r.IsEmptyElement) {{ r.Read(); global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union element '{EscapeForDoubleQuotedString(plan.RootName)}' is missing a case child element.\"); }}");
                w.WriteLine("r.ReadStartElement();");
                w.WriteLine("bool __matched = false;");
                w.WriteLine($"{full} __res = default!;");
                w.WriteLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
                using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                {
                    w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    w.WriteLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace or global::CoreXml.CoreXmlNodeType.Comment or global::CoreXml.CoreXmlNodeType.ProcessingInstruction) { if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\"); continue; }");
                    w.WriteLine($"if (r.NodeType != global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected content inside tagged union '{EscapeForDoubleQuotedString(plan.RootName)}'.\");");
                    w.WriteLine($"if (__matched) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Tagged union '{EscapeForDoubleQuotedString(plan.RootName)}' must contain exactly one case child element.\");");

                    for (int ci = 0; ci < plan.Cases.Length; ci++)
                    {
                        var c = plan.Cases[ci];
                        string caseTypeFull = FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                        string cond = $"string.Equals(r.LocalName, {Literal(c.XmlName)}, __cmp) && string.Equals(r.NamespaceURI, {Literal(c.XmlNamespace)}, global::System.StringComparison.Ordinal)";
                        using (ci == 0 ? w.If(cond) : w.ElseIf(cond))
                        {
                            w.WriteLine($"{caseTypeFull} __cv = default!;");
                            EmitCoreReadTypedValueIntoVar(
                                w, coreAssembly, module, c.CaseType, allowNil: c.IsNullable, "__cv",
                                "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                                emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"uct{ci}"));
                            w.WriteLine($"__res = new {full}(__cv);");
                            w.WriteLine("__matched = true;");
                        }
                    }
                    w.WriteLine($"else global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown union case element '{{\" + r.NamespaceURI + \"}}\" + r.LocalName + \"' for '\" + typeof({full}) + \"'.\");");
                }
                w.WriteLine($"if (!__matched) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union element '{EscapeForDoubleQuotedString(plan.RootName)}' is missing a case child element.\");");
                w.WriteLine("r.ReadEndElement();");
                w.WriteLine("return __res;");
            }
            else // DiscriminatorAttribute (1)
            {
                if (plan.DiscriminatorAttributeName is not null)
                {
                    string discNs = plan.DiscriminatorNamespace ?? "";
                    w.WriteLine($"string __discLocal = {Literal(plan.DiscriminatorAttributeName)}; string __discNs = {Literal(discNs)};");
                }
                else
                {
                    string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                    w.WriteLine($"string __discLocal = \"type\"; string __discNs = Options.UseXsiTypeDiscriminator ? \"http://www.w3.org/2001/XMLSchema-instance\" : {Literal(defaultDiscNs)};");
                }
                w.WriteLine("string? __tok = __discNs.Length > 0 ? r.GetAttribute(__discLocal, __discNs) : r.GetAttribute(__discLocal);");
                w.WriteLine($"if (string.IsNullOrEmpty(__tok)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union '\" + typeof({full}) + \"' requires discriminator attribute '\" + __discLocal + \"'.\");");
                w.WriteLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");

                for (int ci = 0; ci < plan.Cases.Length; ci++)
                {
                    var c = plan.Cases[ci];
                    ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                    string cond = $"string.Equals(__tok, {Literal(c.XmlName)}, __cmp)";
                    using (ci == 0 ? w.If(cond) : w.ElseIf(cond))
                    {
                        if (IsByteArray(actualCase))
                        {
                            w.WriteLine("__ValidateCoreUnionDiscAttrs(r, __disallowOpt, __discLocal, __discNs);");
                            w.WriteLine($"return new {full}(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r));");
                        }
                        else if (actualCase is INamedTypeSymbol scalarCase && IsReadSupportedScalarOrEnum(coreAssembly, scalarCase, contextType))
                        {
                            w.WriteLine("__ValidateCoreUnionDiscAttrs(r, __disallowOpt, __discLocal, __discNs);");
                            if (scalarCase.SpecialType == SpecialType.System_String)
                                w.WriteLine($"return new {full}(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r));");
                            else
                            {
                                w.WriteIndented($"return new {full}(");
                                AppendCoreReadDirectScalarExpr(w, coreAssembly, scalarCase, readerVar: "r");
                                w.AppendLine(");");
                            }
                        }
                        else
                        {
                            INamedTypeSymbol child = NormalizeTupleNamedType((INamedTypeSymbol)actualCase);
                            w.WriteLine($"return new {full}(__ReadCore_{FastMethodName(child)}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true, __discLocal, __discNs));");
                        }
                    }
                }
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown union discriminator '\" + __tok + \"' for '\" + typeof({full}) + \"'.\");");
                w.WriteLine("return default!;");
            }
        }
    }
}
