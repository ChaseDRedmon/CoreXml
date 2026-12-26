using CoreXml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static void AddModel(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol model,
        bool contextInferClosed,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        HashSet<INamedTypeSymbol> closedGenericAllowed,
        INamedTypeSymbol? contextType = null)
    {
        model = NormalizeTupleNamedType(model);
        if (collections.ContainsKey(model)) return;
        models.Add(model);
        collections[model] = new(StringComparer.Ordinal);
        if (IsCSharpUnion(module, model))
        {
            AddUnionCaseModels(coreAssembly, module, compilation, model, contextInferClosed, models, collections, closedGenericAllowed);
            return;
        }
        bool hasTypeConverter = FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null;
        if (hasTypeConverter)
        {
            if (model.IsGenericType && !IsOpenGeneric(model))
                closedGenericAllowed.Add(model);
            return;
        }
        if (IsGenericValueTupleType(module, model))
        {
            if (!IsValidGenericValueTupleType(module, model) || IsOpenGeneric(model) ||
                !IsAccessibleTypeTree(model, contextType) || IsNonRegularGeneric(coreAssembly, module, model))
                return;
            closedGenericAllowed.Add(model);
            foreach (var vtField in GetValueTupleFields(model))
            {
                foreach (var nested in ObjectTypes(coreAssembly, module, vtField.Type, collections[model], contextInferClosed))
                    AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
            }
            return;
        }
        bool isEnumerableModel = model.SpecialType == SpecialType.System_Collections_IEnumerable ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            TryAsyncEnumerable(module, model, out _);
        bool isPolymorphic = !isEnumerableModel && IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed);
        if (isPolymorphic)
        {
            if (model.IsGenericType)
            {
                if (IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType) || IsNonRegularGeneric(coreAssembly, module, model))
                    return;
                closedGenericAllowed.Add(model);
            }
            AddPolymorphicDerivedModels(coreAssembly, module, compilation, model, contextInferClosed, models, collections, closedGenericAllowed, contextType);
        }
        if (model.IsGenericType && !closedGenericAllowed.Contains(model))
        {
            if (isEnumerableModel || IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType) || IsNonRegularGeneric(coreAssembly, module, model))
                return;
            closedGenericAllowed.Add(model);
        }
        foreach (var property in ReadableProperties(coreAssembly, model))
            if (GetKind(coreAssembly, property) is not null && FindDirectAttributeOrSubclass(coreAssembly, property, ConverterAttr) is null)
            {
                if (TryAnalyzeChoice(coreAssembly, module, model, property, property.Type, out GeneratedChoicePlan? choicePlan, out _) && choicePlan is not null)
                {
                    if (choicePlan.IsCollection)
                        RootChoiceCollectionBuilder(module, property.Type, collections[model]);
                    for (int bIdx = 0; bIdx < choicePlan.Branches.Length; bIdx++)
                    {
                        foreach (var nested in ObjectTypes(coreAssembly, module, choicePlan.Branches[bIdx].BranchType, collections[model], contextInferClosed))
                            AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                    }
                    continue;
                }
                var pf = PropertyFactsCache.Get(property, coreAssembly);
                bool skipAbstractCollectionItem = HasLevel0TypedArrayItemRules(pf);
                if (skipAbstractCollectionItem)
                {
                    if (property.Type is INamedTypeSymbol colNamed && TryCollection(module, colNamed, out _, out _))
                        collections[model].Add(CollectionType(module, colNamed).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                }
                else
                {
                    foreach (var nested in ObjectTypes(coreAssembly, module, property.Type, collections[model], contextInferClosed))
                        AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                }
                for (int r = 0; r < pf.ArrayItemRules.Length; r++)
                {
                    if (pf.ArrayItemRules[r].ItemType is { } ruleType)
                    {
                        foreach (var nested in ObjectTypes(coreAssembly, module, ruleType, collections[model], contextInferClosed))
                            AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                    }
                }
            }
        foreach (var field in MappedFields(coreAssembly, model))
            if (FindDirectAttributeOrSubclass(coreAssembly, field, ConverterAttr) is null)
            {
                foreach (var nested in ObjectTypes(coreAssembly, module, field.Type, collections[model], contextInferClosed))
                    AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                foreach (var rule in GetMemberArrayItemRules(coreAssembly, field))
                    if (rule.ItemType is { } ruleType)
                        foreach (var nested in ObjectTypes(coreAssembly, module, ruleType, collections[model], contextInferClosed))
                            AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
            }
        foreach (var field in IncludedFields(coreAssembly, model))
            if (FindDirectAttributeOrSubclass(coreAssembly, field, ConverterAttr) is null)
            {
                if (TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out GeneratedChoicePlan? fieldChoicePlan, out _) && fieldChoicePlan is not null)
                {
                    if (fieldChoicePlan.IsCollection)
                        RootChoiceCollectionBuilder(module, field.Type, collections[model]);
                    for (int bIdx = 0; bIdx < fieldChoicePlan.Branches.Length; bIdx++)
                    {
                        foreach (var nested in ObjectTypes(coreAssembly, module, fieldChoicePlan.Branches[bIdx].BranchType, collections[model], contextInferClosed))
                            AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                    }
                    continue;
                }
                foreach (var nested in ObjectTypes(coreAssembly, module, field.Type, collections[model], contextInferClosed))
                    AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                foreach (var rule in GetMemberArrayItemRules(coreAssembly, field))
                    if (rule.ItemType is { } ruleType)
                        foreach (var nested in ObjectTypes(coreAssembly, module, ruleType, collections[model], contextInferClosed))
                            AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
            }
        var mixedMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers;
        for (int mIdx = 0; mIdx < mixedMembers.Length; mIdx++)
        {
            if (TryExtractMixedContentBranches(coreAssembly, mixedMembers[mIdx], out var mixedBranches, out _, out _))
            {
                for (int bIdx = 0; bIdx < mixedBranches.Length; bIdx++)
                {
                    foreach (var nested in ObjectTypes(coreAssembly, module, mixedBranches[bIdx].BranchType, collections[model], contextInferClosed))
                        AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed, contextType);
                }
            }
        }
    }

    private static bool Validate(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool structural = false,
        bool contextInferClosed = false,
        HashSet<INamedTypeSymbol>? closedGenericAllowed = null,
        bool preserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        INamedTypeSymbol? contextType = null)
    {
        if (!validated.Add(model) && !structural) return true;
        if (ValidateWildcardMembers(coreAssembly, module, model, contextPropertyNamingPolicy) is { } wildcardError)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), wildcardError, model);
            return false;
        }
        if (!structural && IsCSharpUnion(module, model))
            return ValidateUnion(coreAssembly, module, binding, model, diagnostics, validated, contextInferClosed, closedGenericAllowed);
        _ = ResolveConverterInstantiationExpression(coreAssembly, binding, model, model, out bool hasTypeConverter, out string? typeConverterError);
        if (hasTypeConverter)
        {
            if (typeConverterError is not null)
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), typeConverterError, model);
                return false;
            }
            if (!CanEmitType(binding, model))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), "type cannot be emitted with the expected globally bound identity", model);
                return false;
            }
            return true;
        }
        int? typeIgnoreCondition = GetTypeIgnoreCondition(coreAssembly, model, out string? typeIgnoreError);
        if (typeIgnoreError is not null)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), typeIgnoreError, model);
            return false;
        }
        _ = GetKnownNamingPolicyAttribute(coreAssembly, model, out string? typePolicyError);
        if (typePolicyError is not null)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), typePolicyError, model);
            return false;
        }
        if (ValidateExtensionDataMember(coreAssembly, module, binding, model, out _) is { } extDataError)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), extDataError, model);
            return false;
        }
        if (ValidateNamespaceDeclarationsMember(coreAssembly, module, binding, model, out _) is { } nsDeclError)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), nsDeclError, model);
            return false;
        }
        if (ValidateMixedContentMember(coreAssembly, module, binding, model, out GeneratedMixedContentPlan? mixedPlan) is { } mixedError)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), mixedError, model);
            return false;
        }
        PolymorphicPlan? polyPlan = null;
        if (!structural && IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed))
        {
            if (!TryAnalyzePolymorphism(coreAssembly, module, binding.Model.Compilation, model, contextInferClosed, out polyPlan, out DiagnosticDescriptor? polyError, out string? polyReason))
            {
                diagnostics.Report(polyError ?? UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), polyReason ?? "invalid polymorphism configuration", model);
                return false;
            }
            if (polyPlan is { WarnRedundantClosedInference: true })
                diagnostics.Report(RedundantClosedInference, model.Locations.FirstOrDefault(), model.ToDisplayString(), null, model);
        }
        bool isPoly = polyPlan is not null;
        if (polyPlan is not null &&
            (ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).WildcardMembers.Length != 0 ||
             polyPlan.DerivedEntries.Any(entry => ModelSymbolCache.Get(entry.DerivedType).GetCoreFacts(coreAssembly).WildcardMembers.Length != 0)))
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                "polymorphic base and derived contracts cannot own XML wildcards", model);
            return false;
        }
        bool allowClosedGeneric = model.IsGenericType && !IsOpenGeneric(model) &&
            !IsNonRegularGeneric(coreAssembly, module, model) &&
            (isPoly || (closedGenericAllowed?.Contains(model) ?? false));
        bool allowAbstractOrInterface = isPoly && (model.IsAbstract || model.TypeKind == TypeKind.Interface);
        bool isSupportedStruct = !structural && IsSupportedStructModel(coreAssembly, module, model);
        if (isSupportedStruct)
        {
            var structFacts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
            if (structFacts.HasXmlOnCallback)
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    "lifecycle callbacks are not supported on struct contracts", model);
                return false;
            }
            if (structFacts.WildcardMembers.Length != 0)
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    "XML wildcards are not supported on struct contracts", model);
                return false;
            }
        }
        if (!structural && IsGenericValueTupleType(module, model))
        {
            if (!IsValidGenericValueTupleType(module, model) || !allowClosedGeneric || !IsAccessibleTypeTree(model, contextType))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    "ValueTuple requires a valid closed generic ValueTuple with accessible type arguments", model);
                return false;
            }
            var vtCtor = ScalarConstructor(coreAssembly, module, model, out string? vtCtorReason, preserveInitOnly);
            if (vtCtorReason is not null || vtCtor is null ||
                !CanEmitConstructor(coreAssembly, module, binding, model, vtCtor, preserveInitOnly))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    vtCtorReason ?? "ValueTuple constructor cannot be emitted with the expected globally bound identity", model);
                return false;
            }
            bool vtFifth = SupportsFifthEditionNames(coreAssembly, binding);
            foreach (var vtField in GetValueTupleFields(model))
            {
                if (!CanEmitType(binding, vtField.Type))
                {
                    diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                        $"field '{vtField.Name}' type cannot be emitted with the expected globally bound identity", model);
                    return false;
                }
                string vtWireName = ResolveGeneratedFieldName(coreAssembly, model, vtField, isIncluded: true, contextPropertyNamingPolicy);
                if (ValidateXmlName(vtWireName, "field", vtField.Name, vtFifth) is { } vtNameErr)
                {
                    diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), vtNameErr, model);
                    return false;
                }
                if (!ValidateType(coreAssembly, module, binding, vtField.Type, diagnostics, validated, out string? vtFieldErr,
                    contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                {
                    diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                        $"field '{vtField.Name}': {vtFieldErr}", model);
                    return false;
                }
            }
            return true;
        }
        string? reason = structural ? ValidateStructuralStruct(coreAssembly, module, binding, model) : null;
        var parameterized = structural || allowAbstractOrInterface ? null : ScalarConstructor(coreAssembly, module, model, out reason, preserveInitOnly);
        if (parameterized is not null && ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).WildcardMembers.Length != 0)
            reason = "XML wildcards require a parameterless class contract";
        if (reason is null && parameterized is not null && mixedPlan is not null)
            reason = "mixed content requires a parameterless class contract";
        if (reason is not null)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason, model);
            return false;
        }
        var directCtor = structural || allowAbstractOrInterface || parameterized is not null ? null : GetDirectZeroOrOutConstructor(coreAssembly, model);
        if (isPoly && ValidatePolymorphicContractSymbol(coreAssembly, module, model, derived: false, parameterized) is { } basePolyReason)
            reason = basePolyReason;
        else if (!structural && ((model.TypeKind != TypeKind.Class && !isSupportedStruct && !allowAbstractOrInterface) ||
            (model.IsAbstract && !allowAbstractOrInterface) ||
            (model.IsGenericType && !allowClosedGeneric) ||
            !IsAccessibleTypeTree(model, contextType)))
            reason = "only public, nonnested, nongeneric concrete classes are supported";
        else if (!structural && !allowAbstractOrInterface && parameterized is null && directCtor is null)
            reason = model.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public && IsErrorObsolete(c))
                ? "a public parameterless constructor not marked Obsolete(error: true) is required"
                : "a public parameterless constructor is required";
        else
        {
            if (parameterized is null)
            {
                var readableSet = new HashSet<IPropertySymbol>(ReadableProperties(coreAssembly, model), SymbolEqualityComparer.Default);
                foreach (var member in AllProperties(model).Cast<ISymbol>().Concat(AllFields(model)))
                {
                    if (member is IFieldSymbol { IsRequired: true })
                    { reason = $"required member '{member.Name}' prevents generated construction"; break; }
                    if (member is IPropertySymbol { IsRequired: true } reqProp)
                    {
                        bool allowedRequired = preserveInitOnly && directCtor is not null &&
                            readableSet.Contains(reqProp) && GetKind(coreAssembly, reqProp) is not null && HasWritableSetter(coreAssembly, reqProp);
                        if (!allowedRequired)
                        { reason = $"required member '{member.Name}' prevents generated construction"; break; }
                    }
                }
            }
            if (reason is null && parameterized is not null && !CanEmitConstructor(coreAssembly, module, binding, model, parameterized, preserveInitOnly))
                reason = "the scalar constructor or C0 metadata factory cannot be emitted with the expected globally bound identity";
            for (var level = model; reason is null && level is not null; level = level.BaseType)
                if (level.GetMembers().OfType<IPropertySymbol>().Any(p => GetCreationHandling(coreAssembly, p) is not null &&
                    (p.IsStatic || p.IsIndexer || p.GetMethod?.DeclaredAccessibility != Accessibility.Public)))
                    reason = "creation policy requires a public instance nonindexed getter";
            if (reason is null)
                foreach (var property in ReadableProperties(coreAssembly, model))
                {
                    if (IsExplicitlyIncludedProperty(coreAssembly, property) && (property.ReturnsByRef || property.ReturnsByRefReadonly))
                    { reason = $"property '{property.Name}' returns by reference"; break; }
                    _ = GetKnownNamingPolicyAttribute(coreAssembly, property, out string? propPolicyErr);
                    if (propPolicyErr is not null) { reason = propPolicyErr; break; }
                    var condition = GetIgnoreCondition(coreAssembly, property);
                    if (condition is not (null or 0 or 1 or 2 or 3 or 4 or 5))
                    { reason = $"property '{property.Name}' has an invalid XmlIgnore condition"; break; }
                    var creation = GetCreationHandling(coreAssembly, property);
                    if (creation is not (null or 0 or 1))
                    { reason = $"property '{property.Name}' has an invalid creation policy"; break; }
                    bool isPropRequired = Find(coreAssembly, property, Required) is not null ||
                        (preserveInitOnly && property.IsRequired) ||
                        (parameterized is not null && !SetsRequiredMembers(parameterized) && property.IsRequired);
                    int? effCondition = GetEffectivePropertyIgnoreCondition(coreAssembly, model, property,
                        string.Equals(GetKind(coreAssembly, property), "Text", StringComparison.Ordinal), isPropRequired, typeIgnoreCondition);
                    if (creation == 1 && (effCondition is 1 or 5 || parameterized is not null ||
!string.Equals(GetKind(coreAssembly, property), "Element", StringComparison.Ordinal) ||
                        property.Type is not INamedTypeSymbol list || !IsFrameworkType(module, list.OriginalDefinition, "System.Collections.Generic.List`1") ||
                        list.TypeArguments.Length != 1 || list.TypeArguments[0].SpecialType != SpecialType.System_Int32))
                    { reason = $"property '{property.Name}' does not support Populate"; break; }
                    if (condition == 1)
                    {
                        if (Find(coreAssembly, property, Required) is not null) { reason = $"property '{property.Name}' has conflicting XmlIgnore and XmlRequired attributes"; break; }
                        continue;
                    }
                    if (model.TypeKind == TypeKind.Struct && (property.ReturnsByRef || property.ReturnsByRefReadonly))
                    { reason = $"property '{property.Name}' returns by reference"; break; }
                    if (string.Equals(GetKind(coreAssembly, property), "Text", StringComparison.Ordinal) && condition is 2 or 3 or 4 or 5 ||
                        condition == 3 && !property.Type.IsReferenceType && property.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                    { reason = $"property '{property.Name}' does not support this XmlIgnore write condition"; break; }
                    bool bound = ConstructorBound(parameterized, property);
                    if ((condition == 5 && (Find(coreAssembly, property, Required) is not null || (preserveInitOnly && property.IsRequired))) ||
                        (effCondition == 5 && (bound ||
                            (parameterized is not null && Initializers(coreAssembly, model, parameterized, preserveInitOnly).Contains(property, SymbolEqualityComparer.Default)))))
                    { reason = $"property '{property.Name}' cannot ignore required or creator-associated input"; break; }
                    if (!bound && parameterized is null && property.SetMethod?.IsInitOnly == true && !(preserveInitOnly && HasWritableSetter(coreAssembly, property)))
                    { reason = $"property '{property.Name}' is init-only"; break; }
                    if (IsErrorObsolete(property) || IsErrorObsolete(property.GetMethod!) ||
                        creation != 1 && !bound && HasWritableSetter(coreAssembly, property) && IsErrorObsolete(property.SetMethod!))
                    { reason = $"property '{property.Name}' requires generated access not marked Obsolete(error: true)"; break; }
                    _ = ResolveConverterInstantiationExpression(coreAssembly, binding, property, property.Type, out bool hasMemberConv, out string? memberConvErr);
                    if (memberConvErr is not null) { reason = $"property '{property.Name}': {memberConvErr}"; break; }
                    bool analyzedChoice = TryAnalyzeChoice(coreAssembly, module, model, property, property.Type, out GeneratedChoicePlan? propChoicePlan, out string? propChoiceErr);
                    if (propChoiceErr is not null)
                    {
                        diagnostics.Report(AmbiguousChoice, property.Locations.FirstOrDefault() ?? model.Locations.FirstOrDefault(), model.ToDisplayString(), propChoiceErr, model);
                        return false;
                    }
                    if (hasMemberConv)
                    {
                        if (!string.Equals(GetKind(coreAssembly, property), "Element", StringComparison.Ordinal))
                        { reason = $"property '{property.Name}': member-level XmlConverter requires an element member"; break; }
                        if (!CanEmitType(binding, property.Type))
                        { reason = $"property '{property.Name}' type cannot be emitted with the expected globally bound identity"; break; }
                        continue;
                    }
                    if (HasDefaultValueAttr(property))
                    {
                        if (!CanEmitDefaultValueMetadata(coreAssembly))
                        { reason = $"property '{property.Name}' has [DefaultValue] on a core assembly without WithDefaultValue"; break; }
                        if (TryFormatDefaultValueExpression(property, property.Type, out string? defaultErr) is null && defaultErr is not null)
                        { reason = $"property '{property.Name}': {defaultErr}"; break; }
                    }
                    if (analyzedChoice && propChoicePlan is not null)
                    {
                        if (!CanEmitChoiceMetadata(coreAssembly))
                        { reason = $"property '{property.Name}' uses XML choice on a core assembly without WithChoice"; break; }
                        if (!CanEmitType(binding, property.Type))
                        { reason = $"property '{property.Name}' type cannot be emitted with the expected globally bound identity"; break; }
                        if (propChoicePlan.IdentifierType is not null && !CanEmitType(binding, propChoicePlan.IdentifierType))
                        { reason = $"property '{property.Name}' choice identifier type cannot be emitted"; break; }
                        if (propChoicePlan.IdentifierEnumType is not null && !CanEmitType(binding, propChoicePlan.IdentifierEnumType))
                        { reason = $"property '{property.Name}' choice identifier enum type cannot be emitted"; break; }
                        for (int bIdx = 0; bIdx < propChoicePlan.Branches.Length; bIdx++)
                        {
                            ITypeSymbol bType = propChoicePlan.Branches[bIdx].BranchType;
                            if (!CanEmitType(binding, bType))
                            { reason = $"property '{property.Name}' choice branch type '{bType}' cannot be emitted"; break; }
                            if (!ValidateType(coreAssembly, module, binding, bType, diagnostics, validated, out string? bReason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                            { reason = $"property '{property.Name}' choice branch '{propChoicePlan.Branches[bIdx].Name}': {bReason}"; break; }
                        }
                        if (reason is not null) break;
                        continue;
                    }
                    if (ValidateArrayAndItemRules(coreAssembly, module, binding, property, GetKind(coreAssembly, property) ?? "", diagnostics, validated, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType) is { } arrErr)
                    { reason = arrErr; break; }
                    if (HasLevel0TypedArrayItemRules(PropertyFactsCache.Get(property, coreAssembly)))
                    {
                        if (!CanEmitType(binding, property.Type))
                        { reason = $"property '{property.Name}' type cannot be emitted with the expected globally bound identity"; break; }
                        continue;
                    }
                    bool propTypeHasConverter = UnwrapNullable(property.Type) is INamedTypeSymbol propTypeNamed &&
                        FindDirectAttributeOrSubclass(coreAssembly, propTypeNamed, ConverterAttr) is not null;
                    if (!propTypeHasConverter && string.Equals(GetKind(coreAssembly, property), "Element", StringComparison.Ordinal) && CanEmitOpaqueElement(coreAssembly, module, binding, property.Type)) continue;
                    if (!ValidateType(coreAssembly, module, binding, property.Type, diagnostics, validated, out reason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType)) { reason = $"property '{property.Name}': {reason}"; break; }
                }
            if (reason is null) reason = ValidateFields(coreAssembly, binding, model, parameterized);
            if (reason is null) reason = ValidateIncludedFields(coreAssembly, module, binding, model, diagnostics, validated, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
            if (reason is null)
            {
                var seenChoiceIdTargets = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                foreach (var propCheck in ReadableProperties(coreAssembly, model))
                {
                    if (GetKind(coreAssembly, propCheck) is null) continue;
                    if (TryAnalyzeChoice(coreAssembly, module, model, propCheck, propCheck.Type, out GeneratedChoicePlan? cp, out _) &&
                        cp?.IdentifierTarget is { } idT && !seenChoiceIdTargets.Add(idT))
                    {
                        diagnostics.Report(AmbiguousChoice, propCheck.Locations.FirstOrDefault() ?? model.Locations.FirstOrDefault(), model.ToDisplayString(),
                            $"choice identifier member '{idT.Name}' cannot be referenced by more than one choice member", model);
                        return false;
                    }
                }
                foreach (var f in AllMappedFields(coreAssembly, model))
                {
                    _ = GetKnownNamingPolicyAttribute(coreAssembly, f, out string? fPolicyErr);
                    if (fPolicyErr is not null) { reason = fPolicyErr; break; }
                    int? fIgnoreCond = GetFieldIgnoreCondition(coreAssembly, f, typeIgnoreCondition, out string? fIgnoreErr);
                    if (fIgnoreErr is not null) { reason = fIgnoreErr; break; }
                    if (fIgnoreCond == 1) continue;
                    if (fIgnoreCond == 3 && !f.Type.IsReferenceType && f.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                    { reason = $"field '{f.Name}' does not support this XmlIgnore write condition"; break; }
                    _ = ResolveConverterInstantiationExpression(coreAssembly, binding, f, f.Type, out _, out string? fConvErr);
                    if (fConvErr is not null) { reason = $"field '{f.Name}': {fConvErr}"; break; }
                    if (HasDefaultValueAttr(f))
                    {
                        if (!CanEmitDefaultValueMetadata(coreAssembly))
                        { reason = $"field '{f.Name}' has [DefaultValue] on a core assembly without WithDefaultValue"; break; }
                        if (TryFormatDefaultValueExpression(f, f.Type, out string? fDefErr) is null && fDefErr is not null)
                        { reason = $"field '{f.Name}': {fDefErr}"; break; }
                    }
                    if (IsExplicitlyIncludedField(coreAssembly, f))
                    {
                        bool fAnalyzedChoice = TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out GeneratedChoicePlan? fChoicePlan, out string? fChoiceErr);
                        if (fChoiceErr is not null)
                        {
                            diagnostics.Report(AmbiguousChoice, f.Locations.FirstOrDefault() ?? model.Locations.FirstOrDefault(), model.ToDisplayString(), fChoiceErr, model);
                            return false;
                        }
                        if (fAnalyzedChoice && fChoicePlan is not null)
                        {
                            if (fChoicePlan.IdentifierTarget is { } fidT && !seenChoiceIdTargets.Add(fidT))
                            {
                                diagnostics.Report(AmbiguousChoice, f.Locations.FirstOrDefault() ?? model.Locations.FirstOrDefault(), model.ToDisplayString(),
                                    $"choice identifier member '{fidT.Name}' cannot be referenced by more than one choice member", model);
                                return false;
                            }
                            if (!CanEmitChoiceMetadata(coreAssembly))
                            { reason = $"field '{f.Name}' uses XML choice on a core assembly without WithChoice"; break; }
                            for (int bIdx = 0; bIdx < fChoicePlan.Branches.Length; bIdx++)
                            {
                                ITypeSymbol bType = fChoicePlan.Branches[bIdx].BranchType;
                                if (!CanEmitType(binding, bType) || !ValidateType(coreAssembly, module, binding, bType, diagnostics, validated, out _, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                                { reason = $"field '{f.Name}' choice branch type '{bType}' is unsupported"; break; }
                            }
                            if (reason is not null) break;
                            continue;
                        }
                    }
                    if (ValidateFieldArrayAndItemRules(coreAssembly, module, binding, f, diagnostics, validated, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType) is { } fArrErr)
                    { reason = fArrErr; break; }
                }
            }
            bool useFifthEditionNames = SupportsFifthEditionNames(coreAssembly, binding);
            if (reason is null) reason = ValidateMappings(coreAssembly, module, model, useFifthEditionNames, contextPropertyNamingPolicy);
            if (reason is null)
            {
                var rootNs = GetRootNamespace(coreAssembly, model);
                if (string.Equals(rootNs, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                    string.Equals(rootNs, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                    HasInvalidXmlNamespaceChars(rootNs))
                {
                    reason = "root uses a reserved xmlns name or namespace";
                }
            }
            if (reason is null)
            {
                var root = GetPolymorphicOrGenericRoot(coreAssembly, model);
                // Keep implicit CLR spelling and its old admission; reflection encodes Fifth-only CLR names.
                bool explicitRoot = Find(coreAssembly, model, Root)?.ConstructorArguments.FirstOrDefault().Value is string;
                reason = ValidateXmlName(root, "root", useFifthEditionNames: useFifthEditionNames && explicitRoot);
            }
        }
        if (reason is null)
        {
            if (polyPlan is not null)
            {
                foreach (PolymorphicDerivedEntry entry in polyPlan.DerivedEntries)
                {
                    var derivedParam = ScalarConstructor(coreAssembly, module, entry.DerivedType, out string? derivedCtorReason, preserveInitOnly);
                    if (derivedCtorReason is not null)
                    {
                        diagnostics.Report(UnsupportedModel, entry.DerivedType.Locations.FirstOrDefault(), entry.DerivedType.ToDisplayString(), derivedCtorReason, entry.DerivedType);
                        return false;
                    }
                    if (ValidatePolymorphicContractSymbol(coreAssembly, module, entry.DerivedType, derived: true, derivedParam) is { } derivedPolyReason)
                    {
                        diagnostics.Report(UnsupportedModel, entry.DerivedType.Locations.FirstOrDefault(), entry.DerivedType.ToDisplayString(), derivedPolyReason, entry.DerivedType);
                        return false;
                    }
                    if (!Validate(coreAssembly, module, binding, entry.DerivedType, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                        return false;
                }
            }
            return true;
        }
        diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason, model);
        return false;
    }

    private static string StructReceiver(INamedTypeSymbol model, string box) =>
        "global::System.Runtime.CompilerServices.Unsafe.Unbox<" + FormatTypeNoTupleNames(model) + ">(" + box + ")";

    private static string? ValidateStructuralStruct(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model)
    {
        if (UnmappedAttribute(model, coreAssembly) is not null)
            return "StructuralStruct does not support a local XmlUnmappedMemberHandling override";
        if (model.TypeKind != TypeKind.Struct || model.IsRecord || model.IsReadOnly || model.IsRefLikeType ||
            model.IsGenericType || model.ContainingType is not null || model.DeclaredAccessibility != Accessibility.Public ||
            IsScalar(coreAssembly, model) || model.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
            ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers.Length != 0 ||
            ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers.Length != 0 ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            model.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared) ||
            model.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.ContainingAssembly, coreAssembly) &&
                a.AttributeClass!.Name is not "XmlRootAttribute") ||
            model.AllInterfaces.Any(i => s_xmlOnCallbackNames.Any(n =>
                SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.IXmlOn" + n)))) ||
            AllFields(model).Any(f => f.IsRequired || f.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.ContainingAssembly, coreAssembly))))
            return "StructuralStruct requires an ordinary public top-level mutable nongeneric struct with implicit construction, no mapped fields or callbacks";
        var properties = Properties(model);
        if (!properties.Any(p => GetKind(coreAssembly, p) is not null) || AllProperties(model).Any(p => p.IsRequired || p.SetMethod?.IsInitOnly == true ||
            Find(coreAssembly, p, Required) is not null || GetCreationHandling(coreAssembly, p) is not null ||
            p.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.ContainingAssembly, coreAssembly) &&
                (p.IsStatic || p.IsIndexer || p.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                 a.AttributeClass!.Name is not ("XmlElementAttribute" or "XmlAttributeAttribute" or "XmlTextAttribute" or "XmlIgnoreAttribute" or "XmlPropertyOrderAttribute")))) || properties.Any(p =>
                p.RefKind != RefKind.None || p.SetMethod?.DeclaredAccessibility != Accessibility.Public ||
                !IsScalar(coreAssembly, p.Type) || !SymbolEqualityComparer.Default.Equals(p.ContainingType, model)))
            return "StructuralStruct requires public ordinary read/write scalar properties without required, init or population semantics";
        // Framework reference facades may place Unsafe separately from Object. References are trusted
        // inputs, not authenticated publishers; never admit a source or ambiguous name-only definition.
        var objectAssembly = binding.Model.Compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var unsafeType = objectAssembly.GetTypeByMetadataName("System.Runtime.CompilerServices.Unsafe") ??
            objectAssembly.ResolveForwardedType("System.Runtime.CompilerServices.Unsafe");
        if (unsafeType is null)
        {
            var definitions = module.ReferencedAssemblySymbols.Where(a => string.Equals(a.Identity.Name, "System.Runtime.CompilerServices.Unsafe", StringComparison.Ordinal) &&
                a.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }))
                .Select(a => a.GetTypeByMetadataName("System.Runtime.CompilerServices.Unsafe") ??
                    a.ResolveForwardedType("System.Runtime.CompilerServices.Unsafe"))
                .OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
            unsafeType = definitions.Length == 1 ? definitions[0] : null;
        }
        if (unsafeType is null || !IsFrameworkType(module, unsafeType, "System.Runtime.CompilerServices.Unsafe") ||
            !CanEmitType(binding, unsafeType) || !CanEmitType(binding, model))
            return "StructuralStruct requires genuine globally bound framework Unsafe";
        var methods = unsafeType.GetMembers("Unbox").OfType<IMethodSymbol>().Where(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && !m.IsVararg && !IsErrorObsolete(m) &&
            m.Arity == 1 && m.ReturnsByRef && !m.ReturnsByRefReadonly &&
            SymbolEqualityComparer.Default.Equals(m.ReturnType, m.TypeParameters[0]) &&
            m.TypeParameters[0].HasValueTypeConstraint && !m.TypeParameters[0].AllowsRefLikeType &&
            !m.TypeParameters[0].HasUnmanagedTypeConstraint && !m.TypeParameters[0].HasReferenceTypeConstraint &&
            // Imported struct constraints can include System.ValueType (and the implied new() flag).
            // Neither is an additional restriction; interfaces and other base constraints are.
            m.TypeParameters[0].ConstraintTypes.All(t => SymbolEqualityComparer.Default.Equals(t,
                binding.Model.Compilation.GetSpecialType(SpecialType.System_ValueType))) &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
            !m.Parameters[0].IsOptional && !m.Parameters[0].IsParams &&
            m.Parameters[0].Type.SpecialType == SpecialType.System_Object).ToArray();
        if (methods.Length != 1) return "framework Unsafe.Unbox must return writable ref T from object with the struct constraint";
        string receiver = StructReceiver(model, "default(object)!");
        var invocation = SyntaxFactory.ParseExpression(receiver);
        if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, invocation, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol bound ||
            !SymbolEqualityComparer.Default.Equals(bound.OriginalDefinition, methods[0]) || !bound.ReturnsByRef || bound.ReturnsByRefReadonly ||
            !SymbolEqualityComparer.Default.Equals(bound.ReturnType, model) ||
            !SymbolEqualityComparer.Default.Equals(binding.Model.GetSpeculativeTypeInfo(binding.Position, invocation,
                SpeculativeBindingOption.BindAsExpression).Type, model))
            return "Unsafe.Unbox receiver cannot be emitted with the expected ref-return identity";
        foreach (var property in properties)
        {
            var access = SyntaxFactory.ParseExpression(receiver + "." + Escape(property.Name));
            if (!CanEmitType(binding, property.Type) || !SymbolEqualityComparer.Default.Equals(property,
                binding.Model.GetSpeculativeSymbolInfo(binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol))
                return $"property '{property.Name}' cannot bind on the writable unboxed receiver";
            string call = "new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
                property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "), static o => " + StructReceiver(model, "o") + "." + Escape(property.Name) +
                ", static (o,v) => " + StructReceiver(model, "o") + "." + Escape(property.Name) + " = (" +
                property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false)";
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, SyntaxFactory.ParseExpression(call),
                SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol constructor ||
                !IsFieldMetadataConstructor(coreAssembly, binding.Model.Compilation, constructor))
                return "struct property delegates cannot bind to the expected metadata constructor";
        }
        return null;
    }

    private static bool CanEmitOpaqueElement(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, ITypeSymbol type)
    {
        var leaf = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                        IsFrameworkType(module, nullable.OriginalDefinition, "System.Nullable`1") ? nullable.TypeArguments[0] : type;
        if (leaf is INamedTypeSymbol leafUnion && IsCSharpUnion(module, leafUnion))
            return false;
        if (leaf is INamedTypeSymbol leafStruct &&
            (IsSupportedStructModel(coreAssembly, module, leafStruct) ||
             IsGenericValueTupleType(module, leafStruct) ||
             IsExcludedBclStruct(module, leafStruct)))
            return false;
        return leaf is INamedTypeSymbol
                        { TypeKind: TypeKind.Struct, IsRefLikeType: false, IsUnboundGenericType: false, DeclaredAccessibility: Accessibility.Public, SpecialType: SpecialType.None } opaque &&
                        !IsScalar(coreAssembly, opaque) &&
                        !(opaque.ContainingType is null && string.Equals(opaque.MetadataName, "Nullable`1", StringComparison.Ordinal) && string.Equals(opaque.ContainingNamespace.ToDisplayString(), "System", StringComparison.Ordinal)) &&
                        (!opaque.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
                         opaque.ContainingType is not null || !string.Equals(opaque.MetadataName, "ImmutableArray`1", StringComparison.Ordinal) ||
!string.Equals(opaque.ContainingNamespace.ToDisplayString(), "System.Collections.Immutable", StringComparison.Ordinal)) &&
                        IsPubliclyVisible(opaque) && CanEmitType(binding, type);
    }

    private static bool IsPubliclyVisible(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
            if (current.DeclaredAccessibility != Accessibility.Public) return false;
        return true;
    }

    private static IPropertySymbol[] AllProperties(INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).AllProperties;

    private static IPropertySymbol[] Properties(INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).Properties;

    private static IFieldSymbol[] MappedFields(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MappedFields;

    private static string FieldName(IAssemblySymbol coreAssembly, IFieldSymbol field) =>
        (string)Find(coreAssembly, field, Element)!.ConstructorArguments[0].Value!;

    private static string FieldNamespace(IAssemblySymbol coreAssembly, IFieldSymbol field) =>
        Find(coreAssembly, field, Element)!.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Namespace", StringComparison.Ordinal)).Value.Value as string ?? "";

    private static string? ValidateFields(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model, IMethodSymbol? constructor)
    {
        var fields = MappedFields(coreAssembly, model);
        if (fields.Length == 0) return null;
        var zero = model.InstanceConstructors.FirstOrDefault(c => c.DeclaredAccessibility == Accessibility.Public &&
            c.Parameters.Length == 0 && !c.IsVararg && !IsErrorObsolete(c));
        if (zero is null || !CanEmitConstructor(coreAssembly, binding.Model.Compilation.SourceModule, binding, model, zero))
            return "XmlElement fields require an emittable public non-vararg parameterless constructor";
        foreach (var field in fields)
        {
            var attributes = field.GetAttributes().Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass,
                coreAssembly.GetTypeByMetadataName(Element))).ToArray();
            if (attributes.Length != 1 || attributes[0].AttributeConstructor is not { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public,
                    IsVararg: false, Parameters.Length: 1 } attributeConstructor ||
                attributeConstructor.Parameters[0].RefKind != RefKind.None || attributeConstructor.Parameters[0].IsOptional ||
                attributeConstructor.Parameters[0].IsParams ||
                attributeConstructor.Parameters[0].Type.SpecialType != SpecialType.System_String ||
                attributes[0].ConstructorArguments.Length != 1 ||
                attributes[0].ConstructorArguments[0] is not { Kind: TypedConstantKind.Primitive, Type.SpecialType: SpecialType.System_String, Value: string name } ||
                name.Length == 0 || attributes[0].NamedArguments.Length > 1 ||
                attributes[0].NamedArguments.Any(a => !string.Equals(a.Key, "Namespace", StringComparison.Ordinal) ||
                    a.Value is not { Kind: TypedConstantKind.Primitive, Type.SpecialType: SpecialType.System_String, Value: string }))
                return $"field '{field.Name}' has an invalid XmlElement payload";
            if (model.BaseType?.SpecialType != SpecialType.System_Object || constructor is not null ||
                model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
                !SymbolEqualityComparer.Default.Equals(field.ContainingType, model) ||
                field.DeclaredAccessibility != Accessibility.Public || field.IsStatic || field.IsConst || field.IsReadOnly ||
                field.IsVolatile || field.IsRequired || field.IsImplicitlyDeclared || field.AssociatedSymbol is not null ||
                field.RefKind != RefKind.None || !IsScalar(coreAssembly, field.Type) || IsErrorObsolete(field))
                return $"field '{field.Name}' requires a declared public writable nonvolatile nonrequired scalar on a flat ordinary class with parameterless activation";
            if (!CanEmitType(binding, model) || !CanEmitType(binding, field.Type))
                return $"field '{field.Name}' type cannot be emitted with the expected globally bound identity";
            var access = SyntaxFactory.ParseExpression("default(" + model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")!." + Escape(field.Name));
            if (!SymbolEqualityComparer.Default.Equals(field, binding.Model.GetSpeculativeSymbolInfo(
                binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol))
                return $"field '{field.Name}' cannot be emitted with the expected globally bound identity";
            var kind = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlMemberKind");
            var kindAccess = SyntaxFactory.ParseExpression("global::CoreXml.Serialization.Metadata.XmlMemberKind.Element");
            if (kind is null || binding.Model.GetSpeculativeSymbolInfo(binding.Position, kindAccess,
                SpeculativeBindingOption.BindAsExpression).Symbol is not IFieldSymbol kindField ||
                !SymbolEqualityComparer.Default.Equals(kindField.ContainingType, kind) ||
                !SymbolEqualityComparer.Default.Equals(kindField.Type, kind) ||
                kindField.DeclaredAccessibility != Accessibility.Public || !kindField.IsStatic || !kindField.IsConst ||
                kindField.ConstantValue is not int value || value != 0)
                return "field element metadata cannot be emitted with the expected globally bound identity";
            var call = SyntaxFactory.ParseExpression("new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
                field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "), static o => ((" +
                model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")o)." + Escape(field.Name) +
                ", static (o,v) => ((" + model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")o)." + Escape(field.Name) +
                " = (" + field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")v!, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false)");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol metadataConstructor ||
                !IsFieldMetadataConstructor(coreAssembly, binding.Model.Compilation, metadataConstructor))
                return "field metadata constructor cannot be emitted with the expected globally bound identity";
        }
        return null;
    }

    private static bool IsFieldMetadataConstructor(IAssemblySymbol coreAssembly, Compilation compilation, IMethodSymbol constructor)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        var type = core.GetUniqueReferencedFrameworkType("System.Type");
        var func2 = core.GetUniqueReferencedFrameworkType("System.Func`2");
        var func3 = core.GetUniqueReferencedFrameworkType("System.Func`3");
        var action2 = core.GetUniqueReferencedFrameworkType("System.Action`2");
        var kind = core.GetType("CoreXml.Serialization.Metadata.XmlMemberKind");
        if (type is null || func2 is null || func3 is null || action2 is null || kind?.TypeKind != TypeKind.Enum ||
            !IsFrameworkType(compilation.SourceModule, type, "System.Type") ||
            !IsFrameworkType(compilation.SourceModule, func2, "System.Func`2") ||
            !IsFrameworkType(compilation.SourceModule, func3, "System.Func`3") ||
            !IsFrameworkType(compilation.SourceModule, action2, "System.Action`2")) return false;
        var obj = compilation.GetSpecialType(SpecialType.System_Object);
        var text = compilation.GetSpecialType(SpecialType.System_String);
        var boolean = compilation.GetSpecialType(SpecialType.System_Boolean);
        ITypeSymbol[] expected = [text, type, func2.Construct(obj, obj), action2.Construct(obj, obj), kind, text,
            boolean, compilation.GetSpecialType(SpecialType.System_Int32), func3.Construct(obj, obj, boolean), boolean, boolean];
        return constructor.MethodKind == MethodKind.Constructor && constructor.DeclaredAccessibility == Accessibility.Public &&
            !constructor.IsStatic && !constructor.IsVararg && !IsErrorObsolete(constructor) &&
            SymbolEqualityComparer.Default.Equals(constructor.ContainingType,
                core.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo")) &&
            constructor.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional && !p.IsParams) &&
            expected.SequenceEqual(constructor.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default);
    }

    private static bool IsErrorObsolete(ISymbol symbol)
    {
        while (symbol is IPropertySymbol { OverriddenProperty: { } property }) symbol = property;
        while (symbol is IMethodSymbol { OverriddenMethod: { } method }) symbol = method;
        var attrs = symbol.GetAttributes();
        for (int i = 0; i < attrs.Length; i++)
        {
            var a = attrs[i];
            if (BindingCache.HasMetadataName(a.AttributeClass, "System", "ObsoleteAttribute") &&
                a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is string &&
                a.ConstructorArguments[1].Value is true)
                return true;
        }
        return false;
    }

    private static bool IsObsolete(ISymbol symbol)
    {
        while (symbol is IPropertySymbol { OverriddenProperty: { } property }) symbol = property;
        while (symbol is IMethodSymbol { OverriddenMethod: { } method }) symbol = method;
        var attrs = symbol.GetAttributes();
        for (int i = 0; i < attrs.Length; i++)
        {
            if (BindingCache.HasMetadataName(attrs[i].AttributeClass, "System", "ObsoleteAttribute"))
                return true;
        }
        return false;
    }

    private static IEnumerable<IFieldSymbol> AllFields(INamedTypeSymbol model)
    {
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic) yield return field;
    }

    private static bool ValidateRootEntry(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        ITypeSymbol rootType,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool contextInferClosed,
        HashSet<INamedTypeSymbol> closedGenericAllowed,
        bool preserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol contextType)
    {
        if (!IsAccessibleTypeTree(rootType, contextType))
        {
            diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                rootType.ToDisplayString(), "root type is not accessible from the serializer context");
            return false;
        }
        if (!CanEmitType(binding, rootType))
        {
            diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                rootType.ToDisplayString(), "root type cannot be emitted with the expected globally bound identity");
            return false;
        }
        var info = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.Metadata.XmlTypeInfo`1");
        if (info is null || !CanEmitType(binding, info.Construct(rootType)) ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlTypeInfo") ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlPropertyInfo"))
        {
            diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                rootType.ToDisplayString(), "root metadata cannot be emitted with the expected globally bound identities");
            return false;
        }

        ITypeSymbol unwrapped = UnwrapNullable(coreAssembly, rootType);
        if (unwrapped is INamedTypeSymbol rootEnum && rootEnum.TypeKind == TypeKind.Enum)
        {
            if (ValidateEnumType(coreAssembly, rootEnum) is { } enumError)
            {
                diagnostics.Report(InvalidEnumWireName, rootEnum.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                    rootEnum.ToDisplayString(), enumError, rootEnum);
                return false;
            }
            return true;
        }

        if (IsSupportedRootNullableStruct(coreAssembly, module, rootType, contextType, out var underlyingStruct) && underlyingStruct is not null)
        {
            if (!Validate(coreAssembly, module, binding, underlyingStruct, diagnostics, validated, structural: false,
                contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                return false;
            return true;
        }

        if (TryClassifyFastCollection(coreAssembly, module, rootType, out _, out var itemType))
        {
            if (rootType is INamedTypeSymbol namedCol && !CanEmitCollection(binding, namedCol, itemType))
            {
                diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                    rootType.ToDisplayString(), "collection type or its preservation target cannot be emitted with the expected globally bound identity");
                return false;
            }
            if (!ValidateType(coreAssembly, module, binding, itemType, diagnostics, validated, out string? itemReason,
                contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
            {
                if (itemReason is not null && UnwrapNullable(coreAssembly, itemType) is not INamedTypeSymbol { TypeKind: TypeKind.Enum })
                {
                    diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                        rootType.ToDisplayString(), itemReason);
                }
                return false;
            }
        }
        else if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out var dictValueType))
        {
            if (rootType is INamedTypeSymbol namedDict && !CanEmitCollection(binding, namedDict, dictValueType))
            {
                diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                    rootType.ToDisplayString(), "dictionary type or its preservation target cannot be emitted with the expected globally bound identity");
                return false;
            }
            if (!ValidateType(coreAssembly, module, binding, dictValueType, diagnostics, validated, out string? valReason,
                contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
            {
                if (valReason is not null && UnwrapNullable(coreAssembly, dictValueType) is not INamedTypeSymbol { TypeKind: TypeKind.Enum })
                {
                    diagnostics.Report(UnsupportedModel, rootType.Locations.FirstOrDefault() ?? contextType.Locations.FirstOrDefault(),
                        rootType.ToDisplayString(), valReason);
                }
                return false;
            }
        }
        return true;
    }

    private static bool ValidateType(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, ITypeSymbol type, DiagnosticBag diagnostics, HashSet<INamedTypeSymbol> validated, out string? reason, bool contextInferClosed = false, HashSet<INamedTypeSymbol>? closedGenericAllowed = null, bool preserveInitOnly = false, int contextPropertyNamingPolicy = 0, INamedTypeSymbol? contextType = null)
    {
        reason = null;
        ITypeSymbol unwrappedPre = UnwrapNullable(type);
        if (unwrappedPre is INamedTypeSymbol convNamed && FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
            return Validate(coreAssembly, module, binding, convNamed, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        if (IsScalar(coreAssembly, type) || IsStreamType(type))
        {
            if (IsStreamType(type))
            {
                if (CanEmitType(binding, type)) return true;
                reason = $"stream type '{type}' cannot be emitted with the expected globally bound identity";
                return false;
            }
            if (unwrappedPre is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
            {
                if (!IsAccessibleTypeTree(enumNamed, contextType))
                {
                    reason = $"enum type '{enumNamed}' is not accessible from the serializer context";
                    return false;
                }
                if (ValidateEnumType(coreAssembly, enumNamed) is { } enumError)
                {
                    diagnostics.Report(InvalidEnumWireName, enumNamed.Locations.FirstOrDefault(), enumNamed.ToDisplayString(), enumError, enumNamed);
                    reason = enumError;
                    return false;
                }
            }
            if (CanEmitType(binding, type)) return true;
            reason = $"scalar type '{type}' cannot be emitted with the expected globally bound identity";
            return false;
        }
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1 || !array.IsSZArray) { reason = $"unsupported array type '{type}'"; return false; }
            bool elemHasConv = UnwrapNullable(array.ElementType) is INamedTypeSymbol elemConvNamed && FindDirectAttributeOrSubclass(coreAssembly, elemConvNamed, ConverterAttr) is not null;
            if (!elemHasConv && CanEmitOpaqueElement(coreAssembly, module, binding, array.ElementType)) return true;
            return ValidateType(coreAssembly, module, binding, array.ElementType, diagnostics, validated, out reason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        }
        if (TryCollection(module, type, out var item, out var unsupported))
        {
            if (!CanEmitCollection(binding, (INamedTypeSymbol)type, item!))
            { reason = $"collection type '{type}' or its preservation target cannot be emitted with the expected globally bound identity"; return false; }
            bool itemHasConv = UnwrapNullable(item!) is INamedTypeSymbol itemConvNamed && FindDirectAttributeOrSubclass(coreAssembly, itemConvNamed, ConverterAttr) is not null;
            if (!itemHasConv && CanEmitOpaqueElement(coreAssembly, module, binding, item!)) return true;
            return ValidateType(coreAssembly, module, binding, item!, diagnostics, validated, out reason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        }
        if (TryAsyncEnumerable(module, type, out var asyncItem))
        {
            if (!CanEmitType(binding, type) || !CanEmitType(binding, asyncItem!))
            { reason = $"async enumerable type '{type}' cannot be emitted with the expected globally bound identity"; return false; }
            bool itemHasConv = UnwrapNullable(asyncItem!) is INamedTypeSymbol itemConvNamed && FindDirectAttributeOrSubclass(coreAssembly, itemConvNamed, ConverterAttr) is not null;
            if (!itemHasConv && CanEmitOpaqueElement(coreAssembly, module, binding, asyncItem!)) return true;
            return ValidateType(coreAssembly, module, binding, asyncItem!, diagnostics, validated, out reason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        }
        if (unsupported) { reason = $"unsupported collection type '{type}'"; return false; }
        ITypeSymbol unwrappedType = UnwrapNullable(type);
        if (unwrappedType is INamedTypeSymbol unionNamed && IsCSharpUnion(module, unionNamed))
            return Validate(coreAssembly, module, binding, unionNamed, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        if (type is INamedTypeSymbol polyNamed && IsAccessibleTypeTree(polyNamed, contextType) &&
            IsPolymorphicCandidate(coreAssembly, module, polyNamed, contextInferClosed))
            return Validate(coreAssembly, module, binding, polyNamed, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        if (unwrappedType is INamedTypeSymbol structNamed && structNamed.TypeKind == TypeKind.Struct)
        {
            structNamed = NormalizeTupleNamedType(structNamed);
            if (IsSupportedStructModel(coreAssembly, module, structNamed) && IsAccessibleTypeTree(structNamed, contextType))
                return Validate(coreAssembly, module, binding, structNamed, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
        }
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } named || !IsAccessibleTypeTree(named, contextType))
        { reason = $"unsupported type '{type}'"; return false; }
        return Validate(coreAssembly, module, binding, named, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType);
    }

    private static bool IsSupportedParameterizedMemberType(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ISymbol member,
        ITypeSymbol type)
    {
        if (FindDirectAttributeOrSubclass(coreAssembly, member, ConverterAttr) is not null)
            return !type.IsRefLikeType && type.TypeKind != TypeKind.Pointer && type.TypeKind != TypeKind.FunctionPointer && !TryAsyncEnumerable(module, type, out _);
        return IsSupportedParameterizedElementType(coreAssembly, module, type, depth: 0);
    }

    private static bool IsSupportedParameterizedElementType(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        int depth)
    {
        if (depth > 8)
            return false;
        if (type.IsRefLikeType || type.TypeKind == TypeKind.Pointer || type.TypeKind == TypeKind.FunctionPointer || TryAsyncEnumerable(module, type, out _))
            return false;
        ITypeSymbol unwrapped = UnwrapNullable(coreAssembly, type);
        if (unwrapped is INamedTypeSymbol convNamed && FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
            return true;
        if (IsScalar(coreAssembly, type) || IsStreamType(type))
            return true;
        if (type is IArrayTypeSymbol array)
            return array.Rank == 1 && array.IsSZArray && IsSupportedParameterizedElementType(coreAssembly, module, array.ElementType, depth + 1);
        if (TryCollection(module, type, out var itemType, out _))
            return itemType is not null && IsSupportedParameterizedElementType(coreAssembly, module, itemType, depth + 1);
        if (unwrapped is INamedTypeSymbol unionNamed && IsCSharpUnion(module, unionNamed))
            return true;
        if (unwrapped is INamedTypeSymbol structArg && structArg.TypeKind == TypeKind.Struct)
            return IsSupportedStructModel(coreAssembly, module, NormalizeTupleNamedType(structArg));
        return true;
    }

    private static bool ScalarHierarchy(INamedTypeSymbol model)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? current = model; current?.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
        {
            // ponytail: PE symbols can omit private hiders; imported hierarchies need complete declaration facts first.
            if (current is null || IsOpenGeneric(current) || !IsPubliclyVisibleTypeTree(current) ||
                !current.Locations.Any(l => l.IsInSource)) return false;
            foreach (string name in current.GetMembers().OfType<IPropertySymbol>()
                .Where(static p => !(p.IsImplicitlyDeclared && string.Equals(p.MetadataName, "EqualityContract", StringComparison.Ordinal)))
                .Select(static p => p.MetadataName).Distinct(StringComparer.Ordinal))
                if (!names.Add(name)) return false;
        }
        return true;
    }

    private static bool ConstructorBound(IMethodSymbol? constructor, IPropertySymbol property) =>
        constructor?.Parameters.Any(p => !IsOutParameter(p) && string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase) &&
            SymbolEqualityComparer.Default.Equals(p.Type, property.Type)) == true;

    private static IPropertySymbol[] Initializers(IAssemblySymbol coreAssembly, INamedTypeSymbol model, IMethodSymbol constructor, bool preserveInitOnly = false)
    {
        if (preserveInitOnly)
            return [];
        return ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null && !ConstructorBound(constructor, p) &&
            HasWritableSetter(coreAssembly, p) &&
            (p.SetMethod!.IsInitOnly || p.IsRequired && !SetsRequiredMembers(constructor)))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
    }

    private static IMethodSymbol? ScalarConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, out string? reason, bool preserveInitOnly = false)
    {
        var cached = ModuleTypeCache.Get(module).GetOrAddScalarConstructor(model, coreAssembly, preserveInitOnly,
            () =>
            {
                var ctor = ComputeScalarConstructor(coreAssembly, module, model, preserveInitOnly, out var r);
                return (ctor, r);
            });
        reason = cached.Error;
        return cached.Constructor;
    }

    private static IMethodSymbol? ComputeScalarConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, bool preserveInitOnly, out string? reason)
    {
        reason = null;
        model = NormalizeTupleNamedType(model);
        if (IsGenericValueTupleType(module, model))
        {
            if (!IsValidGenericValueTupleType(module, model) || IsOpenGeneric(model) || !IsPubliclyVisibleTypeTree(model))
                return null;
            var vtCtors = model.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared && c.DeclaredAccessibility == Accessibility.Public).Take(2).ToArray();
            if (vtCtors.Length != 1 || vtCtors[0].IsVararg || IsErrorObsolete(vtCtors[0]))
                return null;
            var vtFields = GetValueTupleFields(model);
            var vtParams = vtCtors[0].Parameters;
            if (vtFields.Length == 0 || vtFields.Length != vtParams.Length)
                return null;
            for (int i = 0; i < vtFields.Length; i++)
            {
                if (!SymbolEqualityComparer.Default.Equals(vtFields[i].Type, vtParams[i].Type) ||
                    !IsSupportedParameterizedElementType(coreAssembly, module, vtFields[i].Type, depth: 0))
                    return null;
            }
            return vtCtors[0];
        }
        bool isStruct = model.TypeKind == TypeKind.Struct;
        IMethodSymbol? markedFirst = null;
        int markedCount = 0;
        IMethodSymbol? publicZero = null;
        IMethodSymbol? implicitStructZero = null;
        IMethodSymbol? singlePublicCtor = null;
        int publicCtorCount = 0;
        foreach (var c in model.InstanceConstructors)
        {
            if (Find(coreAssembly, c, Constructor) is not null)
            {
                if (markedCount == 0) markedFirst = c;
                markedCount++;
            }
            if (c.DeclaredAccessibility == Accessibility.Public)
            {
                if (isStruct && c.IsImplicitlyDeclared)
                {
                    if (c.Parameters.Length == 0 && implicitStructZero is null) implicitStructZero = c;
                    continue;
                }
                if (c.Parameters.Length == 0 && publicZero is null) publicZero = c;
                if (publicCtorCount == 0) singlePublicCtor = c;
                publicCtorCount++;
            }
        }
        if (markedCount > 1) { reason = "only one instance constructor may have XmlConstructor"; return null; }
        if (markedCount == 1 && (markedFirst!.IsVararg || IsErrorObsolete(markedFirst)))
        { reason = "XmlConstructor requires a supported constructor"; return null; }
        if (markedCount == 1 && markedFirst!.Parameters.All(IsOutParameter)) return null;
        if (markedCount != 0) reason = "the XmlConstructor argument plan is not a supported constructor contract";
        var zero = markedCount == 0
            ? (publicZero ?? (isStruct && publicCtorCount == 0 && !HasNonPublicParameterlessStructCtor(model) ? implicitStructZero : null))
            : null;
        var readableProps = ReadableProperties(coreAssembly, model);
        int propCount = 0;
        bool hasInitOnlyProp = false;
        for (int i = 0; i < readableProps.Length; i++)
        {
            if (GetKind(coreAssembly, readableProps[i]) is not null)
            {
                propCount++;
                if (readableProps[i].SetMethod?.IsInitOnly == true) hasInitOnlyProp = true;
            }
        }
        // Public zero without mapped INIT (or when PreserveInitOnlyPropertyDefaults is true) stays on the direct factory path.
        if (zero is not null && (preserveInitOnly || !hasInitOnlyProp)) return null;
        bool isSupportedStruct = isStruct && IsSupportedStructModel(coreAssembly, module, model);
        if ((model.TypeKind != TypeKind.Class && !isSupportedStruct) || model.IsAbstract ||
            IsOpenGeneric(model) || !IsPubliclyVisibleTypeTree(model) ||
            IsScalar(coreAssembly, model) ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            TryAsyncEnumerable(module, model, out _) ||
            AllFields(model).Any(f => f.IsRequired)) return null;
        var coreFacts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (coreFacts.ExtensionDataMembers.Length != 0 ||
            coreFacts.NamespaceDeclarationsMembers.Length != 0 ||
            coreFacts.MixedContentMembers.Length != 0 ||
            coreFacts.WildcardMembers.Length != 0) return null;
        IMethodSymbol? candidateCtor = zero ?? (markedCount == 0 ? (publicCtorCount == 1 ? singlePublicCtor : null) : markedFirst);
        if (candidateCtor is null || candidateCtor.IsVararg || IsErrorObsolete(candidateCtor)) return null;
        var allRawParams = candidateCtor.Parameters;
        var parameters = GetInputParameters(candidateCtor);
        if (parameters.Length == 0 && (preserveInitOnly || !hasInitOnlyProp)) return null;
        var includedFields = IncludedFields(coreAssembly, model);
        if (parameters.Length > 32 || propCount < 1 || propCount + includedFields.Length > 32 || parameters.Length > propCount)
            return null;
        var properties = new IPropertySymbol[propCount];
        int pWrite = 0;
        for (int i = 0; i < readableProps.Length; i++)
        {
            var p = readableProps[i];
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue;
            if (!IsSupportedParameterizedMemberType(coreAssembly, module, p, p.Type) || p.ReturnsByRef || p.ReturnsByRefReadonly ||
                GetCreationHandling(coreAssembly, p) == 1) return null;
            if (string.Equals(kind, "Element", StringComparison.Ordinal) &&
                (TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out var propChoice, out var propChoiceErr) && propChoice is not null || propChoiceErr is not null))
                return null;
            properties[pWrite++] = p;
        }
        if (includedFields.Any(f => f.IsReadOnly || !IsSupportedParameterizedMemberType(coreAssembly, module, f, f.Type) ||
                (TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out var fieldChoice, out var fieldChoiceErr) && fieldChoice is not null || fieldChoiceErr is not null)) ||
            allRawParams.Any(p => p.IsParams || (!IsOutParameter(p) && (p.IsOptional != p.HasExplicitDefaultValue || ConstructorDefault(p) is null)))) return null;
        if (model.BaseType?.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType) && !ScalarHierarchy(model)) return null;
        var allModelProps = AllProperties(model);
        bool hasRequired = false;
        bool allRequiredNotBound = true;
        for (int i = 0; i < allModelProps.Length; i++)
        {
            if (!allModelProps[i].IsRequired) continue;
            hasRequired = true;
            if (ConstructorBound(candidateCtor, allModelProps[i])) allRequiredNotBound = false;
        }
        // Hierarchy zero-INIT does not extend the flat source-only required-zero profile.
        if (!preserveInitOnly && parameters.Length == 0 && model.BaseType?.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType) && hasRequired) return null;
        const string languageRequired = "System.Runtime.CompilerServices.RequiredMemberAttribute";
        bool setsRequired = candidateCtor.GetAttributes().Any(a => a.AttributeClass is { } attribute &&
            IsFrameworkType(module, attribute, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"));
        bool sourceRequired = ScalarHierarchy(model) &&
            !SetsRequiredMembers(candidateCtor) &&
            allRequiredNotBound;
        if (!preserveInitOnly && parameters.Length == 0 && hasRequired && !sourceRequired) return null;
        if (hasRequired &&
            (!preserveInitOnly && !setsRequired && !sourceRequired ||
             module.ContainingAssembly.GetTypeByMetadataName(languageRequired) is not null ||
             !module.ReferencedAssemblySymbols.Any(a => (a.GetTypeByMetadataName(languageRequired) ?? a.ResolveForwardedType(languageRequired)) is { } attribute &&
                IsFrameworkType(module, attribute, languageRequired))))
            return null;
        if (hasRequired)
        {
            for (int i = 0; i < allModelProps.Length; i++)
            {
                var reqProp = allModelProps[i];
                if (reqProp.IsRequired && (!properties.Contains(reqProp, SymbolEqualityComparer.Default) || !HasWritableSetter(coreAssembly, reqProp)))
                    return null;
            }
        }
        var seen = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        // ponytail: at most 32 members; index CLR keys if the admission limit grows.
        foreach (var parameter in parameters)
        {
            IPropertySymbol? match = null;
            for (int i = 0; i < properties.Length; i++)
            {
                var p = properties[i];
                if (string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))
                {
                    if (match is not null) return null;
                    match = p;
                }
            }
            if (match is null || !seen.Add(match)) return null;
        }
        if (properties.Any(p => !seen.Contains(p) && !HasWritableSetter(coreAssembly, p))) return null;
        reason = null;
        return candidateCtor;
    }

    private static bool CanEmitConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, IMethodSymbol constructor, bool preserveInitOnly = false)
    {
        var compilation = binding.Model.Compilation;
        model = NormalizeTupleNamedType(model);
        bool isValueTuple = IsGenericValueTupleType(module, model);
        if (!CanEmitType(binding, model) || (!isValueTuple && ReadableProperties(coreAssembly, model).Any(p => GetKind(coreAssembly, p) is not null && !CanEmitType(binding, p.ContainingType)))) return false;
        string full = FormatTypeNoTupleNames(model);
        var initializers = isValueTuple ? [] : Initializers(coreAssembly, model, constructor, preserveInitOnly);
        bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, constructor, preserveInitOnly);
        bool hasByRef = constructor.Parameters.Any(IsByRefParameter);
        bool hasUnsafeInit = initializers.Any(NeedsUnsafeInitializerSetter);
        if (!useUnsafeCtor && !hasByRef && !hasUnsafeInit)
        {
            foreach (var initializer in initializers)
            {
                var access = SyntaxFactory.ParseExpression("default(" + full + ")!." + Escape(initializer.Name));
                if (!SymbolEqualityComparer.Default.Equals(initializer,
                    binding.Model.GetSpeculativeSymbolInfo(binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
            }
            var call = SyntaxFactory.ParseExpression("new " + full + "(" +
                string.Join(", ", constructor.Parameters.Select(p => "default(" + FormatTypeNoTupleNames(p.Type) + ")")) + ")" +
                (initializers.Length == 0 ? "" : " { " + string.Join(", ", initializers.Select(p => Escape(p.Name) + " = default(" +
                    FormatTypeNoTupleNames(p.Type) + ")")) + " }"));
            if (!SymbolEqualityComparer.Default.Equals(constructor,
                binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
        }
        else
        {
            if (constructor.Parameters.Any(p => !CanEmitType(binding, p.Type))) return false;
            if ((useUnsafeCtor || hasUnsafeInit) && !CanEmitUnsafeAccessors(module, binding)) return false;
        }
        foreach (var parameter in GetInputParameters(constructor))
        {
            object? value = parameter.HasExplicitDefaultValue ? parameter.ExplicitDefaultValue : null;
            if (value is not (float or double or decimal or DateTime)) continue;
            var expression = SyntaxFactory.ParseExpression(ConstructorDefault(parameter)!);
            var operation = expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
                .Single(n => n is InvocationExpressionSyntax or ObjectCreationExpressionSyntax);
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, operation, SpeculativeBindingOption.BindAsExpression).Symbol as IMethodSymbol;
            if (value is float or double)
            {
                var bits = compilation.GetTypeByMetadataName("System.BitConverter");
                var input = value is float ? SpecialType.System_Int32 : SpecialType.System_Int64;
                var output = value is float ? SpecialType.System_Single : SpecialType.System_Double;
                if (bits is null || !IsFrameworkType(module, bits, "System.BitConverter") || !CanEmitType(binding, bits) ||
                    actual is not { IsStatic: true, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 1 } ||
                    !SymbolEqualityComparer.Default.Equals(actual.ContainingType, bits) || actual.Parameters[0].Type.SpecialType != input ||
                    actual.ReturnType.SpecialType != output) return false;
            }
            else
            {
                var expectedType = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableParameter
                    ? nullableParameter.TypeArguments[0] : parameter.Type;
                if (actual is not { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public } ||
                    !SymbolEqualityComparer.Default.Equals(actual.ContainingType, expectedType)) return false;
            }
        }
        var info = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlTypeInfo`1");
        var property = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlPropertyInfo");
        var policy = coreAssembly.GetTypeByMetadataName("CoreXml.XmlUnmappedMemberHandling");
        var func = compilation.GetTypeByMetadataName("System.Func`1"); var func2 = compilation.GetTypeByMetadataName("System.Func`2");
        var action = compilation.GetTypeByMetadataName("System.Action`1");
        if (info is null || property is null || policy?.TypeKind != TypeKind.Enum || func is null || func2 is null || action is null ||
            !IsFrameworkType(module, func, "System.Func`1") || !IsFrameworkType(module, func2, "System.Func`2") ||
            !IsFrameworkType(module, action, "System.Action`1") || !CanEmitType(binding, info.Construct(model))) return false;
        var obj = compilation.GetSpecialType(SpecialType.System_Object); var text = compilation.GetSpecialType(SpecialType.System_String);
        var enumerable = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
        var nullable = compilation.GetSpecialType(SpecialType.System_Nullable_T); var t = info.TypeParameters[0];
        var members = enumerable.Construct(property); var callback = action.Construct(obj);
        ITypeSymbol[] expected = [text, func.Construct(t), members, text, callback, callback, callback, callback,
            nullable.Construct(policy), func2.Construct(compilation.CreateArrayTypeSymbol(obj), t), members, enumerable.Construct(obj), members];
        return info.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public &&
            c.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional) &&
            expected.SequenceEqual(c.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default)).Take(2).Count() == 1;
    }

    private static bool CanEmitCollection((SemanticModel Model, int Position) binding, INamedTypeSymbol type, ITypeSymbol item)
    {
        var compilation = binding.Model.Compilation;
        if (!CanEmitType(binding, type)) return false;
        type = CollectionType(compilation.SourceModule, type);
        bool dictionary = type.TypeArguments.Length == 2;
        bool immutableSortedDictionary = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2");
        bool set = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.HashSet`1") ||
            IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.ISet`1") ||
            IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.IReadOnlySet`1");
        bool sortedSet = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.SortedSet`1");
        bool queue = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.Queue`1");
        bool stack = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.Stack`1");
        bool concurrentQueue = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Concurrent.ConcurrentQueue`1");
        bool concurrentStack = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Concurrent.ConcurrentStack`1");
        bool collection = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.ObjectModel.Collection`1");
        bool linkedList = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.LinkedList`1");
        string metadataName = linkedList ? "System.Collections.Generic.LinkedList`1" : dictionary ? (IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Concurrent.ConcurrentDictionary`2") ? "System.Collections.Concurrent.ConcurrentDictionary`2" : IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.SortedList`2") ? "System.Collections.Generic.SortedList`2" : (immutableSortedDictionary || IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.SortedDictionary`2")) ? "System.Collections.Generic.SortedDictionary`2" : "System.Collections.Generic.Dictionary`2") : collection ? "System.Collections.ObjectModel.Collection`1" : set ? "System.Collections.Generic.HashSet`1" : sortedSet ? "System.Collections.Generic.SortedSet`1" : queue ? "System.Collections.Generic.Queue`1" : stack ? "System.Collections.Generic.Stack`1" : concurrentQueue ? "System.Collections.Concurrent.ConcurrentQueue`1" : concurrentStack ? "System.Collections.Concurrent.ConcurrentStack`1" : IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.ObjectModel.ObservableCollection`1") ? "System.Collections.ObjectModel.ObservableCollection`1" : "System.Collections.Generic.List`1";
        var definition = compilation.GetTypeByMetadataName(metadataName);
        if (definition is null || !IsFrameworkType(compilation.SourceModule, definition, metadataName)) return false;
        var concrete = dictionary ? definition.Construct(type.TypeArguments[0], item) : definition.Construct(item);
        if (!CanEmitType(binding, type) || !CanEmitType(binding, concrete)) return false;
        bool immutableSortedSet = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedSet`1");
        bool immutableArray = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableArray`1");
        bool immutableHashSet = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableHashSet`1");
        bool immutableQueue = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableQueue`1");
        bool immutableStack = IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableStack`1");
        if (immutableSortedSet || immutableArray || immutableQueue || immutableStack || immutableHashSet || IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableList`1"))
        {
            string factoryName = immutableSortedSet ? "System.Collections.Immutable.ImmutableSortedSet" : immutableArray ? "System.Collections.Immutable.ImmutableArray" : immutableQueue ? "System.Collections.Immutable.ImmutableQueue" :
                immutableStack ? "System.Collections.Immutable.ImmutableStack" :
                immutableHashSet ? "System.Collections.Immutable.ImmutableHashSet" : "System.Collections.Immutable.ImmutableList";
            var factoryType = compilation.GetTypeByMetadataName(factoryName);
            if (factoryType is not { IsStatic: true } || !IsFrameworkType(compilation.SourceModule, factoryType, factoryName) ||
                !SymbolEqualityComparer.Default.Equals(factoryType.ContainingAssembly, type.ContainingAssembly) ||
                !CanEmitType(binding, factoryType)) return false;
            var factories = factoryType.GetMembers("CreateRange").OfType<IMethodSymbol>()
                .Where(m => m.IsStatic && m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 1 &&
                    !m.ReturnsByRef && !m.ReturnsByRefReadonly &&
                    SymbolEqualityComparer.Default.Equals(m.ContainingType, factoryType) &&
                    m.Parameters is [{ RefKind: RefKind.None, Type: INamedTypeSymbol argument }] &&
                    argument.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
                    SymbolEqualityComparer.Default.Equals(argument.TypeArguments[0], m.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(m.ReturnType, type.OriginalDefinition.Construct(m.TypeParameters[0])))
                .Take(2).ToArray();
            if (factories.Length != 1) return false;
            var call = SyntaxFactory.ParseExpression("global::" + factoryName + ".CreateRange<" +
                FormatTypeNoTupleNames(item) + ">(new " +
                FormatTypeNoTupleNames(concrete) + "())");
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol;
            if (!SymbolEqualityComparer.Default.Equals(actual, factories[0].Construct(item))) return false;
        }
        if (immutableSortedDictionary || IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Immutable.ImmutableDictionary`2"))
        {
            string factoryName = immutableSortedDictionary ? "System.Collections.Immutable.ImmutableSortedDictionary" : "System.Collections.Immutable.ImmutableDictionary";
            var factoryType = compilation.GetTypeByMetadataName(factoryName);
            if (factoryType is not { IsStatic: true } || !IsFrameworkType(compilation.SourceModule, factoryType, factoryName) ||
                !SymbolEqualityComparer.Default.Equals(factoryType.ContainingAssembly, type.ContainingAssembly) ||
                !CanEmitType(binding, factoryType)) return false;
            var factories = factoryType.GetMembers("CreateRange").OfType<IMethodSymbol>()
                .Where(m => m.IsStatic && m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 2 &&
                    !m.ReturnsByRef && !m.ReturnsByRefReadonly && SymbolEqualityComparer.Default.Equals(m.ContainingType, factoryType) &&
                    m.Parameters is [{ RefKind: RefKind.None, Type: INamedTypeSymbol argument }] &&
                    argument.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
                    argument.TypeArguments[0] is INamedTypeSymbol pair &&
                    IsFrameworkType(compilation.SourceModule, pair.OriginalDefinition, "System.Collections.Generic.KeyValuePair`2") &&
                    pair.TypeArguments.Length == 2 &&
                    SymbolEqualityComparer.Default.Equals(pair.TypeArguments[0], m.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(pair.TypeArguments[1], m.TypeParameters[1]) &&
                    SymbolEqualityComparer.Default.Equals(m.ReturnType, type.OriginalDefinition.Construct(m.TypeParameters[0], m.TypeParameters[1])))
                .Take(2).ToArray();
            if (factories.Length != 1) return false;
            var builder = SyntaxFactory.ParseExpression("new " + FormatTypeNoTupleNames(concrete) + "()");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, builder, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol
                { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 } constructor ||
                !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, concrete)) return false;
            var call = SyntaxFactory.ParseExpression("global::" + factoryName + ".CreateRange<" +
                string.Join(", ", type.TypeArguments.Select(t => FormatTypeNoTupleNames(t))) + ">(" + builder.ToFullString() + ")");
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol;
            if (!SymbolEqualityComparer.Default.Equals(actual, factories[0].Construct(type.TypeArguments.ToArray()))) return false;
        }
        if (IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Frozen.FrozenSet`1"))
        {
            const string factoryName = "System.Collections.Frozen.FrozenSet";
            var factoryType = compilation.GetTypeByMetadataName(factoryName);
            if (factoryType is not { IsStatic: true } || !IsFrameworkType(compilation.SourceModule, factoryType, factoryName) ||
                !SymbolEqualityComparer.Default.Equals(factoryType.ContainingAssembly, type.ContainingAssembly) ||
                !CanEmitType(binding, factoryType)) return false;
            var factories = factoryType.GetMembers("ToFrozenSet").OfType<IMethodSymbol>()
                .Where(m => m.IsStatic && m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 1 &&
                    !m.ReturnsByRef && !m.ReturnsByRefReadonly &&
                    SymbolEqualityComparer.Default.Equals(m.ContainingType, factoryType) &&
                    m.Parameters is [{ RefKind: RefKind.None, Type: INamedTypeSymbol arg0 }, { RefKind: RefKind.None, Type: INamedTypeSymbol arg1 }] &&
                    arg0.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
                    SymbolEqualityComparer.Default.Equals(arg0.TypeArguments[0], m.TypeParameters[0]) &&
                    IsFrameworkType(compilation.SourceModule, arg1.OriginalDefinition, "System.Collections.Generic.IEqualityComparer`1") &&
                    arg1.TypeArguments.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(arg1.TypeArguments[0], m.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(m.ReturnType, type.OriginalDefinition.Construct(m.TypeParameters[0])))
                .Take(2).ToArray();
            if (factories.Length != 1) return false;
            string itemFqn = FormatTypeNoTupleNames(item);
            var call = SyntaxFactory.ParseExpression("global::" + factoryName + ".ToFrozenSet<" + itemFqn +
                ">(new " + FormatTypeNoTupleNames(concrete) +
                "(), default(global::System.Collections.Generic.IEqualityComparer<" + itemFqn + ">))");
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol;
            if (!SymbolEqualityComparer.Default.Equals(actual, factories[0].Construct(item))) return false;
            var emptyExpr = SyntaxFactory.ParseExpression(FormatTypeNoTupleNames(type) + ".Empty");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, emptyExpr, SpeculativeBindingOption.BindAsExpression).Symbol is not IPropertySymbol emptyProp ||
                !emptyProp.IsStatic || emptyProp.DeclaredAccessibility != Accessibility.Public ||
                !SymbolEqualityComparer.Default.Equals(emptyProp.ContainingType, type)) return false;
        }
        if (IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Frozen.FrozenDictionary`2"))
        {
            const string factoryName = "System.Collections.Frozen.FrozenDictionary";
            var factoryType = compilation.GetTypeByMetadataName(factoryName);
            if (factoryType is not { IsStatic: true } || !IsFrameworkType(compilation.SourceModule, factoryType, factoryName) ||
                !SymbolEqualityComparer.Default.Equals(factoryType.ContainingAssembly, type.ContainingAssembly) ||
                !CanEmitType(binding, factoryType)) return false;
            var factories = factoryType.GetMembers("ToFrozenDictionary").OfType<IMethodSymbol>()
                .Where(m => m.IsStatic && m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 2 &&
                    !m.ReturnsByRef && !m.ReturnsByRefReadonly &&
                    SymbolEqualityComparer.Default.Equals(m.ContainingType, factoryType) &&
                    m.Parameters is [{ RefKind: RefKind.None, Type: INamedTypeSymbol arg0 }, { RefKind: RefKind.None, Type: INamedTypeSymbol arg1 }] &&
                    arg0.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T &&
                    arg0.TypeArguments[0] is INamedTypeSymbol pair &&
                    IsFrameworkType(compilation.SourceModule, pair.OriginalDefinition, "System.Collections.Generic.KeyValuePair`2") &&
                    pair.TypeArguments.Length == 2 &&
                    SymbolEqualityComparer.Default.Equals(pair.TypeArguments[0], m.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(pair.TypeArguments[1], m.TypeParameters[1]) &&
                    IsFrameworkType(compilation.SourceModule, arg1.OriginalDefinition, "System.Collections.Generic.IEqualityComparer`1") &&
                    arg1.TypeArguments.Length == 1 &&
                    SymbolEqualityComparer.Default.Equals(arg1.TypeArguments[0], m.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(m.ReturnType, type.OriginalDefinition.Construct(m.TypeParameters[0], m.TypeParameters[1])))
                .Take(2).ToArray();
            if (factories.Length != 1) return false;
            var builder = SyntaxFactory.ParseExpression("new " + FormatTypeNoTupleNames(concrete) + "()");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, builder, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol
                { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 } constructor ||
                !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, concrete)) return false;
            string keyFqn = FormatTypeNoTupleNames(type.TypeArguments[0]);
            string typeArgs = string.Join(", ", type.TypeArguments.Select(t => FormatTypeNoTupleNames(t)));
            var call = SyntaxFactory.ParseExpression("global::" + factoryName + ".ToFrozenDictionary<" + typeArgs +
                ">(" + builder.ToFullString() + ", default(global::System.Collections.Generic.IEqualityComparer<" + keyFqn + ">))");
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol;
            if (!SymbolEqualityComparer.Default.Equals(actual, factories[0].Construct(type.TypeArguments.ToArray()))) return false;
            var emptyExpr = SyntaxFactory.ParseExpression(FormatTypeNoTupleNames(type) + ".Empty");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, emptyExpr, SpeculativeBindingOption.BindAsExpression).Symbol is not IPropertySymbol emptyProp ||
                !emptyProp.IsStatic || emptyProp.DeclaredAccessibility != Accessibility.Public ||
                !SymbolEqualityComparer.Default.Equals(emptyProp.ContainingType, type)) return false;
        }
        if (IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.ObjectModel.ReadOnlyCollection`1"))
        {
            var ctorExpr = SyntaxFactory.ParseExpression("new " + FormatTypeNoTupleNames(type) +
                "(new " + FormatTypeNoTupleNames(concrete) + "())");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, ctorExpr, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol
                { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 1 } roCtor ||
                !SymbolEqualityComparer.Default.Equals(roCtor.ContainingType, type)) return false;
            var emptyExpr = SyntaxFactory.ParseExpression(FormatTypeNoTupleNames(type) + ".Empty");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, emptyExpr, SpeculativeBindingOption.BindAsExpression).Symbol is not IPropertySymbol emptyProp ||
                !emptyProp.IsStatic || emptyProp.DeclaredAccessibility != Accessibility.Public ||
                !SymbolEqualityComparer.Default.Equals(emptyProp.ContainingType, type)) return false;
        }
        return true;
    }

    private static bool CanEmitMetadata(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, INamedTypeSymbol model, bool contextInferClosed = false, bool structural = false, bool contextPreserveInitOnly = false)
    {
        if (IsCSharpUnion(module, model))
            return CanEmitUnionMetadata(coreAssembly, module, binding, model);
        var info = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.Metadata.XmlTypeInfo`1");
        if (FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
        {
            return CanEmitType(binding, model) && info is not null && CanEmitType(binding, info.Construct(model)) &&
                CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlTypeInfo") &&
                CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlPropertyInfo");
        }
        var properties = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        if (!CanEmitType(binding, model) || properties.Any(p => !CanEmitType(binding, p.ContainingType)) ||
            info is null || !CanEmitType(binding, info.Construct(model)) ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlTypeInfo") ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlPropertyInfo") ||
            (properties.Length != 0 || AllMappedFields(coreAssembly, model).Length != 0 || IsGenericValueTupleType(module, model)) && !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlMemberKind") ||
            UnmappedAttribute(model, coreAssembly) is not null && !CanEmitCoreType(coreAssembly, binding, "CoreXml.XmlUnmappedMemberHandling")) return false;
        if (StructNeedsUnsafeUnboxForMetadata(coreAssembly, module, model, structural, contextPreserveInitOnly) &&
            !CanBindFrameworkUnsafeUnbox(module, binding, model))
        {
            return false;
        }
        if (ModelNeedsAnyUnsafeAccessor(coreAssembly, module, model, structural, contextPreserveInitOnly) &&
            !CanEmitUnsafeAccessors(module, binding))
        {
            return false;
        }
        if (IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed))
        {
            INamedTypeSymbol? kvp = ModuleTypeCache.Get(module).GetUniqueFrameworkType("System.Collections.Generic.KeyValuePair`2");
            INamedTypeSymbol? xmlTypeInfo = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.Metadata.XmlTypeInfo");
            if (kvp is null || xmlTypeInfo is null ||
                !CanEmitType(binding, kvp.Construct(binding.Model.Compilation.GetSpecialType(SpecialType.System_String), xmlTypeInfo)))
            {
                return false;
            }
        }
        foreach (var property in properties)
        {
            if (GetIgnoreCondition(coreAssembly, property) is not null &&
                !CanEmitMemberCondition(coreAssembly, module, binding, model, property, preserveInitOnly: contextPreserveInitOnly)) return false;
            if (GetCreationHandling(coreAssembly, property) is not null &&
                !CanEmitMemberCondition(coreAssembly, module, binding, model, property, creation: true, preserveInitOnly: contextPreserveInitOnly)) return false;
        }
        if (!IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported)
            foreach (string name in new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" })
            {
                var contract = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.IXmlOn" + name);
                if (contract is not null && model.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, contract)) &&
                    !CanEmitType(binding, contract)) return false;
            }
        return true;
    }

    private static bool CanEmitMemberCondition(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, IPropertySymbol property, bool creation = false, bool preserveInitOnly = false)
    {
        var compilation = binding.Model.Compilation;
        var core = CoreAssemblyCache.Get(coreAssembly);
        var member = core.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
        var condition = core.GetType("CoreXml.Serialization.XmlIgnoreCondition");
        var kind = core.GetType("CoreXml.Serialization.Metadata.XmlMemberKind");
        var policy = creation ? core.GetType("CoreXml.Serialization.XmlObjectCreationHandling") : null;
        var nullable = compilation.GetSpecialType(SpecialType.System_Nullable_T);
        var type = core.GetUniqueReferencedFrameworkType("System.Type");
        var func2 = core.GetUniqueReferencedFrameworkType("System.Func`2");
        var func3 = core.GetUniqueReferencedFrameworkType("System.Func`3");
        var action2 = core.GetUniqueReferencedFrameworkType("System.Action`2");
        if (member is null || condition?.TypeKind != TypeKind.Enum || kind?.TypeKind != TypeKind.Enum ||
            type is null || func2 is null || func3 is null || action2 is null) return false;

        bool baseValid = BindingCache.Get(binding).GetOrAddCoreCheck(
            coreAssembly,
            creation ? "MemberConditionBase:creation" : "MemberConditionBase:ignore",
            () =>
            {
                if (!IsFrameworkType(module, type, "System.Type") || !IsFrameworkType(module, func2, "System.Func`2") ||
                    !IsFrameworkType(module, func3, "System.Func`3") || !IsFrameworkType(module, action2, "System.Action`2") ||
                    !IsFrameworkType(module, nullable, "System.Nullable`1") || !CanEmitType(binding, condition) ||
                    !CanEmitType(binding, nullable.Construct(condition))) return false;
                if (creation && (policy is null || !CanEmitType(binding, policy))) return false;
                for (int i = 0; i < (creation ? 2 : 6); i++)
                {
                    var literal = SyntaxFactory.ParseExpression(creation ? CreationLiteral(i) : ConditionLiteral(i));
                    var field = binding.Model.GetSpeculativeSymbolInfo(binding.Position, literal, SpeculativeBindingOption.BindAsExpression).Symbol as IFieldSymbol;
                    if (field is not { IsStatic: true, IsConst: true, DeclaredAccessibility: Accessibility.Public, HasConstantValue: true } ||
                        !SymbolEqualityComparer.Default.Equals(field.ContainingType, creation ? policy : condition) ||
                        !SymbolEqualityComparer.Default.Equals(field.Type, creation ? policy : condition) || field.ConstantValue is not int value || value != i) return false;
                }
                return true;
            });
        if (!baseValid) return false;
        var obj = compilation.GetSpecialType(SpecialType.System_Object);
        var text = compilation.GetSpecialType(SpecialType.System_String);
        var boolean = compilation.GetSpecialType(SpecialType.System_Boolean);
        ITypeSymbol[] expected = [text, type, func2.Construct(obj, obj), action2.Construct(obj, obj), kind, text, boolean,
            compilation.GetSpecialType(SpecialType.System_Int32), func3.Construct(obj, obj, boolean), boolean, boolean, nullable.Construct(condition)];
        if (creation) expected = expected.Concat(new ITypeSymbol[] { policy! }).ToArray();
        var constructors = member.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public &&
            c.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional) &&
            expected.SequenceEqual(c.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default)).Take(2).ToArray();
        if (constructors.Length != 1) return false;
        var format = SymbolDisplayFormat.FullyQualifiedFormat;
        var castFormat = format.WithMiscellaneousOptions(format.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        var declaring = FormatTypeNoTupleNames(property.ContainingType);
        var access = "((" + declaring + ")o)." + Escape(property.Name);
        var setAccess = property.ContainingType.IsValueType
            ? StructReceiver(property.ContainingType, "o") + "." + Escape(property.Name)
            : access;
        var constructor = ScalarConstructor(coreAssembly, module, model, out _, preserveInitOnly);
        string getter = NeedsUnsafeGetter(property) ? "static o => null" : "static o => " + access;
        string setter = GetCreationHandling(coreAssembly, property) != 1 && !ConstructorBound(constructor, property) &&
            property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }
            ? "static (o,v) => " + setAccess + " = (" + FormatTypeNoTupleNames(property.Type, includeNullable: true) + ")v!" : "null";
        var call = SyntaxFactory.ParseExpression("new global::CoreXml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
            FormatTypeNoTupleNames(property.Type) + "), " + getter + ", " + setter +
            ", global::CoreXml.Serialization.Metadata.XmlMemberKind." + GetKind(coreAssembly, property) +
            ", \"\", false, 0, null, false, false, " + (GetIgnoreCondition(coreAssembly, property) is { } ignore ? ConditionLiteral(ignore) : "null") +
            (creation ? ", " + CreationLiteral(GetCreationHandling(coreAssembly, property)!.Value) : "") + ")");
        return SymbolEqualityComparer.Default.Equals(constructors[0],
            binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol);
    }

    private static bool CanEmitFormattingSettings(IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding, AttributeData[] settings)
    {
        foreach (var argument in settings.SelectMany(attribute => attribute.NamedArguments))
        {
            var specialType = argument.Key switch
            {
                "IndentCharacter" => SpecialType.System_Char,
                "IndentSize" => SpecialType.System_Int32,
                "NewLine" => SpecialType.System_String,
                _ => SpecialType.None
            };
            if (specialType == SpecialType.None) continue;
            var expected = binding.Model.Compilation.GetSpecialType(specialType);
            foreach (string name in new[] { GenerationOptions, "CoreXml.XmlSerializerOptions" })
            {
                var owner = coreAssembly.GetTypeByMetadataName(name);
                if (owner is not { DeclaredAccessibility: Accessibility.Public } || !CanEmitType(binding, owner)) return false;
                var members = owner.GetMembers(argument.Key);
                if (members.Length != 1 || members[0] is not IPropertySymbol
                    { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false,
                      ReturnsByRef: false, ReturnsByRefReadonly: false, Parameters.Length: 0,
                      GetMethod: { DeclaredAccessibility: Accessibility.Public, IsStatic: false, Parameters.Length: 0 } getter,
                      SetMethod: { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsInitOnly: false,
                          ReturnsVoid: true, Parameters.Length: 1 } setter } property ||
                    !SymbolEqualityComparer.Default.Equals(property.ContainingType, owner) ||
                    !SymbolEqualityComparer.Default.Equals(property.Type, expected) ||
                    !SymbolEqualityComparer.Default.Equals(getter.ContainingType, owner) ||
                    !SymbolEqualityComparer.Default.Equals(getter.ReturnType, expected) ||
                    !SymbolEqualityComparer.Default.Equals(setter.ContainingType, owner) ||
                    setter.Parameters[0].RefKind != RefKind.None ||
                    !SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, expected)) return false;
                var access = SyntaxFactory.ParseExpression("default(global::" + name + ")!." + argument.Key);
                if (!SymbolEqualityComparer.Default.Equals(property, binding.Model.GetSpeculativeSymbolInfo(
                    binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
            }
        }
        return true;
    }

    private static bool CanEmitEditionSettings(IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding, AttributeData[] settings, CancellationToken cancellationToken)
    {
        // Syntax also records explicit requests against an older Core without this property.
        if (!settings.Any(attribute => attribute.NamedArguments.Any(argument => string.Equals(argument.Key, "XmlEdition", StringComparison.Ordinal)) ||
            attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is AttributeSyntax syntax &&
            syntax.ArgumentList?.Arguments.Any(argument => string.Equals(argument.NameEquals?.Name.Identifier.ValueText, "XmlEdition", StringComparison.Ordinal)) == true))
            return true;
        return CanBindEditionContract(coreAssembly, binding);
    }

    private static readonly string[] s_editionFieldNames = ["Fourth", "Fifth"];
    private static readonly string[] s_editionOwnerNames = [GenerationOptions, "CoreXml.XmlSerializerOptions"];

    private static bool CanBindEditionContract(IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding) =>
        BindingCache.Get(binding).GetOrAddCoreCheck(coreAssembly, "CanBindEditionContract", () =>
        {
            var core = CoreAssemblyCache.Get(coreAssembly);
            var edition = core.GetType("CoreXml.Xml10Edition");
            if (edition is not { TypeKind: TypeKind.Enum, DeclaredAccessibility: Accessibility.Public,
                    EnumUnderlyingType.SpecialType: SpecialType.System_Int32 } ||
                !SymbolEqualityComparer.Default.Equals(edition.ContainingAssembly, coreAssembly) ||
                IsErrorObsolete(edition) || !CanEmitType(binding, edition)) return false;
            foreach (string name in s_editionFieldNames)
            {
                var fields = edition.GetMembers(name);
                if (fields.Length != 1 || fields[0] is not IFieldSymbol
                    { DeclaredAccessibility: Accessibility.Public, IsStatic: true, IsConst: true, HasConstantValue: true } field ||
                    !SymbolEqualityComparer.Default.Equals(field.ContainingType, edition) ||
                    !SymbolEqualityComparer.Default.Equals(field.Type, edition) ||
                    field.ConstantValue is not int value || value != (string.Equals(name, "Fourth", StringComparison.Ordinal) ? 4 : 5) ||
                    IsErrorObsolete(field)) return false;
                var access = SyntaxFactory.ParseExpression("global::CoreXml.Xml10Edition." + name);
                if (!SymbolEqualityComparer.Default.Equals(field, binding.Model.GetSpeculativeSymbolInfo(
                    binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
            }
            foreach (string name in s_editionOwnerNames)
            {
                var owner = core.GetType(name);
                if (owner is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } ||
                    !SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, coreAssembly) ||
                    IsErrorObsolete(owner) || !CanEmitType(binding, owner)) return false;
                var members = owner.GetMembers("XmlEdition");
                if (members.Length != 1 || members[0] is not IPropertySymbol
                    { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false,
                      ReturnsByRef: false, ReturnsByRefReadonly: false, Parameters.Length: 0,
                      GetMethod: { Name: "get_XmlEdition", MethodKind: MethodKind.PropertyGet,
                          DeclaredAccessibility: Accessibility.Public, IsStatic: false, Parameters.Length: 0,
                          ReturnsByRef: false, ReturnsByRefReadonly: false } getter,
                      SetMethod: { Name: "set_XmlEdition", MethodKind: MethodKind.PropertySet,
                          DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsInitOnly: false,
                          ReturnsVoid: true, Parameters.Length: 1 } setter } property ||
                    !SymbolEqualityComparer.Default.Equals(property.ContainingType, owner) ||
                    !SymbolEqualityComparer.Default.Equals(property.Type, edition) ||
                    !SymbolEqualityComparer.Default.Equals(getter.ContainingType, owner) ||
                    !SymbolEqualityComparer.Default.Equals(getter.ReturnType, edition) ||
                    !SymbolEqualityComparer.Default.Equals(setter.ContainingType, owner) ||
                    setter.Parameters[0].RefKind != RefKind.None ||
                    !SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, edition) ||
                    IsErrorObsolete(property) || IsErrorObsolete(getter) || IsErrorObsolete(setter)) return false;
                var access = SyntaxFactory.ParseExpression("default(global::" + name + ")!.XmlEdition");
                if (!SymbolEqualityComparer.Default.Equals(property, binding.Model.GetSpeculativeSymbolInfo(
                    binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
            }
            return true;
        });

    private static bool CanEmitDictionaryKeyPolicy(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding, int selectedPolicy) =>
        CanEmitOptionsNamingPolicy(coreAssembly, binding, "DictionaryKeyPolicy", selectedPolicy);

    private static bool CanEmitPropertyNamingPolicy(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding, int selectedPolicy) =>
        CanEmitOptionsNamingPolicy(coreAssembly, binding, "PropertyNamingPolicy", selectedPolicy);

    private static bool CanEmitOptionsNamingPolicy(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding, string optionPropertyName, int selectedPolicy)
    {
        var policy = coreAssembly.GetTypeByMetadataName("CoreXml.XmlNamingPolicy");
        var options = coreAssembly.GetTypeByMetadataName("CoreXml.XmlSerializerOptions");
        var known = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.XmlKnownNamingPolicy");
        var keyProperties = options?.GetMembers(optionPropertyName).OfType<IPropertySymbol>().Take(2).ToArray() ?? [];
        var keyPolicy = keyProperties.Length == 1 ? keyProperties[0] : null;
        if (known is not { TypeKind: TypeKind.Enum } || !CanEmitType(binding, known) || policy is not { TypeKind: TypeKind.Class, IsAbstract: true } || options is null || keyPolicy is null ||
            keyPolicy.IsStatic || keyPolicy.SetMethod is not { DeclaredAccessibility: Accessibility.Public } setter ||
            setter.Parameters.Length != 1 || !SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, policy) ||
            !SymbolEqualityComparer.Default.Equals(keyPolicy.Type, policy) || !CanEmitType(binding, policy) || !CanEmitType(binding, options)) return false;
        var optionsProperty = binding.Model.GetSpeculativeSymbolInfo(binding.Position,
            SyntaxFactory.ParseExpression("default(global::CoreXml.XmlSerializerOptions)!." + optionPropertyName),
            SpeculativeBindingOption.BindAsExpression).Symbol as IPropertySymbol;
        if (!SymbolEqualityComparer.Default.Equals(optionsProperty, keyPolicy) || !SymbolEqualityComparer.Default.Equals(setter.ContainingType, options)) return false;
        string[] enumNames = ["Unspecified", "CamelCase", "SnakeCaseLower", "SnakeCaseUpper", "KebabCaseLower", "KebabCaseUpper", "PascalCase"];
        int checkCount = selectedPolicy == 6 ? 7 : 6;
        for (int i = 0; i < checkCount; i++)
        {
            var field = known.GetMembers(enumNames[i]).OfType<IFieldSymbol>().Take(2).ToArray();
            if (field.Length != 1 || field[0].DeclaredAccessibility != Accessibility.Public || !field[0].HasConstantValue ||
                field[0].ConstantValue is not int value || value != i) return false;
        }
        string name = enumNames[selectedPolicy];
        var properties = policy.GetMembers(name).OfType<IPropertySymbol>().Take(2).ToArray();
        var property = properties.Length == 1 ? properties[0] : null;
        if (property is not { IsStatic: true, DeclaredAccessibility: Accessibility.Public, GetMethod.DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 } ||
            !SymbolEqualityComparer.Default.Equals(property.Type, policy) || !CanEmitType(binding, property.Type)) return false;
        var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position,
            SyntaxFactory.ParseExpression("global::CoreXml.XmlNamingPolicy." + name),
            SpeculativeBindingOption.BindAsExpression).Symbol;
        return SymbolEqualityComparer.Default.Equals(actual, property);
    }

    // The genuine owned edition contract proves current Fifth Edition metadata admission.
    // Intermediate Core assemblies predate XmlEdition and retain the earlier capability marker.
    private static bool SupportsFifthEditionNames(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding) =>
        BindingCache.Get(binding).GetOrAddCoreCheck(coreAssembly, "SupportsFifthEditionNames", () =>
            CanBindEditionContract(coreAssembly, binding) || SupportsLegacyFifthEditionNames(coreAssembly, binding));

    private static bool SupportsLegacyFifthEditionNames(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding)
    {
        const string name = "CoreXml.XmlSerializerOptions";
        var owner = CoreAssemblyCache.Get(coreAssembly).GetType(name);
        if (owner is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } ||
            !CanEmitCoreType(coreAssembly, binding, name) || IsErrorObsolete(owner)) return false;
        var members = owner.GetMembers("UseNativeReader");
        var boolean = binding.Model.Compilation.GetSpecialType(SpecialType.System_Boolean);
        if (members.Length != 1 || members[0] is not IPropertySymbol
            { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false,
              ReturnsByRef: false, ReturnsByRefReadonly: false, Parameters.Length: 0,
              GetMethod: { DeclaredAccessibility: Accessibility.Public, IsStatic: false, Parameters.Length: 0 } getter,
              SetMethod: { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsInitOnly: false,
                  ReturnsVoid: true, Parameters.Length: 1 } setter } property ||
            !SymbolEqualityComparer.Default.Equals(property.ContainingType, owner) ||
            !SymbolEqualityComparer.Default.Equals(property.Type, boolean) ||
            !SymbolEqualityComparer.Default.Equals(getter.ContainingType, owner) ||
            !SymbolEqualityComparer.Default.Equals(getter.ReturnType, boolean) ||
            !SymbolEqualityComparer.Default.Equals(setter.ContainingType, owner) ||
            setter.Parameters[0].RefKind != RefKind.None ||
            !SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, boolean) ||
            IsErrorObsolete(property) || IsErrorObsolete(getter) || IsErrorObsolete(setter)) return false;
        var access = SyntaxFactory.ParseExpression("default(global::" + name + ")!.UseNativeReader");
        return SymbolEqualityComparer.Default.Equals(property, binding.Model.GetSpeculativeSymbolInfo(
            binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol);
    }

    private static bool CanEmitCoreType(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding, string metadataName) =>
        CoreAssemblyCache.Get(coreAssembly).GetType(metadataName) is { } expected && CanEmitType(binding, expected);

    private static bool CanEmitType((SemanticModel Model, int Position) binding, ITypeSymbol expected) =>
        BindingCache.Get(binding).GetOrAddCanEmitType(expected, exp =>
        {
            var spelling = SyntaxFactory.ParseTypeName(FormatTypeNoTupleNames(exp));
            var actual = binding.Model.GetSpeculativeTypeInfo(binding.Position, spelling, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
            return actual is not null && actual.TypeKind != TypeKind.Error && SymbolEqualityComparer.Default.Equals(exp, actual);
        });

    private static readonly string[] s_allowedSingleArgCollections =
    [
        "System.Collections.Frozen.FrozenSet`1",
        "System.Collections.ObjectModel.ReadOnlyCollection`1",
        "System.Collections.Immutable.ImmutableSortedSet`1",
        "System.Collections.Immutable.ImmutableArray`1",
        "System.Collections.Immutable.ImmutableQueue`1",
        "System.Collections.Immutable.ImmutableStack`1",
        "System.Collections.Immutable.ImmutableHashSet`1",
        "System.Collections.Immutable.ImmutableList`1",
        "System.Collections.ObjectModel.ObservableCollection`1",
        "System.Collections.ObjectModel.Collection`1",
        "System.Collections.Generic.LinkedList`1",
        "System.Collections.Concurrent.ConcurrentStack`1",
        "System.Collections.Concurrent.ConcurrentQueue`1",
        "System.Collections.Generic.Stack`1",
        "System.Collections.Generic.Queue`1",
        "System.Collections.Generic.List`1",
        "System.Collections.Generic.IList`1",
        "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IEnumerable`1",
        "System.Collections.Generic.IReadOnlyList`1",
        "System.Collections.Generic.IReadOnlyCollection`1",
    ];

    private static bool TryCollection(IModuleSymbol module, ITypeSymbol type, out ITypeSymbol? item, out bool unsupported)
    {
        item = null; unsupported = false;
        if (type is not INamedTypeSymbol named) return false;
        if (!named.IsGenericType)
        {
            unsupported = named.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable || i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            return false;
        }
        named = CollectionType(module, named);
        if (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Immutable.ImmutableDictionary`2") ||
            IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2") ||
            IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Frozen.FrozenDictionary`2"))
        {
            if (named.TypeArguments.Length != 2 || !IsSupportedDictionaryKeyType(module, named.TypeArguments[0]))
            { unsupported = true; return false; }
            item = named.TypeArguments[1]; return true;
        }
        var definitions = named.AllInterfaces.Append(named).Where(i => i.IsGenericType).ToArray();
        var dictionary = definitions.FirstOrDefault(i => IsFrameworkType(module, i.OriginalDefinition, "System.Collections.Generic.IDictionary`2"))
            ?? (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlyDictionary`2") ? named : null);
        if (dictionary is not null && dictionary.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T))
        {
            if (!IsSupportedDictionaryKeyType(module, dictionary.TypeArguments[0]) ||
                !SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, dictionary.OriginalDefinition) &&
                !IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.Dictionary`2") &&
                !IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.SortedDictionary`2") &&
                !IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.SortedList`2") &&
                !IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Concurrent.ConcurrentDictionary`2")) { unsupported = true; return false; }
            item = dictionary.TypeArguments[1]; return true;
        }
        if (named.TypeArguments.Length == 1 &&
            (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.HashSet`1") ||
             IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.SortedSet`1") ||
             IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.ISet`1") ||
             IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlySet`1")))
        { item = named.TypeArguments[0]; return true; }
        if (named.TypeArguments.Length == 1)
        {
            var modCache = ModuleTypeCache.Get(module);
            for (int i = 0; i < s_allowedSingleArgCollections.Length; i++)
            {
                if (modCache.IsFrameworkType(named.OriginalDefinition, s_allowedSingleArgCollections[i]))
                { item = named.TypeArguments[0]; return true; }
            }
        }
        var any = definitions.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        unsupported = any || named.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
        return false;
    }

    private static bool TryAsyncEnumerable(IModuleSymbol module, ITypeSymbol type, out ITypeSymbol? item)
    {
        item = null;
        if (type is not INamedTypeSymbol named) return false;
        if (named.IsGenericType && named.TypeArguments.Length == 1 &&
            IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IAsyncEnumerable`1"))
        {
            item = named.TypeArguments[0];
            return true;
        }
        if (named.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return false;
        var asyncIface = named.AllInterfaces.FirstOrDefault(i => i.IsGenericType && i.TypeArguments.Length == 1 &&
            IsFrameworkType(module, i.OriginalDefinition, "System.Collections.Generic.IAsyncEnumerable`1"));
        if (asyncIface is not null)
        {
            item = asyncIface.TypeArguments[0];
            return true;
        }
        return false;
    }

    private static INamedTypeSymbol CollectionType(IModuleSymbol module, INamedTypeSymbol type)
    {
        var modCache = ModuleTypeCache.Get(module);
        string? concreteName = modCache.IsFrameworkType(type.OriginalDefinition, "System.Collections.Immutable.IImmutableList`1") ? "System.Collections.Immutable.ImmutableList`1" :
            modCache.IsFrameworkType(type.OriginalDefinition, "System.Collections.Immutable.IImmutableQueue`1") ? "System.Collections.Immutable.ImmutableQueue`1" :
            modCache.IsFrameworkType(type.OriginalDefinition, "System.Collections.Immutable.IImmutableStack`1") ? "System.Collections.Immutable.ImmutableStack`1" :
            modCache.IsFrameworkType(type.OriginalDefinition, "System.Collections.Immutable.IImmutableSet`1") ? "System.Collections.Immutable.ImmutableHashSet`1" :
            modCache.IsFrameworkType(type.OriginalDefinition, "System.Collections.Immutable.IImmutableDictionary`2") ? "System.Collections.Immutable.ImmutableDictionary`2" : null;
        if (type.TypeKind == TypeKind.Interface && concreteName is not null &&
            type.ContainingAssembly.GetTypeByMetadataName(concreteName) is { TypeKind: TypeKind.Class } concrete &&
            modCache.IsFrameworkType(concrete, concreteName) &&
            concrete.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, type.OriginalDefinition)))
            return concrete.Construct(type.TypeArguments.ToArray());
        return type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            type.TypeArguments[0] is INamedTypeSymbol underlying &&
            modCache.IsFrameworkType(underlying.OriginalDefinition, "System.Collections.Immutable.ImmutableArray`1") ? underlying : type;
    }

    private static bool IsFrameworkType(IModuleSymbol module, INamedTypeSymbol type, string metadataName) =>
        ModuleTypeCache.Get(module).IsFrameworkType(type, metadataName);

    private static IEnumerable<INamedTypeSymbol> ObjectTypes(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type, SortedSet<string> collections, bool contextInferClosed = false)
    {
        ITypeSymbol unwrappedPre = UnwrapNullable(type);
        if (unwrappedPre is INamedTypeSymbol convNamed && FindDirectAttributeOrSubclass(coreAssembly, convNamed, ConverterAttr) is not null)
        {
            yield return convNamed;
            yield break;
        }
        if (IsScalar(coreAssembly, type) || IsStreamType(type)) yield break;
        if (type is IArrayTypeSymbol array) { foreach (var nested in ObjectTypes(coreAssembly, module, array.ElementType, collections, contextInferClosed)) yield return nested; yield break; }
        if (TryCollection(module, type, out var item, out _))
        {
            var collectionType = CollectionType(module, (INamedTypeSymbol)type);
            string dictKeyFqn = collectionType.TypeArguments.Length == 2
                ? (collectionType.TypeArguments[0].SpecialType == SpecialType.System_String
                    ? "string"
                    : collectionType.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                : "string";
            var concrete = collectionType.TypeArguments.Length == 2
                ? IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentDictionary`2")
                    ? $"global::System.Collections.Concurrent.ConcurrentDictionary<{dictKeyFqn}, "
                    : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedList`2")
                    ? $"global::System.Collections.Generic.SortedList<{dictKeyFqn}, "
                    : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedDictionary`2") ||
                        IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2")
                    ? $"global::System.Collections.Generic.SortedDictionary<{dictKeyFqn}, " : $"global::System.Collections.Generic.Dictionary<{dictKeyFqn}, "
                : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.ObjectModel.Collection`1")
                    ? "global::System.Collections.ObjectModel.Collection<"
                : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.HashSet`1") || IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.ISet`1") || IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.IReadOnlySet`1")
                    ? "global::System.Collections.Generic.HashSet<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedSet`1") ? "global::System.Collections.Generic.SortedSet<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.LinkedList`1") ? "global::System.Collections.Generic.LinkedList<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.Queue`1") ? "global::System.Collections.Generic.Queue<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.Stack`1") ? "global::System.Collections.Generic.Stack<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentQueue`1") ? "global::System.Collections.Concurrent.ConcurrentQueue<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentStack`1") ? "global::System.Collections.Concurrent.ConcurrentStack<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.ObjectModel.ObservableCollection`1") ? "global::System.Collections.ObjectModel.ObservableCollection<" : "global::System.Collections.Generic.List<";
            string itemFqn = FormatTypeNoTupleNames(item!);
            collections.Add(concrete + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedSet`1"))
                collections.Add(ImmutableSortedSetPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableArray`1"))
                collections.Add(ImmutableArrayPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableList`1"))
                collections.Add(ImmutableListPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableHashSet`1"))
                collections.Add(ImmutableHashSetPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableQueue`1"))
                collections.Add(ImmutableQueuePrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableStack`1"))
                collections.Add(ImmutableStackPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableDictionary`2") ||
                IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2") ||
                IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Frozen.FrozenDictionary`2"))
                collections.Add(FormatTypeNoTupleNames(collectionType));
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Frozen.FrozenSet`1"))
                collections.Add(FrozenSetPrefix + itemFqn + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.ObjectModel.ReadOnlyCollection`1"))
                collections.Add(ReadOnlyCollectionPrefix + itemFqn + ">");
            foreach (var nested in ObjectTypes(coreAssembly, module, item!, collections, contextInferClosed)) yield return nested;
            yield break;
        }
        if (TryAsyncEnumerable(module, type, out var asyncItem))
        {
            foreach (var nested in ObjectTypes(coreAssembly, module, asyncItem!, collections, contextInferClosed)) yield return nested;
            yield break;
        }
        ITypeSymbol unwrapped = UnwrapNullable(type);
        if (unwrapped is INamedTypeSymbol unionNamed && IsCSharpUnion(module, unionNamed))
        {
            yield return unionNamed;
            yield break;
        }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Interface } ifaceNamed &&
            IsPolymorphicCandidate(coreAssembly, module, ifaceNamed, contextInferClosed))
        {
            yield return ifaceNamed;
            yield break;
        }
        if (unwrapped is INamedTypeSymbol structNamed && structNamed.TypeKind == TypeKind.Struct)
        {
            structNamed = NormalizeTupleNamedType(structNamed);
            if (IsSupportedStructModel(coreAssembly, module, structNamed))
                yield return structNamed;
            yield break;
        }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } named) yield return NormalizeTupleNamedType(named);
    }

    private static string? ValidateXmlName(string name, string kind, string? member = null, bool useFifthEditionNames = false)
    {
        if (useFifthEditionNames ? XmlNameCharacters.IsNCName(name) : XmlNameCharacters.IsFourthEditionNCName(name))
            return null;
        string subject = member is null ? kind : $"{kind} '{member}'";
        return XmlNameCharacters.IsNCName(name)
            ? $"{subject} name '{name}' is a valid XML 1.0 Fifth Edition NCName but is not supported by the native XML backend"
            : member is null ? $"root name '{name}' is not a valid XML name" : $"{subject} has invalid XML name '{name}'";
    }

    private static string? ValidateMappings(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, bool useFifthEditionNames, int contextPropertyNamingPolicy = 0)
    {
        var expanded = new HashSet<(string Name, string Namespace, string Kind)>();
        var textCount = 0;
        var props = ReadableProperties(coreAssembly, model);
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            var pf = PropertyFactsCache.Get(p, coreAssembly);
            if (pf.Kind is null) continue;
            if (pf.MappingAttributeCount > 1) return $"property '{p.Name}' has conflicting mapping attributes";
            var kind = pf.Kind;
            if (string.Equals(kind, "Text", StringComparison.Ordinal))
            {
                textCount++;
                if (!IsScalar(coreAssembly, p.Type) && !IsStreamType(p.Type)) return $"property '{p.Name}' maps a non-scalar type as Text";
                continue;
            }
            if (string.Equals(kind, "Element", StringComparison.Ordinal) &&
                TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out GeneratedChoicePlan? propChoice, out _) &&
                propChoice is not null)
            {
                for (int bIdx = 0; bIdx < propChoice.Branches.Length; bIdx++)
                {
                    var br = propChoice.Branches[bIdx];
                    var brReason = ValidateXmlName(br.Name, "property", p.Name, useFifthEditionNames);
                    if (brReason is not null) return brReason;
                    if (string.Equals(br.NamespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                        string.Equals(br.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                        HasInvalidXmlNamespaceChars(br.NamespaceUri))
                        return $"property '{p.Name}' uses a reserved XML namespace";
                    if (!expanded.Add((br.Name, br.NamespaceUri, "Element")))
                        return $"duplicate Element mapping '{{{br.NamespaceUri}}}{br.Name}'";
                }
                continue;
            }
            var name = ResolveGeneratedPropertyName(coreAssembly, model, p, contextPropertyNamingPolicy); var ns = pf.Namespace;
            var nameReason = ValidateXmlName(name, "property", p.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            bool isInvalidPropNs = string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                HasInvalidXmlNamespaceChars(ns) ||
                (string.Equals(kind, "Element", StringComparison.Ordinal) && string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal));
            if ((string.Equals(kind, "Attribute", StringComparison.Ordinal) && string.Equals(name, "xmlns", StringComparison.Ordinal)) || isInvalidPropNs || (string.Equals(kind, "Attribute", StringComparison.Ordinal) && string.Equals(name, "nil", StringComparison.Ordinal) && string.Equals(ns, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal))) return $"property '{p.Name}' uses a reserved XML name or namespace";
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !IsScalar(coreAssembly, p.Type)) return $"property '{p.Name}' maps a non-scalar type as {kind}";
            if (!expanded.Add((name, ns, kind))) return $"duplicate {kind} mapping '{{{ns}}}{name}'";
        }
        foreach (var field in MappedFields(coreAssembly, model))
        {
            if (GetFieldIgnoreCondition(coreAssembly, field, null, out _) == 1) continue;
            var name = ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: false, contextPropertyNamingPolicy); var ns = FieldNamespace(coreAssembly, field);
            var nameReason = ValidateXmlName(name, "field", field.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if (string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                HasInvalidXmlNamespaceChars(ns)) return $"field '{field.Name}' uses a reserved XML namespace";
            if (!expanded.Add((name, ns, "Element"))) return $"duplicate Element mapping '{{{ns}}}{name}'";
            if (textCount > 0) return "text and element mappings cannot be combined";
        }
        foreach (var field in IncludedFields(coreAssembly, model))
        {
            if (GetFieldIgnoreCondition(coreAssembly, field, null, out _) == 1) continue;
            if (TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out GeneratedChoicePlan? fieldChoice, out _) &&
                fieldChoice is not null)
            {
                for (int bIdx = 0; bIdx < fieldChoice.Branches.Length; bIdx++)
                {
                    var br = fieldChoice.Branches[bIdx];
                    var brReason = ValidateXmlName(br.Name, "field", field.Name, useFifthEditionNames);
                    if (brReason is not null) return brReason;
                    if (string.Equals(br.NamespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                        string.Equals(br.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                        HasInvalidXmlNamespaceChars(br.NamespaceUri))
                        return $"field '{field.Name}' uses a reserved XML namespace";
                    if (!expanded.Add((br.Name, br.NamespaceUri, "Element")))
                        return $"duplicate Element mapping '{{{br.NamespaceUri}}}{br.Name}'";
                }
                if (textCount > 0) return "text and element mappings cannot be combined";
                continue;
            }
            var name = ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: true, contextPropertyNamingPolicy); var ns = IncludedFieldNamespace(coreAssembly, field);
            var nameReason = ValidateXmlName(name, "field", field.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if (string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                string.Equals(ns, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                HasInvalidXmlNamespaceChars(ns)) return $"field '{field.Name}' uses a reserved XML namespace";
            if (!expanded.Add((name, ns, "Element"))) return $"duplicate Element mapping '{{{ns}}}{name}'";
            if (textCount > 0) return "text and element mappings cannot be combined";
        }
        if (textCount > 1) return "only one text-mapped property is supported";
        if (textCount > 0 && props.Any(p => string.Equals(PropertyFactsCache.Get(p, coreAssembly).Kind, "Element", StringComparison.Ordinal))) return "text and element mappings cannot be combined";
        return null;
    }

    private static bool HasInvalidXmlNamespaceChars(string ns)
    {
        for (int i = 0; i < ns.Length; i++)
        {
            char c = ns[i];
            if ((c < 0x20 && c is not ('\t' or '\n' or '\r')) || c is '\uFFFE' or '\uFFFF')
                return true;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= ns.Length || !char.IsLowSurrogate(ns[i + 1]))
                    return true;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsStreamType(ITypeSymbol type) =>
        type is INamedTypeSymbol
        {
            Name: "Stream",
            Arity: 0,
            ContainingType: null,
            ContainingNamespace: { Name: "IO", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }
        };

    private static bool IsScalar(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1, IsSZArray: true }) return true;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable) type = nullable.TypeArguments[0];
        if (type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal) return true;
        if (type is not INamedTypeSymbol named) return false;
        var core = CoreAssemblyCache.Get(coreAssembly);
        if (named.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            named.OriginalDefinition.MetadataName is "Memory`1" or "ReadOnlyMemory`1")
        {
            return core.IsByteMemoryDefinition(named.OriginalDefinition);
        }
        return core.IsNamedScalar(named);
    }
}
