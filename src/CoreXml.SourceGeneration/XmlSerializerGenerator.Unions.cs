using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string UnionContractAttribute = "CoreXml.Serialization.XmlUnionAttribute";
    private const string RuntimeUnionAttribute = "System.Runtime.CompilerServices.UnionAttribute";
    private const string RuntimeIUnion = "System.Runtime.CompilerServices.IUnion";
    private const string StructuralClassifierType = "CoreXml.Serialization.XmlUnionStructuralClassifier";
    private const string ClassifierBaseType = "CoreXml.Serialization.XmlUnionTypeClassifier";
    private const string ClassifierFactoryBaseType = "CoreXml.Serialization.XmlUnionTypeClassifierFactory";

    private sealed class UnionCaseSpec
    {
        public UnionCaseSpec(
            ITypeSymbol caseType,
            ITypeSymbol nonNullCaseType,
            string xmlName,
            string xmlNamespace,
            bool isNullable,
            string? tryGetOutTypeDisplay = null)
        {
            CaseType = caseType;
            NonNullCaseType = nonNullCaseType;
            XmlName = xmlName;
            XmlNamespace = xmlNamespace;
            IsNullable = isNullable;
            TryGetOutTypeDisplay = tryGetOutTypeDisplay;
        }

        public ITypeSymbol CaseType { get; }
        public ITypeSymbol NonNullCaseType { get; }
        public string XmlName { get; }
        public string XmlNamespace { get; }
        public bool IsNullable { get; }
        public string? TryGetOutTypeDisplay { get; set; }
    }

    private sealed class UnionPlanSpec
    {
        public UnionPlanSpec(
            INamedTypeSymbol unionType,
            string rootName,
            string rootNamespace,
            bool explicitRoot,
            int representation,
            bool implementsIUnion,
            bool hasHasValue,
            INamedTypeSymbol? classifierType,
            bool classifierIsFactory,
            string? discriminatorAttributeName,
            string? discriminatorNamespace,
            UnionCaseSpec[] cases,
            bool hasPublicValueProperty = false,
            bool needsDefensiveCopy = false)
        {
            UnionType = unionType;
            RootName = rootName;
            RootNamespace = rootNamespace;
            ExplicitRoot = explicitRoot;
            Representation = representation;
            ImplementsIUnion = implementsIUnion;
            HasHasValue = hasHasValue;
            ClassifierType = classifierType;
            ClassifierIsFactory = classifierIsFactory;
            DiscriminatorAttributeName = discriminatorAttributeName;
            DiscriminatorNamespace = discriminatorNamespace;
            Cases = cases;
            HasPublicValueProperty = hasPublicValueProperty;
            NeedsDefensiveCopy = needsDefensiveCopy;
        }

        public INamedTypeSymbol UnionType { get; }
        public string RootName { get; }
        public string RootNamespace { get; }
        public bool ExplicitRoot { get; }
        public int Representation { get; }
        public bool ImplementsIUnion { get; }
        public bool HasHasValue { get; }
        public INamedTypeSymbol? ClassifierType { get; }
        public bool ClassifierIsFactory { get; }
        public string? DiscriminatorAttributeName { get; }
        public string? DiscriminatorNamespace { get; }
        public UnionCaseSpec[] Cases { get; }
        public bool HasPublicValueProperty { get; }
        public bool NeedsDefensiveCopy { get; }
        public UnionCaseSpec? FirstNullableCase
        {
            get
            {
                for (int i = 0; i < Cases.Length; i++)
                {
                    if (Cases[i].IsNullable)
                        return Cases[i];
                }
                return null;
            }
        }
    }

    private static bool IsCSharpUnion(IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.TypeKind is not (TypeKind.Struct or TypeKind.Class) ||
            type.IsRefLikeType ||
            type.IsAbstract ||
            type.IsUnboundGenericType)
        {
            return false;
        }

        var modCache = ModuleTypeCache.Get(module);
        INamedTypeSymbol? unionAttr = modCache.GetUniqueFrameworkType(RuntimeUnionAttribute);
        if (unionAttr is not null)
        {
            var attrs = type.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, unionAttr))
                    return true;
            }
        }

        // Synthesized C# 15 `union` declarations implement System.Runtime.CompilerServices.IUnion
        // in source symbols before emit materializes [UnionAttribute].
        INamedTypeSymbol? iUnion = modCache.GetUniqueFrameworkType(RuntimeIUnion);
        if (iUnion is not null)
        {
            var ifaces = type.AllInterfaces;
            for (int i = 0; i < ifaces.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(ifaces[i], iUnion))
                    return true;
            }
        }

        return false;
    }

    private static bool IsOpenGeneric(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
            return true;
        if (type is IArrayTypeSymbol array)
            return IsOpenGeneric(array.ElementType);
        if (type is INamedTypeSymbol named)
        {
            for (INamedTypeSymbol? cur = named; cur is not null; cur = cur.ContainingType)
            {
                if (cur.IsUnboundGenericType)
                    return true;
                for (int i = 0; i < cur.TypeArguments.Length; i++)
                {
                    if (IsOpenGeneric(cur.TypeArguments[i]))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool TryExtractUnionPlan(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol unionType,
        out UnionPlanSpec? plan,
        out string? error,
        out string? ambiguityError)
    {
        plan = null;
        error = null;
        ambiguityError = null;

        if (!IsPubliclyVisible(unionType))
        {
            error = "C# union type must be publicly accessible";
            return false;
        }

        if (IsOpenGeneric(unionType))
        {
            error = "open generic union types are not supported; register a closed generic instantiation";
            return false;
        }

        var cases = new List<UnionCaseSpec>();
        var seenTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (IMethodSymbol ctor in unionType.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility != Accessibility.Public ||
                ctor.Parameters.Length != 1 ||
                ctor.IsVararg ||
                IsErrorObsolete(ctor))
            {
                continue;
            }

            IParameterSymbol param = ctor.Parameters[0];
            if (param.RefKind != RefKind.None || param.IsParams)
                continue;

            ITypeSymbol rawType = param.Type;
            if (SymbolEqualityComparer.Default.Equals(rawType, unionType))
                continue;

            ITypeSymbol nonNullType = rawType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (!seenTypes.Add(nonNullType))
                continue;

            bool isNullable = param.NullableAnnotation == NullableAnnotation.Annotated ||
                              rawType.NullableAnnotation == NullableAnnotation.Annotated ||
                              (rawType is INamedTypeSymbol nullableNamed &&
                               nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);

            (string xmlName, string xmlNs) = ResolveUnionCaseXmlName(coreAssembly, module, nonNullType);
            cases.Add(new UnionCaseSpec(rawType, nonNullType, xmlName, xmlNs, isNullable));
        }

        if (cases.Count == 0)
        {
            error = "C# union type declares no public single-parameter case constructors";
            return false;
        }

        INamedTypeSymbol? iUnionSymbol = ModuleTypeCache.Get(module).GetUniqueFrameworkType(RuntimeIUnion);
        bool implementsIUnion = iUnionSymbol is not null &&
            unionType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iUnionSymbol));

        bool hasHasValue = false;
        bool hasPublicValueProperty = false;
        bool needsDefensiveCopy = false;
        bool nonReadOnlyStruct = unionType.TypeKind == TypeKind.Struct && !unionType.IsReadOnly;
        if (implementsIUnion)
        {
            IPropertySymbol? valProp = unionType.GetMembers("Value").OfType<IPropertySymbol>().FirstOrDefault(p =>
                !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public &&
                p.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
                p.Type.SpecialType == SpecialType.System_Object);
            hasPublicValueProperty = valProp is not null;
            if (nonReadOnlyStruct && (valProp?.GetMethod is { IsReadOnly: false } || valProp is null))
                needsDefensiveCopy = true;
        }
        else
        {
            IPropertySymbol? hasValueProp = unionType.GetMembers("HasValue").OfType<IPropertySymbol>().FirstOrDefault(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                p.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
                p.Type.SpecialType == SpecialType.System_Boolean);
            hasHasValue = hasValueProp is not null;
            if (nonReadOnlyStruct && hasValueProp?.GetMethod is { IsReadOnly: false })
                needsDefensiveCopy = true;

            foreach (UnionCaseSpec c in cases)
            {
                IMethodSymbol? tryGet = unionType.GetMembers("TryGetValue").OfType<IMethodSymbol>().FirstOrDefault(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 1 &&
                    m.Parameters[0].RefKind == RefKind.Out &&
                    SymbolEqualityComparer.Default.Equals(
                        m.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated),
                        c.NonNullCaseType));
                if (tryGet is null)
                {
                    error = $"custom [Union] type without IUnion is missing public bool TryGetValue(out {c.NonNullCaseType.ToDisplayString()})";
                    return false;
                }
                if (nonReadOnlyStruct && !tryGet.IsReadOnly)
                    needsDefensiveCopy = true;
                c.TryGetOutTypeDisplay = tryGet.Parameters[0].Type.ToDisplayString(NullableFullyQualifiedFormat);
            }
        }

        AttributeData? unionAttr = Find(coreAssembly, unionType, UnionContractAttribute);
        int representation = 0;
        bool representationSpecified = false;
        INamedTypeSymbol? classifierType = null;
        bool classifierIsFactory = false;
        string? discAttrName = null;
        string? discAttrNs = null;

        if (unionAttr is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> arg in unionAttr.NamedArguments)
            {
                switch (arg.Key)
                {
                    case "Representation":
                        if (arg.Value.Value is int rep && rep is 0 or 1 or 2)
                        {
                            representation = rep;
                            representationSpecified = true;
                        }
                        else
                        {
                            error = "XmlUnionAttribute.Representation has an invalid value";
                            return false;
                        }
                        break;
                    case "TypeClassifier":
                        if (arg.Value.Value is INamedTypeSymbol ct)
                            classifierType = ct;
                        else if (arg.Value.Value is not null)
                        {
                            error = "XmlUnionAttribute.TypeClassifier must reference a named classifier type";
                            return false;
                        }
                        break;
                    case "DiscriminatorAttributeName":
                        discAttrName = arg.Value.Value as string;
                        break;
                    case "DiscriminatorNamespace":
                        discAttrNs = arg.Value.Value as string;
                        break;
                }
            }
        }

        if (classifierType is not null)
        {
            INamedTypeSymbol? baseClassifier = CoreAssemblyCache.Get(coreAssembly).GetType(ClassifierBaseType);
            INamedTypeSymbol? baseFactory = CoreAssemblyCache.Get(coreAssembly).GetType(ClassifierFactoryBaseType);
            bool derivesClassifier = baseClassifier is not null && DerivesFrom(classifierType, baseClassifier);
            bool derivesFactory = baseFactory is not null && DerivesFrom(classifierType, baseFactory);
            if ((!derivesClassifier && !derivesFactory) ||
                classifierType.IsAbstract ||
                !IsPubliclyVisible(classifierType) ||
                classifierType.InstanceConstructors.All(c =>
                    c.DeclaredAccessibility != Accessibility.Public || c.Parameters.Length != 0 || c.IsVararg || IsErrorObsolete(c)))
            {
                error = $"XmlUnionAttribute.TypeClassifier '{classifierType}' must be a public concrete type deriving from XmlUnionTypeClassifier or XmlUnionTypeClassifierFactory with a public parameterless constructor";
                return false;
            }
            classifierIsFactory = derivesFactory;

            INamedTypeSymbol? structuralSymbol = CoreAssemblyCache.Get(coreAssembly).GetType(StructuralClassifierType);
            if (!representationSpecified && structuralSymbol is not null &&
                SymbolEqualityComparer.Default.Equals(classifierType, structuralSymbol))
            {
                representation = 2; // Unwrapped
            }
        }

        // Compile-time ambiguity detection (CXMLG006) when no explicit custom classifier is attached.
        if (classifierType is null)
        {
            if (representation == 0) // Tagged
            {
                var seenNames = new HashSet<(string Name, string Ns)>();
                foreach (UnionCaseSpec c in cases)
                {
                    if (!seenNames.Add((c.XmlName, c.XmlNamespace)))
                    {
                        ambiguityError = $"multiple cases map to the same XML element '{{{c.XmlNamespace}}}{c.XmlName}'; assign distinct [XmlRoot] names or configure an XmlUnionTypeClassifier";
                        return false;
                    }
                }
            }
            else if (representation == 1) // DiscriminatorAttribute
            {
                var seenTokens = new HashSet<string>(StringComparer.Ordinal);
                foreach (UnionCaseSpec c in cases)
                {
                    if (!seenTokens.Add(c.XmlName))
                    {
                        ambiguityError = $"multiple cases map to the same discriminator token '{c.XmlName}'; assign distinct [XmlRoot] names or configure an XmlUnionTypeClassifier";
                        return false;
                    }
                }
            }
        }

        if (representation == 1) // DiscriminatorAttribute restrictions
        {
            foreach (UnionCaseSpec c in cases)
            {
                ITypeSymbol actualCase = UnwrapNullable(c.NonNullCaseType);
                if (actualCase is IArrayTypeSymbol || TryCollection(module, actualCase, out _, out _))
                {
                    error = $"collection union case '{c.NonNullCaseType}' requires Tagged representation";
                    return false;
                }
                if (actualCase is INamedTypeSymbol namedCase && IsCSharpUnion(module, namedCase))
                {
                    error = $"nested union case '{c.NonNullCaseType}' requires Tagged representation";
                    return false;
                }
            }
        }

        AttributeData? rootAttr = Find(coreAssembly, unionType, Root);
        bool explicitRoot = rootAttr?.ConstructorArguments.FirstOrDefault().Value is string;
        string rawRoot = explicitRoot
            ? (string)rootAttr!.ConstructorArguments[0].Value!
            : unionType.Name;
        string rootName = XmlNameCharacters.EncodeLocalName(rawRoot);
        string rootNs = GetRootNamespace(coreAssembly, unionType);

        plan = new UnionPlanSpec(
            unionType,
            rootName,
            rootNs,
            explicitRoot,
            representation,
            implementsIUnion,
            hasHasValue,
            classifierType,
            classifierIsFactory,
            discAttrName,
            discAttrNs,
            cases.ToArray(),
            hasPublicValueProperty,
            needsDefensiveCopy);
        return true;
    }

    private static (string Name, string Namespace) ResolveUnionCaseXmlName(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol caseType)
    {
        ITypeSymbol actual = UnwrapNullable(caseType);
        if (actual is IArrayTypeSymbol)
            return ("Array", string.Empty);
        if (IsScalar(coreAssembly, actual) || TryCollection(module, actual, out _, out _))
            return (XmlNameCharacters.EncodeLocalName(actual.Name), string.Empty);
        if (actual is INamedTypeSymbol named)
            return (XmlNameCharacters.EncodeLocalName(GetRoot(coreAssembly, named)), GetRootNamespace(coreAssembly, named));
        return (XmlNameCharacters.EncodeLocalName(actual.Name), string.Empty);
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return named.TypeArguments[0];
        return type;
    }

    private static bool DerivesFrom(INamedTypeSymbol derived, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = derived; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        }
        return false;
    }

    private static void AddUnionCaseModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol unionModel,
        bool contextInferClosed,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        HashSet<INamedTypeSymbol> closedGenericAllowed)
    {
        if (!TryExtractUnionPlan(coreAssembly, module, unionModel, out UnionPlanSpec? plan, out _, out _) || plan is null)
            return;

        foreach (UnionCaseSpec c in plan.Cases)
        {
            foreach (INamedTypeSymbol nested in ObjectTypes(coreAssembly, module, c.NonNullCaseType, collections[unionModel], contextInferClosed))
            {
                AddModel(coreAssembly, module, compilation, nested, contextInferClosed, models, collections, closedGenericAllowed);
            }
        }
    }

    private static bool ValidateUnion(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool contextInferClosed = false,
        HashSet<INamedTypeSymbol>? closedGenericAllowed = null)
    {
        if (!TryExtractUnionPlan(coreAssembly, module, model, out UnionPlanSpec? plan, out string? error, out string? ambiguityError))
        {
            if (ambiguityError is not null)
                diagnostics.Report(AmbiguousUnion, model.Locations.FirstOrDefault(), model.ToDisplayString(), ambiguityError, model);
            else
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), error ?? "unsupported union type", model);
            return false;
        }

        bool useFifthEditionNames = SupportsFifthEditionNames(coreAssembly, binding);
        if (string.Equals(plan!.RootNamespace, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), "root uses a reserved xmlns name or namespace", model);
            return false;
        }

        string? rootNameReason = ValidateXmlName(plan.RootName, "root", useFifthEditionNames: useFifthEditionNames && plan.ExplicitRoot);
        if (rootNameReason is not null)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), rootNameReason, model);
            return false;
        }

        if (plan.DiscriminatorAttributeName is { } discName)
        {
            string? discReason = ValidateXmlName(discName, "discriminator attribute", useFifthEditionNames: useFifthEditionNames);
            if (discReason is not null)
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), discReason, model);
                return false;
            }
        }

        foreach (UnionCaseSpec c in plan.Cases)
        {
            if (string.Equals(c.XmlNamespace, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), $"union case '{c.NonNullCaseType}' uses a reserved xmlns namespace", model);
                return false;
            }

            string? caseNameReason = ValidateXmlName(c.XmlName, "union case", c.NonNullCaseType.Name, useFifthEditionNames: useFifthEditionNames);
            if (caseNameReason is not null)
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), caseNameReason, model);
                return false;
            }

            ITypeSymbol actualCase = UnwrapNullable(c.NonNullCaseType);
            if (IsScalar(coreAssembly, actualCase))
            {
                if (!CanEmitType(binding, c.NonNullCaseType))
                {
                    diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), $"union case scalar type '{c.NonNullCaseType}' cannot be emitted", model);
                    return false;
                }
                continue;
            }

            if (actualCase is IArrayTypeSymbol || TryCollection(module, actualCase, out _, out _))
            {
                if (!ValidateType(coreAssembly, module, binding, actualCase, diagnostics, validated, out string? colReason, contextInferClosed, closedGenericAllowed))
                {
                    diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), $"union case '{c.NonNullCaseType}': {colReason}", model);
                    return false;
                }
                continue;
            }

            if (actualCase is INamedTypeSymbol namedCase)
            {
                if (IsCSharpUnion(module, namedCase))
                {
                    if (!Validate(coreAssembly, module, binding, namedCase, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed))
                        return false;
                    continue;
                }

                if (namedCase.TypeKind == TypeKind.Class && namedCase.DeclaredAccessibility == Accessibility.Public)
                {
                    // Union cases support constructor-bound scalar objects (e.g. C# positional records)
                    // because ReadUnionCaseElement reads each case with isOperationRoot: true.
                    if (!Validate(coreAssembly, module, binding, namedCase, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed))
                        return false;
                    continue;
                }

                if (namedCase.TypeKind == TypeKind.Struct && namedCase.DeclaredAccessibility == Accessibility.Public &&
                    IsSupportedStructModel(coreAssembly, module, NormalizeTupleNamedType(namedCase)))
                {
                    if (!Validate(coreAssembly, module, binding, NormalizeTupleNamedType(namedCase), diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed))
                        return false;
                    continue;
                }

                if (namedCase.TypeKind == TypeKind.Interface && namedCase.DeclaredAccessibility == Accessibility.Public &&
                    IsPolymorphicCandidate(coreAssembly, module, namedCase, contextInferClosed))
                {
                    if (!Validate(coreAssembly, module, binding, namedCase, diagnostics, validated, structural: false, contextInferClosed, closedGenericAllowed))
                        return false;
                    continue;
                }
            }

            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), $"union case type '{c.NonNullCaseType}' is not supported for XML source generation", model);
            return false;
        }

        return true;
    }

    private static bool CanEmitUnionMetadata(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model)
    {
        if (!TryExtractUnionPlan(coreAssembly, module, model, out UnionPlanSpec? plan, out _, out _) || plan is null)
            return false;

        var info = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.Metadata.XmlTypeInfo`1");
        if (!CanEmitType(binding, model) ||
            info is null || !CanEmitType(binding, info.Construct(model)) ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.Metadata.XmlTypeInfo") ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.XmlUnionCaseInfo") ||
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.XmlUnionRepresentation"))
        {
            return false;
        }

        if (plan.ImplementsIUnion)
        {
            INamedTypeSymbol? iUnion = ModuleTypeCache.Get(module).GetUniqueFrameworkType(RuntimeIUnion);
            if (iUnion is null || !CanEmitType(binding, iUnion))
                return false;
        }

        if (plan.ClassifierType is not null && !CanEmitType(binding, plan.ClassifierType))
            return false;

        foreach (UnionCaseSpec c in plan.Cases)
        {
            if (!CanEmitType(binding, c.NonNullCaseType))
                return false;
        }

        return true;
    }

    private static void AppendUnionTypeInfo(
        StringBuilder b,
        INamedTypeSymbol model,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module)
    {
        TryExtractUnionPlan(coreAssembly, module, model, out UnionPlanSpec? plan, out _, out _);
        UnionPlanSpec p = plan!;
        string full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string repLiteral = p.Representation switch
        {
            1 => "global::CoreXml.Serialization.XmlUnionRepresentation.DiscriminatorAttribute",
            2 => "global::CoreXml.Serialization.XmlUnionRepresentation.Unwrapped",
            _ => "global::CoreXml.Serialization.XmlUnionRepresentation.Tagged",
        };

        b.Append("global::CoreXml.Serialization.Metadata.XmlTypeInfo.CreateUnion<").Append(full).Append(">(");
        b.Append(Literal(p.RootName)).Append(", ");
        b.AppendLine("new global::CoreXml.Serialization.XmlUnionCaseInfo[] {");
        for (int i = 0; i < p.Cases.Length; i++)
        {
            UnionCaseSpec c = p.Cases[i];
            string caseFull = c.NonNullCaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("new global::CoreXml.Serialization.XmlUnionCaseInfo(typeof(")
                .Append(caseFull)
                .Append("), ")
                .Append(Literal(c.XmlName))
                .Append(", ")
                .Append(Literal(c.XmlNamespace))
                .Append(", ")
                .Append(c.IsNullable ? "true" : "false")
                .AppendLine("),");
        }
        b.AppendLine("}, static (__caseType, __value) => {");
        for (int i = 0; i < p.Cases.Length; i++)
        {
            UnionCaseSpec c = p.Cases[i];
            string caseFull = c.NonNullCaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string castType = c.CaseType.ToDisplayString(NullableFullyQualifiedFormat);
            b.Append("if (__caseType == typeof(").Append(caseFull).Append(")) return new ").Append(full)
                .Append("((").Append(castType).Append(")__value!").AppendLine(");");
        }
        b.AppendLine("throw new global::System.NotSupportedException($\"Unsupported union case '{__caseType}'.\");");
        b.AppendLine("}, static __union => {");
        if (p.ImplementsIUnion)
        {
            b.AppendLine("object? __v = ((global::System.Runtime.CompilerServices.IUnion)__union).Value;");
            b.AppendLine("if (__v is null) return (null, null);");
            b.AppendLine("global::System.Type __rt = __v.GetType();");
            for (int i = 0; i < p.Cases.Length; i++)
            {
                UnionCaseSpec c = p.Cases[i];
                string caseFull = c.NonNullCaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                ITypeSymbol actualCase = UnwrapNullable(c.NonNullCaseType);
                string actualFull = actualCase.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append("if (__rt == typeof(").Append(actualFull).Append(")) return (typeof(").Append(caseFull).AppendLine("), __v);");
            }
            for (int i = 0; i < p.Cases.Length; i++)
            {
                UnionCaseSpec c = p.Cases[i];
                string caseFull = c.NonNullCaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                ITypeSymbol actualCase = UnwrapNullable(c.NonNullCaseType);
                string actualFull = actualCase.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append("if (__v is ").Append(actualFull).Append(") return (typeof(").Append(caseFull).AppendLine("), __v);");
            }
            b.AppendLine("return (__rt, __v);");
        }
        else
        {
            if (p.HasHasValue)
                b.AppendLine("if (!__union.HasValue) return (null, null);");
            for (int i = 0; i < p.Cases.Length; i++)
            {
                UnionCaseSpec c = p.Cases[i];
                string caseFull = c.NonNullCaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                string outType = c.TryGetOutTypeDisplay ?? c.CaseType.ToDisplayString(NullableFullyQualifiedFormat);
                string varName = string.Create(CultureInfo.InvariantCulture, $"__c{i}");
                b.Append("if (__union.TryGetValue(out ").Append(outType).Append(' ').Append(varName)
                    .Append(")) return (typeof(").Append(caseFull).Append("), ").Append(varName).AppendLine(");");
            }
            b.AppendLine("return (null, null);");
        }
        b.Append("}, ").Append(Literal(p.RootNamespace)).Append(", ").Append(repLiteral);
        if (p.ClassifierType is not null)
        {
            string classifierFull = p.ClassifierType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (p.ClassifierIsFactory)
                b.Append(", classifierFactory: new ").Append(classifierFull).Append("()");
            else
                b.Append(", classifier: new ").Append(classifierFull).Append("().Classify");
        }
        if (p.DiscriminatorAttributeName is not null)
            b.Append(", discriminatorAttributeName: ").Append(Literal(p.DiscriminatorAttributeName));
        if (p.DiscriminatorNamespace is not null)
            b.Append(", discriminatorNamespace: ").Append(Literal(p.DiscriminatorNamespace));
        b.Append(')');
    }
}
