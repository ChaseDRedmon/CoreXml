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
        StringBuilder b,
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
        string indent,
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
                b.Append(indent).Append("if (Options.WriteIndented) AppendLayout(ref sb, ").Append(depthExpr).AppendLine(");");
        }

        void EmitMarkWrote()
        {
            if (itemWroteStmt is not null)
                b.Append(indent).AppendLine(itemWroteStmt);
        }

        void EmitNilSelfClose(string ind)
        {
            if (useScoped)
            {
                b.Append(ind).Append("__WriteNilScoped(ref sb, ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                    .Append(", ").Append(elemNsOrNullArg).Append(", ").Append(parentNsExpr).AppendLine(", in __qScope);");
            }
            else if (nsAlwaysFalse)
            {
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(NilElementText(elemName), supportsUtf8Literals)).AppendLine(");");
            }
            else if (nsAlwaysTrue)
            {
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(NilElementText(elemName, elemNs), supportsUtf8Literals)).AppendLine(");");
            }
            else
            {
                b.Append(ind).Append("if (").Append(nsCondExpr).Append(") sb.Write(").Append(Utf8BytesExpr(NilElementText(elemName, elemNs), supportsUtf8Literals))
                    .Append("); else sb.Write(").Append(Utf8BytesExpr(NilElementText(elemName), supportsUtf8Literals)).AppendLine(");");
            }
        }

        void EmitDynOpen(string ind, bool recordTe, out bool usesDynPfx)
        {
            usesDynPfx = useScoped && elemNs.Length != 0;
            if (usesDynPfx)
            {
                b.Append(ind).Append("string? ").Append(dpVar).Append(" = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(").Append(Literal(elemNs)).AppendLine(") : null;");
                b.Append(ind).Append("if (").Append(dpVar).Append(" is not null) { sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName, supportsUtf8Literals)).AppendLine("); }");
                b.Append(ind).Append("else { sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).Append("); ");
                if (nsAlwaysTrue)
                    b.Append("sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).Append(");");
                else if (!nsAlwaysFalse)
                    b.Append("if (").Append(nsCondExpr).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).Append(");");
                b.AppendLine(" }");
            }
            else if (nsAlwaysFalse)
            {
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).AppendLine(");");
            }
            else if (nsAlwaysTrue)
            {
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + elemName + nsAttrText, supportsUtf8Literals)).AppendLine(");");
            }
            else
            {
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).Append("); if (").Append(nsCondExpr).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).AppendLine(");");
            }
            if (recordTe)
                b.Append(ind).Append("int ").Append(teVar).AppendLine(" = sb.Length;");
            b.Append(ind).AppendLine("sb.WriteByte((byte)'>');");
        }

        void EmitDynClose(string ind, bool usesDynPfx)
        {
            if (usesDynPfx)
                EmitScopedCloseTag(b, elemName, supportsUtf8Literals, dpVar, ind);
            else
                b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine(");");
        }

        // 0. Nested ArrayItemLevelPlan (jagged collection)
        if (nestedArrayLevel is not null)
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            if (colNullable)
            {
                b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                EmitNilSelfClose(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                EmitNestedArrayLevelWriteBody(indent + "    ", IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitNestedArrayLevelWriteBody(indent, vVar);
            }
            EmitMarkWrote();
            return;

            void EmitNestedArrayLevelWriteBody(string ind, string colExpr)
            {
                if (nestedArrayLevel.ColKind == FastCollectionKind.ImmutableArray)
                    b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                EmitDynOpen(ind, recordTe: true, out bool dynPfx);
                string parentNonNullExpr = parentNsAlwaysNull
                    ? "string.Empty"
                    : (parentNsExpr.StartsWith('"') ? parentNsExpr : "(" + parentNsExpr + " ?? string.Empty)");
                string nestedArrParentNsArg = dynPfx
                    ? "(" + dpVar + " is not null ? " + parentNonNullExpr + " : " + Literal(elemNs) + ")"
                    : Literal(elemNs);
                b.Append(ind).Append("__WriteArrLevel_").Append(nestedArrayLevel.Id).Append("(ref sb, ").Append(colExpr).Append(", ").Append(nestedArrParentNsArg);
                if (nestedArrayLevel.HasDepth) b.Append(", ").Append(depthExpr);
                b.Append(", ignoreNull, ignoreDefault");
                if (nestedArrayLevel.InQNameScope) b.Append(", ref __qScope");
                b.AppendLine(");");
                if (useScoped && nestedArrayLevel.InQNameScope)
                    b.Append(ind).AppendLine("if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                {
                    b.Append(ind).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { if (Options.WriteIndented) AppendLayout(ref sb, ").Append(depthExpr).Append("); ");
                    if (dynPfx)
                        b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    else
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine(" }");
                }
                else
                {
                    b.Append(ind).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { ");
                    if (dynPfx)
                        b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    else
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine(" }");
                }
                b.Append(ind).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            }
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, valueType);
        bool canBeNull = valueType.IsReferenceType || IsNullableValueType(valueType);
        var core = CoreAssemblyCache.Get(coreAssembly);

        // 1. QName / ExpandedName
        if (t is INamedTypeSymbol qNameScalar && core.IsQualifiedNameType(qNameScalar))
        {
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
            EmitNilSelfClose(indent + "    ");
            b.Append(indent).AppendLine("} else {");
            if (useScoped && elemNs.Length != 0)
                b.Append(indent).Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(elemNs)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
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
                b.Append(indent).Append("    __WriteQNameElemInScope(ref sb, ").Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", ").Append(vVar).Append(".Name, ").Append(vVar).Append(".Namespace, ")
                    .Append(vVar).Append(".IsEmpty, ").Append(Literal(elemNs)).AppendLine(", in __qScope);");
            }
            else
            {
                string wm = core.IsXmlQualifiedNameType(qNameScalar) ? "WriteQualifiedNameElement" : "WriteExpandedNameElement";
                b.Append(indent).Append("    sb.").Append(wm).Append('(').Append(openPrefixExpr).Append(", ").Append(nsDeclExpr).Append(", ")
                    .Append(closeTagExpr).Append(", ").Append(emptyTagExpr).Append(", ").Append(vVar).Append(", ").Append(Literal(elemNs)).AppendLine(", null, Options.XmlEdition);");
            }
            b.Append(indent).AppendLine("}");
            EmitMarkWrote();
            return;
        }

        // 2. byte[]
        if (IsByteArray(t))
        {
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
            EmitNilSelfClose(indent + "    ");
            b.Append(indent).AppendLine("} else {");
            EmitDynOpen(indent + "    ", recordTe: true, out bool dynPfx);
            b.Append(indent).Append("    if (").Append(vVar).Append(".Length > 0) { sb.WriteBase64((global::System.ReadOnlySpan<byte>)").Append(vVar).Append("); ");
            if (dynPfx)
                b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
            else
                b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine(" }");
            b.Append(indent).Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            b.Append(indent).AppendLine("}");
            EmitMarkWrote();
            return;
        }

        // 3. Scalars & Enums
        if (t is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            bool selfClosingEmpty = IsSelfClosingEmptyScalar(coreAssembly, namedScalar, contextType);
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            if (canBeNull)
            {
                string unwrappedVar = IsNullableValueType(valueType) ? vVar + ".Value" : vVar;
                b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                EmitNilSelfClose(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                EmitScalarBody(indent + "    ", unwrappedVar, vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitScalarBody(indent, vVar, vVar);
            }
            EmitMarkWrote();
            return;

            void EmitScalarBody(string ind, string unwrappedExpr, string rawVarExpr)
            {
                EmitDynOpen(ind, recordTe: selfClosingEmpty, out bool dynPfx);
                if (selfClosingEmpty)
                {
                    if (dynPfx)
                    {
                        EmitWriteSelfClosingScalarBodyScoped(b, coreAssembly, namedScalar, unwrappedExpr, elemName, teVar, dpVar, supportsUtf8Literals, ind);
                        b.AppendLine();
                    }
                    else
                    {
                        EmitWriteSelfClosingScalarBody(b, coreAssembly, namedScalar, unwrappedExpr, elemName, teVar, supportsUtf8Literals, ind);
                        b.AppendLine();
                    }
                }
                else
                {
                    b.Append(ind);
                    EmitWriteScalarValue(b, coreAssembly, valueType, rawVarExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    b.AppendLine();
                    EmitDynClose(ind, dynPfx);
                }
            }
        }

        // 4. Dictionary
        if (dictWritePlans.TryGet(valueType, callerInQNameScope, out var dictPlan) && dictPlan is not null)
        {
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
            EmitNilSelfClose(indent + "    ");
            b.Append(indent).AppendLine("} else {");
            if (useScoped && elemNs.Length != 0)
                b.Append(indent).Append("    if (__qScope.HasSyntheticBindings && __qScope.TryLookupNonEmpty(").Append(Literal(elemNs)).AppendLine(") is not null) { __qScope.DeclinedCollision = true; return; }");
            string hstVar = "__qhD" + uniqueSuffix;
            if (useScoped) b.Append(indent).Append("    int ").Append(hstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
            EmitDynOpen(indent + "    ", recordTe: true, out bool dynPfx);
            bool dictHasDepth = supportIndentation || dictPlan.HasCyclicValue;
            b.Append(indent).Append("    __WriteDict_").Append(dictPlan.Id).Append("(ref sb, ").Append(vVar)
                .Append(dictHasDepth ? ", " + depthExpr : "")
                .Append(elemNs.Length != 0 ? ", true" : ", false")
                .Append(", ignoreNull, ignoreDefault")
                .Append(dictPlan.InQNameScope ? ", ref __qScope" : "").AppendLine(");");
            if (useScoped) b.Append(indent).Append("    __qScope.HistoryCount = ").Append(hstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
            if (supportIndentation)
            {
                b.Append(indent).Append("    if (sb.Length > ").Append(teVar).Append(" + 1) { if (Options.WriteIndented) AppendLayout(ref sb, ").Append(depthExpr).Append("); sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine("); }");
            }
            else
            {
                b.Append(indent).Append("    if (sb.Length > ").Append(teVar).Append(" + 1) sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).AppendLine(");");
            }
            b.Append(indent).Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            b.Append(indent).AppendLine("}");
            EmitMarkWrote();
            return;
        }

        // 5. Ordinary Collection (e.g. choice branch or union Tagged case of List<T> / T[])
        if (TryClassifyFastCollection(coreAssembly, module, valueType, out var colKind, out var colItemType))
        {
            bool colCanBeNull = valueType.IsReferenceType || IsNullableValueType(valueType);
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            if (colCanBeNull)
            {
                b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                EmitNilSelfClose(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                EmitInnerCollectionWrite(indent + "    ", IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitInnerCollectionWrite(indent, vVar);
            }
            EmitMarkWrote();
            return;

            void EmitInnerCollectionWrite(string ind, string colExpr)
            {
                if (colKind == FastCollectionKind.ImmutableArray)
                    b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                string hstVar = "__qhC" + uniqueSuffix;
                if (useScoped) b.Append(ind).Append("int ").Append(hstVar).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                EmitDynOpen(ind, recordTe: true, out bool dynPfx);
                string childColParentNsExpr = dynPfx
                    ? "(" + dpVar + " is not null ? " + parentNsExpr + " : " + elemNsOrNullArg + ")"
                    : elemNsOrNullArg;
                string iwVar = "__iwC" + uniqueSuffix;
                if (supportIndentation) b.Append(ind).Append("bool ").Append(iwVar).AppendLine(" = false;");
                string itVar = "__itC" + uniqueSuffix;
                b.Append(ind).Append("foreach (var ").Append(itVar).Append(" in ").Append(colExpr).AppendLine(") {");
                EmitWriteTypedValueElement(
                    b, coreAssembly, module, colItemType, itVar, "Item", "", childColParentNsExpr,
                    "(" + depthExpr + " + 1)", supportIndentation, supportsUtf8Literals, callerInQNameScope,
                    hasPolyOrUnionScope, writeSet, nsModels, qNameScopeModels, dictWritePlans,
                    activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                    contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                    uniqueSuffix + "i", ind + "    ", nestedArrayLevel: null,
                    itemWroteStmt: supportIndentation ? iwVar + " = true;" : null);
                b.Append(ind).AppendLine("}");
                if (useScoped) b.Append(ind).Append("__qScope.HistoryCount = ").Append(hstVar).AppendLine("; if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                {
                    b.Append(ind).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { if (Options.WriteIndented && ").Append(iwVar).Append(") AppendLayout(ref sb, ").Append(depthExpr).Append("); ");
                    if (dynPfx)
                        b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    else
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine(" }");
                }
                else
                {
                    b.Append(ind).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { ");
                    if (dynPfx)
                        b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    else
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine(" }");
                }
                b.Append(ind).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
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

            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            EmitIndentBeforeOpen();
            if (isUnion)
            {
                if (canBeNull)
                {
                    b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                    EmitNilSelfClose(indent + "    ");
                    b.Append(indent).AppendLine("} else {");
                    EmitUnionCall(indent + "    ", isNullableStruct ? vVar + ".Value" : vVar);
                    b.Append(indent).AppendLine("}");
                }
                else
                {
                    EmitUnionCall(indent, vVar);
                }
                EmitMarkWrote();
                return;

                void EmitUnionCall(string ind, string uExpr)
                {
                    string uArg = uExpr;
                    if (isStruct)
                    {
                        if (isNullableStruct)
                        {
                            b.Append(ind).Append("var ").Append(vVar).Append("u = ").Append(uExpr).AppendLine(";");
                            uArg = "in " + vVar + "u";
                        }
                        else
                        {
                            uArg = "in " + uExpr;
                        }
                    }
                    if (!callerInQNameScope)
                        b.Append(ind).Append("var ").Append(scopeArg).AppendLine(" = new __QNameScope(Options.XmlEdition);");
                    b.Append(ind).Append("__WriteUnion_").Append(modelSimple).Append("(ref sb, ").Append(uArg)
                        .Append(", ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                        .Append(", ").Append(elemNsOrNullArg).Append(", ").Append(parentNsExpr)
                        .Append(", false, ").Append(depthExpr).Append(", ignoreNull, ignoreDefault, ref ").Append(scopeArg).AppendLine(");");
                    if (callerInQNameScope)
                        b.Append(ind).Append("if (").Append(scopeArg).AppendLine(".DeclinedCollision) return;");
                }
            }

            if (isPoly)
            {
                b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                EmitNilSelfClose(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                if (!callerInQNameScope)
                    b.Append(indent).Append("    var ").Append(scopeArg).AppendLine(" = new __QNameScope(Options.XmlEdition);");
                b.Append(indent).Append("    __WritePoly_").Append(modelSimple).Append("(ref sb, ").Append(vVar)
                    .Append(", ").Append(Utf8BytesExpr(elemName, supportsUtf8Literals))
                    .Append(", ").Append(elemNsOrNullArg).Append(", ").Append(parentNsExpr)
                    .Append(", false, ").Append(depthExpr).Append(", ignoreNull, ignoreDefault, ref ").Append(scopeArg).AppendLine(");");
                if (callerInQNameScope)
                    b.Append(indent).Append("    if (").Append(scopeArg).AppendLine(".DeclinedCollision) return;");
                b.Append(indent).AppendLine("}");
                EmitMarkWrote();
                return;
            }

            // Concrete non-poly, non-union model
            if (canBeNull)
            {
                b.Append(indent).Append("if (").Append(vVar).AppendLine(" is null) {");
                EmitNilSelfClose(indent + "    ");
                b.Append(indent).AppendLine("} else {");
                EmitConcreteModelCall(indent + "    ", isNullableStruct ? vVar + ".Value" : vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitConcreteModelCall(indent, vVar);
            }
            EmitMarkWrote();
            return;

            void EmitConcreteModelCall(string ind, string mExpr)
            {
                string mVar = mExpr;
                if (isStruct && (isNullableStruct || HasNonReadOnlyStructGetter(coreAssembly, model)))
                {
                    mVar = vVar + "s";
                    b.Append(ind).Append("var ").Append(mVar).Append(" = ").Append(mExpr).AppendLine(";");
                }
                string mArg = StructWriteParamMod(coreAssembly, model) + mVar;
                EmitIdentityGuard(b, mVar, model, "__id" + uniqueSuffix);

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
                        b.Append(ind).Append("int __qSav").Append(uniqueSuffix).AppendLine(" = __qScope.Count;");
                        if (hasPolyOrUnionScope) b.Append(ind).Append("int __qHst").Append(uniqueSuffix).AppendLine(" = __qScope.HistoryCount; __qScope.HistoryCount++;");
                    }
                    else
                    {
                        b.Append(ind).Append("var ").Append(scopeArg).AppendLine(" = new __QNameScope(Options.XmlEdition);");
                    }
                    if (mHasQNameAttrs || mHasQNameText)
                        b.Append(ind).Append("int __qSyn").Append(uniqueSuffix).AppendLine(" = 0;");
                }

                if (dynPfx)
                {
                    b.Append(ind).Append("string? ").Append(dpVar).Append(" = __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(").Append(Literal(elemNs)).AppendLine(") : null;");
                    b.Append(ind).Append("if (").Append(dpVar).Append(" is not null) { sb.WriteByte((byte)'<'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName, supportsUtf8Literals)).AppendLine("); }");
                    b.Append(ind).Append("else sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).AppendLine(");");
                }
                else
                {
                    b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("<" + elemName, supportsUtf8Literals)).AppendLine(");");
                }

                if (HasAttributeProperties(coreAssembly, model))
                {
                    if (mHasQNameAttrs)
                        b.Append(ind).Append("AppendAttributes").Append(modelSimple).Append("(ref sb, ").Append(mArg).Append(", ").Append(Literal(elemNs)).Append(", ignoreDefault, ref ").Append(scopeArg).Append(", ref __qSyn").Append(uniqueSuffix).AppendLine(");");
                    else
                        b.Append(ind).Append("AppendAttributes").Append(modelSimple).Append("(ref sb, ").Append(mArg).AppendLine(", ignoreDefault);");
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
                    b.Append(ind).Append("Serialize").Append(modelSimple).Append("(ref sb, ").Append(mArg).Append(", ").Append(nsSpanExpr).Append(", ").Append(Literal(elemNs)).Append(", ref ").Append(scopeArg).Append(", ref __qSyn").Append(uniqueSuffix).AppendLine(");");
                    EmitDynClose(ind, dynPfx);
                }
                else
                {
                    if (dynPfx)
                    {
                        if (nsAlwaysTrue)
                            b.Append(ind).Append("if (").Append(dpVar).Append(" is null) sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).AppendLine(");");
                        else if (!nsAlwaysFalse)
                            b.Append(ind).Append("if (").Append(dpVar).Append(" is null && ").Append(nsCondExpr).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).AppendLine(");");
                    }
                    else if (nsAlwaysTrue)
                    {
                        b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).AppendLine(");");
                    }
                    else if (!nsAlwaysFalse)
                    {
                        b.Append(ind).Append("if (").Append(nsCondExpr).Append(") sb.Write(").Append(Utf8BytesExpr(nsAttrText, supportsUtf8Literals)).AppendLine(");");
                    }

                    if (!mHasText)
                        b.Append(ind).Append("int ").Append(teVar).AppendLine(" = sb.Length;");
                    b.Append(ind).AppendLine("sb.WriteByte((byte)'>');");

                    string childParentNsArg = dynPfx
                        ? "(" + dpVar + " is not null ? " + parentNsExpr + " : " + elemNsOrNullArg + ")"
                        : elemNsOrNullArg;
                    b.Append(ind).Append("Serialize").Append(modelSimple).Append("(ref sb, ").Append(mArg)
                        .Append(mHasDepth ? ", " + depthExpr : "")
                        .Append(nsModels.Contains(model) ? ", " + childParentNsArg : "")
                        .Append(", ignoreNull, ignoreDefault")
                        .Append(mInQScope ? ", ref " + scopeArg : "").AppendLine(");");
                    if (useScoped && mInQScope)
                        b.Append(ind).AppendLine("if (__qScope.DeclinedCollision) return;");
                    if (mHasText)
                    {
                        EmitDynClose(ind, dynPfx);
                    }
                    else
                    {
                        b.Append(ind).Append("if (sb.Length > ").Append(teVar).Append(" + 1) { ");
                        if (dynPfx)
                            b.Append("if (").Append(dpVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(dpVar).Append("); sb.Write(").Append(Utf8BytesExpr(":" + elemName + ">", supportsUtf8Literals)).Append("); } else sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                        else
                            b.Append("sb.Write(").Append(Utf8BytesExpr("</" + elemName + ">", supportsUtf8Literals)).Append(");");
                        b.AppendLine(" }");
                        b.Append(ind).Append("else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                    }
                }

                if (mInQScope && callerInQNameScope)
                {
                    b.Append(ind).Append("__qScope.Restore(__qSav").Append(uniqueSuffix).AppendLine(");");
                    if (hasPolyOrUnionScope) b.Append(ind).Append("__qScope.HistoryCount = __qHst").Append(uniqueSuffix).AppendLine(";");
                }
            }
        }
    }

    private static void EmitCoreWriteTypedValueElement(
        StringBuilder b,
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
        string indent,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        string vVar = "__cwv" + uniqueSuffix;

        if (nestedArrayLevel is not null)
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            if (colNullable)
            {
                b.Append(indent).Append("if (").Append(vVar).Append(" is null) { global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine("); }");
                b.Append(indent).AppendLine("else {");
                EmitCoreNestedArrCall(indent + "    ", IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitCoreNestedArrCall(indent, vVar);
            }
            return;

            void EmitCoreNestedArrCall(string ind, string colExpr)
            {
                if (nestedArrayLevel.ColKind == FastCollectionKind.ImmutableArray)
                    b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.Append(ind).Append(writerVar).Append(".WriteStartElement(").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine(");");
                b.Append(ind).Append("__WriteCoreArrLevel_").Append(nestedArrayLevel.Id).Append('(').Append(writerVar).Append(", ").Append(colExpr)
                    .Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                    .Append(", ref __activeCycles")
                    .Append(nestedArrayLevel.UsesQName ? ", " + qBaseSynExpr : "").AppendLine(");");
                b.Append(ind).Append(writerVar).AppendLine(".WriteEndElement();");
            }
        }

        if (dictCoreWritePlans.TryGet(valueType, out var dictPlan) && dictPlan is not null)
        {
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            b.Append(indent).Append("if (").Append(vVar).Append(" is null) { global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine("); }");
            b.Append(indent).AppendLine("else {");
            b.Append(indent).Append("    ").Append(writerVar).Append(".WriteStartElement(").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine(");");
            b.Append(indent).Append("    __WriteCoreDict_").Append(dictPlan.Id).Append('(').Append(writerVar).Append(", ").Append(vVar)
                .Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                .Append(dictPlan.HasCyclicValue ? ", ref __activeCycles" : "")
                .Append(dictPlan.UsesQName ? ", " + qBaseSynExpr : "").AppendLine(");");
            b.Append(indent).Append("    ").Append(writerVar).AppendLine(".WriteEndElement();");
            b.Append(indent).AppendLine("}");
            return;
        }

        if (TryClassifyFastCollection(coreAssembly, module, valueType, out var colKind, out var colItemType))
        {
            bool colNullable = valueType.IsReferenceType || IsNullableValueType(valueType);
            b.Append(indent).Append("var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
            if (colNullable)
            {
                b.Append(indent).Append("if (").Append(vVar).Append(" is null) { global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine("); }");
                b.Append(indent).AppendLine("else {");
                EmitCoreInnerCol(indent + "    ", IsNullableValueType(valueType) ? vVar + ".Value" : vVar);
                b.Append(indent).AppendLine("}");
            }
            else
            {
                EmitCoreInnerCol(indent, vVar);
            }
            return;

            void EmitCoreInnerCol(string ind, string colExpr)
            {
                if (colKind == FastCollectionKind.ImmutableArray)
                    b.Append(ind).Append("if (").Append(colExpr).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                b.Append(ind).Append(writerVar).Append(".WriteStartElement(").Append(elemNameExpr).Append(", ").Append(elemNsExpr).AppendLine(");");
                string itVar = "__cit" + uniqueSuffix;
                b.Append(ind).Append("foreach (var ").Append(itVar).Append(" in ").Append(colExpr).AppendLine(") {");
                EmitCoreWriteTypedValueElement(
                    b, coreAssembly, module, colItemType, itVar, "\"Item\"", "string.Empty",
                    "(" + depthExpr + " + 1)", writerVar, ignoreNullVar, ignoreDefaultVar, qBaseSynExpr,
                    writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                    contextType, uniqueSuffix + "i", ind + "    ");
                b.Append(ind).AppendLine("}");
                b.Append(ind).Append(writerVar).AppendLine(".WriteEndElement();");
            }
        }

        // Delegate scalars, enums, byte[], structs, classes, polymorphic bases, and unions to EmitCoreWriteCollectionItem!
        b.Append(indent).Append("{ var ").Append(vVar).Append(" = ").Append(valueExpr).AppendLine(";");
        EmitCoreWriteCollectionItem(b, coreAssembly, valueType, vVar, elemNameExpr, elemNsExpr, writeSet, qNameWriteModels, uniqueSuffix,
            depthExpr: depthExpr, writerVar: writerVar, ignoreNullVar: ignoreNullVar, ignoreDefaultVar: ignoreDefaultVar,
            qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
        b.Append(indent).AppendLine("}");
    }

    private static void EmitReadTypedValueElement(
        StringBuilder b,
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
        string indent,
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
            b.Append(indent).AppendLine("if (r.HasAttributes && r.IsNilElement()) {");
            if (!allowNil || (targetType.IsValueType && !IsNullableValueType(targetType)))
            {
                b.Append(indent).Append("    ").AppendLine(failStmt);
            }
            else
            {
                b.Append(indent).Append("    ").AppendLine(nilDisallowGuard);
                b.Append(indent).Append("    if (").Append(consumeNil).Append(") ").AppendLine(failStmt);
                if (nullFlagVar is not null) b.Append(indent).Append("    ").Append(nullFlagVar).AppendLine(" = true;");
                else b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = null!;");
            }
            b.Append(indent).AppendLine("} else {");
            b.Append(indent).Append("    if (r.HasAttributes || r.StructuralError) ").AppendLine(failStmt);
            b.Append(indent).Append("    var __na").Append(uniqueSuffix).Append(" = ReadArrLevel_").Append(nestedArrayLevel.Id)
                .Append("(ref r").Append(pctxArg).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
            b.Append(indent).Append("    if (__na").Append(uniqueSuffix).Append(" is null) ").AppendLine(failStmt);
            b.Append(indent).Append("    ").Append(targetVar).Append(" = __na").Append(uniqueSuffix).AppendLine(";");
            b.Append(indent).AppendLine("}");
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
        b.Append(indent).AppendLine("if (r.HasAttributes && r.IsNilElement()) {");
        if (!allowNil || (!targetCanBeNull && !isNonNullStructUnion))
        {
            b.Append(indent).Append("    ").AppendLine(failStmt);
        }
        else
        {
            b.Append(indent).Append("    ").AppendLine(nilDisallowGuard);
            if (checkRespectNullable && !isSetNullable && targetCanBeNull)
                b.Append(indent).Append("    if (__respectNullable) ").AppendLine(failStmt);
            b.Append(indent).Append("    if (").Append(consumeNil).Append(") ").AppendLine(failStmt);
            if (isNonNullStructUnion)
            {
                b.Append(indent).Append("    ").Append(targetVar).Append(" = new Pending").Append(FastMethodName(covObj!)).AppendLine(" { Kind = -1 };");
            }
            else if (nullFlagVar is not null)
            {
                b.Append(indent).Append("    ").Append(nullFlagVar).AppendLine(" = true;");
            }
            else if (isStructPending)
            {
                b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = default;");
            }
            else
            {
                b.Append(indent).Append("    ").Append(targetVar).AppendLine(" = null!;");
            }
        }
        b.Append(indent).AppendLine("} else {");
        string ind = indent + "    ";

        if (covIsUnion && covObj is not null)
        {
            string uSimple = FastMethodName(covObj);
            b.Append(ind).Append("if (r.StructuralError) ").AppendLine(failStmt);
            if (isStructPending)
            {
                b.Append(ind).Append("if (!ReadUnion").Append(uSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(", out ").Append(targetVar).Append(")) ").AppendLine(failStmt);
            }
            else
            {
                b.Append(ind).Append("var __u").Append(uniqueSuffix).Append(" = ReadUnion").Append(uSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
                b.Append(ind).Append("if (__u").Append(uniqueSuffix).Append(" is null) ").AppendLine(failStmt);
                b.Append(ind).Append(targetVar).Append(" = __u").Append(uniqueSuffix).AppendLine(";");
            }
        }
        else if (covIsPoly && covObj is not null)
        {
            b.Append(ind).Append("if (r.StructuralError) ").AppendLine(failStmt);
            b.Append(ind).Append("var __p").Append(uniqueSuffix).Append(" = ReadPoly").Append(FastMethodName(covObj)).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", false);");
            b.Append(ind).Append("if (__p").Append(uniqueSuffix).Append(" is null) ").AppendLine(failStmt);
            b.Append(ind).Append(targetVar).Append(" = __p").Append(uniqueSuffix).AppendLine(";");
        }
        else if (covIsModel && covObj is not null)
        {
            bool hasAttrs = HasAttributeProperties(coreAssembly, covObj);
            bool hasText = GetTextMember(coreAssembly, covObj) is not null;
            bool allowEmpty = !hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, covObj, contextPreserveInitOnly);
            if (allowEmpty)
            {
                b.Append(ind).AppendLine("if (!r.HasAttributes && r.IsSelfClosing) {");
                if (HasRequiredCtorParameter(coreAssembly, module, covObj, contextPreserveInitOnly))
                    b.Append(ind).Append("    if (__respectReqCtor) ").AppendLine(failStmt);
                if (isStructPending)
                    b.Append(ind).Append("    ").Append(targetVar).AppendLine(" = default;");
                else
                    b.Append(ind).Append("    ").Append(targetVar).Append(" = new Pending").Append(FastMethodName(covObj)).AppendLine("();");
                b.Append(ind).AppendLine("} else {");
                EmitConcreteReadInner(ind + "    ");
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitConcreteReadInner(ind);
            }

            void EmitConcreteReadInner(string ci)
            {
                if (hasAttrs && !hasText)
                    b.Append(ci).Append("if (r.StructuralError) ").AppendLine(failStmt);
                else if (hasAttrs)
                    b.Append(ci).Append("if (r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
                else
                    b.Append(ci).Append("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);

                if (isStructPending)
                {
                    b.Append(ci).Append("if (!Read").Append(FastMethodName(covObj)).Append("(ref r").Append(pctxArg).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(preValFalse).Append(", out ").Append(targetVar).Append(")) ").AppendLine(failStmt);
                }
                else
                {
                    b.Append(ci).Append("var __m").Append(uniqueSuffix).Append(" = Read").Append(FastMethodName(covObj)).Append("(ref r").Append(pctxArg).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(preValFalse).AppendLine(");");
                    b.Append(ci).Append("if (__m").Append(uniqueSuffix).Append(" is null) ").AppendLine(failStmt);
                    b.Append(ci).Append(targetVar).Append(" = __m").Append(uniqueSuffix).AppendLine(";");
                }
            }
        }
        else if (IsByteArray(t))
        {
            b.Append(ind).Append("if (!r.HasAttributes && r.IsSelfClosing) ").Append(targetVar).AppendLine(" = global::System.Array.Empty<byte>();");
            b.Append(ind).AppendLine("else {");
            b.Append(ind).Append("    if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append(ind).Append("    if (!r.TryReadBase64(out var __b").Append(uniqueSuffix).Append(")) ").AppendLine(failStmt);
            b.Append(ind).Append("    ").Append(targetVar).Append(" = __b").Append(uniqueSuffix).AppendLine(";");
            b.Append(ind).AppendLine("}");
        }
        else if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
        {
            string? emptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, t, contextType);
            if (emptyExpr is not null)
            {
                b.Append(ind).Append("if (!r.HasAttributes && r.IsSelfClosing) ").Append(targetVar).Append(" = ").Append(emptyExpr).AppendLine(";");
                b.Append(ind).AppendLine("else {");
                EmitScalarReadInner(ind + "    ");
                b.Append(ind).AppendLine("}");
            }
            else
            {
                EmitScalarReadInner(ind);
            }

            void EmitScalarReadInner(string si)
            {
                b.Append(si).Append("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
                if (namedScalar.TypeKind == TypeKind.Enum)
                {
                    b.Append(si).Append("var __t").Append(uniqueSuffix).AppendLine(" = r.ReadText();");
                    b.Append(si).Append("if (r.StructuralError || !__TryParseEnum_").Append(FastMethodName(namedScalar)).Append("(__t").Append(uniqueSuffix).Append(", out var __e").Append(uniqueSuffix).Append(")) ").AppendLine(failStmt);
                    b.Append(si).Append(targetVar).Append(" = __e").Append(uniqueSuffix).AppendLine(";");
                }
                else if (CoreAssemblyCache.Get(coreAssembly).IsUriType(namedScalar))
                {
                    b.Append(si).Append("var __t").Append(uniqueSuffix).AppendLine(" = r.ReadText();");
                    b.Append(si).Append("if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__t").Append(uniqueSuffix).Append(", out var __u").Append(uniqueSuffix).Append(")) ").AppendLine(failStmt);
                    b.Append(si).Append(targetVar).Append(" = __u").Append(uniqueSuffix).AppendLine(";");
                }
                else if (canFastScalars && TryGetFastScalarReaderMethod(coreAssembly, targetType) is { } fastRead)
                {
                    b.Append(si).Append("if (!r.").Append(fastRead).Append("(out var __s").Append(uniqueSuffix).Append(")) ").AppendLine(failStmt);
                    b.Append(si).Append(targetVar).Append(" = __s").Append(uniqueSuffix).AppendLine(";");
                }
                else
                {
                    b.Append(si).Append("var __t").Append(uniqueSuffix).AppendLine(" = r.ReadText();");
                    b.Append(si).Append("if (r.StructuralError) ").AppendLine(failStmt);
                    b.Append(si).Append(targetVar).Append(" = ").Append(EmitScalarParse(coreAssembly, targetType, "__t" + uniqueSuffix)).AppendLine(";");
                }
            }
        }
        else if (dictReadPlans.TryGet(targetType, out var dictPlan) && dictPlan is not null)
        {
            b.Append(ind).Append("if (!r.HasAttributes && r.IsSelfClosing) ").Append(targetVar).Append(" = new global::System.Collections.Generic.Dictionary<string, ").Append(dictPlan.PendingValueDisplay).AppendLine(">();");
            b.Append(ind).AppendLine("else {");
            b.Append(ind).Append("    if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            b.Append(ind).Append("    var __d").Append(uniqueSuffix).Append(" = __ReadDict_").Append(dictPlan.Id).Append("(ref r").Append(pctxArg).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
            b.Append(ind).Append("    if (__d").Append(uniqueSuffix).Append(" is null) ").AppendLine(failStmt);
            b.Append(ind).Append("    ").Append(targetVar).Append(" = __d").Append(uniqueSuffix).AppendLine(";");
            b.Append(ind).AppendLine("}");
        }
        else if (TryClassifyFastCollection(coreAssembly, module, targetType, out _, out var colItemType))
        {
            string itemDisplay = CollectionItemDisplay(coreAssembly, module, targetType, readModels, activePolyReadPlans);
            b.Append(ind).AppendLine("if (!r.HasAttributes && r.IsSelfClosing) {");
            if (isBufField) b.Append(ind).Append("    ").Append(targetVar).AppendLine(" = default;");
            else b.Append(ind).Append("    ").Append(targetVar).Append(" = new global::System.Collections.Generic.List<").Append(itemDisplay).AppendLine(">();");
            b.Append(ind).AppendLine("} else {");
            b.Append(ind).Append("    if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").AppendLine(failStmt);
            if (!isBufField)
            {
                b.Append(ind).Append("    var __l").Append(uniqueSuffix).Append(" = new global::System.Collections.Generic.List<").Append(itemDisplay).AppendLine(">();");
                b.Append(ind).Append("    ").Append(targetVar).Append(" = __l").Append(uniqueSuffix).AppendLine(";");
            }
            string itTag = "__it" + uniqueSuffix;
            b.Append(ind).AppendLine("    while (true) {");
            b.Append(ind).Append("        if (!r.NextTag(out var ").Append(itTag).Append(")) { if (").Append(itTag).Append(".Length == 0 || r.StructuralError) ").Append(failStmt).AppendLine(" break; }");
            if (canResolveTag)
                b.Append(ind).Append("        if (!r.TryResolveElementTag(").Append(itTag).Append(", out var __il").Append(uniqueSuffix).Append(", out var __in").Append(uniqueSuffix).Append(")) ").AppendLine(failStmt);
            string cmpTag = canResolveTag ? "__il" + uniqueSuffix : itTag;
            string cmpNs = canResolveTag ? "__in" + uniqueSuffix : "r.NamespaceUri";
            string pfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
            b.Append(ind).Append("        if (!").Append(TagEqualsExpr(cmpTag, "Item", supportsUtf8Literals)).Append(" || ").Append(cmpNs).Append(" != null").Append(pfxGuard).Append(") { if (__disallowOpt || !r.TrySkipElement(").Append(itTag).Append(")) ").Append(failStmt).AppendLine(" continue; }");
            string itemValVar = "__iv" + uniqueSuffix;
            string pendingItemType = PendingType(coreAssembly, module, colItemType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
            bool itemIsStructBuf = isBufField;
            var colItemUnwrapped = UnwrapNullable(coreAssembly, colItemType);
            bool itemIsNullableStructModel = IsNullableValueType(colItemType) && colItemUnwrapped is INamedTypeSymbol rawIs && NormalizeTupleNamedType(rawIs).TypeKind == TypeKind.Struct && readModels.Contains(NormalizeTupleNamedType(rawIs));
            bool itemIsStructPending = itemIsNullableStructModel && structModels.Contains(NormalizeTupleNamedType((INamedTypeSymbol)colItemUnwrapped));
            b.Append(ind).Append("        ").Append(pendingItemType).Append(' ').Append(itemValVar).AppendLine(" = default!;");
            string? itemNullFlag = null;
            if (itemIsNullableStructModel)
            {
                itemNullFlag = "__inull" + uniqueSuffix;
                b.Append(ind).Append("        bool ").Append(itemNullFlag).AppendLine(" = false;");
            }
            EmitReadTypedValueElement(
                b, coreAssembly, module, colItemType, allowNil: true, itemValVar, itemNullFlag,
                readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                emitReqCtor, contextPreserveInitOnly, contextType, failStmt, uniqueSuffix + "i", ind + "        ");
            if (itemIsNullableStructModel)
            {
                if (itemIsStructPending)
                    b.Append(ind).Append("        if (").Append(itemNullFlag).Append(") ").Append(itemValVar).AppendLine(".__IsNull = true;");
                else
                    b.Append(ind).Append("        if (").Append(itemNullFlag).Append(") ").Append(itemValVar).AppendLine(" = null!;");
            }
            if (itemIsStructBuf)
                b.Append(ind).Append("        ").Append(targetVar).Append(".AddSlot() = ").Append(itemValVar).AppendLine(";");
            else
                b.Append(ind).Append("        __l").Append(uniqueSuffix).Append(".Add(").Append(itemValVar).AppendLine(");");
            b.Append(ind).AppendLine("    }");
            b.Append(ind).Append("    if (r.StructuralError) ").AppendLine(failStmt);
            b.Append(ind).AppendLine("}");
        }

        b.Append(indent).AppendLine("}");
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
        StringBuilder b,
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
        string indent,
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
                    b.Append(indent).Append(assignPrefix).Append(pendingExpr).Append('!').AppendLine(assignSuffix);
                else if (colKind == FastCollectionKind.ImmutableArray)
                    b.Append(indent).Append("if (").Append(pendingExpr).Append(" is null) ").Append(assignPrefix).Append(nullExpr).Append(assignSuffix)
                        .Append(" else ").Append(assignPrefix).Append("__ToImmutableArray(").Append(pendingExpr).Append(')').AppendLine(assignSuffix);
                else
                    b.Append(indent).Append(assignPrefix).Append(pendingExpr).Append(" is null ? ").Append(nullExpr).Append(" : ").Append(FormatCoreMaterializeCollectionExpr(pendingExpr, colKind)).AppendLine(assignSuffix);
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
                    b.Append(indent).Append("if (").Append(nullFlagExpr).Append(") ").Append(assignPrefix).Append(nullExpr).AppendLine(assignSuffix);
                    b.Append(indent).AppendLine("else {");
                    EmitBufLoop(indent + "    ");
                    b.Append(indent).AppendLine("}");
                }
                else
                {
                    b.Append(indent).AppendLine("{");
                    EmitBufLoop(indent + "    ");
                    b.Append(indent).AppendLine("}");
                }
                return;

                void EmitBufLoop(string bi)
                {
                    string jVar = "__j" + uniqueSuffix;
                    b.Append(bi).Append("var __sp").Append(uniqueSuffix).Append(" = ").Append(pendingExpr).AppendLine(".Span;");
                    b.Append(bi).Append("var ").Append(listVar).Append(" = new global::System.Collections.Generic.List<").Append(itemDisplay).Append(">(__sp").Append(uniqueSuffix).AppendLine(".Length);");
                    b.Append(bi).Append("for (int ").Append(jVar).Append(" = 0; ").Append(jVar).Append(" < __sp").Append(uniqueSuffix).Append(".Length; ").Append(jVar).AppendLine("++) {");
                    if (imIsNullableStruct)
                        b.Append(bi).Append("    ").Append(listVar).Append(".Add(__sp").Append(uniqueSuffix).Append('[').Append(jVar).Append("].__IsNull ? (").Append(imFull).Append("?)null : (").Append(imFull).Append("?)").Append(matName).Append("(in __sp").Append(uniqueSuffix).Append('[').Append(jVar).Append(']').Append(xmlArg).AppendLine("));");
                    else
                        b.Append(bi).Append("    ").Append(listVar).Append(".Add(").Append(matName).Append("(in __sp").Append(uniqueSuffix).Append('[').Append(jVar).Append(']').Append(xmlArg).AppendLine("));");
                    b.Append(bi).AppendLine("}");
                    b.Append(bi).Append(assignPrefix).Append(FormatCoreMaterializeCollectionExpr(listVar, colKind)).AppendLine(assignSuffix);
                }
            }
            string jListVar = "__j" + uniqueSuffix;
            string itListVar = "__it" + uniqueSuffix;
            b.Append(indent).Append("if (").Append(pendingExpr).Append(" is null) ").Append(assignPrefix).Append(nullExpr).AppendLine(assignSuffix);
            b.Append(indent).AppendLine("else {");
            b.Append(indent).Append("    var ").Append(listVar).Append(" = new global::System.Collections.Generic.List<").Append(itemDisplay).Append(">(").Append(pendingExpr).AppendLine(".Count);");
            b.Append(indent).Append("    for (int ").Append(jListVar).Append(" = 0; ").Append(jListVar).Append(" < ").Append(pendingExpr).Append(".Count; ").Append(jListVar).AppendLine("++) {");
            b.Append(indent).Append("        var ").Append(itListVar).Append(" = ").Append(pendingExpr).Append('[').Append(jListVar).AppendLine("];");
            if (imIsStructPending)
            {
                if (imIsNullableStruct)
                    b.Append(indent).Append("        ").Append(listVar).Append(".Add(").Append(itListVar).Append(".__IsNull ? (").Append(imFull).Append("?)null : (").Append(imFull).Append("?)").Append(matName).Append("(in ").Append(itListVar).Append(xmlArg).AppendLine("));");
                else
                    b.Append(indent).Append("        ").Append(listVar).Append(".Add(").Append(matName).Append("(in ").Append(itListVar).Append(xmlArg).AppendLine("));");
            }
            else if (imIsNullableStruct)
            {
                b.Append(indent).Append("        ").Append(listVar).Append(".Add((").Append(itListVar).Append(" is null || ").Append(itListVar).Append(".__IsNull) ? (").Append(imFull).Append("?)null : (").Append(imFull).Append("?)").Append(matName).Append('(').Append(itListVar).Append(xmlArg).AppendLine("));");
            }
            else
            {
                b.Append(indent).Append("        ").Append(listVar).Append(".Add(").Append(itListVar).Append(" is null ? null! : ").Append(matName).Append('(').Append(itListVar).Append(xmlArg).AppendLine("));");
            }
            b.Append(indent).AppendLine("    }");
            b.Append(indent).Append("    ").Append(assignPrefix).Append(FormatCoreMaterializeCollectionExpr(listVar, colKind)).AppendLine(assignSuffix);
            b.Append(indent).AppendLine("}");
            return;
        }

        string expr = FormatMaterializeTypedValueExpr(
            coreAssembly, module, targetType, pendingExpr, nullFlagExpr,
            readModels, structModels, leafConvModels, dictReadPlans,
            activePolyReadPlans, activeUnionReadPlans, canPendingBuffer, contextType, nestedArrayLevel);
        b.Append(indent).Append(assignPrefix).Append(expr).AppendLine(assignSuffix);
    }

    private static void EmitCoreReadTypedValueIntoVar(
        StringBuilder b,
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
        string indent,
        ArrayItemLevelPlan? nestedArrayLevel = null)
    {
        bool hasPolyOrUnion = (corePolyPlans is { Count: > 0 }) || (coreUnionPlans is { Count: > 0 });
        string nilDiscCall = hasPolyOrUnion ? "__ValidateCoreNilDiscriminator(" + readerVar + ", false); " : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string targetFull = FormatTypeNoTupleNames(targetType, includeNullable: false);

        b.Append(indent).Append("if (").Append(depthExpr).Append(" >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(").Append(readerVar).AppendLine(", \"XML depth exceeds the limit of 64.\");");

        if (nestedArrayLevel is not null)
        {
            b.Append(indent).Append("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(").Append(readerVar).AppendLine(")) {");
            if (!allowNil || (targetType.IsValueType && !IsNullableValueType(targetType)))
                b.Append(indent).Append("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(").Append(readerVar).Append(", typeof(").Append(targetFull).AppendLine("));");
            else
                b.Append(indent).Append("    ").Append(nilDiscCall).Append("__ValidateScalarAttrsCore(").Append(readerVar).Append(", __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(").Append(readerVar).Append("); ").Append(targetVar).AppendLine(" = null!;");
            b.Append(indent).AppendLine("} else {");
            b.Append(indent).Append("    ").Append(targetVar).Append(" = __ReadCoreArrLevel_").Append(nestedArrayLevel.Id)
                .Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
            b.Append(indent).AppendLine("}");
            return;
        }

        ITypeSymbol t = UnwrapNullable(coreAssembly, targetType);
        INamedTypeSymbol? covObj = t is INamedTypeSymbol rawCov ? NormalizeTupleNamedType(rawCov) : null;
        bool covIsUnion = covObj is not null && coreUnionPlans is not null && coreUnionPlans.ContainsKey(covObj);
        bool covIsPoly = covObj is not null && corePolyPlans is not null && corePolyPlans.ContainsKey(covObj);
        bool covIsModel = covObj is not null && !covIsUnion && !covIsPoly && IsFastEligibleModelKind(coreAssembly, module, covObj) && readSet.Contains(covObj);
        bool targetCanBeNull = targetType.IsReferenceType || IsNullableValueType(targetType);
        bool isNonNullStructUnion = covIsUnion && covObj is not null && covObj.TypeKind == TypeKind.Struct && !IsNullableValueType(targetType);

        b.Append(indent).Append("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(").Append(readerVar).AppendLine(")) {");
        if (!allowNil || (!targetCanBeNull && !isNonNullStructUnion))
        {
            b.Append(indent).Append("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(").Append(readerVar).Append(", typeof(").Append(targetFull).AppendLine("));");
        }
        else if (isNonNullStructUnion)
        {
            b.Append(indent).Append("    ").Append(targetVar).Append(" = __ReadCoreNilUnion_").Append(FastMethodName(covObj!)).Append('(').Append(readerVar).AppendLine(", __disallowOpt);");
        }
        else
        {
            b.Append(indent).Append("    ").Append(nilDiscCall).Append("__ValidateScalarAttrsCore(").Append(readerVar).Append(", __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(").Append(readerVar).Append("); ").Append(targetVar).AppendLine(" = null!;");
        }
        b.Append(indent).AppendLine("} else {");
        string ind = indent + "    ";

        if (covIsUnion && covObj is not null)
        {
            b.Append(ind).Append(targetVar).Append(" = __ReadCoreUnion_").Append(FastMethodName(covObj))
                .Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
        }
        else if (covIsPoly && covObj is not null)
        {
            b.Append(ind).Append(targetVar).Append(" = __ReadCorePoly_").Append(FastMethodName(covObj))
                .Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", false);");
        }
        else if (covIsModel && covObj is not null)
        {
            b.Append(ind).Append(targetVar).Append(" = __ReadCore_").Append(FastMethodName(covObj))
                .Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
        }
        else if (dictCoreReadPlans.TryGet(targetType, out var dp) && dp is not null)
        {
            b.Append(ind).Append(targetVar).Append(" = __ReadCoreDict_").Append(dp.Id)
                .Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(");");
        }
        else if (TryClassifyFastCollection(coreAssembly, module, targetType, out var colKind, out var colItemType))
        {
            string itemFull = FormatTypeNoTupleNames(colItemType, includeNullable: true);
            string listVar = "__cl" + uniqueSuffix;
            string skipStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(" + readerVar + ", " + depthExpr + " + 1, 64);"
                : readerVar + ".Skip();";
            b.Append(ind).Append("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(").Append(readerVar).AppendLine(", allowNil: true);");
            b.Append(ind).Append("__ValidateScalarAttrsCore(").Append(readerVar).AppendLine(", __disallowOpt);");
            b.Append(ind).Append("var ").Append(listVar).Append(" = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
            b.Append(ind).Append("bool __ce").Append(uniqueSuffix).Append(" = ").Append(readerVar).AppendLine(".IsEmptyElement;");
            b.Append(ind).Append(readerVar).AppendLine(".ReadStartElement();");
            b.Append(ind).Append("if (!__ce").Append(uniqueSuffix).AppendLine(") {");
            b.Append(ind).Append("    while (").Append(readerVar).AppendLine(".NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.Append(ind).Append("        if (").Append(readerVar).Append(".EOF || ").Append(readerVar).Append(".NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(").Append(readerVar).AppendLine(", \"Unexpected end of XML.\");");
            b.Append(ind).Append("        if (").Append(readerVar).AppendLine(".NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
            b.Append(ind).Append("            if (!string.Equals(").Append(readerVar).Append(".LocalName, \"Item\", global::System.StringComparison.Ordinal) || ").Append(readerVar).Append(".NamespaceURI.Length != 0) { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(").Append(readerVar).Append(", \"Unmapped XML member '\" + ").Append(readerVar).Append(".Name + \"' is disallowed.\"); ").Append(skipStmt).AppendLine(" continue; }");
            b.Append(ind).Append("            ").Append(itemFull).Append(" __ci").Append(uniqueSuffix).AppendLine(" = default!;");
            EmitCoreReadTypedValueIntoVar(
                b, coreAssembly, module, colItemType, allowNil: true, "__ci" + uniqueSuffix,
                "(" + depthExpr + " + 1)", readerVar, readSet, dictCoreReadPlans,
                corePolyPlans, coreUnionPlans, emitReqCtor, contextType, uniqueSuffix + "i", ind + "            ");
            b.Append(ind).Append("            ").Append(listVar).Append(".Add(__ci").Append(uniqueSuffix).AppendLine(");");
            b.Append(ind).AppendLine("            continue;");
            b.Append(ind).AppendLine("        }");
            b.Append(ind).Append("        if (").Append(readerVar).AppendLine(".NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.Append(ind).Append("            if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(").Append(readerVar).Append(".Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(").Append(readerVar).AppendLine(", \"Unexpected text in a collection element.\");");
            b.Append(ind).AppendLine("        }");
            b.Append(ind).Append("        if (!").Append(readerVar).Append(".Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(").Append(readerVar).AppendLine(", \"Unexpected end of XML.\");");
            b.Append(ind).AppendLine("    }");
            b.Append(ind).Append("    ").Append(readerVar).AppendLine(".ReadEndElement();");
            b.Append(ind).AppendLine("}");
            b.Append(ind).Append(targetVar).Append(" = ").Append(FormatCoreMaterializeCollectionExpr(listVar, colKind)).AppendLine(";");
        }
        else if (IsByteArray(t))
        {
            b.Append(ind).Append("__ValidateScalarAttrsCore(").Append(readerVar).AppendLine(", __disallowOpt);");
            b.Append(ind).Append(targetVar).Append(" = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(").Append(readerVar).AppendLine(");");
        }
        else if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
        {
            b.Append(ind).Append("__ValidateScalarAttrsCore(").Append(readerVar).AppendLine(", __disallowOpt);");
            if (namedScalar.SpecialType == SpecialType.System_String)
                b.Append(ind).Append(targetVar).Append(" = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(").Append(readerVar).AppendLine(");");
            else
            {
                b.Append(ind).Append(targetVar).Append(" = ");
                EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar, readerVar: readerVar);
                b.AppendLine(";");
            }
        }

        b.Append(indent).AppendLine("}");
    }

    // =========================================================================
    // Pillar 3: C# [Union] / [XmlUnion] Fast Write, CoreWrite, Read, CoreRead
    // =========================================================================

    private static void EmitUnionWriteSupportHelpers(StringBuilder b, bool hasIUnionStruct, bool supportsUtf8Literals)
    {
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        string xsiTypePfx = Utf8BytesExpr(" xsi:type=\"", supportsUtf8Literals);

        if (hasIUnionStruct)
        {
            b.AppendLine("private static object? __ReadIUnionValue<T>(in T __v) where T : global::System.Runtime.CompilerServices.IUnion => __v.Value;");
            b.AppendLine("private static object? __ReadIUnionValueRef<T>(ref T __v) where T : global::System.Runtime.CompilerServices.IUnion => __v.Value;");
        }

        b.AppendLine("private static void __WriteUnionDiscAttrs(ref global::CoreXml.Internal.FastUtf8Buffer sb, bool useXsiType, global::System.ReadOnlySpan<byte> discLocalUtf8, string discNs, global::System.ReadOnlySpan<byte> tokenUtf8, ref __QNameScope scope, out bool emitDeferredXsi, out string? deferredDiscPfx, out string? deferredDiscNs) {");
        b.AppendLine("    emitDeferredXsi = false; deferredDiscPfx = null; deferredDiscNs = null;");
        b.AppendLine("    if (useXsiType) {");
        b.Append("        sb.Write(").Append(xsiTypePfx).AppendLine("); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("        if (!scope.XsiInScope) { emitDeferredXsi = true; scope.XsiInScope = true; scope.HistoryCount++; }");
        b.AppendLine("        return;");
        b.AppendLine("    }");
        b.AppendLine("    if (discNs.Length == 0) {");
        b.Append("        sb.WriteByte((byte)' '); sb.Write(discLocalUtf8); sb.Write(").Append(eqQuote).AppendLine("); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("        return;");
        b.AppendLine("    }");
        b.AppendLine("    string? __discPfx = scope.TryLookupNonEmpty(discNs);");
        b.AppendLine("    if (__discPfx is null) { __discPfx = scope.AllocNative(); scope.Push(__discPfx, discNs); deferredDiscPfx = __discPfx; deferredDiscNs = discNs; }");
        b.Append("    sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discPfx); sb.WriteByte((byte)':'); sb.Write(discLocalUtf8); sb.Write(").Append(eqQuote).AppendLine("); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("}");
    }

    private static void EmitUnionWriteMethod(
        StringBuilder b,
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

        b.Append("private void __WriteUnion_").Append(simple)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(paramMod).Append(full)
            .Append(" o, global::System.ReadOnlySpan<byte> __nameUtf8, string? __elemNs, string? __parentNs, bool __isRoot, int __depth, bool ignoreNull, bool ignoreDefault, ref __QNameScope __qScope) {");
        b.AppendLine();
        b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        if (isCyclic && !isStruct)
            b.AppendLine("    __qScope.PushCycle(o);");
        b.AppendLine("    int __savedSyn = __qScope.Count;");
        b.AppendLine("    bool __savedXsi = __qScope.XsiInScope;");
        b.AppendLine("    int __savedHist = __qScope.HistoryCount;");
        b.AppendLine("    if (!__isRoot) __qScope.HistoryCount++;");
        b.AppendLine("    try {");
        b.AppendLine("        string __eNs = __elemNs ?? string.Empty;");
        b.AppendLine("        string __pNs = __parentNs ?? string.Empty;");
        b.AppendLine("        string? __dynPfx = !__isRoot && __eNs.Length != 0 && __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(__eNs) : null;");
        b.AppendLine("        bool __includeNsDecl = __dynPfx is null && (__isRoot ? __eNs.Length != 0 : !string.Equals(__eNs, __pNs, global::System.StringComparison.Ordinal));");
        b.AppendLine("        string __elemDefaultNs = __dynPfx is not null ? __pNs : __eNs;");
        b.AppendLine("        string? __elemDefaultNsOrNull = __elemDefaultNs.Length == 0 ? null : __elemDefaultNs;");

        void EmitNilSelfCloseUnion(string ind)
        {
            b.Append(ind).AppendLine("sb.WriteByte((byte)'<');");
            b.Append(ind).AppendLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.Append(ind).AppendLine("sb.Write(__nameUtf8);");
            b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals)).AppendLine(");");
            b.Append(ind).Append("if (!__qScope.XsiInScope) sb.Write(").Append(Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).AppendLine(");");
            b.Append(ind).Append("if (__includeNsDecl) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }");
            b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
            b.Append(ind).AppendLine("return;");
        }

        void EmitUnionOpenTag(string ind)
        {
            b.Append(ind).AppendLine("sb.WriteByte((byte)'<');");
            b.Append(ind).AppendLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.Append(ind).AppendLine("sb.Write(__nameUtf8);");
        }

        void EmitUnionCloseTag(string ind)
        {
            b.Append(ind).Append("sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).AppendLine(");");
            b.Append(ind).AppendLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.Append(ind).AppendLine("sb.Write(__nameUtf8); sb.WriteByte((byte)'>');");
        }

        void EmitUnionCaseWriteBody(int ci, UnionCaseSpec c, string caseValVar, string ind)
        {
            bool caseCanBeNull = c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType);
            if (caseCanBeNull)
            {
                b.Append(ind).Append("if (").Append(caseValVar).AppendLine(" is null) {");
                if (c.IsNullable)
                {
                    EmitNilSelfCloseUnion(ind + "    ");
                }
                else
                {
                    b.Append(ind).Append("    throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable union case '\" + typeof(")
                        .Append(FormatTypeNoTupleNames(c.NonNullCaseType)).Append(") + \"' on '\" + typeof(").Append(full).AppendLine(") + \"'.\");");
                }
                b.Append(ind).AppendLine("}");
            }

            if (plan.Representation == 0) // Tagged
            {
                EmitUnionOpenTag(ind);
                b.Append(ind).Append("if (__includeNsDecl) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }");
                b.Append(ind).AppendLine("sb.WriteByte((byte)'>');");
                string actualValExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
                ITypeSymbol nonNullTarget = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                EmitWriteTypedValueElement(
                    b, coreAssembly, module, nonNullTarget, actualValExpr, c.XmlName, c.XmlNamespace,
                    "__elemDefaultNsOrNull", "__depth + 1", supportIndentation, supportsUtf8Literals,
                    callerInQNameScope: true, hasPolyOrUnionScope: true, writeSet, nsModels, qNameScopeModels,
                    dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels,
                    contextPreserveInitOnly, contextPropertyNamingPolicy, contextType,
                    string.Create(CultureInfo.InvariantCulture, $"u{ci}"), ind);
                b.Append(ind).AppendLine("if (__qScope.DeclinedCollision) return;");
                if (supportIndentation)
                    b.Append(ind).AppendLine("if (Options.WriteIndented) AppendLayout(ref sb, __depth);");
                EmitUnionCloseTag(ind);
                b.Append(ind).AppendLine("return;");
                return;
            }

            // DiscriminatorAttribute (1) or Unwrapped (2)
            EmitUnionOpenTag(ind);
            if (plan.Representation == 1)
            {
                if (plan.DiscriminatorAttributeName is not null)
                {
                    b.Append(ind).Append("__WriteUnionDiscAttrs(ref sb, false, ").Append(Utf8BytesExpr(plan.DiscriminatorAttributeName, supportsUtf8Literals))
                        .Append(", ").Append(Literal(plan.DiscriminatorNamespace ?? ""))
                        .Append(", ").Append(Utf8BytesExpr(c.XmlName, supportsUtf8Literals))
                        .AppendLine(", ref __qScope, out bool __defXsi, out string? __defPfx, out string? __defNs);");
                }
                else
                {
                    string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                    b.Append(ind).Append("bool __uXsi = Options.UseXsiTypeDiscriminator;");
                    b.AppendLine();
                    b.Append(ind).Append("__WriteUnionDiscAttrs(ref sb, __uXsi, ").Append(Utf8BytesExpr("type", supportsUtf8Literals))
                        .Append(", ").Append(Literal(defaultDiscNs))
                        .Append(", ").Append(Utf8BytesExpr(c.XmlName, supportsUtf8Literals))
                        .AppendLine(", ref __qScope, out bool __defXsi, out string? __defPfx, out string? __defNs);");
                }
            }
            else
            {
                b.Append(ind).AppendLine("const bool __defXsi = false; const string? __defPfx = null; const string? __defNs = null;");
            }

            void EmitDeferredDecls(string di)
            {
                b.Append(di).Append("__WriteDeferredPolyDecls(ref sb, __defXsi, __defPfx, __defNs, global::System.ReadOnlySpan<byte>.Empty, false);");
                b.AppendLine();
                b.Append(di).Append("if (__includeNsDecl) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __eNs); sb.WriteByte((byte)'\"'); }");
            }

            ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
            string nonNullValExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
            var core = CoreAssemblyCache.Get(coreAssembly);

            if (actualCase is INamedTypeSymbol qCase && core.IsQualifiedNameType(qCase))
            {
                b.Append(ind).Append("if (").Append(nonNullValExpr).AppendLine(".IsEmpty) {");
                EmitDeferredDecls(ind + "    ");
                b.Append(ind).Append("    sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); return;");
                b.Append(ind).AppendLine("}");
                b.Append(ind).Append("__ValidateQNameWrite(").Append(nonNullValExpr).Append(".Name, ").Append(nonNullValExpr).AppendLine(".Namespace, __qScope.Edition);");
                b.Append(ind).Append("string? __qp = __qScope.TryLookup(").Append(nonNullValExpr).AppendLine(".Namespace, __elemDefaultNs);");
                b.Append(ind).Append("if (__qp is null) { int __qsi = 0; __qp = __qScope.Alloc(ref __qsi); sb.Write(").Append(Utf8BytesExpr(" xmlns:", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qp); sb.Write(").Append(Utf8BytesExpr("=\"", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ").Append(nonNullValExpr).AppendLine(".Namespace); sb.WriteByte((byte)'\"'); }");
                EmitDeferredDecls(ind);
                b.Append(ind).AppendLine("sb.WriteByte((byte)'>');");
                b.Append(ind).AppendLine("if (__qp.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qp); sb.WriteByte((byte)':'); }");
                b.Append(ind).Append("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(nonNullValExpr).AppendLine(".Name);");
                EmitUnionCloseTag(ind);
                b.Append(ind).AppendLine("return;");
                return;
            }

            if (IsByteArray(actualCase))
            {
                EmitDeferredDecls(ind);
                b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".Length > 0) { sb.WriteByte((byte)'>'); sb.WriteBase64((global::System.ReadOnlySpan<byte>)").Append(nonNullValExpr).AppendLine(");");
                EmitUnionCloseTag(ind + "    ");
                b.Append(ind).Append("} else sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                b.Append(ind).AppendLine("return;");
                return;
            }

            if (actualCase is INamedTypeSymbol scalarCase && IsWriteSupportedScalarOrEnum(coreAssembly, scalarCase, extendedWriteScalars: true, contextType))
            {
                EmitDeferredDecls(ind);
                b.Append(ind).AppendLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                if (scalarCase.SpecialType == SpecialType.System_String)
                    b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".Length > 0) AppendEscaped(ref sb, ").Append(nonNullValExpr).AppendLine(");");
                else if (core.IsUriType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".OriginalString.Length > 0) AppendEscaped(ref sb, ").Append(nonNullValExpr).AppendLine(".OriginalString);");
                else if (core.IsXmlHexBinaryType(scalarCase))
                    b.Append(ind).Append("if (!").Append(nonNullValExpr).Append(".Bytes.IsEmpty) sb.WriteHex(").Append(nonNullValExpr).AppendLine(".Bytes);");
                else if (core.IsMemoryByteType(scalarCase))
                    b.Append(ind).Append("if (!").Append(nonNullValExpr).Append(".IsEmpty) sb.WriteBase64((global::System.ReadOnlyMemory<byte>)").Append(nonNullValExpr).AppendLine(");");
                else if (core.IsReadOnlyMemoryByteType(scalarCase))
                    b.Append(ind).Append("if (!").Append(nonNullValExpr).Append(".IsEmpty) sb.WriteBase64(").Append(nonNullValExpr).AppendLine(");");
                else if (core.IsArraySegmentByteType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".Count > 0) sb.WriteBase64(").Append(nonNullValExpr).AppendLine(");");
                else if (core.IsCultureInfoType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".Name.Length > 0) sb.WriteFormat(").Append(nonNullValExpr).AppendLine(");");
                else if (core.IsTimeZoneInfoType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullValExpr).Append(".Id.Length > 0) sb.WriteFormat(").Append(nonNullValExpr).AppendLine(");");
                else if (scalarCase.TypeKind == TypeKind.Enum)
                    b.Append(ind).Append("__WriteEnumUtf8_").Append(FastMethodName(scalarCase)).Append("(ref sb, ").Append(nonNullValExpr).AppendLine(");");
                else
                {
                    b.Append(ind);
                    EmitWriteScalarValue(b, coreAssembly, actualCase, nonNullValExpr, supportsUtf8Literals, isAttribute: false, contextType: contextType);
                    b.AppendLine();
                }
                b.Append(ind).AppendLine("if (sb.Length > __ute + 1) {");
                EmitUnionCloseTag(ind + "    ");
                b.Append(ind).Append("} else { sb.Length = __ute; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
                b.Append(ind).AppendLine("return;");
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
                b.Append(ind).Append("var ").Append(childVar).Append(" = ").Append(nonNullValExpr).AppendLine(";");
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

            if (trackCaseHere)
            {
                b.Append(ind).Append("__qScope.PushCycle(").Append(childVar).AppendLine(");");
                b.Append(ind).AppendLine("try {");
                ind += "    ";
            }

            if (childHasQNameAttrs || childHasQNameText)
                b.Append(ind).AppendLine("int __qSyn = 0;");
            if (childHasAttrs)
            {
                if (childHasQNameAttrs)
                    b.Append(ind).Append("AppendAttributes").Append(childSimple).Append("(ref sb, ").Append(childArg).AppendLine(", __elemDefaultNs, ignoreDefault, ref __qScope, ref __qSyn);");
                else
                    b.Append(ind).Append("AppendAttributes").Append(childSimple).Append("(ref sb, ").Append(childArg).AppendLine(", ignoreDefault);");
            }

            if (childHasQNameText)
            {
                EmitDeferredDecls(ind);
                b.Append(ind).Append("Serialize").Append(childSimple).Append("(ref sb, ").Append(childArg).AppendLine(", global::System.ReadOnlySpan<byte>.Empty, __elemDefaultNs, ref __qScope, ref __qSyn);");
                EmitUnionCloseTag(ind);
            }
            else if (childHasText)
            {
                EmitDeferredDecls(ind);
                b.Append(ind).AppendLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                b.Append(ind).Append("Serialize").Append(childSimple).Append("(ref sb, ").Append(childArg)
                    .Append(childHasDepth ? ", __depth" : "")
                    .Append(nsModels.Contains(child) ? ", __elemDefaultNsOrNull" : "")
                    .Append(", ignoreNull, ignoreDefault")
                    .Append(childInQScope ? ", ref __qScope" : "").AppendLine(");");
                b.Append(ind).AppendLine("if (sb.Length > __ute + 1) {");
                EmitUnionCloseTag(ind + "    ");
                b.Append(ind).Append("} else { sb.Length = __ute; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            }
            else
            {
                EmitDeferredDecls(ind);
                b.Append(ind).AppendLine("int __ute = sb.Length; sb.WriteByte((byte)'>');");
                b.Append(ind).Append("Serialize").Append(childSimple).Append("(ref sb, ").Append(childArg)
                    .Append(childHasDepth ? ", __depth" : "")
                    .Append(nsModels.Contains(child) ? ", __elemDefaultNsOrNull" : "")
                    .Append(", ignoreNull, ignoreDefault")
                    .Append(childInQScope ? ", ref __qScope" : "").AppendLine(");");
                if (childInQScope)
                    b.Append(ind).AppendLine("if (__qScope.DeclinedCollision) return;");
                b.Append(ind).AppendLine("if (sb.Length > __ute + 1) {");
                EmitUnionCloseTag(ind + "    ");
                b.Append(ind).Append("} else { sb.Length = __ute; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine("); }");
            }

            if (trackCaseHere)
            {
                ind = ind.Substring(0, ind.Length - 4);
                b.Append(ind).AppendLine("} finally { __qScope.PopCycle(); }");
            }
            b.Append(ind).AppendLine("return;");
        }

        // Defensive stack copy for non-readonly struct unions with non-readonly accessors!
        string uRecv = "o";
        if (plan.NeedsDefensiveCopy)
        {
            b.AppendLine("        var __uc = o;");
            uRecv = "__uc";
        }

        if (!plan.ImplementsIUnion)
        {
            if (plan.HasHasValue)
            {
                b.Append("        if (!").Append(uRecv).AppendLine(".HasValue) {");
                EmitNilSelfCloseUnion("            ");
                b.AppendLine("        }");
            }
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                string outType = c.TryGetOutTypeDisplay ?? FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                b.Append("        if (").Append(uRecv).Append(".TryGetValue(out ").Append(outType).Append(' ').Append(cVar).AppendLine(")) {");
                EmitUnionCaseWriteBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            EmitNilSelfCloseUnion("        ");
        }
        else
        {
            if (plan.HasPublicValueProperty)
                b.Append("        object? __uv = ").Append(uRecv).AppendLine(".Value;");
            else if (isStruct && plan.NeedsDefensiveCopy)
                b.Append("        object? __uv = __ReadIUnionValueRef(ref ").Append(uRecv).AppendLine(");");
            else if (isStruct)
                b.Append("        object? __uv = __ReadIUnionValue(in ").Append(uRecv).AppendLine(");");
            else
                b.Append("        object? __uv = ((global::System.Runtime.CompilerServices.IUnion)").Append(uRecv).AppendLine(").Value;");

            b.AppendLine("        if (__uv is null) {");
            EmitNilSelfCloseUnion("            ");
            b.AppendLine("        }");
            b.AppendLine("        global::System.Type __rt = __uv.GetType();");
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                string actualFull = FormatTypeNoTupleNames(UnwrapNullable(coreAssembly, c.NonNullCaseType));
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                b.Append("        if (__rt == typeof(").Append(actualFull).AppendLine(")) {");
                b.Append("            var ").Append(cVar).Append(" = (").Append(actualFull).AppendLine(")__uv;");
                EmitUnionCaseWriteBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                if (actualCase.IsValueType || actualCase.IsSealed) continue;
                string actualFull = FormatTypeNoTupleNames(actualCase);
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__ca{ci}");
                b.Append("        if (__uv is ").Append(actualFull).Append(' ').Append(cVar).AppendLine(") {");
                EmitUnionCaseWriteBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            b.Append("        throw new global::System.NotSupportedException(\"Union '\" + typeof(").Append(full).AppendLine(") + \"' returned undeclared case type '\" + __rt + \"'.\");");
        }

        b.AppendLine("    } finally {");
        b.AppendLine("        __qScope.Restore(__savedSyn);");
        b.AppendLine("        __qScope.XsiInScope = __savedXsi;");
        b.AppendLine("        __qScope.HistoryCount = __savedHist;");
        if (isCyclic && !isStruct)
            b.AppendLine("        __qScope.PopCycle();");
        b.AppendLine("    }");
        b.AppendLine("}");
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
        StringBuilder b,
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

        b.Append("private void __WriteCoreUnion_").Append(simple)
            .Append("(global::CoreXml.CoreXmlWriter w, string __elemName, string __elemNs, ").Append(paramMod).Append(full)
            .Append(" o, int __depth, bool ignoreNull, bool ignoreDefault")
            .Append(isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")
            .Append(usesQName ? ", int __qBaseSyn" : "").AppendLine(") {");
        b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        if (needsLocalActiveCycles)
            b.AppendLine("    global::System.Collections.Generic.List<object>? __activeCycles = null;");
        else if (isCyclic && !isStruct)
            b.AppendLine("    __PushCoreCycle(ref __activeCycles, o);");

        b.AppendLine("    try {");

        void EmitCoreNilUnion(string ind)
        {
            b.Append(ind).AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, __elemName, __elemNs);");
            b.Append(ind).AppendLine("return;");
        }

        void EmitCoreUnionCaseBody(int ci, UnionCaseSpec c, string caseValVar, string ind)
        {
            bool caseCanBeNull = c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType);
            if (caseCanBeNull)
            {
                b.Append(ind).Append("if (").Append(caseValVar).AppendLine(" is null) {");
                if (c.IsNullable)
                {
                    EmitCoreNilUnion(ind + "    ");
                }
                else
                {
                    b.Append(ind).Append("    throw new global::System.InvalidOperationException(\"Null cannot represent non-nullable union case '\" + typeof(")
                        .Append(FormatTypeNoTupleNames(c.NonNullCaseType)).Append(") + \"' on '\" + typeof(").Append(full).AppendLine(") + \"'.\");");
                }
                b.Append(ind).AppendLine("}");
            }

            b.Append(ind).AppendLine("w.WriteStartElement(__elemName, __elemNs);");
            string nonNullExpr = IsNullableValueType(c.CaseType) ? caseValVar + ".Value" : caseValVar;
            ITypeSymbol nonNullTarget = UnwrapNullable(coreAssembly, c.NonNullCaseType);

            if (plan.Representation == 0) // Tagged
            {
                EmitCoreWriteTypedValueElement(
                    b, coreAssembly, module, nonNullTarget, nonNullExpr, Literal(c.XmlName), Literal(c.XmlNamespace),
                    "__depth + 1", "w", "ignoreNull", "ignoreDefault", usesQName ? "__qBaseSyn" : "0",
                    writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic,
                    contextType, string.Create(CultureInfo.InvariantCulture, $"uc{ci}"), ind);
                b.Append(ind).AppendLine("w.WriteEndElement();");
                b.Append(ind).AppendLine("return;");
                return;
            }

            if (plan.Representation == 1) // DiscriminatorAttribute
            {
                if (plan.DiscriminatorAttributeName is not null)
                {
                    string discNs = plan.DiscriminatorNamespace ?? "";
                    if (discNs.Length == 0)
                        b.Append(ind).Append("w.WriteAttributeString(null, ").Append(Literal(plan.DiscriminatorAttributeName)).Append(", string.Empty, ").Append(Literal(c.XmlName)).AppendLine(");");
                    else
                        b.Append(ind).Append("w.WriteAttributeString(null, ").Append(Literal(plan.DiscriminatorAttributeName)).Append(", ").Append(Literal(discNs)).Append(", ").Append(Literal(c.XmlName)).AppendLine(");");
                }
                else
                {
                    string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                    b.Append(ind).Append("if (Options.UseXsiTypeDiscriminator) w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", ").Append(Literal(c.XmlName)).AppendLine(");");
                    if (defaultDiscNs.Length == 0)
                        b.Append(ind).Append("else w.WriteAttributeString(null, \"type\", string.Empty, ").Append(Literal(c.XmlName)).AppendLine(");");
                    else
                        b.Append(ind).Append("else w.WriteAttributeString(null, \"type\", ").Append(Literal(defaultDiscNs)).Append(", ").Append(Literal(c.XmlName)).AppendLine(");");
                }
            }

            var core = CoreAssemblyCache.Get(coreAssembly);
            if (nonNullTarget is INamedTypeSymbol qCase && core.IsQualifiedNameType(qCase))
            {
                b.Append(ind).Append("if (!").Append(nonNullExpr).Append(".IsEmpty) { int __qLeaf = ").Append(usesQName ? "__qBaseSyn" : "0").Append("; __ValidateCoreQNameWrite(").Append(nonNullExpr).Append(".Name, ").Append(nonNullExpr).Append(".Namespace, Options.XmlEdition); __EnsureCoreQNamePrefix(w, ").Append(nonNullExpr).Append(".Namespace, ref __qLeaf); w.WriteQualifiedName(").Append(nonNullExpr).Append(".Name, ").Append(nonNullExpr).AppendLine(".Namespace); }");
            }
            else if (IsByteArray(nonNullTarget))
            {
                b.Append(ind).Append("if (").Append(nonNullExpr).Append(".Length > 0) w.WriteBase64(").Append(nonNullExpr).AppendLine(");");
            }
            else if (nonNullTarget is INamedTypeSymbol scalarCase && IsWriteSupportedScalarOrEnum(coreAssembly, scalarCase, extendedWriteScalars: true, contextType))
            {
                if (scalarCase.SpecialType == SpecialType.System_String)
                    b.Append(ind).Append("if (").Append(nonNullExpr).Append(".Length > 0) { global::CoreXml.Internal.FastWriteValidation.Validate(").Append(nonNullExpr).Append("); w.WriteString(").Append(nonNullExpr).AppendLine("); }");
                else if (core.IsUriType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullExpr).Append(".OriginalString.Length > 0) { global::CoreXml.Internal.FastWriteValidation.Validate(").Append(nonNullExpr).Append(".OriginalString); w.WriteString(").Append(nonNullExpr).AppendLine(".OriginalString); }");
                else if (scalarCase.TypeKind == TypeKind.Enum)
                    b.Append(ind).Append("{ string __ues = __FormatEnum_").Append(FastMethodName(scalarCase)).Append('(').Append(nonNullExpr).AppendLine("); if (__ues.Length > 0) w.WriteString(__ues); }");
                else if (core.IsXmlHexBinaryType(scalarCase))
                    b.Append(ind).Append("if (!").Append(nonNullExpr).Append(".Bytes.IsEmpty) w.WriteString(__FormatCore_HexBinary(").Append(nonNullExpr).AppendLine("));");
                else if (core.IsMemoryByteType(scalarCase) || core.IsReadOnlyMemoryByteType(scalarCase))
                    b.Append(ind).Append("if (!").Append(nonNullExpr).Append(".IsEmpty) w.WriteString(__FormatCore_Base64Memory(").Append(nonNullExpr).AppendLine("));");
                else if (core.IsArraySegmentByteType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullExpr).Append(".Count > 0) w.WriteBase64(").Append(nonNullExpr).Append(".Array!, ").Append(nonNullExpr).Append(".Offset, ").Append(nonNullExpr).AppendLine(".Count);");
                else if (core.IsCultureInfoType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullExpr).Append(".Name.Length > 0) w.WriteString(").Append(nonNullExpr).AppendLine(".Name);");
                else if (core.IsTimeZoneInfoType(scalarCase))
                    b.Append(ind).Append("if (").Append(nonNullExpr).Append(".Id.Length > 0) w.WriteString(").Append(nonNullExpr).AppendLine(".Id);");
                else
                {
                    b.Append(ind);
                    EmitCoreWriteTextFormatted(b, coreAssembly, scalarCase, nonNullExpr);
                    b.AppendLine();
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
                    b.Append(ind).Append("var ").Append(childVar).Append(" = ").Append(nonNullExpr).AppendLine(";");
                }
                string childArg = StructWriteParamMod(coreAssembly, child) + childVar;
                bool childCyclic = coreCyclic.Contains(child);
                bool childUsesQName = qNameWriteModels.Contains(child);
                bool childBodyTracksCycle = GetTextMember(coreAssembly, child) is null && childCyclic && !childIsStruct &&
                    HasNonScalarWriteMembers(coreAssembly, module, child, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool trackCaseHere = !childBodyTracksCycle && (isCyclic || childCyclic) && !childIsStruct;
                if (trackCaseHere)
                {
                    b.Append(ind).Append("__PushCoreCycle(ref __activeCycles, ").Append(childVar).AppendLine(");");
                    b.Append(ind).AppendLine("try {");
                }
                b.Append(ind).Append(trackCaseHere ? "    " : "").Append("__WriteCore_").Append(childSimple).Append("(w, ").Append(childArg)
                    .Append(", __depth, ignoreNull, ignoreDefault")
                    .Append(childCyclic ? ", ref __activeCycles" : "")
                    .Append(childUsesQName ? ", " + (usesQName ? "__qBaseSyn" : "0") : "").AppendLine(");");
                if (trackCaseHere)
                {
                    b.Append(ind).AppendLine("} finally { __PopCoreCycle(__activeCycles); }");
                }
            }
            b.Append(ind).AppendLine("w.WriteEndElement();");
            b.Append(ind).AppendLine("return;");
        }

        string uRecv = "o";
        if (plan.NeedsDefensiveCopy)
        {
            b.AppendLine("        var __uc = o;");
            uRecv = "__uc";
        }

        if (!plan.ImplementsIUnion)
        {
            if (plan.HasHasValue)
            {
                b.Append("        if (!").Append(uRecv).AppendLine(".HasValue) {");
                EmitCoreNilUnion("            ");
                b.AppendLine("        }");
            }
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                string outType = c.TryGetOutTypeDisplay ?? FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                b.Append("        if (").Append(uRecv).Append(".TryGetValue(out ").Append(outType).Append(' ').Append(cVar).AppendLine(")) {");
                EmitCoreUnionCaseBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            EmitCoreNilUnion("        ");
        }
        else
        {
            if (plan.HasPublicValueProperty)
                b.Append("        object? __uv = ").Append(uRecv).AppendLine(".Value;");
            else if (isStruct && plan.NeedsDefensiveCopy)
                b.Append("        object? __uv = __ReadIUnionValueRef(ref ").Append(uRecv).AppendLine(");");
            else if (isStruct)
                b.Append("        object? __uv = __ReadIUnionValue(in ").Append(uRecv).AppendLine(");");
            else
                b.Append("        object? __uv = ((global::System.Runtime.CompilerServices.IUnion)").Append(uRecv).AppendLine(").Value;");

            b.AppendLine("        if (__uv is null) {");
            EmitCoreNilUnion("            ");
            b.AppendLine("        }");
            b.AppendLine("        global::System.Type __rt = __uv.GetType();");
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                string actualFull = FormatTypeNoTupleNames(UnwrapNullable(coreAssembly, c.NonNullCaseType));
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__c{ci}");
                b.Append("        if (__rt == typeof(").Append(actualFull).AppendLine(")) {");
                b.Append("            var ").Append(cVar).Append(" = (").Append(actualFull).AppendLine(")__uv;");
                EmitCoreUnionCaseBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                UnionCaseSpec c = plan.Cases[ci];
                ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                if (actualCase.IsValueType || actualCase.IsSealed) continue;
                string actualFull = FormatTypeNoTupleNames(actualCase);
                string cVar = string.Create(CultureInfo.InvariantCulture, $"__ca{ci}");
                b.Append("        if (__uv is ").Append(actualFull).Append(' ').Append(cVar).AppendLine(") {");
                EmitCoreUnionCaseBody(ci, c, cVar, "            ");
                b.AppendLine("        }");
            }
            b.Append("        throw new global::System.NotSupportedException(\"Union '\" + typeof(").Append(full).AppendLine(") + \"' returned undeclared case type '\" + __rt + \"'.\");");
        }

        b.AppendLine("    } finally {");
        if (isCyclic && !isStruct)
            b.AppendLine("        __PopCoreCycle(__activeCycles);");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static void EmitUnionPendingType(
        StringBuilder b,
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

        b.Append(isStruct ? "private struct Pending" : "private sealed class Pending").Append(simple).AppendLine(" {");
        b.AppendLine("    public int Kind;");
        if (nullableStructColItems.Contains(unionModel))
            b.AppendLine("    public bool __IsNull;");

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

            b.Append("    public ").Append(pType).Append(" C").Append(ci);
            if (!isStruct && !isBuf && !isNestedStruct)
                b.Append(" = ").Append((c.CaseType.IsReferenceType || isCol || isNestedClassPending) ? "null!" : "default");
            b.AppendLine(";");
            if (plan.Representation == 0 && c.IsNullable && (isBuf || isNestedStruct) && (c.CaseType.IsReferenceType || IsNullableValueType(c.CaseType)))
                b.Append("    public bool C").Append(ci).AppendLine("Null;");
        }

        if (hasBuffers.Contains(unionModel))
        {
            b.AppendLine("    public void Dispose() {");
            b.AppendLine("        switch (Kind) {");
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                var c = plan.Cases[ci];
                if (!TypeNeedsPendingDispose(coreAssembly, module, c.CaseType, structModels, hasBuffers, readSet, canPendingBuffer))
                    continue;
                b.Append("            case ").Append(ci + 1).Append(": ");
                EmitDisposePendingField(b, coreAssembly, module, c.CaseType, "C" + ci.ToString(CultureInfo.InvariantCulture), readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer, "");
                b.AppendLine(" break;");
            }
            b.AppendLine("        }");
            b.AppendLine("    }");
        }
        b.AppendLine("}");
    }

    private static void EmitDisposePendingField(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        string fieldExpr,
        HashSet<INamedTypeSymbol> readSet,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer,
        string indent)
    {
        var unwrapped = UnwrapNullable(coreAssembly, type);
        if (unwrapped is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && hasBuffers.Contains(NormalizeTupleNamedType(rawNested)))
        {
            var nested = NormalizeTupleNamedType(rawNested);
            b.Append(indent).Append(fieldExpr).Append(structModels.Contains(nested) ? ".Dispose();" : "?.Dispose();");
            return;
        }
        if (UsesPendingBuffer(coreAssembly, module, type, structModels, canPendingBuffer))
        {
            var itemModel = TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet);
            if (itemModel is not null && hasBuffers.Contains(itemModel))
            {
                b.Append(indent).Append("{ var __ds = ").Append(fieldExpr).Append(".MutableSpan; for (int __di = 0; __di < __ds.Length; __di++) __ds[__di].Dispose(); } ");
            }
            b.Append(fieldExpr).Append(".Dispose();");
            return;
        }
        if (TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet) is { } clsItem && hasBuffers.Contains(clsItem))
        {
            b.Append(indent).Append("if (").Append(fieldExpr).Append(" is not null) foreach (var __dx in ").Append(fieldExpr).Append(") ")
                .Append(structModels.Contains(clsItem) ? "__dx.Dispose();" : "__dx?.Dispose();");
            return;
        }
        if (dictReadPlans.TryGet(type, out var dp) && dp is not null && dp.NeedsDispose)
        {
            b.Append(indent).Append("if (").Append(fieldExpr).Append(" is not null) __DisposeDict_").Append(dp.Id).Append('(').Append(fieldExpr).Append(");");
        }
    }

    private static void EmitUnionReadMethod(
        StringBuilder b,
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
            b.Append("private static readonly byte[] __UnionDiscLocal_").Append(simple).Append(" = new byte[] { ")
                .AppendJoin(", ", discBytes).AppendLine(" };");
        }

        if (isStruct)
        {
            b.Append("private static bool ReadUnion").Append(simple)
                .Append("(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
                .Append(reqCtorParam).Append(", out ").Append(pending).AppendLine(" p) {");
            b.AppendLine("    p = default;");
            if (needsDispose) b.AppendLine("    try {");
        }
        else
        {
            b.Append("private static ").Append(pending).Append("? ReadUnion").Append(simple)
                .Append("(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
                .Append(reqCtorParam).AppendLine(") {");
            b.Append("    var p = new ").Append(pending).AppendLine("();");
            if (needsDispose) b.AppendLine("    try {");
        }
        b.Append("    if (r.StructuralError) ").AppendLine(failStmt);

        if (plan.Representation == 0) // Tagged
        {
            b.Append("    if ((__pctx.UseXsiType && r.HasXsiTypeAttribute()) || (__pctx.CustomLocalUtf8 is not null && r.HasForbiddenNilDiscriminator(false, __pctx.CustomLocalUtf8, __pctx.CustomNs, false)) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null)) || r.IsSelfClosing) ").AppendLine(failStmt);
            b.AppendLine("    while (true) {");
            b.Append("        if (!r.NextTag(out var __tag)) { if (__tag.Length == 0 || r.StructuralError) ").Append(failStmt).AppendLine(" break; }");
            b.Append("        if (p.Kind != 0) ").AppendLine(failStmt);
            if (canResolveTag)
                b.Append("        if (!r.TryResolveElementTag(__tag, out var __local, out var __ns)) ").AppendLine(failStmt);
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

                b.Append(ci == 0 ? "        if (" : "        else if (").Append(tagCheck).Append(" && ").Append(nsCheck).Append(pfxGuard).AppendLine(") {");
                // Set Kind BEFORE reading so Dispose() cleans up partial inner buffer on failure!
                b.Append("            p.Kind = ").Append(ci + 1).AppendLine(";");
                EmitReadTypedValueElement(
                    b, coreAssembly, module, c.CaseType, allowNil: c.IsNullable, cField, nullFlag,
                    readModels, structModels, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans,
                    supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag,
                    emitReqCtor, contextPreserveInitOnly, contextType, failStmt, string.Create(CultureInfo.InvariantCulture, $"ut{ci}"), "            ");
                b.AppendLine("        }");
            }
            b.Append("        else ").AppendLine(failStmt);
            b.AppendLine("    }");
            b.Append("    if (r.StructuralError || p.Kind == 0) ").AppendLine(failStmt);
            b.AppendLine(isStruct ? "    return true;" : "    return p;");
        }
        else // DiscriminatorAttribute (1)
        {
            if (plan.DiscriminatorAttributeName is not null)
            {
                string discNs = plan.DiscriminatorNamespace ?? "";
                b.AppendLine("    const bool __uUseXsi = false;");
                b.Append("    string __uDiscNs = ").Append(Literal(discNs)).AppendLine(";");
            }
            else
            {
                string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                b.AppendLine("    bool __uUseXsi = __pctx.UseXsiType;");
                b.Append("    string __uDiscNs = __uUseXsi ? \"http://www.w3.org/2001/XMLSchema-instance\" : ").Append(Literal(defaultDiscNs)).AppendLine(";");
            }
            b.Append("    if (!r.TryReadUnionDiscriminatorAttribute(__uUseXsi, __UnionDiscLocal_").Append(simple).Append(", __uDiscNs, out string? __tok) || __tok is null) ").AppendLine(failStmt);
            b.Append("    if (!__uUseXsi && __pctx.UseXsiType && r.HasXsiTypeAttribute()) ").AppendLine(failStmt);
            b.AppendLine("    var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                var c = plan.Cases[ci];
                string cField = "p.C" + ci.ToString(CultureInfo.InvariantCulture);
                b.Append(ci == 0 ? "    if (" : "    else if (").Append("string.Equals(__tok, ").Append(Literal(c.XmlName)).AppendLine(", __cmp)) {");
                b.Append("        p.Kind = ").Append(ci + 1).AppendLine(";");

                ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                string allowCustomLocal = "__uUseXsi ? global::System.ReadOnlySpan<byte>.Empty : (global::System.ReadOnlySpan<byte>)__UnionDiscLocal_" + simple;
                string allowCustomNs = "__uUseXsi ? null : __uDiscNs";

                if (IsByteArray(actualCase))
                {
                    b.Append("        if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                    b.Append("        if (r.IsSelfClosing) ").Append(cField).AppendLine(" = global::System.Array.Empty<byte>();");
                    b.Append("        else { if (!r.TryReadBase64(out var __ub)) ").Append(failStmt).Append(' ').Append(cField).AppendLine(" = __ub; }");
                }
                else if (actualCase is INamedTypeSymbol scalarCase && IsReadSupportedScalarOrEnum(coreAssembly, scalarCase, contextType))
                {
                    b.Append("        if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                    string? emptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, actualCase, contextType);
                    if (emptyExpr is not null)
                    {
                        b.Append("        if (r.IsSelfClosing) ").Append(cField).Append(" = ").Append(emptyExpr).AppendLine(";");
                        b.AppendLine("        else {");
                        EmitDiscScalarRead("            ");
                        b.AppendLine("        }");
                    }
                    else
                    {
                        b.Append("        if (r.IsSelfClosing) ").AppendLine(failStmt);
                        EmitDiscScalarRead("        ");
                    }

                    void EmitDiscScalarRead(string si)
                    {
                        if (scalarCase.TypeKind == TypeKind.Enum)
                        {
                            b.Append(si).AppendLine("var __ut = r.ReadText();");
                            b.Append(si).Append("if (r.StructuralError || !__TryParseEnum_").Append(FastMethodName(scalarCase)).Append("(__ut, out var __ue)) ").AppendLine(failStmt);
                            b.Append(si).Append(cField).AppendLine(" = __ue;");
                        }
                        else if (CoreAssemblyCache.Get(coreAssembly).IsUriType(scalarCase))
                        {
                            b.Append(si).AppendLine("var __ut = r.ReadText();");
                            b.Append(si).Append("if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__ut, out var __uu)) ").AppendLine(failStmt);
                            b.Append(si).Append(cField).AppendLine(" = __uu;");
                        }
                        else if (canFastScalars && TryGetFastScalarReaderMethod(coreAssembly, c.CaseType) is { } fastRead)
                        {
                            b.Append(si).Append("if (!r.").Append(fastRead).Append("(out var __us)) ").AppendLine(failStmt);
                            b.Append(si).Append(cField).AppendLine(" = __us;");
                        }
                        else
                        {
                            b.Append(si).AppendLine("var __ut = r.ReadText();");
                            b.Append(si).Append("if (r.StructuralError) ").AppendLine(failStmt);
                            b.Append(si).Append(cField).Append(" = ").Append(EmitScalarParse(coreAssembly, c.CaseType, "__ut")).AppendLine(";");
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
                            b.Append("        if (r.HasOtherAttributes(false, __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                        else if (modelUnmapped is null)
                            b.Append("        if (__disallowOpt && r.HasOtherAttributes(false, __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                    }
                    else
                    {
                        if (modelUnmapped == 1)
                            b.Append("        if (r.HasUnmappedAttributes(__PolyAttrNames_").Append(childSimple).Append(", __ignoreCase, ").Append(hasXmlLang ? "true" : "false").Append(", __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                        else if (modelUnmapped is null)
                            b.Append("        if (__disallowOpt && r.HasUnmappedAttributes(__PolyAttrNames_").Append(childSimple).Append(", __ignoreCase, ").Append(hasXmlLang ? "true" : "false").Append(", __uUseXsi, ").Append(allowCustomLocal).Append(", ").Append(allowCustomNs).Append(")) ").AppendLine(failStmt);
                    }

                    if (attrs.Length == 0 && textMember is null)
                    {
                        if (!HasEffectiveRequiredMember(coreAssembly, module, child, contextPreserveInitOnly))
                        {
                            b.AppendLine("        if (r.IsSelfClosing) {");
                            if (HasRequiredCtorParameter(coreAssembly, module, child, contextPreserveInitOnly))
                                b.Append("            if (__respectReqCtor) ").AppendLine(failStmt);
                            if (!childStructPending)
                                b.Append("            ").Append(cField).Append(" = new Pending").Append(childSimple).AppendLine("();");
                            b.AppendLine(isStruct ? "            return true;" : "            return p;");
                            b.AppendLine("        }");
                        }
                        else
                        {
                            b.Append("        if (r.IsSelfClosing) ").AppendLine(failStmt);
                        }
                    }
                    else if (textMember is not null)
                    {
                        b.Append("        if (r.IsSelfClosing) ").AppendLine(failStmt);
                    }

                    if (childStructPending)
                    {
                        b.Append("        if (!Read").Append(childSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(", true, out ").Append(cField).Append(")) ").AppendLine(failStmt);
                    }
                    else
                    {
                        b.Append("        var __cm = Read").Append(childSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", true);");
                        b.Append("        if (__cm is null) ").AppendLine(failStmt);
                        b.Append("        ").Append(cField).AppendLine(" = __cm;");
                    }
                }
                b.AppendLine("    }");
            }
            b.Append("    else ").AppendLine(failStmt);
            b.AppendLine(isStruct ? "    return true;" : "    return p;");
        }

        if (needsDispose)
        {
            b.AppendLine("    } catch { p.Dispose(); throw; }");
            b.AppendLine("    __fail: p.Dispose();");
            b.AppendLine(isStruct ? "    p = default; return false;" : "    return null;");
        }
        b.AppendLine("}");
    }

    private static void EmitUnionMaterializeMethod(
        StringBuilder b,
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

        b.Append(needsInstance ? "private " : "private static ").Append(full)
            .Append(" MaterializeUnion").Append(simple).Append('(')
            .Append(isStructPending ? "in Pending" : "Pending").Append(simple).Append(" p")
            .Append(needsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "").AppendLine(") {");
        b.AppendLine("    switch (p.Kind) {");

        // Nil sentinel for non-nullable struct unions!
        if (unionModel.TypeKind == TypeKind.Struct)
        {
            b.Append("        case -1: return ");
            if (plan.FirstNullableCase is { } fn)
                b.Append("new ").Append(full).Append("((").Append(FormatTypeNoTupleNames(fn.CaseType, includeNullable: true)).Append(')').Append(IsNullableValueType(fn.CaseType) ? "null" : "null!").Append(')');
            else
                b.Append("default(").Append(full).Append(')');
            b.AppendLine(";");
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

            b.Append("        case ").Append(ci + 1).AppendLine(": {");
            b.Append("            ").Append(caseTypeFull).AppendLine(" __cv;");
            EmitMaterializeTypedValueAssign(
                b, coreAssembly, module, c.CaseType, cField, nullFlag, "__cv = ", ";",
                readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans,
                canPendingBuffer, contextType, string.Create(CultureInfo.InvariantCulture, $"um{ci}"), "            ");
            b.Append("            return new ").Append(full).AppendLine("(__cv);");
            b.AppendLine("        }");
        }
        b.AppendLine("        default: throw new global::System.InvalidOperationException(\"Invalid union pending state.\");");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static void EmitUnionCoreReadMethod(
        StringBuilder b,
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
            b.Append("private ").Append(full).Append(" __ReadCoreNilUnion_").Append(simple)
                .AppendLine("(global::CoreXml.CoreXmlReader r, bool __disallowOpt) {");
            b.AppendLine("    __ValidateCoreNilDiscriminator(r, false);");
            b.AppendLine("    __ValidateScalarAttrsCore(r, __disallowOpt);");
            b.AppendLine("    global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
            if (plan.FirstNullableCase is { } fn)
                b.Append("    return new ").Append(full).Append("((").Append(FormatTypeNoTupleNames(fn.CaseType, includeNullable: true)).Append(')').Append(IsNullableValueType(fn.CaseType) ? "null" : "null!").AppendLine(");");
            else
                b.Append("    return default(").Append(full).AppendLine(");");
            b.AppendLine("}");
        }

        b.Append("private ").Append(full).Append(" __ReadCoreUnion_").Append(simple)
            .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
            .Append(reqCtorParam).AppendLine(") {");
        b.AppendLine("    if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");

        if (plan.Representation == 0) // Tagged
        {
            b.AppendLine("    global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
            b.AppendLine("    __ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append("    if (r.IsEmptyElement) { r.Read(); global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union element '").Append(EscapeForDoubleQuotedString(plan.RootName)).AppendLine("' is missing a case child element.\"); }");
            b.AppendLine("    r.ReadStartElement();");
            b.AppendLine("    bool __matched = false;");
            b.Append("    ").Append(full).AppendLine(" __res = default!;");
            b.AppendLine("    var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
            b.AppendLine("    while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("        if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("        if (r.NodeType is global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace or global::CoreXml.CoreXmlNodeType.Comment or global::CoreXml.CoreXmlNodeType.ProcessingInstruction) { if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\"); continue; }");
            b.Append("        if (r.NodeType != global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected content inside tagged union '").Append(EscapeForDoubleQuotedString(plan.RootName)).AppendLine("'.\");");
            b.Append("        if (__matched) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Tagged union '").Append(EscapeForDoubleQuotedString(plan.RootName)).AppendLine("' must contain exactly one case child element.\");");

            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                var c = plan.Cases[ci];
                string caseTypeFull = FormatTypeNoTupleNames(c.CaseType, includeNullable: true);
                b.Append(ci == 0 ? "        if (" : "        else if (")
                    .Append("string.Equals(r.LocalName, ").Append(Literal(c.XmlName)).Append(", __cmp) && string.Equals(r.NamespaceURI, ").Append(Literal(c.XmlNamespace)).AppendLine(", global::System.StringComparison.Ordinal)) {");
                b.Append("            ").Append(caseTypeFull).AppendLine(" __cv = default!;");
                EmitCoreReadTypedValueIntoVar(
                    b, coreAssembly, module, c.CaseType, allowNil: c.IsNullable, "__cv",
                    "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans,
                    emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"uct{ci}"), "            ");
                b.Append("            __res = new ").Append(full).AppendLine("(__cv);");
                b.AppendLine("            __matched = true;");
                b.AppendLine("        }");
            }
            b.Append("        else global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown union case element '{\" + r.NamespaceURI + \"}\" + r.LocalName + \"' for '\" + typeof(").Append(full).AppendLine(") + \"'.\");");
            b.AppendLine("    }");
            b.Append("    if (!__matched) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union element '").Append(EscapeForDoubleQuotedString(plan.RootName)).AppendLine("' is missing a case child element.\");");
            b.AppendLine("    r.ReadEndElement();");
            b.AppendLine("    return __res;");
        }
        else // DiscriminatorAttribute (1)
        {
            if (plan.DiscriminatorAttributeName is not null)
            {
                string discNs = plan.DiscriminatorNamespace ?? "";
                b.Append("    string __discLocal = ").Append(Literal(plan.DiscriminatorAttributeName)).Append("; string __discNs = ").Append(Literal(discNs)).AppendLine(";");
            }
            else
            {
                string defaultDiscNs = plan.DiscriminatorNamespace ?? DefaultPolyDiscriminatorNamespace;
                b.Append("    string __discLocal = \"type\"; string __discNs = Options.UseXsiTypeDiscriminator ? \"http://www.w3.org/2001/XMLSchema-instance\" : ").Append(Literal(defaultDiscNs)).AppendLine(";");
            }
            b.AppendLine("    string? __tok = __discNs.Length > 0 ? r.GetAttribute(__discLocal, __discNs) : r.GetAttribute(__discLocal);");
            b.Append("    if (string.IsNullOrEmpty(__tok)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Union '\" + typeof(").Append(full).AppendLine(") + \"' requires discriminator attribute '\" + __discLocal + \"'.\");");
            b.AppendLine("    var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");

            for (int ci = 0; ci < plan.Cases.Length; ci++)
            {
                var c = plan.Cases[ci];
                ITypeSymbol actualCase = UnwrapNullable(coreAssembly, c.NonNullCaseType);
                b.Append(ci == 0 ? "    if (" : "    else if (").Append("string.Equals(__tok, ").Append(Literal(c.XmlName)).AppendLine(", __cmp)) {");
                if (IsByteArray(actualCase))
                {
                    b.AppendLine("        __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __discLocal, __discNs);");
                    b.Append("        return new ").Append(full).AppendLine("(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r));");
                }
                else if (actualCase is INamedTypeSymbol scalarCase && IsReadSupportedScalarOrEnum(coreAssembly, scalarCase, contextType))
                {
                    b.AppendLine("        __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __discLocal, __discNs);");
                    if (scalarCase.SpecialType == SpecialType.System_String)
                        b.Append("        return new ").Append(full).AppendLine("(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r));");
                    else
                    {
                        b.Append("        return new ").Append(full).Append('(');
                        EmitCoreReadDirectScalarExpr(b, coreAssembly, scalarCase, readerVar: "r");
                        b.AppendLine(");");
                    }
                }
                else
                {
                    INamedTypeSymbol child = NormalizeTupleNamedType((INamedTypeSymbol)actualCase);
                    b.Append("        return new ").Append(full).Append("(__ReadCore_").Append(FastMethodName(child))
                        .Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg)
                        .AppendLine(", true, __discLocal, __discNs));");
                }
                b.AppendLine("    }");
            }
            b.Append("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown union discriminator '\" + __tok + \"' for '\" + typeof(").Append(full).AppendLine(") + \"'.\");");
            b.AppendLine("    return default!;");
        }
        b.AppendLine("}");
    }
}
