using System.Globalization;
using System.Text;
using System.Text.Xml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.SourceGeneration;

[Generator]
public sealed partial class XmlSerializerGenerator : IIncrementalGenerator
{
    private const string Serializable = "System.Text.Xml.Serialization.XmlSerializableAttribute";
    private const string GenerationOptions = "System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute";
    private const string Root = "System.Text.Xml.Serialization.XmlRootAttribute";
    private const string Element = "System.Text.Xml.Serialization.XmlElementAttribute";
    private const string Attribute = "System.Text.Xml.Serialization.XmlAttributeAttribute";
    private const string Text = "System.Text.Xml.Serialization.XmlTextAttribute";
    private const string Ignore = "System.Text.Xml.Serialization.XmlIgnoreAttribute";
    private const string Required = "System.Text.Xml.Serialization.XmlRequiredAttribute";
    private const string PropertyOrder = "System.Text.Xml.Serialization.XmlPropertyOrderAttribute";
    private const string Constructor = "System.Text.Xml.Serialization.XmlConstructorAttribute";
    private const string ArrayItem = "System.Text.Xml.Serialization.XmlArrayItemAttribute";
    private const string Include = "System.Text.Xml.Serialization.XmlIncludeAttribute";
    private const string ImmutableSortedSetPrefix = "global::System.Collections.Immutable.ImmutableSortedSet<";
    private const string ImmutableArrayPrefix = "global::System.Collections.Immutable.ImmutableArray<";
    private static readonly string[] s_reservedContextMembers = ["GetTypeInfo", "Default", "get_Default", "__xmlInfoDefault"];
    private static readonly string[] s_xmlOnCallbackNames = ["Serializing", "Serialized", "Deserializing", "Deserialized"];
    private const string ImmutableListPrefix = "global::System.Collections.Immutable.ImmutableList<";
    private const string ImmutableHashSetPrefix = "global::System.Collections.Immutable.ImmutableHashSet<";
    private const string ImmutableQueuePrefix = "global::System.Collections.Immutable.ImmutableQueue<";
    private const string ImmutableStackPrefix = "global::System.Collections.Immutable.ImmutableStack<";
    private const string ImmutableSortedDictionaryPrefix = "global::System.Collections.Immutable.ImmutableSortedDictionary<";
    private const string ImmutableDictionaryPrefix = "global::System.Collections.Immutable.ImmutableDictionary<";
    private static readonly DiagnosticDescriptor InvalidContext = new("STXG001", "Invalid XML serializer context", "{0}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor UnsupportedModel = new("STXG002", "Unsupported XML model", "Type '{0}' is unsupported: {1}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidPropertyName = new("STXG003", "Invalid generated XML metadata member", "{0}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidGenerationMode = new("STXG004", "Invalid XML generation mode", "{0}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly SymbolDisplayFormat NullableFullyQualifiedFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    private static readonly DiagnosticDescriptor InvalidRuntimeSetting = new("STXG005", "Invalid XML generated runtime setting", "{0}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor AmbiguousUnion = new("STXG006", "Ambiguous XML union contract", "Union '{0}' has an ambiguous XML contract: {1}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidClosedHierarchy = new("STXG007", "Invalid closed hierarchy polymorphism", "Type '{0}' has invalid closed hierarchy polymorphism: {1}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor RedundantClosedInference = new("STXG008", "Redundant closed hierarchy inference", "Type '{0}' enables InferClosedTypePolymorphism alongside explicit derived-type registrations; explicit registrations replace closed-hierarchy inference", "System.Text.Xml", DiagnosticSeverity.Warning, true);
    private static readonly DiagnosticDescriptor InvalidOpenGenericDerived = new("STXG009", "Invalid open generic derived type", "Type '{0}' has an invalid open generic derived type registration: {1}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    private readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, System.Collections.Generic.IEnumerable<T>
        where T : IEquatable<T>
    {
        public static readonly EquatableArray<T> Empty = new(Array.Empty<T>());
        private readonly T[]? _items;

        public EquatableArray(T[]? items) => _items = items;
        public T[] Items => _items ?? Array.Empty<T>();
        public bool IsEmpty => _items is null || _items.Length == 0;
        public int Length => _items?.Length ?? 0;

        public bool Equals(EquatableArray<T> other)
        {
            var left = Items;
            var right = other.Items;
            if (ReferenceEquals(left, right)) return true;
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!left[i].Equals(right[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var items = Items;
            var hash = new HashCode();
            for (int i = 0; i < items.Length; i++)
                hash.Add(items[i]);
            return hash.ToHashCode();
        }

        public System.Collections.Generic.IEnumerator<T> GetEnumerator() => ((System.Collections.Generic.IEnumerable<T>)Items).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => Items.GetEnumerator();
    }

    private readonly record struct DiagnosticRecord(
        string DescriptorId,
        string Arg0,
        string? Arg1,
        int SyntaxTreeIndex,
        Microsoft.CodeAnalysis.Text.TextSpan Span,
        string? MetadataAssemblyName,
        string? MetadataTypeName);

    private sealed record ContextSourceOutput(string HintName, string SourceText);

    private sealed record ContextResult(
        string? HintName,
        string? SourceText,
        EquatableArray<DiagnosticRecord> Diagnostics);

    private sealed class DiagnosticBag
    {
        private readonly Compilation _compilation;
        public readonly List<DiagnosticRecord> Items = new();

        public DiagnosticBag(Compilation compilation) => _compilation = compilation;

        public void Report(DiagnosticDescriptor descriptor, Location? location, string arg0, string? arg1 = null, INamedTypeSymbol? metadataTarget = null)
        {
            int treeIndex = -1;
            Microsoft.CodeAnalysis.Text.TextSpan span = default;
            string? metadataAssemblyName = null;
            string? metadataTypeName = null;
            if (location?.SourceTree is { } tree)
            {
                treeIndex = CompilationSymbolCache.Get(_compilation).GetSyntaxTreeIndex(tree);
                span = location.SourceSpan;
            }
            else if (location is { IsInMetadata: true } && metadataTarget is not null)
            {
                metadataAssemblyName = metadataTarget.ContainingAssembly.Identity.Name;
                metadataTypeName = MetadataFullName(metadataTarget);
            }
            Items.Add(new DiagnosticRecord(descriptor.Id, arg0, arg1, treeIndex, span, metadataAssemblyName, metadataTypeName));
        }

        private static string MetadataFullName(INamedTypeSymbol symbol)
        {
            var sb = new StringBuilder();
            Append(sb, symbol);
            return sb.ToString();

            static void Append(StringBuilder sb, INamedTypeSymbol current)
            {
                if (current.ContainingType is not null)
                {
                    Append(sb, current.ContainingType);
                    sb.Append('+');
                }
                else if (current.ContainingNamespace is { IsGlobalNamespace: false })
                {
                    sb.Append(current.ContainingNamespace.ToDisplayString()).Append('.');
                }
                sb.Append(current.MetadataName);
            }
        }
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var serializableResults = context.SyntaxProvider.ForAttributeWithMetadataName(
            Serializable,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (ctx, ct) => TransformSerializable(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!);

        var optionsOnlyResults = context.SyntaxProvider.ForAttributeWithMetadataName(
            GenerationOptions,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (ctx, ct) => TransformOptionsOnly(ctx, ct))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!);

        var sources = serializableResults
            .Where(static r => r.SourceText is not null)
            .Select(static (r, _) => new ContextSourceOutput(r.HintName!, r.SourceText!));
        context.RegisterSourceOutput(sources,
            static (spc, item) => spc.AddSource(item.HintName, item.SourceText));

        var serializableDiagnostics = serializableResults
            .Where(static r => !r.Diagnostics.IsEmpty)
            .Select(static (r, _) => r.Diagnostics);
        context.RegisterSourceOutput(serializableDiagnostics.Combine(context.CompilationProvider),
            static (spc, pair) => ReportDiagnostics(spc, pair.Left, pair.Right));

        var optionsDiagnostics = optionsOnlyResults
            .Where(static r => !r.Diagnostics.IsEmpty)
            .Select(static (r, _) => r.Diagnostics);
        context.RegisterSourceOutput(optionsDiagnostics.Combine(context.CompilationProvider),
            static (spc, pair) => ReportDiagnostics(spc, pair.Left, pair.Right));
    }

    private static void ReportDiagnostics(SourceProductionContext spc, EquatableArray<DiagnosticRecord> diagnostics, Compilation compilation)
    {
        IReadOnlyList<SyntaxTree>? trees = null;
        foreach (var d in diagnostics)
        {
            var descriptor = d.DescriptorId switch
            {
                "STXG001" => InvalidContext,
                "STXG002" => UnsupportedModel,
                "STXG003" => InvalidPropertyName,
                "STXG004" => InvalidGenerationMode,
                "STXG005" => InvalidRuntimeSetting,
                "STXG006" => AmbiguousUnion,
                "STXG007" => InvalidClosedHierarchy,
                "STXG008" => RedundantClosedInference,
                "STXG009" => InvalidOpenGenericDerived,
                "STXG010" => InvalidEnumWireName,
                "STXG011" => AmbiguousChoice,
                _ => InvalidContext
            };
            Location loc;
            if (d.SyntaxTreeIndex >= 0)
            {
                trees ??= compilation.SyntaxTrees as IReadOnlyList<SyntaxTree> ?? compilation.SyntaxTrees.ToArray();
                loc = d.SyntaxTreeIndex < trees.Count
                    ? Location.Create(trees[d.SyntaxTreeIndex], d.Span)
                    : Location.None;
            }
            else if (d.MetadataAssemblyName is not null && d.MetadataTypeName is not null)
            {
                loc = compilation.SourceModule.ReferencedAssemblySymbols
                    .FirstOrDefault(a => string.Equals(a.Identity.Name, d.MetadataAssemblyName, StringComparison.Ordinal))
                    ?.GetTypeByMetadataName(d.MetadataTypeName)
                    ?.Locations.FirstOrDefault() ?? Location.None;
            }
            else
            {
                loc = Location.None;
            }
            spc.ReportDiagnostic(d.Arg1 is null
                ? Diagnostic.Create(descriptor, loc, d.Arg0)
                : Diagnostic.Create(descriptor, loc, d.Arg0, d.Arg1));
        }
    }

    private static bool TryResolveCoreContracts(
        Compilation compilation,
        out IAssemblySymbol coreAssembly,
        out INamedTypeSymbol contextContract,
        out INamedTypeSymbol registrationContract,
        out INamedTypeSymbol settingsContract) =>
        CompilationSymbolCache.Get(compilation).TryGetCoreContracts(
            out coreAssembly, out contextContract, out registrationContract, out settingsContract);

    private static ClassDeclarationSyntax? FirstAttributeDeclaration(INamedTypeSymbol type, INamedTypeSymbol contract, CancellationToken cancellationToken)
    {
        var attrs = type.GetAttributes();
        var matchingRefs = new List<SyntaxReference>(attrs.Length);
        for (int i = 0; i < attrs.Length; i++)
        {
            var attr = attrs[i];
            if (attr.ApplicationSyntaxReference is { } appRef &&
                SymbolEqualityComparer.Default.Equals(attr.AttributeClass, contract))
            {
                matchingRefs.Add(appRef);
            }
        }
        if (matchingRefs.Count == 0)
            return null;

        foreach (var syntaxRef in type.DeclaringSyntaxReferences)
        {
            bool treeHasAttr = false;
            for (int i = 0; i < matchingRefs.Count; i++)
            {
                if (matchingRefs[i].SyntaxTree == syntaxRef.SyntaxTree)
                {
                    treeHasAttr = true;
                    break;
                }
            }
            if (!treeHasAttr)
                continue;
            if (syntaxRef.GetSyntax(cancellationToken) is ClassDeclarationSyntax decl)
            {
                for (int i = 0; i < matchingRefs.Count; i++)
                {
                    if (matchingRefs[i].SyntaxTree == syntaxRef.SyntaxTree &&
                        decl.Span.Contains(matchingRefs[i].Span))
                        return decl;
                }
            }
        }
        return null;
    }

    private static ContextResult? TransformOptionsOnly(GeneratorAttributeSyntaxContext ctx, CancellationToken cancellationToken)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type) return null;
        var compilation = ctx.SemanticModel.Compilation;
        if (!TryResolveCoreContracts(compilation, out var coreAssembly, out _, out var registrationContract, out var settingsContract))
            return null;
        var attributes = type.GetAttributes();
        if (attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, registrationContract)))
            return null;
        var settings = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, settingsContract)).ToArray();
        if (settings.Length == 0) return null;
        var firstDecl = FirstAttributeDeclaration(type, settingsContract, cancellationToken);
        if (firstDecl is null || firstDecl != ctx.TargetNode) return null;

        var diagnostics = new DiagnosticBag(compilation);
        var declaration = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken)).OfType<ClassDeclarationSyntax>().First();
        var binding = (Model: compilation.GetSemanticModel(declaration.SyntaxTree), Position: declaration.Identifier.SpanStart);
        _ = GenerationModes(settings, Array.Empty<AttributeData>(), diagnostics, cancellationToken);
        if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings, cancellationToken))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        _ = RuntimeSettings(settings, diagnostics, cancellationToken);
        return diagnostics.Items.Count == 0 ? null : new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
    }

    private static ContextResult? TransformSerializable(GeneratorAttributeSyntaxContext ctx, CancellationToken cancellationToken)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type) return null;
        var compilation = ctx.SemanticModel.Compilation;
        if (!TryResolveCoreContracts(compilation, out var coreAssembly, out var contextContract, out var registrationContract, out var settingsContract))
            return null;
        var attributes = type.GetAttributes();
        var registrations = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, registrationContract)).ToArray();
        if (registrations.Length == 0) return null;
        var firstDecl = FirstAttributeDeclaration(type, registrationContract, cancellationToken);
        if (firstDecl is null || firstDecl != ctx.TargetNode) return null;

        var module = compilation.SourceModule;
        var diagnostics = new DiagnosticBag(compilation);
        var settings = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, settingsContract)).ToArray();
        var modes = GenerationModes(settings, registrations, diagnostics, cancellationToken);
        var declaration = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken)).OfType<ClassDeclarationSyntax>().First();
        var binding = (Model: compilation.GetSemanticModel(declaration.SyntaxTree), Position: declaration.Identifier.SpanStart);
        if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings, cancellationToken))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var defaults = RuntimeSettings(settings, diagnostics, cancellationToken);
        if (modes is null || defaults is null)
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        if (type.ContainingType is not null || type.TypeParameters.Length != 0 || type.DeclaredAccessibility != Accessibility.Public ||
            type.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is not ClassDeclarationSyntax { Modifiers: var mods } || !mods.Any(SyntaxKind.PartialKeyword)) ||
            !SymbolEqualityComparer.Default.Equals(type.BaseType, contextContract) || type.IsAbstract ||
            type.InstanceConstructors.Where(c => c.Parameters.Length == 0).Take(2).Count() != 1)
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(), $"'{type}' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var constructor = type.InstanceConstructors.Single(c => c.Parameters.Length == 0);
        bool setsRequired = constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal));
        if ((!setsRequired && (AllProperties(type).Any(p => p.IsRequired) || AllFields(type).Any(f => f.IsRequired))) ||
            IsErrorObsolete(constructor))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"'{type}' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true).");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var roots = new List<INamedTypeSymbol>();
        var requests = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var invalid = false;
        var structuralRequests = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
        for (int i = 0; i < registrations.Length; i++)
            if (registrations[i].ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol model)
            {
                if (requests.TryGetValue(model, out int previous) && previous != modes[i])
                {
                    ReportModeError(registrations[i], diagnostics, $"Type '{model}' has conflicting effective generation modes. Use the same mode for duplicate registrations.", cancellationToken);
                    invalid = true;
                }
                var structuralArguments = registrations[i].NamedArguments.Where(a => string.Equals(a.Key, "StructuralStruct", StringComparison.Ordinal)).ToArray();
                var structuralSyntax = registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
                int structuralSyntaxCount = structuralSyntax?.ArgumentList?.Arguments.Count(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "StructuralStruct", StringComparison.Ordinal)) ?? 0;
                if (structuralArguments.Length > 1 || structuralSyntaxCount > 1 ||
                    structuralSyntaxCount > structuralArguments.Length ||
                    structuralArguments.Any(a => a.Value.Kind != TypedConstantKind.Primitive ||
                        a.Value.Type?.SpecialType != SpecialType.System_Boolean || a.Value.Value is not bool))
                {
                    diagnostics.Report(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(),
                        model.ToDisplayString(), "StructuralStruct requires exactly one Boolean constant when specified");
                    invalid = true;
                    continue;
                }
                bool structural = structuralArguments.Length == 1 && (bool)structuralArguments[0].Value.Value!;
                if (structuralRequests.TryGetValue(model, out bool previousStructural) && previousStructural != structural)
                {
                    diagnostics.Report(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(),
                        model.ToDisplayString(), "duplicate registrations must use the same StructuralStruct value");
                    invalid = true;
                }
                structuralRequests[model] = structural;
                requests[model] = modes[i];
                roots.Add(model);
            }
            else
            {
                diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(), "XmlSerializable requires a supported model type.");
                invalid = true;
            }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        if (ContextUsesDataContractAttributes(settings))
            return TransformDataContractContext(compilation, coreAssembly, module, type, roots, registrations, settings, defaults, diagnostics, cancellationToken);
        bool contextInferClosed = ContextInfersClosedPolymorphism(settings);
        bool contextPreserveInitOnly = ContextPreservesInitOnlyDefaults(settings);
        int contextPropertyNamingPolicy = settings.SelectMany(setting => setting.NamedArguments)
            .FirstOrDefault(argument => string.Equals(argument.Key, "PropertyNamingPolicy", StringComparison.Ordinal)).Value.Value is int selectedPropPolicy && selectedPropPolicy is >= 1 and <= 6
            ? selectedPropPolicy : 0;
        var closedGenericAllowed = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var models = new List<INamedTypeSymbol>();
        var collections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
        foreach (var model in roots) AddModel(coreAssembly, module, compilation, model, contextInferClosed, models, collections, closedGenericAllowed);
        var validated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            if (!Validate(coreAssembly, module, binding, model, diagnostics, validated, structuralRequests.TryGetValue(model, out bool structural) && structural, contextInferClosed, closedGenericAllowed, contextPreserveInitOnly, contextPropertyNamingPolicy)) { invalid = true; continue; }
            if (UnmappedAttribute(model, coreAssembly) is not { } unmapped) continue;
            if (unmapped.ConstructorArguments.Length == 1 &&
                unmapped.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int policy } && policy is 0 or 1 &&
                model.TypeKind == TypeKind.Class && !IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported) continue;
            diagnostics.Report(UnsupportedModel,
                unmapped.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation() ?? model.Locations.FirstOrDefault(),
                model.ToDisplayString(), "XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", model);
            invalid = true;
        }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        // Preserve admission diagnostics before checking emitted identities.
        foreach (var model in models)
            if (!CanEmitMetadata(coreAssembly, module, binding, model, contextInferClosed, structuralRequests.TryGetValue(model, out bool sMeta) && sMeta, contextPreserveInitOnly))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(),
                    model.ToDisplayString(), "model metadata cannot be emitted with the expected globally bound identities", model);
                invalid = true;
            }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        int dictionaryKeyPolicy = settings.SelectMany(setting => setting.NamedArguments)
            .FirstOrDefault(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal)).Value.Value is int selectedPolicy ? selectedPolicy : 0;
        if ((defaults.Length != 0 || GeneratesOptionsConstructor(type, cancellationToken)) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlSerializerOptions") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "UnmappedMemberHandling", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlUnmappedMemberHandling") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DefaultIgnoreCondition", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.XmlIgnoreCondition") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal) && argument.Value.Value is int policy && policy != 0)) &&
            !CanEmitDictionaryKeyPolicy(coreAssembly, binding, dictionaryKeyPolicy) ||
            contextPropertyNamingPolicy != 0 && !CanEmitPropertyNamingPolicy(coreAssembly, binding, contextPropertyNamingPolicy))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit generated options with the expected globally bound Core identities.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var names = PropertyNames(type, coreAssembly, module, contextInferClosed, contextPreserveInitOnly, structuralRequests, models, registrations, defaults.Length != 0, collections, diagnostics, cancellationToken);
        if (names is null) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        var handlers = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var model in models)
            if (requests.TryGetValue(model, out int mode) && mode == 0 &&
                !IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed) &&
                DirectHandler(coreAssembly, module, binding, model, contextPreserveInitOnly, contextPropertyNamingPolicy) is { } handler)
                handlers.Add(model, handler);
        bool metadataOnly = models.Exists(m => requests.TryGetValue(m, out int mode) && mode != 0);
        bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
        var readModels = ComputeReadSupportedModels(coreAssembly, module, models, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var writeModels = providerShadowed ? new List<INamedTypeSymbol>() : ComputeWriteSupportedModels(coreAssembly, module, models, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (metadataOnly)
        {
            readModels.RemoveAll(m => requests.ContainsKey(m));
            writeModels.RemoveAll(m => requests.ContainsKey(m));
        }
        bool supportsUtf8Literals = ctx.SemanticModel.SyntaxTree.Options is CSharpParseOptions parseOptions &&
            parseOptions.LanguageVersion >= LanguageVersion.CSharp11;
        string? editionGuard = null;
        if (CanBindEditionContract(coreAssembly, binding) &&
            HasFifthEditionOnlyNames(coreAssembly, readModels.Concat(writeModels).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)))
        {
            bool configuredFourth = settings.SelectMany(s => s.NamedArguments)
                .Any(a => string.Equals(a.Key, "XmlEdition", StringComparison.Ordinal) && a.Value.Value is int ed && ed == 4);
            editionGuard = configuredFourth
                ? "Options.XmlEdition == global::System.Text.Xml.Xml10Edition.Fourth || "
                : "Options.XmlEdition != global::System.Text.Xml.Xml10Edition.Fifth || ";
        }
        var source = Generate(coreAssembly, module, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, type, models, names, defaults, collections, structuralRequests, handlers, readModels, writeModels, supportsUtf8Literals, editionGuard, cancellationToken);
        return new ContextResult(SafeHint(type), source, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
    }



    private static bool HasFifthEditionOnlyNames(IAssemblySymbol coreAssembly, IEnumerable<INamedTypeSymbol> models)
    {
        foreach (var m in models)
        {
            if (!XmlNameCharacters.IsFourthEditionNCName(GetRoot(coreAssembly, m))) return true;
            foreach (var p in Properties(m))
            {
                var kind = GetKind(coreAssembly, p);
                if (kind is null or "Text") continue;
                if (!XmlNameCharacters.IsFourthEditionNCName(GetMemberName(coreAssembly, p))) return true;
                if (GetArrayItem(coreAssembly, p, out var arrayItemName, out _) &&
                    arrayItemName is not null &&
                    !XmlNameCharacters.IsFourthEditionNCName(arrayItemName))
                    return true;
            }
        }
        return false;
    }

    private static int[]? GenerationModes(AttributeData[] settings, AttributeData[] registrations, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        bool invalid = false;
        int inherited = 0;
        for (int i = 0; i < settings.Length; i++)
        {
            int mode = ReadMode(settings[i]);
            if (i == 0) inherited = mode;
            else Error(settings[i], "Only one XmlSourceGenerationOptionsAttribute is permitted per class.");
        }
        var modes = new int[registrations.Length];
        for (int i = 0; i < registrations.Length; i++)
        {
            int mode = ReadMode(registrations[i]);
            modes[i] = mode == 0 ? inherited : mode;
        }
        return invalid ? null : modes;

        int ReadMode(AttributeData attribute)
        {
            var argument = attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "GenerationMode", StringComparison.Ordinal));
            if (argument.Key is null) return 0;
            if (argument.Value.Kind != TypedConstantKind.Error && argument.Value.Value is int mode && mode is 0 or 1) return mode;
            Error(attribute, "GenerationMode must be Default or Metadata. Optimized Serialization and unknown modes are not supported.");
            return 0;
        }
        void Error(AttributeData attribute, string message)
        {
            ReportModeError(attribute, diagnostics, message, cancellationToken);
            invalid = true;
        }
    }

    private static void ReportModeError(AttributeData attribute, DiagnosticBag diagnostics, string message, CancellationToken cancellationToken) =>
        diagnostics.Report(InvalidGenerationMode, attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(), message);

    private static readonly string[] s_runtimeSettingNames =
    [
        "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth",
        "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling",
        "PropertyNameCaseInsensitive", "RespectRequiredConstructorParameters",
        "RespectNullableAnnotations", "InferClosedTypePolymorphism", "PreserveInitOnlyPropertyDefaults", "ApplyDefaultValuesOnRead", "DefaultIgnoreCondition", "DictionaryKeyPolicy", "PropertyNamingPolicy",
        "IndentCharacter", "IndentSize", "NewLine", "XmlEdition", "XmlVersion",
    ];

    private static readonly string[] s_knownNamingPolicyNames =
        ["", "CamelCase", "SnakeCaseLower", "SnakeCaseUpper", "KebabCaseLower", "KebabCaseUpper", "PascalCase"];

    private static string? RuntimeSettings(AttributeData[] settings, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        var assignments = new List<string>();
        bool invalid = false;
        foreach (var attribute in settings)
        {
            var attrCore = attribute.AttributeClass?.ContainingAssembly is { } attrAsm ? CoreAssemblyCache.Get(attrAsm) : null;
            foreach (string name in s_runtimeSettingNames)
            {
                var argument = attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.Ordinal));
                if (argument.Key is null && !((string.Equals(name, "XmlEdition", StringComparison.Ordinal) || string.Equals(name, "XmlVersion", StringComparison.Ordinal)) &&
                    attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is AttributeSyntax editionSyntax &&
                    editionSyntax.ArgumentList?.Arguments.Any(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, name, StringComparison.Ordinal)) == true)) continue;
                object? value = argument.Value.Kind is TypedConstantKind.Primitive or TypedConstantKind.Enum ? argument.Value.Value : null;
                string? literal = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" or "RespectRequiredConstructorParameters" or "RespectNullableAnnotations" or "InferClosedTypePolymorphism" or "PreserveInitOnlyPropertyDefaults" or "ApplyDefaultValuesOnRead" => value is bool flag ? flag ? "true" : "false" : null,
                    "IndentCharacter" => argument.Value.Kind == TypedConstantKind.Primitive && value is char character && character is ' ' or '\t' ? SymbolDisplay.FormatLiteral(character, true) : null,
                    "IndentSize" => argument.Value.Kind == TypedConstantKind.Primitive && value is int size && size is >= 0 and <= 127 ? size.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                    "NewLine" => argument.Value.Kind == TypedConstantKind.Primitive && value is string newline && newline is "\n" or "\r\n" ? Literal(newline) : null,
                    "MaxDepth" => value is int depth && depth is >= 1 and <= 1024 ? depth.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                    "MaxCharactersInDocument" or "MaxCharactersFromEntities" => value is long limit && limit > 0 ? limit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L" : null,
                    "XmlEdition" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("System.Text.Xml.Xml10Edition")) &&
                        value is int edition && edition is 4 or 5
                        ? "global::System.Text.Xml.Xml10Edition." + (edition == 4 ? "Fourth" : "Fifth") : null,
                    "XmlVersion" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("System.Text.Xml.XmlVersion")) &&
                        value is int version && version is 0 or 1
                        ? "global::System.Text.Xml.XmlVersion." + (version == 0 ? "Xml10" : "Xml11") : null,
                    "UnmappedMemberHandling" => value is int mode && mode is 0 or 1 ? "global::System.Text.Xml.XmlUnmappedMemberHandling." + (mode == 0 ? "Skip" : "Disallow") : null,
                    "DefaultIgnoreCondition" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("System.Text.Xml.Serialization.XmlIgnoreCondition")) &&
                        value is int condition && condition is 0 or 2 or 3
                        ? "global::System.Text.Xml.Serialization.XmlIgnoreCondition." + (condition == 0 ? "Never" : condition == 2 ? "WhenWritingDefault" : "WhenWritingNull") : null,
                    "DictionaryKeyPolicy" or "PropertyNamingPolicy" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("System.Text.Xml.Serialization.XmlKnownNamingPolicy")) &&
                        value is int policy && policy is >= 0 and <= 6
                        ? policy == 0 ? "" : "global::System.Text.Xml.XmlNamingPolicy." + s_knownNamingPolicyNames[policy]
                        : null,
                    _ => null
                };
                if (literal is not null) { if (literal.Length != 0) assignments.Add(name + " = " + literal); continue; }
                string expected = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" or "RespectRequiredConstructorParameters" or "RespectNullableAnnotations" or "InferClosedTypePolymorphism" or "PreserveInitOnlyPropertyDefaults" or "ApplyDefaultValuesOnRead" => "a Boolean constant",
                    "IndentCharacter" => "a space or horizontal tab character constant",
                    "IndentSize" => "an integer constant from 0 through 127",
                    "NewLine" => "a non-null LF or CRLF string constant",
                    "MaxDepth" => "an integer constant from 1 through 1024",
                    "XmlEdition" => "Fourth (4) or Fifth (5)",
                    "XmlVersion" => "Xml10 (0) or Xml11 (1)",
                    "UnmappedMemberHandling" => "Skip (0) or Disallow (1)",
                    "DefaultIgnoreCondition" => "Never (0), WhenWritingDefault (2) or WhenWritingNull (3)",
                    "DictionaryKeyPolicy" or "PropertyNamingPolicy" => "Unspecified (0), CamelCase (1), SnakeCaseLower (2), SnakeCaseUpper (3), KebabCaseLower (4), KebabCaseUpper (5) or PascalCase (6)",
                    _ => "an integer constant from 1 through 9223372036854775807"
                };
                var syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
                var location = syntax?.ArgumentList?.Arguments.FirstOrDefault(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, name, StringComparison.Ordinal))?.GetLocation() ?? syntax?.GetLocation();
                diagnostics.Report(InvalidRuntimeSetting, location, $"'{name}' must be {expected}.");
                invalid = true;
            }
        }
        foreach (var attribute in settings)
        {
            if (attribute.NamedArguments.Any(a => string.Equals(a.Key, "IgnoreNullValues", StringComparison.Ordinal) && a.Value.Value is true) &&
                attribute.NamedArguments.Any(a => string.Equals(a.Key, "DefaultIgnoreCondition", StringComparison.Ordinal) && a.Value.Value is int condition && condition is 2 or 3))
            {
                diagnostics.Report(InvalidRuntimeSetting, attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(),
                    "IgnoreNullValues=true cannot be combined with a non-Never DefaultIgnoreCondition.");
                invalid = true;
            }
            if (attribute.NamedArguments.Any(a => string.Equals(a.Key, "XmlVersion", StringComparison.Ordinal) && a.Value.Value is 1) &&
                attribute.NamedArguments.Any(a => string.Equals(a.Key, "XmlEdition", StringComparison.Ordinal) && a.Value.Value is 4))
            {
                diagnostics.Report(InvalidRuntimeSetting, attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(),
                    "XmlVersion=Xml11 cannot be combined with XmlEdition=Fourth.");
                invalid = true;
            }
        }
        return invalid ? null : string.Join(", ", assignments);
    }

    private static string[]? PropertyNames(INamedTypeSymbol type, IAssemblySymbol coreAssembly, IModuleSymbol module, bool contextInferClosed, bool contextPreserveInitOnly, Dictionary<INamedTypeSymbol, bool> structuralRequests, List<INamedTypeSymbol> models, AttributeData[] registrations, bool emitsDefaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        var explicitNames = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        bool invalid = false;
        foreach (var registration in registrations)
        {
            var model = (INamedTypeSymbol)registration.ConstructorArguments[0].Value!;
            string name = registration.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "TypeInfoPropertyName", StringComparison.Ordinal)).Value.Value as string ?? model.Name;
            if (explicitNames.TryGetValue(model, out string? previous) && !string.Equals(previous, name, StringComparison.Ordinal))
                Error($"Type '{model}' has conflicting generated property names '{previous}' and '{name}'.", registration);
            else explicitNames[model] = name;
        }
        if (emitsDefaults && (string.Equals(type.Name, "CreateGeneratedOptions", StringComparison.Ordinal) || type.GetMembers("CreateGeneratedOptions").Length != 0))
            Error($"Context '{type}' cannot emit generated runtime settings because 'CreateGeneratedOptions' conflicts with the context name or an existing member. Remove the runtime settings or rename the conflicting declaration.");
        var occupied = new HashSet<string>(StringComparer.Ordinal) { type.Name, "Default", "Options", "get_Default", "get_Options" };
        for (var current = type; current is not null; current = current.BaseType)
            foreach (var member in current.GetMembers())
                if (SymbolEqualityComparer.Default.Equals(current, type) || member.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
                    occupied.Add(member.Name);
        foreach (string name in new[] { "Options", "get_Options" })
            if (type.GetMembers(name).Length != 0)
                Error($"Context '{type}' declares member '{name}' reserved for context-owned options.");
        foreach (string name in Enumerable.Range(0, models.Count).SelectMany(i =>
            {
                var reserved = new List<string>(3) { string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}") };
                if (collections[models[i]].Count != 0)
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Collections"));
                if (!(structuralRequests.TryGetValue(models[i], out bool isStruct) && isStruct) &&
                    IsPolymorphicCandidate(coreAssembly, module, models[i], contextInferClosed))
                {
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Create"));
                }
                CollectModelUnsafeAccessorMemberNames(reserved, i, coreAssembly, module, models[i], isStruct, contextPreserveInitOnly);
                return reserved;
            })
            .Concat(s_reservedContextMembers))
        {
            if (string.Equals(name, type.Name, StringComparison.Ordinal) || type.GetMembers(name).Length != 0)
                Error($"Context '{type}' already declares reserved generated member '{name}'.");
            occupied.Add(name);
        }
        var names = new string[models.Count];
        for (int i = 0; i < models.Count; i++)
        {
            string name = explicitNames.TryGetValue(models[i], out string? custom)
                ? custom
                : (models[i].IsGenericType ? SynthesizeAutoPropertyName(models[i], occupied) : models[i].Name);
            names[i] = name;
            bool identifier = name.Length != 0 && !name.StartsWith('@') && !name.Contains('\\', StringComparison.Ordinal) &&
                !name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) &&
                (SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None);
            if (!identifier || name.StartsWith("__xmlInfo", StringComparison.Ordinal))
                Error($"'{name}' is not an available logical C# metadata-property name.");
            else if (occupied.Contains(name) || occupied.Contains("get_" + name))
                Error($"Generated property '{name}' or its getter conflicts with another context member. Set TypeInfoPropertyName explicitly.");
            occupied.Add(name);
            occupied.Add("get_" + name);
        }
        return invalid ? null : names;

        void Error(string message, AttributeData? registration = null)
        {
            diagnostics.Report(InvalidPropertyName,
                registration?.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation() ?? type.Locations.FirstOrDefault(), message);
            invalid = true;
        }
    }
}
