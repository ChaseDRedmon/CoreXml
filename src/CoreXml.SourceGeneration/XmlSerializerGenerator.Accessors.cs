using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string IncludeMemberAttributeName = "CoreXml.Serialization.XmlIncludeMemberAttribute";
    private const string UnsafeAccessorAttributeMetadataName = "System.Runtime.CompilerServices.UnsafeAccessorAttribute";
    private const string UnsafeAccessorKindMetadataName = "System.Runtime.CompilerServices.UnsafeAccessorKind";
    private const string UnsafeAccessorAttributeRef = "global::System.Runtime.CompilerServices.UnsafeAccessorAttribute";
    private const string UnsafeAccessorKindRef = "global::System.Runtime.CompilerServices.UnsafeAccessorKind";

    private static bool ContextPreservesInitOnlyDefaults(AttributeData[] settings) =>
        settings.SelectMany(s => s.NamedArguments)
            .Any(a => string.Equals(a.Key, "PreserveInitOnlyPropertyDefaults", StringComparison.Ordinal) && a.Value.Value is true);

    private static bool IsExplicitlyIncludedProperty(IAssemblySymbol coreAssembly, IPropertySymbol property)
    {
        INamedTypeSymbol? contract = CoreAssemblyCache.Get(coreAssembly).GetType(IncludeMemberAttributeName);
        if (contract is null)
            return false;
        for (IPropertySymbol? cur = property; cur is not null; cur = cur.OverriddenProperty)
        {
            var attrs = cur.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, contract))
                    return true;
            }
        }
        return false;
    }

    private static bool IsExplicitlyIncludedField(IAssemblySymbol coreAssembly, IFieldSymbol field)
    {
        INamedTypeSymbol? contract = CoreAssemblyCache.Get(coreAssembly).GetType(IncludeMemberAttributeName);
        if (contract is null)
            return false;
        var attrs = field.GetAttributes();
        for (int i = 0; i < attrs.Length; i++)
        {
            if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, contract))
                return true;
        }
        return false;
    }

    private static IPropertySymbol[] ReadableProperties(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ReadableProperties;

    private static IFieldSymbol[] IncludedFields(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).IncludedFields;

    private static IFieldSymbol[] AllMappedFields(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.IncludedFields.Length == 0)
            return facts.MappedFields;
        if (facts.MappedFields.Length == 0)
            return facts.IncludedFields;
        var combined = new IFieldSymbol[facts.MappedFields.Length + facts.IncludedFields.Length];
        Array.Copy(facts.MappedFields, combined, facts.MappedFields.Length);
        Array.Copy(facts.IncludedFields, 0, combined, facts.MappedFields.Length, facts.IncludedFields.Length);
        return combined;
    }

    private static bool HasIncludedMembers(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasIncludedMembers;

    private static bool HasReadableGetter(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        property.GetMethod is not null &&
        (property.GetMethod.DeclaredAccessibility == Accessibility.Public || IsExplicitlyIncludedProperty(coreAssembly, property));

    private static bool HasWritableSetter(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        property.SetMethod is not null &&
        (property.SetMethod.DeclaredAccessibility == Accessibility.Public || IsExplicitlyIncludedProperty(coreAssembly, property));

    private static bool IsOutParameter(IParameterSymbol p) => p.RefKind == RefKind.Out;

    private static bool IsByRefParameter(IParameterSymbol p) => p.RefKind != RefKind.None;

    private static IParameterSymbol[] GetInputParameters(IMethodSymbol ctor) =>
        ctor.Parameters.Where(p => !IsOutParameter(p)).ToArray();

    private static IMethodSymbol? GetDirectZeroOrOutConstructor(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        var marked = model.InstanceConstructors.Where(c => Find(coreAssembly, c, Constructor) is not null).Take(2).ToArray();
        if (marked.Length > 1)
            return null;
        if (marked is [var selected])
        {
            if (selected.IsVararg || IsErrorObsolete(selected))
                return null;
            return selected.Parameters.All(IsOutParameter) ? selected : null;
        }

        if (model.TypeKind == TypeKind.Struct)
        {
            var explicitZero = model.InstanceConstructors.FirstOrDefault(c =>
                !c.IsImplicitlyDeclared && c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsErrorObsolete(c));
            if (explicitZero is not null)
                return explicitZero;

            var explicitPublicCtors = model.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared && c.DeclaredAccessibility == Accessibility.Public).Take(2).ToArray();
            if (explicitPublicCtors.Length == 1 && !explicitPublicCtors[0].IsVararg && !IsErrorObsolete(explicitPublicCtors[0]) &&
                explicitPublicCtors[0].Parameters.Length > 0 && explicitPublicCtors[0].Parameters.All(IsOutParameter))
            {
                return explicitPublicCtors[0];
            }

            if (HasNonPublicParameterlessStructCtor(model))
                return null;

            return model.InstanceConstructors.FirstOrDefault(c =>
                c.IsImplicitlyDeclared && c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
        }

        var zero = model.InstanceConstructors.FirstOrDefault(c =>
            c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsErrorObsolete(c));
        if (zero is not null)
            return zero;

        var publicCtors = model.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).Take(2).ToArray();
        if (publicCtors.Length == 1 && !publicCtors[0].IsVararg && !IsErrorObsolete(publicCtors[0]) &&
            publicCtors[0].Parameters.Length > 0 && publicCtors[0].Parameters.All(IsOutParameter))
        {
            return publicCtors[0];
        }
        return null;
    }

    private static bool HasCSharpRequiredMembers(INamedTypeSymbol model) =>
        AllProperties(model).Any(p => p.IsRequired) || AllFields(model).Any(f => f.IsRequired);

    private static bool SetsRequiredMembers(IMethodSymbol ctor) =>
        ctor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal));

    private static bool NeedsUnsafeConstructorAccessor(INamedTypeSymbol model, IMethodSymbol ctor, bool preserveInitOnly)
    {
        if (model.TypeKind == TypeKind.Struct && ctor.IsImplicitlyDeclared)
            return false;
        return ctor.DeclaredAccessibility != Accessibility.Public ||
            (preserveInitOnly && HasCSharpRequiredMembers(model) && !SetsRequiredMembers(ctor));
    }

    private static bool NeedsUnsafeGetter(IPropertySymbol property) =>
        property.GetMethod is not null && property.GetMethod.DeclaredAccessibility != Accessibility.Public;

    private static bool NeedsUnsafeSetterForPropertySlot(IPropertySymbol property, bool preserveInitOnly, bool isConstructorBound)
    {
        if (isConstructorBound || property.SetMethod is null)
            return false;
        if (property.SetMethod.DeclaredAccessibility != Accessibility.Public)
            return true;
        return preserveInitOnly && property.SetMethod.IsInitOnly;
    }

    private static bool NeedsUnsafeInitializerSetter(IPropertySymbol property) =>
        property.SetMethod is not null && property.SetMethod.DeclaredAccessibility != Accessibility.Public;

    private static bool NeedsUnsafeField(IFieldSymbol field) =>
        field.DeclaredAccessibility != Accessibility.Public || field.IsReadOnly;

    private static string IncludedFieldName(IAssemblySymbol coreAssembly, IFieldSymbol field)
    {
        AttributeData? element = Find(coreAssembly, field, Element);
        if (element is { ConstructorArguments.Length: > 0 } && element.ConstructorArguments[0].Value is string name && name.Length > 0)
            return name;
        return field.Name;
    }

    private static bool GetFieldArrayItem(IAssemblySymbol coreAssembly, IFieldSymbol field, out string? elementName, out string? namespaceUri)
    {
        elementName = null;
        namespaceUri = null;
        AttributeData? attr = Find(coreAssembly, field, "CoreXml.Serialization.XmlArrayItemAttribute");
        if (attr is null)
            return false;
        if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string ctorName)
            elementName = ctorName;
        foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "ElementName", StringComparison.Ordinal) && named.Value.Value is string en)
                elementName = en;
            else if (string.Equals(named.Key, "Namespace", StringComparison.Ordinal) && named.Value.Value is string ns)
                namespaceUri = ns;
        }
        return true;
    }

    private static string IncludedFieldNamespace(IAssemblySymbol coreAssembly, IFieldSymbol field)
    {
        AttributeData? element = Find(coreAssembly, field, Element);
        if (element is not null &&
            element.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Namespace", StringComparison.Ordinal)).Value.Value is string elemNs &&
            elemNs.Length > 0)
            return elemNs;
        if (TryGetFieldArrayInfo(coreAssembly, field, out _, out string? arrNs, out _, out _) && arrNs is { Length: > 0 })
            return arrNs;
        return "";
    }

    private static string? ValidateIncludedFields(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool contextInferClosed,
        HashSet<INamedTypeSymbol>? closedGenericAllowed,
        bool preserveInitOnly,
        int contextPropertyNamingPolicy = 0,
        INamedTypeSymbol? contextType = null)
    {
        var includedFields = IncludedFields(coreAssembly, model);
        if (includedFields.Length == 0)
            return null;
        foreach (var field in includedFields)
        {
            if (field.IsStatic || field.IsConst || field.IsVolatile || field.IsRequired ||
                field.IsImplicitlyDeclared || field.AssociatedSymbol is not null ||
                field.RefKind != RefKind.None || IsErrorObsolete(field))
            {
                return $"field '{field.Name}' cannot be included with XmlIncludeMember";
            }

            bool isChoiceField = TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out GeneratedChoicePlan? _, out string? choiceFieldErr) || choiceFieldErr is not null;
            if (!isChoiceField)
            {
                var elementAttrs = field.GetAttributes().Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass,
                    CoreAssemblyCache.Get(coreAssembly).GetType(Element))).ToArray();
                if (elementAttrs.Length > 1)
                    return $"field '{field.Name}' has multiple XmlElement attributes";
                if (elementAttrs.Length == 1)
                {
                    var attr = elementAttrs[0];
                    if (attr.ConstructorArguments.Length != 1 ||
                        attr.ConstructorArguments[0] is not { Kind: TypedConstantKind.Primitive, Type.SpecialType: SpecialType.System_String, Value: string name } ||
                        name.Length == 0 || attr.NamedArguments.Length > 1 ||
                        attr.NamedArguments.Any(a => !string.Equals(a.Key, "Namespace", StringComparison.Ordinal) ||
                            a.Value is not { Kind: TypedConstantKind.Primitive, Type.SpecialType: SpecialType.System_String, Value: string }))
                    {
                        return $"field '{field.Name}' has an invalid XmlElement payload";
                    }
                }
            }

            if (!CanEmitType(binding, field.ContainingType) || !CanEmitType(binding, field.Type))
                return $"field '{field.Name}' type cannot be emitted with the expected globally bound identity";

            if (isChoiceField)
                continue;

            bool fieldTypeHasConverter = UnwrapNullable(field.Type) is INamedTypeSymbol fieldTypeNamed &&
                FindDirectAttributeOrSubclass(coreAssembly, fieldTypeNamed, ConverterAttr) is not null;
            if ((fieldTypeHasConverter || !CanEmitOpaqueElement(coreAssembly, module, binding, field.Type)) &&
                !ValidateType(coreAssembly, module, binding, field.Type, diagnostics, validated, out string? typeReason, contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
            {
                return $"field '{field.Name}': {typeReason}";
            }
        }
        return null;
    }

    private static bool ModelNeedsAnyUnsafeAccessor(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool structural,
        bool preserveInitOnly)
    {
        if (structural || IsCSharpUnion(module, model) || IsGenericValueTupleType(module, model))
            return false;

        bool isAbstractOrInterface = model.IsAbstract || model.TypeKind == TypeKind.Interface;
        if (!isAbstractOrInterface)
        {
            IMethodSymbol? parameterized = ScalarConstructor(coreAssembly, module, model, out _, preserveInitOnly);
            if (parameterized is not null)
            {
                if (NeedsUnsafeConstructorAccessor(model, parameterized, preserveInitOnly))
                    return true;
                foreach (IPropertySymbol initProp in Initializers(coreAssembly, model, parameterized, preserveInitOnly))
                {
                    if (NeedsUnsafeInitializerSetter(initProp))
                        return true;
                }
            }
            else if (GetDirectZeroOrOutConstructor(coreAssembly, model) is { } directCtor &&
                     NeedsUnsafeConstructorAccessor(model, directCtor, preserveInitOnly))
            {
                return true;
            }
        }

        IMethodSymbol? ctor = isAbstractOrInterface ? null : ScalarConstructor(coreAssembly, module, model, out _, preserveInitOnly);
        foreach (IPropertySymbol p in ReadableProperties(coreAssembly, model))
        {
            if (GetKind(coreAssembly, p) is null)
                continue;
            if (NeedsUnsafeGetter(p))
                return true;
            bool bound = ConstructorBound(ctor, p);
            if (GetCreationHandling(coreAssembly, p) != 1 && HasWritableSetter(coreAssembly, p) &&
                NeedsUnsafeSetterForPropertySlot(p, preserveInitOnly, bound))
            {
                return true;
            }
        }

        foreach (IFieldSymbol f in IncludedFields(coreAssembly, model))
        {
            if (NeedsUnsafeField(f))
                return true;
        }

        return false;
    }

    private static bool CanEmitUnsafeAccessors(IModuleSymbol module, (SemanticModel Model, int Position) binding)
    {
        INamedTypeSymbol? attr = ModuleTypeCache.Get(module).GetUniqueFrameworkType(UnsafeAccessorAttributeMetadataName);
        INamedTypeSymbol? kind = ModuleTypeCache.Get(module).GetUniqueFrameworkType(UnsafeAccessorKindMetadataName);
        return attr is not null && kind is not null && CanEmitType(binding, attr) && CanEmitType(binding, kind);
    }

    private static void CollectModelUnsafeAccessorMemberNames(
        List<string> reserved,
        int modelIndex,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool structural,
        bool preserveInitOnly)
    {
        if (structural || IsCSharpUnion(module, model) || IsGenericValueTupleType(module, model))
            return;

        bool isAbstractOrInterface = model.IsAbstract || model.TypeKind == TypeKind.Interface;
        IMethodSymbol? parameterized = isAbstractOrInterface ? null : ScalarConstructor(coreAssembly, module, model, out _, preserveInitOnly);
        if (!isAbstractOrInterface)
        {
            if (parameterized is not null)
            {
                if (NeedsUnsafeConstructorAccessor(model, parameterized, preserveInitOnly))
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Ctor"));
            }
            else if (GetDirectZeroOrOutConstructor(coreAssembly, model) is { } directCtor &&
                     NeedsUnsafeConstructorAccessor(model, directCtor, preserveInitOnly))
            {
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Ctor"));
            }
        }

        var properties = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        var initializers = parameterized is null ? [] : Initializers(coreAssembly, model, parameterized, preserveInitOnly);
        bool useUnsafeCtor = parameterized is not null && NeedsUnsafeConstructorAccessor(model, parameterized, preserveInitOnly);
        for (int pIdx = 0; pIdx < properties.Length; pIdx++)
        {
            IPropertySymbol p = properties[pIdx];
            if (NeedsUnsafeGetter(p))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Get{pIdx}"));
            bool bound = ConstructorBound(parameterized, p);
            bool isUnsafeInit = initializers.Contains(p, SymbolEqualityComparer.Default) && (useUnsafeCtor || NeedsUnsafeInitializerSetter(p));
            bool isUnsafeSlotSet = GetCreationHandling(coreAssembly, p) != 1 && HasWritableSetter(coreAssembly, p) &&
                NeedsUnsafeSetterForPropertySlot(p, preserveInitOnly, bound);
            if (isUnsafeSlotSet || isUnsafeInit)
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Set{pIdx}"));
        }

        var allFields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        for (int fIdx = 0; fIdx < allFields.Length; fIdx++)
        {
            if (IsExplicitlyIncludedField(coreAssembly, allFields[fIdx]) && NeedsUnsafeField(allFields[fIdx]))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Field{fIdx}"));
        }
        var extMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ExtensionDataMembers;
        if (extMembers.Length == 1)
            CollectExtensionDataUnsafeMemberNames(extMembers[0], modelIndex, reserved);
        var nsMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers;
        if (nsMembers.Length == 1)
            CollectNamespaceDeclarationsUnsafeMemberNames(nsMembers[0], modelIndex, reserved);
        var mixedMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers;
        if (mixedMembers.Length == 1)
            CollectMixedContentUnsafeMemberNames(mixedMembers[0], modelIndex, reserved);
        CollectChoiceIdentifierUnsafeMemberNames(coreAssembly, module, model, modelIndex, reserved);
    }

    private static void EmitModelUnsafeAccessors(
        StringBuilder b,
        int modelIndex,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool structural,
        bool preserveInitOnly)
    {
        if (structural || IsCSharpUnion(module, model) || IsGenericValueTupleType(module, model))
            return;

        bool isAbstractOrInterface = model.IsAbstract || model.TypeKind == TypeKind.Interface;
        IMethodSymbol? parameterized = isAbstractOrInterface ? null : ScalarConstructor(coreAssembly, module, model, out _, preserveInitOnly);

        if (!isAbstractOrInterface)
        {
            IMethodSymbol? targetCtor = parameterized ?? GetDirectZeroOrOutConstructor(coreAssembly, model);
            if (targetCtor is not null && NeedsUnsafeConstructorAccessor(model, targetCtor, preserveInitOnly))
            {
                EmitUnsafeConstructorDecl(b, modelIndex, model, targetCtor);
            }
        }

        var properties = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        var initializers = parameterized is null ? [] : Initializers(coreAssembly, model, parameterized, preserveInitOnly);
        bool useUnsafeCtor = parameterized is not null && NeedsUnsafeConstructorAccessor(model, parameterized, preserveInitOnly);
        for (int pIdx = 0; pIdx < properties.Length; pIdx++)
        {
            IPropertySymbol p = properties[pIdx];
            if (NeedsUnsafeGetter(p))
                EmitUnsafePropertyGetterDecl(b, modelIndex, pIdx, p);
            bool bound = ConstructorBound(parameterized, p);
            bool isUnsafeInit = initializers.Contains(p, SymbolEqualityComparer.Default) && (useUnsafeCtor || NeedsUnsafeInitializerSetter(p));
            bool isUnsafeSlotSet = GetCreationHandling(coreAssembly, p) != 1 && HasWritableSetter(coreAssembly, p) &&
                NeedsUnsafeSetterForPropertySlot(p, preserveInitOnly, bound);
            if (isUnsafeSlotSet || isUnsafeInit)
                EmitUnsafePropertySetterDecl(b, modelIndex, pIdx, p);
        }

        var allFields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        for (int fIdx = 0; fIdx < allFields.Length; fIdx++)
        {
            if (IsExplicitlyIncludedField(coreAssembly, allFields[fIdx]) && NeedsUnsafeField(allFields[fIdx]))
                EmitUnsafeFieldDecl(b, modelIndex, fIdx, allFields[fIdx]);
        }
        var extMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ExtensionDataMembers;
        if (extMembers.Length == 1)
            EmitExtensionDataUnsafeAccessors(b, modelIndex, extMembers[0]);
        var nsMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers;
        if (nsMembers.Length == 1)
            EmitNamespaceDeclarationsUnsafeAccessors(b, modelIndex, nsMembers[0]);
        var mixedMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers;
        if (mixedMembers.Length == 1)
            EmitMixedContentUnsafeAccessors(b, modelIndex, mixedMembers[0]);
    }

    private static void EmitUnsafeConstructorDecl(StringBuilder b, int modelIndex, INamedTypeSymbol model, IMethodSymbol ctor)
    {
        var typeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Ctor");
        if (!model.IsGenericType)
        {
            b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef).AppendLine(".Constructor)]");
            b.Append("private static extern ").Append(FormatTypeNoTupleNames(model))
                .Append(' ').Append(methodName).Append('(');
            AppendUnsafeCtorParameterList(b, ctor, typeFormat, genericMap: null);
            b.AppendLine(");");
        }
        else
        {
            var (tpList, openDeclaring, constraints, genericMap) = BuildGenericUnsafeSignature(model);
            b.Append("private static class ").Append(methodName).Append('<').Append(tpList).Append('>').Append(constraints).AppendLine();
            b.AppendLine("{");
            b.Append("    [").Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef).AppendLine(".Constructor)]");
            b.Append("    public static extern ").Append(openDeclaring).Append(" Invoke(");
            AppendUnsafeCtorParameterList(b, ctor.OriginalDefinition, typeFormat, genericMap);
            b.AppendLine(");");
            b.AppendLine("}");
        }
    }

    private static void AppendUnsafeCtorParameterList(
        StringBuilder b,
        IMethodSymbol ctor,
        SymbolDisplayFormat format,
        Dictionary<ITypeParameterSymbol, string>? genericMap)
    {
        for (int i = 0; i < ctor.Parameters.Length; i++)
        {
            if (i > 0) b.Append(", ");
            IParameterSymbol p = ctor.Parameters[i];
            string modifier = p.RefKind switch
            {
                RefKind.Ref => "ref ",
                RefKind.Out => "out ",
                RefKind.In or RefKind.RefReadOnlyParameter => "in ",
                _ => ""
            };
            b.Append(modifier)
                .Append(FormatTypeWithGenericMap(p.Type, format, genericMap))
                .Append(" __p").Append(i);
        }
    }

    private static void EmitUnsafePropertyGetterDecl(StringBuilder b, int modelIndex, int propIndex, IPropertySymbol property)
    {
        var typeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        INamedTypeSymbol declaring = property.ContainingType;
        string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Get{propIndex}");
        if (!declaring.IsGenericType)
        {
            b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Method, Name = ").Append(Literal(property.GetMethod!.MetadataName)).AppendLine(")]");
            string targetMod = declaring.IsValueType ? "ref " : "";
            b.Append("private static extern ").Append(FormatTypeNoTupleNames(property.Type, includeNullable: true))
                .Append(' ').Append(methodName).Append('(').Append(targetMod)
                .Append(FormatTypeNoTupleNames(declaring)).AppendLine(" __target);");
        }
        else
        {
            var (tpList, openDeclaring, constraints, genericMap) = BuildGenericUnsafeSignature(declaring);
            string targetMod = declaring.IsValueType ? "ref " : "";
            IPropertySymbol origProp = property.OriginalDefinition;
            b.Append("private static class ").Append(methodName).Append('<').Append(tpList).Append('>').Append(constraints).AppendLine();
            b.AppendLine("{");
            b.Append("    [").Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Method, Name = ").Append(Literal(property.GetMethod!.MetadataName)).AppendLine(")]");
            b.Append("    public static extern ").Append(FormatTypeWithGenericMap(origProp.Type, typeFormat, genericMap))
                .Append(" Invoke(").Append(targetMod).Append(openDeclaring).AppendLine(" __target);");
            b.AppendLine("}");
        }
    }

    private static void EmitUnsafePropertySetterDecl(StringBuilder b, int modelIndex, int propIndex, IPropertySymbol property)
    {
        var typeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        INamedTypeSymbol declaring = property.ContainingType;
        string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Set{propIndex}");
        if (!declaring.IsGenericType)
        {
            b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Method, Name = ").Append(Literal(property.SetMethod!.MetadataName)).AppendLine(")]");
            string targetMod = declaring.IsValueType ? "ref " : "";
            b.Append("private static extern void ").Append(methodName).Append('(').Append(targetMod)
                .Append(FormatTypeNoTupleNames(declaring)).Append(" __target, ")
                .Append(FormatTypeNoTupleNames(property.Type, includeNullable: true)).AppendLine(" __value);");
        }
        else
        {
            var (tpList, openDeclaring, constraints, genericMap) = BuildGenericUnsafeSignature(declaring);
            string targetMod = declaring.IsValueType ? "ref " : "";
            IPropertySymbol origProp = property.OriginalDefinition;
            b.Append("private static class ").Append(methodName).Append('<').Append(tpList).Append('>').Append(constraints).AppendLine();
            b.AppendLine("{");
            b.Append("    [").Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Method, Name = ").Append(Literal(property.SetMethod!.MetadataName)).AppendLine(")]");
            b.Append("    public static extern void Invoke(").Append(targetMod).Append(openDeclaring).Append(" __target, ")
                .Append(FormatTypeWithGenericMap(origProp.Type, typeFormat, genericMap)).AppendLine(" __value);");
            b.AppendLine("}");
        }
    }

    private static void EmitUnsafeFieldDecl(StringBuilder b, int modelIndex, int fieldIndex, IFieldSymbol field)
    {
        var typeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        INamedTypeSymbol declaring = field.ContainingType;
        string methodName = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Field{fieldIndex}");
        if (!declaring.IsGenericType)
        {
            b.Append('[').Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Field, Name = ").Append(Literal(field.Name)).AppendLine(")]");
            string targetMod = declaring.IsValueType ? "ref " : "";
            b.Append("private static extern ref ").Append(FormatTypeNoTupleNames(field.Type, includeNullable: true))
                .Append(' ').Append(methodName).Append('(').Append(targetMod)
                .Append(FormatTypeNoTupleNames(declaring)).AppendLine(" __target);");
        }
        else
        {
            var (tpList, openDeclaring, constraints, genericMap) = BuildGenericUnsafeSignature(declaring);
            string targetMod = declaring.IsValueType ? "ref " : "";
            IFieldSymbol origField = field.OriginalDefinition;
            b.Append("private static class ").Append(methodName).Append('<').Append(tpList).Append('>').Append(constraints).AppendLine();
            b.AppendLine("{");
            b.Append("    [").Append(UnsafeAccessorAttributeRef).Append('(').Append(UnsafeAccessorKindRef)
                .Append(".Field, Name = ").Append(Literal(field.Name)).AppendLine(")]");
            b.Append("    public static extern ref ").Append(FormatTypeWithGenericMap(origField.Type, typeFormat, genericMap))
                .Append(" Invoke(").Append(targetMod).Append(openDeclaring).AppendLine(" __target);");
            b.AppendLine("}");
        }
    }

    private static List<ITypeParameterSymbol> CollectAllTypeParameters(INamedTypeSymbol orig)
    {
        var chain = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? cur = orig; cur is not null; cur = cur.ContainingType)
            chain.Add(cur);
        var result = new List<ITypeParameterSymbol>();
        for (int i = chain.Count - 1; i >= 0; i--)
            result.AddRange(chain[i].TypeParameters);
        return result;
    }

    private static List<ITypeSymbol> CollectAllTypeArguments(INamedTypeSymbol closed)
    {
        var chain = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? cur = closed; cur is not null; cur = cur.ContainingType)
            chain.Add(cur);
        var result = new List<ITypeSymbol>();
        for (int i = chain.Count - 1; i >= 0; i--)
            result.AddRange(chain[i].TypeArguments);
        return result;
    }

    private static string FormatUnsafeAccessorCallTarget(int modelIndex, string kindPrefix, int memberIndex, INamedTypeSymbol declaringType)
    {
        string name = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}{kindPrefix}{memberIndex}");
        if (!declaringType.IsGenericType)
            return name;
        var allArgs = CollectAllTypeArguments(declaringType);
        if (allArgs.Count == 0)
            return name;
        return name + "<" + string.Join(", ", allArgs.Select(a => FormatTypeNoTupleNames(a))) + ">.Invoke";
    }

    private static string FormatUnsafeCtorCallName(int modelIndex, INamedTypeSymbol model)
    {
        string name = string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Ctor");
        if (!model.IsGenericType)
            return name;
        var allArgs = CollectAllTypeArguments(model);
        if (allArgs.Count == 0)
            return name;
        return name + "<" + string.Join(", ", allArgs.Select(a => FormatTypeNoTupleNames(a))) + ">.Invoke";
    }

    private static (string TpList, string OpenDeclaring, string Constraints, Dictionary<ITypeParameterSymbol, string> Map) BuildGenericUnsafeSignature(INamedTypeSymbol closedType)
    {
        INamedTypeSymbol orig = closedType.OriginalDefinition;
        var allTypeParams = CollectAllTypeParameters(orig);
        var map = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);
        var tpNames = new string[allTypeParams.Count];
        for (int i = 0; i < allTypeParams.Count; i++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"__T{i}");
            tpNames[i] = name;
            map[allTypeParams[i]] = name;
        }
        string tpList = string.Join(", ", tpNames);
        string openDeclaring = FormatNamedTypeWithGenericMap(orig, SymbolDisplayFormat.FullyQualifiedFormat, map);
        var constraintsSb = new StringBuilder();
        var constraintFmt = SymbolDisplayFormat.FullyQualifiedFormat;
        for (int i = 0; i < allTypeParams.Count; i++)
        {
            ITypeParameterSymbol tp = allTypeParams[i];
            var parts = new List<string>();
            if (tp.HasUnmanagedTypeConstraint) parts.Add("unmanaged");
            else if (tp.HasValueTypeConstraint) parts.Add("struct");
            else if (tp.HasReferenceTypeConstraint) parts.Add("class");
            else if (tp.HasNotNullConstraint) parts.Add("notnull");
            foreach (ITypeSymbol ct in tp.ConstraintTypes)
                parts.Add(FormatTypeWithGenericMap(ct, constraintFmt, map));
            if (tp.HasConstructorConstraint && !tp.HasValueTypeConstraint && !tp.HasUnmanagedTypeConstraint)
                parts.Add("new()");
            if (parts.Count > 0)
                constraintsSb.Append(" where ").Append(tpNames[i]).Append(" : ").AppendJoin(", ", parts);
        }
        return (tpList, openDeclaring, constraintsSb.ToString(), map);
    }

    private static string FormatTypeWithGenericMap(
        ITypeSymbol type,
        SymbolDisplayFormat format,
        Dictionary<ITypeParameterSymbol, string>? genericMap)
    {
        if (genericMap is null)
            return FormatTypeNoTupleNames(type, includeNullable: format.MiscellaneousOptions.HasFlag(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
        if (type is ITypeParameterSymbol tp && genericMap.TryGetValue(tp, out string? mapped))
            return type.NullableAnnotation == NullableAnnotation.Annotated && !type.IsValueType ? mapped + "?" : mapped;
        if (type is IArrayTypeSymbol arr)
        {
            string elem = FormatTypeWithGenericMap(arr.ElementType, format, genericMap);
            string brackets = arr.Rank == 1 ? "[]" : "[" + new string(',', arr.Rank - 1) + "]";
            return arr.NullableAnnotation == NullableAnnotation.Annotated ? elem + brackets + "?" : elem + brackets;
        }
        if (type is INamedTypeSymbol named && named.IsGenericType)
            return FormatNamedTypeWithGenericMap(named, format, genericMap);
        return type.ToDisplayString(format);
    }

    private static string FormatNamedTypeWithGenericMap(
        INamedTypeSymbol named,
        SymbolDisplayFormat format,
        Dictionary<ITypeParameterSymbol, string> genericMap)
    {
        string prefix = named.ContainingType is not null
            ? FormatNamedTypeWithGenericMap(named.ContainingType, SymbolDisplayFormat.FullyQualifiedFormat, genericMap) + "."
            : named.ContainingNamespace.IsGlobalNamespace
                ? "global::"
                : "global::" + named.ContainingNamespace.ToDisplayString() + ".";
        string typeArgs = named.TypeArguments.Length > 0
            ? "<" + string.Join(", ", named.TypeArguments.Select(a => FormatTypeWithGenericMap(a, format, genericMap))) + ">"
            : "";
        string suffix = named.NullableAnnotation == NullableAnnotation.Annotated && !named.IsValueType ? "?" : "";
        return prefix + Escape(named.Name) + typeArgs + suffix;
    }

    private static void EmitZeroOrOutOnlyFactoryExpression(
        StringBuilder b,
        int modelIndex,
        INamedTypeSymbol model,
        IMethodSymbol ctor,
        bool useUnsafeCtor)
    {
        if (model.TypeKind == TypeKind.Struct && ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 0)
        {
            b.Append("static () => default(").Append(FormatTypeNoTupleNames(model)).Append(')');
            return;
        }
        string outArgs = ctor.Parameters.Length == 0
            ? ""
            : string.Join(", ", ctor.Parameters.Select(p => "out " + FormatTypeNoTupleNames(p.Type, includeNullable: true) + " _"));
        if (useUnsafeCtor)
            b.Append("static () => ").Append(FormatUnsafeCtorCallName(modelIndex, model)).Append('(').Append(outArgs).Append(')');
        else
            b.Append("static () => new ").Append(FormatTypeNoTupleNames(model)).Append('(').Append(outArgs).Append(')');
    }

    private static void EmitParameterizedCreatorLambda(
        StringBuilder b,
        int modelIndex,
        INamedTypeSymbol model,
        IMethodSymbol constructor,
        IPropertySymbol[] initializers,
        IPropertySymbol[] allEmittedProperties,
        bool useUnsafeCtor)
    {
        string full = FormatTypeNoTupleNames(model);
        bool hasByRef = constructor.Parameters.Any(IsByRefParameter);
        bool hasUnsafeInit = initializers.Any(NeedsUnsafeInitializerSetter);
        IParameterSymbol[] inputParams = GetInputParameters(constructor);
        IParameterSymbol[] origParams = constructor.OriginalDefinition.Parameters.ToArray();
        IParameterSymbol[] origInputParams = GetInputParameters(constructor.OriginalDefinition);

        if (!hasByRef && !useUnsafeCtor && !hasUnsafeInit)
        {
            b.Append("static __args => new ").Append(full).Append('(')
                .AppendJoin(", ", inputParams.Select((p, index) =>
                    string.Create(CultureInfo.InvariantCulture, $"({FormatTypeForNonNullableGenericOwner(origInputParams[index].Type, p.Type, model)})__args[{index}]!")))
                .Append(')');
            if (initializers.Length != 0)
            {
                b.Append(" { ").AppendJoin(", ", initializers.Select((p, index) =>
                    string.Create(CultureInfo.InvariantCulture, $"{Escape(p.Name)} = ({FormatTypeForNonNullableGenericOwner(p.OriginalDefinition.Type, p.Type, p.ContainingType)})__args[{inputParams.Length + index}]!")))
                    .Append(" }");
            }
            return;
        }

        b.Append("static __args => { ");
        int argSlot = 0;
        var callArgs = new List<string>(constructor.Parameters.Length);
        for (int i = 0; i < constructor.Parameters.Length; i++)
        {
            IParameterSymbol p = constructor.Parameters[i];
            ITypeSymbol origParamType = origParams[i].Type;
            string typeText = FormatTypeForNonNullableGenericOwner(origParamType, p.Type, model);
            if (IsOutParameter(p))
            {
                callArgs.Add("out " + typeText + " _");
                continue;
            }
            if (IsByRefParameter(p))
            {
                string local = string.Create(CultureInfo.InvariantCulture, $"__p{i}");
                b.Append("var ").Append(local).Append(" = (").Append(typeText).Append(")__args[").Append(argSlot).Append("]!; ");
                string mod = p.RefKind == RefKind.Ref ? "ref " : "in ";
                callArgs.Add(mod + local);
            }
            else
            {
                callArgs.Add(string.Create(CultureInfo.InvariantCulture, $"({typeText})__args[{argSlot}]!"));
            }
            argSlot++;
        }

        b.Append("var __obj = ");
        if (useUnsafeCtor)
            b.Append(FormatUnsafeCtorCallName(modelIndex, model));
        else
            b.Append("new ").Append(full);
        b.Append('(').AppendJoin(", ", callArgs).Append(')');

        var publicInits = initializers.Where(p => !NeedsUnsafeInitializerSetter(p)).ToArray();
        if (!useUnsafeCtor && publicInits.Length != 0)
        {
            b.Append(" { ");
            for (int k = 0; k < publicInits.Length; k++)
            {
                if (k > 0) b.Append(", ");
                int initIdx = Array.IndexOf(initializers, publicInits[k]);
                b.Append(Escape(publicInits[k].Name)).Append(" = (").Append(FormatTypeForNonNullableGenericOwner(publicInits[k].OriginalDefinition.Type, publicInits[k].Type, publicInits[k].ContainingType))
                    .Append(")__args[").Append(inputParams.Length + initIdx).Append("]!");
            }
            b.Append(" }");
        }
        b.Append("; ");

        for (int initIdx = 0; initIdx < initializers.Length; initIdx++)
        {
            IPropertySymbol initProp = initializers[initIdx];
            if (!useUnsafeCtor && !NeedsUnsafeInitializerSetter(initProp))
                continue;
            int pSlot = Array.FindIndex(allEmittedProperties, p => SymbolEqualityComparer.Default.Equals(p, initProp));
            string castVal = string.Create(CultureInfo.InvariantCulture, $"({FormatTypeForNonNullableGenericOwner(initProp.OriginalDefinition.Type, initProp.Type, initProp.ContainingType)})__args[{inputParams.Length + initIdx}]!");
            if (NeedsUnsafeInitializerSetter(initProp) || useUnsafeCtor)
            {
                string targetArg = initProp.ContainingType.IsValueType ? "ref __obj" : "__obj";
                b.Append(FormatUnsafeAccessorCallTarget(modelIndex, "Set", pSlot, initProp.ContainingType))
                    .Append('(').Append(targetArg).Append(", ").Append(castVal).Append("); ");
            }
        }
        b.Append("return __obj; }");
    }
}
