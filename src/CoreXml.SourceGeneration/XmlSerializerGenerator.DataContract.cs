using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string DcAttrName = "System.Runtime.Serialization.DataContractAttribute";
    private const string DmAttrName = "System.Runtime.Serialization.DataMemberAttribute";
    private const string IgnoreDmAttrName = "System.Runtime.Serialization.IgnoreDataMemberAttribute";
    private const string KnownTypeAttrName = "System.Runtime.Serialization.KnownTypeAttribute";
    private const string CollectionDcAttrName = "System.Runtime.Serialization.CollectionDataContractAttribute";
    private const string EnumMemberAttrName = "System.Runtime.Serialization.EnumMemberAttribute";
    private const string ContractNsAttrName = "System.Runtime.Serialization.ContractNamespaceAttribute";
    private const string ExtensibleDataIfaceName = "System.Runtime.Serialization.IExtensibleDataObject";
    private const string OnSerializingDcAttrName = "System.Runtime.Serialization.OnSerializingAttribute";
    private const string OnSerializedDcAttrName = "System.Runtime.Serialization.OnSerializedAttribute";
    private const string OnDeserializingDcAttrName = "System.Runtime.Serialization.OnDeserializingAttribute";
    private const string OnDeserializedDcAttrName = "System.Runtime.Serialization.OnDeserializedAttribute";

    private const string DcSerializationNs = "http://schemas.microsoft.com/2003/10/Serialization/";
    private const string DcArraysNs = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    private const string DcSystemNs = "http://schemas.datacontract.org/2004/07/System";
    private const string DcDefaultNsPrefix = "http://schemas.datacontract.org/2004/07/";

    private static bool ContextUsesDataContractAttributes(AttributeData[] settings) =>
        settings.Any(s => s.NamedArguments.Any(a =>
            string.Equals(a.Key, "UseDataContractAttributes", StringComparison.Ordinal) && a.Value.Value is true));

    private static bool ContextPreservesDataContractReferences(AttributeData[] settings) =>
        settings.Any(s => s.NamedArguments.Any(a =>
            string.Equals(a.Key, "PreserveObjectReferences", StringComparison.Ordinal) && a.Value.Value is true));

    private static bool ContextIsMetadataOnly(AttributeData[] settings) =>
        settings.Any(s => s.NamedArguments.Any(a =>
            string.Equals(a.Key, "GenerationMode", StringComparison.Ordinal) && a.Value.Value is int gm && gm != 0));

    private sealed class DcMemberPlan
    {
        public required ISymbol Symbol { get; init; }
        public required INamedTypeSymbol DeclaringType { get; init; }
        public required ITypeSymbol MemberType { get; init; }
        public required string WireName { get; init; }
        public required string NamespaceUri { get; init; }
        public required int DcOrder { get; init; }
        public required bool EmitDefaultValue { get; init; }
        public required bool IsRequired { get; init; }
        public required bool IsField { get; init; }
        public required bool HasSetter { get; init; }
        public required bool GetterIsPublic { get; init; }
        public required bool SetterIsPublic { get; init; }
        public string? CollectionItemName { get; init; }
        public string? CollectionItemNamespace { get; init; }
    }

    private sealed class DcCallbackPlan
    {
        public required IMethodSymbol Method { get; init; }
        public required INamedTypeSymbol DeclaringType { get; init; }
        public required bool IsPublic { get; init; }
    }

    private sealed class DcModelPlan
    {
        public required INamedTypeSymbol Type { get; init; }
        public required string WireName { get; init; }
        public required string NamespaceUri { get; init; }
        public required bool IsReference { get; init; }
        public required bool ImplementsExtensibleData { get; init; }
        public required List<DcMemberPlan> Members { get; init; }
        public required List<INamedTypeSymbol> DerivedTypes { get; init; }
        public required List<DcCallbackPlan> OnSerializing { get; init; }
        public required List<DcCallbackPlan> OnSerialized { get; init; }
        public required List<DcCallbackPlan> OnDeserializing { get; init; }
        public required List<DcCallbackPlan> OnDeserialized { get; init; }
    }

    private static ContextResult TransformDataContractContext(
        Compilation compilation,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol contextType,
        List<INamedTypeSymbol> roots,
        AttributeData[] registrations,
        Dictionary<INamedTypeSymbol, int> requests,
        AttributeData[] settings,
        string defaults,
        bool supportsUtf8Literals,
        DiagnosticBag diagnostics,
        CancellationToken cancellationToken)
    {
        bool preserveAllRefs = ContextPreservesDataContractReferences(settings);
        bool contextMetadataOnly = ContextIsMetadataOnly(settings);

        var models = new List<INamedTypeSymbol>();
        var modelSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var enums = new List<INamedTypeSymbol>();
        var enumSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var dictionaries = new List<(INamedTypeSymbol DictType, ITypeSymbol KeyType, ITypeSymbol ValueType)>();
        var dictSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var collections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);

        void VisitType(ITypeSymbol type, SortedSet<string>? ownerCollections)
        {
            ITypeSymbol actual = UnwrapDcNullable(type);
            if (actual is IArrayTypeSymbol arr)
            {
                if (arr.ElementType.SpecialType == SpecialType.System_Byte)
                    return;
                if (ownerCollections is not null && arr.Rank == 1)
                {
                    string elemFqn = arr.ElementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    ownerCollections.Add($"global::System.Collections.Generic.List<{elemFqn}>");
                }
                VisitType(arr.ElementType, ownerCollections);
                return;
            }
            if (actual is not INamedTypeSymbol named)
                return;
            if (named.TypeKind == TypeKind.Enum)
            {
                if (enumSet.Add(named))
                    enums.Add(named);
                return;
            }
            if (TryGetDcPrimitiveWireName(named, out _, out _) || IsStreamType(named) || IsScalar(coreAssembly, actual))
                return;
            if (TryGetDcDictionaryTypes(named, out ITypeSymbol? kType, out ITypeSymbol? vType))
            {
                if (dictSet.Add(named))
                    dictionaries.Add((named, kType!, vType!));
                VisitType(kType!, ownerCollections);
                VisitType(vType!, ownerCollections);
                return;
            }
            if (TryGetDcCollectionItemType(named, out ITypeSymbol? itemType))
            {
                if (ownerCollections is not null)
                {
                    string elemFqn = itemType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    string orig = named.IsGenericType ? named.OriginalDefinition.ToDisplayString() : string.Empty;
                    if (orig is "System.Collections.Immutable.ImmutableArray<T>")
                    {
                        ownerCollections.Add(ImmutableArrayPrefix + elemFqn + ">");
                    }
                    else if (orig is "System.Collections.Frozen.FrozenSet<T>")
                    {
                        ownerCollections.Add($"global::System.Collections.Generic.List<{elemFqn}>");
                        ownerCollections.Add(FrozenSetPrefix + elemFqn + ">");
                    }
                    else if (orig is "System.Collections.ObjectModel.ReadOnlyCollection<T>")
                    {
                        ownerCollections.Add($"global::System.Collections.Generic.List<{elemFqn}>");
                        ownerCollections.Add(ReadOnlyCollectionPrefix + elemFqn + ">");
                    }
                    else if (orig is "System.Collections.Generic.ISet<T>" or "System.Collections.Generic.IReadOnlySet<T>")
                    {
                        ownerCollections.Add($"global::System.Collections.Generic.HashSet<{elemFqn}>");
                    }
                    else if (!named.IsAbstract && named.TypeKind == TypeKind.Class)
                    {
                        ownerCollections.Add(named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                    }
                    else
                    {
                        ownerCollections.Add($"global::System.Collections.Generic.List<{elemFqn}>");
                    }
                }
                VisitType(itemType!, ownerCollections);
                return;
            }
            if (named.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Interface)
                AddDcModel(named);
        }

        void AddDcModel(INamedTypeSymbol model)
        {
            if (!modelSet.Add(model))
                return;
            models.Add(model);
            var colSet = new SortedSet<string>(StringComparer.Ordinal);
            collections[model] = colSet;

            foreach (INamedTypeSymbol derived in DiscoverDcKnownTypes(model))
                AddDcModel(derived);

            foreach (DcMemberPlan member in DiscoverDcMembers(model))
                VisitType(member.MemberType, colSet);
        }

        foreach (INamedTypeSymbol root in roots)
            VisitType(root, ownerCollections: null);

        var plans = new List<DcModelPlan>(models.Count);
        var planByType = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int i = 0; i < models.Count; i++)
        {
            INamedTypeSymbol model = models[i];
            if (ContainsGenericParameters(model))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    "open generic DataContract types are not supported in source generation", model);
                return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
            }
            planByType[model] = i;
            var plan = new DcModelPlan
            {
                Type = model,
                WireName = GetDcWireName(model),
                NamespaceUri = GetDcNamespace(model),
                IsReference = ResolveDcIsReference(model),
                ImplementsExtensibleData = ImplementsInterface(model, ExtensibleDataIfaceName),
                Members = DiscoverDcMembers(model),
                DerivedTypes = DiscoverDcKnownTypes(model),
                OnSerializing = DiscoverDcCallbacks(model, OnSerializingDcAttrName),
                OnSerialized = DiscoverDcCallbacks(model, OnSerializedDcAttrName),
                OnDeserializing = DiscoverDcCallbacks(model, OnDeserializingDcAttrName),
                OnDeserialized = DiscoverDcCallbacks(model, OnDeserializedDcAttrName)
            };
            if (HasUnsupportedClosedGenericUnsafeAccessor(plan))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(),
                    "closed generic DataContract types with non-public members or callbacks are not supported in source generation", model);
                return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
            }
            plans.Add(plan);
        }

        string[]? propNames = ComputeDcPropertyNames(contextType, models, plans, enums, dictionaries, registrations, collections, diagnostics, cancellationToken);
        if (propNames is null)
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        bool collectBailoutDiagnostics = IsOptInDiagnosticEnabledInCompilation(
            compilation, registrations, contextType.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree, Tier1FastPathBailout.Id, cancellationToken);
        Dictionary<INamedTypeSymbol, int> fastPathRequests = BuildDcFastPathRequests(
            module, plans, requests, collectBailoutDiagnostics, out Dictionary<INamedTypeSymbol, string>? genericExclusionReasons);
        if (collectBailoutDiagnostics)
        {
            ReportDcTier1FastPathBailouts(
                compilation, coreAssembly, module, contextType, plans, planByType, registrations, requests, fastPathRequests, genericExclusionReasons,
                enums, preserveAllRefs, contextMetadataOnly, diagnostics, cancellationToken);
        }
        string source = EmitDataContractContext(coreAssembly, module, contextType, plans, planByType, fastPathRequests, propNames, collections, enums, dictionaries, defaults, preserveAllRefs, contextMetadataOnly, supportsUtf8Literals, cancellationToken);
        return new ContextResult(SafeHint(contextType), source, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
    }

    private static Dictionary<INamedTypeSymbol, int> BuildDcFastPathRequests(
        IModuleSymbol module,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> requests,
        bool collectReasons,
        out Dictionary<INamedTypeSymbol, string>? genericExclusionReasons)
    {
        genericExclusionReasons = collectReasons ? [with(SymbolEqualityComparer.Default)] : null;
        Dictionary<INamedTypeSymbol, int> fastPathRequests = requests;
        for (int i = 0; i < plans.Count; i++)
        {
            DcModelPlan plan = plans[i];
            string? exclusionReason = null;
            for (int m = 0; m < plan.Members.Count; m++)
            {
                DcMemberPlan member = plan.Members[m];
                INamedTypeSymbol decl = member.DeclaringType;
                if (decl.IsGenericType && !SymbolEqualityComparer.Default.Equals(decl, plan.Type))
                {
                    exclusionReason = $"member '{member.Symbol.Name}' is inherited from generic base type '{decl.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";
                    break;
                }
                if (TryGetDcDictionaryTypes(member.MemberType, out ITypeSymbol? dcDictKey, out ITypeSymbol? dcDictVal)
                    ? (HasAnnotatedGenericModelType(module, dcDictKey!) || HasAnnotatedGenericModelType(module, dcDictVal!))
                    : HasAnnotatedGenericModelType(module, member.MemberType))
                {
                    exclusionReason = $"member '{member.Symbol.Name}' uses an XML-annotated generic model type";
                    break;
                }
            }
            if (exclusionReason is not null)
            {
                if (ReferenceEquals(fastPathRequests, requests))
                    fastPathRequests = new Dictionary<INamedTypeSymbol, int>(requests, SymbolEqualityComparer.Default);
                fastPathRequests[plan.Type] = 1;
                genericExclusionReasons?[plan.Type] = exclusionReason;
            }
        }
        return fastPathRequests;
    }

    private static string[]? ComputeDcPropertyNames(
        INamedTypeSymbol contextType,
        List<INamedTypeSymbol> models,
        List<DcModelPlan> plans,
        List<INamedTypeSymbol> enums,
        List<(INamedTypeSymbol DictType, ITypeSymbol KeyType, ITypeSymbol ValueType)> dictionaries,
        AttributeData[] registrations,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        DiagnosticBag diagnostics,
        CancellationToken cancellationToken)
    {
        var explicitNames = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        var explicitRegistrations = new Dictionary<INamedTypeSymbol, AttributeData>(SymbolEqualityComparer.Default);
        bool invalid = false;

        foreach (AttributeData reg in registrations)
        {
            if (reg.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol m)
            {
                string name = reg.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "TypeInfoPropertyName", StringComparison.Ordinal)).Value.Value as string ?? m.Name;
                if (explicitNames.TryGetValue(m, out string? previous) && !string.Equals(previous, name, StringComparison.Ordinal))
                {
                    Error($"Type '{m}' has conflicting generated property names '{previous}' and '{name}'.", reg);
                }
                else
                {
                    explicitNames[m] = name;
                    explicitRegistrations[m] = reg;
                }
            }
        }

        if (string.Equals(contextType.Name, "CreateGeneratedOptions", StringComparison.Ordinal) ||
            contextType.GetMembers("CreateGeneratedOptions").Length != 0)
        {
            Error($"Context '{contextType}' cannot emit generated runtime settings because 'CreateGeneratedOptions' conflicts with the context name or an existing member. Remove the runtime settings or rename the conflicting declaration.");
        }

        var occupied = new HashSet<string>(StringComparer.Ordinal) { contextType.Name, "Default", "Options", "get_Default", "get_Options" };
        for (INamedTypeSymbol? current = contextType; current is not null; current = current.BaseType)
        {
            foreach (ISymbol member in current.GetMembers())
            {
                if (SymbolEqualityComparer.Default.Equals(current, contextType) ||
                    member.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
                {
                    occupied.Add(member.Name);
                }
            }
        }

        foreach (string name in new[] { "Options", "get_Options" })
        {
            if (contextType.GetMembers(name).Length != 0)
                Error($"Context '{contextType}' declares member '{name}' reserved for context-owned options.");
        }

        var reserved = new List<string>();
        reserved.AddRange(s_reservedContextMembers);
        reserved.Add("__xmlDcAreConvertersSafe");
        reserved.Add("__xmlDcConvCache");
        reserved.Add("__xmlDcResolveConvCache");
        reserved.Add("__xmlDcTrySerializeCore");
        reserved.Add("__xmlDcAppendEscaped");
        reserved.Add("__xmlDcAppendLayout");
        for (int i = 0; i < plans.Count; i++)
        {
            DcModelPlan plan = plans[i];
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Base"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Create"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}CreateBase"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcWrite_{i}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcRead_{i}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcMat_{i}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcPending_{i}"));
            if (collections[plan.Type].Count != 0)
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Collections"));
            CollectDcUnsafeAccessorMemberNames(reserved, i, plan);
        }

        for (int e = 0; e < enums.Count; e++)
        {
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcEnumConv_{e}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcNullEnumConv_{e}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcWriteEnum_{e}"));
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcTryParseEnum_{e}"));
        }
        for (int d = 0; d < dictionaries.Count; d++)
        {
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcDictConv_{d}"));
        }
        if (dictionaries.Exists(static d => d.DictType.IsGenericType && string.Equals(d.DictType.OriginalDefinition.ToDisplayString(), "System.Collections.Frozen.FrozenDictionary<TKey, TValue>", StringComparison.Ordinal)))
            reserved.Add("__xmlDcFrozenDictConv");
        if (dictionaries.Exists(static d => d.DictType.IsGenericType && string.Equals(d.DictType.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>", StringComparison.Ordinal)))
            reserved.Add("__xmlDcImmDictConv");

        foreach (string name in reserved)
        {
            if (string.Equals(name, contextType.Name, StringComparison.Ordinal) || contextType.GetMembers(name).Length != 0)
                Error($"Context '{contextType}' already declares reserved generated member '{name}'.");
            occupied.Add(name);
        }

        var names = new string[models.Count];
        for (int i = 0; i < models.Count; i++)
        {
            INamedTypeSymbol model = models[i];
            string name = explicitNames.TryGetValue(model, out string? custom)
                ? custom
                : (model.IsGenericType ? SynthesizeAutoPropertyName(model, occupied) : model.Name);
            names[i] = name;
            AttributeData? registration = explicitRegistrations.TryGetValue(model, out AttributeData? reg) ? reg : null;
            bool identifier = name.Length != 0 && !name.StartsWith('@') && !name.Contains('\\', StringComparison.Ordinal) &&
                !name.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format) &&
                (SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None);
            if (!identifier || name.StartsWith("__xmlInfo", StringComparison.Ordinal) || name.StartsWith("__xmlDc", StringComparison.Ordinal))
                Error($"'{name}' is not an available logical C# metadata-property name.", registration);
            else if (occupied.Contains(name) || occupied.Contains("get_" + name))
                Error($"Generated property '{name}' or its getter conflicts with another context member. Set TypeInfoPropertyName explicitly.", registration);
            occupied.Add(name);
            occupied.Add("get_" + name);
        }

        return invalid ? null : names;

        void Error(string message, AttributeData? registration = null)
        {
            diagnostics.Report(InvalidPropertyName,
                registration?.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation() ?? contextType.Locations.FirstOrDefault(), message);
            invalid = true;
        }
    }

    private static bool NeedsDcUnsafeConstructor(INamedTypeSymbol type, IMethodSymbol paramless) =>
        paramless.DeclaredAccessibility != Accessibility.Public ||
        (HasCSharpRequiredMembers(type) && !SetsRequiredMembers(paramless));

    private static void CollectDcUnsafeAccessorMemberNames(List<string> reserved, int modelIdx, DcModelPlan plan)
    {
        if (!plan.Type.IsAbstract && plan.Type.TypeKind == TypeKind.Class && !plan.Type.IsGenericType)
        {
            IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
            if (paramless is not null && NeedsDcUnsafeConstructor(plan.Type, paramless))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcCtor_{modelIdx}"));
        }

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            if (member.DeclaringType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
                continue;
            if (member.IsField)
            {
                if (!member.GetterIsPublic || (member.HasSetter && !member.SetterIsPublic))
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcField_{modelIdx}_{m}"));
            }
            else if (member.Symbol is IPropertySymbol prop)
            {
                if (!member.GetterIsPublic && prop.GetMethod is not null)
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcGet_{modelIdx}_{m}"));
                if (member.HasSetter && !member.SetterIsPublic && prop.SetMethod is not null)
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcSet_{modelIdx}_{m}"));
            }
        }

        CollectDcCallbackAccessorNames(reserved, modelIdx, "Ser", plan.OnSerializing);
        CollectDcCallbackAccessorNames(reserved, modelIdx, "Serd", plan.OnSerialized);
        CollectDcCallbackAccessorNames(reserved, modelIdx, "Deser", plan.OnDeserializing);
        CollectDcCallbackAccessorNames(reserved, modelIdx, "Deserd", plan.OnDeserialized);
    }

    private static void CollectDcCallbackAccessorNames(List<string> reserved, int modelIdx, string tag, List<DcCallbackPlan> callbacks)
    {
        for (int c = 0; c < callbacks.Count; c++)
        {
            if (!callbacks[c].IsPublic && callbacks[c].DeclaringType.TypeKind is TypeKind.Class or TypeKind.Struct)
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlDcCb_{tag}_{modelIdx}_{c}"));
        }
    }

    private static string EmitDataContractContext(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol contextType,
        List<DcModelPlan> plans,
        Dictionary<INamedTypeSymbol, int> planByType,
        Dictionary<INamedTypeSymbol, int> requests,
        string[] propNames,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        List<INamedTypeSymbol> enums,
        List<(INamedTypeSymbol DictType, ITypeSymbol KeyType, ITypeSymbol ValueType)> dictionaries,
        string defaults,
        bool preserveAllRefs,
        bool contextMetadataOnly,
        bool supportsUtf8Literals,
        CancellationToken cancellationToken)
    {
        var w = new SourceWriter();
        w.WriteLine("// <auto-generated/>");
        w.WriteLine("#nullable enable");
        Dictionary<INamedTypeSymbol, int> fastPathRequests = requests;
        List<int> dcTypedFastPathStructs = ComputeDcTypedFastPathStructIndices(coreAssembly, module, plans, planByType, fastPathRequests, enums, preserveAllRefs, contextMetadataOnly);
        string? ns = contextType.ContainingNamespace.IsGlobalNamespace ? null : contextType.ContainingNamespace.ToDisplayString();
        using (w.Namespace(ns))
        {
            var headerSb = new StringBuilder("partial class ").Append(Escape(contextType.Name));
            if (dcTypedFastPathStructs.Count > 0)
            {
                headerSb.Append(" : ");
                bool firstIface = true;
                foreach (int sIdx in dcTypedFastPathStructs)
                {
                    string sFqn = plans[sIdx].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (!firstIface) headerSb.Append(", ");
                    firstIface = false;
                    headerSb.Append("global::CoreXml.Internal.IXmlTypedFastPath<").Append(sFqn).Append(">, global::CoreXml.Internal.IXmlTypedFastPath<").Append(sFqn).Append("?>");
                }
            }
            using (w.TypeDeclaration(headerSb.ToString()))
            {
                if (GeneratesOptionsConstructor(contextType, cancellationToken))
                {
                    if (contextType.InstanceConstructors.Single(c => c.Parameters.Length == 0).IsImplicitlyDeclared)
                        w.WriteLine($"public {Escape(contextType.Name)}() {{ }}");
                    w.WriteLine($"public {Escape(contextType.Name)}(global::CoreXml.XmlSerializerOptions? options) : base(options) {{ }}");
                }

                // Shared immutable DataContract enum converter instances (also used by fast-path converter guard).
                for (int e = 0; e < enums.Count; e++)
                {
                    INamedTypeSymbol enumSym = enums[e];
                    string enumFqn = enumSym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    bool isDcEnum = HasAttribute(enumSym, DcAttrName);
                    bool isFlags = HasAttribute(enumSym, "System.FlagsAttribute");
                    w.WriteIndented($"private static readonly global::CoreXml.Serialization.DataContractEnumConverter<{enumFqn}> __xmlDcEnumConv_{e} = new(new global::System.Collections.Generic.KeyValuePair<{enumFqn}, string>[] {{ ");
                    bool firstField = true;
                    foreach (IFieldSymbol f in enumSym.GetMembers().OfType<IFieldSymbol>())
                    {
                        if (!f.HasConstantValue) continue;
                        AttributeData? emAttr = FindAttribute(f, EnumMemberAttrName);
                        if (isDcEnum && emAttr is null) continue;
                        string wireName = GetNamedString(emAttr, "Value") ?? f.Name;
                        if (!firstField) w.Append(", ");
                        firstField = false;
                        w.Append($"new({enumFqn}.{Escape(f.Name)}, {Literal(wireName)})");
                    }
                    w.AppendLine($" }}, {(isFlags ? "true" : "false")});");
                    w.WriteLine($"private static readonly global::CoreXml.Serialization.DataContractNullableEnumConverter<{enumFqn}> __xmlDcNullEnumConv_{e} = new(__xmlDcEnumConv_{e});");
                }

                bool anyDcFrozenDict = dictionaries.Exists(static d => d.DictType.IsGenericType && string.Equals(d.DictType.OriginalDefinition.ToDisplayString(), "System.Collections.Frozen.FrozenDictionary<TKey, TValue>", StringComparison.Ordinal));
                bool anyDcImmDict = dictionaries.Exists(static d => d.DictType.IsGenericType && string.Equals(d.DictType.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>", StringComparison.Ordinal));
                if (anyDcFrozenDict)
                {
                    using (w.TypeDeclaration("private sealed class __xmlDcFrozenDictConv<TKey, TValue> : global::CoreXml.Serialization.XmlConverter<global::System.Collections.Frozen.FrozenDictionary<TKey, TValue>> where TKey : notnull"))
                    {
                        w.WriteLine("private readonly global::CoreXml.Serialization.DataContractDictionaryConverter<global::System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>, TKey, TValue> _inner;");
                        w.WriteLine("public __xmlDcFrozenDictConv(string entryName, string keyName, string valueName, string ns) =>");
                        using (w.IndentScope())
                            w.WriteLine("_inner = new(entryName, keyName, valueName, ns, static () => new global::System.Collections.Generic.Dictionary<TKey, TValue>(), static (__d, __k, __v) => { if (!((global::System.Collections.Generic.Dictionary<TKey, TValue>)__d).TryAdd(__k, __v)) throw new global::CoreXml.XmlProcessingException(\"Duplicate dictionary key.\"); });");
                        using (w.Method("public override global::System.Collections.Frozen.FrozenDictionary<TKey, TValue>? Read(global::CoreXml.CoreXmlReader reader, global::CoreXml.XmlSerializerOptions options)"))
                        {
                            w.WriteLine("var __d = (global::System.Collections.Generic.Dictionary<TKey, TValue>?)_inner.Read(reader, options);");
                            w.WriteReturn("__d is null ? null : (__d.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<TKey, TValue>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(__d))");
                        }
                        w.WriteLine("public override void Write(global::CoreXml.CoreXmlWriter writer, global::System.Collections.Frozen.FrozenDictionary<TKey, TValue> value, global::CoreXml.XmlSerializerOptions options) => _inner.Write(writer, value, options);");
                    }
                }
                if (anyDcImmDict)
                {
                    using (w.TypeDeclaration("private sealed class __xmlDcImmDictConv<TKey, TValue> : global::CoreXml.Serialization.XmlConverter<global::System.Collections.Immutable.ImmutableDictionary<TKey, TValue>> where TKey : notnull"))
                    {
                        w.WriteLine("private readonly global::CoreXml.Serialization.DataContractDictionaryConverter<global::System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>, TKey, TValue> _inner;");
                        w.WriteLine("public __xmlDcImmDictConv(string entryName, string keyName, string valueName, string ns) =>");
                        using (w.IndentScope())
                            w.WriteLine("_inner = new(entryName, keyName, valueName, ns, static () => new global::System.Collections.Generic.Dictionary<TKey, TValue>(), static (__d, __k, __v) => { if (!((global::System.Collections.Generic.Dictionary<TKey, TValue>)__d).TryAdd(__k, __v)) throw new global::CoreXml.XmlProcessingException(\"Duplicate dictionary key.\"); });");
                        using (w.Method("public override global::System.Collections.Immutable.ImmutableDictionary<TKey, TValue>? Read(global::CoreXml.CoreXmlReader reader, global::CoreXml.XmlSerializerOptions options)"))
                        {
                            w.WriteLine("var __d = (global::System.Collections.Generic.Dictionary<TKey, TValue>?)_inner.Read(reader, options);");
                            w.WriteReturn("__d is null ? null : (__d.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<TKey, TValue>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(__d))");
                        }
                        w.WriteLine("public override void Write(global::CoreXml.CoreXmlWriter writer, global::System.Collections.Immutable.ImmutableDictionary<TKey, TValue> value, global::CoreXml.XmlSerializerOptions options) => _inner.Write(writer, value, options);");
                    }
                }
                for (int d = 0; d < dictionaries.Count; d++)
                {
                    (INamedTypeSymbol dictSym, ITypeSymbol keySym, ITypeSymbol valSym) = dictionaries[d];
                    string dictFqn = dictSym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    string keyFqn = keySym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    string valFqn = valSym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    (string entryName, string keyName, string valName, string dictNs) = GetDcDictionaryWireInfo(dictSym, keySym, valSym);
                    string dictOrig = dictSym.IsGenericType ? dictSym.OriginalDefinition.ToDisplayString() : string.Empty;
                    if (string.Equals(dictOrig, "System.Collections.Frozen.FrozenDictionary<TKey, TValue>", StringComparison.Ordinal))
                    {
                        w.WriteLine($"private static readonly __xmlDcFrozenDictConv<{keyFqn}, {valFqn}> __xmlDcDictConv_{d} = new({Literal(entryName)}, {Literal(keyName)}, {Literal(valName)}, {Literal(dictNs)});");
                    }
                    else if (string.Equals(dictOrig, "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>", StringComparison.Ordinal))
                    {
                        w.WriteLine($"private static readonly __xmlDcImmDictConv<{keyFqn}, {valFqn}> __xmlDcDictConv_{d} = new({Literal(entryName)}, {Literal(keyName)}, {Literal(valName)}, {Literal(dictNs)});");
                    }
                    else
                    {
                        bool isExactBclDict = dictSym.TypeKind == TypeKind.Interface || dictSym.IsAbstract ||
                            string.Equals(dictOrig, "System.Collections.Generic.Dictionary<TKey, TValue>", StringComparison.Ordinal);
                        string concreteFqn = dictSym.TypeKind == TypeKind.Interface || dictSym.IsAbstract
                            ? $"global::System.Collections.Generic.Dictionary<{keyFqn}, {valFqn}>"
                            : dictFqn;
                        string addBody = isExactBclDict
                            ? $"if (!((global::System.Collections.Generic.Dictionary<{keyFqn}, {valFqn}>)__d).TryAdd(__k, __v)) throw new global::CoreXml.XmlProcessingException(\"Duplicate dictionary key.\");"
                            : $"var __map = (global::System.Collections.Generic.IDictionary<{keyFqn}, {valFqn}>)__d; if (__map.ContainsKey(__k)) throw new global::CoreXml.XmlProcessingException(\"Duplicate dictionary key.\"); __map.Add(__k, __v);";
                        w.WriteLine($"private static readonly global::CoreXml.Serialization.DataContractDictionaryConverter<{dictFqn}, {keyFqn}, {valFqn}> __xmlDcDictConv_{d} = new({Literal(entryName)}, {Literal(keyName)}, {Literal(valName)}, {Literal(dictNs)}, static () => new {concreteFqn}(), static (__d, __k, __v) => {{ {addBody} }});");
                    }
                }

                // CreateGeneratedOptions()
                using (w.Method("protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions()"))
                {
                    w.WriteIndented("var __opts = new global::CoreXml.XmlSerializerOptions { ");
                    if (defaults.Length != 0)
                        w.Append(defaults).Append(", ");
                    w.Append("UseXsiTypeDiscriminator = true, ");
                    if (!defaults.Contains("DefaultIgnoreCondition", StringComparison.Ordinal))
                        w.Append("DefaultIgnoreCondition = global::CoreXml.Serialization.XmlIgnoreCondition.Never, ");
                    w.AppendLine($"ReferenceHandler = global::CoreXml.Serialization.XmlReferenceHandler.{(preserveAllRefs ? "PreserveDataContract" : "PreserveDataContractIsReference")} }};");
                    w.WriteLine("__opts.Converters.Add(global::CoreXml.Serialization.DataContractDateTimeOffsetConverter.Instance);");
                    w.WriteLine("__opts.Converters.Add(global::CoreXml.Serialization.DataContractNullableDateTimeOffsetConverter.Instance);");
                    for (int e = 0; e < enums.Count; e++)
                    {
                        w.WriteLine($"__opts.Converters.Add(__xmlDcEnumConv_{e});");
                        w.WriteLine($"__opts.Converters.Add(__xmlDcNullEnumConv_{e});");
                    }
                    for (int d = 0; d < dictionaries.Count; d++)
                    {
                        w.WriteLine($"__opts.Converters.Add(__xmlDcDictConv_{d});");
                    }
                    w.WriteReturn("__opts");
                }

                string fullContext = contextType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                w.WriteLine($"private static global::System.Lazy<{fullContext}>? __xmlInfoDefault;");
                w.WriteLine($"public static {fullContext} Default => global::System.Threading.LazyInitializer.EnsureInitialized(ref __xmlInfoDefault, static () => new global::System.Lazy<{fullContext}>(static () => new {fullContext}())).Value;");

                for (int i = 0; i < plans.Count; i++)
                {
                    DcModelPlan plan = plans[i];
                    string modelFqn = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    string infoType = $"global::CoreXml.Serialization.Metadata.XmlTypeInfo<{modelFqn}>";
                    string iStr = i.ToString(CultureInfo.InvariantCulture);

                    // Emit UnsafeAccessors for non-public members / ctors / callbacks
                    EmitDcUnsafeAccessors(w, i, plan);

                    if (collections[plan.Type].Count > 0)
                    {
                        w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency({Literal($"__xmlInfo{iStr}Collections")})");
                        EmitCollectionDynamicDependencies(w, collections[plan.Type]);
                    }

                    w.WriteLine($"private static readonly global::System.Lazy<{infoType}> __xmlInfo{i}Base = new(__xmlInfo{i}CreateBase);");
                    w.WriteLine($"private static readonly global::System.Lazy<{infoType}> __xmlInfo{i} = new(__xmlInfo{i}Create);");
                    using (w.Method($"private static {infoType} __xmlInfo{iStr}CreateBase()"))
                    {
                        string factoryExpr = BuildDcFactoryExpr(i, plan);
                        string onSerializingExpr = BuildDcCallbackExpr(i, "Ser", plan.OnSerializing);
                        string onSerializedExpr = BuildDcCallbackExpr(i, "Serd", plan.OnSerialized);
                        string onDeserializingExpr = BuildDcCallbackExpr(i, "Deser", plan.OnDeserializing);
                        string onDeserializedExpr = BuildDcCallbackExpr(i, "Deserd", plan.OnDeserialized);

                        w.WriteIndented("global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] __props = new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] { ");
                        for (int m = 0; m < plan.Members.Count; m++)
                        {
                            if (m > 0) w.Append(", ");
                            EmitDcPropertyInfoExpr(w, coreAssembly, i, m, plan.Type, plan.Members[m]);
                        }
                        w.AppendLine(" };");

                        w.WriteLine($"var __info = new {infoType}({Literal(plan.WireName)}, {factoryExpr}, __props, {Literal(plan.NamespaceUri)}, {onSerializingExpr}, {onSerializedExpr}, {onDeserializingExpr}, {onDeserializedExpr});");

                        if (plan.IsReference)
                            w.WriteLine("__info = __info.WithIsReference(true);");

                        if (plan.ImplementsExtensibleData)
                        {
                            w.WriteLine("__info = __info.WithExtensionData(typeof(global::System.Runtime.Serialization.ExtensionDataObject), static __o => ((global::System.Runtime.Serialization.IExtensibleDataObject)__o).ExtensionData, static (__o, __v) => ((global::System.Runtime.Serialization.IExtensibleDataObject)__o).ExtensionData = (global::System.Runtime.Serialization.ExtensionDataObject?)__v);");
                        }

                        w.WriteReturn("__info");
                    }

                    using (w.Method($"private static {infoType} __xmlInfo{iStr}Create()"))
                    {
                        w.WriteLine($"var __info = __xmlInfo{i}Base.Value;");

                        var concreteDerived = new List<(string Disc, int Idx)>();
                        var seenDisc = new HashSet<string>(StringComparer.Ordinal);
                        foreach (INamedTypeSymbol derived in plan.DerivedTypes)
                        {
                            if (derived.IsAbstract || derived.TypeKind == TypeKind.Interface)
                                continue;
                            if (!planByType.TryGetValue(derived, out int derivedIdx))
                                continue;
                            string disc = plans[derivedIdx].WireName;
                            if (seenDisc.Add(disc))
                                concreteDerived.Add((disc, derivedIdx));
                        }
                        if (concreteDerived.Count > 0)
                        {
                            w.WriteIndented("__info = __info.WithDerivedTypes(new global::System.Collections.Generic.KeyValuePair<string, global::CoreXml.Serialization.Metadata.XmlTypeInfo>[] { ");
                            for (int d = 0; d < concreteDerived.Count; d++)
                            {
                                if (d > 0) w.Append(", ");
                                w.Append($"new({Literal(concreteDerived[d].Disc)}, __xmlInfo{concreteDerived[d].Idx}Base.Value)");
                            }
                            w.AppendLine(" });");
                        }

                        w.WriteReturn("__info");
                    }
                    w.WriteLine($"public {infoType} {Escape(propNames[i])} => __xmlInfo{i}.Value;");

                    if (collections[plan.Type].Count > 0)
                    {
                        using (w.Method($"private static void __xmlInfo{iStr}Collections()"))
                            EmitCollectionRootingBody(w, collections[plan.Type]);
                    }
                }

                EmitDcFastPaths(w, coreAssembly, module, plans, planByType, fastPathRequests, enums, dictionaries, preserveAllRefs, contextMetadataOnly, supportsUtf8Literals);

                using (w.Method("public override global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type)"))
                {
                    w.WriteThrowIfNull("type");
                    for (int i = 0; i < plans.Count; i++)
                    {
                        string modelFqn = plans[i].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        w.WriteIf($"type == typeof({modelFqn})", $"return __xmlInfo{i.ToString(CultureInfo.InvariantCulture)}.Value;");
                    }
                    w.WriteReturn("null");
                }
            }
        }
        w.Builder.Replace("\r\n", "\n");
        return w.ToString();
    }

    private static bool HasUnsupportedClosedGenericUnsafeAccessor(DcModelPlan plan)
    {
        if (!plan.Type.IsAbstract && plan.Type.TypeKind == TypeKind.Class && plan.Type.IsGenericType)
        {
            IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
            if (paramless is not null && paramless.DeclaredAccessibility != Accessibility.Public)
                return true;
        }
        foreach (DcMemberPlan member in plan.Members)
        {
            if (member.DeclaringType.IsGenericType && (!member.GetterIsPublic || (member.HasSetter && !member.SetterIsPublic)))
                return true;
        }
        foreach (DcCallbackPlan cb in plan.OnSerializing.Concat(plan.OnSerialized).Concat(plan.OnDeserializing).Concat(plan.OnDeserialized))
        {
            if (cb.DeclaringType.IsGenericType && !cb.IsPublic)
                return true;
        }
        return false;
    }

    private static void EmitDcUnsafeAccessors(SourceWriter w, int modelIdx, DcModelPlan plan)
    {
        if (!plan.Type.IsAbstract && plan.Type.TypeKind == TypeKind.Class && !plan.Type.IsGenericType)
        {
            IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
            if (paramless is not null && NeedsDcUnsafeConstructor(plan.Type, paramless))
            {
                string modelFqn = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                w.WriteLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)] private static extern {modelFqn} __xmlDcCtor_{modelIdx}();");
            }
        }

        for (int m = 0; m < plan.Members.Count; m++)
        {
            DcMemberPlan member = plan.Members[m];
            bool isStruct = member.DeclaringType.TypeKind == TypeKind.Struct;
            if (member.DeclaringType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
                continue;
            string declFqn = member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string targetParam = isStruct ? $"ref {declFqn} target" : $"{declFqn} target";
            string typeFqn = member.MemberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (member.IsField)
            {
                if (!member.GetterIsPublic || (member.HasSetter && !member.SetterIsPublic))
                {
                    w.WriteLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = {Literal(member.Symbol.Name)})] private static extern ref {typeFqn} __xmlDcField_{modelIdx}_{m}({targetParam});");
                }
            }
            else if (member.Symbol is IPropertySymbol prop)
            {
                if (!member.GetterIsPublic && prop.GetMethod is not null)
                {
                    w.WriteLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {Literal(prop.GetMethod.Name)})] private static extern {typeFqn} __xmlDcGet_{modelIdx}_{m}({targetParam});");
                }
                if (member.HasSetter && !member.SetterIsPublic && prop.SetMethod is not null)
                {
                    w.WriteLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {Literal(prop.SetMethod.Name)})] private static extern void __xmlDcSet_{modelIdx}_{m}({targetParam}, {typeFqn} value);");
                }
            }
        }

        EmitDcCallbackAccessors(w, modelIdx, "Ser", plan.OnSerializing);
        EmitDcCallbackAccessors(w, modelIdx, "Serd", plan.OnSerialized);
        EmitDcCallbackAccessors(w, modelIdx, "Deser", plan.OnDeserializing);
        EmitDcCallbackAccessors(w, modelIdx, "Deserd", plan.OnDeserialized);
    }

    private static void EmitDcCallbackAccessors(SourceWriter w, int modelIdx, string tag, List<DcCallbackPlan> callbacks)
    {
        for (int c = 0; c < callbacks.Count; c++)
        {
            if (callbacks[c].IsPublic || callbacks[c].DeclaringType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
                continue;
            string declFqn = callbacks[c].DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string targetParam = callbacks[c].DeclaringType.TypeKind == TypeKind.Struct ? $"ref {declFqn} target" : $"{declFqn} target";
            w.WriteLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = {Literal(callbacks[c].Method.Name)})] private static extern void __xmlDcCb_{tag}_{modelIdx}_{c}({targetParam}, global::System.Runtime.Serialization.StreamingContext context);");
        }
    }

    private static string BuildDcFactoryExpr(int modelIdx, DcModelPlan plan)
    {
        if (plan.Type.IsAbstract || plan.Type.TypeKind == TypeKind.Interface)
            return "null";
        string modelFqn = plan.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (plan.Type.TypeKind == TypeKind.Struct)
            return $"static () => default({modelFqn})";
        IMethodSymbol? paramless = plan.Type.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        if (paramless is not null && !NeedsDcUnsafeConstructor(plan.Type, paramless))
            return $"static () => new {modelFqn}()";
        if (paramless is not null && !plan.Type.IsGenericType)
            return string.Create(CultureInfo.InvariantCulture, $"static () => __xmlDcCtor_{modelIdx}()");
        return $"static () => ({modelFqn})global::System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof({modelFqn}))";
    }

    private static string BuildDcCallbackExpr(int modelIdx, string tag, List<DcCallbackPlan> callbacks)
    {
        if (callbacks.Count == 0)
            return "null";
        var sb = new StringBuilder("static __o => { var __ctx = default(global::System.Runtime.Serialization.StreamingContext); ");
        for (int c = 0; c < callbacks.Count; c++)
        {
            string declFqn = callbacks[c].DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            bool isStruct = callbacks[c].DeclaringType.TypeKind == TypeKind.Struct;
            if (callbacks[c].IsPublic)
            {
                if (isStruct)
                    sb.Append("global::System.Runtime.CompilerServices.Unsafe.Unbox<").Append(declFqn).Append(">(__o).").Append(Escape(callbacks[c].Method.Name)).Append("(__ctx); ");
                else
                    sb.Append("((").Append(declFqn).Append(")__o).").Append(Escape(callbacks[c].Method.Name)).Append("(__ctx); ");
            }
            else
            {
                if (isStruct)
                    sb.Append("__xmlDcCb_").Append(tag).Append('_').Append(modelIdx).Append('_').Append(c).Append("(ref global::System.Runtime.CompilerServices.Unsafe.Unbox<").Append(declFqn).Append(">(__o), __ctx); ");
                else
                    sb.Append("__xmlDcCb_").Append(tag).Append('_').Append(modelIdx).Append('_').Append(c).Append("((").Append(declFqn).Append(")__o, __ctx); ");
            }
        }
        sb.Append('}');
        return sb.ToString();
    }

    private static void EmitDcPropertyInfoExpr(SourceWriter w, IAssemblySymbol coreAssembly, int modelIdx, int memberIdx, INamedTypeSymbol ownerType, DcMemberPlan member)
    {
        string declFqn = member.DeclaringType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string typeFqn = member.MemberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string castTypeFqn = member.MemberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
        bool isStruct = member.DeclaringType.TypeKind == TypeKind.Struct;
        bool isNullableVal = member.MemberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        bool canBeNull = !member.MemberType.IsValueType || isNullableVal;
        string targetArg = isStruct
            ? $"ref global::System.Runtime.CompilerServices.Unsafe.Unbox<{declFqn}>(__o)"
            : $"({declFqn})__o";
        string targetAccess = isStruct
            ? $"global::System.Runtime.CompilerServices.Unsafe.Unbox<{declFqn}>(__o)"
            : $"(({declFqn})__o)";

        string getExpr;
        string setExpr;
        if (member.IsField)
        {
            if (member.GetterIsPublic)
                getExpr = $"static __o => {targetAccess}.{Escape(member.Symbol.Name)}";
            else
                getExpr = string.Create(CultureInfo.InvariantCulture, $"static __o => __xmlDcField_{modelIdx}_{memberIdx}({targetArg})");

            if (!member.HasSetter)
                setExpr = "null";
            else if (member.SetterIsPublic)
                setExpr = $"static (__o, __v) => {targetAccess}.{Escape(member.Symbol.Name)} = ({castTypeFqn})__v!";
            else
                setExpr = string.Create(CultureInfo.InvariantCulture, $"static (__o, __v) => __xmlDcField_{modelIdx}_{memberIdx}({targetArg}) = ({typeFqn})__v!");
        }
        else
        {
            if (member.GetterIsPublic)
                getExpr = $"static __o => {targetAccess}.{Escape(member.Symbol.Name)}";
            else
                getExpr = string.Create(CultureInfo.InvariantCulture, $"static __o => __xmlDcGet_{modelIdx}_{memberIdx}({targetArg})");

            if (!member.HasSetter)
                setExpr = "null";
            else if (member.SetterIsPublic)
                setExpr = $"static (__o, __v) => {targetAccess}.{Escape(member.Symbol.Name)} = ({castTypeFqn})__v!";
            else
                setExpr = string.Create(CultureInfo.InvariantCulture, $"static (__o, __v) => __xmlDcSet_{modelIdx}_{memberIdx}({targetArg}, ({typeFqn})__v!)");
        }

        bool isNonScalarStruct = member.MemberType.IsValueType && !isNullableVal &&
                                 !IsScalar(coreAssembly, member.MemberType);

        string shouldSerializeExpr = "null";
        string ignoreCondExpr;
        if (!member.EmitDefaultValue && isNonScalarStruct)
        {
            shouldSerializeExpr = $"static (_, __v) => __v is not null && !global::System.Collections.Generic.EqualityComparer<{typeFqn}>.Default.Equals(({typeFqn})__v, default)";
            ignoreCondExpr = "global::CoreXml.Serialization.XmlIgnoreCondition.Never";
        }
        else
        {
            ignoreCondExpr = member.EmitDefaultValue
                ? "global::CoreXml.Serialization.XmlIgnoreCondition.Never"
                : "global::CoreXml.Serialization.XmlIgnoreCondition.WhenWritingDefault";
        }

        bool isGetNullable = canBeNull && MemberNullable(member.Symbol, member.MemberType, output: true, ownerType);
        bool isSetNullable = canBeNull && MemberNullable(member.Symbol, member.MemberType, output: false, ownerType);

        w.Append($"new global::CoreXml.Serialization.Metadata.XmlPropertyInfo({Literal(member.WireName)}, typeof({typeFqn}), {getExpr}, {setExpr}, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, {Literal(member.NamespaceUri)}, {(member.IsRequired ? "true" : "false")}, {memberIdx}, {shouldSerializeExpr}, {(isGetNullable ? "true" : "false")}, {(isSetNullable ? "true" : "false")}, {ignoreCondExpr})");

        if (member.CollectionItemName is not null)
        {
            w.Append($".WithCollectionItem({Literal(member.CollectionItemName)}, {Literal(member.CollectionItemNamespace ?? string.Empty)})");
        }
    }

    private static List<DcMemberPlan> DiscoverDcMembers(INamedTypeSymbol type)
    {
        var hierarchy = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType; cur = cur.BaseType)
            hierarchy.Add(cur);
        hierarchy.Reverse();

        var all = new List<DcMemberPlan>();
        foreach (INamedTypeSymbol declaring in hierarchy)
        {
            bool hasDc = HasAttribute(declaring, DcAttrName);
            string declaringNs = GetDcNamespace(declaring);
            var level = new List<DcMemberPlan>();

            foreach (ISymbol member in declaring.GetMembers())
            {
                if (member.IsStatic || member.IsImplicitlyDeclared)
                    continue;

                if (member is IPropertySymbol prop)
                {
                    if (prop.IsIndexer || prop.GetMethod is null || prop.IsOverride)
                        continue;

                    AttributeData? dm = FindAttribute(prop, DmAttrName);
                    if (hasDc)
                    {
                        if (dm is null) continue;
                    }
                    else
                    {
                        if (HasAttribute(prop, IgnoreDmAttrName)) continue;
                        if (prop.DeclaredAccessibility != Accessibility.Public ||
                            prop.GetMethod.DeclaredAccessibility != Accessibility.Public ||
                            prop.SetMethod is not { DeclaredAccessibility: Accessibility.Public })
                            continue;
                        if (string.Equals(prop.Name, "ExtensionData", StringComparison.Ordinal) &&
                            string.Equals(prop.Type.ToDisplayString(), "System.Runtime.Serialization.ExtensionDataObject", StringComparison.Ordinal))
                            continue;
                    }

                    string wireName = XmlNameCharacters.EncodeLocalName(GetNamedString(dm, "Name") is { Length: > 0 } n ? n : prop.Name);
                    int dcOrder = GetNamedInt(dm, "Order", -1);
                    bool emitDefault = GetNamedBool(dm, "EmitDefaultValue", true);
                    bool isRequired = GetNamedBool(dm, "IsRequired", false) || prop.IsRequired;
                    string? itemName = null;
                    string? itemNs = null;
                    if (TryGetDcCollectionItemType(prop.Type, out ITypeSymbol? colItem))
                        (itemName, itemNs) = GetDcCollectionItemInfo(prop.Type, colItem!);

                    level.Add(new DcMemberPlan
                    {
                        Symbol = prop,
                        DeclaringType = declaring,
                        MemberType = prop.Type,
                        WireName = wireName,
                        NamespaceUri = declaringNs,
                        DcOrder = dcOrder,
                        EmitDefaultValue = emitDefault,
                        IsRequired = isRequired,
                        IsField = false,
                        HasSetter = prop.SetMethod is not null,
                        GetterIsPublic = prop.DeclaredAccessibility == Accessibility.Public && prop.GetMethod.DeclaredAccessibility == Accessibility.Public,
                        SetterIsPublic = prop.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } && prop.DeclaredAccessibility == Accessibility.Public,
                        CollectionItemName = itemName,
                        CollectionItemNamespace = itemNs
                    });
                }
                else if (member is IFieldSymbol field)
                {
                    if (field.IsConst || field.AssociatedSymbol is not null)
                        continue;

                    AttributeData? dm = FindAttribute(field, DmAttrName);
                    if (hasDc)
                    {
                        if (dm is null) continue;
                    }
                    else
                    {
                        if (HasAttribute(field, IgnoreDmAttrName) || HasAttribute(field, "System.NonSerializedAttribute"))
                            continue;
                        if (field.DeclaredAccessibility != Accessibility.Public || field.IsReadOnly)
                            continue;
                    }

                    string wireName = XmlNameCharacters.EncodeLocalName(GetNamedString(dm, "Name") is { Length: > 0 } n ? n : field.Name);
                    int dcOrder = GetNamedInt(dm, "Order", -1);
                    bool emitDefault = GetNamedBool(dm, "EmitDefaultValue", true);
                    bool isRequired = GetNamedBool(dm, "IsRequired", false) || field.IsRequired;
                    string? itemName = null;
                    string? itemNs = null;
                    if (TryGetDcCollectionItemType(field.Type, out ITypeSymbol? colItem))
                        (itemName, itemNs) = GetDcCollectionItemInfo(field.Type, colItem!);

                    level.Add(new DcMemberPlan
                    {
                        Symbol = field,
                        DeclaringType = declaring,
                        MemberType = field.Type,
                        WireName = wireName,
                        NamespaceUri = declaringNs,
                        DcOrder = dcOrder,
                        EmitDefaultValue = emitDefault,
                        IsRequired = isRequired,
                        IsField = true,
                        HasSetter = !field.IsReadOnly,
                        GetterIsPublic = field.DeclaredAccessibility == Accessibility.Public,
                        SetterIsPublic = field.DeclaredAccessibility == Accessibility.Public && !field.IsReadOnly,
                        CollectionItemName = itemName,
                        CollectionItemNamespace = itemNs
                    });
                }
            }

            level.Sort(static (a, b) =>
            {
                int cmp = a.DcOrder.CompareTo(b.DcOrder);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.WireName, b.WireName);
            });
            all.AddRange(level);
        }
        return all;
    }

    private static List<INamedTypeSymbol> DiscoverDcKnownTypes(INamedTypeSymbol baseType)
    {
        var result = new List<INamedTypeSymbol>();
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { baseType };
        var queue = new Queue<INamedTypeSymbol>();

        void Scan(INamedTypeSymbol t)
        {
            foreach (AttributeData attr in t.GetAttributes())
            {
                if (!string.Equals(attr.AttributeClass?.ToDisplayString(), KnownTypeAttrName, StringComparison.Ordinal))
                    continue;
                if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is INamedTypeSymbol candidate)
                {
                    if (!SymbolEqualityComparer.Default.Equals(candidate, baseType) &&
                        IsAssignableToSymbol(candidate, baseType) &&
                        visited.Add(candidate))
                    {
                        result.Add(candidate);
                        queue.Enqueue(candidate);
                    }
                }
            }
        }

        Scan(baseType);
        while (queue.Count > 0)
            Scan(queue.Dequeue());
        return result;
    }

    private static List<DcCallbackPlan> DiscoverDcCallbacks(INamedTypeSymbol type, string attrFullName)
    {
        var hierarchy = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType; cur = cur.BaseType)
            hierarchy.Add(cur);
        hierarchy.Reverse();

        var result = new List<DcCallbackPlan>();
        foreach (INamedTypeSymbol cur in hierarchy)
        {
            foreach (IMethodSymbol method in cur.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.IsStatic || method.MethodKind != MethodKind.Ordinary)
                    continue;
                if (!HasAttribute(method, attrFullName))
                    continue;
                if (method.ReturnsVoid && method.Parameters.Length == 1 &&
                    string.Equals(method.Parameters[0].Type.ToDisplayString(), "System.Runtime.Serialization.StreamingContext", StringComparison.Ordinal))
                {
                    result.Add(new DcCallbackPlan
                    {
                        Method = method,
                        DeclaringType = cur,
                        IsPublic = method.DeclaredAccessibility == Accessibility.Public
                    });
                }
            }
        }
        return result;
    }

    private static bool ResolveDcIsReference(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            AttributeData? dc = FindAttribute(cur, DcAttrName);
            if (dc is not null)
            {
                foreach (KeyValuePair<string, TypedConstant> arg in dc.NamedArguments)
                {
                    if (string.Equals(arg.Key, "IsReference", StringComparison.Ordinal) && arg.Value.Value is bool b)
                        return b;
                }
            }
        }
        return false;
    }

    private static string GetDcNamespace(ITypeSymbol type)
    {
        ITypeSymbol actual = UnwrapDcNullable(type);
        if (TryGetDcPrimitiveWireName(actual, out _, out string primNs))
            return primNs;

        if (actual is INamedTypeSymbol named)
        {
            AttributeData? cdc = FindAttribute(named, CollectionDcAttrName);
            if (cdc is not null)
            {
                if (TryGetNamedString(cdc, "Namespace", out string? cdcNs))
                    return cdcNs ?? string.Empty;
                return GetDcDefaultClrNamespace(named);
            }

            AttributeData? dc = FindAttribute(named, DcAttrName);
            if (dc is not null)
            {
                if (TryGetNamedString(dc, "Namespace", out string? dcNs))
                    return dcNs ?? string.Empty;
                return GetDcDefaultClrNamespace(named);
            }

            if (TryGetDcDictionaryTypes(named, out _, out _))
                return DcArraysNs;
        }

        if (TryGetDcCollectionItemType(actual, out ITypeSymbol? itemType))
        {
            if (IsDcNullable(itemType!))
                return DcSystemNs;
            if (TryGetDcPrimitiveWireName(itemType!, out _, out _))
                return DcArraysNs;
            return GetDcNamespace(itemType!);
        }

        return actual is INamedTypeSymbol n ? GetDcDefaultClrNamespace(n) : DcDefaultNsPrefix;
    }

    private static string GetDcDefaultClrNamespace(INamedTypeSymbol type)
    {
        string clrNs = type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString();
        foreach (AttributeData attr in type.ContainingAssembly.GetAttributes())
        {
            if (!string.Equals(attr.AttributeClass?.ToDisplayString(), ContractNsAttrName, StringComparison.Ordinal))
                continue;
            string? contractNs = attr.ConstructorArguments.Length > 0 ? attr.ConstructorArguments[0].Value as string : null;
            string? attrClrNs = GetNamedString(attr, "ClrNamespace");
            if (contractNs is not null && string.Equals(attrClrNs, clrNs, StringComparison.Ordinal))
                return contractNs;
        }
        return string.Concat(DcDefaultNsPrefix, clrNs);
    }

    private static string GetDcWireName(ITypeSymbol type)
    {
        ITypeSymbol actual = UnwrapDcNullable(type);
        if (TryGetDcPrimitiveWireName(actual, out string primName, out _))
            return primName;

        if (actual is INamedTypeSymbol named)
        {
            AttributeData? cdc = FindAttribute(named, CollectionDcAttrName);
            if (cdc is not null && GetNamedString(cdc, "Name") is { Length: > 0 } cdcName)
                return ExpandDcGenericTemplate(cdcName, named);

            AttributeData? dc = FindAttribute(named, DcAttrName);
            if (dc is not null && GetNamedString(dc, "Name") is { Length: > 0 } dcName)
                return ExpandDcGenericTemplate(dcName, named);

            if (TryGetDcDictionaryTypes(named, out ITypeSymbol? keyType, out ITypeSymbol? valType))
                return string.Concat("ArrayOfKeyValueOf", GetDcGenericToken(keyType!), GetDcGenericToken(valType!));
        }

        if (TryGetDcCollectionItemType(actual, out ITypeSymbol? itemType))
            return string.Concat("ArrayOf", GetDcGenericToken(itemType!));

        return actual is INamedTypeSymbol n ? GetDcDefaultTypeName(n) : XmlNameCharacters.EncodeLocalName(actual.Name);
    }

    private static string GetDcDefaultTypeName(INamedTypeSymbol type)
    {
        string baseName = type.Name;
        if (type.ContainingType is not null)
            baseName = string.Concat(GetDcDefaultTypeName(type.ContainingType), ".", baseName);
        if (!type.IsGenericType)
            return XmlNameCharacters.EncodeLocalName(baseName);

        var sb = new StringBuilder(baseName.Length + type.TypeArguments.Length * 12);
        sb.Append(baseName).Append("Of");
        for (int i = 0; i < type.TypeArguments.Length; i++)
            sb.Append(GetDcGenericToken(type.TypeArguments[i]));
        return XmlNameCharacters.EncodeLocalName(sb.ToString());
    }

    private static string GetDcGenericToken(ITypeSymbol arg)
    {
        if (IsDcNullable(arg))
            return string.Concat("NullableOf", GetDcGenericToken(UnwrapDcNullable(arg)));
        if (TryGetDcPrimitiveWireName(arg, out string prim, out _))
            return prim;
        return GetDcWireName(arg);
    }

    private static string ExpandDcGenericTemplate(string template, INamedTypeSymbol type)
    {
        if (!type.IsGenericType || !template.Contains('{', StringComparison.Ordinal))
            return XmlNameCharacters.EncodeLocalName(template);
        string result = template;
        for (int i = 0; i < type.TypeArguments.Length; i++)
        {
            string placeholder = string.Create(CultureInfo.InvariantCulture, $"{{{i}}}");
            result = result.Replace(placeholder, GetDcGenericToken(type.TypeArguments[i]), StringComparison.Ordinal);
        }
        return XmlNameCharacters.EncodeLocalName(result);
    }

    private static bool TryGetDcPrimitiveWireName(ITypeSymbol type, out string wireName, out string wireNs)
    {
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
        {
            wireName = "base64Binary";
            wireNs = DcSerializationNs;
            return true;
        }
        switch (type.SpecialType)
        {
            case SpecialType.System_String: wireName = "string"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Int32: wireName = "int"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Int64: wireName = "long"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Boolean: wireName = "boolean"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Double: wireName = "double"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Single: wireName = "float"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Decimal: wireName = "decimal"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_DateTime: wireName = "dateTime"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Int16: wireName = "short"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_UInt16: wireName = "unsignedShort"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_UInt32: wireName = "unsignedInt"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_UInt64: wireName = "unsignedLong"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_SByte: wireName = "byte"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Byte: wireName = "unsignedByte"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Char: wireName = "char"; wireNs = DcSerializationNs; return true;
            case SpecialType.System_Object: wireName = "anyType"; wireNs = DcSerializationNs; return true;
        }
        string display = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
        if (string.Equals(display, "System.Guid", StringComparison.Ordinal)) { wireName = "guid"; wireNs = DcSerializationNs; return true; }
        if (string.Equals(display, "System.TimeSpan", StringComparison.Ordinal)) { wireName = "duration"; wireNs = DcSerializationNs; return true; }
        if (string.Equals(display, "System.Uri", StringComparison.Ordinal)) { wireName = "anyURI"; wireNs = DcSerializationNs; return true; }
        if (string.Equals(display, "System.Xml.XmlQualifiedName", StringComparison.Ordinal)) { wireName = "QName"; wireNs = DcSerializationNs; return true; }
        if (string.Equals(display, "System.DateTimeOffset", StringComparison.Ordinal)) { wireName = "DateTimeOffset"; wireNs = DcSystemNs; return true; }
        wireName = string.Empty;
        wireNs = string.Empty;
        return false;
    }

    private static bool TryGetDcDictionaryTypes(ITypeSymbol type, out ITypeSymbol? keyType, out ITypeSymbol? valueType)
    {
        if (type is INamedTypeSymbol named)
        {
            if (named.IsGenericType)
            {
                string orig = named.OriginalDefinition.ToDisplayString();
                if (orig is "System.Collections.Generic.Dictionary<TKey, TValue>"
                    or "System.Collections.Generic.IDictionary<TKey, TValue>"
                    or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"
                    or "System.Collections.Frozen.FrozenDictionary<TKey, TValue>"
                    or "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>")
                {
                    keyType = named.TypeArguments[0];
                    valueType = named.TypeArguments[1];
                    return true;
                }
            }
            foreach (INamedTypeSymbol iface in named.AllInterfaces)
            {
                if (iface.IsGenericType && string.Equals(iface.OriginalDefinition.ToDisplayString(), "System.Collections.Generic.IDictionary<TKey, TValue>", StringComparison.Ordinal))
                {
                    keyType = iface.TypeArguments[0];
                    valueType = iface.TypeArguments[1];
                    return true;
                }
            }
        }
        keyType = null;
        valueType = null;
        return false;
    }

    private static bool TryGetDcCollectionItemType(ITypeSymbol type, out ITypeSymbol? itemType)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            itemType = null;
            return false;
        }
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType &&
            nullableType.TypeArguments[0] is INamedTypeSymbol { IsGenericType: true } underlyingImm &&
            string.Equals(underlyingImm.OriginalDefinition.ToDisplayString(), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal))
        {
            type = underlyingImm;
        }
        if (type is IArrayTypeSymbol arr)
        {
            if (arr.ElementType.SpecialType == SpecialType.System_Byte || arr.Rank != 1)
            {
                itemType = null;
                return false;
            }
            itemType = arr.ElementType;
            return true;
        }
        if (TryGetDcDictionaryTypes(type, out _, out _))
        {
            itemType = null;
            return false;
        }
        if (type is INamedTypeSymbol named)
        {
            if (named.IsGenericType)
            {
                string orig = named.OriginalDefinition.ToDisplayString();
                if (orig is "System.Collections.Generic.List<T>"
                    or "System.Collections.Generic.IList<T>"
                    or "System.Collections.Generic.ICollection<T>"
                    or "System.Collections.Generic.IEnumerable<T>"
                    or "System.Collections.Generic.IReadOnlyList<T>"
                    or "System.Collections.Generic.IReadOnlyCollection<T>"
                    or "System.Collections.Generic.HashSet<T>"
                    or "System.Collections.Generic.ISet<T>"
                    or "System.Collections.Generic.IReadOnlySet<T>"
                    or "System.Collections.Generic.Queue<T>"
                    or "System.Collections.Generic.Stack<T>"
                    or "System.Collections.ObjectModel.Collection<T>"
                    or "System.Collections.ObjectModel.ReadOnlyCollection<T>"
                    or "System.Collections.Frozen.FrozenSet<T>"
                    or "System.Collections.Immutable.ImmutableArray<T>")
                {
                    itemType = named.TypeArguments[0];
                    return true;
                }
            }
            if (HasAttribute(named, CollectionDcAttrName))
            {
                foreach (INamedTypeSymbol iface in named.AllInterfaces)
                {
                    if (iface.IsGenericType && string.Equals(iface.OriginalDefinition.ToDisplayString(), "System.Collections.Generic.IEnumerable<T>", StringComparison.Ordinal))
                    {
                        itemType = iface.TypeArguments[0];
                        return true;
                    }
                }
            }
        }
        itemType = null;
        return false;
    }

    private static (string ItemName, string ItemNs) GetDcCollectionItemInfo(ITypeSymbol collectionType, ITypeSymbol itemType)
    {
        if (collectionType is INamedTypeSymbol named && FindAttribute(named, CollectionDcAttrName) is { } cdc)
        {
            string colNs = TryGetNamedString(cdc, "Namespace", out string? explicitNs)
                ? (explicitNs ?? string.Empty)
                : GetDcDefaultClrNamespace(named);
            string itemName = GetNamedString(cdc, "ItemName") is { Length: > 0 } explicitItem
                ? XmlNameCharacters.EncodeLocalName(explicitItem)
                : GetDcWireName(itemType);
            return (itemName, colNs);
        }
        if (IsDcNullable(itemType))
        {
            ITypeSymbol underlying = UnwrapDcNullable(itemType);
            string itemName = TryGetDcPrimitiveWireName(underlying, out string primName, out _)
                ? primName
                : GetDcWireName(underlying);
            return (itemName, DcSystemNs);
        }
        if (TryGetDcPrimitiveWireName(itemType, out string plainPrimName, out _))
            return (plainPrimName, DcArraysNs);
        return (GetDcWireName(itemType), GetDcNamespace(itemType));
    }

    private static (string EntryName, string KeyName, string ValueName, string Namespace) GetDcDictionaryWireInfo(
        INamedTypeSymbol dictType, ITypeSymbol keyType, ITypeSymbol valType)
    {
        string defaultEntry = string.Concat("KeyValueOf", GetDcGenericToken(keyType), GetDcGenericToken(valType));
        if (FindAttribute(dictType, CollectionDcAttrName) is { } cdc)
        {
            string colNs = TryGetNamedString(cdc, "Namespace", out string? explicitNs)
                ? (explicitNs ?? string.Empty)
                : GetDcDefaultClrNamespace(dictType);
            string entry = GetNamedString(cdc, "ItemName") is { Length: > 0 } e ? XmlNameCharacters.EncodeLocalName(e) : defaultEntry;
            string key = GetNamedString(cdc, "KeyName") is { Length: > 0 } k ? XmlNameCharacters.EncodeLocalName(k) : "Key";
            string val = GetNamedString(cdc, "ValueName") is { Length: > 0 } v ? XmlNameCharacters.EncodeLocalName(v) : "Value";
            return (entry, key, val, colNs);
        }
        return (defaultEntry, "Key", "Value", DcArraysNs);
    }

    private static bool IsDcNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

    private static ITypeSymbol UnwrapDcNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;

    private static bool ContainsGenericParameters(INamedTypeSymbol type)
    {
        if (type.IsUnboundGenericType) return true;
        foreach (ITypeSymbol arg in type.TypeArguments)
        {
            if (arg.TypeKind == TypeKind.TypeParameter) return true;
            if (arg is INamedTypeSymbol nested && ContainsGenericParameters(nested)) return true;
        }
        return false;
    }

    private static bool HasAttribute(ISymbol symbol, string fullName) => FindAttribute(symbol, fullName) is not null;

    private static AttributeData? FindAttribute(ISymbol symbol, string fullName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), fullName, StringComparison.Ordinal))
                return attr;
        }
        return null;
    }

    private static bool TryGetNamedString(AttributeData? attr, string key, out string? value)
    {
        if (attr is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> arg in attr.NamedArguments)
            {
                if (string.Equals(arg.Key, key, StringComparison.Ordinal))
                {
                    value = arg.Value.Value as string;
                    return true;
                }
            }
        }
        value = null;
        return false;
    }

    private static string? GetNamedString(AttributeData? attr, string key) =>
        TryGetNamedString(attr, key, out string? val) ? val : null;

    private static int GetNamedInt(AttributeData? attr, string key, int defaultValue)
    {
        if (attr is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> arg in attr.NamedArguments)
            {
                if (string.Equals(arg.Key, key, StringComparison.Ordinal) && arg.Value.Value is int i)
                    return i;
            }
        }
        return defaultValue;
    }

    private static bool GetNamedBool(AttributeData? attr, string key, bool defaultValue)
    {
        if (attr is not null)
        {
            foreach (KeyValuePair<string, TypedConstant> arg in attr.NamedArguments)
            {
                if (string.Equals(arg.Key, key, StringComparison.Ordinal) && arg.Value.Value is bool b)
                    return b;
            }
        }
        return defaultValue;
    }

    private static bool ImplementsInterface(INamedTypeSymbol type, string interfaceFullName)
    {
        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (string.Equals(iface.ToDisplayString(), interfaceFullName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsAssignableToSymbol(INamedTypeSymbol candidate, INamedTypeSymbol target)
    {
        if (target.TypeKind == TypeKind.Interface)
            return candidate.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, target));
        for (INamedTypeSymbol? cur = candidate.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, target))
                return true;
        }
        return false;
    }
}
