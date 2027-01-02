using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    // Namespaces in XML binds this prefix implicitly and forbids aliases.
    // This permits a literal qualified name in the byte reader and writer.
    private const string ReservedXmlNamespace = "http://www.w3.org/XML/1998/namespace";

    private static bool IsXmlLanguage(IAssemblySymbol coreAssembly, INamedTypeSymbol model, IPropertySymbol property, int contextPropertyNamingPolicy = 0) =>
        property.Type.SpecialType == SpecialType.System_String &&
        string.Equals(ResolveGeneratedPropertyName(coreAssembly, model, property, contextPropertyNamingPolicy), "lang", StringComparison.Ordinal) &&
        string.Equals(GetNamespace(coreAssembly, property), ReservedXmlNamespace, StringComparison.Ordinal);

    private static string FastAttributeName(IAssemblySymbol coreAssembly, INamedTypeSymbol model, IPropertySymbol property, int contextPropertyNamingPolicy = 0) =>
        IsXmlLanguage(coreAssembly, model, property, contextPropertyNamingPolicy)
            ? "xml:lang"
            : ResolveGeneratedPropertyName(coreAssembly, model, property, contextPropertyNamingPolicy);

    private static bool CanGenerateIgnoreCondition(int? effCond) =>
        effCond is null or 0 or 2 or 3 or 4 or 5;

    // Emits a one-pass deserializer for each model whose entire type graph is supported by the fast
    // path (scalars, nested objects, arrays, and List<T> collections). Returns the supported models so
    // Generate can emit the TryDeserialize override; reports a warning for each unsupported model.
    // See issue #279.
    private static bool CanEmitFastBase64Read(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastBase64Read", static asm =>
        {
            var reader = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TryReadBase64").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out &&
                IsByteArray(m.Parameters[0].Type));
        });

    private static List<INamedTypeSymbol> ComputeReadSupportedModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models, bool contextInferClosed = false, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0, INamedTypeSymbol? contextType = null, Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null, Dictionary<INamedTypeSymbol, string>? bailoutReasons = null)
    {
        bool fastBase64 = CanEmitFastBase64Read(coreAssembly);
        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            var reason = IsReadLocallySupportedModel(coreAssembly, module, modelSet, model, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans);
            if (reason is null)
                supported.Add(model);
            else
                bailoutReasons?.TryAdd(model, reason);
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var model in supported.ToArray())
            {
                if (!AreAllReadReferencedModelsEligible(coreAssembly, module, model, supported, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans, unionPlans, out INamedTypeSymbol? ineligibleChild))
                {
                    supported.Remove(model);
                    if (bailoutReasons is not null && ineligibleChild is not null && !bailoutReasons.ContainsKey(model))
                        bailoutReasons[model] = FormatCascadedBailoutReason(ineligibleChild, bailoutReasons);
                    changed = true;
                }
            }
        }
        return [.. models.Where(m => supported.Contains(m))];
    }

    private static bool AreAllReadReferencedModelsEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> supported,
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
                var leaves = new List<ITypeSymbol>(1);
                CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawChildNamed)
                    {
                        INamedTypeSymbol childNamed = NormalizeTupleNamedType(rawChildNamed);
                        if (IsFastEligibleModelKind(coreAssembly, module, childNamed) &&
                            !IsReadSupportedScalarOrEnum(coreAssembly, childNamed, contextType) && !supported.Contains(childNamed))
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
            if (elem.IsIgnoredWhenReading || elem.IsLeafConverter)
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
                        !IsReadSupportedScalarOrEnum(coreAssembly, childNamed, contextType) && !supported.Contains(childNamed))
                    {
                        ineligibleChild = childNamed;
                        return false;
                    }
                }
            }
        }
        return true;
    }

    private static bool HasXmlOnCallback(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasXmlOnCallback;

    private static IPropertySymbol? GetTextMember(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).TextMember;

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    private static string? IsReadLocallySupportedModel(IAssemblySymbol coreAssembly, IModuleSymbol module, HashSet<INamedTypeSymbol> modelSet,
        INamedTypeSymbol model, bool fastBase64, bool contextInferClosed = false, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0, INamedTypeSymbol? contextType = null, Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (IsCSharpUnion(module, model))
        {
            if (unionPlans is null || !unionPlans.TryGetValue(model, out var unionPlan))
                return "model is an unsupported C# union";
            return IsUnionReadLocallySupported(coreAssembly, module, modelSet, model, unionPlan, fastBase64, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, polyPlans);
        }
        PolymorphicPlan? polyPlan = null;
        bool isPoly = polyPlans is not null && polyPlans.TryGetValue(model, out polyPlan);
        if (isPoly)
        {
            if (!CoreAssemblyCache.Get(coreAssembly).CanEmitPolymorphicFastRead)
                return "polymorphic fast read unsupported on this CoreXml";
            for (int i = 0; i < polyPlan!.DerivedEntries.Length; i++)
            {
                var de = polyPlan.DerivedEntries[i];
                if (!modelSet.Contains(de.DerivedType) || !CoreXml.Internal.XmlNameCharacters.IsNCName(de.Token) ||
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
        if (HasUnsupportedIncludedMembersForFastPath(coreAssembly, model, isRead: true)) return "model has unsupported XmlIncludeMember";
        if (HasAnyP7FFeature(coreAssembly, module, model, contextPropertyNamingPolicy,
            allowExtendedNumerics: CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastReadScalars,
            allowFastNamingAndIgnore: true,
            allowLeafConverters: CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge,
            allowFastDefaultValues: true,
            allowChoices: CoreAssemblyCache.Get(coreAssembly).CanEmitChoiceFastRead,
            allowComplexArrayRules: CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastRead)) return "model uses P7F naming/ignore/converter/extension/numeric contracts";
        if (!IsFastEligibleModelKind(coreAssembly, module, model) || model.IsAbstract || model.TypeKind == TypeKind.Interface ||
            IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType) ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return "model is not an accessible non-abstract concrete class or supported struct";
        var rootNs = GetRootNamespace(coreAssembly, model);
        if (IsUnsupportedFastNamespace(rootNs))
            return "model has an unsupported root namespace";
        var ctorPlan = AnalyzeFastReadConstruction(coreAssembly, module, model, contextPreserveInitOnly);
        if (ctorPlan.Kind == FastReadConstructionKind.Unsupported)
            return "model does not have a supported fast-read construction plan";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        if (IsGenericValueTupleMetadataName(model))
        {
            foreach (var vtField in GetValueTupleFields(model))
            {
                var tr = IsReadLocallySupportedType(coreAssembly, module, modelSet, vtField.Type, fastBase64, contextType);
                if (tr is not null) return $"field '{vtField.Name}' type is unsupported: {tr}";
            }
            return null;
        }
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        bool canSkip = CanEmitTrySkipElement(coreAssembly);
        var mappedFields = GetFastFieldsForModel(coreAssembly, model);
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (ReadableProperties(coreAssembly, model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
                mappedFields.Any(f => GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) != 1))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (IsShadowedByDerivedMember(model, textMember) && !IsAccessibleTypeTree(textMember.ContainingType, contextType))
                return $"property '{textMember.Name}' declaring type is not accessible";
            bool textCtorBound = ctorPlan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && ConstructorBound(ctorPlan.Constructor, textMember);
            bool textInitMember = ctorPlan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && ctorPlan.Initializers.Contains(textMember, SymbolEqualityComparer.Default);
            if (!textCtorBound)
            {
                if (textMember.SetMethod is null) return $"property '{textMember.Name}' has no setter";
                if (textMember.SetMethod.DeclaredAccessibility != Accessibility.Public) return $"property '{textMember.Name}' has a non-public setter";
                if (textMember.SetMethod.IsInitOnly && !ctorPlan.UsesUnsafeInitSetters && !textInitMember)
                    return $"property '{textMember.Name}' is init-only";
            }
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (GetCreationHandling(coreAssembly, textMember) is not null) return $"property '{textMember.Name}' has creation handling";
            int? textEffCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, textMember, isText: true, IsEffectivelyRequired(coreAssembly, module, model, textMember, contextPreserveInitOnly), typeIgnore);
            if (textEffCond is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, textMember, "Text") is { } textArrayItemError) return textArrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, textMember, "Text") is { } textUnwrappedError) return textUnwrappedError;
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            bool textIsByteArray = fastBase64 && tt is IArrayTypeSymbol textArr && IsByteArray(textArr);
            if (!textIsByteArray && !(tt is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue; // ignored member: not part of the serialized shape
            if (string.Equals(kind, "Text", StringComparison.Ordinal)) continue; // text member validated above
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !string.Equals(kind, "Attribute", StringComparison.Ordinal)) return $"property '{p.Name}' is not an element or attribute member";
            if (string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnsupportedFastNamespace(GetNamespace(coreAssembly, p)))
                return $"property '{p.Name}' has an unsupported namespace";
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal) && GetNamespace(coreAssembly, p).Length != 0 && !IsXmlLanguage(coreAssembly, model, p, contextPropertyNamingPolicy)) return $"property '{p.Name}' has a namespace";
            if (GetCreationHandling(coreAssembly, p) is not null) return $"property '{p.Name}' has creation handling";
            bool isRequired = IsEffectivelyRequired(coreAssembly, module, model, p, contextPreserveInitOnly);
            int? effCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, p, isText: false, isRequired, typeIgnore);
            if (!CanGenerateIgnoreCondition(effCond)) return $"property '{p.Name}' has an ignore condition";
            bool isCtorBound = ctorPlan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && ConstructorBound(ctorPlan.Constructor, p);
            bool isInitMember = ctorPlan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && ctorPlan.Initializers.Contains(p, SymbolEqualityComparer.Default);
            bool isIgnoredOnRead = effCond == 5;
            if (isIgnoredOnRead)
            {
                if (isCtorBound || isInitMember)
                    return $"property '{p.Name}' cannot combine WhenReading with constructor or initializer binding";
                if (string.Equals(kind, "Element", StringComparison.Ordinal) && !canSkip)
                    return $"property '{p.Name}' requires TrySkipElement for WhenReading";
                continue;
            }
            if (IsShadowedByDerivedMember(model, p) && !IsAccessibleTypeTree(p.ContainingType, contextType))
                return $"property '{p.Name}' declaring type is not accessible";
            if (!isCtorBound)
            {
                if (p.SetMethod is null) return $"property '{p.Name}' has no setter";
                if (p.SetMethod.DeclaredAccessibility != Accessibility.Public) return $"property '{p.Name}' has a non-public setter";
                if (p.SetMethod.IsInitOnly && !ctorPlan.UsesUnsafeInitSetters && !isInitMember)
                    return $"property '{p.Name}' is init-only";
            }
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (string.Equals(kind, "Element", StringComparison.Ordinal) &&
                TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out var propChoicePlan, out _) && propChoicePlan is not null)
            {
                var choiceFm = BuildFastPropertyMember(coreAssembly, module, model, p, kind, typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy);
                var chErr = IsChoiceReadLocallySupported(coreAssembly, module, modelSet, model, choiceFm, ctorPlan, fastBase64, contextType);
                if (chErr is not null) return $"property '{p.Name}' choice unsupported: {chErr}";
                continue;
            }
            var pArrFacts = PropertyFactsCache.Get(p, coreAssembly);
            if (string.Equals(kind, "Element", StringComparison.Ordinal) && (!pArrFacts.ArrayIsNullable || HasComplexArrayItemRules(pArrFacts.ArrayItemRules)))
            {
                if (GetUnwrappedCollectionError(coreAssembly, module, p, kind) is { } complexUnwrappedErr) return complexUnwrappedErr;
                var arrFm = BuildFastPropertyMember(coreAssembly, module, model, p, kind, typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy);
                var arrErr = IsComplexArrayReadLocallySupported(coreAssembly, module, modelSet, arrFm, fastBase64, contextType);
                if (arrErr is not null) return $"property '{p.Name}' complex array unsupported: {arrErr}";
                continue;
            }
            if (GetArrayItemError(coreAssembly, module, p, kind) is { } arrayItemError) return arrayItemError;
            if (GetUnwrappedCollectionError(coreAssembly, module, p, kind) is { } unwrappedError) return unwrappedError;
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType)))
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
            var tr = IsReadLocallySupportedType(coreAssembly, module, modelSet, p.Type, fastBase64, contextType);
            if (tr is not null) return $"property '{p.Name}' type is unsupported: {tr}";
        }
        foreach (var f in mappedFields)
        {
            int? fCond = GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _);
            if (fCond == 1) continue;
            if (!CanGenerateIgnoreCondition(fCond)) return $"field '{f.Name}' has an ignore condition";
            if (IsUnsupportedFastNamespace(IsExplicitlyIncludedField(coreAssembly, f) ? IncludedFieldNamespace(coreAssembly, f) : FieldNamespace(coreAssembly, f)))
                return $"field '{f.Name}' has an unsupported namespace";
            if (fCond == 5)
            {
                if (!canSkip) return $"field '{f.Name}' requires TrySkipElement for WhenReading";
                continue;
            }
            if (f.IsReadOnly || f.DeclaredAccessibility != Accessibility.Public)
                return $"field '{f.Name}' is not a public writable field";
            if (IsShadowedByDerivedField(model, f) && !IsAccessibleTypeTree(f.ContainingType, contextType))
                return $"field '{f.Name}' declaring type is not accessible";
            if (IsObsolete(f)) return $"field '{f.Name}' is obsolete";
            if (IsExplicitlyIncludedField(coreAssembly, f) &&
                TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out var fieldChoicePlan, out _) && fieldChoicePlan is not null)
            {
                var choiceFm = BuildFastFieldMember(coreAssembly, module, model, f, typeIgnore, contextPropertyNamingPolicy, isIncluded: IsExplicitlyIncludedField(coreAssembly, f));
                var chErr = IsChoiceReadLocallySupported(coreAssembly, module, modelSet, model, choiceFm, ctorPlan, fastBase64, contextType);
                if (chErr is not null) return $"field '{f.Name}' choice unsupported: {chErr}";
                continue;
            }
            var fArrRules = GetMemberArrayItemRules(coreAssembly, f);
            if (!GetFieldArrayNullability(coreAssembly, f) || HasComplexArrayItemRules(fArrRules))
            {
                var arrFm = BuildFastFieldMember(coreAssembly, module, model, f, typeIgnore, contextPropertyNamingPolicy, isIncluded: IsExplicitlyIncludedField(coreAssembly, f));
                var arrErr = IsComplexArrayReadLocallySupported(coreAssembly, module, modelSet, arrFm, fastBase64, contextType);
                if (arrErr is not null) return $"field '{f.Name}' complex array unsupported: {arrErr}";
                continue;
            }
            if (GetFieldArrayItem(coreAssembly, f, out var fItemName, out var fItemNs))
            {
                if (!CanEmitCollectionItemMetadata(coreAssembly))
                    return $"field '{f.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
                if (!TryClassifyFastCollection(coreAssembly, module, f.Type, out _, out _))
                    return $"field '{f.Name}' has XmlArrayItem on a non-collection field";
                if (fItemName is not null && !CoreXml.Internal.XmlNameCharacters.IsNCName(fItemName))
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
            var tr = IsReadLocallySupportedType(coreAssembly, module, modelSet, f.Type, fastBase64, contextType);
            if (tr is not null) return $"field '{f.Name}' type is unsupported: {tr}";
        }
        return null;
    }

    private enum FastCollectionKind
    {
        None = 0,
        Array = 1,
        ExactList = 2,
        ListInterface = 3,
        ObjectModelCollection = 4,
        HashSet = 5,
        ImmutableArray = 6,
        ReadOnlyCollection = 7,
        FrozenSet = 8,
    }

    private enum FastDictionaryKind
    {
        None = 0,
        ExactDictionary = 1,
        DictionaryInterface = 2,
        ReadOnlyDictionaryInterface = 3,
        FrozenDictionary = 4,
        ImmutableDictionary = 5,
    }

    private static bool TryClassifyFastDictionary(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        out FastDictionaryKind kind,
        out ITypeSymbol valueType)
    {
        _ = coreAssembly;
        if (type is INamedTypeSymbol named && TryClassifyNamedDictionaryType(module, named, out kind))
        {
            valueType = named.TypeArguments[1];
            return true;
        }
        kind = FastDictionaryKind.None;
        valueType = null!;
        return false;
    }

    private static bool TryClassifyNamedDictionaryType(IModuleSymbol module, INamedTypeSymbol named, out FastDictionaryKind kind)
    {
        if (!named.IsGenericType || named.TypeArguments.Length != 2 || named.TypeArguments[0].SpecialType != SpecialType.System_String)
        {
            kind = FastDictionaryKind.None;
            return false;
        }
        var orig = named.OriginalDefinition;
        var modCache = ModuleTypeCache.Get(module);
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.Dictionary`2"))
        {
            kind = FastDictionaryKind.ExactDictionary;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.IDictionary`2"))
        {
            kind = FastDictionaryKind.DictionaryInterface;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.IReadOnlyDictionary`2"))
        {
            kind = FastDictionaryKind.ReadOnlyDictionaryInterface;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Frozen.FrozenDictionary`2"))
        {
            kind = FastDictionaryKind.FrozenDictionary;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Immutable.ImmutableDictionary`2"))
        {
            kind = FastDictionaryKind.ImmutableDictionary;
            return true;
        }
        kind = FastDictionaryKind.None;
        return false;
    }

    private static bool TryClassifyFastCollection(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        out FastCollectionKind kind,
        out ITypeSymbol itemType)
    {
        var unwrapped = UnwrapNullable(coreAssembly, type);
        if (unwrapped is IArrayTypeSymbol array)
        {
            if (array.IsSZArray && !IsByteArray(array))
            {
                kind = FastCollectionKind.Array;
                itemType = array.ElementType;
                return true;
            }
            kind = FastCollectionKind.None;
            itemType = null!;
            return false;
        }
        if (unwrapped is INamedTypeSymbol named && TryClassifyNamedCollectionType(module, named, out kind))
        {
            itemType = named.TypeArguments[0];
            return true;
        }
        kind = FastCollectionKind.None;
        itemType = null!;
        return false;
    }

    private static bool TryClassifyNamedCollectionType(IModuleSymbol module, INamedTypeSymbol named, out FastCollectionKind kind)
    {
        if (!named.IsGenericType || named.TypeArguments.Length != 1)
        {
            kind = FastCollectionKind.None;
            return false;
        }
        var orig = named.OriginalDefinition;
        var modCache = ModuleTypeCache.Get(module);
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.List`1"))
        {
            kind = FastCollectionKind.ExactList;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.IList`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.IReadOnlyList`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.ICollection`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.IEnumerable`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.IReadOnlyCollection`1"))
        {
            kind = FastCollectionKind.ListInterface;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.ObjectModel.Collection`1"))
        {
            kind = FastCollectionKind.ObjectModelCollection;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Generic.HashSet`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.ISet`1")
            || modCache.IsFrameworkType(orig, "System.Collections.Generic.IReadOnlySet`1"))
        {
            kind = FastCollectionKind.HashSet;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Immutable.ImmutableArray`1"))
        {
            kind = FastCollectionKind.ImmutableArray;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.ObjectModel.ReadOnlyCollection`1"))
        {
            kind = FastCollectionKind.ReadOnlyCollection;
            return true;
        }
        if (modCache.IsFrameworkType(orig, "System.Collections.Frozen.FrozenSet`1"))
        {
            kind = FastCollectionKind.FrozenSet;
            return true;
        }
        kind = FastCollectionKind.None;
        return false;
    }

    private static bool CanUseImmutableCollectionsMarshal(IModuleSymbol module) =>
        ModuleTypeCache.Get(module).GetUniqueFrameworkType("System.Runtime.InteropServices.ImmutableCollectionsMarshal") is not null &&
        module.ContainingAssembly.GetTypeByMetadataName("System.Runtime.InteropServices.ImmutableCollectionsMarshal") is null;

    private static string? IsReadLocallySupportedType(IAssemblySymbol coreAssembly, IModuleSymbol module, HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol type, bool fastBase64, INamedTypeSymbol? contextType = null)
    {
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            return IsReadLocallySupportedCollectionItem(coreAssembly, module, modelSet, itemType, fastBase64, contextType);
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var dictValType))
        {
            if (!CoreAssemblyCache.Get(coreAssembly).CanEmitDictionaryEntryKeyFastRead)
                return "dictionary fast read requires FastXmlReader.TryReadDictionaryEntryKey";
            return IsReadLocallySupportedDictionaryValue(coreAssembly, module, modelSet, dictValType, fastBase64, nestingDepth: 0, contextType);
        }
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (IsByteArray(array))
                return fastBase64 ? null : "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return "array type '" + type.ToDisplayString() + "' is not a supported one-dimensional SZ array";
        }
        if (type is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (IsReadSupportedScalarOrEnum(coreAssembly, named, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "type '" + type.ToDisplayString() + "' (metadataName=" + (type is INamedTypeSymbol n ? n.MetadataName : "<none>") + ") is not a supported scalar, collection, or registered model";
    }

    private static ITypeSymbol UnwrapNullable(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        // Use the compiler-recognized SpecialType so only the real System.Nullable<T> is unwrapped;
        // a name/namespace match would wrongly accept a user struct named Nullable (see NestedContainer).
        if (IsNullableValueType(type) && type is INamedTypeSymbol nullable)
            return nullable.TypeArguments[0];
        return type;
    }

    /// <summary>Derives a unique C# identifier from a model's fully-qualified name so same-simple-name models in different
    /// namespaces each get a distinct generated method name.</summary>
    private static string FastMethodName(INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).FastMethodName;

    /// <summary>Collection element types: scalars (including Nullable&lt;T&gt; and byte[]), fast enums (including Nullable&lt;TEnum&gt;), or registered models.</summary>
    private static string? IsReadLocallySupportedCollectionItem(IAssemblySymbol coreAssembly, IModuleSymbol module, HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol itemType, bool fastBase64, INamedTypeSymbol? contextType = null)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            return fastBase64 ? null : "byte[] collection item is not supported without TryReadBase64";
        if (unwrapped is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (IsReadSupportedScalarOrEnum(coreAssembly, named, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "collection item type '" + itemType.ToDisplayString() + "' is not a supported scalar or registered model";
    }

    private static string? IsReadLocallySupportedDictionaryValue(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> modelSet,
        ITypeSymbol valueType,
        bool fastBase64,
        int nestingDepth,
        INamedTypeSymbol? contextType = null)
    {
        if (nestingDepth > MaxNestedFastDictionaryValueDepth)
            return "dictionary value nesting exceeds fast-path depth limit";
        if (TryClassifyFastCollection(coreAssembly, module, valueType, out _, out var colItem))
            return IsReadLocallySupportedCollectionItem(coreAssembly, module, modelSet, colItem, fastBase64, contextType);
        if (TryClassifyFastDictionary(coreAssembly, module, valueType, out _, out var innerVal))
            return IsReadLocallySupportedDictionaryValue(coreAssembly, module, modelSet, innerVal, fastBase64, nestingDepth + 1, contextType);
        var unwrapped = UnwrapNullable(coreAssembly, valueType);
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            return fastBase64 ? null : "byte[] dictionary value is not supported without TryReadBase64";
        if (unwrapped is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (IsReadSupportedScalarOrEnum(coreAssembly, named, contextType)) return null;
            if (IsFastEligibleModelKind(coreAssembly, module, named) && modelSet.Contains(named))
                return null;
        }
        return "dictionary value type '" + valueType.ToDisplayString() + "' is not supported by fast read";
    }

    private static readonly System.Buffers.SearchValues<char> s_xmlAttrEscapeChars = System.Buffers.SearchValues.Create("&\"<>\r\n\t");

    /// <summary>XML-escape the characters that are significant inside an attribute value (a namespace URI).</summary>
    private static string EscapeXmlAttribute(string s)
    {
        int first = s.AsSpan().IndexOfAny(s_xmlAttrEscapeChars);
        if (first < 0)
            return s;

        ReadOnlySpan<char> src = s.AsSpan();
        int extra = 0;
        for (int i = first; i < src.Length; i++)
        {
            extra += src[i] switch
            {
                '&' or '\r' or '\n' or '\t' => 4,
                '"' => 5,
                '<' or '>' => 3,
                _ => 0,
            };
        }

        return string.Create(src.Length + extra, (s, first), static (dst, state) =>
        {
            ReadOnlySpan<char> input = state.s.AsSpan();
            input[..state.first].CopyTo(dst);
            int w = state.first;
            for (int i = state.first; i < input.Length; i++)
            {
                switch (input[i])
                {
                    case '&': "&amp;".CopyTo(dst[w..]); w += 5; break;
                    case '"': "&quot;".CopyTo(dst[w..]); w += 6; break;
                    case '<': "&lt;".CopyTo(dst[w..]); w += 4; break;
                    case '>': "&gt;".CopyTo(dst[w..]); w += 4; break;
                    case '\r': "&#xD;".CopyTo(dst[w..]); w += 5; break;
                    case '\n': "&#xA;".CopyTo(dst[w..]); w += 5; break;
                    case '\t': "&#x9;".CopyTo(dst[w..]); w += 5; break;
                    default: dst[w++] = input[i]; break;
                }
            }
        });
    }

    /// <summary>C# string literal for a self-closing xsi:nil element, matching the reflection writer's byte-for-byte output.
    /// When the element belongs to a namespace the default-namespace declaration is appended after the xsi declaration,
    /// in the same order the reflection writer emits it.</summary>
    private static string NilElementLiteral(string name, string? ns = null) =>
        Literal("<" + name + " xsi:nil=" + (char)34 + "true" + (char)34 + " xmlns:xsi=" + (char)34 + "http://www.w3.org/2001/XMLSchema-instance" + (char)34 +
            (ns is null ? "" : " xmlns=\"" + EscapeXmlAttribute(ns) + "\"") + " />");

    /// <summary>Emit a self-closing xsi:nil element for a null member, declaring the element's namespace only when it
    /// differs from the parent's, matching the reflection writer.</summary>
    private static string Utf8BytesExpr(string value, bool supportsUtf8Literals)
    {
        if (supportsUtf8Literals) return Literal(value) + "u8";
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length == 0) return "global::System.ReadOnlySpan<byte>.Empty";
        return "new byte[] { " + string.Join(", ", bytes) + " }";
    }

    private static string TagEqualsExpr(string varName, string xmlName, bool supportsUtf8Literals) =>
        supportsUtf8Literals
            ? "global::System.MemoryExtensions.SequenceEqual(" + varName + ", " + Literal(xmlName) + "u8)"
            : "global::CoreXml.Internal.FastXmlReader.IsName(" + varName + ", " + Literal(xmlName) + ")";

    private static string TagEqualsIgnoreCaseExpr(string varName, string xmlName, bool supportsUtf8Literals) =>
        supportsUtf8Literals
            ? "global::CoreXml.Internal.FastXmlReader.IsNameIgnoreCase(" + varName + ", " + Literal(xmlName) + "u8)"
            : "global::CoreXml.Internal.FastXmlReader.IsNameIgnoreCase(" + varName + ", " + Literal(xmlName) + ")";

    private static void EmitNilElement(SourceWriter w, string xmlName, string? childNs, INamedTypeSymbol model, HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals)
    {
        if (nsModels.Contains(model))
            w.WriteIndented($"if ({NamespaceCondition(childNs)}) sb.Write({Utf8BytesExpr(NilElementText(xmlName, childNs ?? ""), supportsUtf8Literals)}); else sb.Write({Utf8BytesExpr(NilElementText(xmlName), supportsUtf8Literals)});");
        else
            w.WriteIndented($"sb.Write({Utf8BytesExpr(NilElementText(xmlName), supportsUtf8Literals)});");
    }

    private static string NilElementText(string name, string? ns = null) =>
        "<" + name + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" +
        (ns is null ? "" : " xmlns=\"" + EscapeXmlAttribute(ns) + "\"") + " />";

    private static bool CanEmitExtendedWriteScalars(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitExtendedWriteScalars", static asm =>
        {
            var buf = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer");
            if (buf is not INamedTypeSymbol bufType) return false;
            var paramTypes = bufType.GetMembers("WriteFormat").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1)
                .Select(m => m.Parameters[0].Type)
                .ToArray();
            return paramTypes.Any(t => t.SpecialType == SpecialType.System_Int64) &&
                   paramTypes.Any(t => t.SpecialType == SpecialType.System_Single) &&
                   paramTypes.Any(t => t.SpecialType == SpecialType.System_Decimal) &&
                   paramTypes.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "DateTime")) &&
                   paramTypes.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "DateTimeOffset")) &&
                   paramTypes.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "TimeSpan")) &&
                   paramTypes.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "Guid"));
        });

    private static bool CanEmitTrySkipElement(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySkipElement", static asm =>
        {
            var reader = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TrySkipElement").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments.Length: 1 } span &&
                BindingCache.HasMetadataName(span.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        });

    private static bool CanEmitSupportsFastDeserialize(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitSupportsFastDeserialize", static asm =>
        {
            var ctx = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.XmlSerializerContext");
            if (ctx is not INamedTypeSymbol ctxType) return false;
            return ctxType.GetMembers("SupportsFastDeserialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Protected &&
                m.Parameters.Length == 0 && m.ReturnType.SpecialType == SpecialType.System_Boolean);
        });

    private static bool CanEmitFastScalarReads(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastScalarReads", static asm =>
        {
            var reader = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TryReadInt32").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_Int32);
        });

    private static string? TryGetFastScalarReaderMethod(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is not INamedTypeSymbol named) return null;
        switch (named.SpecialType)
        {
            case SpecialType.System_Int32: return "TryReadInt32";
            case SpecialType.System_Int64: return "TryReadInt64";
            case SpecialType.System_Boolean: return "TryReadBoolean";
            case SpecialType.System_Double: return "TryReadDouble";
            case SpecialType.System_Single: return "TryReadFloat";
            case SpecialType.System_Decimal: return "TryReadDecimal";
            case SpecialType.System_DateTime: return "TryReadDateTime";
        }
        if (BindingCache.HasMetadataName(named, "System", "Guid")) return "TryReadGuid";
        if (BindingCache.HasMetadataName(named, "System", "DateTimeOffset")) return "TryReadDateTimeOffset";

        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.CanEmitQNameFastRead)
        {
            if (cache.IsXmlQualifiedNameType(named)) return "TryReadQualifiedName";
            if (cache.IsXmlExpandedNameType(named)) return "TryReadExpandedName";
        }
        if (cache.CanEmitModernBclFastReadScalars)
        {
            if (cache.IsBigIntegerType(named)) return "TryReadBigInteger";
            if (cache.IsRuneType(named)) return "TryReadRune";
            if (cache.IsIPAddressType(named)) return "TryReadIPAddress";
            if (cache.IsIPNetworkType(named)) return "TryReadIPNetwork";
            if (cache.IsIPEndPointType(named)) return "TryReadIPEndPoint";
            if (cache.IsTimeZoneInfoType(named)) return "TryReadTimeZoneInfo";
            if (cache.IsCultureInfoType(named)) return "TryReadCultureInfo";
            if (cache.IsComplexType(named)) return "TryReadComplex";
            if (cache.IsArraySegmentByteType(named)) return "TryReadArraySegmentByte";
        }
        if (!cache.CanEmitExtendedFastReadScalars) return null;
        switch (named.SpecialType)
        {
            case SpecialType.System_Byte: return "TryReadByte";
            case SpecialType.System_SByte: return "TryReadSByte";
            case SpecialType.System_Int16: return "TryReadInt16";
            case SpecialType.System_UInt16: return "TryReadUInt16";
            case SpecialType.System_UInt32: return "TryReadUInt32";
            case SpecialType.System_UInt64: return "TryReadUInt64";
            case SpecialType.System_Char: return "TryReadChar";
        }
        if (cache.IsXmlHexBinaryType(named)) return "TryReadHexBinary";
        if (cache.IsMemoryByteType(named)) return "TryReadMemoryByte";
        if (cache.IsReadOnlyMemoryByteType(named)) return "TryReadReadOnlyMemoryByte";
        if (cache.IsVersionType(named)) return "TryReadVersion";
        if (cache.IsNet11ExtendedNumeric(named))
            return "TryReadExtendedNumeric<" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">";
        if (named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return named.MetadataName switch
            {
                "TimeSpan" => "TryReadTimeSpan",
                "Half" => "TryReadHalf",
                "Int128" => "TryReadInt128",
                "UInt128" => "TryReadUInt128",
                "DateOnly" => "TryReadDateOnly",
                "TimeOnly" => "TryReadTimeOnly",
                _ => null,
            };
        }
        return null;
    }

    private static bool CanEmitPendingBuffer(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Internal.PendingBuffer`1") is INamedTypeSymbol;

    private static HashSet<INamedTypeSymbol> ComputeStructPendingModels(
        IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> readModels, bool canPendingBuffer,
        bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        var structModels = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in readModels)
        {
            if (activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(m)) continue;
            if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
            {
                if (up.Cases.Length > 16) continue;
                if (!CanReachSelfInStructLayout(coreAssembly, module, m, readSet, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans))
                    structModels.Add(m);
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            if (GetTextMember(coreAssembly, m) is null)
            {
                var elems = GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                int fieldBudget = elems.Length;
                for (int ei = 0; ei < elems.Length; ei++)
                {
                    if (elems[ei].ChoicePlan is { IsCollection: false } cp)
                        fieldBudget += cp.Branches.Length;
                }
                if (fieldBudget > 16) continue;
            }
            if (!CanReachSelfInStructLayout(coreAssembly, module, m, readSet, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans))
                structModels.Add(m);
        }
        return structModels;
    }

    private static bool CanReachSelfInStructLayout(
        IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol start, HashSet<INamedTypeSymbol> readSet, bool canPendingBuffer,
        bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        _ = canPendingBuffer;
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var stack = new Stack<INamedTypeSymbol>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(cur, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    var leaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        var t = UnwrapNullable(coreAssembly, leaves[li]);
                        if (t is INamedTypeSymbol rawNested)
                        {
                            INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
                            if (IsFastEligibleModelKind(coreAssembly, module, nested) && readSet.Contains(nested))
                            {
                                if (SymbolEqualityComparer.Default.Equals(nested, start)) return true;
                                if (visited.Add(nested)) stack.Push(nested);
                            }
                        }
                    }
                }
                continue;
            }
            if (activePolyReadPlans is not null && activePolyReadPlans.TryGetValue(cur, out var pp))
            {
                for (int di = 0; di < pp.DerivedEntries.Length; di++)
                {
                    var dm = pp.DerivedEntries[di].DerivedType;
                    if (readSet.Contains(dm))
                    {
                        if (SymbolEqualityComparer.Default.Equals(dm, start)) return true;
                        if (visited.Add(dm)) stack.Push(dm);
                    }
                }
            }
            if (IsAbstractOrInterface(cur)) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, cur, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                var leaves = new List<ITypeSymbol>(1);
                CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    var t = UnwrapNullable(coreAssembly, leaves[li]);
                    if (t is INamedTypeSymbol rawNested)
                    {
                        INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
                        if (IsFastEligibleModelKind(coreAssembly, module, nested) && readSet.Contains(nested))
                        {
                            if (SymbolEqualityComparer.Default.Equals(nested, start)) return true;
                            if (visited.Add(nested)) stack.Push(nested);
                        }
                    }
                }
            }
        }
        return false;
    }

    private static bool ComplexArrayMemberNeedsDispose(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol declaredItemType,
        GeneratedArrayItemRule[] rules,
        int nestingLevel,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> readSet,
        bool canPendingBuffer)
    {
        bool anyAtLevel = false;
        for (int i = 0; i < rules.Length; i++)
        {
            var r = rules[i];
            if (r.NestingLevel != nestingLevel) continue;
            anyAtLevel = true;
            ITypeSymbol targetType = r.ItemType ?? declaredItemType;
            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) &&
                TryClassifyFastCollection(coreAssembly, module, targetType, out _, out var subItem))
            {
                if (ComplexArrayMemberNeedsDispose(coreAssembly, module, subItem, rules, nestingLevel + 1, structModels, hasBuffers, readSet, canPendingBuffer))
                    return true;
            }
            else if (TypeNeedsPendingDispose(coreAssembly, module, targetType, structModels, hasBuffers, readSet, canPendingBuffer))
            {
                return true;
            }
        }
        if (!anyAtLevel)
        {
            if (HasAnyRuleAtOrAboveLevel(rules, nestingLevel + 1) &&
                TryClassifyFastCollection(coreAssembly, module, declaredItemType, out _, out var subItem))
                return ComplexArrayMemberNeedsDispose(coreAssembly, module, subItem, rules, nestingLevel + 1, structModels, hasBuffers, readSet, canPendingBuffer);
            return TypeNeedsPendingDispose(coreAssembly, module, declaredItemType, structModels, hasBuffers, readSet, canPendingBuffer);
        }
        return false;
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithBuffers(
        IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer,
        bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var hasBuffers = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (!canPendingBuffer) return hasBuffers;
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in readModels)
            {
                if (hasBuffers.Contains(m)) continue;
                if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                    {
                        if (TypeNeedsPendingDispose(coreAssembly, module, up.Cases[ci].CaseType, structModels, hasBuffers, readSet, canPendingBuffer))
                        {
                            hasBuffers.Add(m);
                            changed = true;
                            break;
                        }
                    }
                    continue;
                }
                if (activePolyReadPlans is not null && activePolyReadPlans.TryGetValue(m, out var pp))
                {
                    bool polyHasBuf = false;
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (readSet.Contains(dm) && hasBuffers.Contains(dm))
                        {
                            hasBuffers.Add(m);
                            changed = true;
                            polyHasBuf = true;
                            break;
                        }
                    }
                    if (polyHasBuf) continue;
                }
                if (IsAbstractOrInterface(m) || GetTextMember(coreAssembly, m) is not null) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                    if (elem.IsChoice)
                    {
                        if (ChoiceMemberNeedsDispose(coreAssembly, module, elem, structModels, hasBuffers, readSet, canPendingBuffer))
                        {
                            hasBuffers.Add(m);
                            changed = true;
                            break;
                        }
                        continue;
                    }
                    if (elem.HasComplexArrayRules && !elem.IsUnwrapped &&
                        TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var arrItemType))
                    {
                        if (ComplexArrayMemberNeedsDispose(coreAssembly, module, arrItemType, elem.ArrayItemRules, 0, structModels, hasBuffers, readSet, canPendingBuffer))
                        {
                            hasBuffers.Add(m);
                            changed = true;
                            break;
                        }
                        continue;
                    }
                    var t = UnwrapNullable(coreAssembly, elem.Type);
                    if (t is INamedTypeSymbol rawNested)
                    {
                        INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
                        if (IsFastEligibleModelKind(coreAssembly, module, nested) && readSet.Contains(nested) && hasBuffers.Contains(nested))
                        {
                            hasBuffers.Add(m);
                            changed = true;
                            break;
                        }
                    }
                    if (TryGetCollectionItemModel(coreAssembly, module, t, readSet) is { } itemModel &&
                        (structModels.Contains(itemModel) || hasBuffers.Contains(itemModel)))
                    {
                        hasBuffers.Add(m);
                        changed = true;
                        break;
                    }
                    if (TryClassifyFastDictionary(coreAssembly, module, elem.Type, out _, out _) &&
                        TypeNeedsPendingDispose(coreAssembly, module, elem.Type, structModels, hasBuffers, readSet, canPendingBuffer))
                    {
                        hasBuffers.Add(m);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return hasBuffers;
    }

    private static bool TypeNeedsPendingDispose(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> readSet,
        bool canPendingBuffer,
        int depth = 0)
    {
        if (!canPendingBuffer || depth > MaxNestedFastDictionaryValueDepth + 2)
            return false;
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var valType))
            return TypeNeedsPendingDispose(coreAssembly, module, valType, structModels, hasBuffers, readSet, canPendingBuffer, depth + 1);
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
        {
            var itemNamed = UnwrapNullable(coreAssembly, itemType);
            return itemNamed is INamedTypeSymbol rawNm &&
                IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) &&
                readSet.Contains(NormalizeTupleNamedType(rawNm)) &&
                (structModels.Contains(NormalizeTupleNamedType(rawNm)) || hasBuffers.Contains(NormalizeTupleNamedType(rawNm)));
        }
        var unwrapped = UnwrapNullable(coreAssembly, type);
        return unwrapped is INamedTypeSymbol rawNested &&
            IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) &&
            readSet.Contains(NormalizeTupleNamedType(rawNested)) && hasBuffers.Contains(NormalizeTupleNamedType(rawNested));
    }

    private static INamedTypeSymbol? TryGetCollectionItemModel(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol unwrappedType, HashSet<INamedTypeSymbol> readSet)
    {
        if (!TryClassifyFastCollection(coreAssembly, module, unwrappedType, out _, out var itemType))
            return null;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        if (itemNamed is INamedTypeSymbol rawNn)
        {
            INamedTypeSymbol nn = NormalizeTupleNamedType(rawNn);
            if (IsFastEligibleModelKind(coreAssembly, module, nn) && readSet.Contains(nn))
                return nn;
        }
        return null;
    }

    private static bool UsesPendingBuffer(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol propType, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer)
    {
        if (!canPendingBuffer) return false;
        if (!TryClassifyFastCollection(coreAssembly, module, propType, out _, out var itemType))
            return false;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        if (itemNamed is INamedTypeSymbol rawNn)
        {
            INamedTypeSymbol nn = NormalizeTupleNamedType(rawNn);
            return IsFastEligibleModelKind(coreAssembly, module, nn) && structModels.Contains(nn);
        }
        return false;
    }

    private static bool CanEmitResolveElementTag(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitResolveElementTag", static asm =>
        {
            var reader = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TryResolveElementTag").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                m.Parameters[0].RefKind == RefKind.None &&
                m.Parameters[0].Type is INamedTypeSymbol span0 &&
                BindingCache.HasMetadataName(span0.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span0.TypeArguments[0].SpecialType == SpecialType.System_Byte &&
                m.Parameters[1].RefKind == RefKind.Out &&
                m.Parameters[1].Type is INamedTypeSymbol span1 &&
                BindingCache.HasMetadataName(span1.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span1.TypeArguments[0].SpecialType == SpecialType.System_Byte &&
                m.Parameters[2].RefKind == RefKind.Out &&
                m.Parameters[2].Type.SpecialType == SpecialType.System_String);
        });

    private static bool CanEmitTryConsumeNilElementBody(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTryConsumeNilElementBody", static asm =>
        {
            var reader = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TryConsumeNilElementBody").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 0);
        });

    private static bool CanEmitTrySerializeBufferWriter(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeBufferWriter", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var buf = core.GetType("CoreXml.Internal.FastUtf8Buffer");
            if (ctx is not INamedTypeSymbol ctxType || buf is not INamedTypeSymbol bufType) return false;
            bool hasCtxMethod = ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                m.Parameters[2].RefKind == RefKind.None &&
                m.Parameters[2].Type is INamedTypeSymbol { Name: "IBufferWriter", TypeArguments.Length: 1 } bw &&
                BindingCache.HasMetadataName(bw.OriginalDefinition, "System.Buffers", "IBufferWriter`1") &&
                bw.TypeArguments[0].SpecialType == SpecialType.System_Byte);
            bool hasBufCopyTo = bufType.GetMembers("CopyTo").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol { Name: "IBufferWriter", TypeArguments.Length: 1 } bw &&
                BindingCache.HasMetadataName(bw.OriginalDefinition, "System.Buffers", "IBufferWriter`1") &&
                bw.TypeArguments[0].SpecialType == SpecialType.System_Byte);
            return hasCtxMethod && hasBufCopyTo;
        });

    private static bool CanEmitTrySerializeStream(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeStream", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var buf = core.GetType("CoreXml.Internal.FastUtf8Buffer");
            if (ctx is not INamedTypeSymbol ctxType || buf is not INamedTypeSymbol bufType) return false;
            bool hasCtxMethod = ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                m.Parameters[2].RefKind == RefKind.None &&
                m.Parameters[2].Type is INamedTypeSymbol st &&
                BindingCache.HasMetadataName(st, "System.IO", "Stream"));
            bool hasBufSpan = bufType.GetMembers("WrittenSpan").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public && p.GetMethod is not null);
            return hasCtxMethod && hasBufSpan;
        });

    private static bool CanEmitTrySerializeToString(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeToString", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var buf = core.GetType("CoreXml.Internal.FastUtf8Buffer");
            if (ctx is not INamedTypeSymbol ctxType || buf is not INamedTypeSymbol bufType) return false;
            bool hasCtxMethod = ctxType.GetMembers("TrySerializeToString").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                m.Parameters[2].RefKind == RefKind.Out &&
                m.Parameters[2].Type.SpecialType == SpecialType.System_String);
            bool hasBufMethod = bufType.GetMembers("ToUtf16String").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_String &&
                m.Parameters.Length == 0);
            return hasCtxMethod && hasBufMethod;
        });

    private static bool IsWriteSupportedScalar(IAssemblySymbol coreAssembly, INamedTypeSymbol named, bool extendedWriteScalars)
    {
        if (named.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or
            SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or
            SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_UInt64 or SpecialType.System_Double)
            return true;
        if (!extendedWriteScalars) return false;
        if (named.SpecialType is SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Decimal)
            return true;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsBaseExtendedFastScalar(named))
            return true;
        if (cache.CanEmitModernBclFastWriteScalars && cache.IsModernBclScalar(named))
            return true;
        if (cache.CanEmitQNameFastWrite && cache.IsQualifiedNameType(named))
            return true;
        return cache.CanEmitExtendedFastWriteScalars && cache.IsExtendedFastScalar(named);
    }

    private static bool IsReadSupportedScalar(IAssemblySymbol coreAssembly, INamedTypeSymbol named)
    {
        if (named.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or
            SpecialType.System_Decimal)
            return true;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsBaseExtendedFastScalar(named))
            return true;
        if (cache.CanEmitModernBclFastReadScalars && CanEmitFastScalarReads(coreAssembly) && cache.IsModernBclScalar(named))
            return true;
        if (cache.CanEmitQNameFastRead && CanEmitFastScalarReads(coreAssembly) && cache.IsQualifiedNameType(named))
            return true;
        return cache.CanEmitExtendedFastReadScalars && cache.IsExtendedFastScalar(named);
    }

    private static string? TryGetModernBclFastScalarTryParseMethod(CoreAssemblyCache cache, INamedTypeSymbol named)
    {
        if (cache.IsBigIntegerType(named)) return "TryParseBigInteger";
        if (cache.IsRuneType(named)) return "TryParseRune";
        if (cache.IsIPAddressType(named)) return "TryParseIPAddress";
        if (cache.IsIPNetworkType(named)) return "TryParseIPNetwork";
        if (cache.IsIPEndPointType(named)) return "TryParseIPEndPoint";
        if (cache.IsTimeZoneInfoType(named)) return "TryParseTimeZoneInfo";
        if (cache.IsCultureInfoType(named)) return "TryParseCultureInfo";
        if (cache.IsComplexType(named)) return "TryParseComplex";
        if (cache.IsArraySegmentByteType(named)) return "TryParseArraySegmentByte";
        return null;
    }

    private static string? TryGetEmptySelfClosingScalarExpr(IAssemblySymbol coreAssembly, ITypeSymbol type, INamedTypeSymbol? contextType = null)
    {
        var unwrapped = UnwrapNullable(coreAssembly, type);
        if (unwrapped.SpecialType == SpecialType.System_String)
            return "string.Empty";
        if (IsByteArray(unwrapped))
            return "global::System.Array.Empty<byte>()";
        if (unwrapped is not INamedTypeSymbol named)
            return null;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsUriType(named))
            return "new global::System.Uri(\"\", global::System.UriKind.Relative)";
        if (cache.IsXmlHexBinaryType(named))
            return "new global::CoreXml.XmlHexBinary(global::System.Array.Empty<byte>())";
        if (cache.IsMemoryByteType(named))
            return "new global::System.Memory<byte>(global::System.Array.Empty<byte>())";
        if (cache.IsReadOnlyMemoryByteType(named))
            return "new global::System.ReadOnlyMemory<byte>(global::System.Array.Empty<byte>())";
        if (cache.IsCultureInfoType(named))
            return "global::System.Globalization.CultureInfo.InvariantCulture";
        if (cache.IsArraySegmentByteType(named))
            return "new global::System.ArraySegment<byte>(global::System.Array.Empty<byte>())";
        if (cache.IsXmlQualifiedNameType(named))
            return "global::System.Xml.XmlQualifiedName.Empty";
        if (cache.IsXmlExpandedNameType(named))
            return "new global::CoreXml.XmlExpandedName(\"\", \"\")";
        if (named.TypeKind == TypeKind.Enum &&
            TryAnalyzeFastEnum(coreAssembly, named, out var enumPlan, contextType) &&
            enumPlan is not null &&
            enumPlan.AcceptsEmptyOnRead)
        {
            if (enumPlan.IsFlags)
                return "default(" + named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
            if (enumPlan.EmptyWireMemberValue is long emptyVal)
                return FormatEnumCaseConstant(enumPlan.EnumType, enumPlan.UnderlyingSpecialType, emptyVal);
        }
        return null;
    }

    /// <summary>Models whose generated read/write methods must handle namespaces: those that declare a namespaced element member, or
    /// those referenced (as a nested model or collection item) by a namespaced element member and so serialized in a namespace context.
    /// Models outside this set keep their existing generated bytes (so golden-file expectations are unchanged).</summary>
    private static HashSet<INamedTypeSymbol> ComputeNamespaceModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models, Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (GetRootNamespace(coreAssembly, m).Length != 0)
            {
                set.Add(m);
                continue;
            }
            if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    if (up.Cases[ci].XmlNamespace.Length != 0)
                    {
                        set.Add(m);
                        break;
                    }
                }
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly: false, contextPropertyNamingPolicy: 0))
            {
                if (elem.Namespace.Length != 0 || !string.IsNullOrEmpty(elem.ArrayItemNamespace))
                {
                    set.Add(m);
                    break;
                }
                if (elem.ChoicePlan is { } cp && cp.Branches.Any(static br => br.NamespaceUri.Length != 0))
                {
                    set.Add(m);
                    break;
                }
                if (elem.ArrayItemRules.Any(static r => !string.IsNullOrEmpty(r.NamespaceUri)))
                {
                    set.Add(m);
                    break;
                }
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in set.ToArray())
            {
                if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                    {
                        var leaves = new List<ITypeSymbol>(1);
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                        for (int li = 0; li < leaves.Count; li++)
                        {
                            if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawNamed)
                            {
                                var named = NormalizeTupleNamedType(rawNamed);
                                if (modelSet.Contains(named) && set.Add(named))
                                    changed = true;
                            }
                        }
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                {
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (modelSet.Contains(dm) && set.Add(dm))
                            changed = true;
                    }
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly: false, contextPropertyNamingPolicy: 0))
                {
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        var t = UnwrapNullable(coreAssembly, leaves[li]);
                        if (t is INamedTypeSymbol rawNamed)
                        {
                            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
                            if (modelSet.Contains(named) && set.Add(named))
                                changed = true;
                        }
                    }
                }
            }
        }
        return set;
    }

    /// <summary>The namespace of an element property, or <see langword="null"/> when the property is not namespaced.</summary>
    private static string? PropertyNamespace(IAssemblySymbol coreAssembly, IPropertySymbol p)
    {
        var ns = GetNamespace(coreAssembly, p);
        return ns.Length == 0 ? null : ns;
    }

    /// <summary>The C# literal for the xmlns attribute of an element whose namespace is <paramref name="ns"/> (empty string breaks the default namespace).</summary>
    private static string NamespaceDeclLiteral(string? ns) => Literal(" xmlns=\"" + (ns is null ? "" : EscapeXmlAttribute(ns)) + "\"");

    /// <summary>A condition on the parent-namespace parameter that is true when an element in namespace <paramref name="ns"/> must declare its xmlns.</summary>
    private static string NamespaceCondition(string? ns) => ns is null ? "parentNs != null" : "parentNs != " + Literal(ns);

    /// <summary>The C# argument (null or a literal) to pass as the child's parent namespace for an element in namespace <paramref name="ns"/>.</summary>
    private static string NamespaceArgument(string? ns) => ns is null ? "null" : Literal(ns);

    /// <summary>Emits an opening element tag for a member with no attributes of its own: "&lt;name" then a conditional xmlns then "&gt;".</summary>
    private static void EmitOpenTag(SourceWriter w, in FastMember member, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportsUtf8Literals, string? emptyCloseVar = null)
    {
        var xmlName = member.XmlName;
        if (nsModels.Contains(model))
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
            var ns = member.NamespaceOrNull;
            w.WriteLine($"if ({NamespaceCondition(ns)}) sb.Write({Utf8BytesExpr(" xmlns=\"" + (ns is null ? "" : EscapeXmlAttribute(ns)) + "\"", supportsUtf8Literals)});");
            if (emptyCloseVar is not null)
                w.WriteLine($"int {emptyCloseVar} = sb.Length;");
            w.WriteLine("sb.WriteByte((byte)'>');");
        }
        else if (emptyCloseVar is not null)
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
            w.WriteLine($"int {emptyCloseVar} = sb.Length;");
            w.WriteLine("sb.WriteByte((byte)'>');");
        }
        else
        {
            w.WriteLine($"sb.Write({Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
        }
    }

    private static bool ModelNeedsInterleavedMatSeq(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> readSet,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, model, contextPreserveInitOnly);
        if (plan.Kind != FastReadConstructionKind.ScalarCtorOrInitializer || plan.Constructor is null)
            return false;
        if (GetTextMember(coreAssembly, model) is not null)
            return false;
        var elems = GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        int activeCount = 0;
        bool hasUnwrappedModelCol = false;
        for (int i = 0; i < elems.Length; i++)
        {
            if (elems[i].IsIgnoredWhenReading) continue;
            activeCount++;
            if (elems[i].IsUnwrapped && !elems[i].IsLeafConverter && !elems[i].IsChoice &&
                TryGetCollectionItemModel(coreAssembly, module, UnwrapNullable(coreAssembly, elems[i].Type), readSet) is not null)
            {
                hasUnwrappedModelCol = true;
            }
        }
        return activeCount >= 2 && hasUnwrappedModelCol;
    }

    private static bool IsNonScalarOrLeafConverterFastElement(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        in FastMember member,
        HashSet<INamedTypeSymbol> readSet,
        DictReadPlanTable dictReadPlans,
        INamedTypeSymbol? contextType)
    {
        if (member.IsIgnoredWhenReading) return false;
        if (member.IsLeafConverter || member.IsChoice || member.HasComplexArrayRules) return true;
        var t = UnwrapNullable(coreAssembly, member.Type);
        if ((t is INamedTypeSymbol named && IsReadSupportedScalarOrEnum(coreAssembly, named, contextType)) || IsByteArray(t))
            return false;
        if (t is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && readSet.Contains(NormalizeTupleNamedType(rawNested)))
            return true;
        if (TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out _))
            return true;
        if (dictReadPlans.TryGet(member.Type, out var dp) && dp is not null)
            return true;
        return false;
    }

    private static string FormatFastCtorDefault(IParameterSymbol param)
    {
        bool needsBang = param.Type.IsReferenceType || IsNullableValueType(param.Type);
        if (!param.HasExplicitDefaultValue || param.ExplicitDefaultValue is null)
        {
            string typeDisplay = FormatTypeNoTupleNames(param.Type, includeNullable: true);
            return "default(" + typeDisplay + ")" + (needsBang ? "!" : "");
        }
        string defExpr = ConstructorDefault(param) ?? ("default(" + FormatTypeNoTupleNames(param.Type, includeNullable: true) + ")");
        if (needsBang && !defExpr.EndsWith('!'))
            defExpr += "!";
        return defExpr;
    }

    private static HashSet<INamedTypeSymbol> ComputeNullableStructCollectionItemModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        List<ITypeSymbol> fastReadRoots,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        var result = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        void Scan(ITypeSymbol type, int depth = 0)
        {
            if (depth > MaxNestedFastDictionaryValueDepth + 4)
                return;
            if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var valType))
            {
                Scan(valType, depth + 1);
                return;
            }
            if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            {
                if (IsNullableValueType(itemType) && UnwrapNullable(coreAssembly, itemType) is INamedTypeSymbol rawNm)
                {
                    var nm = NormalizeTupleNamedType(rawNm);
                    if (nm.TypeKind == TypeKind.Struct && readSet.Contains(nm))
                        result.Add(nm);
                }
                Scan(itemType, depth + 1);
            }
        }

        foreach (var m in readModels)
        {
            if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                    Scan(up.Cases[ci].NonNullCaseType);
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                if (elem.ChoicePlan is { } cp)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                        Scan(cp.Branches[bi].BranchType);
                }
                else
                {
                    Scan(elem.Type);
                    for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                        if (elem.ArrayItemRules[ri].ItemType is { } rt) Scan(rt);
                }
            }
        }
        foreach (var rt in fastReadRoots)
            Scan(rt);
        return result;
    }

    private static void EmitPendingClass(SourceWriter w, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> hasBuffers, HashSet<INamedTypeSymbol> nullableStructColItems, DictReadPlanTable dictReadPlans, bool canPendingBuffer,
        bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, ArrayItemPlanTable? arrayItemReadPlans = null)
    {
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        bool needsMatSeq = ModelNeedsInterleavedMatSeq(coreAssembly, module, model, readSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var textMember = GetTextMember(coreAssembly, model);
        var elemMembersForChoice = textMember is null ? GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy) : [];
        if (elemMembersForChoice.Length > 0)
            EmitChoicePendingItemStructs(w, model, elemMembersForChoice, coreAssembly, module, readModels, structModels, hasBuffers, dictReadPlans, canPendingBuffer, contextType, activePolyReadPlans);
        using (w.TypeDeclaration((isStruct ? "private struct " : "private sealed class ") + pending))
        {
            if (nullableStructColItems.Contains(model))
                w.WriteLine("public bool __IsNull;");
            var attrMembers = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
            for (int i = 0; i < attrMembers.Length; i++)
            {
                if (attrMembers[i].IsIgnoredWhenReading) continue;
                var attrType = attrMembers[i].Type;
                w.WriteIndented($"public {FormatTypeNoTupleNames(attrType, includeNullable: true)} A{i}");
                if (!isStruct) w.Append($" = {(attrType.IsReferenceType ? "null!" : "default")}");
                w.AppendLine(";");
                w.WriteLine($"public bool A{i}Seen;");
            }
            if (textMember is not null)
            {
                w.WriteIndented($"public {FormatTypeNoTupleNames(textMember.Type, includeNullable: true)} B0");
                if (!isStruct) w.Append($" = {(textMember.Type.IsReferenceType ? "null!" : "default")}");
                w.AppendLine(";");
            }
            else
            {
                var elemMembers = elemMembersForChoice;
                for (int i = 0; i < elemMembers.Length; i++)
                {
                    var elem = elemMembers[i];
                    if (elem.IsIgnoredWhenReading)
                    {
                        if (!elem.IsUnwrapped && !(elem.ChoicePlan is { IsCollection: true }))
                            w.WriteLine($"public bool B{i}Seen;");
                        continue;
                    }
                    if (elem.IsChoice)
                    {
                        EmitChoicePendingFields(w, model, elem, i, isStruct, coreAssembly, module, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                        continue;
                    }
                    if (elem.HasComplexArrayRules && arrayItemReadPlans is not null && arrayItemReadPlans.TryGet(model, elem.Symbol, out var arrLevel) && arrLevel is not null)
                    {
                        w.WriteLine($"public global::System.Collections.Generic.List<__PendingArrItem_{arrLevel.Id}>? B{i};");
                        w.WriteLine($"public bool B{i}Seen;");
                        continue;
                    }
                    if (elem.IsLeafConverter)
                    {
                        w.WriteLine($"public int B{i}Start;");
                        w.WriteLine($"public int B{i}Len;");
                        w.WriteLine($"public global::System.Collections.Generic.KeyValuePair<string, string>[]? B{i}Ns;");
                        w.WriteLine($"public int B{i}Depth;");
                        if (elem.Type.IsReferenceType || IsNullableValueType(elem.Type))
                            w.WriteLine($"public bool B{i}Null;");
                        w.WriteLine($"public bool B{i}Seen;");
                        continue;
                    }
                    var pType = elem.Type;
                    bool isBufField = UsesPendingBuffer(coreAssembly, module, pType, structModels, canPendingBuffer);
                    bool isFastCollection = TryClassifyFastCollection(coreAssembly, module, pType, out _, out _);
                    var unwrapped = UnwrapNullable(coreAssembly, pType);
                    bool isNestedModel = unwrapped is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && readSet.Contains(NormalizeTupleNamedType(rawNm));
                    bool isNestedStruct = isNestedModel && structModels.Contains(NormalizeTupleNamedType((INamedTypeSymbol)unwrapped));
                    bool isNestedClassPending = isNestedModel && !isNestedStruct;
                    w.WriteIndented($"public {PendingType(coreAssembly, module, pType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans)} B{i}");
                    if (!isStruct && !isBufField && !isNestedStruct)
                        w.Append($" = {((pType.IsReferenceType || isFastCollection || isNestedClassPending) ? "null!" : "default")}");
                    w.AppendLine(";");
                    w.WriteLine($"public bool B{i}Seen;");
                    if ((isBufField || isNestedStruct) && (pType.IsReferenceType || IsNullableValueType(pType)) && !elem.IsUnwrapped)
                        w.WriteLine($"public bool B{i}Null;");
                }
                if (elemMembers.Any(static e => !e.IsIgnoredWhenReading))
                {
                    if (elemMembers.Length <= 16)
                        w.WriteLine("public ulong Ord;");
                    else
                        w.WriteLine($"public readonly int[] Ord = new int[{elemMembers.Length}];");
                    w.WriteLine("public int OrdN;");
                    if (needsMatSeq)
                        w.WriteLine("public global::System.Collections.Generic.List<int>? MatSeq;");
                }
                if (hasBuffers.Contains(model))
                {
                    using (w.Method("public void Dispose()"))
                    {
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            var elem = elemMembers[i];
                            if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                            if (elem.IsChoice)
                            {
                                EmitChoiceDisposeCode(w, elem, i, coreAssembly, module, readSet, structModels, hasBuffers, dictReadPlans, canPendingBuffer);
                                continue;
                            }
                            if (elem.HasComplexArrayRules && arrayItemReadPlans is not null && arrayItemReadPlans.TryGet(model, elem.Symbol, out var arrLevel) && arrLevel is not null)
                            {
                                if (arrLevel.NeedsDispose)
                                    w.WriteLine($"if (B{i} is not null) __DisposeArrLevel_{arrLevel.Id}(B{i});");
                                continue;
                            }
                            var unwrapped = UnwrapNullable(coreAssembly, elem.Type);
                            if (unwrapped is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && hasBuffers.Contains(NormalizeTupleNamedType(rawNested)))
                            {
                                INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
                                if (structModels.Contains(nested))
                                    w.WriteLine($"B{i}.Dispose();");
                                else
                                    w.WriteLine($"B{i}?.Dispose();");
                            }
                            else if (UsesPendingBuffer(coreAssembly, module, elem.Type, structModels, canPendingBuffer))
                            {
                                var itemModel = TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet);
                                if (itemModel is not null && hasBuffers.Contains(itemModel))
                                {
                                    w.WriteLine($"var __s{i} = B{i}.MutableSpan;");
                                    w.WriteLine($"for (int __i = 0; __i < __s{i}.Length; __i++) __s{i}[__i].Dispose();");
                                }
                                w.WriteLine($"B{i}.Dispose();");
                            }
                            else if (TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet) is { } clsItem && hasBuffers.Contains(clsItem))
                            {
                                w.WriteLine($"if (B{i} is not null) foreach (var __x in B{i}) {(structModels.Contains(clsItem) ? "__x.Dispose();" : "__x?.Dispose();")}");
                            }
                            else if (dictReadPlans.TryGet(elem.Type, out var dp) && dp is not null && dp.NeedsDispose)
                            {
                                w.WriteLine($"if (B{i} is not null) __DisposeDict_{dp.Id}(B{i});");
                            }
                        }
                    }
                }
            }
        }
    }

    private static string PendingType(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer, INamedTypeSymbol? contextType = null, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null)
    {
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var dictValType))
            return "global::System.Collections.Generic.Dictionary<string, " + PendingDictionaryValueType(coreAssembly, module, dictValType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans) + ">";
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
        {
            var itemNamed = UnwrapNullable(coreAssembly, itemType);
            if (canPendingBuffer && itemNamed is INamedTypeSymbol rawNm && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNm)) && structModels.Contains(NormalizeTupleNamedType(rawNm)))
                return "global::CoreXml.Internal.PendingBuffer<Pending" + FastMethodName(NormalizeTupleNamedType(rawNm)) + ">";
            return "System.Collections.Generic.List<" + PendingType(coreAssembly, module, itemType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans) + ">";
        }
        var t = UnwrapNullable(coreAssembly, type);
        if (t is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (!IsReadSupportedScalarOrEnum(coreAssembly, named, contextType) && IsFastEligibleModelKind(coreAssembly, module, named) && readModels.Contains(named))
                return (activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(named) ? "PendingPoly" : "Pending") + FastMethodName(named);
        }
        return FormatTypeNoTupleNames(type, includeNullable: true);
    }

    private static string PendingDictionaryValueType(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol valType,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer, INamedTypeSymbol? contextType = null, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null)
    {
        if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _))
            return PendingType(coreAssembly, module, valType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans) + "?";
        if (TryClassifyFastCollection(coreAssembly, module, valType, out _, out _))
            return PendingType(coreAssembly, module, valType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans) + "?";
        var t = UnwrapNullable(coreAssembly, valType);
        if (t is INamedTypeSymbol rawNamed)
        {
            INamedTypeSymbol named = NormalizeTupleNamedType(rawNamed);
            if (!IsReadSupportedScalarOrEnum(coreAssembly, named, contextType) && IsFastEligibleModelKind(coreAssembly, module, named) && readModels.Contains(named))
                return (activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(named) ? "PendingPoly" : "Pending") + FastMethodName(named) + "?";
        }
        return FormatTypeNoTupleNames(valType, includeNullable: true);
    }

    private static void EmitReadMethod(SourceWriter w, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> nsModels, DictReadPlanTable dictReadPlans, bool supportsUtf8Literals, bool canSkipElement, bool canConsumeNilBody, bool canFastScalars, bool canPendingBuffer, bool canResolveTag, bool canCaseInsensitiveFastRead, bool canUsePropItem, bool emitReqCtor, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, ArrayItemPlanTable? arrayItemReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        bool needsDispose = hasBuffers.Contains(model);
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        bool recordMatSeq = ModelNeedsInterleavedMatSeq(coreAssembly, module, model, readSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
        string pctxParam = hasPolyRead ? ", in __PolyReadCtx __pctx" : "";
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        string preValParam = hasPolyRead ? ", bool __attrsPreValidated" : "";
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");
        int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, model);
        var attrMembers = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var textMember = GetFastTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);

        string signature = isStruct
            ? "private static bool Read" + simple + "(ref global::CoreXml.Internal.FastXmlReader r" + pctxParam + ", bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem" + reqCtorParam + preValParam + ", out " + pending + " p)"
            : "private static " + pending + "? Read" + simple + "(ref global::CoreXml.Internal.FastXmlReader r" + pctxParam + ", bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem" + reqCtorParam + preValParam + ")";

        using (w.Method(signature))
        {
            if (isStruct)
            {
                w.WriteLine("p = default;");
                w.WriteLine($"if (r.StructuralError) {failStmt}");
                EmitBody();
                if (needsDispose)
                    w.WriteLine("__fail: p.Dispose(); return false;");
            }
            else if (needsDispose)
            {
                w.WriteLine($"var p = new {pending}();");
                using (w.Try())
                {
                    w.WriteLine("if (r.StructuralError) goto __fail;");
                    EmitBody();
                    w.WriteLine("__fail: p.Dispose(); return null;");
                }
                using (w.Catch())
                {
                    w.WriteLine("p.Dispose(); throw;");
                }
            }
            else
            {
                w.WriteLine("if (r.StructuralError) return null;");
                w.WriteLine($"var p = new {pending}();");
                EmitBody();
            }
        }

        void EmitBody()
        {
            if (attrMembers.Length > 0)
            {
                if (hasPolyRead)
                {
                    using (w.If("!__attrsPreValidated"))
                    {
                        w.WriteLine($"if ((__pctx.UseXsiType && r.HasXsiTypeAttribute()) || (__pctx.CustomLocalUtf8 is not null && r.HasForbiddenNilDiscriminator(false, __pctx.CustomLocalUtf8, __pctx.CustomNs, false))) {failStmt}");
                        if (modelUnmapped == 1)
                            w.WriteLine($"if (r.HasAttributes) {failStmt}");
                        else if (modelUnmapped is null)
                            w.WriteLine($"if (__disallowOpt && r.HasAttributes) {failStmt}");
                    }
                }
                else if (modelUnmapped == 1)
                {
                    w.WriteLine($"if (r.HasAttributes) {failStmt}");
                }
                else if (modelUnmapped is null)
                {
                    w.WriteLine($"if (__disallowOpt && r.HasAttributes) {failStmt}");
                }
                for (int i = 0; i < attrMembers.Length; i++)
                {
                    string readAttrExpr = canCaseInsensitiveFastRead && !attrMembers[i].IsXmlLanguage
                        ? "(__ignoreCase ? r.ReadAttributeIgnoreCase(" + Literal(attrMembers[i].FastAttrName) + ") : r.ReadAttribute(" + Literal(attrMembers[i].FastAttrName) + "))"
                        : "r.ReadAttribute(" + Literal(attrMembers[i].FastAttrName) + ")";
                    if (attrMembers[i].IsIgnoredWhenReading && !attrMembers[i].IsRequired)
                        w.WriteLine($"_ = {readAttrExpr};");
                    else
                        w.WriteLine($"var __a{i} = {readAttrExpr};");
                }
                w.WriteLine($"if (r.StructuralError) {failStmt}");
                for (int i = 0; i < attrMembers.Length; i++)
                {
                    if (attrMembers[i].IsRequired)
                        w.WriteLine($"if (__a{i} is null) {failStmt}");
                    else if (IsRequiredCtorParamProperty(coreAssembly, module, model, attrMembers[i].Property, contextPreserveInitOnly))
                        w.WriteLine($"if (__respectReqCtor && __a{i} is null) {failStmt}");
                }
                for (int i = 0; i < attrMembers.Length; i++)
                {
                    if (attrMembers[i].IsIgnoredWhenReading)
                        continue;
                    var attrUnwrapped = UnwrapNullable(coreAssembly, attrMembers[i].Type);
                    var cache = CoreAssemblyCache.Get(coreAssembly);
                    if (attrUnwrapped is INamedTypeSymbol attrEnum && attrEnum.TypeKind == TypeKind.Enum)
                    {
                        w.WriteLine($"if (__a{i} is not null) {{ if (!__TryParseEnum_{FastMethodName(attrEnum)}(__a{i}, out var __ae{i})) {failStmt} p.A{i} = __ae{i}; p.A{i}Seen = true; }}");
                    }
                    else if (attrUnwrapped is INamedTypeSymbol attrNamed && cache.CanEmitExtendedFastReadScalars && cache.IsUriType(attrNamed))
                    {
                        w.WriteLine($"if (__a{i} is not null) {{ if (!global::CoreXml.Internal.FastScalar.TryParseUri(__a{i}, out var __au{i})) {failStmt} p.A{i} = __au{i}; p.A{i}Seen = true; }}");
                    }
                    else if (attrUnwrapped is INamedTypeSymbol attrVer && cache.CanEmitExtendedFastReadScalars && cache.IsVersionType(attrVer))
                    {
                        w.WriteLine($"if (__a{i} is not null) {{ if (!global::CoreXml.Internal.FastScalar.TryParseVersion(__a{i}, out var __av{i})) {failStmt} p.A{i} = __av{i}; p.A{i}Seen = true; }}");
                    }
                    else if (attrUnwrapped is INamedTypeSymbol attrNum && cache.CanEmitExtendedFastReadScalars && cache.IsNet11ExtendedNumeric(attrNum))
                    {
                        var numFull = attrNum.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        w.WriteLine($"if (__a{i} is not null) {{ if (!global::CoreXml.Internal.FastScalar.TryParseExtendedNumeric<{numFull}>(__a{i}, out var __an{i})) {failStmt} p.A{i} = __an{i}; p.A{i}Seen = true; }}");
                    }
                    else if (attrUnwrapped is INamedTypeSymbol attrQName && cache.CanEmitQNameFastRead && cache.IsQualifiedNameType(attrQName))
                    {
                        string qParse = cache.IsXmlQualifiedNameType(attrQName) ? "TryParseQualifiedNameInScope" : "TryParseExpandedNameInScope";
                        w.WriteLine($"if (__a{i} is not null) {{ if (!r.{qParse}(__a{i}, out var __aq{i})) {failStmt} p.A{i} = __aq{i}; p.A{i}Seen = true; }}");
                    }
                    else if (attrUnwrapped is INamedTypeSymbol attrMod && cache.CanEmitModernBclFastReadScalars && TryGetModernBclFastScalarTryParseMethod(cache, attrMod) is { } attrModTryParse)
                    {
                        w.WriteLine($"if (__a{i} is not null) {{ if (!global::CoreXml.Internal.FastScalar.{attrModTryParse}(__a{i}, out var __am{i})) {failStmt} p.A{i} = __am{i}; p.A{i}Seen = true; }}");
                    }
                    else
                    {
                        w.WriteLine($"if (__a{i} is not null) {{ p.A{i} = {EmitScalarParse(coreAssembly, attrMembers[i].Type, string.Create(CultureInfo.InvariantCulture, $"__a{i}"))}; p.A{i}Seen = true; }}");
                    }
                }
            }
            if (textMember is { } tmVal)
            {
                var textUnwrapped = UnwrapNullable(coreAssembly, tmVal.Type);
                bool textNullableVal = IsNullableValueType(tmVal.Type);
                string textNullCheck = !tmVal.IsSetNullable ? "if (__respectNullable) " + failStmt + " " : "";
                var textCache = CoreAssemblyCache.Get(coreAssembly);
                if (tmVal.Type is IArrayTypeSymbol textArr && IsByteArray(textArr))
                {
                    w.WriteLine($"if (!r.TryReadBase64(out var __b0)) {failStmt}");
                    w.WriteLine("p.B0 = __b0;");
                    w.WriteLine(isStruct ? "return true;" : "return p;");
                }
                else if (!textNullableVal && canFastScalars &&
                         textUnwrapped is INamedTypeSymbol directTextNamed &&
                         ((textCache.CanEmitExtendedFastReadScalars && (textCache.IsMemoryByteType(directTextNamed) || textCache.IsReadOnlyMemoryByteType(directTextNamed) || textCache.IsXmlHexBinaryType(directTextNamed))) ||
                          (textCache.CanEmitModernBclFastReadScalars && textCache.IsModernBclScalar(directTextNamed)) ||
                          (textCache.CanEmitQNameFastRead && textCache.IsQualifiedNameType(directTextNamed))) &&
                         TryGetFastScalarReaderMethod(coreAssembly, tmVal.Type) is { } directReadMethod)
                {
                    w.WriteLine($"if (!r.{directReadMethod}(out var __b0)) {failStmt}");
                    w.WriteLine("p.B0 = __b0;");
                    w.WriteLine(isStruct ? "return true;" : "return p;");
                }
                else
                {
                    w.WriteLine("var __t0 = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError) {failStmt}");
                    if (textUnwrapped is INamedTypeSymbol textEnum && textEnum.TypeKind == TypeKind.Enum)
                    {
                        if (textNullableVal)
                            w.WriteLine($"if (__t0.Length == 0) {{ {textNullCheck}p.B0 = null; }} else {{ if (!__TryParseEnum_{FastMethodName(textEnum)}(__t0, out var __et0)) {failStmt} p.B0 = __et0; }}");
                        else
                            w.WriteLine($"if (!__TryParseEnum_{FastMethodName(textEnum)}(__t0, out var __et0)) {failStmt} p.B0 = __et0;");
                    }
                    else if (textUnwrapped is INamedTypeSymbol textUri && textCache.CanEmitExtendedFastReadScalars && textCache.IsUriType(textUri))
                    {
                        w.WriteLine($"if (!global::CoreXml.Internal.FastScalar.TryParseUri(__t0, out var __tu0)) {failStmt} p.B0 = __tu0;");
                    }
                    else if (textUnwrapped is INamedTypeSymbol textVer && textCache.CanEmitExtendedFastReadScalars && textCache.IsVersionType(textVer))
                    {
                        w.WriteLine($"if (!global::CoreXml.Internal.FastScalar.TryParseVersion(__t0, out var __tv0)) {failStmt} p.B0 = __tv0;");
                    }
                    else if (textUnwrapped is INamedTypeSymbol textNum && textCache.CanEmitExtendedFastReadScalars && textCache.IsNet11ExtendedNumeric(textNum))
                    {
                        var numFull = textNum.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        if (textNullableVal)
                            w.WriteLine($"if (__t0.Length == 0) {{ {textNullCheck}p.B0 = null; }} else {{ if (!global::CoreXml.Internal.FastScalar.TryParseExtendedNumeric<{numFull}>(__t0, out var __tn0)) {failStmt} p.B0 = __tn0; }}");
                        else
                            w.WriteLine($"if (!global::CoreXml.Internal.FastScalar.TryParseExtendedNumeric<{numFull}>(__t0, out var __tn0)) {failStmt} p.B0 = __tn0;");
                    }
                    else if (textUnwrapped is INamedTypeSymbol textMod && textCache.CanEmitModernBclFastReadScalars && TryGetModernBclFastScalarTryParseMethod(textCache, textMod) is { } textModTryParse)
                    {
                        if (textNullableVal)
                            w.WriteLine($"if (__t0.Length == 0) {{ {textNullCheck}p.B0 = null; }} else {{ if (!global::CoreXml.Internal.FastScalar.{textModTryParse}(__t0, out var __tm0)) {failStmt} p.B0 = __tm0; }}");
                        else
                            w.WriteLine($"if (!global::CoreXml.Internal.FastScalar.{textModTryParse}(__t0, out var __tm0)) {failStmt} p.B0 = __tm0;");
                    }
                    else if (textNullableVal)
                        w.WriteLine($"if (__t0.Length == 0) {{ {textNullCheck}p.B0 = null; }} else p.B0 = {EmitScalarParse(coreAssembly, tmVal.Type, "__t0")};");
                    else
                        w.WriteLine($"p.B0 = {EmitScalarParse(coreAssembly, tmVal.Type, "__t0")};");
                    w.WriteLine(isStruct ? "return true;" : "return p;");
                }
            }
            else
            {
                var elemMembers = GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool packedOrd = elemMembers.Length <= 16;
                if (attrMembers.Length > 0)
                {
                    bool hasRequiredElement = elemMembers.Any(static em => em.IsRequired);
                    bool hasRequiredCtorElement = elemMembers.Any(em => !em.IsRequired && IsRequiredCtorParamProperty(coreAssembly, module, model, em.Symbol, contextPreserveInitOnly));
                    if (hasRequiredElement)
                        w.WriteLine($"if (r.IsSelfClosing) {failStmt}");
                    else if (hasRequiredCtorElement)
                        w.WriteLine($"if (r.IsSelfClosing) {{ if (__respectReqCtor) {failStmt} return {(isStruct ? "true; }" : "p; }")}");
                    else
                        w.WriteLine($"if (r.IsSelfClosing) return {(isStruct ? "true;" : "p;")}");
                }
                using (w.While("true"))
                {
                    using (w.If("!r.NextTag(out var __tag)"))
                    {
                        w.WriteLine($"if (__tag.Length == 0 || r.StructuralError) {failStmt}");
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            if (elemMembers[i].IsRequired)
                                w.WriteLine($"if (!p.B{i}Seen) {failStmt}");
                            else if (IsRequiredCtorParamProperty(coreAssembly, module, model, elemMembers[i].Symbol, contextPreserveInitOnly))
                                w.WriteLine($"if (__respectReqCtor && !p.B{i}Seen) {failStmt}");
                        }
                        w.WriteLine($"return {(isStruct ? "true;" : "p;")}");
                    }
                    if (canResolveTag)
                        w.WriteLine($"if (!r.TryResolveElementTag(__tag, out var __local, out var __ns)) {failStmt}");
                    else
                        w.WriteLine($"if (r.HasNamespacePrefix) {failStmt}");
                    var tagVar = canResolveTag ? "__local" : "__tag";
                    var nsVar = canResolveTag ? "__ns" : "r.NamespaceUri";
                    var nonChoiceIndices = new List<int>();
                    var choiceIndices = new List<int>();
                    for (int i = 0; i < elemMembers.Length; i++)
                    {
                        if (elemMembers[i].IsChoice) choiceIndices.Add(i);
                        else nonChoiceIndices.Add(i);
                    }
                    SortedDictionary<int, List<int>>? lenGroups = null;
                    if (nonChoiceIndices.Count >= 4)
                    {
                        lenGroups = [];
                        for (int k = 0; k < nonChoiceIndices.Count; k++)
                        {
                            int idx = nonChoiceIndices[k];
                            int byteLen = Encoding.UTF8.GetByteCount(elemMembers[idx].XmlName);
                            if (!lenGroups.TryGetValue(byteLen, out var bucket))
                            {
                                bucket = [];
                                lenGroups[byteLen] = bucket;
                            }
                            bucket.Add(idx);
                        }
                    }

                    if (lenGroups is { Count: >= 2 })
                    {
                        if (!canCaseInsensitiveFastRead)
                        {
                            using (w.Switch($"{tagVar}.Length"))
                            {
                                foreach (var kv in lenGroups)
                                {
                                    w.WriteLine($"case {kv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                    using (w.IndentScope())
                                    {
                                        if (kv.Key > 0 && kv.Value.Count >= 2)
                                        {
                                            var byFirstByte = new SortedDictionary<byte, List<int>>();
                                            for (int bi = 0; bi < kv.Value.Count; bi++)
                                            {
                                                int mIdx = kv.Value[bi];
                                                byte b0 = Encoding.UTF8.GetBytes(elemMembers[mIdx].XmlName)[0];
                                                if (!byFirstByte.TryGetValue(b0, out var bList))
                                                {
                                                    bList = [];
                                                    byFirstByte[b0] = bList;
                                                }
                                                bList.Add(mIdx);
                                            }
                                            if (byFirstByte.Count >= 2)
                                            {
                                                using (w.Switch($"{tagVar}[0]"))
                                                {
                                                    foreach (var bkv in byFirstByte)
                                                    {
                                                        w.WriteLine($"case {bkv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                                        using (w.IndentScope())
                                                        {
                                                            for (int j = 0; j < bkv.Value.Count; j++)
                                                            {
                                                                int mi = bkv.Value[j];
                                                                bool elemMatSeq = recordMatSeq && IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[mi], readSet, dictReadPlans, contextType);
                                                                EmitReadProperty(w, coreAssembly, module, elemMembers[mi], readModels, structModels, nsModels, dictReadPlans, model, string.Create(CultureInfo.InvariantCulture, $"p.B{mi}"), mi, supportsUtf8Literals, canConsumeNilBody, canFastScalars, packedOrd, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, elemMatSeq, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                                                            }
                                                            w.WriteLine("break;");
                                                        }
                                                    }
                                                }
                                                w.WriteLine("break;");
                                                continue;
                                            }
                                        }
                                        for (int bi = 0; bi < kv.Value.Count; bi++)
                                        {
                                            int mi = kv.Value[bi];
                                            bool elemMatSeq = recordMatSeq && IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[mi], readSet, dictReadPlans, contextType);
                                            EmitReadProperty(w, coreAssembly, module, elemMembers[mi], readModels, structModels, nsModels, dictReadPlans, model, string.Create(CultureInfo.InvariantCulture, $"p.B{mi}"), mi, supportsUtf8Literals, canConsumeNilBody, canFastScalars, packedOrd, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, elemMatSeq, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                                        }
                                        w.WriteLine("break;");
                                    }
                                }
                            }
                        }
                        else
                        {
                            w.WriteLine("int __slot = -1;");
                            using (w.If("!__ignoreCase"))
                            {
                                using (w.Switch($"{tagVar}.Length"))
                                {
                                    foreach (var kv in lenGroups)
                                    {
                                        w.WriteLine($"case {kv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                        using (w.IndentScope())
                                        {
                                            if (kv.Key > 0 && kv.Value.Count >= 2)
                                            {
                                                var byFirstByte = new SortedDictionary<byte, List<int>>();
                                                for (int bi = 0; bi < kv.Value.Count; bi++)
                                                {
                                                    int mIdx = kv.Value[bi];
                                                    byte b0 = Encoding.UTF8.GetBytes(elemMembers[mIdx].XmlName)[0];
                                                    if (!byFirstByte.TryGetValue(b0, out var bList))
                                                    {
                                                        bList = [];
                                                        byFirstByte[b0] = bList;
                                                    }
                                                    bList.Add(mIdx);
                                                }
                                                if (byFirstByte.Count >= 2)
                                                {
                                                    using (w.Switch($"{tagVar}[0]"))
                                                    {
                                                        foreach (var bkv in byFirstByte)
                                                        {
                                                            w.WriteLine($"case {bkv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                                            using (w.IndentScope())
                                                            {
                                                                for (int j = 0; j < bkv.Value.Count; j++)
                                                                {
                                                                    int mi = bkv.Value[j];
                                                                    string nsCheck = " && " + nsVar + " == " + (elemMembers[mi].NamespaceOrNull is { } mns ? Literal(mns) : "null");
                                                                    w.WriteLine($"if ({TagEqualsExpr(tagVar, elemMembers[mi].XmlName, supportsUtf8Literals)}{nsCheck}) {{ __slot = {mi.ToString(CultureInfo.InvariantCulture)}; break; }}");
                                                                }
                                                                w.WriteLine("break;");
                                                            }
                                                        }
                                                    }
                                                    w.WriteLine("break;");
                                                    continue;
                                                }
                                            }
                                            for (int bi = 0; bi < kv.Value.Count; bi++)
                                            {
                                                int mi = kv.Value[bi];
                                                string nsCheck = " && " + nsVar + " == " + (elemMembers[mi].NamespaceOrNull is { } mns ? Literal(mns) : "null");
                                                w.WriteLine($"if ({TagEqualsExpr(tagVar, elemMembers[mi].XmlName, supportsUtf8Literals)}{nsCheck}) {{ __slot = {mi.ToString(CultureInfo.InvariantCulture)}; break; }}");
                                            }
                                            w.WriteLine("break;");
                                        }
                                    }
                                }
                            }
                            using (w.Else())
                            {
                                for (int k = 0; k < nonChoiceIndices.Count; k++)
                                {
                                    int mi = nonChoiceIndices[k];
                                    string nsCheck = " && " + nsVar + " == " + (elemMembers[mi].NamespaceOrNull is { } mns ? Literal(mns) : "null");
                                    w.WriteLine($"{(k == 0 ? "if" : "else if")} ({TagEqualsIgnoreCaseExpr(tagVar, elemMembers[mi].XmlName, supportsUtf8Literals)}{nsCheck}) __slot = {mi.ToString(CultureInfo.InvariantCulture)};");
                                }
                            }
                            using (w.Switch("__slot"))
                            {
                                for (int k = 0; k < nonChoiceIndices.Count; k++)
                                {
                                    int mi = nonChoiceIndices[k];
                                    bool elemMatSeq = recordMatSeq && IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[mi], readSet, dictReadPlans, contextType);
                                    EmitReadProperty(w, coreAssembly, module, elemMembers[mi], readModels, structModels, nsModels, dictReadPlans, model, string.Create(CultureInfo.InvariantCulture, $"p.B{mi}"), mi, supportsUtf8Literals, canConsumeNilBody, canFastScalars, packedOrd, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, elemMatSeq, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans, dispatchSlot: mi);
                                }
                            }
                        }

                        for (int k = 0; k < choiceIndices.Count; k++)
                        {
                            int mi = choiceIndices[k];
                            bool elemMatSeq = recordMatSeq && IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[mi], readSet, dictReadPlans, contextType);
                            EmitChoiceReadMember(w, model, elemMembers[mi], mi, string.Create(CultureInfo.InvariantCulture, $"p.B{mi}"), packedOrd, elemMatSeq, coreAssembly, module, readModels, structModels, hasBuffers, dictReadPlans, arrayItemReadPlans!, activePolyReadPlans, activeUnionReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, emitReqCtor, contextPreserveInitOnly, contextType, failStmt);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            bool elemMatSeq = recordMatSeq && IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[i], readSet, dictReadPlans, contextType);
                            if (elemMembers[i].IsChoice)
                                EmitChoiceReadMember(w, model, elemMembers[i], i, string.Create(CultureInfo.InvariantCulture, $"p.B{i}"), packedOrd, elemMatSeq, coreAssembly, module, readModels, structModels, hasBuffers, dictReadPlans, arrayItemReadPlans!, activePolyReadPlans, activeUnionReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, emitReqCtor, contextPreserveInitOnly, contextType, failStmt);
                            else
                                EmitReadProperty(w, coreAssembly, module, elemMembers[i], readModels, structModels, nsModels, dictReadPlans, model, string.Create(CultureInfo.InvariantCulture, $"p.B{i}"), i, supportsUtf8Literals, canConsumeNilBody, canFastScalars, packedOrd, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, elemMatSeq, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                        }
                    }
                    if (modelUnmapped == 1)
                    {
                        w.WriteLine(failStmt);
                    }
                    else if (canSkipElement)
                    {
                        if (modelUnmapped == 0)
                            w.WriteLine($"if (!r.TrySkipElement(__tag)) {failStmt}");
                        else
                            w.WriteLine($"if (__disallowOpt || !r.TrySkipElement(__tag)) {failStmt}");
                        w.WriteLine("continue;");
                    }
                    else
                    {
                        w.WriteLine(failStmt);
                    }
                }
            }
        }
    }

    private static string FormatFastMaterializeAssign(
        INamedTypeSymbol model,
        in FastMember member,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps,
        string valueExpr)
    {
        if (member.Property is { } p && plan.UsesUnsafeInitSetters && p.SetMethod?.IsInitOnly == true)
        {
            int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, p));
            string targetArg = p.ContainingType.IsValueType ? "ref m" : "m";
            return FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, p.ContainingType) + "(" + targetArg + ", " + valueExpr + ");";
        }
        return FormatFastMemberAccess(model, member, "m") + " = " + valueExpr + ";";
    }

    private static void EmitFastReadLeafConverterAssign(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        in FastMember member,
        LeafConverterEntry entry,
        int i,
        string assignStmtPrefix,
        string assignStmtSuffix)
    {
        var type = member.Type;
        var full = FormatTypeNoTupleNames(type);
        var castType = FormatTypeNoTupleNames(type, includeNullable: true);
        bool isNullableVal = IsNullableValueType(type);
        bool canBeNull = type.IsReferenceType || isNullableVal;
        string bVar = string.Create(CultureInfo.InvariantCulture, $"p.B{i}");
        string lcr = string.Create(CultureInfo.InvariantCulture, $"__lcr{i}");
        bool memberIsSetNullable = member.IsSetNullable;
        string memberXmlName = member.XmlName;
        using (w.If(bVar + "Seen"))
        {
            if (canBeNull)
            {
                w.WriteLine($"if ({bVar}Null) {assignStmtPrefix}null!{assignStmtSuffix}");
                using (w.Else())
                {
                    EmitReadBody();
                }
            }
            else
            {
                EmitReadBody();
            }
        }

        void EmitReadBody()
        {
            w.WriteLine($"object? {lcr} = global::CoreXml.Internal.FastConverterBridge.ReadLeafWithConverter({entry.AccessExpr}, typeof({full}), __xml.Slice({bVar}Start, {bVar}Len), {bVar}Ns, Options.MaxDepth - {bVar}Depth, Options);");
            if (canBeNull)
            {
                if (!memberIsSetNullable)
                    w.WriteLine($"if ({lcr} is null && Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{memberXmlName}' does not allow a null input.")});");
                if (isNullableVal)
                    w.WriteLine($"{assignStmtPrefix}({lcr} is null ? default({full})! : ({full}){lcr}){assignStmtSuffix}");
                else
                    w.WriteLine($"{assignStmtPrefix}({castType}){lcr}!{assignStmtSuffix}");
            }
            else
            {
                w.WriteLine($"if ({lcr} is null) throw new global::CoreXml.XmlProcessingException({Literal($"Null cannot represent '{type.ToDisplayString()}'.")});");
                w.WriteLine($"{assignStmtPrefix}({castType}){lcr}{assignStmtSuffix}");
            }
        }
    }

    private static string FormatFastDefaultAssignExpr(IAssemblySymbol coreAssembly, ITypeSymbol targetType, in FastDefaultValuePlan defPlan)
    {
        string targetFull = FormatTypeNoTupleNames(targetType);
        if (defPlan.IsNull)
            return "default(" + targetFull + ")!";
        if (IsNullableValueType(targetType))
            return "(" + targetFull + ")(" + defPlan.AssignExpr + ")";
        return defPlan.AssignExpr;
    }

    private static void EmitMaterialize(SourceWriter w, INamedTypeSymbol model, int modelIndex, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels, HashSet<INamedTypeSymbol> defaultValModels, LeafConverterRegistry leafConverters, DictReadPlanTable dictReadPlans,
        bool canPendingBuffer, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol? contextType, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, ArrayItemPlanTable? arrayItemReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var full = FormatTypeNoTupleNames(model);
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        bool needsXml = leafConvModels.Contains(model);
        bool needsInstance = needsXml || defaultValModels.Contains(model);
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, model, contextPreserveInitOnly);
        var metaProps = (plan.UsesUnsafeInitSetters || (plan.UsesUnsafeConstructor && plan.Initializers.Length > 0))
            ? ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray()
            : [];
        var attrMembers = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var textMember = GetFastTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var elemMembers = textMember is not null
            ? []
            : GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);

        string signature = (needsInstance ? "private " : "private static ") + full + " Materialize" + simple
            + "(" + (isStruct ? "in " : "") + pending + " p"
            + (needsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "") + ")";
        using (w.Method(signature))
        {
            HashSet<ISymbol>? handledByCtorOrInit = null;
            bool[]? phase1Elems = null;
            if (plan.Kind == FastReadConstructionKind.PreserveInitOnlyUnsafe && plan.UsesUnsafeConstructor)
            {
                w.WriteLine($"var m = {FormatUnsafeCtorCallName(modelIndex, model)}();");
            }
            else if (plan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && plan.Constructor is not null)
            {
                handledByCtorOrInit = [with(SymbolEqualityComparer.Default)];
                var ctorInputParams = GetInputParameters(plan.Constructor);
                phase1Elems = new bool[elemMembers.Length];
                bool anyPhase1 = false;
                for (int i = 0; i < elemMembers.Length; i++)
                {
                    if (IsNonScalarOrLeafConverterFastElement(coreAssembly, module, elemMembers[i], readSet, dictReadPlans, contextType))
                    {
                        phase1Elems[i] = true;
                        anyPhase1 = true;
                        w.WriteLine($"{FormatTypeNoTupleNames(elemMembers[i].Type, includeNullable: true)} __m{i} = default!;");
                    }
                }

                if (anyPhase1)
                {
                    bool needsMatSeq = ModelNeedsInterleavedMatSeq(coreAssembly, module, model, readSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    if (needsMatSeq)
                    {
                        var unwrappedModelCols = new List<(int Index, FastCollectionKind ColKind, ITypeSymbol ItemType, INamedTypeSymbol ItemModel)>();
                        var unwrappedScalarCols = new List<int>();
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            if (!phase1Elems[i] || !elemMembers[i].IsUnwrapped || elemMembers[i].IsChoice) continue;
                            if (TryClassifyFastCollection(coreAssembly, module, elemMembers[i].Type, out var ck, out var it))
                            {
                                var itemModel = TryGetCollectionItemModel(coreAssembly, module, UnwrapNullable(coreAssembly, elemMembers[i].Type), readSet);
                                if (itemModel is not null)
                                {
                                    unwrappedModelCols.Add((i, ck, it, itemModel));
                                    w.WriteLine($"global::System.Collections.Generic.List<{FormatTypeNoTupleNames(it, includeNullable: true)}>? __uList{i} = null;");
                                    w.WriteLine($"int __uIdx{i} = 0;");
                                }
                                else
                                {
                                    unwrappedScalarCols.Add(i);
                                }
                            }
                        }

                        using (w.If("p.MatSeq is not null"))
                        using (w.For("int __mk = 0; __mk < p.MatSeq.Count; __mk++"))
                        using (w.Switch("p.MatSeq[__mk]"))
                        {
                            foreach (var (idx, _, it, itemModel) in unwrappedModelCols)
                            {
                                string itemDisplay = FormatTypeNoTupleNames(it, includeNullable: true);
                                string itemSimple = FastMethodName(itemModel);
                                string itemXmlArg = leafConvModels.Contains(itemModel) ? ", __xml" : "";
                                bool itemIsNullableStruct = itemModel.TypeKind == TypeKind.Struct && IsNullableValueType(it);
                                bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemModel);
                                string itemMatMethod = (itemIsUnion ? "MaterializeUnion" : "Materialize") + itemSimple;
                                string itemModelFull = FormatTypeNoTupleNames(itemModel);
                                bool isBuf = UsesPendingBuffer(coreAssembly, module, elemMembers[idx].Type, structModels, canPendingBuffer);
                                using (w.Case(idx.ToString(CultureInfo.InvariantCulture)))
                                using (w.Block())
                                {
                                    if (isBuf)
                                    {
                                        if (itemIsNullableStruct)
                                        {
                                            w.WriteLine($"ref readonly var __rs{idx} = ref p.B{idx}.Span[__uIdx{idx}++];");
                                            w.WriteLine($"{itemDisplay} __it{idx} = __rs{idx}.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __rs{idx}{itemXmlArg});");
                                        }
                                        else
                                        {
                                            w.WriteLine($"var __it{idx} = {itemMatMethod}(in p.B{idx}.Span[__uIdx{idx}++]{itemXmlArg});");
                                        }
                                        w.WriteLine($"(__uList{idx} ??= new global::System.Collections.Generic.List<{itemDisplay}>(p.B{idx}.Span.Length)).Add(__it{idx});");
                                    }
                                    else if (structModels.Contains(itemModel))
                                    {
                                        w.WriteLine($"var __raw{idx} = p.B{idx}[__uIdx{idx}++];");
                                        if (itemIsNullableStruct)
                                            w.WriteLine($"{itemDisplay} __it{idx} = __raw{idx}.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __raw{idx}{itemXmlArg});");
                                        else
                                            w.WriteLine($"{itemDisplay} __it{idx} = {itemMatMethod}(in __raw{idx}{itemXmlArg});");
                                        w.WriteLine($"(__uList{idx} ??= new global::System.Collections.Generic.List<{itemDisplay}>(p.B{idx}.Count)).Add(__it{idx});");
                                    }
                                    else
                                    {
                                        bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemModel);
                                        if (itemIsPoly)
                                        {
                                            w.WriteLine($"var __raw{idx} = p.B{idx}[__uIdx{idx}++];");
                                            w.WriteLine($"{itemDisplay} __it{idx} = __raw{idx} is null ? null! : MaterializePoly{itemSimple}(__raw{idx}{itemXmlArg});");
                                        }
                                        else if (itemIsNullableStruct)
                                        {
                                            w.WriteLine($"var __raw{idx} = p.B{idx}[__uIdx{idx}++];");
                                            w.WriteLine($"{itemDisplay} __it{idx} = (__raw{idx} is null || __raw{idx}.__IsNull) ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(__raw{idx}{itemXmlArg});");
                                        }
                                        else if (itemIsUnion)
                                        {
                                            w.WriteLine($"var __raw{idx} = p.B{idx}[__uIdx{idx}++];");
                                            w.WriteLine($"{itemDisplay} __it{idx} = __raw{idx} is null ? null! : {itemMatMethod}(__raw{idx}{itemXmlArg});");
                                        }
                                        else
                                        {
                                            w.WriteLine($"var __it{idx} = Materialize{itemSimple}(p.B{idx}[__uIdx{idx}++]{itemXmlArg});");
                                        }
                                        w.WriteLine($"(__uList{idx} ??= new global::System.Collections.Generic.List<{itemDisplay}>(p.B{idx}.Count)).Add(__it{idx});");
                                    }
                                    w.WriteLine("break;");
                                }
                            }
                            for (int i = 0; i < elemMembers.Length; i++)
                            {
                                if (!phase1Elems[i] || (elemMembers[i].IsUnwrapped && !elemMembers[i].IsChoice)) continue;
                                using (w.Case(i.ToString(CultureInfo.InvariantCulture)))
                                using (w.Block())
                                {
                                    EmitMaterializeElementIntoTarget(w, coreAssembly, module, model, modelIndex, elemMembers[i], string.Create(CultureInfo.InvariantCulture, $"__m{i} = "), ";", readModels, structModels, leafConvModels, leafConverters, dictReadPlans, canPendingBuffer, i, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                                    w.WriteLine("break;");
                                }
                            }
                        }
                        foreach (var (idx, ck, it, _) in unwrappedModelCols)
                        {
                            string itemDisplay = FormatTypeNoTupleNames(it, includeNullable: true);
                            w.WriteLine($"if (p.B{idx}Seen) __m{idx} = __uList{idx} is null ? {FormatEmptyCollectionExpr(ck, itemDisplay)} : {FormatCoreMaterializeCollectionExpr(string.Create(CultureInfo.InvariantCulture, $"__uList{idx}"), ck)};");
                        }
                        foreach (int idx in unwrappedScalarCols)
                        {
                            EmitMaterializeCollectionIntoTarget(w, coreAssembly, module, elemMembers[idx], string.Create(CultureInfo.InvariantCulture, $"__m{idx} = "), ";", readModels, structModels, leafConvModels, canPendingBuffer, idx, activePolyReadPlans, activeUnionReadPlans);
                        }
                    }
                    else
                    {
                        using (w.For("int __k = 0; __k < p.OrdN; __k++"))
                        {
                            w.WriteLine(elemMembers.Length <= 16
                                ? "int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);"
                                : "int __slot = p.Ord[__k];");
                            using (w.Switch("__slot"))
                            {
                                for (int i = 0; i < elemMembers.Length; i++)
                                {
                                    if (!phase1Elems[i]) continue;
                                    using (w.Case(i.ToString(CultureInfo.InvariantCulture)))
                                    using (w.Block())
                                    {
                                        EmitMaterializeElementIntoTarget(w, coreAssembly, module, model, modelIndex, elemMembers[i], string.Create(CultureInfo.InvariantCulture, $"__m{i} = "), ";", readModels, structModels, leafConvModels, leafConverters, dictReadPlans, canPendingBuffer, i, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                                        w.WriteLine("break;");
                                    }
                                }
                            }
                        }
                    }
                }

                var pendingLookup = new Dictionary<ISymbol, (string ValueExpr, string? SeenExpr, FastMember Member)>(SymbolEqualityComparer.Default);
                for (int i = 0; i < attrMembers.Length; i++)
                {
                    if (attrMembers[i].IsIgnoredWhenReading) continue;
                    var ap = attrMembers[i].Symbol;
                    var force = IsNullableValueType(attrMembers[i].Type) || attrMembers[i].Type.IsReferenceType ? "!" : "";
                    pendingLookup[ap] = (string.Create(CultureInfo.InvariantCulture, $"p.A{i}{force}"), string.Create(CultureInfo.InvariantCulture, $"p.A{i}Seen"), attrMembers[i]);
                }
                if (textMember is { } tmPropVal)
                {
                    var force = IsNullableValueType(tmPropVal.Type) || tmPropVal.Type.IsReferenceType ? "!" : "";
                    pendingLookup[tmPropVal.Symbol] = ("p.B0" + force, null, tmPropVal);
                }
                else
                {
                    for (int i = 0; i < elemMembers.Length; i++)
                    {
                        if (elemMembers[i].IsIgnoredWhenReading) continue;
                        var force = IsNullableValueType(elemMembers[i].Type) || elemMembers[i].Type.IsReferenceType ? "!" : "";
                        string valSrc = phase1Elems[i]
                            ? string.Create(CultureInfo.InvariantCulture, $"__m{i}")
                            : string.Create(CultureInfo.InvariantCulture, $"p.B{i}{force}");
                        pendingLookup[elemMembers[i].Symbol] = (valSrc, string.Create(CultureInfo.InvariantCulture, $"p.B{i}Seen"), elemMembers[i]);
                    }
                }

                w.WriteIndented(plan.UsesUnsafeConstructor
                    ? $"var m = {FormatUnsafeCtorCallName(modelIndex, model)}("
                    : $"var m = new {full}(");
                for (int cIdx = 0; cIdx < ctorInputParams.Length; cIdx++)
                {
                    if (cIdx > 0) w.Append(", ");
                    var param = ctorInputParams[cIdx];
                    ISymbol? match = null;
                    foreach (var kv in pendingLookup)
                    {
                        if (string.Equals(kv.Key.Name, param.Name, StringComparison.OrdinalIgnoreCase) &&
                            SymbolEqualityComparer.Default.Equals(kv.Value.Member.Type, param.Type))
                        {
                            match = kv.Key;
                            break;
                        }
                    }
                    if (match is not null)
                    {
                        handledByCtorOrInit.Add(match);
                        var (rawValExpr, seenExpr, matchedMember) = pendingLookup[match];
                        bool paramBang = param.Type.IsReferenceType || IsNullableValueType(param.Type);
                        string valExpr = paramBang && !rawValExpr.EndsWith('!')
                            ? rawValExpr + "!"
                            : rawValExpr;
                        string defExpr = FormatFastCtorDefault(param);
                        if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                        {
                            string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, param.Type, matchedMember.DefaultValue);
                            if (paramBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                            defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                        }
                        if (seenExpr is null)
                            w.Append(valExpr);
                        else
                            w.Append($"{seenExpr} ? {valExpr} : {defExpr}");
                    }
                    else
                    {
                        w.Append(FormatFastCtorDefault(param));
                    }
                }
                w.Append(')');
                if (!plan.UsesUnsafeConstructor && plan.Initializers.Length > 0)
                {
                    w.Append(" { ");
                    for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
                    {
                        if (initIdx > 0) w.Append(", ");
                        var initProp = plan.Initializers[initIdx];
                        handledByCtorOrInit.Add(initProp);
                        var (rawValExpr, seenExpr, matchedMember) = pendingLookup[initProp];
                        bool initBang = initProp.Type.IsReferenceType || IsNullableValueType(initProp.Type);
                        string valExpr = initBang && !rawValExpr.EndsWith('!')
                            ? rawValExpr + "!"
                            : rawValExpr;
                        string initTypeDisplay = FormatTypeNoTupleNames(initProp.Type, includeNullable: true);
                        string defExpr = "default(" + initTypeDisplay + ")" + (initBang ? "!" : "");
                        if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                        {
                            string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, initProp.Type, matchedMember.DefaultValue);
                            if (initBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                            defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                        }
                        w.Append($"{Escape(initProp.Name)} = ");
                        if (seenExpr is null)
                            w.Append(valExpr);
                        else
                            w.Append($"{seenExpr} ? {valExpr} : {defExpr}");
                    }
                    w.Append(" }");
                }
                w.AppendLine(";");
                if (plan.UsesUnsafeConstructor && plan.Initializers.Length > 0)
                {
                    for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
                    {
                        var initProp = plan.Initializers[initIdx];
                        handledByCtorOrInit.Add(initProp);
                        var (rawValExpr, seenExpr, matchedMember) = pendingLookup[initProp];
                        bool initBang = initProp.Type.IsReferenceType || IsNullableValueType(initProp.Type);
                        string valExpr = initBang && !rawValExpr.EndsWith('!')
                            ? rawValExpr + "!"
                            : rawValExpr;
                        string initTypeDisplay = FormatTypeNoTupleNames(initProp.Type, includeNullable: true);
                        string defExpr = "default(" + initTypeDisplay + ")" + (initBang ? "!" : "");
                        if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                        {
                            string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, initProp.Type, matchedMember.DefaultValue);
                            if (initBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                            defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                        }
                        int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, initProp));
                        string targetArg = initProp.ContainingType.IsValueType ? "ref m" : "m";
                        w.WriteLine($"{FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, initProp.ContainingType)}({targetArg}, {(seenExpr is null ? valExpr : seenExpr + " ? " + valExpr + " : " + defExpr)});");
                    }
                }
            }
            else if (model.TypeKind == TypeKind.Struct && plan.Constructor is { IsImplicitlyDeclared: true })
            {
                w.WriteLine($"var m = default({full});");
            }
            else
            {
                w.WriteLine($"var m = new {full}();");
            }

            for (int i = 0; i < attrMembers.Length; i++)
            {
                var am = attrMembers[i];
                if (am.IsIgnoredWhenReading) continue;
                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(am.Symbol))
                    continue;
                var force = IsNullableValueType(am.Type) || am.Type.IsReferenceType ? "!" : "";
                string assign = FormatFastMaterializeAssign(model, am, modelIndex, plan, metaProps, string.Create(CultureInfo.InvariantCulture, $"p.A{i}{force}"));
                w.WriteLine($"if (p.A{i}Seen) {assign}");
            }
            if (textMember is { } tm)
            {
                if (handledByCtorOrInit is null || !handledByCtorOrInit.Contains(tm.Symbol))
                {
                    var force = IsNullableValueType(tm.Type) || tm.Type.IsReferenceType ? "!" : "";
                    w.WriteLine(FormatFastMaterializeAssign(model, tm, modelIndex, plan, metaProps, "p.B0" + force));
                }
                EmitFastApplyDefaultsOnRead(w, coreAssembly, model, modelIndex, plan, metaProps, attrMembers, [], handledByCtorOrInit);
                w.WriteReturn("m");
            }
            else if (phase1Elems is not null)
            {
                bool anyUnboundNonUnwrapped = false;
                bool anyUnboundUnwrapped = false;
                for (int i = 0; i < elemMembers.Length; i++)
                {
                    if (elemMembers[i].IsIgnoredWhenReading) continue;
                    if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(elemMembers[i].Symbol))
                        continue;
                    if (elemMembers[i].IsUnwrapped) anyUnboundUnwrapped = true;
                    else anyUnboundNonUnwrapped = true;
                }
                if (anyUnboundNonUnwrapped)
                {
                    using (w.For("int __k = 0; __k < p.OrdN; __k++"))
                    {
                        w.WriteLine(elemMembers.Length <= 16
                            ? "int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);"
                            : "int __slot = p.Ord[__k];");
                        using (w.Switch("__slot"))
                        {
                            for (int i = 0; i < elemMembers.Length; i++)
                            {
                                if (elemMembers[i].IsIgnoredWhenReading || elemMembers[i].IsUnwrapped) continue;
                                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(elemMembers[i].Symbol))
                                    continue;
                                var force = IsNullableValueType(elemMembers[i].Type) || elemMembers[i].Type.IsReferenceType ? "!" : "";
                                string valSrc = phase1Elems[i]
                                    ? string.Create(CultureInfo.InvariantCulture, $"__m{i}{force}")
                                    : string.Create(CultureInfo.InvariantCulture, $"p.B{i}{force}");
                                string assign = FormatFastMaterializeAssign(model, elemMembers[i], modelIndex, plan, metaProps, valSrc);
                                w.WriteLine($"case {i}: if (p.B{i}Seen) {assign} break;");
                            }
                        }
                    }
                }
                if (anyUnboundUnwrapped)
                {
                    using (w.For("int __k = 0; __k < p.OrdN; __k++"))
                    {
                        w.WriteLine(elemMembers.Length <= 16
                            ? "int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);"
                            : "int __slot = p.Ord[__k];");
                        using (w.Switch("__slot"))
                        {
                            for (int i = 0; i < elemMembers.Length; i++)
                            {
                                if (elemMembers[i].IsIgnoredWhenReading || !elemMembers[i].IsUnwrapped) continue;
                                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(elemMembers[i].Symbol))
                                    continue;
                                var force = IsNullableValueType(elemMembers[i].Type) || elemMembers[i].Type.IsReferenceType ? "!" : "";
                                string assign = FormatFastMaterializeAssign(model, elemMembers[i], modelIndex, plan, metaProps, string.Create(CultureInfo.InvariantCulture, $"__m{i}{force}"));
                                w.WriteLine($"case {i}: if (p.B{i}Seen) {assign} break;");
                            }
                        }
                    }
                }
                EmitFastApplyDefaultsOnRead(w, coreAssembly, model, modelIndex, plan, metaProps, attrMembers, elemMembers, handledByCtorOrInit);
                w.WriteReturn("m");
            }
            else
            {
                bool anyRemainingElem = false;
                for (int i = 0; i < elemMembers.Length; i++)
                {
                    if (elemMembers[i].IsIgnoredWhenReading) continue;
                    anyRemainingElem = true;
                    break;
                }
                if (anyRemainingElem)
                {
                    using (w.For("int __k = 0; __k < p.OrdN; __k++"))
                    {
                        w.WriteLine(elemMembers.Length <= 16
                            ? "int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);"
                            : "int __slot = p.Ord[__k];");
                        using (w.Switch("__slot"))
                        {
                            for (int i = 0; i < elemMembers.Length; i++)
                            {
                                if (elemMembers[i].IsIgnoredWhenReading) continue;
                                using (w.Case(i.ToString(CultureInfo.InvariantCulture)))
                                {
                                    EmitMaterializeProperty(w, coreAssembly, module, model, modelIndex, plan, metaProps, elemMembers[i], readModels, structModels, leafConvModels, leafConverters, dictReadPlans, canPendingBuffer, i, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                                    w.WriteLine("break;");
                                }
                            }
                        }
                    }
                }
                EmitFastApplyDefaultsOnRead(w, coreAssembly, model, modelIndex, plan, metaProps, attrMembers, elemMembers, handledByCtorOrInit);
                w.WriteReturn("m");
            }
        }
    }

    private static void EmitFastApplyDefaultsOnRead(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps,
        FastMember[] attrMembers,
        FastMember[] elemMembers,
        HashSet<ISymbol>? handledByCtorOrInit)
    {
        bool any = false;
        for (int i = 0; i < attrMembers.Length; i++)
        {
            var am = attrMembers[i];
            if (am.IsIgnoredWhenReading || !am.HasDefaultValue) continue;
            if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(am.Symbol)) continue;
            any = true;
            break;
        }
        if (!any)
        {
            for (int i = 0; i < elemMembers.Length; i++)
            {
                var em = elemMembers[i];
                if (em.IsIgnoredWhenReading || !em.HasDefaultValue) continue;
                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(em.Symbol)) continue;
                any = true;
                break;
            }
        }
        if (!any) return;

        using (w.If("Options.ApplyDefaultValuesOnRead"))
        {
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var am = attrMembers[i];
                if (am.IsIgnoredWhenReading || !am.HasDefaultValue) continue;
                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(am.Symbol)) continue;
                string assign = FormatFastMaterializeAssign(model, am, modelIndex, plan, metaProps, FormatFastDefaultAssignExpr(coreAssembly, am.Type, am.DefaultValue));
                w.WriteLine($"if (!p.A{i}Seen) {assign}");
            }
            for (int i = 0; i < elemMembers.Length; i++)
            {
                var em = elemMembers[i];
                if (em.IsIgnoredWhenReading || !em.HasDefaultValue) continue;
                if (handledByCtorOrInit is not null && handledByCtorOrInit.Contains(em.Symbol)) continue;
                string assign = FormatFastMaterializeAssign(model, em, modelIndex, plan, metaProps, FormatFastDefaultAssignExpr(coreAssembly, em.Type, em.DefaultValue));
                w.WriteLine($"if (!p.B{i}Seen) {assign}");
            }
        }
    }

    private static void EmitMaterializeProperty(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, int modelIndex,
        FastReadConstructionPlan plan, IPropertySymbol[] metaProps, in FastMember member,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> leafConvModels, LeafConverterRegistry leafConverters, DictReadPlanTable dictReadPlans,
        bool canPendingBuffer, int i, INamedTypeSymbol? contextType, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, ArrayItemPlanTable? arrayItemReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var (prefix, suffix) = FormatFastMaterializeAssignWrap(model, member, modelIndex, plan, metaProps);
        EmitMaterializeElementIntoTarget(w, coreAssembly, module, model, modelIndex, member, prefix, suffix, readModels, structModels, leafConvModels, leafConverters, dictReadPlans, canPendingBuffer, i, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
    }

    private static void EmitMaterializeElementIntoTarget(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        in FastMember member,
        string assignPrefix,
        string assignSuffix,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        LeafConverterRegistry leafConverters,
        DictReadPlanTable dictReadPlans,
        bool canPendingBuffer,
        int i,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        ArrayItemPlanTable? arrayItemReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        if (member.IsChoice)
        {
            EmitChoiceMaterializeMember(w, model, modelIndex, member, i, assignPrefix, assignSuffix, coreAssembly, module, readModels, structModels, leafConvModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans, canPendingBuffer, contextType);
            return;
        }
        if (member.HasComplexArrayRules && arrayItemReadPlans is not null && arrayItemReadPlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
        {
            string arrXmlArg = arrLevel.UsesXmlForLeafConv ? ", __xml" : "";
            string arrNullExpr = (member.Type.IsValueType && !IsNullableValueType(member.Type)) ? "default" : (IsNullableValueType(member.Type) ? "null" : "null!");
            w.WriteLine($"if (p.B{i}Seen) {assignPrefix}(p.B{i} is null ? {arrNullExpr} : MaterializeArrLevel_{arrLevel.Id}(p.B{i}{arrXmlArg})){assignSuffix}");
            return;
        }
        if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, member.Type, out var lcEntry) && lcEntry is not null)
        {
            EmitFastReadLeafConverterAssign(w, coreAssembly, member, lcEntry, i, assignPrefix, assignSuffix);
            return;
        }
        var t = UnwrapNullable(coreAssembly, member.Type);
        if ((t is INamedTypeSymbol named && IsReadSupportedScalarOrEnum(coreAssembly, named, contextType)) || IsByteArray(t))
        {
            var force = IsNullableValueType(member.Type) || member.Type.IsReferenceType ? "!" : "";
            w.WriteLine($"if (p.B{i}Seen) {assignPrefix}p.B{i}{force}{assignSuffix}");
        }
        else if (t is INamedTypeSymbol rawNested && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNested)) && readModels.Contains(NormalizeTupleNamedType(rawNested)))
        {
            INamedTypeSymbol nested = NormalizeTupleNamedType(rawNested);
            bool nestedIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(nested);
            bool nestedIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(nested);
            string nestedFull = FormatTypeNoTupleNames(nested);
            bool isNullableStruct = nested.TypeKind == TypeKind.Struct && IsNullableValueType(member.Type);
            string xmlArg = leafConvModels.Contains(nested) ? ", __xml" : "";
            string matMethod = (nestedIsUnion ? "MaterializeUnion" : (nestedIsPoly ? "MaterializePoly" : "Materialize")) + FastMethodName(nested);
            string valExpr;
            if (structModels.Contains(nested))
            {
                if (isNullableStruct)
                    valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{i}Null ? ({nestedFull}?)null : ({nestedFull}?){matMethod}(in p.B{i}{xmlArg})");
                else if (member.Type.IsReferenceType)
                    valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{i}Null ? null! : {matMethod}(in p.B{i}{xmlArg})");
                else
                    valExpr = string.Create(CultureInfo.InvariantCulture, $"{matMethod}(in p.B{i}{xmlArg})");
            }
            else if (isNullableStruct)
            {
                valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{i} is null ? ({nestedFull}?)null : ({nestedFull}?){matMethod}(p.B{i}{xmlArg})");
            }
            else if (nested.TypeKind == TypeKind.Struct)
            {
                valExpr = string.Create(CultureInfo.InvariantCulture, $"{matMethod}(p.B{i}!{xmlArg})");
            }
            else
            {
                valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{i} is null ? null! : {matMethod}(p.B{i}{xmlArg})");
            }
            w.WriteLine($"if (p.B{i}Seen) {assignPrefix}{valExpr}{assignSuffix}");
        }
        else if (TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out _))
        {
            EmitMaterializeCollectionIntoTarget(w, coreAssembly, module, member, assignPrefix, assignSuffix, readModels, structModels, leafConvModels, canPendingBuffer, i, activePolyReadPlans, activeUnionReadPlans);
        }
        else if (dictReadPlans.TryGet(member.Type, out var dictPlan) && dictPlan is not null)
        {
            string xmlArg = dictPlan.NeedsXml ? ", __xml" : "";
            string valExpr = string.Create(CultureInfo.InvariantCulture, $"p.B{i} is null ? null! : __MatDict_{dictPlan.Id}(p.B{i}{xmlArg})");
            w.WriteLine($"if (p.B{i}Seen) {assignPrefix}{valExpr}{assignSuffix}");
        }
    }

    private static (string Prefix, string Suffix) FormatFastMaterializeAssignWrap(
        INamedTypeSymbol model,
        in FastMember member,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps)
    {
        if (member.Property is { } p && plan.UsesUnsafeInitSetters && p.SetMethod?.IsInitOnly == true)
        {
            int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, p));
            string targetArg = p.ContainingType.IsValueType ? "ref m" : "m";
            return (FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, p.ContainingType) + "(" + targetArg + ", ", ");");
        }
        return (FormatFastMemberAccess(model, member, "m") + " = ", ";");
    }

    private static void EmitMaterializeCollectionIntoTarget(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module,
        in FastMember member, string assignPrefix, string assignSuffix,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> leafConvModels, bool canPendingBuffer, int i, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var itemType);
        var itemDisplay = FormatTypeNoTupleNames(itemType, includeNullable: true);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var isNestedPending = itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && readModels.Contains(NormalizeTupleNamedType(rawNn));
        bool isNullableVal = IsNullableValueType(member.Type);
        string nullAssignExpr = "null!";
        string bVar = string.Create(CultureInfo.InvariantCulture, $"p.B{i}");
        if (isNestedPending)
        {
            var itemModel = NormalizeTupleNamedType((INamedTypeSymbol)itemNamed);
            bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemModel);
            bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemModel);
            string itemMatMethod = (itemIsUnion ? "MaterializeUnion" : "Materialize") + FastMethodName(itemModel);
            bool itemIsNullableStruct = itemModel.TypeKind == TypeKind.Struct && IsNullableValueType(itemType);
            string itemModelFull = FormatTypeNoTupleNames(itemModel);
            string xmlArg = leafConvModels.Contains(itemModel) ? ", __xml" : "";
            bool isStructItem = structModels.Contains(itemModel);
            bool usesBuf = canPendingBuffer && isStructItem;
            using (w.If(bVar + "Seen"))
            {
                if (usesBuf)
                {
                    bool hasNullFlag = (member.Type.IsReferenceType || IsNullableValueType(member.Type)) && !member.IsUnwrapped;
                    if (hasNullFlag)
                    {
                        w.WriteLine($"if ({bVar}Null) {assignPrefix}{nullAssignExpr}{assignSuffix}");
                        using (w.Else())
                        {
                            EmitBufBody();
                        }
                    }
                    else
                    {
                        EmitBufBody();
                    }

                    void EmitBufBody()
                    {
                        w.WriteLine($"var __span = {bVar}.Span;");
                        if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                        {
                            string emptyExpr = colKind == FastCollectionKind.ImmutableArray
                                ? "global::System.Collections.Immutable.ImmutableArray<" + itemDisplay + ">.Empty"
                                : "global::System.Array.Empty<" + itemDisplay + ">()";
                            string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                            w.WriteLine($"if (__span.Length == 0) {assignPrefix}{emptyExpr}{assignSuffix}");
                            using (w.Else())
                            {
                                w.WriteLine($"var __arr = new {itemDisplay}[__span.Length];");
                                if (itemIsNullableStruct)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __span[__j].__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __span[__j]{xmlArg});");
                                else
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {itemMatMethod}(in __span[__j]{xmlArg});");
                                w.WriteLine($"{assignPrefix}{arrExpr}{assignSuffix}");
                            }
                        }
                        else
                        {
                            w.WriteLine($"var __items = new System.Collections.Generic.List<{itemDisplay}>(__span.Length);");
                            if (itemIsNullableStruct)
                                w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add(__span[__j].__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __span[__j]{xmlArg}));");
                            else
                                w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add({itemMatMethod}(in __span[__j]{xmlArg}));");
                            w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr("__items", colKind)}{assignSuffix}");
                        }
                    }
                }
                else
                {
                    using (w.If(bVar + " is not null"))
                    {
                        if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                        {
                            string emptyExpr = colKind == FastCollectionKind.ImmutableArray
                                ? "global::System.Collections.Immutable.ImmutableArray<" + itemDisplay + ">.Empty"
                                : "global::System.Array.Empty<" + itemDisplay + ">()";
                            string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                            w.WriteLine($"if ({bVar}.Count == 0) {assignPrefix}{emptyExpr}{assignSuffix}");
                            using (w.Else())
                            {
                                w.WriteLine($"var __arr = new {itemDisplay}[{bVar}.Count];");
                                if (itemIsPoly)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {bVar}[__j] is null ? null! : MaterializePoly{FastMethodName(itemModel)}({bVar}[__j]{xmlArg});");
                                else if (isStructItem && itemIsNullableStruct)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = {bVar}[__j]; __arr[__j] = __it.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __it{xmlArg}); }}");
                                else if (isStructItem)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = {bVar}[__j]; __arr[__j] = {itemMatMethod}(in __it{xmlArg}); }}");
                                else if (itemIsNullableStruct)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = {bVar}[__j]; __arr[__j] = (__it is null || __it.__IsNull) ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(__it{xmlArg}); }}");
                                else if (itemIsUnion)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {bVar}[__j] is null ? null! : {itemMatMethod}({bVar}[__j]{xmlArg});");
                                else
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = Materialize{FastMethodName(itemModel)}({bVar}[__j]{xmlArg});");
                                w.WriteLine($"{assignPrefix}{arrExpr}{assignSuffix}");
                            }
                        }
                        else
                        {
                            w.WriteLine($"var __items = new System.Collections.Generic.List<{itemDisplay}>({bVar}.Count);");
                            if (itemIsPoly)
                                w.WriteLine($"foreach (var __it in {bVar}) __items.Add(__it is null ? null! : MaterializePoly{FastMethodName(itemModel)}(__it{xmlArg}));");
                            else if (isStructItem && itemIsNullableStruct)
                                w.WriteLine($"for (int __j = 0; __j < {bVar}.Count; __j++) {{ var __it = {bVar}[__j]; __items.Add(__it.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __it{xmlArg})); }}");
                            else if (isStructItem)
                                w.WriteLine($"for (int __j = 0; __j < {bVar}.Count; __j++) {{ var __it = {bVar}[__j]; __items.Add({itemMatMethod}(in __it{xmlArg})); }}");
                            else if (itemIsNullableStruct)
                                w.WriteLine($"foreach (var __it in {bVar}) __items.Add((__it is null || __it.__IsNull) ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(__it{xmlArg}));");
                            else if (itemIsUnion)
                                w.WriteLine($"foreach (var __it in {bVar}) __items.Add(__it is null ? null! : {itemMatMethod}(__it{xmlArg}));");
                            else
                                w.WriteLine($"foreach (var __it in {bVar}) __items.Add(Materialize{FastMethodName(itemModel)}(__it{xmlArg}));");
                            w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr("__items", colKind)}{assignSuffix}");
                        }
                    }
                    if (colKind != FastCollectionKind.ImmutableArray || isNullableVal)
                    {
                        using (w.Else())
                        {
                            w.WriteLine($"{assignPrefix}{nullAssignExpr}{assignSuffix}");
                        }
                    }
                }
            }
        }
        else
        {
            if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ListInterface)
            {
                w.WriteLine($"if ({bVar}Seen) {assignPrefix}{bVar}!{assignSuffix}");
            }
            else if (colKind == FastCollectionKind.ImmutableArray)
            {
                if (isNullableVal)
                    w.WriteLine($"if ({bVar}Seen) {{ if ({bVar} is null) {assignPrefix}null!{assignSuffix} else {assignPrefix}__ToImmutableArray({bVar}){assignSuffix} }}");
                else
                    w.WriteLine($"if ({bVar}Seen) {assignPrefix}__ToImmutableArray({bVar}!){assignSuffix}");
            }
            else
            {
                w.WriteLine($"if ({bVar}Seen) {assignPrefix}{bVar} is null ? null! : {FormatCoreMaterializeCollectionExpr(bVar, colKind)}{assignSuffix}");
            }
        }
    }

    private static void EmitReadProperty(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> nsModels, DictReadPlanTable dictReadPlans, INamedTypeSymbol model,
        string bufferVar, int slot, bool supportsUtf8Literals, bool canConsumeNilBody, bool canFastScalars, bool packedOrd, bool canPendingBuffer, bool canResolveTag, bool canCaseInsensitiveFastRead, bool canUsePropItem, bool emitReqCtor, bool contextPreserveInitOnly, INamedTypeSymbol? contextType, string failStmt, bool recordMatSeq, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, ArrayItemPlanTable? arrayItemReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null, int? dispatchSlot = null)
    {
        bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxArg = hasPolyRead ? ", in __pctx" : "";
        string preValFalse = hasPolyRead ? ", false" : "";
        string nilDisallowGuard = hasPolyRead
            ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
            : "if (__disallowOpt) " + failStmt;
        var xmlName = member.XmlName;
        var ns = member.NamespaceOrNull;
        var tagVar = canResolveTag ? "__local" : "__tag";
        var nsVar = canResolveTag ? "__ns" : "r.NamespaceUri";
        var nsCheck = " && " + nsVar + " == " + (ns is null ? "null" : Literal(ns));
        var tagCheck = canCaseInsensitiveFastRead
            ? "(__ignoreCase ? " + TagEqualsIgnoreCaseExpr(tagVar, xmlName, supportsUtf8Literals) + " : " + TagEqualsExpr(tagVar, xmlName, supportsUtf8Literals) + ")"
            : TagEqualsExpr(tagVar, xmlName, supportsUtf8Literals);
        if (dispatchSlot.HasValue)
            w.WriteLine(string.Create(CultureInfo.InvariantCulture, $"case {dispatchSlot.Value}:"));
        using (dispatchSlot.HasValue ? w.Block() : w.If(tagCheck + nsCheck))
        {
            if (member.IsIgnoredWhenReading)
            {
                if (!member.IsUnwrapped)
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                w.WriteLine($"if (!r.TrySkipElement(__tag)) {failStmt}");
                if (!member.IsUnwrapped)
                    w.WriteLine($"{bufferVar}Seen = true;");
                w.WriteLine("continue;");
                return;
            }
            string ordPush = packedOrd
                ? string.Create(CultureInfo.InvariantCulture, $"p.Ord |= ((ulong){slot} << (p.OrdN * 4)); p.OrdN++;")
                : string.Create(CultureInfo.InvariantCulture, $"p.Ord[p.OrdN] = {slot}; p.OrdN++;");
            string matPush = recordMatSeq
                ? string.Create(CultureInfo.InvariantCulture, $"(p.MatSeq ??= new global::System.Collections.Generic.List<int>()).Add({slot});")
                : "";
            if (member.IsLeafConverter)
            {
                bool lcCanBeNull = member.Type.IsReferenceType || IsNullableValueType(member.Type);
                using (w.If("r.HasAttributes && r.IsNilElement()"))
                {
                    w.WriteLine(nilDisallowGuard);
                    if (!lcCanBeNull)
                    {
                        w.WriteLine(failStmt);
                    }
                    else
                    {
                        if (!member.IsSetNullable)
                            w.WriteLine($"if (__respectNullable) {failStmt}");
                        w.WriteLine(canConsumeNilBody
                            ? $"if (!r.TryConsumeNilElementBody()) {failStmt}"
                            : $"if (!r.IsSelfClosing || r.StructuralError) {failStmt}");
                        w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                        w.WriteLine($"{bufferVar}Null = true;");
                        w.WriteLine(ordPush);
                        if (matPush.Length > 0) w.WriteLine(matPush);
                        w.WriteLine($"{bufferVar}Seen = true;");
                        w.WriteLine("continue;");
                    }
                }
                w.WriteLine($"if (r.StructuralError || {bufferVar}Seen) {failStmt}");
                w.WriteLine($"if (!r.TryCaptureCurrentElementSlice(out {bufferVar}Start, out {bufferVar}Len, out {bufferVar}Ns, out {bufferVar}Depth)) {failStmt}");
                w.WriteLine(ordPush);
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine($"{bufferVar}Seen = true;");
                w.WriteLine("continue;");
                return;
            }
            var t = UnwrapNullable(coreAssembly, member.Type);
            var covObj = t is INamedTypeSymbol rawCovObj ? NormalizeTupleNamedType(rawCovObj) : null;
            bool covIsPoly = covObj is not null && activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(covObj);
            bool covIsUnion = covObj is not null && activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(covObj);
            bool isNestedStruct = covObj is not null && IsFastEligibleModelKind(coreAssembly, module, covObj) && structModels.Contains(covObj);
            bool isBufField = UsesPendingBuffer(coreAssembly, module, member.Type, structModels, canPendingBuffer);
            if (member.IsUnwrapped)
            {
                EmitReadUnwrappedCollectionItem(w, coreAssembly, module, member, readModels, structModels, bufferVar, ordPush, matPush, canConsumeNilBody, canFastScalars, isBufField, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, activePolyReadPlans, activeUnionReadPlans);
                return;
            }
            if (member.HasComplexArrayRules && arrayItemReadPlans is not null && arrayItemReadPlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
            {
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                using (w.If("r.HasAttributes && r.IsNilElement()"))
                {
                    if (!member.ArrayIsNullable || (!member.Type.IsReferenceType && !IsNullableValueType(member.Type)))
                    {
                        w.WriteLine(failStmt);
                    }
                    else
                    {
                        w.WriteLine(nilDisallowGuard);
                        if (!member.IsSetNullable)
                            w.WriteLine($"if (__respectNullable) {failStmt}");
                        w.WriteLine(canConsumeNilBody
                            ? $"if (!r.TryConsumeNilElementBody()) {failStmt}"
                            : $"if (!r.IsSelfClosing || r.StructuralError) {failStmt}");
                        w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                        w.WriteLine($"{bufferVar} = null!;");
                        w.WriteLine(ordPush);
                        if (matPush.Length > 0) w.WriteLine(matPush);
                        w.WriteLine($"{bufferVar}Seen = true;");
                        w.WriteLine("continue;");
                    }
                }
                w.WriteLine($"if (r.HasAttributes || r.StructuralError || {bufferVar}Seen) {failStmt}");
                w.WriteLine($"var __al = ReadArrLevel_{arrLevel.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                w.WriteLine($"if (__al is null) {failStmt}");
                w.WriteLine($"{bufferVar} = __al;");
                w.WriteLine(ordPush);
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine($"{bufferVar}Seen = true;");
                w.WriteLine("continue;");
                return;
            }
            if (member.Type.IsReferenceType || IsNullableValueType(member.Type))
            {
                using (w.If("r.IsNilElement()"))
                {
                    w.WriteLine(nilDisallowGuard);
                    if (!member.IsSetNullable)
                        w.WriteLine($"if (__respectNullable) {failStmt}");
                    w.WriteLine(canConsumeNilBody
                        ? $"if (!r.TryConsumeNilElementBody()) {failStmt}"
                        : $"if (!r.IsSelfClosing || r.StructuralError) {failStmt}");
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    w.WriteLine(isNestedStruct || isBufField ? $"{bufferVar}Null = true;" : $"{bufferVar} = null!;");
                    w.WriteLine(ordPush);
                    if (matPush.Length > 0) w.WriteLine(matPush);
                    w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                }
            }
            else if (covIsUnion && covObj is not null && covObj.TypeKind == TypeKind.Struct)
            {
                using (w.If("r.IsNilElement()"))
                {
                    w.WriteLine(nilDisallowGuard);
                    w.WriteLine(canConsumeNilBody
                        ? $"if (!r.TryConsumeNilElementBody()) {failStmt}"
                        : $"if (!r.IsSelfClosing || r.StructuralError) {failStmt}");
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    w.WriteLine($"{bufferVar} = new Pending{FastMethodName(covObj)} {{ Kind = -1 }};");
                    w.WriteLine(ordPush);
                    if (matPush.Length > 0) w.WriteLine(matPush);
                    w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                }
            }
            if (covIsUnion && covObj is not null)
            {
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                w.WriteLine($"if (r.StructuralError || {bufferVar}Seen) {failStmt}");
                if (isNestedStruct)
                {
                    w.WriteLine($"if (!ReadUnion{FastMethodName(covObj)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out {bufferVar})) {failStmt}");
                }
                else
                {
                    w.WriteLine($"var __uv = ReadUnion{FastMethodName(covObj)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteLine($"if (__uv is null) {failStmt}");
                    w.WriteLine($"{bufferVar} = __uv;");
                }
                w.WriteLine(ordPush);
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine($"{bufferVar}Seen = true;");
                w.WriteLine("continue;");
                return;
            }
            if (covIsPoly && covObj is not null)
            {
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                w.WriteLine($"if (r.StructuralError || {bufferVar}Seen) {failStmt}");
                w.WriteLine($"var __v = ReadPoly{FastMethodName(covObj)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                w.WriteLine($"if (__v is null) {failStmt}");
                w.WriteLine($"{bufferVar} = __v;");
                w.WriteLine(ordPush);
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine($"{bufferVar}Seen = true;");
                w.WriteLine("continue;");
                return;
            }
            bool branchModelAttrs = covObj is not null && IsFastEligibleModelKind(coreAssembly, module, covObj)
                && readModels.Contains(covObj) && HasAttributeProperties(coreAssembly, covObj);
            bool branchAttrSelfClosing = branchModelAttrs && GetTextMember(coreAssembly, covObj!) is null;
            string? emptyScalarExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, t, contextType);
            if (emptyScalarExpr is not null)
            {
                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                {
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    w.WriteLine($"{bufferVar} = {emptyScalarExpr};");
                    w.WriteLine(ordPush);
                    w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                }
            }
            bool covNested = !branchAttrSelfClosing && covObj is not null && IsFastEligibleModelKind(coreAssembly, module, covObj) && readModels.Contains(covObj)
                && GetTextMember(coreAssembly, covObj) is null && !HasEffectiveRequiredMember(coreAssembly, module, covObj, contextPreserveInitOnly);
            bool covColl = !covNested && !branchAttrSelfClosing && TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out _);
            DictReadPlan? covDictPlan = null;
            bool covDict = !covNested && !covColl && !branchAttrSelfClosing && dictReadPlans.TryGet(member.Type, out covDictPlan) && covDictPlan is not null;
            if (covNested || covColl || covDict)
            {
                using (w.If("!r.HasAttributes && r.IsSelfClosing"))
                {
                    w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
                    if (covNested)
                    {
                        if (HasRequiredCtorParameter(coreAssembly, module, covObj!, contextPreserveInitOnly))
                            w.WriteLine($"if (__respectReqCtor) {failStmt}");
                        w.WriteLine(isNestedStruct
                            ? $"{bufferVar} = default;"
                            : $"{bufferVar} = new Pending{FastMethodName(covObj!)}();");
                    }
                    else if (covDict)
                    {
                        w.WriteLine($"{bufferVar} = new global::System.Collections.Generic.Dictionary<string, {covDictPlan!.PendingValueDisplay}>();");
                    }
                    else if (isBufField)
                    {
                        w.WriteLine($"{bufferVar} = default;");
                    }
                    else
                    {
                        w.WriteLine($"{bufferVar} = new System.Collections.Generic.List<{CollectionItemDisplay(coreAssembly, module, t, readModels, activePolyReadPlans)}>();");
                    }
                    w.WriteLine(ordPush);
                    if (matPush.Length > 0) w.WriteLine(matPush);
                    w.WriteLine($"{bufferVar}Seen = true;");
                    w.WriteLine("continue;");
                }
            }
            if (branchAttrSelfClosing)
                w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failStmt}");
            else if (branchModelAttrs)
                w.WriteLine($"if (r.IsSelfClosing || r.IsNilElement() || r.StructuralError) {failStmt}");
            else
                w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
            w.WriteLine($"if ({bufferVar}Seen) {failStmt}");
            if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
            {
                if (namedScalar.TypeKind == TypeKind.Enum)
                {
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(namedScalar)}(__txt, out var __ev)) {failStmt}");
                    w.WriteLine($"{bufferVar} = __ev;");
                }
                else if (CoreAssemblyCache.Get(coreAssembly).IsUriType(namedScalar))
                {
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)) {failStmt}");
                    w.WriteLine($"{bufferVar} = __sv;");
                }
                else
                {
                    string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, member.Type) : null;
                    if (fastRead is not null)
                    {
                        w.WriteLine($"if (!r.{fastRead}(out var __sv)) {failStmt}");
                        w.WriteLine($"{bufferVar} = __sv;");
                    }
                    else
                    {
                        w.WriteLine("var __txt = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                        w.WriteLine($"{bufferVar} = {EmitScalarParse(coreAssembly, member.Type, "__txt")};");
                    }
                }
            }
            else if (IsByteArray(t))
            {
                w.WriteLine($"if (!r.TryReadBase64(out var __sv)) {failStmt}");
                w.WriteLine($"{bufferVar} = __sv;");
            }
            else if (covObj is not null && IsFastEligibleModelKind(coreAssembly, module, covObj) && readModels.Contains(covObj))
            {
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                if (isNestedStruct)
                {
                    w.WriteLine($"if (!Read{FastMethodName(covObj)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out {bufferVar})) {failStmt}");
                }
                else
                {
                    w.WriteLine($"var __v = Read{FastMethodName(covObj)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                    w.WriteLine($"if (__v is null) {failStmt}");
                    w.WriteLine($"{bufferVar} = __v;");
                }
            }
            else if (TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out _))
            {
                EmitReadCollection(w, coreAssembly, module, member, readModels, structModels, nsModels, model, bufferVar, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, activePolyReadPlans, activeUnionReadPlans);
            }
            else if (dictReadPlans.TryGet(member.Type, out var readDictPlan) && readDictPlan is not null)
            {
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                w.WriteLine($"var __dv = __ReadDict_{readDictPlan.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                w.WriteLine($"if (__dv is null) {failStmt}");
                w.WriteLine($"{bufferVar} = __dv;");
            }
            w.WriteLine(ordPush);
            if (matPush.Length > 0) w.WriteLine(matPush);
            w.WriteLine($"{bufferVar}Seen = true;");
            w.WriteLine("continue;");
        }
    }

    private static string CollectionItemDisplay(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol propType, List<INamedTypeSymbol> readModels, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null)
    {
        TryClassifyFastCollection(coreAssembly, module, propType, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var itemNorm = itemNamed is INamedTypeSymbol rawNm ? NormalizeTupleNamedType(rawNm) : null;
        return itemNorm is not null && IsFastEligibleModelKind(coreAssembly, module, itemNorm) && readModels.Contains(itemNorm)
            ? (activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemNorm) ? "PendingPoly" : "Pending") + FastMethodName(itemNorm)
            : FormatTypeNoTupleNames(itemType, includeNullable: true);
    }

    private static void EmitReadCollection(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model,
        string bufferVar, bool supportsUtf8Literals, bool canConsumeNilBody, bool canFastScalars, bool canPendingBuffer, bool canResolveTag, bool canUsePropItem, bool emitReqCtor, bool contextPreserveInitOnly, INamedTypeSymbol? contextType, string failStmt, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxArg = hasPolyRead ? ", in __pctx" : "";
        string preValFalse = hasPolyRead ? ", false" : "";
        string nilDisallowGuard = hasPolyRead
            ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
            : "if (__disallowOpt) " + failStmt;
        TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        bool isNullableVal = IsNullableValueType(itemType);
        bool itemCanBeNull = isNullableVal || itemType.IsReferenceType;
        bool itemIsScalarOrEnum = (itemNamed is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType)) || IsByteArray(itemNamed);
        bool isBuf = UsesPendingBuffer(coreAssembly, module, member.Type, structModels, canPendingBuffer);
        if (!isBuf)
        {
            var itemDisplay = CollectionItemDisplay(coreAssembly, module, member.Type, readModels, activePolyReadPlans);
            w.WriteLine($"var __list = new System.Collections.Generic.List<{itemDisplay}>();");
            w.WriteLine($"{bufferVar} = __list;");
        }
        using (w.While("r.NextTag(out var __it)"))
        {
            if (canResolveTag)
                w.WriteLine($"if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) {failStmt}");
            var itTagVar = canResolveTag ? "__itLocal" : "__it";
            var itNsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
            var itPrefixGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
            string itemTagMatchExpr;
            if (member.ArrayItemElementName is { } explicitItemName)
                itemTagMatchExpr = TagEqualsExpr(itTagVar, explicitItemName, supportsUtf8Literals);
            else if (canUsePropItem && !string.Equals(member.XmlName, "Item", StringComparison.Ordinal))
                itemTagMatchExpr = "(__usePropItem ? " + TagEqualsExpr(itTagVar, member.XmlName, supportsUtf8Literals) + " : " + TagEqualsExpr(itTagVar, "Item", supportsUtf8Literals) + ")";
            else
                itemTagMatchExpr = TagEqualsExpr(itTagVar, "Item", supportsUtf8Literals);
            string itemNsCheck;
            if (member.ArrayItemNamespace is { } explicitItemNs)
            {
                itemNsCheck = explicitItemNs.Length == 0
                    ? " || " + itNsVar + " != null"
                    : " || !string.Equals(" + itNsVar + ", " + Literal(explicitItemNs) + ", global::System.StringComparison.Ordinal)";
            }
            else if (canUsePropItem && member.NamespaceOrNull is { } propItemNs)
            {
                itemNsCheck = " || (__usePropItem ? !string.Equals(" + itNsVar + ", " + Literal(propItemNs) + ", global::System.StringComparison.Ordinal) : " + itNsVar + " != null)";
            }
            else
            {
                itemNsCheck = " || " + itNsVar + " != null";
            }
            var itemCache = CoreAssemblyCache.Get(coreAssembly);
            var itemNorm = itemNamed is INamedTypeSymbol rawItemNm ? NormalizeTupleNamedType(rawItemNm) : null;
            bool itemIsModel = itemNorm is not null && IsFastEligibleModelKind(coreAssembly, module, itemNorm) && readModels.Contains(itemNorm);
            bool itemIsPoly = itemIsModel && activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemNorm!);
            bool itemIsUnion = itemIsModel && activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemNorm!);
            bool itemIsNullableStruct = itemIsModel && isNullableVal && itemNorm!.TypeKind == TypeKind.Struct;
            string? itemEmptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemNamed, contextType);
            string nilConsumeCheck = canConsumeNilBody ? "if (!r.TryConsumeNilElementBody()) " : "if (!r.IsSelfClosing || r.StructuralError) ";
            if (itemIsScalarOrEnum)
            {
                w.WriteLine($"if (!{itemTagMatchExpr}{itPrefixGuard}{itemNsCheck}) {failStmt}");
                if (itemCanBeNull)
                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __list.Add({(isNullableVal ? "null" : "null!")}); continue; }}");
                if (itemEmptyExpr is not null)
                {
                    w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                    w.WriteLine($"if (r.IsSelfClosing) {{ __list.Add({itemEmptyExpr}); continue; }}");
                }
                else
                {
                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                }
            }
            else if (itemIsPoly)
            {
                w.WriteLine($"if (!{itemTagMatchExpr}{itPrefixGuard}{itemNsCheck}) {failStmt}");
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __list.Add(null!); continue; }}");
            }
            else if (itemIsUnion)
            {
                var nn = itemNorm!;
                string nnSimple = FastMethodName(nn);
                bool itemIsNonNullStructUnion = nn.TypeKind == TypeKind.Struct && !isNullableVal;
                w.WriteLine($"if (!{itemTagMatchExpr}{itPrefixGuard}{itemNsCheck}) {failStmt}");
                if (itemIsNonNullStructUnion)
                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} {(isBuf ? bufferVar + ".AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ Kind = -1 }}{(isBuf ? "" : ")")}; continue; }}");
                else if (itemIsNullableStruct)
                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} {(isBuf ? bufferVar + ".AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(isBuf ? "" : ")")}; continue; }}");
                else
                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __list.Add(null!); continue; }}");
                w.WriteLine($"if (r.StructuralError) {failStmt}");
            }
            else if (itemIsModel)
            {
                var nn = itemNorm!;
                string nnSimple = FastMethodName(nn);
                bool hasAttrs = HasAttributeProperties(coreAssembly, nn);
                bool hasText = GetTextMember(coreAssembly, nn) is not null;
                w.WriteLine($"if (!{itemTagMatchExpr}{itPrefixGuard}{itemNsCheck}) {failStmt}");
                if (itemIsNullableStruct)
                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} {(isBuf ? bufferVar + ".AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(isBuf ? "" : ")")}; continue; }}");
                if (hasAttrs && !hasText)
                {
                    w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failStmt}");
                }
                else if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, nn, contextPreserveInitOnly))
                {
                    string reqCheck = HasRequiredCtorParameter(coreAssembly, module, nn, contextPreserveInitOnly) ? "if (__respectReqCtor) " + failStmt + " " : "";
                    w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                    if (isBuf)
                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}{bufferVar}.AddSlot() = default; continue; }}");
                    else if (structModels.Contains(nn))
                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__list.Add(default); continue; }}");
                    else
                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__list.Add(new Pending{nnSimple}()); continue; }}");
                }
                else
                {
                    w.WriteLine($"if ({(hasAttrs ? "" : "r.HasAttributes || ")}r.IsSelfClosing || r.StructuralError) {failStmt}");
                    if (hasAttrs)
                        w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failStmt}");
                }
            }
            else
            {
                w.WriteLine($"if (!{itemTagMatchExpr} || r.HasAttributes{itPrefixGuard} || r.IsSelfClosing{itemNsCheck}) {failStmt}");
            }
            if (IsByteArray(itemNamed))
            {
                w.WriteLine($"if (!r.TryReadBase64(out var __isv)) {failStmt}");
                w.WriteLine("__list.Add(__isv);");
            }
            else if (itemNamed is INamedTypeSymbol n && IsReadSupportedScalarOrEnum(coreAssembly, n, contextType))
            {
                if (n.TypeKind == TypeKind.Enum)
                {
                    w.WriteLine("var __itTxt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(n)}(__itTxt, out var __iev)) {failStmt}");
                    w.WriteLine("__list.Add(__iev);");
                }
                else if (itemCache.IsUriType(n))
                {
                    w.WriteLine("var __itTxt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__itTxt, out var __isv)) {failStmt}");
                    w.WriteLine("__list.Add(__isv);");
                }
                else
                {
                    string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
                    if (fastRead is not null)
                    {
                        w.WriteLine($"if (!r.{fastRead}(out var __isv)) {failStmt}");
                        w.WriteLine("__list.Add(__isv);");
                    }
                    else
                    {
                        w.WriteLine("var __itTxt = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                        w.WriteLine($"__list.Add({EmitScalarParse(coreAssembly, itemType, "__itTxt")});");
                    }
                }
            }
            else if (itemIsPoly)
            {
                var nn = itemNorm!;
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                w.WriteLine($"var __iv = ReadPoly{FastMethodName(nn)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                w.WriteLine($"if (__iv is null) {failStmt}");
                w.WriteLine("__list.Add(__iv);");
            }
            else if (itemIsUnion)
            {
                var nn = itemNorm!;
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                if (isBuf)
                {
                    w.WriteLine($"if (!ReadUnion{FastMethodName(nn)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out {bufferVar}.AddSlot())) {failStmt}");
                }
                else if (structModels.Contains(nn))
                {
                    w.WriteLine($"if (!ReadUnion{FastMethodName(nn)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __iv)) {failStmt}");
                    w.WriteLine("__list.Add(__iv);");
                }
                else
                {
                    w.WriteLine($"var __iv = ReadUnion{FastMethodName(nn)}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteLine($"if (__iv is null) {failStmt}");
                    w.WriteLine("__list.Add(__iv);");
                }
            }
            else if (itemIsModel)
            {
                var nn = itemNorm!;
                string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
                if (isBuf)
                {
                    w.WriteLine($"if (!Read{FastMethodName(nn)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out {bufferVar}.AddSlot())) {failStmt}");
                }
                else if (structModels.Contains(nn))
                {
                    w.WriteLine($"if (!Read{FastMethodName(nn)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out var __iv)) {failStmt}");
                    w.WriteLine("__list.Add(__iv);");
                }
                else
                {
                    w.WriteLine($"var __iv = Read{FastMethodName(nn)}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                    w.WriteLine($"if (__iv is null) {failStmt}");
                    w.WriteLine("__list.Add(__iv);");
                }
            }
        }
        w.WriteLine($"if (r.StructuralError) {failStmt}");
    }

    private static void EmitReadUnwrappedCollectionItem(SourceWriter w, IAssemblySymbol coreAssembly, IModuleSymbol module, in FastMember member,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels,
        string bufferVar, string ordPush, string matPush, bool canConsumeNilBody, bool canFastScalars, bool isBuf, bool emitReqCtor, bool contextPreserveInitOnly, INamedTypeSymbol? contextType, string failStmt, Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxArg = hasPolyRead ? ", in __pctx" : "";
        string preValFalse = hasPolyRead ? ", false" : "";
        string nilDisallowGuard = hasPolyRead
            ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
            : "if (__disallowOpt) " + failStmt;
        string nilConsumeCheck = canConsumeNilBody ? "if (!r.TryConsumeNilElementBody()) " : "if (!r.IsSelfClosing || r.StructuralError) ";
        TryClassifyFastCollection(coreAssembly, module, member.Type, out _, out var itemType);
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        bool isNullableVal = IsNullableValueType(itemType);
        bool itemCanBeNull = isNullableVal || itemType.IsReferenceType;
        bool itemIsScalarOrEnum = (itemNamed is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType)) || IsByteArray(itemNamed);

        w.WriteLine($"if (!{bufferVar}Seen) {{ {ordPush} {bufferVar}Seen = true; }}");
        if (!isBuf)
        {
            var itemDisplay = CollectionItemDisplay(coreAssembly, module, member.Type, readModels, activePolyReadPlans);
            w.WriteLine($"var __ulist = {bufferVar} ??= new System.Collections.Generic.List<{itemDisplay}>();");
        }

        if (itemIsScalarOrEnum)
        {
            var itemCache = CoreAssemblyCache.Get(coreAssembly);
            string? itemEmptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemNamed, contextType);
            if (itemCanBeNull)
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __ulist.Add({(isNullableVal ? "null" : "null!")}); continue; }}");
            if (itemEmptyExpr is not null)
            {
                w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                w.WriteLine($"if (r.IsSelfClosing) {{ __ulist.Add({itemEmptyExpr}); continue; }}");
            }
            else
            {
                w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
            }
            if (IsByteArray(itemNamed))
            {
                w.WriteLine($"if (!r.TryReadBase64(out var __usv)) {failStmt}");
                w.WriteLine("__ulist.Add(__usv);");
            }
            else if (itemNamed is INamedTypeSymbol n)
            {
                if (n.TypeKind == TypeKind.Enum)
                {
                    w.WriteLine("var __uTxt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(n)}(__uTxt, out var __uev)) {failStmt}");
                    w.WriteLine("__ulist.Add(__uev);");
                }
                else if (itemCache.IsUriType(n))
                {
                    w.WriteLine("var __uTxt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__uTxt, out var __usv)) {failStmt}");
                    w.WriteLine("__ulist.Add(__usv);");
                }
                else
                {
                    string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
                    if (fastRead is not null)
                    {
                        w.WriteLine($"if (!r.{fastRead}(out var __usv)) {failStmt}");
                        w.WriteLine("__ulist.Add(__usv);");
                    }
                    else
                    {
                        w.WriteLine("var __uTxt = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                        w.WriteLine($"__ulist.Add({EmitScalarParse(coreAssembly, itemType, "__uTxt")});");
                    }
                }
            }
            w.WriteLine("continue;");
            return;
        }

        var itemNorm = itemNamed is INamedTypeSymbol rawUnwNm ? NormalizeTupleNamedType(rawUnwNm) : null;
        if (itemNorm is not null && IsFastEligibleModelKind(coreAssembly, module, itemNorm) && readModels.Contains(itemNorm))
        {
            var nn = itemNorm;
            string nnSimple = FastMethodName(nn);
            bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(nn);
            bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(nn);
            string matSuffix = matPush.Length > 0 ? matPush + " " : "";
            string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
            if (itemIsPoly)
            {
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __ulist.Add(null!); {matSuffix}continue; }}");
                w.WriteLine($"var __uiv = ReadPoly{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                w.WriteLine($"if (__uiv is null) {failStmt}");
                w.WriteLine("__ulist.Add(__uiv);");
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine("continue;");
                return;
            }
            if (itemIsUnion)
            {
                bool itemIsNonNullStructUnion = nn.TypeKind == TypeKind.Struct && !isNullableVal;
                bool itemIsNullableStructUnion = isNullableVal && nn.TypeKind == TypeKind.Struct;
                string nilAssign;
                if (itemIsNonNullStructUnion)
                    nilAssign = isBuf ? $"{bufferVar}.AddSlot() = new Pending{nnSimple} {{ Kind = -1 }}; " : $"__ulist.Add(new Pending{nnSimple} {{ Kind = -1 }}); ";
                else if (itemIsNullableStructUnion)
                    nilAssign = isBuf ? $"{bufferVar}.AddSlot() = new Pending{nnSimple} {{ __IsNull = true }}; " : $"__ulist.Add(new Pending{nnSimple} {{ __IsNull = true }}); ";
                else
                    nilAssign = "__ulist.Add(null!); ";
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} {nilAssign}{matSuffix}continue; }}");
                if (isBuf)
                {
                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out {bufferVar}.AddSlot())) {failStmt}");
                }
                else if (structModels.Contains(nn))
                {
                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __uiv)) {failStmt}");
                    w.WriteLine("__ulist.Add(__uiv);");
                }
                else
                {
                    w.WriteLine($"var __uiv = ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteLine($"if (__uiv is null) {failStmt}");
                    w.WriteLine("__ulist.Add(__uiv);");
                }
                if (matPush.Length > 0) w.WriteLine(matPush);
                w.WriteLine("continue;");
                return;
            }
            bool itemIsNullableStruct = isNullableVal && nn.TypeKind == TypeKind.Struct;
            bool hasAttrs = HasAttributeProperties(coreAssembly, nn);
            bool hasText = GetTextMember(coreAssembly, nn) is not null;
            if (itemIsNullableStruct)
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} {(isBuf ? $"{bufferVar}.AddSlot() = " : "__ulist.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(isBuf ? "" : ")")}; {matSuffix}continue; }}");
            if (hasAttrs && !hasText)
            {
                w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failStmt}");
            }
            else if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, nn, contextPreserveInitOnly))
            {
                string reqCheck = HasRequiredCtorParameter(coreAssembly, module, nn, contextPreserveInitOnly) ? "if (__respectReqCtor) " + failStmt + " " : "";
                w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                if (isBuf)
                    w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}{bufferVar}.AddSlot() = default; {matSuffix}continue; }}");
                else if (structModels.Contains(nn))
                    w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__ulist.Add(default); {matSuffix}continue; }}");
                else
                    w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__ulist.Add(new Pending{nnSimple}()); {matSuffix}continue; }}");
            }
            else
            {
                w.WriteLine($"if ({(hasAttrs ? "" : "r.HasAttributes || ")}r.IsSelfClosing || r.StructuralError) {failStmt}");
                if (hasAttrs)
                    w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failStmt}");
            }

            if (isBuf)
            {
                w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out {bufferVar}.AddSlot())) {failStmt}");
            }
            else if (structModels.Contains(nn))
            {
                w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out var __uiv)) {failStmt}");
                w.WriteLine("__ulist.Add(__uiv);");
            }
            else
            {
                w.WriteLine($"var __uiv = Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                w.WriteLine($"if (__uiv is null) {failStmt}");
                w.WriteLine("__ulist.Add(__uiv);");
            }
            if (matPush.Length > 0) w.WriteLine(matPush);
            w.WriteLine("continue;");
        }
    }

    private static List<ITypeSymbol> ComputeFastReadRootEntries(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<ITypeSymbol> rootEntries,
        Dictionary<ITypeSymbol, int> requests,
        HashSet<INamedTypeSymbol> readModelSet,
        INamedTypeSymbol? contextType)
    {
        bool fastBase64 = CanEmitFastBase64Read(coreAssembly);
        bool canDictRead = CoreAssemblyCache.Get(coreAssembly).CanEmitDictionaryEntryKeyFastRead;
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
                    var itemNamed = NormalizeTupleNamedType(rawItemNamed);
                    if (IsReadSupportedScalarOrEnum(coreAssembly, itemNamed, contextType) ||
                        (IsFastEligibleModelKind(coreAssembly, module, itemNamed) && readModelSet.Contains(itemNamed)))
                    {
                        result.Add(rootType);
                    }
                }
            }
            else if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out var dictValType))
            {
                if (canDictRead && IsFastReadRootDictionaryValueEligible(coreAssembly, module, dictValType, readModelSet, fastBase64, depth: 0, contextType))
                    result.Add(rootType);
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                if (IsByteArray(unwrapped))
                {
                    if (fastBase64) result.Add(rootType);
                }
                else if (unwrapped is INamedTypeSymbol named && IsReadSupportedScalarOrEnum(coreAssembly, named, contextType))
                {
                    result.Add(rootType);
                }
            }
        }
        return result;
    }

    private static bool IsFastReadRootDictionaryValueEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valType,
        HashSet<INamedTypeSymbol> readModelSet,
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
                (IsReadSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawCn), contextType) ||
                 (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawCn)) && readModelSet.Contains(NormalizeTupleNamedType(rawCn))));
        }
        if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out var innerVal))
            return IsFastReadRootDictionaryValueEligible(coreAssembly, module, innerVal, readModelSet, fastBase64, depth + 1, contextType);
        var unwrapped = UnwrapNullable(coreAssembly, valType);
        if (IsByteArray(unwrapped)) return fastBase64;
        return unwrapped is INamedTypeSymbol rawNamed &&
            (IsReadSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawNamed), contextType) ||
             (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNamed)) && readModelSet.Contains(NormalizeTupleNamedType(rawNamed))));
    }

    private static string FormatEmptyCollectionExpr(FastCollectionKind colKind, string itemDisplay) => colKind switch
    {
        FastCollectionKind.Array => "global::System.Array.Empty<" + itemDisplay + ">()",
        FastCollectionKind.ExactList or FastCollectionKind.ListInterface => "new global::System.Collections.Generic.List<" + itemDisplay + ">()",
        FastCollectionKind.ObjectModelCollection => "new global::System.Collections.ObjectModel.Collection<" + itemDisplay + ">()",
        FastCollectionKind.HashSet => "new global::System.Collections.Generic.HashSet<" + itemDisplay + ">()",
        FastCollectionKind.ImmutableArray => "global::System.Collections.Immutable.ImmutableArray<" + itemDisplay + ">.Empty",
        FastCollectionKind.ReadOnlyCollection => "global::System.Collections.ObjectModel.ReadOnlyCollection<" + itemDisplay + ">.Empty",
        FastCollectionKind.FrozenSet => "global::System.Collections.Frozen.FrozenSet<" + itemDisplay + ">.Empty",
        _ => "new global::System.Collections.Generic.List<" + itemDisplay + ">()",
    };

    private static string FormatEmptyDictionaryExpr(FastDictionaryKind dictKind, string valueDisplay) => dictKind switch
    {
        FastDictionaryKind.FrozenDictionary => "global::System.Collections.Frozen.FrozenDictionary<string, " + valueDisplay + ">.Empty",
        FastDictionaryKind.ImmutableDictionary => "global::System.Collections.Immutable.ImmutableDictionary<string, " + valueDisplay + ">.Empty",
        _ => "new global::System.Collections.Generic.Dictionary<string, " + valueDisplay + ">()",
    };

    private static string FormatMaterializeDictionaryExpr(string dictVar, FastDictionaryKind dictKind) => dictKind switch
    {
        FastDictionaryKind.FrozenDictionary => "__ToFrozenDictionary(" + dictVar + ")",
        FastDictionaryKind.ImmutableDictionary => "__ToImmutableDictionary(" + dictVar + ")",
        _ => dictVar,
    };

    private static void EmitFastReadRootEntryDispatch(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> ciCollisionModels,
        HashSet<INamedTypeSymbol> xmlLangModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        DictReadPlanTable dictReadPlans,
        bool supportsUtf8Literals,
        bool canConsumeNilBody,
        bool canFastScalars,
        bool canPendingBuffer,
        bool canResolveTag,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null,
        bool emitTypeCheck = true)
    {
        bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
        string pctxArg = hasPolyRead ? ", in __pctx" : "";
        string preValFalse = hasPolyRead ? ", false" : "";
        string nilDisallowRoot = hasPolyRead
            ? "r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null)) || "
            : "__disallowOpt || ";
        string nilDisallowItem = hasPolyRead
            ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) "
            : "if (__disallowOpt) ";
        string nilConsumeCheck = canConsumeNilBody ? "if (!r.TryConsumeNilElementBody()) " : "if (!r.IsSelfClosing || r.StructuralError) ";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string full = FormatTypeNoTupleNames(rootType, includeNullable: false);
        string rootName = GetRootScalarOrCollectionWireName(coreAssembly, rootType);
        bool canBeNull = rootType.IsReferenceType || IsNullableValueType(rootType);
        if (emitTypeCheck)
        {
            using (w.If("type == typeof(" + full + ")"))
                EmitBody();
        }
        else
        {
            EmitBody();
        }

        void EmitBody()
        {
            if (polyAttrConflicts is { Count: > 0 })
                EmitPolyAttrConflictCheck(w, CollectRootEntryPolyAttrConflicts(coreAssembly, module, rootType, polyAttrConflicts), "{ value = null; return false; }");
            var rootLeaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, rootType, rootLeaves);
            for (int li = 0; li < rootLeaves.Count; li++)
            {
                if (UnwrapNullable(coreAssembly, rootLeaves[li]) is INamedTypeSymbol rawLeafModel &&
                    (ciCollisionModels.Contains(NormalizeTupleNamedType(rawLeafModel)) || xmlLangModels.Contains(NormalizeTupleNamedType(rawLeafModel))))
                {
                    w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                    break;
                }
            }
            w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
            w.WriteLine("var __root = r.SkipRootOpenTag();");
            if (canResolveTag)
                w.WriteLine($"if (!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", rootName, supportsUtf8Literals)} || __rootNs != null || r.StructuralError) {{ value = null; return false; }}");
            else
                w.WriteLine($"if (!{TagEqualsExpr("__root", rootName, supportsUtf8Literals)} || r.HasNamespacePrefix || r.NamespaceUri != null || r.StructuralError) {{ value = null; return false; }}");

            using (w.If("r.HasAttributes && r.IsNilElement()"))
            {
                if (canBeNull)
                {
                    w.WriteLine($"if ({nilDisallowRoot}r.StructuralError || {(canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing")} || !r.AtDocumentEnd()) {{ value = null; return false; }}");
                    w.WriteLine("value = null; return true;");
                }
                else
                {
                    w.WriteLine("value = null; return false;");
                }
            }
            w.WriteLine("if (r.HasAttributes || r.StructuralError) { value = null; return false; }");

            if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
            {
                string itemDisplay = FormatTypeNoTupleNames(itemType, includeNullable: true);
                var itemNamed = UnwrapNullable(coreAssembly, itemType);
                bool isNullableVal = IsNullableValueType(itemType);
                bool itemCanBeNull = isNullableVal || itemType.IsReferenceType;
                bool itemIsScalarOrEnum = (itemNamed is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType)) || IsByteArray(itemNamed);

                w.WriteLine($"if (r.IsSelfClosing) {{ if (!r.AtDocumentEnd()) {{ value = null; return false; }} value = {FormatEmptyCollectionExpr(colKind, itemDisplay)}; return true; }}");

                if (itemIsScalarOrEnum)
                {
                    w.WriteLine($"var __list = new global::System.Collections.Generic.List<{itemDisplay}>();");
                    using (w.While("r.NextTag(out var __it)"))
                    {
                        if (canResolveTag)
                            w.WriteLine("if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) { value = null; return false; }");
                        string itTagVar = canResolveTag ? "__itLocal" : "__it";
                        string itNsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
                        string itPrefixGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                        w.WriteLine($"if (!{TagEqualsExpr(itTagVar, "Item", supportsUtf8Literals)}{itPrefixGuard} || {itNsVar} != null) {{ value = null; return false; }}");
                        if (itemCanBeNull)
                            w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{{ value = null; return false; }} {nilConsumeCheck}{{ value = null; return false; }} __list.Add({(isNullableVal ? "null" : "null!")}); continue; }}");
                        string? itemEmptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemNamed, contextType);
                        if (itemEmptyExpr is not null)
                        {
                            w.WriteLine("if (r.HasAttributes || r.StructuralError) { value = null; return false; }");
                            w.WriteLine($"if (r.IsSelfClosing) {{ __list.Add({itemEmptyExpr}); continue; }}");
                        }
                        else
                        {
                            w.WriteLine("if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) { value = null; return false; }");
                        }

                        if (IsByteArray(itemNamed))
                        {
                            w.WriteLine("if (!r.TryReadBase64(out var __isv)) { value = null; return false; }");
                            w.WriteLine("__list.Add(__isv);");
                        }
                        else if (itemNamed is INamedTypeSymbol n)
                        {
                            var itemCache = CoreAssemblyCache.Get(coreAssembly);
                            if (n.TypeKind == TypeKind.Enum)
                            {
                                w.WriteLine("var __itTxt = r.ReadText();");
                                w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(n)}(__itTxt, out var __iev)) {{ value = null; return false; }}");
                                w.WriteLine("__list.Add(__iev);");
                            }
                            else if (itemCache.IsUriType(n))
                            {
                                w.WriteLine("var __itTxt = r.ReadText();");
                                w.WriteLine("if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__itTxt, out var __isv)) { value = null; return false; }");
                                w.WriteLine("__list.Add(__isv);");
                            }
                            else
                            {
                                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
                                if (fastRead is not null)
                                {
                                    w.WriteLine($"if (!r.{fastRead}(out var __isv)) {{ value = null; return false; }}");
                                    w.WriteLine("__list.Add(__isv);");
                                }
                                else
                                {
                                    w.WriteLine("var __itTxt = r.ReadText();");
                                    w.WriteLine("if (r.StructuralError) { value = null; return false; }");
                                    w.WriteLine($"__list.Add({EmitScalarParse(coreAssembly, itemType, "__itTxt")});");
                                }
                            }
                        }
                    }
                    w.WriteLine("if (r.StructuralError || !r.AtDocumentEnd()) { value = null; return false; }");
                    w.WriteLine($"value = {FormatCoreMaterializeCollectionExpr("__list", colKind)};");
                    w.WriteLine("return true;");
                }
                else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && readModels.Contains(NormalizeTupleNamedType(rawNn)))
                {
                    var nn = NormalizeTupleNamedType(rawNn);
                    string nnSimple = FastMethodName(nn);
                    string nnFull = ModelSymbolCache.Get(nn).FullyQualifiedName;
                    bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(nn);
                    bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(nn);
                    string nnMatMethod = (itemIsUnion ? "MaterializeUnion" : "Materialize") + nnSimple;
                    bool itemIsNullableStruct = isNullableVal && nn.TypeKind == TypeKind.Struct;
                    bool isStructItem = structModels.Contains(nn);
                    bool usesBuf = canPendingBuffer && isStructItem;
                    bool itemHasBuf = hasBuffers.Contains(nn);
                    bool needsCleanup = usesBuf || itemHasBuf;
                    if (usesBuf)
                        w.WriteLine($"global::CoreXml.Internal.PendingBuffer<Pending{nnSimple}> __buf = default;");
                    else
                        w.WriteLine($"var __list = new global::System.Collections.Generic.List<{(itemIsPoly ? "PendingPoly" : "Pending")}{nnSimple}>();");

                    bool wrapColBudget = CoreAssemblyCache.Get(coreAssembly).CanEmitElementNodeFastBridge && leafConvModels.Contains(nn);
                    void EmitModelCollectionBody()
                    {
                        string failReturn = "{ value = null; return false; }";
                        using (w.While("r.NextTag(out var __it)"))
                        {
                            if (canResolveTag)
                                w.WriteLine($"if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) {failReturn}");
                            string itTagVar = canResolveTag ? "__itLocal" : "__it";
                            string itNsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
                            string itPrefixGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                            w.WriteLine($"if (!{TagEqualsExpr(itTagVar, "Item", supportsUtf8Literals)}{itPrefixGuard} || {itNsVar} != null) {failReturn}");
                            if (itemIsPoly)
                            {
                                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{failReturn} {nilConsumeCheck}{failReturn} __list.Add(null!); continue; }}");
                                w.WriteLine($"var __iv = ReadPoly{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false); if (__iv is null) {failReturn} __list.Add(__iv);");
                            }
                            else if (itemIsUnion)
                            {
                                bool itemIsNonNullStructUnion = nn.TypeKind == TypeKind.Struct && !isNullableVal;
                                if (itemIsNonNullStructUnion)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{failReturn} {nilConsumeCheck}{failReturn} {(usesBuf ? "__buf.AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ Kind = -1 }}{(usesBuf ? "" : ")")}; continue; }}");
                                else if (itemIsNullableStruct)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{failReturn} {nilConsumeCheck}{failReturn} {(usesBuf ? "__buf.AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(usesBuf ? "" : ")")}; continue; }}");
                                else
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{failReturn} {nilConsumeCheck}{failReturn} __list.Add(null!); continue; }}");
                                if (usesBuf)
                                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out __buf.AddSlot())) {failReturn}");
                                else if (isStructItem)
                                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __iv)) {failReturn} __list.Add(__iv);");
                                else
                                    w.WriteLine($"var __iv = ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}); if (__iv is null) {failReturn} __list.Add(__iv);");
                            }
                            else
                            {
                                bool hasAttrs = HasAttributeProperties(coreAssembly, nn);
                                bool hasText = GetTextMember(coreAssembly, nn) is not null;
                                if (itemIsNullableStruct)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowItem}{failReturn} {nilConsumeCheck}{failReturn} {(usesBuf ? "__buf.AddSlot() = " : "__list.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(usesBuf ? "" : ")")}; continue; }}");
                                if (hasAttrs && !hasText)
                                {
                                    w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failReturn}");
                                }
                                else if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, nn, contextPreserveInitOnly))
                                {
                                    string reqCheck = HasRequiredCtorParameter(coreAssembly, module, nn, contextPreserveInitOnly) ? "if (__respectReqCtor) " + failReturn + " " : "";
                                    w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failReturn}");
                                    if (usesBuf)
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__buf.AddSlot() = default; continue; }}");
                                    else if (isStructItem)
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__list.Add(default); continue; }}");
                                    else
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__list.Add(new Pending{nnSimple}()); continue; }}");
                                }
                                else
                                {
                                    w.WriteLine($"if ({(hasAttrs ? "" : "r.HasAttributes || ")}r.IsSelfClosing || r.StructuralError) {failReturn}");
                                    if (hasAttrs)
                                        w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {failReturn}");
                                }

                                if (usesBuf)
                                    w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out __buf.AddSlot())) {failReturn}");
                                else if (isStructItem)
                                    w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out var __iv)) {failReturn} __list.Add(__iv);");
                                else
                                    w.WriteLine($"var __iv = Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}); if (__iv is null) {failReturn} __list.Add(__iv);");
                            }
                        }
                        w.WriteLine($"if (r.StructuralError || !r.AtDocumentEnd()) {failReturn}");

                        string nnXmlArg = leafConvModels.Contains(nn) ? ", xml" : "";
                        if (usesBuf)
                        {
                            w.WriteLine("var __span = __buf.Span;");
                            if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                            {
                                string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                                w.WriteLine($"if (__span.Length == 0) {{ value = {FormatEmptyCollectionExpr(colKind, itemDisplay)}; return true; }}");
                                w.WriteLine($"var __arr = new {itemDisplay}[__span.Length];");
                                if (itemIsNullableStruct)
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __span[__j].__IsNull ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(in __span[__j]{nnXmlArg});");
                                else
                                    w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {nnMatMethod}(in __span[__j]{nnXmlArg});");
                                w.WriteLine($"value = {arrExpr}; return true;");
                            }
                            else
                            {
                                w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemDisplay}>(__span.Length);");
                                if (itemIsNullableStruct)
                                    w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add(__span[__j].__IsNull ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(in __span[__j]{nnXmlArg}));");
                                else
                                    w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add({nnMatMethod}(in __span[__j]{nnXmlArg}));");
                                w.WriteLine($"value = {FormatCoreMaterializeCollectionExpr("__items", colKind)}; return true;");
                            }
                        }
                        else if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                        {
                            string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                            w.WriteLine($"if (__list.Count == 0) {{ value = {FormatEmptyCollectionExpr(colKind, itemDisplay)}; return true; }}");
                            w.WriteLine($"var __arr = new {itemDisplay}[__list.Count];");
                            if (itemIsPoly)
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __list[__j] is null ? null! : MaterializePoly{nnSimple}(__list[__j]{nnXmlArg});");
                            else if (isStructItem && itemIsNullableStruct)
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = __list[__j]; __arr[__j] = __it.__IsNull ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(in __it{nnXmlArg}); }}");
                            else if (isStructItem)
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = __list[__j]; __arr[__j] = {nnMatMethod}(in __it{nnXmlArg}); }}");
                            else if (itemIsNullableStruct)
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = (__list[__j] is null || __list[__j].__IsNull) ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(__list[__j]{nnXmlArg});");
                            else if (itemIsUnion)
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __list[__j] is null ? null! : {nnMatMethod}(__list[__j]{nnXmlArg});");
                            else
                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = Materialize{nnSimple}(__list[__j]{nnXmlArg});");
                            w.WriteLine($"value = {arrExpr}; return true;");
                        }
                        else
                        {
                            w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemDisplay}>(__list.Count);");
                            if (itemIsPoly)
                                w.WriteLine($"foreach (var __it in __list) __items.Add(__it is null ? null! : MaterializePoly{nnSimple}(__it{nnXmlArg}));");
                            else if (isStructItem && itemIsNullableStruct)
                                w.WriteLine($"for (int __j = 0; __j < __list.Count; __j++) {{ var __it = __list[__j]; __items.Add(__it.__IsNull ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(in __it{nnXmlArg})); }}");
                            else if (isStructItem)
                                w.WriteLine($"for (int __j = 0; __j < __list.Count; __j++) {{ var __it = __list[__j]; __items.Add({nnMatMethod}(in __it{nnXmlArg})); }}");
                            else if (itemIsNullableStruct)
                                w.WriteLine($"foreach (var __it in __list) __items.Add((__it is null || __it.__IsNull) ? ({nnFull}?)null : ({nnFull}?){nnMatMethod}(__it{nnXmlArg}));");
                            else if (itemIsUnion)
                                w.WriteLine($"foreach (var __it in __list) __items.Add(__it is null ? null! : {nnMatMethod}(__it{nnXmlArg}));");
                            else
                                w.WriteLine($"foreach (var __it in __list) __items.Add(Materialize{nnSimple}(__it{nnXmlArg}));");
                            w.WriteLine($"value = {FormatCoreMaterializeCollectionExpr("__items", colKind)}; return true;");
                        }
                    }

                    if (wrapColBudget)
                    {
                        using (w.Block())
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                            {
                                if (needsCleanup)
                                {
                                    using (w.Try())
                                    {
                                        EmitModelCollectionBody();
                                    }
                                    using (w.Finally())
                                    {
                                        if (usesBuf)
                                        {
                                            if (itemHasBuf)
                                                w.WriteLine("var __ms = __buf.MutableSpan; for (int __j = 0; __j < __ms.Length; __j++) __ms[__j].Dispose();");
                                            w.WriteLine("__buf.Dispose();");
                                        }
                                        else if (itemHasBuf)
                                        {
                                            w.WriteLine(isStructItem ? "foreach (var __x in __list) __x.Dispose();" : "foreach (var __x in __list) __x?.Dispose();");
                                        }
                                    }
                                }
                                else
                                {
                                    EmitModelCollectionBody();
                                }
                            }
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                    }
                    else if (needsCleanup)
                    {
                        using (w.Try())
                        {
                            EmitModelCollectionBody();
                        }
                        using (w.Finally())
                        {
                            if (usesBuf)
                            {
                                if (itemHasBuf)
                                    w.WriteLine("var __ms = __buf.MutableSpan; for (int __j = 0; __j < __ms.Length; __j++) __ms[__j].Dispose();");
                                w.WriteLine("__buf.Dispose();");
                            }
                            else if (itemHasBuf)
                            {
                                w.WriteLine(isStructItem ? "foreach (var __x in __list) __x.Dispose();" : "foreach (var __x in __list) __x?.Dispose();");
                            }
                        }
                    }
                    else
                    {
                        EmitModelCollectionBody();
                    }
                }
                else
                {
                    w.WriteLine("value = null; return false;");
                }
            }
            else if (dictReadPlans.TryGet(rootType, out var rootDictPlan) && rootDictPlan is not null)
            {
                w.WriteLine($"if (r.IsSelfClosing) {{ if (!r.AtDocumentEnd()) {{ value = null; return false; }} value = {FormatEmptyDictionaryExpr(rootDictPlan.Kind, rootDictPlan.ValueDisplay)}; return true; }}");
                w.WriteLine($"var __pd = __ReadDict_{rootDictPlan.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                w.WriteLine("if (__pd is null) { value = null; return false; }");
                string xmlArg = rootDictPlan.NeedsXml ? ", xml" : "";
                bool wrapDictBudget = CoreAssemblyCache.Get(coreAssembly).CanEmitElementNodeFastBridge && rootDictPlan.NeedsXml;
                void EmitDictMatStmt()
                {
                    if (wrapDictBudget)
                    {
                        using (w.Block())
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine($"value = __MatDict_{rootDictPlan.Id}(__pd{xmlArg});");
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                    }
                    else
                    {
                        w.WriteLine($"value = __MatDict_{rootDictPlan.Id}(__pd{xmlArg});");
                    }
                }
                if (rootDictPlan.NeedsDispose)
                {
                    using (w.Try())
                    {
                        w.WriteLine("if (!r.AtDocumentEnd()) { value = null; return false; }");
                        EmitDictMatStmt();
                        w.WriteLine("return true;");
                    }
                    using (w.Finally())
                    {
                        w.WriteLine($"__DisposeDict_{rootDictPlan.Id}(__pd);");
                    }
                }
                else
                {
                    w.WriteLine("if (!r.AtDocumentEnd()) { value = null; return false; }");
                    EmitDictMatStmt();
                    w.WriteLine("return true;");
                }
            }
            else
            {
                // Root scalar
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                string? emptyScalarExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, unwrapped, contextType);
                if (emptyScalarExpr is not null)
                    w.WriteLine($"if (r.IsSelfClosing) {{ if (!r.AtDocumentEnd()) {{ value = null; return false; }} value = {emptyScalarExpr}; return true; }}");
                else
                    w.WriteLine("if (r.IsSelfClosing) { value = null; return false; }");

                if (IsByteArray(unwrapped))
                {
                    w.WriteLine("if (!r.TryReadBase64(out var __sv) || !r.AtDocumentEnd()) { value = null; return false; }");
                    w.WriteLine("value = __sv; return true;");
                }
                else if (unwrapped is INamedTypeSymbol namedScalar)
                {
                    var cache = CoreAssemblyCache.Get(coreAssembly);
                    if (namedScalar.TypeKind == TypeKind.Enum)
                    {
                        w.WriteLine("var __txt = r.ReadText();");
                        w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(namedScalar)}(__txt, out var __ev) || !r.AtDocumentEnd()) {{ value = null; return false; }}");
                        w.WriteLine("value = __ev; return true;");
                    }
                    else if (cache.IsUriType(namedScalar))
                    {
                        w.WriteLine("var __txt = r.ReadText();");
                        w.WriteLine("if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv) || !r.AtDocumentEnd()) { value = null; return false; }");
                        w.WriteLine("value = __sv; return true;");
                    }
                    else
                    {
                        string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, rootType) : null;
                        if (fastRead is not null)
                        {
                            w.WriteLine($"if (!r.{fastRead}(out var __sv) || !r.AtDocumentEnd()) {{ value = null; return false; }}");
                            w.WriteLine("value = __sv; return true;");
                        }
                        else
                        {
                            w.WriteLine("var __txt = r.ReadText();");
                            w.WriteLine("if (r.StructuralError || !r.AtDocumentEnd()) { value = null; return false; }");
                            w.WriteLine($"value = {EmitScalarParse(coreAssembly, rootType, "__txt")}; return true;");
                        }
                    }
                }
                else
                {
                    w.WriteLine("value = null; return false;");
                }
            }
        }
    }

    private sealed class DictReadPlan
    {
        public int Id { get; }
        public ITypeSymbol DictType { get; }
        public FastDictionaryKind Kind { get; }
        public ITypeSymbol ValueType { get; }
        public string TargetDisplay { get; }
        public string ValueDisplay { get; }
        public string PendingValueDisplay { get; }
        public bool NeedsDispose { get; }
        public bool NeedsTransform { get; }
        public bool NeedsXml { get; }
        public bool NeedsInstance { get; }
        public DictReadPlan? InnerDictPlan { get; }

        public DictReadPlan(
            int id,
            ITypeSymbol dictType,
            FastDictionaryKind kind,
            ITypeSymbol valueType,
            string targetDisplay,
            string valueDisplay,
            string pendingValueDisplay,
            bool needsDispose,
            bool needsTransform,
            bool needsXml,
            bool needsInstance,
            DictReadPlan? innerDictPlan)
        {
            Id = id;
            DictType = dictType;
            Kind = kind;
            ValueType = valueType;
            TargetDisplay = targetDisplay;
            ValueDisplay = valueDisplay;
            PendingValueDisplay = pendingValueDisplay;
            NeedsDispose = needsDispose;
            NeedsTransform = needsTransform;
            NeedsXml = needsXml;
            NeedsInstance = needsInstance;
            InnerDictPlan = innerDictPlan;
        }
    }

    private sealed class DictReadPlanTable
    {
        private readonly Dictionary<string, DictReadPlan> _byKey = [with(StringComparer.Ordinal)];
        public List<DictReadPlan> Plans { get; } = [];

        private static string KeyFor(ITypeSymbol dictType) =>
            FormatTypeNoTupleNames(dictType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);

        public bool TryGet(ITypeSymbol dictType, out DictReadPlan? plan) =>
            _byKey.TryGetValue(KeyFor(dictType), out plan);

        public static DictReadPlanTable Build(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> readModels,
            List<ITypeSymbol> fastReadRoots,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> hasBuffers,
            HashSet<INamedTypeSymbol> leafConvModels,
            HashSet<INamedTypeSymbol> defaultValModels,
            bool canPendingBuffer,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
        {
            var table = new DictReadPlanTable();
            var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);

            DictReadPlan Register(ITypeSymbol dictType)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue(key, out var existing))
                    return existing;
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var dictKind, out var valType);
                DictReadPlan? innerPlan = null;
                bool needsDispose = false;
                bool needsTransform = false;
                bool needsXml = false;
                bool needsInstance = false;

                if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _))
                {
                    innerPlan = Register(valType);
                    needsDispose = innerPlan.NeedsDispose;
                    needsTransform = true;
                    needsXml = innerPlan.NeedsXml;
                    needsInstance = innerPlan.NeedsInstance;
                }
                else if (TryClassifyFastCollection(coreAssembly, module, valType, out _, out var colItem))
                {
                    needsTransform = true;
                    var colItemNamed = UnwrapNullable(coreAssembly, colItem);
                    if (colItemNamed is INamedTypeSymbol rawCn &&
                        IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawCn)) &&
                        readSet.Contains(NormalizeTupleNamedType(rawCn)))
                    {
                        var cn = NormalizeTupleNamedType(rawCn);
                        needsDispose = canPendingBuffer && (structModels.Contains(cn) || hasBuffers.Contains(cn));
                        needsXml = leafConvModels.Contains(cn);
                        needsInstance = needsXml || defaultValModels.Contains(cn);
                    }
                }
                else
                {
                    var valUnwrapped = UnwrapNullable(coreAssembly, valType);
                    if (valUnwrapped is INamedTypeSymbol rawNn &&
                        !IsReadSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawNn), contextType) &&
                        IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) &&
                        readSet.Contains(NormalizeTupleNamedType(rawNn)))
                    {
                        var nn = NormalizeTupleNamedType(rawNn);
                        needsTransform = true;
                        needsDispose = hasBuffers.Contains(nn);
                        needsXml = leafConvModels.Contains(nn);
                        needsInstance = needsXml || defaultValModels.Contains(nn);
                    }
                }

                string targetDisplay = FormatTypeNoTupleNames(dictType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);
                string valDisplay = FormatTypeNoTupleNames(valType, includeNullable: true);
                string pendingValDisplay = PendingDictionaryValueType(coreAssembly, module, valType, readModels, structModels, canPendingBuffer, contextType, activePolyReadPlans);
                var plan = new DictReadPlan(
                    table.Plans.Count, dictType, dictKind, valType, targetDisplay, valDisplay, pendingValDisplay,
                    needsDispose, needsTransform, needsXml, needsInstance, innerPlan);
                table._byKey[key] = plan;
                table.Plans.Add(plan);
                return plan;
            }

            void ScanTypeForDicts(ITypeSymbol t)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, t, out _, out _))
                    Register(t);
                else if (TryClassifyFastCollection(coreAssembly, module, t, out _, out var it))
                    ScanTypeForDicts(it);
            }

            foreach (var m in readModels)
            {
                if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        ScanTypeForDicts(up.Cases[ci].NonNullCaseType);
                    continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                    if (elem.ChoicePlan is { } cp)
                    {
                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                            ScanTypeForDicts(cp.Branches[bi].BranchType);
                    }
                    else
                    {
                        ScanTypeForDicts(elem.Type);
                        for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                            if (elem.ArrayItemRules[ri].ItemType is { } rt) ScanTypeForDicts(rt);
                    }
                }
            }
            foreach (var rootType in fastReadRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType);
            }
            return table;
        }

        public void EmitHelpers(
            SourceWriter w,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> readModels,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> hasBuffers,
            HashSet<INamedTypeSymbol> leafConvModels,
            bool supportsUtf8Literals,
            bool canConsumeNilBody,
            bool canFastScalars,
            bool canPendingBuffer,
            bool canResolveTag,
            bool emitReqCtor,
            bool contextPreserveInitOnly,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
        {
            var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
            for (int pi = 0; pi < Plans.Count; pi++)
            {
                var plan = Plans[pi];
                if (plan.NeedsDispose)
                    EmitDisposeHelper(w, plan, coreAssembly, module, readSet, structModels, hasBuffers, canPendingBuffer);
                EmitReadHelper(w, plan, coreAssembly, module, readModels, readSet, structModels, hasBuffers, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, emitReqCtor, contextPreserveInitOnly, contextType, activePolyReadPlans, activeUnionReadPlans);
                EmitMaterializeHelper(w, plan, coreAssembly, module, readSet, structModels, leafConvModels, canPendingBuffer, activePolyReadPlans, activeUnionReadPlans);
            }
        }

        private static void EmitDisposeHelper(
            SourceWriter w,
            DictReadPlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> readSet,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> hasBuffers,
            bool canPendingBuffer)
        {
            string signature = "private static void __DisposeDict_" + plan.Id.ToString(CultureInfo.InvariantCulture)
                + "(global::System.Collections.Generic.Dictionary<string, " + plan.PendingValueDisplay + "> __d)";
            using (w.Method(signature))
            using (w.ForEach("var __kv in __d"))
            {
                if (plan.InnerDictPlan is { } inner)
                {
                    w.WriteLine($"if (__kv.Value is not null) __DisposeDict_{inner.Id}(__kv.Value);");
                }
                else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out _, out var colItem))
                {
                    var itemModel = UnwrapNullable(coreAssembly, colItem) is INamedTypeSymbol rawItemModel ? NormalizeTupleNamedType(rawItemModel) : null;
                    bool usesBuf = UsesPendingBuffer(coreAssembly, module, plan.ValueType, structModels, canPendingBuffer);
                    if (usesBuf)
                    {
                        using (w.If("__kv.Value.HasValue"))
                        {
                            w.WriteLine("var __b = __kv.Value.Value;");
                            if (itemModel is not null && hasBuffers.Contains(itemModel))
                                w.WriteLine("var __ms = __b.MutableSpan; for (int __j = 0; __j < __ms.Length; __j++) __ms[__j].Dispose();");
                            w.WriteLine("__b.Dispose();");
                        }
                    }
                    else if (itemModel is not null && hasBuffers.Contains(itemModel))
                    {
                        w.WriteLine(structModels.Contains(itemModel)
                            ? "if (__kv.Value is not null) foreach (var __x in __kv.Value) __x.Dispose();"
                            : "if (__kv.Value is not null) foreach (var __x in __kv.Value) __x?.Dispose();");
                    }
                }
                else
                {
                    var valModel = UnwrapNullable(coreAssembly, plan.ValueType) is INamedTypeSymbol rawValModel ? NormalizeTupleNamedType(rawValModel) : null;
                    if (valModel is not null && hasBuffers.Contains(valModel))
                    {
                        w.WriteLine(structModels.Contains(valModel)
                            ? "if (__kv.Value.HasValue) { var __v = __kv.Value.Value; __v.Dispose(); }"
                            : "__kv.Value?.Dispose();");
                    }
                }
            }
        }

        private static void EmitReadHelper(
            SourceWriter w,
            DictReadPlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> readModels,
            HashSet<INamedTypeSymbol> readSet,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> hasBuffers,
            bool supportsUtf8Literals,
            bool canConsumeNilBody,
            bool canFastScalars,
            bool canPendingBuffer,
            bool canResolveTag,
            bool emitReqCtor,
            bool contextPreserveInitOnly,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
        {
            bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
            string pctxParam = hasPolyRead ? ", in __PolyReadCtx __pctx" : "";
            string pctxArg = hasPolyRead ? ", in __pctx" : "";
            string preValFalse = hasPolyRead ? ", false" : "";
            string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
            string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
            string failStmt = plan.NeedsDispose ? "goto __fail;" : "return null;";
            string nilDisallowGuard = hasPolyRead
                ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
                : "if (__disallowOpt) " + failStmt;
            string nilConsumeCheck = canConsumeNilBody ? "if (!r.TryConsumeNilElementBody()) " : "if (!r.IsSelfClosing || r.StructuralError) ";
            string signature = "private static global::System.Collections.Generic.Dictionary<string, " + plan.PendingValueDisplay
                + ">? __ReadDict_" + plan.Id.ToString(CultureInfo.InvariantCulture)
                + "(ref global::CoreXml.Internal.FastXmlReader r" + pctxParam + ", bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem" + reqCtorParam + ")";

            using (w.Method(signature))
            {
                w.WriteLine($"var __dict = new global::System.Collections.Generic.Dictionary<string, {plan.PendingValueDisplay}>();");
                if (plan.NeedsDispose)
                {
                    using (w.Try())
                    {
                        EmitLoop();
                        w.WriteLine($"__fail: __DisposeDict_{plan.Id}(__dict); return null;");
                    }
                    using (w.Catch())
                    {
                        w.WriteLine($"__DisposeDict_{plan.Id}(__dict); throw;");
                    }
                }
                else
                {
                    EmitLoop();
                }
            }

            void EmitLoop()
            {
                bool canFastDictTags = CoreAssemblyCache.Get(coreAssembly).CanEmitFastDictionaryEntryTags;
                using (w.While("true"))
                {
                    if (canFastDictTags)
                    {
                        using (w.If("!r.TryReadFastDictionaryEntryOpenTag(out string? __key)"))
                        {
                            using (w.If("!r.NextTag(out var __et)"))
                            {
                                w.WriteLine($"if (__et.Length == 0 || r.StructuralError) {failStmt}");
                                w.WriteLine("return __dict;");
                            }
                            if (canResolveTag)
                                w.WriteLine($"if (!r.TryResolveElementTag(__et, out var __etLocal, out var __etNs)) {failStmt}");
                            string etTagVar = canResolveTag ? "__etLocal" : "__et";
                            string etNsVar = canResolveTag ? "__etNs" : "r.NamespaceUri";
                            string etPfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                            w.WriteLine($"if (!{TagEqualsExpr(etTagVar, "Entry", supportsUtf8Literals)}{etPfxGuard} || {etNsVar} != null) {failStmt}");
                            w.WriteLine($"if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out __key, __disallowOpt)) {failStmt}");
                        }
                        w.WriteLine($"if (__dict.ContainsKey(__key)) {failStmt}");

                        using (w.If("!r.TryReadSimpleDictionaryValueOpenTag()"))
                        {
                            w.WriteLine($"if (!r.NextTag(out var __vt)) {failStmt}");
                            if (canResolveTag)
                                w.WriteLine($"if (!r.TryResolveElementTag(__vt, out var __vtLocal, out var __vtNs)) {failStmt}");
                            string vtTagVar = canResolveTag ? "__vtLocal" : "__vt";
                            string vtNsVar = canResolveTag ? "__vtNs" : "r.NamespaceUri";
                            string vtPfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                            w.WriteLine($"if (!{TagEqualsExpr(vtTagVar, "Value", supportsUtf8Literals)}{vtPfxGuard} || {vtNsVar} != null) {failStmt}");
                        }
                    }
                    else
                    {
                        using (w.If("!r.NextTag(out var __et)"))
                        {
                            w.WriteLine($"if (__et.Length == 0 || r.StructuralError) {failStmt}");
                            w.WriteLine("return __dict;");
                        }
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag(__et, out var __etLocal, out var __etNs)) {failStmt}");
                        string etTagVar = canResolveTag ? "__etLocal" : "__et";
                        string etNsVar = canResolveTag ? "__etNs" : "r.NamespaceUri";
                        string etPfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                        w.WriteLine($"if (!{TagEqualsExpr(etTagVar, "Entry", supportsUtf8Literals)}{etPfxGuard} || {etNsVar} != null) {failStmt}");
                        w.WriteLine($"if (r.IsSelfClosing || !r.TryReadDictionaryEntryKey(out string? __key, __disallowOpt)) {failStmt}");
                        w.WriteLine($"if (__dict.ContainsKey(__key)) {failStmt}");

                        w.WriteLine($"if (!r.NextTag(out var __vt)) {failStmt}");
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag(__vt, out var __vtLocal, out var __vtNs)) {failStmt}");
                        string vtTagVar = canResolveTag ? "__vtLocal" : "__vt";
                        string vtNsVar = canResolveTag ? "__vtNs" : "r.NamespaceUri";
                        string vtPfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                        w.WriteLine($"if (!{TagEqualsExpr(vtTagVar, "Value", supportsUtf8Literals)}{vtPfxGuard} || {vtNsVar} != null) {failStmt}");
                    }

                    if (plan.InnerDictPlan is { } innerDict)
                    {
                        w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, null); }}");
                        w.WriteLine($"else if (r.HasAttributes || r.StructuralError) {failStmt}");
                        w.WriteLine($"else if (r.IsSelfClosing) __dict.Add(__key, new global::System.Collections.Generic.Dictionary<string, {innerDict.PendingValueDisplay}>());");
                        using (w.Else())
                        {
                            w.WriteLine($"var __iv = __ReadDict_{innerDict.Id}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                            w.WriteLine($"if (__iv is null) {failStmt}");
                            w.WriteLine("__dict.Add(__key, __iv);");
                        }
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out _, out var colItem))
                    {
                        EmitReadDictNestedCollectionValue(w, plan.ValueType, colItem, coreAssembly, module, readModels, structModels, hasBuffers, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, emitReqCtor, contextPreserveInitOnly, contextType, failStmt, activePolyReadPlans, activeUnionReadPlans);
                    }
                    else
                    {
                        var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                        bool valIsNullableVal = IsNullableValueType(plan.ValueType);
                        bool valCanBeNull = valIsNullableVal || plan.ValueType.IsReferenceType;
                        if (IsByteArray(valUnwrapped) || (valUnwrapped is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType)))
                        {
                            if (valCanBeNull)
                            {
                                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, {(valIsNullableVal ? "null" : "null!")}); }}");
                                using (w.Else())
                                {
                                    EmitScalarBody();
                                }
                            }
                            else
                            {
                                EmitScalarBody();
                            }

                            void EmitScalarBody()
                            {
                                string? emptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, valUnwrapped, contextType);
                                if (emptyExpr is not null)
                                {
                                    w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                                    w.WriteLine($"if (r.IsSelfClosing) __dict.Add(__key, {emptyExpr});");
                                    using (w.Else())
                                    {
                                        EmitReadScalarDictAdd(w, coreAssembly, plan.ValueType, valUnwrapped, canFastScalars, failStmt);
                                    }
                                }
                                else
                                {
                                    w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {failStmt}");
                                    EmitReadScalarDictAdd(w, coreAssembly, plan.ValueType, valUnwrapped, canFastScalars, failStmt);
                                }
                            }
                        }
                        else if (valUnwrapped is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && readSet.Contains(NormalizeTupleNamedType(rawNn)))
                        {
                            var nn = NormalizeTupleNamedType(rawNn);
                            string nnSimple = FastMethodName(nn);
                            bool valIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(nn);
                            bool valIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(nn);
                            if (valIsPoly)
                            {
                                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, null); }}");
                                using (w.Else())
                                {
                                    w.WriteLine($"var __mv = ReadPoly{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                                    w.WriteLine($"if (__mv is null) {failStmt}");
                                    w.WriteLine("__dict.Add(__key, __mv);");
                                }
                            }
                            else if (valIsUnion)
                            {
                                bool isStructVal = structModels.Contains(nn);
                                bool valIsNonNullStructUnion = nn.TypeKind == TypeKind.Struct && !valIsNullableVal;
                                if (valIsNonNullStructUnion)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, new Pending{nnSimple} {{ Kind = -1 }}); }}");
                                else
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, null); }}");
                                using (w.Else())
                                {
                                    if (isStructVal)
                                    {
                                        w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __mv)) {failStmt}");
                                        w.WriteLine("__dict.Add(__key, __mv);");
                                    }
                                    else
                                    {
                                        w.WriteLine($"var __mv = ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                                        w.WriteLine($"if (__mv is null) {failStmt}");
                                        w.WriteLine("__dict.Add(__key, __mv);");
                                    }
                                }
                            }
                            else
                            {
                                bool isStructVal = structModels.Contains(nn);
                                bool valIsNonNullStruct = nn.TypeKind == TypeKind.Struct && !valIsNullableVal;
                                bool hasAttrs = HasAttributeProperties(coreAssembly, nn);
                                bool hasText = GetTextMember(coreAssembly, nn) is not null;
                                if (valIsNonNullStruct)
                                    w.WriteLine($"if (r.IsNilElement()) {failStmt}");
                                else
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowGuard} {nilConsumeCheck}{failStmt} __dict.Add(__key, null); }}");
                                using (w.Else())
                                {
                                    if (hasAttrs && !hasText)
                                    {
                                        w.WriteLine($"if (r.StructuralError) {failStmt}");
                                    }
                                    else if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, nn, contextPreserveInitOnly))
                                    {
                                        string reqCheck = HasRequiredCtorParameter(coreAssembly, module, nn, contextPreserveInitOnly) ? "if (__respectReqCtor) " + failStmt + " " : "";
                                        w.WriteLine($"if (r.HasAttributes || r.StructuralError) {failStmt}");
                                        w.WriteLine(isStructVal
                                            ? $"if (r.IsSelfClosing) {{ {reqCheck}__dict.Add(__key, default(Pending{nnSimple})); goto __afterVal; }}"
                                            : $"if (r.IsSelfClosing) {{ {reqCheck}__dict.Add(__key, new Pending{nnSimple}()); goto __afterVal; }}");
                                    }
                                    else
                                    {
                                        w.WriteLine($"if ({(hasAttrs ? "" : "r.HasAttributes || ")}r.IsSelfClosing || r.StructuralError) {failStmt}");
                                    }
                                    if (isStructVal)
                                    {
                                        w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out var __mv)) {failStmt}");
                                        w.WriteLine("__dict.Add(__key, __mv);");
                                    }
                                    else
                                    {
                                        w.WriteLine($"var __mv = Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                                        w.WriteLine($"if (__mv is null) {failStmt}");
                                        w.WriteLine("__dict.Add(__key, __mv);");
                                    }
                                }
                                if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, nn, contextPreserveInitOnly))
                                    w.WriteLine("__afterVal:;");
                            }
                        }
                    }

                    if (canFastDictTags)
                        w.WriteLine($"if (!r.TryReadSimpleDictionaryEntryCloseTag() && (r.NextTag(out var __eEnd) || __eEnd.Length == 0 || r.StructuralError)) {failStmt}");
                    else
                        w.WriteLine($"if (r.NextTag(out var __eEnd) || __eEnd.Length == 0 || r.StructuralError) {failStmt}");
                }
            }
        }

        private static void EmitReadScalarDictAdd(
            SourceWriter w,
            IAssemblySymbol coreAssembly,
            ITypeSymbol valType,
            ITypeSymbol valUnwrapped,
            bool canFastScalars,
            string failStmt)
        {
            if (IsByteArray(valUnwrapped))
            {
                w.WriteLine($"if (!r.TryReadBase64(out var __sv)) {failStmt}");
                w.WriteLine("__dict.Add(__key, __sv);");
                return;
            }
            var named = (INamedTypeSymbol)valUnwrapped;
            var cache = CoreAssemblyCache.Get(coreAssembly);
            if (named.TypeKind == TypeKind.Enum)
            {
                w.WriteLine("var __txt = r.ReadText();");
                w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(named)}(__txt, out var __ev)) {failStmt}");
                w.WriteLine("__dict.Add(__key, __ev);");
            }
            else if (cache.IsUriType(named))
            {
                w.WriteLine("var __txt = r.ReadText();");
                w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__txt, out var __sv)) {failStmt}");
                w.WriteLine("__dict.Add(__key, __sv);");
            }
            else
            {
                string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, valType) : null;
                if (fastRead is not null)
                {
                    w.WriteLine($"if (!r.{fastRead}(out var __sv)) {failStmt}");
                    w.WriteLine("__dict.Add(__key, __sv);");
                }
                else
                {
                    w.WriteLine("var __txt = r.ReadText();");
                    w.WriteLine($"if (r.StructuralError) {failStmt}");
                    w.WriteLine($"__dict.Add(__key, {EmitScalarParse(coreAssembly, valType, "__txt")});");
                }
            }
        }

        private static void EmitReadDictNestedCollectionValue(
            SourceWriter w,
            ITypeSymbol colType,
            ITypeSymbol itemType,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> readModels,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> hasBuffers,
            bool supportsUtf8Literals,
            bool canConsumeNilBody,
            bool canFastScalars,
            bool canPendingBuffer,
            bool canResolveTag,
            bool emitReqCtor,
            bool contextPreserveInitOnly,
            INamedTypeSymbol? contextType,
            string failStmt,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
        {
            bool hasPolyRead = (activePolyReadPlans is { Count: > 0 }) || (activeUnionReadPlans is { Count: > 0 });
            string pctxArg = hasPolyRead ? ", in __pctx" : "";
            string preValFalse = hasPolyRead ? ", false" : "";
            string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
            bool colCanBeNull = colType.IsReferenceType || IsNullableValueType(colType);
            var itemNamed = UnwrapNullable(coreAssembly, itemType);
            bool itemIsNullableVal = IsNullableValueType(itemType);
            bool itemCanBeNull = itemIsNullableVal || itemType.IsReferenceType;
            bool itemIsScalarOrEnum = IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol ns && IsReadSupportedScalarOrEnum(coreAssembly, ns, contextType));
            bool isBuf = UsesPendingBuffer(coreAssembly, module, colType, structModels, canPendingBuffer);
            string itemDisplay = CollectionItemDisplay(coreAssembly, module, colType, readModels, activePolyReadPlans);
            string nilDisallowOuter = hasPolyRead
                ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + failStmt
                : "if (__disallowOpt) " + failStmt;
            string nilConsumeCheck = canConsumeNilBody ? "if (!r.TryConsumeNilElementBody()) " : "if (!r.IsSelfClosing || r.StructuralError) ";

            if (colCanBeNull)
                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowOuter} {nilConsumeCheck}{failStmt} __dict.Add(__key, null); }}");
            else
                w.WriteLine($"if (r.IsNilElement()) {failStmt}");
            w.WriteLine($"else if (r.HasAttributes || r.StructuralError) {failStmt}");
            w.WriteLine(isBuf
                ? $"else if (r.IsSelfClosing) __dict.Add(__key, default(global::CoreXml.Internal.PendingBuffer<{itemDisplay}>));"
                : $"else if (r.IsSelfClosing) __dict.Add(__key, new global::System.Collections.Generic.List<{itemDisplay}>());");
            using (w.Else())
            {
                var itemModel = !itemIsScalarOrEnum && itemNamed is INamedTypeSymbol rawItemM ? NormalizeTupleNamedType(rawItemM) : null;
                bool itemHasBuf = itemModel is not null && hasBuffers.Contains(itemModel);
                bool localNeedsDispose = isBuf || itemHasBuf;
                if (isBuf)
                    w.WriteLine($"global::CoreXml.Internal.PendingBuffer<{itemDisplay}> __cbuf = default;");
                else
                    w.WriteLine($"var __clist = new global::System.Collections.Generic.List<{itemDisplay}>();");

                string cFail = localNeedsDispose ? "break;" : failStmt;
                string nilDisallowC = hasPolyRead
                    ? "if (r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null))) " + cFail
                    : "if (__disallowOpt) " + cFail;

                void EmitCollectionLoop()
                {
                    using (w.While("true"))
                    {
                        using (w.If("!r.NextTag(out var __it)"))
                        {
                            w.WriteLine($"if (__it.Length == 0 || r.StructuralError) {cFail}");
                            if (localNeedsDispose) w.WriteLine("__cOk = true;");
                            w.WriteLine("break;");
                        }
                        if (canResolveTag)
                            w.WriteLine($"if (!r.TryResolveElementTag(__it, out var __itLocal, out var __itNs)) {cFail}");
                        string itTagVar = canResolveTag ? "__itLocal" : "__it";
                        string itNsVar = canResolveTag ? "__itNs" : "r.NamespaceUri";
                        string itPfxGuard = canResolveTag ? "" : " || r.HasNamespacePrefix";
                        w.WriteLine($"if (!{TagEqualsExpr(itTagVar, "Item", supportsUtf8Literals)}{itPfxGuard} || {itNsVar} != null) {cFail}");

                        if (itemIsScalarOrEnum)
                        {
                            if (itemCanBeNull)
                                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} __clist.Add({(itemIsNullableVal ? "null" : "null!")}); continue; }}");
                            string? itemEmptyExpr = TryGetEmptySelfClosingScalarExpr(coreAssembly, itemNamed, contextType);
                            if (itemEmptyExpr is not null)
                            {
                                w.WriteLine($"if (r.HasAttributes || r.StructuralError) {cFail}");
                                w.WriteLine($"if (r.IsSelfClosing) {{ __clist.Add({itemEmptyExpr}); continue; }}");
                            }
                            else
                            {
                                w.WriteLine($"if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) {cFail}");
                            }
                            if (IsByteArray(itemNamed))
                            {
                                w.WriteLine($"if (!r.TryReadBase64(out var __isv)) {cFail}");
                                w.WriteLine("__clist.Add(__isv);");
                            }
                            else if (itemNamed is INamedTypeSymbol n)
                            {
                                var itemCache = CoreAssemblyCache.Get(coreAssembly);
                                if (n.TypeKind == TypeKind.Enum)
                                {
                                    w.WriteLine("var __itTxt = r.ReadText();");
                                    w.WriteLine($"if (r.StructuralError || !__TryParseEnum_{FastMethodName(n)}(__itTxt, out var __iev)) {cFail}");
                                    w.WriteLine("__clist.Add(__iev);");
                                }
                                else if (itemCache.IsUriType(n))
                                {
                                    w.WriteLine("var __itTxt = r.ReadText();");
                                    w.WriteLine($"if (r.StructuralError || !global::CoreXml.Internal.FastScalar.TryParseUri(__itTxt, out var __isv)) {cFail}");
                                    w.WriteLine("__clist.Add(__isv);");
                                }
                                else
                                {
                                    string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
                                    if (fastRead is not null)
                                    {
                                        w.WriteLine($"if (!r.{fastRead}(out var __isv)) {cFail}");
                                        w.WriteLine("__clist.Add(__isv);");
                                    }
                                    else
                                    {
                                        w.WriteLine("var __itTxt = r.ReadText();");
                                        w.WriteLine($"if (r.StructuralError) {cFail}");
                                        w.WriteLine($"__clist.Add({EmitScalarParse(coreAssembly, itemType, "__itTxt")});");
                                    }
                                }
                            }
                        }
                        else if (itemModel is not null)
                        {
                            string nnSimple = FastMethodName(itemModel);
                            bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemModel);
                            bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemModel);
                            if (itemIsPoly)
                            {
                                w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} __clist.Add(null!); continue; }}");
                                w.WriteLine($"var __iv = ReadPoly{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                                w.WriteLine($"if (__iv is null) {cFail}");
                                w.WriteLine("__clist.Add(__iv);");
                            }
                            else if (itemIsUnion)
                            {
                                bool itemIsNonNullStructUnion = itemModel.TypeKind == TypeKind.Struct && !itemIsNullableVal;
                                bool itemIsNullableStructUnion = itemIsNullableVal && itemModel.TypeKind == TypeKind.Struct;
                                if (itemIsNonNullStructUnion)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} {(isBuf ? "__cbuf.AddSlot() = " : "__clist.Add(")}new Pending{nnSimple} {{ Kind = -1 }}{(isBuf ? "" : ")")}; continue; }}");
                                else if (itemIsNullableStructUnion)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} {(isBuf ? "__cbuf.AddSlot() = " : "__clist.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(isBuf ? "" : ")")}; continue; }}");
                                else
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} __clist.Add(null!); continue; }}");
                                if (isBuf)
                                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out __cbuf.AddSlot())) {cFail}");
                                else if (structModels.Contains(itemModel))
                                {
                                    w.WriteLine($"if (!ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __iv)) {cFail}");
                                    w.WriteLine("__clist.Add(__iv);");
                                }
                                else
                                {
                                    w.WriteLine($"var __iv = ReadUnion{nnSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                                    w.WriteLine($"if (__iv is null) {cFail}");
                                    w.WriteLine("__clist.Add(__iv);");
                                }
                            }
                            else
                            {
                                bool itemIsNullableStruct = itemIsNullableVal && itemModel.TypeKind == TypeKind.Struct;
                                bool hasAttrs = HasAttributeProperties(coreAssembly, itemModel);
                                bool hasText = GetTextMember(coreAssembly, itemModel) is not null;
                                if (itemIsNullableStruct)
                                    w.WriteLine($"if (r.IsNilElement()) {{ {nilDisallowC} {nilConsumeCheck}{cFail} {(isBuf ? "__cbuf.AddSlot() = " : "__clist.Add(")}new Pending{nnSimple} {{ __IsNull = true }}{(isBuf ? "" : ")")}; continue; }}");
                                if (hasAttrs && !hasText)
                                {
                                    w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {cFail}");
                                }
                                else if (!hasAttrs && !hasText && !HasEffectiveRequiredMember(coreAssembly, module, itemModel, contextPreserveInitOnly))
                                {
                                    string reqCheck = HasRequiredCtorParameter(coreAssembly, module, itemModel, contextPreserveInitOnly) ? "if (__respectReqCtor) " + cFail + " " : "";
                                    w.WriteLine($"if (r.HasAttributes || r.StructuralError) {cFail}");
                                    if (isBuf)
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__cbuf.AddSlot() = default; continue; }}");
                                    else if (structModels.Contains(itemModel))
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__clist.Add(default); continue; }}");
                                    else
                                        w.WriteLine($"if (r.IsSelfClosing) {{ {reqCheck}__clist.Add(new Pending{nnSimple}()); continue; }}");
                                }
                                else
                                {
                                    w.WriteLine($"if ({(hasAttrs ? "" : "r.HasAttributes || ")}r.IsSelfClosing || r.StructuralError) {cFail}");
                                    if (hasAttrs)
                                        w.WriteLine($"if (r.IsNilElement() || r.StructuralError) {cFail}");
                                }
                                if (isBuf)
                                {
                                    w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out __cbuf.AddSlot())) {cFail}");
                                }
                                else if (structModels.Contains(itemModel))
                                {
                                    w.WriteLine($"if (!Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse}, out var __iv)) {cFail}");
                                    w.WriteLine("__clist.Add(__iv);");
                                }
                                else
                                {
                                    w.WriteLine($"var __iv = Read{nnSimple}(ref r{pctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValFalse});");
                                    w.WriteLine($"if (__iv is null) {cFail}");
                                    w.WriteLine("__clist.Add(__iv);");
                                }
                            }
                        }
                    }
                }

                if (localNeedsDispose)
                {
                    w.WriteLine("bool __cOk = false;");
                    using (w.Try())
                    {
                        EmitCollectionLoop();
                    }
                    using (w.Finally())
                    using (w.If("!__cOk"))
                    {
                        if (isBuf)
                        {
                            if (itemHasBuf)
                                w.WriteLine("var __ms = __cbuf.MutableSpan; for (int __j = 0; __j < __ms.Length; __j++) __ms[__j].Dispose();");
                            w.WriteLine("__cbuf.Dispose();");
                        }
                        else if (itemHasBuf)
                        {
                            w.WriteLine(structModels.Contains(itemModel!)
                                ? "foreach (var __x in __clist) __x.Dispose();"
                                : "foreach (var __x in __clist) __x?.Dispose();");
                        }
                    }
                    w.WriteLine($"if (!__cOk) {failStmt}");
                }
                else
                {
                    EmitCollectionLoop();
                }
                w.WriteLine($"__dict.Add(__key, {(isBuf ? "__cbuf" : "__clist")});");
            }
        }

        private static void EmitMaterializeHelper(
            SourceWriter w,
            DictReadPlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> readSet,
            HashSet<INamedTypeSymbol> structModels,
            HashSet<INamedTypeSymbol> leafConvModels,
            bool canPendingBuffer,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
        {
            string signature = (plan.NeedsInstance ? "private " : "private static ") + plan.TargetDisplay
                + " __MatDict_" + plan.Id.ToString(CultureInfo.InvariantCulture)
                + "(global::System.Collections.Generic.Dictionary<string, " + plan.PendingValueDisplay + "> __src"
                + (plan.NeedsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "") + ")";
            using (w.Method(signature))
            {
                if (!plan.NeedsTransform)
                {
                    w.WriteReturn(FormatMaterializeDictionaryExpr("__src", plan.Kind));
                    return;
                }
                w.WriteLine($"if (__src.Count == 0) return {FormatEmptyDictionaryExpr(plan.Kind, plan.ValueDisplay)};");
                w.WriteLine($"var __res = new global::System.Collections.Generic.Dictionary<string, {plan.ValueDisplay}>(__src.Count);");
                using (w.ForEach("var __kv in __src"))
                {
                    if (plan.InnerDictPlan is { } inner)
                    {
                        string xmlArg = inner.NeedsXml ? ", __xml" : "";
                        w.WriteLine($"__res.Add(__kv.Key, __kv.Value is null ? null! : __MatDict_{inner.Id}(__kv.Value{xmlArg}));");
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
                    {
                        string itemDisplay = FormatTypeNoTupleNames(colItem, includeNullable: true);
                        var colItemNamed = UnwrapNullable(coreAssembly, colItem);
                        var colItemNorm = colItemNamed is INamedTypeSymbol rawCn ? NormalizeTupleNamedType(rawCn) : null;
                        bool isNestedPending = colItemNorm is not null && IsFastEligibleModelKind(coreAssembly, module, colItemNorm) && readSet.Contains(colItemNorm);
                        bool colNullableVal = IsNullableValueType(plan.ValueType);
                        if (isNestedPending)
                        {
                            var itemModel = colItemNorm!;
                            bool itemIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(itemModel);
                            bool itemIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(itemModel);
                            string itemSimple = FastMethodName(itemModel);
                            string itemMatMethod = (itemIsUnion ? "MaterializeUnion" : "Materialize") + itemSimple;
                            string itemModelFull = ModelSymbolCache.Get(itemModel).FullyQualifiedName;
                            bool itemIsNullableStruct = IsNullableValueType(colItem) && itemModel.TypeKind == TypeKind.Struct;
                            string xmlArg = leafConvModels.Contains(itemModel) ? ", __xml" : "";
                            bool isStructItem = structModels.Contains(itemModel);
                            bool usesBuf = canPendingBuffer && isStructItem;
                            if (usesBuf)
                            {
                                if (colKind == FastCollectionKind.ImmutableArray && !colNullableVal)
                                {
                                    using (w.Block())
                                    {
                                        EmitBufBody();
                                    }
                                }
                                else
                                {
                                    w.WriteLine($"if (!__kv.Value.HasValue) __res.Add(__kv.Key, {(colNullableVal ? "null" : "null!")});");
                                    using (w.Else())
                                    {
                                        EmitBufBody();
                                    }
                                }

                                void EmitBufBody()
                                {
                                    w.WriteLine("var __span = __kv.Value.GetValueOrDefault().Span;");
                                    if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                                    {
                                        string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                                        w.WriteLine($"if (__span.Length == 0) __res.Add(__kv.Key, {FormatEmptyCollectionExpr(colKind, itemDisplay)});");
                                        using (w.Else())
                                        {
                                            w.WriteLine($"var __arr = new {itemDisplay}[__span.Length];");
                                            if (itemIsNullableStruct)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __span[__j].__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __span[__j]{xmlArg});");
                                            else
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = {itemMatMethod}(in __span[__j]{xmlArg});");
                                            w.WriteLine($"__res.Add(__kv.Key, {arrExpr});");
                                        }
                                    }
                                    else
                                    {
                                        w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemDisplay}>(__span.Length);");
                                        if (itemIsNullableStruct)
                                            w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add(__span[__j].__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __span[__j]{xmlArg}));");
                                        else
                                            w.WriteLine($"for (int __j = 0; __j < __span.Length; __j++) __items.Add({itemMatMethod}(in __span[__j]{xmlArg}));");
                                        w.WriteLine($"__res.Add(__kv.Key, {FormatCoreMaterializeCollectionExpr("__items", colKind)});");
                                    }
                                }
                            }
                            else
                            {
                                if (colKind == FastCollectionKind.ImmutableArray && !colNullableVal)
                                {
                                    using (w.Block())
                                    {
                                        w.WriteLine("var __cval = __kv.Value!;");
                                        EmitListBody();
                                    }
                                }
                                else
                                {
                                    w.WriteLine($"if (__kv.Value is null) __res.Add(__kv.Key, {(colNullableVal ? "null" : "null!")});");
                                    using (w.Else())
                                    {
                                        w.WriteLine("var __cval = __kv.Value;");
                                        EmitListBody();
                                    }
                                }

                                void EmitListBody()
                                {
                                    if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                                    {
                                        string arrExpr = colKind == FastCollectionKind.ImmutableArray ? "__AsImmutableArray(__arr)" : "__arr";
                                        w.WriteLine($"if (__cval.Count == 0) __res.Add(__kv.Key, {FormatEmptyCollectionExpr(colKind, itemDisplay)});");
                                        using (w.Else())
                                        {
                                            w.WriteLine($"var __arr = new {itemDisplay}[__cval.Count];");
                                            if (itemIsPoly)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __cval[__j] is null ? null! : MaterializePoly{itemSimple}(__cval[__j]{xmlArg});");
                                            else if (isStructItem && itemIsNullableStruct)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = __cval[__j]; __arr[__j] = __it.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __it{xmlArg}); }}");
                                            else if (isStructItem)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) {{ var __it = __cval[__j]; __arr[__j] = {itemMatMethod}(in __it{xmlArg}); }}");
                                            else if (itemIsNullableStruct)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = (__cval[__j] is null || __cval[__j].__IsNull) ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(__cval[__j]{xmlArg});");
                                            else if (itemIsUnion)
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = __cval[__j] is null ? null! : {itemMatMethod}(__cval[__j]{xmlArg});");
                                            else
                                                w.WriteLine($"for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = Materialize{itemSimple}(__cval[__j]{xmlArg});");
                                            w.WriteLine($"__res.Add(__kv.Key, {arrExpr});");
                                        }
                                    }
                                    else
                                    {
                                        w.WriteLine($"var __items = new global::System.Collections.Generic.List<{itemDisplay}>(__cval.Count);");
                                        if (itemIsPoly)
                                            w.WriteLine($"foreach (var __it in __cval) __items.Add(__it is null ? null! : MaterializePoly{itemSimple}(__it{xmlArg}));");
                                        else if (isStructItem && itemIsNullableStruct)
                                            w.WriteLine($"for (int __j = 0; __j < __cval.Count; __j++) {{ var __it = __cval[__j]; __items.Add(__it.__IsNull ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(in __it{xmlArg})); }}");
                                        else if (isStructItem)
                                            w.WriteLine($"for (int __j = 0; __j < __cval.Count; __j++) {{ var __it = __cval[__j]; __items.Add({itemMatMethod}(in __it{xmlArg})); }}");
                                        else if (itemIsNullableStruct)
                                            w.WriteLine($"foreach (var __it in __cval) __items.Add((__it is null || __it.__IsNull) ? ({itemModelFull}?)null : ({itemModelFull}?){itemMatMethod}(__it{xmlArg}));");
                                        else if (itemIsUnion)
                                            w.WriteLine($"foreach (var __it in __cval) __items.Add(__it is null ? null! : {itemMatMethod}(__it{xmlArg}));");
                                        else
                                            w.WriteLine($"foreach (var __it in __cval) __items.Add(Materialize{itemSimple}(__it{xmlArg}));");
                                        w.WriteLine($"__res.Add(__kv.Key, {FormatCoreMaterializeCollectionExpr("__items", colKind)});");
                                    }
                                }
                            }
                        }
                        else
                        {
                            if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ListInterface)
                                w.WriteLine("__res.Add(__kv.Key, __kv.Value!);");
                            else if (colKind == FastCollectionKind.ImmutableArray)
                            {
                                w.WriteLine(colNullableVal
                                    ? $"__res.Add(__kv.Key, __kv.Value is null ? ({plan.ValueDisplay})null : __ToImmutableArray(__kv.Value));"
                                    : "__res.Add(__kv.Key, __ToImmutableArray(__kv.Value!));");
                            }
                            else
                                w.WriteLine($"__res.Add(__kv.Key, __kv.Value is null ? null! : {FormatCoreMaterializeCollectionExpr("__kv.Value", colKind)});");
                        }
                    }
                    else
                    {
                        var valModel = NormalizeTupleNamedType((INamedTypeSymbol)UnwrapNullable(coreAssembly, plan.ValueType));
                        bool valIsPoly = activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(valModel);
                        bool valIsUnion = activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(valModel);
                        string valSimple = FastMethodName(valModel);
                        string valMatMethod = (valIsUnion ? "MaterializeUnion" : "Materialize") + valSimple;
                        string valFull = ModelSymbolCache.Get(valModel).FullyQualifiedName;
                        string xmlArg = leafConvModels.Contains(valModel) ? ", __xml" : "";
                        bool valIsNullableStruct = IsNullableValueType(plan.ValueType) && valModel.TypeKind == TypeKind.Struct;
                        bool valIsNonNullStruct = valModel.TypeKind == TypeKind.Struct && !valIsNullableStruct;
                        if (valIsPoly)
                            w.WriteLine($"__res.Add(__kv.Key, __kv.Value is null ? null! : MaterializePoly{valSimple}(__kv.Value{xmlArg}));");
                        else if (structModels.Contains(valModel))
                        {
                            if (valIsNonNullStruct)
                                w.WriteLine($"{{ var __v = __kv.Value.GetValueOrDefault(); __res.Add(__kv.Key, {valMatMethod}(in __v{xmlArg})); }}");
                            else if (valIsNullableStruct)
                                w.WriteLine($"if (!__kv.Value.HasValue) __res.Add(__kv.Key, null); else {{ var __v = __kv.Value.Value; __res.Add(__kv.Key, {valMatMethod}(in __v{xmlArg})); }}");
                            else
                                w.WriteLine($"if (!__kv.Value.HasValue) __res.Add(__kv.Key, null!); else {{ var __v = __kv.Value.Value; __res.Add(__kv.Key, {valMatMethod}(in __v{xmlArg})); }}");
                        }
                        else if (valIsNonNullStruct)
                            w.WriteLine($"__res.Add(__kv.Key, {valMatMethod}(__kv.Value!{xmlArg}));");
                        else if (valIsNullableStruct)
                            w.WriteLine($"__res.Add(__kv.Key, __kv.Value is null ? ({valFull}?)null : ({valFull}?){valMatMethod}(__kv.Value{xmlArg}));");
                        else
                            w.WriteLine($"__res.Add(__kv.Key, __kv.Value is null ? null! : {valMatMethod}(__kv.Value{xmlArg}));");
                    }
                }
                w.WriteReturn(FormatMaterializeDictionaryExpr("__res", plan.Kind));
            }
        }
    }
}
