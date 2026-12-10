using System.Globalization;
using System.Text;
using System.Text.Xml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.SourceGeneration;

[Generator]
public sealed class XmlSerializerGenerator : IIncrementalGenerator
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
                int idx = 0;
                foreach (var candidate in _compilation.SyntaxTrees)
                {
                    if (candidate == tree) { treeIndex = idx; break; }
                    idx++;
                }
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
            transform: static (ctx, _) => TransformSerializable(ctx))
            .Where(static r => r is not null)
            .Select(static (r, _) => r!);

        var optionsOnlyResults = context.SyntaxProvider.ForAttributeWithMetadataName(
            GenerationOptions,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (ctx, _) => TransformOptionsOnly(ctx))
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
        var trees = compilation.SyntaxTrees as IReadOnlyList<SyntaxTree> ?? compilation.SyntaxTrees.ToArray();
        foreach (var d in diagnostics)
        {
            var descriptor = d.DescriptorId switch
            {
                "STXG001" => InvalidContext,
                "STXG002" => UnsupportedModel,
                "STXG003" => InvalidPropertyName,
                "STXG004" => InvalidGenerationMode,
                "STXG005" => InvalidRuntimeSetting,
                _ => InvalidContext
            };
            Location loc;
            if (d.SyntaxTreeIndex >= 0 && d.SyntaxTreeIndex < trees.Count)
            {
                loc = Location.Create(trees[d.SyntaxTreeIndex], d.Span);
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
        out INamedTypeSymbol settingsContract)
    {
        // Referenced dependencies are trusted inputs, not authenticated publishers. Never choose an ambiguous anchor.
        var assemblies = compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => a.GetTypeByMetadataName("System.Text.Xml.XmlSerializer") is { DeclaredAccessibility: Accessibility.Public })
            .Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
        if (assemblies.Length == 1)
        {
            coreAssembly = assemblies[0];
            var cc = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
            var rc = coreAssembly.GetTypeByMetadataName(Serializable);
            var sc = coreAssembly.GetTypeByMetadataName(GenerationOptions);
            if (cc is not null && rc is not null && sc is not null)
            {
                contextContract = cc;
                registrationContract = rc;
                settingsContract = sc;
                return true;
            }
        }
        coreAssembly = null!;
        contextContract = null!;
        registrationContract = null!;
        settingsContract = null!;
        return false;
    }

    private static ClassDeclarationSyntax? FirstAttributeDeclaration(INamedTypeSymbol type, INamedTypeSymbol contract)
    {
        foreach (var syntaxRef in type.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is ClassDeclarationSyntax decl)
            {
                foreach (var attr in type.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, contract) &&
                        attr.ApplicationSyntaxReference?.SyntaxTree == syntaxRef.SyntaxTree &&
                        decl.Span.Contains(attr.ApplicationSyntaxReference.Span))
                        return decl;
                }
            }
        }
        return null;
    }

    private static ContextResult? TransformOptionsOnly(GeneratorAttributeSyntaxContext ctx)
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
        var firstDecl = FirstAttributeDeclaration(type, settingsContract);
        if (firstDecl is null || firstDecl != ctx.TargetNode) return null;

        var diagnostics = new DiagnosticBag(compilation);
        var declaration = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).OfType<ClassDeclarationSyntax>().First();
        var binding = (Model: compilation.GetSemanticModel(declaration.SyntaxTree), Position: declaration.Identifier.SpanStart);
        _ = GenerationModes(settings, Array.Empty<AttributeData>(), diagnostics);
        if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        _ = RuntimeSettings(settings, diagnostics);
        return diagnostics.Items.Count == 0 ? null : new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
    }

    private static ContextResult? TransformSerializable(GeneratorAttributeSyntaxContext ctx)
    {
        if (ctx.TargetSymbol is not INamedTypeSymbol type) return null;
        var compilation = ctx.SemanticModel.Compilation;
        if (!TryResolveCoreContracts(compilation, out var coreAssembly, out var contextContract, out var registrationContract, out var settingsContract))
            return null;
        var attributes = type.GetAttributes();
        var registrations = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, registrationContract)).ToArray();
        if (registrations.Length == 0) return null;
        var firstDecl = FirstAttributeDeclaration(type, registrationContract);
        if (firstDecl is null || firstDecl != ctx.TargetNode) return null;

        var module = compilation.SourceModule;
        var diagnostics = new DiagnosticBag(compilation);
        var settings = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, settingsContract)).ToArray();
        var modes = GenerationModes(settings, registrations, diagnostics);
        var declaration = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).OfType<ClassDeclarationSyntax>().First();
        var binding = (Model: compilation.GetSemanticModel(declaration.SyntaxTree), Position: declaration.Identifier.SpanStart);
        if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var defaults = RuntimeSettings(settings, diagnostics);
        if (modes is null || defaults is null)
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        if (type.ContainingType is not null || type.TypeParameters.Length != 0 || type.DeclaredAccessibility != Accessibility.Public ||
            type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not ClassDeclarationSyntax { Modifiers: var mods } || !mods.Any(SyntaxKind.PartialKeyword)) ||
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
                    ReportModeError(registrations[i], diagnostics, $"Type '{model}' has conflicting effective generation modes. Use the same mode for duplicate registrations.");
                    invalid = true;
                }
                var structuralArguments = registrations[i].NamedArguments.Where(a => string.Equals(a.Key, "StructuralStruct", StringComparison.Ordinal)).ToArray();
                var structuralSyntax = registrations[i].ApplicationSyntaxReference?.GetSyntax() as AttributeSyntax;
                int structuralSyntaxCount = structuralSyntax?.ArgumentList?.Arguments.Count(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, "StructuralStruct", StringComparison.Ordinal)) ?? 0;
                if (structuralArguments.Length > 1 || structuralSyntaxCount > 1 ||
                    structuralSyntaxCount > structuralArguments.Length ||
                    structuralArguments.Any(a => a.Value.Kind != TypedConstantKind.Primitive ||
                        a.Value.Type?.SpecialType != SpecialType.System_Boolean || a.Value.Value is not bool))
                {
                    diagnostics.Report(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                        model.ToDisplayString(), "StructuralStruct requires exactly one Boolean constant when specified");
                    invalid = true;
                    continue;
                }
                bool structural = structuralArguments.Length == 1 && (bool)structuralArguments[0].Value.Value!;
                if (structuralRequests.TryGetValue(model, out bool previousStructural) && previousStructural != structural)
                {
                    diagnostics.Report(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax().GetLocation(),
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
        var models = new List<INamedTypeSymbol>();
        var collections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
        foreach (var model in roots) AddModel(coreAssembly, module, model, models, collections);
        var validated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            if (!Validate(coreAssembly, module, binding, model, diagnostics, validated, structuralRequests.TryGetValue(model, out bool structural) && structural)) { invalid = true; continue; }
            if (UnmappedAttribute(model, coreAssembly) is not { } unmapped) continue;
            if (unmapped.ConstructorArguments.Length == 1 &&
                unmapped.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int policy } && policy is 0 or 1 &&
                model.TypeKind == TypeKind.Class && !IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported) continue;
            diagnostics.Report(UnsupportedModel,
                unmapped.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? model.Locations.FirstOrDefault(),
                model.ToDisplayString(), "XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", model);
            invalid = true;
        }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        // Preserve admission diagnostics before checking emitted identities.
        foreach (var model in models)
            if (!CanEmitMetadata(coreAssembly, module, binding, model))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(),
                    model.ToDisplayString(), "model metadata cannot be emitted with the expected globally bound identities", model);
                invalid = true;
            }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        int dictionaryKeyPolicy = settings.SelectMany(setting => setting.NamedArguments)
            .FirstOrDefault(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal)).Value.Value is int selectedPolicy ? selectedPolicy : 0;
        if ((defaults.Length != 0 || GeneratesOptionsConstructor(type)) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlSerializerOptions") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "UnmappedMemberHandling", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlUnmappedMemberHandling") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DefaultIgnoreCondition", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.XmlIgnoreCondition") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal) && argument.Value.Value is int policy && policy != 0)) &&
            !CanEmitDictionaryKeyPolicy(coreAssembly, binding, dictionaryKeyPolicy))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit generated options with the expected globally bound Core identities.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        }
        var names = PropertyNames(type, models, registrations, defaults.Length != 0, collections, diagnostics);
        if (names is null) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
        var handlers = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var model in models)
            if (requests.TryGetValue(model, out int mode) && mode == 0 &&
                DirectHandler(coreAssembly, module, binding, model) is { } handler)
                handlers.Add(model, handler);
        bool metadataOnly = models.Exists(m => requests.TryGetValue(m, out int mode) && mode != 0);
        bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
        var readModels = ComputeReadSupportedModels(coreAssembly, module, models);
        var writeModels = providerShadowed ? new List<INamedTypeSymbol>() : ComputeWriteSupportedModels(coreAssembly, module, models);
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
        var source = Generate(coreAssembly, module, type, models, names, defaults, collections, structuralRequests, handlers, readModels, writeModels, supportsUtf8Literals, editionGuard);
        return new ContextResult(SafeHint(type) + ".XmlSerializer.g.cs", source, new EquatableArray<DiagnosticRecord>(diagnostics.Items.ToArray()));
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

    private static int[]? GenerationModes(AttributeData[] settings, AttributeData[] registrations, DiagnosticBag diagnostics)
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
            ReportModeError(attribute, diagnostics, message);
            invalid = true;
        }
    }

    private static void ReportModeError(AttributeData attribute, DiagnosticBag diagnostics, string message) =>
        diagnostics.Report(InvalidGenerationMode, attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation(), message);

    private static string? RuntimeSettings(AttributeData[] settings, DiagnosticBag diagnostics)
    {
        var assignments = new List<string>();
        bool invalid = false;
        foreach (var attribute in settings)
            foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive", "RespectRequiredConstructorParameters", "RespectNullableAnnotations", "DefaultIgnoreCondition", "DictionaryKeyPolicy", "IndentCharacter", "IndentSize", "NewLine", "XmlEdition" })
            {
                var argument = attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.Ordinal));
                if (argument.Key is null && !(string.Equals(name, "XmlEdition", StringComparison.Ordinal) &&
                    attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax editionSyntax &&
                    editionSyntax.ArgumentList?.Arguments.Any(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, name, StringComparison.Ordinal)) == true)) continue;
                object? value = argument.Value.Kind is TypedConstantKind.Primitive or TypedConstantKind.Enum ? argument.Value.Value : null;
                string? literal = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" or "RespectRequiredConstructorParameters" or "RespectNullableAnnotations" => value is bool flag ? flag ? "true" : "false" : null,
                    "IndentCharacter" => argument.Value.Kind == TypedConstantKind.Primitive && value is char character && character is ' ' or '\t' ? SymbolDisplay.FormatLiteral(character, true) : null,
                    "IndentSize" => argument.Value.Kind == TypedConstantKind.Primitive && value is int size && size is >= 0 and <= 127 ? size.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                    "NewLine" => argument.Value.Kind == TypedConstantKind.Primitive && value is string newline && newline is "\n" or "\r\n" ? Literal(newline) : null,
                    "MaxDepth" => value is int depth && depth is >= 1 and <= 1024 ? depth.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                    "MaxCharactersInDocument" or "MaxCharactersFromEntities" => value is long limit && limit > 0 ? limit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L" : null,
                    "XmlEdition" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attribute.AttributeClass?.ContainingAssembly.GetTypeByMetadataName("System.Text.Xml.Xml10Edition")) &&
                        value is int edition && edition is 4 or 5
                        ? "global::System.Text.Xml.Xml10Edition." + (edition == 4 ? "Fourth" : "Fifth") : null,
                    "UnmappedMemberHandling" => value is int mode && mode is 0 or 1 ? "global::System.Text.Xml.XmlUnmappedMemberHandling." + (mode == 0 ? "Skip" : "Disallow") : null,
                    "DefaultIgnoreCondition" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attribute.AttributeClass?.ContainingAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlIgnoreCondition")) &&
                        value is int condition && condition is 0 or 2 or 3
                        ? "global::System.Text.Xml.Serialization.XmlIgnoreCondition." + (condition == 0 ? "Never" : condition == 2 ? "WhenWritingDefault" : "WhenWritingNull") : null,
                    "DictionaryKeyPolicy" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attribute.AttributeClass?.ContainingAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlKnownNamingPolicy")) &&
                        value is int policy && policy is >= 0 and <= 5
                        ? policy == 0 ? "" : "global::System.Text.Xml.XmlNamingPolicy." + new[] { "", "CamelCase", "SnakeCaseLower", "SnakeCaseUpper", "KebabCaseLower", "KebabCaseUpper" }[policy]
                        : null,
                    _ => null
                };
                if (literal is not null) { if (literal.Length != 0) assignments.Add(name + " = " + literal); continue; }
                string expected = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" or "RespectRequiredConstructorParameters" or "RespectNullableAnnotations" => "a Boolean constant",
                    "IndentCharacter" => "a space or horizontal tab character constant",
                    "IndentSize" => "an integer constant from 0 through 127",
                    "NewLine" => "a non-null LF or CRLF string constant",
                    "MaxDepth" => "an integer constant from 1 through 1024",
                    "XmlEdition" => "Fourth (4) or Fifth (5)",
                    "UnmappedMemberHandling" => "Skip (0) or Disallow (1)",
                    "DefaultIgnoreCondition" => "Never (0), WhenWritingDefault (2) or WhenWritingNull (3)",
                    "DictionaryKeyPolicy" => "Unspecified (0), CamelCase (1), SnakeCaseLower (2), SnakeCaseUpper (3), KebabCaseLower (4) or KebabCaseUpper (5)",
                    _ => "an integer constant from 1 through 9223372036854775807"
                };
                var syntax = attribute.ApplicationSyntaxReference?.GetSyntax() as AttributeSyntax;
                var location = syntax?.ArgumentList?.Arguments.FirstOrDefault(a => string.Equals(a.NameEquals?.Name.Identifier.ValueText, name, StringComparison.Ordinal))?.GetLocation() ?? syntax?.GetLocation();
                diagnostics.Report(InvalidRuntimeSetting, location, $"'{name}' must be {expected}.");
                invalid = true;
            }
        foreach (var attribute in settings)
            if (attribute.NamedArguments.Any(a => string.Equals(a.Key, "IgnoreNullValues", StringComparison.Ordinal) && a.Value.Value is true) &&
                attribute.NamedArguments.Any(a => string.Equals(a.Key, "DefaultIgnoreCondition", StringComparison.Ordinal) && a.Value.Value is int condition && condition is 2 or 3))
            {
                diagnostics.Report(InvalidRuntimeSetting, attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                    "IgnoreNullValues=true cannot be combined with a non-Never DefaultIgnoreCondition.");
                invalid = true;
            }
        return invalid ? null : string.Join(", ", assignments);
    }

    private static string[]? PropertyNames(INamedTypeSymbol type, List<INamedTypeSymbol> models, AttributeData[] registrations, bool emitsDefaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, DiagnosticBag diagnostics)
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
        foreach (string name in Enumerable.Range(0, models.Count).SelectMany(i => collections[models[i]].Count == 0
            ? new[] { string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}") } : new[] { string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}"), string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Collections") })
            .Concat(s_reservedContextMembers))
        {
            if (string.Equals(name, type.Name, StringComparison.Ordinal) || type.GetMembers(name).Length != 0)
                Error($"Context '{type}' already declares reserved generated member '{name}'.");
            occupied.Add(name);
        }
        var names = new string[models.Count];
        for (int i = 0; i < models.Count; i++)
        {
            string name = explicitNames.TryGetValue(models[i], out string? custom) ? custom : models[i].Name;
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
                registration?.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? type.Locations.FirstOrDefault(), message);
            invalid = true;
        }
    }

    private static void AddModel(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, List<INamedTypeSymbol> models, Dictionary<INamedTypeSymbol, SortedSet<string>> collections)
    {
        if (models.Exists(t => SymbolEqualityComparer.Default.Equals(t, model))) return;
        models.Add(model);
        collections[model] = new(StringComparer.Ordinal);
        if (model.IsGenericType) return;
        foreach (var property in Properties(model).Where(p => GetKind(coreAssembly, p) is not null))
            foreach (var nested in ObjectTypes(coreAssembly, module, property.Type, collections[model])) AddModel(coreAssembly, module, nested, models, collections);
    }

    private static bool Validate(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, INamedTypeSymbol model, DiagnosticBag diagnostics, HashSet<INamedTypeSymbol> validated, bool structural = false)
    {
        if (!validated.Add(model) && !structural) return true;
        string? reason = structural ? ValidateStructuralStruct(coreAssembly, module, binding, model) : null;
        var parameterized = structural ? null : ScalarConstructor(coreAssembly, module, model, out reason);
        if (reason is not null)
        {
            diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason, model);
            return false;
        }
        if (!structural && (model.TypeKind != TypeKind.Class || model.IsAbstract || model.IsGenericType || model.ContainingType is not null || model.DeclaredAccessibility != Accessibility.Public))
            reason = "only public, nonnested, nongeneric concrete classes are supported";
        else if (parameterized is null && model.InstanceConstructors.All(c => c.Parameters.Length != 0 || c.DeclaredAccessibility != Accessibility.Public))
            reason = "a public parameterless constructor is required";
        else if (parameterized is null && model.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public &&
            IsErrorObsolete(c)))
            reason = "a public parameterless constructor not marked Obsolete(error: true) is required";
        else
        {
            if (parameterized is null)
                foreach (var member in AllProperties(model).Cast<ISymbol>().Concat(AllFields(model)))
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                    { reason = $"required member '{member.Name}' prevents generated construction"; break; }
            if (reason is null && parameterized is not null && !CanEmitConstructor(coreAssembly, module, binding, model, parameterized))
                reason = "the scalar constructor or C0 metadata factory cannot be emitted with the expected globally bound identity";
            for (var level = model; reason is null && level is not null; level = level.BaseType)
                if (level.GetMembers().OfType<IPropertySymbol>().Any(p => GetCreationHandling(coreAssembly, p) is not null &&
                    (p.IsStatic || p.IsIndexer || p.GetMethod?.DeclaredAccessibility != Accessibility.Public)))
                    reason = "creation policy requires a public instance nonindexed getter";
            if (reason is null)
                foreach (var property in Properties(model))
                {
                    var condition = GetIgnoreCondition(coreAssembly, property);
                    if (condition is not (null or 0 or 1 or 2 or 3 or 4 or 5))
                    { reason = $"property '{property.Name}' has an invalid XmlIgnore condition"; break; }
                    var creation = GetCreationHandling(coreAssembly, property);
                    if (creation is not (null or 0 or 1))
                    { reason = $"property '{property.Name}' has an invalid creation policy"; break; }
                    if (creation == 1 && (condition is 1 or 5 || parameterized is not null ||
!string.Equals(GetKind(coreAssembly, property), "Element", StringComparison.Ordinal) ||
                        property.Type is not INamedTypeSymbol list || !IsFrameworkType(module, list.OriginalDefinition, "System.Collections.Generic.List`1") ||
                        list.TypeArguments.Length != 1 || list.TypeArguments[0].SpecialType != SpecialType.System_Int32))
                    { reason = $"property '{property.Name}' does not support Populate"; break; }
                    if (condition == 1)
                    {
                        if (Find(coreAssembly, property, Required) is not null) { reason = $"property '{property.Name}' has conflicting XmlIgnore and XmlRequired attributes"; break; }
                        continue;
                    }
                    if (string.Equals(GetKind(coreAssembly, property), "Text", StringComparison.Ordinal) && condition is 2 or 3 or 4 or 5 ||
                        condition == 3 && !property.Type.IsReferenceType && property.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                    { reason = $"property '{property.Name}' does not support this XmlIgnore write condition"; break; }
                    bool bound = ConstructorBound(parameterized, property);
                    if (condition == 5 && (Find(coreAssembly, property, Required) is not null || bound ||
                        parameterized is not null && Initializers(coreAssembly, model, parameterized).Contains(property, SymbolEqualityComparer.Default)))
                    { reason = $"property '{property.Name}' cannot ignore required or creator-associated input"; break; }
                    if (!bound && parameterized is null && property.SetMethod?.IsInitOnly == true) { reason = $"property '{property.Name}' is init-only"; break; }
                    if (IsErrorObsolete(property) || IsErrorObsolete(property.GetMethod!) ||
                        creation != 1 && !bound && property.SetMethod is { DeclaredAccessibility: Accessibility.Public } setter && IsErrorObsolete(setter))
                    { reason = $"property '{property.Name}' requires generated access not marked Obsolete(error: true)"; break; }
                    if (string.Equals(GetKind(coreAssembly, property), "Element", StringComparison.Ordinal) && CanEmitOpaqueElement(coreAssembly, module, binding, property.Type)) continue;
                    if (!ValidateType(coreAssembly, module, binding, property.Type, diagnostics, validated, out reason)) { reason = $"property '{property.Name}': {reason}"; break; }
                }
            if (reason is null) reason = ValidateFields(coreAssembly, binding, model, parameterized);
            bool useFifthEditionNames = SupportsFifthEditionNames(coreAssembly, binding);
            if (reason is null) reason = ValidateMappings(coreAssembly, model, useFifthEditionNames);
            if (reason is null && string.Equals(GetRootNamespace(coreAssembly, model), "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal)) reason = "root uses a reserved xmlns name or namespace";
            if (reason is null)
            {
                var root = GetRoot(coreAssembly, model);
                // Keep implicit CLR spelling and its old admission; reflection encodes Fifth-only CLR names.
                bool explicitRoot = Find(coreAssembly, model, Root)?.ConstructorArguments.FirstOrDefault().Value is string;
                reason = ValidateXmlName(root, "root", useFifthEditionNames: useFifthEditionNames && explicitRoot);
            }
        }
        if (reason is null) return true;
        diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason, model);
        return false;
    }

    private static string StructReceiver(INamedTypeSymbol model, string box) =>
        "global::System.Runtime.CompilerServices.Unsafe.Unbox<" + model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(" + box + ")";

    private static string? ValidateStructuralStruct(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model)
    {
        if (UnmappedAttribute(model, coreAssembly) is not null)
            return "StructuralStruct does not support a local XmlUnmappedMemberHandling override";
        if (model.TypeKind != TypeKind.Struct || model.IsRecord || model.IsReadOnly || model.IsRefLikeType ||
            model.IsGenericType || model.ContainingType is not null || model.DeclaredAccessibility != Accessibility.Public ||
            IsScalar(coreAssembly, model) || model.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            model.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared) ||
            model.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.ContainingAssembly, coreAssembly) &&
                a.AttributeClass!.Name is not "XmlRootAttribute") ||
            model.AllInterfaces.Any(i => s_xmlOnCallbackNames.Any(n =>
                SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + n)))) ||
            AllFields(model).Any(f => f.IsRequired || f.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass?.ContainingAssembly, coreAssembly))))
            return "StructuralStruct requires an ordinary public top-level mutable nongeneric struct with implicit construction, no mapped fields or callbacks";
        var properties = Properties(model).ToArray();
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
            string call = "new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
                property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "), static o => " + StructReceiver(model, "o") + "." + Escape(property.Name) +
                ", static (o,v) => " + StructReceiver(model, "o") + "." + Escape(property.Name) + " = (" +
                property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")v!, global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false)";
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

    private static IEnumerable<IPropertySymbol> AllProperties(INamedTypeSymbol model)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
                if (seen.Add(property.Name)) yield return property;
    }

    private static IEnumerable<IPropertySymbol> Properties(INamedTypeSymbol model) => AllProperties(model)
        .Where(p => !p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public);

    private static IEnumerable<IFieldSymbol> MappedFields(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                if (Find(coreAssembly, field, Element) is not null) yield return field;
    }

    private static string FieldName(IAssemblySymbol coreAssembly, IFieldSymbol field) =>
        (string)Find(coreAssembly, field, Element)!.ConstructorArguments[0].Value!;

    private static string FieldNamespace(IAssemblySymbol coreAssembly, IFieldSymbol field) =>
        Find(coreAssembly, field, Element)!.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Namespace", StringComparison.Ordinal)).Value.Value as string ?? "";

    private static string? ValidateFields(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model, IMethodSymbol? constructor)
    {
        var fields = MappedFields(coreAssembly, model).ToArray();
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
            var kind = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlMemberKind");
            var kindAccess = SyntaxFactory.ParseExpression("global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.Element");
            if (kind is null || binding.Model.GetSpeculativeSymbolInfo(binding.Position, kindAccess,
                SpeculativeBindingOption.BindAsExpression).Symbol is not IFieldSymbol kindField ||
                !SymbolEqualityComparer.Default.Equals(kindField.ContainingType, kind) ||
                !SymbolEqualityComparer.Default.Equals(kindField.Type, kind) ||
                kindField.DeclaredAccessibility != Accessibility.Public || !kindField.IsStatic || !kindField.IsConst ||
                kindField.ConstantValue is not int value || value != 0)
                return "field element metadata cannot be emitted with the expected globally bound identity";
            var call = SyntaxFactory.ParseExpression("new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
                field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "), static o => ((" +
                model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")o)." + Escape(field.Name) +
                ", static (o,v) => ((" + model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")o)." + Escape(field.Name) +
                " = (" + field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")v!, global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, false, false)");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol metadataConstructor ||
                !IsFieldMetadataConstructor(coreAssembly, binding.Model.Compilation, metadataConstructor))
                return "field metadata constructor cannot be emitted with the expected globally bound identity";
        }
        return null;
    }

    private static bool IsFieldMetadataConstructor(IAssemblySymbol coreAssembly, Compilation compilation, IMethodSymbol constructor)
    {
        INamedTypeSymbol? Framework(string name)
        {
            var definitions = coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols)
                .Select(a => a.GetTypeByMetadataName(name) ?? a.ResolveForwardedType(name)).OfType<INamedTypeSymbol>()
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
            return definitions.Length == 1 ? definitions[0] : null;
        }
        var type = Framework("System.Type");
        var func2 = Framework("System.Func`2");
        var func3 = Framework("System.Func`3");
        var action2 = Framework("System.Action`2");
        var kind = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlMemberKind");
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
                coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo")) &&
            constructor.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional && !p.IsParams) &&
            expected.SequenceEqual(constructor.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default);
    }

    private static bool IsErrorObsolete(ISymbol symbol)
    {
        while (symbol is IPropertySymbol { OverriddenProperty: { } property }) symbol = property;
        while (symbol is IMethodSymbol { OverriddenMethod: { } method }) symbol = method;
        return symbol.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.ObsoleteAttribute", StringComparison.Ordinal) &&
            a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is string &&
            a.ConstructorArguments[1].Value is true);
    }

    private static bool IsObsolete(ISymbol symbol)
    {
        while (symbol is IPropertySymbol { OverriddenProperty: { } property }) symbol = property;
        while (symbol is IMethodSymbol { OverriddenMethod: { } method }) symbol = method;
        return symbol.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.ObsoleteAttribute", StringComparison.Ordinal));
    }

    private static IEnumerable<IFieldSymbol> AllFields(INamedTypeSymbol model)
    {
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic) yield return field;
    }

    private static bool ValidateType(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, ITypeSymbol type, DiagnosticBag diagnostics, HashSet<INamedTypeSymbol> validated, out string? reason)
    {
        reason = null;
        if (IsScalar(coreAssembly, type))
        {
            if (CanEmitType(binding, type)) return true;
            reason = $"scalar type '{type}' cannot be emitted with the expected globally bound identity";
            return false;
        }
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1 || !array.IsSZArray) { reason = $"unsupported array type '{type}'"; return false; }
            if (CanEmitOpaqueElement(coreAssembly, module, binding, array.ElementType)) return true;
            return ValidateType(coreAssembly, module, binding, array.ElementType, diagnostics, validated, out reason);
        }
        if (TryCollection(module, type, out var item, out var unsupported))
        {
            if (!CanEmitCollection(binding, (INamedTypeSymbol)type, item!))
            { reason = $"collection type '{type}' or its preservation target cannot be emitted with the expected globally bound identity"; return false; }
            if (CanEmitOpaqueElement(coreAssembly, module, binding, item!)) return true;
            return ValidateType(coreAssembly, module, binding, item!, diagnostics, validated, out reason);
        }
        if (unsupported) { reason = $"unsupported collection type '{type}'"; return false; }
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } named)
        { reason = $"unsupported type '{type}'"; return false; }
        var scalarConstructor = ScalarConstructor(coreAssembly, module, named, out reason);
        if (reason is not null) return false;
        if (scalarConstructor is not null)
        { reason = "constructor-bound scalar objects are supported only as document roots"; return false; }
        return Validate(coreAssembly, module, binding, named, diagnostics, validated);
    }

    private static bool ScalarHierarchy(INamedTypeSymbol model)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? current = model; current?.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            // ponytail: PE symbols can omit private hiders; imported hierarchies need complete declaration facts first.
            if (current is null || current.DeclaredAccessibility != Accessibility.Public || current.ContainingType is not null ||
                current.IsGenericType || !current.Locations.Any(l => l.IsInSource)) return false;
            foreach (string name in current.GetMembers().OfType<IPropertySymbol>().Select(p => p.MetadataName).Distinct(StringComparer.Ordinal))
                if (!names.Add(name)) return false;
        }
        return true;
    }

    private static bool ConstructorBound(IMethodSymbol? constructor, IPropertySymbol property) =>
        constructor?.Parameters.Any(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase) &&
            SymbolEqualityComparer.Default.Equals(p.Type, property.Type)) == true;

    private static IPropertySymbol[] Initializers(IAssemblySymbol coreAssembly, INamedTypeSymbol model, IMethodSymbol constructor) =>
        Properties(model).Where(p => GetKind(coreAssembly, p) is not null && !ConstructorBound(constructor, p) &&
            p.SetMethod is { DeclaredAccessibility: Accessibility.Public } setter &&
            (setter.IsInitOnly || p.IsRequired && !constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal))))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();

    private static IMethodSymbol? ScalarConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, out string? reason)
    {
        reason = null;
        var marked = model.InstanceConstructors.Where(c => Find(coreAssembly, c, Constructor) is not null).Take(2).ToArray();
        if (marked.Length > 1) { reason = "only one instance constructor may have XmlConstructor"; return null; }
        if (marked is [var selected] && (selected.DeclaredAccessibility != Accessibility.Public || selected.IsVararg || IsErrorObsolete(selected)))
        { reason = "XmlConstructor requires a supported public constructor"; return null; }
        if (marked is [{ Parameters.Length: 0 }]) return null;
        if (marked.Length != 0) reason = "the XmlConstructor argument plan is not a supported flat scalar root contract";
        var zero = marked.Length == 0 ? model.InstanceConstructors.FirstOrDefault(c =>
            c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public) : null;
        // Public zero without mapped INIT stays entirely on the legacy path.
        if (zero is not null && !Properties(model).Any(p => GetKind(coreAssembly, p) is not null && p.SetMethod?.IsInitOnly == true)) return null;
        if (model.TypeKind != TypeKind.Class || model.IsAbstract || model.IsGenericType || model.ContainingType is not null ||
            model.DeclaredAccessibility != Accessibility.Public ||
            IsScalar(coreAssembly, model) || model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            AllFields(model).Any(f => f.IsRequired)) return null;
        var constructors = zero is not null ? new[] { zero } : marked.Length == 0
            ? model.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).Take(2).ToArray() : marked;
        if (constructors.Length != 1 || constructors[0].IsVararg || IsErrorObsolete(constructors[0])) return null;
        var parameters = constructors[0].Parameters;
        var properties = Properties(model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        if (parameters.Length == 0 && !properties.Any(p => p.SetMethod?.IsInitOnly == true)) return null;
        if (parameters.Length > 32 || properties.Length is < 1 or > 32 || parameters.Length > properties.Length ||
            properties.Any(p => !IsScalar(coreAssembly, p.Type) || p.ReturnsByRef || p.ReturnsByRefReadonly) ||
            parameters.Any(p => p.RefKind != RefKind.None || p.IsParams || p.IsOptional != p.HasExplicitDefaultValue || ConstructorDefault(p) is null)) return null;
        if (model.BaseType?.SpecialType != SpecialType.System_Object && !ScalarHierarchy(model)) return null;
        var required = AllProperties(model).Where(p => p.IsRequired).ToArray();
        // Hierarchy zero-INIT does not extend the flat source-only required-zero profile.
        if (parameters.Length == 0 && model.BaseType?.SpecialType != SpecialType.System_Object && required.Length != 0) return null;
        const string languageRequired = "System.Runtime.CompilerServices.RequiredMemberAttribute";
        bool setsRequired = constructors[0].GetAttributes().Any(a => a.AttributeClass is { } attribute &&
            IsFrameworkType(module, attribute, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"));
        bool sourceRequired = ScalarHierarchy(model) &&
            !constructors[0].GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal)) &&
            required.All(p => !ConstructorBound(constructors[0], p));
        if (parameters.Length == 0 && required.Length != 0 && !sourceRequired) return null;
        if (required.Length != 0 &&
            (!setsRequired && !sourceRequired ||
             module.ContainingAssembly.GetTypeByMetadataName(languageRequired) is not null ||
             !module.ReferencedAssemblySymbols.Any(a => (a.GetTypeByMetadataName(languageRequired) ?? a.ResolveForwardedType(languageRequired)) is { } attribute &&
                IsFrameworkType(module, attribute, languageRequired)) ||
             required.Any(p => !properties.Contains(p, SymbolEqualityComparer.Default) || p.SetMethod?.DeclaredAccessibility != Accessibility.Public))) return null;
        var seen = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        // ponytail: at most 32 members; index CLR keys if the admission limit grows.
        foreach (var parameter in parameters)
        {
            var matches = properties.Where(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type)).Take(2).ToArray();
            if (matches.Length != 1 || !seen.Add(matches[0])) return null;
        }
        if (properties.Any(p => !seen.Contains(p) && p.SetMethod?.DeclaredAccessibility != Accessibility.Public)) return null;
        reason = null;
        return constructors[0];
    }

    private static bool CanEmitConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, IMethodSymbol constructor)
    {
        var compilation = binding.Model.Compilation;
        if (!CanEmitType(binding, model) || Properties(model).Any(p => GetKind(coreAssembly, p) is not null && !CanEmitType(binding, p.ContainingType))) return false;
        string full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var initializers = Initializers(coreAssembly, model, constructor);
        foreach (var initializer in initializers)
        {
            var access = SyntaxFactory.ParseExpression("default(" + full + ")!." + Escape(initializer.Name));
            if (!SymbolEqualityComparer.Default.Equals(initializer,
                binding.Model.GetSpeculativeSymbolInfo(binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
        }
        var call = SyntaxFactory.ParseExpression("new " + full + "(" +
            string.Join(", ", constructor.Parameters.Select(p => "default(" + p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")")) + ")" +
            (initializers.Length == 0 ? "" : " { " + string.Join(", ", initializers.Select(p => Escape(p.Name) + " = default(" +
                p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")")) + " }"));
        if (!SymbolEqualityComparer.Default.Equals(constructor,
            binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
        foreach (var parameter in constructor.Parameters)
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
        var info = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo`1");
        var property = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo");
        var policy = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlUnmappedMemberHandling");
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
            IsFrameworkType(compilation.SourceModule, type.OriginalDefinition, "System.Collections.Generic.ISet`1");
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
        var concrete = dictionary ? definition.Construct(compilation.GetSpecialType(SpecialType.System_String), item) : definition.Construct(item);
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
                item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(new " +
                concrete.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "())");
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
            var builder = SyntaxFactory.ParseExpression("new " + concrete.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "()");
            if (binding.Model.GetSpeculativeSymbolInfo(binding.Position, builder, SpeculativeBindingOption.BindAsExpression).Symbol is not IMethodSymbol
                { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 } constructor ||
                !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, concrete)) return false;
            var call = SyntaxFactory.ParseExpression("global::" + factoryName + ".CreateRange<" +
                string.Join(", ", type.TypeArguments.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))) + ">(" + builder.ToFullString() + ")");
            var actual = binding.Model.GetSpeculativeSymbolInfo(binding.Position, call, SpeculativeBindingOption.BindAsExpression).Symbol;
            if (!SymbolEqualityComparer.Default.Equals(actual, factories[0].Construct(type.TypeArguments.ToArray()))) return false;
        }
        return true;
    }

    private static bool CanEmitMetadata(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, INamedTypeSymbol model)
    {
        var properties = Properties(model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        var info = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo`1");
        if (!CanEmitType(binding, model) || properties.Any(p => !CanEmitType(binding, p.ContainingType)) ||
            info is null || !CanEmitType(binding, info.Construct(model)) ||
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.Metadata.XmlTypeInfo") ||
            !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.Metadata.XmlPropertyInfo") ||
            (properties.Length != 0 || MappedFields(coreAssembly, model).Any()) && !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.Metadata.XmlMemberKind") ||
            UnmappedAttribute(model, coreAssembly) is not null && !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlUnmappedMemberHandling")) return false;
        foreach (var property in properties)
        {
            if (GetIgnoreCondition(coreAssembly, property) is not null &&
                !CanEmitMemberCondition(coreAssembly, module, binding, model, property)) return false;
            if (GetCreationHandling(coreAssembly, property) is not null &&
                !CanEmitMemberCondition(coreAssembly, module, binding, model, property, creation: true)) return false;
        }
        if (!IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported)
            foreach (string name in new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" })
            {
                var contract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name);
                if (contract is not null && model.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, contract)) &&
                    !CanEmitType(binding, contract)) return false;
            }
        return true;
    }

    private static bool CanEmitMemberCondition(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, IPropertySymbol property, bool creation = false)
    {
        var compilation = binding.Model.Compilation;
        var member = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo");
        var condition = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlIgnoreCondition");
        var kind = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlMemberKind");
        // Target-typed delegates and typeof do not spell framework names in the consumer.
        INamedTypeSymbol? Framework(string name)
        {
            var definitions = coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols)
                .Select(a => a.GetTypeByMetadataName(name) ?? a.ResolveForwardedType(name)).OfType<INamedTypeSymbol>()
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
            return definitions.Length == 1 ? definitions[0] : null;
        }
        var type = Framework("System.Type");
        var func2 = Framework("System.Func`2");
        var func3 = Framework("System.Func`3");
        var action2 = Framework("System.Action`2");
        var nullable = compilation.GetSpecialType(SpecialType.System_Nullable_T);
        if (member is null || condition?.TypeKind != TypeKind.Enum || kind?.TypeKind != TypeKind.Enum ||
            type is null || func2 is null || func3 is null || action2 is null ||
            !IsFrameworkType(module, type, "System.Type") || !IsFrameworkType(module, func2, "System.Func`2") ||
            !IsFrameworkType(module, func3, "System.Func`3") || !IsFrameworkType(module, action2, "System.Action`2") ||
            !IsFrameworkType(module, nullable, "System.Nullable`1") || !CanEmitType(binding, condition) ||
            !CanEmitType(binding, nullable.Construct(condition))) return false;
        // Only selected conditional metadata needs these literals; unrelated contexts keep their existing binding scope.
        var policy = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlObjectCreationHandling");
        if (creation && (policy is null || !CanEmitType(binding, policy))) return false;
        for (int i = 0; i < (creation ? 2 : 6); i++)
        {
            var literal = SyntaxFactory.ParseExpression(creation ? CreationLiteral(i) : ConditionLiteral(i));
            var field = binding.Model.GetSpeculativeSymbolInfo(binding.Position, literal, SpeculativeBindingOption.BindAsExpression).Symbol as IFieldSymbol;
            if (field is not { IsStatic: true, IsConst: true, DeclaredAccessibility: Accessibility.Public, HasConstantValue: true } ||
                !SymbolEqualityComparer.Default.Equals(field.ContainingType, creation ? policy : condition) ||
                !SymbolEqualityComparer.Default.Equals(field.Type, creation ? policy : condition) || field.ConstantValue is not int value || value != i) return false;
        }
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
        var declaring = property.ContainingType.ToDisplayString(format);
        var access = "((" + declaring + ")o)." + Escape(property.Name);
        var constructor = ScalarConstructor(coreAssembly, module, model, out _);
        string setter = GetCreationHandling(coreAssembly, property) != 1 && !ConstructorBound(constructor, property) && property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }
            ? "static (o,v) => " + access + " = (" + property.Type.ToDisplayString(castFormat) + ")v!" : "null";
        var call = SyntaxFactory.ParseExpression("new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(\"v\", typeof(" +
            property.Type.ToDisplayString(format) + "), static o => " + access + ", " + setter +
            ", global::System.Text.Xml.Serialization.Metadata.XmlMemberKind." + GetKind(coreAssembly, property) +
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
            foreach (string name in new[] { GenerationOptions, "System.Text.Xml.XmlSerializerOptions" })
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
        (SemanticModel Model, int Position) binding, AttributeData[] settings)
    {
        // Syntax also records explicit requests against an older Core without this property.
        if (!settings.Any(attribute => attribute.NamedArguments.Any(argument => string.Equals(argument.Key, "XmlEdition", StringComparison.Ordinal)) ||
            attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax syntax &&
            syntax.ArgumentList?.Arguments.Any(argument => string.Equals(argument.NameEquals?.Name.Identifier.ValueText, "XmlEdition", StringComparison.Ordinal)) == true))
            return true;
        return CanBindEditionContract(coreAssembly, binding);
    }

    private static bool CanBindEditionContract(IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding)
    {
        var edition = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Xml10Edition");
        if (edition is not { TypeKind: TypeKind.Enum, DeclaredAccessibility: Accessibility.Public,
                EnumUnderlyingType.SpecialType: SpecialType.System_Int32 } ||
            !SymbolEqualityComparer.Default.Equals(edition.ContainingAssembly, coreAssembly) ||
            IsErrorObsolete(edition) || !CanEmitType(binding, edition)) return false;
        foreach (string name in new[] { "Fourth", "Fifth" })
        {
            var fields = edition.GetMembers(name);
            if (fields.Length != 1 || fields[0] is not IFieldSymbol
                { DeclaredAccessibility: Accessibility.Public, IsStatic: true, IsConst: true, HasConstantValue: true } field ||
                !SymbolEqualityComparer.Default.Equals(field.ContainingType, edition) ||
                !SymbolEqualityComparer.Default.Equals(field.Type, edition) ||
                field.ConstantValue is not int value || value != (string.Equals(name, "Fourth", StringComparison.Ordinal) ? 4 : 5) ||
                IsErrorObsolete(field)) return false;
            var access = SyntaxFactory.ParseExpression("global::System.Text.Xml.Xml10Edition." + name);
            if (!SymbolEqualityComparer.Default.Equals(field, binding.Model.GetSpeculativeSymbolInfo(
                binding.Position, access, SpeculativeBindingOption.BindAsExpression).Symbol)) return false;
        }
        foreach (string name in new[] { GenerationOptions, "System.Text.Xml.XmlSerializerOptions" })
        {
            var owner = coreAssembly.GetTypeByMetadataName(name);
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
    }

    private static bool CanEmitDictionaryKeyPolicy(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding, int selectedPolicy)
    {
        var policy = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlNamingPolicy");
        var options = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions");
        var known = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlKnownNamingPolicy");
        var keyProperties = options?.GetMembers("DictionaryKeyPolicy").OfType<IPropertySymbol>().Take(2).ToArray() ?? [];
        var keyPolicy = keyProperties.Length == 1 ? keyProperties[0] : null;
        if (known is not { TypeKind: TypeKind.Enum } || !CanEmitType(binding, known) || policy is not { TypeKind: TypeKind.Class, IsAbstract: true } || options is null || keyPolicy is null ||
            keyPolicy.IsStatic || keyPolicy.SetMethod is not { DeclaredAccessibility: Accessibility.Public } setter ||
            setter.Parameters.Length != 1 || !SymbolEqualityComparer.Default.Equals(setter.Parameters[0].Type, policy) ||
            !SymbolEqualityComparer.Default.Equals(keyPolicy.Type, policy) || !CanEmitType(binding, policy) || !CanEmitType(binding, options)) return false;
        var optionsProperty = binding.Model.GetSpeculativeSymbolInfo(binding.Position,
            SyntaxFactory.ParseExpression("default(global::System.Text.Xml.XmlSerializerOptions)!.DictionaryKeyPolicy"),
            SpeculativeBindingOption.BindAsExpression).Symbol as IPropertySymbol;
        if (!SymbolEqualityComparer.Default.Equals(optionsProperty, keyPolicy) || !SymbolEqualityComparer.Default.Equals(setter.ContainingType, options)) return false;
        string[] enumNames = ["Unspecified", "CamelCase", "SnakeCaseLower", "SnakeCaseUpper", "KebabCaseLower", "KebabCaseUpper"];
        for (int i = 0; i < enumNames.Length; i++)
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
            SyntaxFactory.ParseExpression("global::System.Text.Xml.XmlNamingPolicy." + name),
            SpeculativeBindingOption.BindAsExpression).Symbol;
        return SymbolEqualityComparer.Default.Equals(actual, property);
    }

    // The genuine owned edition contract proves current Fifth Edition metadata admission.
    // Intermediate Core assemblies predate XmlEdition and retain the earlier capability marker.
    private static bool SupportsFifthEditionNames(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding) =>
        CanBindEditionContract(coreAssembly, binding) || SupportsLegacyFifthEditionNames(coreAssembly, binding);

    private static bool SupportsLegacyFifthEditionNames(IAssemblySymbol coreAssembly, (SemanticModel Model, int Position) binding)
    {
        const string name = "System.Text.Xml.XmlSerializerOptions";
        var owner = coreAssembly.GetTypeByMetadataName(name);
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
        coreAssembly.GetTypeByMetadataName(metadataName) is { } expected && CanEmitType(binding, expected);

    private static bool CanEmitType((SemanticModel Model, int Position) binding, ITypeSymbol expected)
    {
        var spelling = SyntaxFactory.ParseTypeName(expected.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        var actual = binding.Model.GetSpeculativeTypeInfo(binding.Position, spelling, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
        return actual is not null && actual.TypeKind != TypeKind.Error && SymbolEqualityComparer.Default.Equals(expected, actual);
    }

    private static bool TryCollection(IModuleSymbol module, ITypeSymbol type, out ITypeSymbol? item, out bool unsupported)
    {
        item = null; unsupported = false;
        if (type is not INamedTypeSymbol named) return false;
        named = CollectionType(module, named);
        if (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Immutable.ImmutableDictionary`2") ||
            IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2"))
        {
            if (named.TypeArguments.Length != 2 || named.TypeArguments[0].SpecialType != SpecialType.System_String)
            { unsupported = true; return false; }
            item = named.TypeArguments[1]; return true;
        }
        var definitions = named.AllInterfaces.Append(named).Where(i => i.IsGenericType).ToArray();
        var dictionary = definitions.FirstOrDefault(i => IsFrameworkType(module, i.OriginalDefinition, "System.Collections.Generic.IDictionary`2"))
            ?? (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlyDictionary`2") ? named : null);
        if (dictionary is not null && dictionary.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T))
        {
            if (dictionary.TypeArguments[0].SpecialType != SpecialType.System_String ||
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
             IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.ISet`1")))
        { item = named.TypeArguments[0]; return true; }
        var allowed = new[] { "System.Collections.Immutable.ImmutableSortedSet`1", "System.Collections.Immutable.ImmutableArray`1", "System.Collections.Immutable.ImmutableQueue`1", "System.Collections.Immutable.ImmutableStack`1", "System.Collections.Immutable.ImmutableHashSet`1", "System.Collections.Immutable.ImmutableList`1", "System.Collections.ObjectModel.ObservableCollection`1", "System.Collections.ObjectModel.Collection`1", "System.Collections.Generic.LinkedList`1", "System.Collections.Concurrent.ConcurrentStack`1", "System.Collections.Concurrent.ConcurrentQueue`1", "System.Collections.Generic.Stack`1", "System.Collections.Generic.Queue`1", "System.Collections.Generic.List`1", "System.Collections.Generic.IList`1", "System.Collections.Generic.ICollection`1", "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IReadOnlyCollection`1" };
        if (named.TypeArguments.Length == 1 && allowed.Any(name => IsFrameworkType(module, named.OriginalDefinition, name)))
        { item = named.TypeArguments[0]; return true; }
        var any = definitions.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        unsupported = any || named.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
        return false;
    }

    private static INamedTypeSymbol CollectionType(IModuleSymbol module, INamedTypeSymbol type)
    {
        string? concreteName = IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Immutable.IImmutableList`1") ? "System.Collections.Immutable.ImmutableList`1" :
            IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Immutable.IImmutableQueue`1") ? "System.Collections.Immutable.ImmutableQueue`1" :
            IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Immutable.IImmutableStack`1") ? "System.Collections.Immutable.ImmutableStack`1" :
            IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Immutable.IImmutableSet`1") ? "System.Collections.Immutable.ImmutableHashSet`1" :
            IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Immutable.IImmutableDictionary`2") ? "System.Collections.Immutable.ImmutableDictionary`2" : null;
        if (type.TypeKind == TypeKind.Interface && concreteName is not null &&
            type.ContainingAssembly.GetTypeByMetadataName(concreteName) is { TypeKind: TypeKind.Class } concrete &&
            IsFrameworkType(module, concrete, concreteName) &&
            concrete.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, type.OriginalDefinition)))
            return concrete.Construct(type.TypeArguments.ToArray());
        return type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            type.TypeArguments[0] is INamedTypeSymbol underlying &&
            IsFrameworkType(module, underlying.OriginalDefinition, "System.Collections.Immutable.ImmutableArray`1") ? underlying : type;
    }

    // ponytail: scan trusted consumer references per classification; precompute only if profiling warrants it.
    private static bool IsFrameworkType(IModuleSymbol module, INamedTypeSymbol type, string metadataName)
    {
        var definitions = module.ReferencedAssemblySymbols
            .Select(a => a.GetTypeByMetadataName(metadataName) ?? a.ResolveForwardedType(metadataName))
            .OfType<INamedTypeSymbol>()
            .Where(t => t.DeclaredAccessibility == Accessibility.Public && t.TypeKind != TypeKind.Error)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
        return definitions.Length == 1 && SymbolEqualityComparer.Default.Equals(type, definitions[0]);
    }

    private static IEnumerable<INamedTypeSymbol> ObjectTypes(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type, SortedSet<string> collections)
    {
        if (IsScalar(coreAssembly, type)) yield break;
        if (type is IArrayTypeSymbol array) { foreach (var nested in ObjectTypes(coreAssembly, module, array.ElementType, collections)) yield return nested; yield break; }
        if (TryCollection(module, type, out var item, out _))
        {
            var collectionType = CollectionType(module, (INamedTypeSymbol)type);
            var concrete = collectionType.TypeArguments.Length == 2
                ? IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentDictionary`2")
                    ? "global::System.Collections.Concurrent.ConcurrentDictionary<string, "
                    : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedList`2")
                    ? "global::System.Collections.Generic.SortedList<string, "
                    : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedDictionary`2") ||
                        IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2")
                    ? "global::System.Collections.Generic.SortedDictionary<string, " : "global::System.Collections.Generic.Dictionary<string, "
                : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.ObjectModel.Collection`1")
                    ? "global::System.Collections.ObjectModel.Collection<"
                : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.HashSet`1") || IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.ISet`1")
                    ? "global::System.Collections.Generic.HashSet<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.SortedSet`1") ? "global::System.Collections.Generic.SortedSet<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.LinkedList`1") ? "global::System.Collections.Generic.LinkedList<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.Queue`1") ? "global::System.Collections.Generic.Queue<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Generic.Stack`1") ? "global::System.Collections.Generic.Stack<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentQueue`1") ? "global::System.Collections.Concurrent.ConcurrentQueue<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Concurrent.ConcurrentStack`1") ? "global::System.Collections.Concurrent.ConcurrentStack<" : IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.ObjectModel.ObservableCollection`1") ? "global::System.Collections.ObjectModel.ObservableCollection<" : "global::System.Collections.Generic.List<";
            collections.Add(concrete + item!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedSet`1"))
                collections.Add(ImmutableSortedSetPrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableArray`1"))
                collections.Add(ImmutableArrayPrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableList`1"))
                collections.Add(ImmutableListPrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableHashSet`1"))
                collections.Add(ImmutableHashSetPrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableQueue`1"))
                collections.Add(ImmutableQueuePrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableStack`1"))
                collections.Add(ImmutableStackPrefix + item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">");
            if (IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableDictionary`2") ||
                IsFrameworkType(module, collectionType.OriginalDefinition, "System.Collections.Immutable.ImmutableSortedDictionary`2"))
                collections.Add(collectionType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            foreach (var nested in ObjectTypes(coreAssembly, module, item, collections)) yield return nested;
            yield break;
        }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } named) yield return named;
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

    private static string? ValidateMappings(IAssemblySymbol coreAssembly, INamedTypeSymbol model, bool useFifthEditionNames)
    {
        var expanded = new HashSet<(string Name, string Namespace, string Kind)>();
        var textCount = 0;
        foreach (var p in Properties(model).Where(p => GetKind(coreAssembly, p) is not null))
        {
            var attrs = new[] { Element, Attribute, Text }.Count(name => Find(coreAssembly, p, name) is not null);
            if (attrs > 1) return $"property '{p.Name}' has conflicting mapping attributes";
            var kind = GetKind(coreAssembly, p)!;
            if (string.Equals(kind, "Text", StringComparison.Ordinal))
            {
                textCount++;
                if (!IsScalar(coreAssembly, p.Type)) return $"property '{p.Name}' maps a non-scalar type as Text";
                continue;
            }
            var name = GetMemberName(coreAssembly, p); var ns = GetNamespace(coreAssembly, p);
            var nameReason = ValidateXmlName(name, "property", p.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if ((string.Equals(kind, "Attribute", StringComparison.Ordinal) && string.Equals(name, "xmlns", StringComparison.Ordinal)) || string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) || (string.Equals(kind, "Attribute", StringComparison.Ordinal) && string.Equals(name, "nil", StringComparison.Ordinal) && string.Equals(ns, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal))) return $"property '{p.Name}' uses a reserved XML name or namespace";
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !IsScalar(coreAssembly, p.Type)) return $"property '{p.Name}' maps a non-scalar type as {kind}";
            if (!expanded.Add((name, ns, kind))) return $"duplicate {kind} mapping '{{{ns}}}{name}'";
        }
        foreach (var field in MappedFields(coreAssembly, model))
        {
            var name = FieldName(coreAssembly, field); var ns = FieldNamespace(coreAssembly, field);
            var nameReason = ValidateXmlName(name, "field", field.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if (string.Equals(ns, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal)) return $"field '{field.Name}' uses a reserved XML namespace";
            if (!expanded.Add((name, ns, "Element"))) return $"duplicate Element mapping '{{{ns}}}{name}'";
            if (textCount > 0) return "text and element mappings cannot be combined";
        }
        if (textCount > 1) return "only one text-mapped property is supported";
        if (textCount > 0 && Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))) return "text and element mappings cannot be combined";
        return null;
    }

    private static bool IsScalar(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1, IsSZArray: true }) return true;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable) type = nullable.TypeArguments[0];
        if (type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal) return true;
        if (type is INamedTypeSymbol memory && memory.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
            memory.OriginalDefinition.MetadataName is "Memory`1" or "ReadOnlyMemory`1")
        {
            string metadataName = "System." + memory.OriginalDefinition.MetadataName;
            return coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols).Any(a =>
                SymbolEqualityComparer.Default.Equals(memory.OriginalDefinition, a.GetTypeByMetadataName(metadataName) ?? a.ResolveForwardedType(metadataName)));
        }
        string name = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();
        return name is ("System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid" or "System.Uri" or "System.DateOnly" or "System.TimeOnly" or "System.Int128" or "System.UInt128" or "System.Version" or "System.Half") &&
            coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols).Any(a =>
                SymbolEqualityComparer.Default.Equals(type, a.GetTypeByMetadataName(name) ?? a.ResolveForwardedType(name)));
    }

    // Optional capability: a binding miss leaves the existing metadata expression untouched.
    private static string? DirectHandler(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model)
    {
        if (model.TypeKind != TypeKind.Class || !model.IsSealed || model.IsAbstract || model.IsRecord ||
            model.ContainingType is not null || model.IsGenericType || model.DeclaredAccessibility != Accessibility.Public ||
            model.BaseType?.SpecialType != SpecialType.System_Object ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            MappedFields(coreAssembly, model).Any() || UnmappedAttribute(model, coreAssembly) is not null ||
            ScalarConstructor(coreAssembly, module, model, out _) is not null ||
            model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null) ||
            Find(coreAssembly, model, Include) is not null ||
            AllProperties(model).Any(p => p.IsRequired || p.SetMethod?.IsInitOnly == true ||
                GetCreationHandling(coreAssembly, p) is not null || GetIgnoreCondition(coreAssembly, p) is not (null or 0 or 3)) ||
            AllFields(model).Any(f => f.IsRequired) ||
            s_xmlOnCallbackNames.Any(name => model.AllInterfaces.Any(i =>
                SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name)))))
            return null;
        var zero = model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsErrorObsolete(c));
        if (zero is null || !CanEmitConstructor(coreAssembly, module, binding, model, zero)) return null;
        var properties = Properties(model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        string rootNamespace = GetRootNamespace(coreAssembly, model);
        bool defaultNamespace = rootNamespace.Length != 0;
        bool hasText = properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal));
        if (properties.Any(p => ScalarKind(p) is SpecialType.System_Int64 or SpecialType.System_Decimal) &&
            (defaultNamespace || hasText || coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectWideNumericHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        if (properties.Any(p => AdditionalIntegral(ScalarKind(p))) &&
            (defaultNamespace || hasText || properties.Any(p => AdditionalIntegral(ScalarKind(p)) && NullableScalar(p)) ||
             coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectIntegralWidthHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        var nullOmitted = AllProperties(model).Where(p => GetIgnoreCondition(coreAssembly, p) == 3).ToArray();
        if (nullOmitted.Length != 0 && (defaultNamespace || hasText ||
            nullOmitted.Any(p => !properties.Contains(p, SymbolEqualityComparer.Default) || !string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal) ||
                Find(coreAssembly, p, Required) is not null || (p.Type.SpecialType != SpecialType.System_String && !NullableScalar(p))) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectNullOmissionHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        if (defaultNamespace && (!DirectNamespace(rootNamespace) || hasText ||
            !properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
            properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute"
, StringComparison.Ordinal) ? GetNamespace(coreAssembly, p).Length != 0 || p.Type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Boolean)
                : !DirectNamespace(GetNamespace(coreAssembly, p)) || NullableScalar(p)) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectDefaultNamespaceHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        var nullableAttributes = properties.Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) && NullableScalar(p)).ToArray();
        if (nullableAttributes.Length != 0 && (defaultNamespace || hasText ||
            nullableAttributes.Any(p => ScalarKind(p) is not (SpecialType.System_Int32 or SpecialType.System_Boolean) ||
                Find(coreAssembly, p, Required) is not null) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectNullableAttributeHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        if (properties.Length == 0 || properties.Any(p => p.RefKind != RefKind.None ||
            GetKind(coreAssembly, p) is not ("Element" or "Attribute" or "Text") ||
            (!defaultNamespace && GetNamespace(coreAssembly, p).Length != 0) ||
            (ScalarKind(p) is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal or SpecialType.System_Boolean or SpecialType.System_String) &&
                !AdditionalIntegral(ScalarKind(p))) ||
            (NullableScalar(p) && string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal)) ||
            (string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal) && p.Type.SpecialType != SpecialType.System_String) ||
            (hasText && string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) && p.Type.SpecialType == SpecialType.System_String))) return null;
        if (hasText && (properties.Where(p => string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal)).Take(2).Count() != 1 ||
            properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectTextHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;

        // Nullable elements use the same constructor but need explicit admission by the actual Core.
        if (properties.Any(p => NullableScalar(p) && string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) &&
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectNullableElementHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true })
            return null;

        // The original handler constructor also exists on older Core binaries, but their
        // metadata guard allows elements only. Don't emit the widened contract against them.
        if (properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)) &&
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectAttributeHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true })
            return null;

        var compilation = binding.Model.Compilation;
        var writer = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Utf8XmlWriter");
        var info = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo`1");
        var propertyInfo = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo");
        var framework = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        INamedTypeSymbol? Framework(string name) => framework.GetTypeByMetadataName(name) ?? framework.ResolveForwardedType(name);
        var action = Framework("System.Action`2");
        var func = Framework("System.Func`1");
        if (writer is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public, IsSealed: true } ||
            info is null || propertyInfo is null || action is not { TypeKind: TypeKind.Delegate } ||
            func is not { TypeKind: TypeKind.Delegate } ||
            IsErrorObsolete(writer) || IsErrorObsolete(action) || IsErrorObsolete(func) ||
            !IsFrameworkType(module, action, "System.Action`2") || !IsFrameworkType(module, func, "System.Func`1") ||
            !CanEmitType(binding, writer) ||
            !CanEmitType(binding, action.Construct(writer, model))) return null;
        var text = compilation.GetSpecialType(SpecialType.System_String);
        if (hasText)
        {
            // Null text has no ordinary wire representation. Bind the actual Core's error constructor,
            // including all optional arguments explicitly, before emitting a handler that can throw it.
            var failure = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlProcessingException");
            var exception = Framework("System.Exception");
            var integer = compilation.GetSpecialType(SpecialType.System_Int32);
            var constructor = Bound(SyntaxFactory.ParseExpression("new global::System.Text.Xml.XmlProcessingException(\"\", null, 0, 0, null)"));
            if (failure is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } || exception is null ||
                !SymbolEqualityComparer.Default.Equals(failure.BaseType, exception) || !IsFrameworkType(module, exception, "System.Exception") ||
                !CanEmitType(binding, failure) || IsErrorObsolete(failure) ||
                constructor is not { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, IsVararg: false } ||
                IsErrorObsolete(constructor) || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, failure) ||
                !constructor.Parameters.All(p => p.RefKind == RefKind.None && !p.IsParams) ||
                !constructor.Parameters.Select(p => p.Type).SequenceEqual(new ITypeSymbol[] { text, exception, integer, integer, text }, SymbolEqualityComparer.Default))
                return null;
        }
        const string invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
        const string invariantNumber = "global::System.Globalization.NumberFormatInfo.InvariantInfo";
        var formats = new Dictionary<SpecialType, IMethodSymbol>();
        foreach (var kind in properties.Select(ScalarKind).Where(k => k is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal || AdditionalIntegral(k)).Distinct())
        {
            var scalar = compilation.GetSpecialType(kind);
            string scalarName = kind switch
            {
                SpecialType.System_Int32 => "System.Int32", SpecialType.System_Int64 => "System.Int64",
                SpecialType.System_SByte => "System.SByte", SpecialType.System_Byte => "System.Byte",
                SpecialType.System_Int16 => "System.Int16", SpecialType.System_UInt16 => "System.UInt16",
                SpecialType.System_UInt32 => "System.UInt32", SpecialType.System_UInt64 => "System.UInt64",
                _ => "System.Decimal"
            };
            string cultureName = kind == SpecialType.System_Decimal ? "System.Globalization.NumberFormatInfo" : "System.Globalization.CultureInfo";
            string invariantExpression = kind == SpecialType.System_Decimal ? invariantNumber : invariant;
            var provider = Framework("System.IFormatProvider");
            var culture = Framework(cultureName);
            if (!FormatterType(scalar, scalarName) ||
                provider is not { TypeKind: TypeKind.Interface } || !FormatterType(provider, "System.IFormatProvider") ||
                culture is not { TypeKind: TypeKind.Class } || !FormatterType(culture, cultureName) ||
                !culture.AllInterfaces.Contains(provider, SymbolEqualityComparer.Default) ||
                binding.Model.GetSpeculativeSymbolInfo(binding.Position, SyntaxFactory.ParseExpression(invariantExpression),
                    SpeculativeBindingOption.BindAsExpression).Symbol is not IPropertySymbol invariantProperty ||
                !SymbolEqualityComparer.Default.Equals(invariantProperty.ContainingType, culture) ||
                !SymbolEqualityComparer.Default.Equals(invariantProperty.Type, culture) ||
                invariantProperty.DeclaredAccessibility != Accessibility.Public || !invariantProperty.IsStatic ||
                invariantProperty.IsIndexer || invariantProperty.RefKind != RefKind.None || IsErrorObsolete(invariantProperty) ||
                invariantProperty.GetMethod is not { IsStatic: true, MethodKind: MethodKind.PropertyGet, Parameters.Length: 0 } getter ||
                !Ordinary(getter) || !SymbolEqualityComparer.Default.Equals(getter.ReturnType, culture)) return null;
            string keyword = kind switch
            {
                SpecialType.System_Int32 => "int", SpecialType.System_Int64 => "long",
                SpecialType.System_SByte => "sbyte", SpecialType.System_Byte => "byte",
                SpecialType.System_Int16 => "short", SpecialType.System_UInt16 => "ushort",
                SpecialType.System_UInt32 => "uint", SpecialType.System_UInt64 => "ulong",
                _ => "decimal"
            };
            var format = Bound(SyntaxFactory.ParseExpression("default(" + keyword + ").ToString(" + invariantExpression + ")"));
            if (format is null || !Ordinary(format) || format.MethodKind != MethodKind.Ordinary || format.IsStatic ||
                !SymbolEqualityComparer.Default.Equals(format.ContainingType, scalar) ||
                !SymbolEqualityComparer.Default.Equals(format.ReturnType, text) || format.Parameters.Length != 1 ||
                !SymbolEqualityComparer.Default.Equals(format.Parameters[0].Type, provider)) return null;
            formats.Add(kind, format);
        }
        var members = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T).Construct(propertyInfo);
        ITypeSymbol[] expected = [text, func.Construct(model), members, text, action.Construct(writer, model)];
        var constructors = info.Construct(model).InstanceConstructors.Where(c => Ordinary(c) &&
            expected.SequenceEqual(c.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default)).Take(2).ToArray();
        if (constructors.Length != 1) return null;
        string full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string writerName = writer.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool needsAttribute = defaultNamespace || properties.Any(p => p.Type.SpecialType == SpecialType.System_String || NullableScalar(p) || string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal));
        foreach (string name in needsAttribute ? new[] { "StartElement", "Text", "EndElement", "Attribute" } : new[] { "StartElement", "Text", "EndElement" })
        {
            var call = SyntaxFactory.ParseExpression("default(" + writerName + ")!." + name +
                (string.Equals(name, "EndElement", StringComparison.Ordinal) ? "()" : string.Equals(name, "Attribute", StringComparison.Ordinal) ? "(\"\", \"\")" : "(\"\")"));
            if (Bound(call) is not { } method || !Ordinary(method) || method.MethodKind != MethodKind.Ordinary || method.IsStatic || !method.ReturnsVoid ||
                !SymbolEqualityComparer.Default.Equals(method.ContainingType, writer) ||
                !method.Parameters.Select(p => p.Type).SequenceEqual(string.Equals(name, "EndElement", StringComparison.Ordinal) ? Array.Empty<ITypeSymbol>() : string.Equals(name, "Attribute", StringComparison.Ordinal) ? new ITypeSymbol[] { text, text } : new ITypeSymbol[] { text }, SymbolEqualityComparer.Default))
                return null;
        }
        var b = new StringBuilder("static (" + writerName + " writer, " + full + " value) => { writer.StartElement(");
        b.Append(Literal(GetRoot(coreAssembly, model))).Append(");");
        bool rootNamespaceWritten = false;
        // Ordinary binding evaluates all attributes before content, preserving the metadata order within each group.
        foreach (var property in properties.OrderBy(p => !string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
                     .ThenBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0))
        {
            string access = "default(" + full + ")!." + Escape(property.Name);
            if (!SymbolEqualityComparer.Default.Equals(property, binding.Model.GetSpeculativeSymbolInfo(binding.Position,
                SyntaxFactory.ParseExpression(access), SpeculativeBindingOption.BindAsExpression).Symbol)) return null;
            bool isString = property.Type.SpecialType == SpecialType.System_String;
            bool nullable = NullableScalar(property);
            SpecialType scalarKind = ScalarKind(property);
            string formatProvider = scalarKind == SpecialType.System_Decimal ? invariantNumber : invariant;
            if (formats.TryGetValue(scalarKind, out var format) &&
                !SymbolEqualityComparer.Default.Equals(format,
                    Bound(SyntaxFactory.ParseExpression(access + (nullable ? ".Value" : "") + ".ToString(" + formatProvider + ")")))) return null;
            if (defaultNamespace && !rootNamespaceWritten && !string.Equals(GetKind(coreAssembly, property), "Attribute", StringComparison.Ordinal))
            {
                b.Append("writer.Attribute(\"xmlns\", ").Append(Literal(rootNamespace)).Append("); ");
                rootNamespaceWritten = true;
            }
            // Match ordinary serialization: evaluate the getter once, before emitting its member.
            b.Append("{ var member = value.").Append(Escape(property.Name)).Append("; ");
            string name = Literal(GetMemberName(coreAssembly, property));
            if (string.Equals(GetKind(coreAssembly, property), "Attribute", StringComparison.Ordinal))
            {
                if (isString || nullable) b.Append("if (member is not null) ");
                string attributeValue = nullable ? "member.Value" : "member";
                b.Append("writer.Attribute(").Append(name).Append(", ").Append(scalarKind switch
                {
                    SpecialType.System_String => attributeValue,
                    SpecialType.System_Boolean => attributeValue + " ? \"true\" : \"false\"",
                    _ => attributeValue + ".ToString(" + formatProvider + ")"
                }).Append("); }");
                continue;
            }
            if (string.Equals(GetKind(coreAssembly, property), "Text", StringComparison.Ordinal))
            {
                b.Append("if (member is null) throw new global::System.Text.Xml.XmlProcessingException(")
                    .Append(Literal($"Null text '{GetMemberName(coreAssembly, property)}' has no unambiguous XML representation; use an element member."))
                    .Append(", null, 0, 0, null); writer.Text(member); }");
                continue;
            }
            bool omitNull = GetIgnoreCondition(coreAssembly, property) == 3;
            if (omitNull) b.Append("if (member is not null) { ");
            b.Append("writer.StartElement(").Append(name).Append("); ");
            string memberNamespace = GetNamespace(coreAssembly, property);
            string declaration = defaultNamespace && !string.Equals(memberNamespace, rootNamespace
, StringComparison.Ordinal) ? "writer.Attribute(\"xmlns\", " + Literal(memberNamespace) + "); " : "";
            if (omitNull)
            {
                // Stock-aligned empty-content spelling (#392): a non-null string whose value formats to ""
                // stages no text, so EndElement self-closes; member is guaranteed non-null under omitNull.
                b.Append(isString ? "if (member.Length > 0) writer.Text(member);" : scalarKind == SpecialType.System_Boolean
                    ? "writer.Text(member.Value ? \"true\" : \"false\");"
                    : "writer.Text(member.Value.ToString(" + formatProvider + "));");
            }
            else if (isString)
            {
                // Stock-aligned empty-content spelling (#392, oracle runs 1-3): a non-null string whose value
                // formats to "" stages no text so the element self-closes; null still writes xsi:nil as before.
                if (declaration.Length == 0)
                    b.Append("if (member is not null) { if (member.Length > 0) writer.Text(member); } else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); }");
                else
                    b.Append("if (member is not null) { ").Append(declaration).Append("if (member.Length > 0) writer.Text(member); } else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); ").Append(declaration).Append('}');
            }
            else if (nullable)
            {
                b.Append("if (member is { } scalar) writer.Text(")
                    .Append(scalarKind == SpecialType.System_Boolean ? "scalar ? \"true\" : \"false\"" : "scalar.ToString(" + formatProvider + ")")
                    .Append("); else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); }");
            }
            else if (scalarKind == SpecialType.System_Boolean)
                b.Append(declaration).Append("writer.Text(member ? \"true\" : \"false\");");
            else
                b.Append(declaration).Append("writer.Text(member.ToString(").Append(formatProvider).Append("));");
            b.Append(" writer.EndElement(); }");
            if (omitNull) b.Append(" }");
        }
        b.Append("writer.EndElement(); }");
        string handler = b.ToString();
        var creation = SyntaxFactory.ParseExpression("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<" + full + ">(" +
            Literal(GetRoot(coreAssembly, model)) + ", static () => new " + full +
            "(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[0], " + Literal(rootNamespace) + ", " + handler + ")");
        return SymbolEqualityComparer.Default.Equals(constructors[0], Bound(creation)) ? handler : null;

        static bool DirectNamespace(string uri) => uri is not ("http://www.w3.org/XML/1998/namespace" or "http://www.w3.org/2000/xmlns/") &&
            uri.All(static c => c is >= '!' and <= '~');
        static bool AdditionalIntegral(SpecialType kind) => kind is SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64;
        static bool NullableScalar(IPropertySymbol p) => p.Type is INamedTypeSymbol
            { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        static SpecialType ScalarKind(IPropertySymbol p) => NullableScalar(p)
            ? ((INamedTypeSymbol)p.Type).TypeArguments[0].SpecialType : p.Type.SpecialType;

        // References remain trusted inputs, not authenticated publishers. Require genuine framework
        // definitions and their exact global spellings, never a source or name-only formatter.
        bool FormatterType(INamedTypeSymbol type, string name) =>
            SymbolEqualityComparer.Default.Equals(type, Framework(name)) && IsFrameworkType(module, type, name) &&
            !type.Locations.Any(l => l.IsInSource) && !IsErrorObsolete(type) && CanEmitType(binding, type) &&
            type.ContainingAssembly.Identity.Name is ("System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "System.Globalization" or "netstandard") &&
            (type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0x7c, 0xec, 0x85, 0xd7, 0xbe, 0xa7, 0x79, 0x8e }) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0xcc, 0x7b, 0x13, 0xff, 0xcd, 0x2d, 0xdd, 0x51 }) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0xb7, 0x7a, 0x5c, 0x56, 0x19, 0x34, 0xe0, 0x89 }));
        IMethodSymbol? Bound(ExpressionSyntax expression) => binding.Model.GetSpeculativeSymbolInfo(binding.Position,
            expression, SpeculativeBindingOption.BindAsExpression).Symbol as IMethodSymbol;
        static bool Ordinary(IMethodSymbol method) => method.DeclaredAccessibility == Accessibility.Public &&
            !method.IsVararg && method.Arity == 0 && !method.ReturnsByRef && !method.ReturnsByRefReadonly && !IsErrorObsolete(method) &&
            method.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional && !p.IsParams);
    }

    // Emits a one-pass deserializer for each model whose entire type graph is supported by the fast
    // path (scalars, nested objects, arrays, and List<T> collections). Returns the supported models so
    // Generate can emit the TryDeserialize override; reports a warning for each unsupported model.
    // See issue #279.
    private static List<INamedTypeSymbol> ComputeReadSupportedModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models)
    {
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var inProgress = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            var reason = IsReadSupportedModel(coreAssembly, module, models, supported, inProgress, model);
            if (reason is null)
                supported.Add(model);
        }
        return models.Where(m => supported.Contains(m)).ToList();
    }

    private static bool HasXmlOnCallback(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        s_xmlOnCallbackNames.Any(name => model.AllInterfaces.Any(i =>
            SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name))));

    private static IPropertySymbol? GetTextMember(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).FirstOrDefault(p => string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal));

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol named && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    private static string? IsReadSupportedModel(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, INamedTypeSymbol model)
    {
        if (model.TypeKind != TypeKind.Class || model.IsAbstract || model.IsRecord ||
            model.ContainingType is not null || model.IsGenericType ||
            model.DeclaredAccessibility != Accessibility.Public ||
            model.BaseType?.SpecialType != SpecialType.System_Object ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return "model is not an ordinary public nonnested nongeneric class";
        if (MappedFields(coreAssembly, model).Any()) return "model has mapped fields";
        if (UnmappedAttribute(model, coreAssembly) is not null) return "model has XmlUnmappedMemberHandling";
        var rootNs = GetRootNamespace(coreAssembly, model);
        if (rootNs.Length != 0 && (string.Equals(rootNs, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            string.Equals(rootNs, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
            rootNs.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF')))
            return "model has an unsupported root namespace";
        if (ScalarConstructor(coreAssembly, module, model, out _) is not null) return "model has a scalar constructor";
        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null)) return "model has an XmlConstructor";
        if (model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c)) is null)
            return "no public parameterless constructor";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        if (Find(coreAssembly, model, Include) is not null) return "model has XmlInclude";
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.IsRequired) return $"property '{textMember.Name}' is required";
            if (textMember.SetMethod is null) return $"property '{textMember.Name}' has no setter";
            if (textMember.SetMethod!.DeclaredAccessibility != Accessibility.Public) return $"property '{textMember.Name}' has a non-public setter";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (textMember.SetMethod?.IsInitOnly == true) return $"property '{textMember.Name}' is init-only";
            if (GetCreationHandling(coreAssembly, textMember) is not null) return $"property '{textMember.Name}' has creation handling";
            if (GetIgnoreCondition(coreAssembly, textMember) is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, textMember, "Text") is { } textArrayItemError) return textArrayItemError;
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            if (!(tt is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in Properties(model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue; // ignored member: not part of the serialized shape
            if (string.Equals(kind, "Text", StringComparison.Ordinal)) continue; // text member validated above
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !string.Equals(kind, "Attribute", StringComparison.Ordinal)) return $"property '{p.Name}' is not an element or attribute member";
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal) && GetNamespace(coreAssembly, p).Length != 0) return $"property '{p.Name}' has a namespace";
            if (p.IsRequired) return $"property '{p.Name}' is required";
            if (p.SetMethod is null) return $"property '{p.Name}' has no setter";
            if (p.SetMethod!.DeclaredAccessibility != Accessibility.Public) return $"property '{p.Name}' has a non-public setter";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (p.SetMethod?.IsInitOnly == true) return $"property '{p.Name}' is init-only";
            if (GetCreationHandling(coreAssembly, p) is not null) return $"property '{p.Name}' has creation handling";
            if (GetIgnoreCondition(coreAssembly, p) is not (null or 0)) return $"property '{p.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, p, kind) is { } arrayItemError) return arrayItemError;
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar)))
                    return $"property '{p.Name}' type is unsupported: attribute members must be scalars";
                continue;
            }
            var tr = IsReadSupportedType(coreAssembly, module, models, supported, inProgress, p.Type);
            if (tr is not null) return $"property '{p.Name}' type is unsupported: {tr}";
        }
        return null;
    }

    private static string? IsReadSupportedType(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol type)
    {
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank == 1 && array.ElementType.SpecialType == SpecialType.System_Byte)
                return "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return IsReadSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, array.ElementType);
        }
        if (type is INamedTypeSymbol named)
        {
            if (IsReadSupportedScalar(coreAssembly, named)) return null;
            if (IsSupportedCollectionType(module, named))
                return IsReadSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, named.TypeArguments[0]);
            if (named.TypeKind == TypeKind.Class && models.Exists(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsReadSupportedModel(coreAssembly, module, models, supported, inProgress, named);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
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
    private static string FastMethodName(INamedTypeSymbol model)
    {
        var name = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var sb = new StringBuilder();
        // Issue #361: mapping every non-alphanumeric character to '_' collided distinct fully qualified
        // names (class C in namespace A_B vs class B_C in namespace A both became global__A_B_C, emitting
        // duplicate pending classes and members). Each non-alphanumeric UTF-16 unit now escapes as a fixed-
        // width hexadecimal token — the same per-unit convention as SafeHint — so distinct names always map
        // to distinct identifiers and no shared state or emission-order disambiguation is needed.
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else sb.Append('_').Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
        }
        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    /// <summary>Supported collection container types (single-generic list/interface types); arrays are handled by callers.</summary>
    private static bool IsSupportedCollectionType(IModuleSymbol module, INamedTypeSymbol named)
    {
        if (!named.IsGenericType || named.TypeArguments.Length != 1) return false;
        return IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.List`1")
            || IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IList`1")
            || IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlyList`1")
            || IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.ICollection`1")
            || IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IEnumerable`1");
    }

    /// <summary>Collection element types: non-nullable scalars or registered models (null elements cannot be represented in a non-nullable element type).</summary>
    private static string? IsReadSupportedCollectionItem(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol itemType)
    {
        if (UnwrapNullable(coreAssembly, itemType) != itemType) return "collection item type is nullable; use a non-nullable element type";
        if (itemType is INamedTypeSymbol named)
        {
            if (IsReadSupportedScalar(coreAssembly, named)) return null;
            if (named.TypeKind == TypeKind.Class && models.Exists(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsReadSupportedModel(coreAssembly, module, models, supported, inProgress, named);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "collection item type '" + itemType.ToDisplayString() + "' is not a supported scalar or registered model";
    }

    private static string? IsWriteSupportedCollectionItem(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol itemType, bool extendedWriteScalars)
    {
        if (UnwrapNullable(coreAssembly, itemType) != itemType) return "collection item type is nullable; use a non-nullable element type";
        if (itemType is INamedTypeSymbol named)
        {
            if (IsWriteSupportedScalar(coreAssembly, named, extendedWriteScalars)) return null;
            if (named.TypeKind == TypeKind.Class && models.Exists(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, named, extendedWriteScalars);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "collection item type '" + itemType.ToDisplayString() + "' is not a supported scalar or registered model";
    }

    /// <summary>XML-escape the characters that are significant inside an attribute value (a namespace URI).</summary>
    private static string EscapeXmlAttribute(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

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
            : "global::System.Text.Xml.Internal.FastXmlReader.IsName(" + varName + ", " + Literal(xmlName) + ")";

    private static void EmitNilElement(StringBuilder b, string xmlName, string? childNs, INamedTypeSymbol model, HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals)
    {
        if (nsModels.Contains(model))
        {
            b.Append("    if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(NilElementText(xmlName, childNs ?? ""), supportsUtf8Literals)).Append("); else sb.Write(").Append(Utf8BytesExpr(NilElementText(xmlName), supportsUtf8Literals)).Append(");");
        }
        else
        {
            b.Append("    sb.Write(").Append(Utf8BytesExpr(NilElementText(xmlName), supportsUtf8Literals)).Append(");");
        }
    }

    private static string NilElementText(string name, string? ns = null) =>
        "<" + name + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" +
        (ns is null ? "" : " xmlns=\"" + EscapeXmlAttribute(ns) + "\"") + " />";

    private static bool CanEmitExtendedWriteScalars(IAssemblySymbol coreAssembly)
    {
        var buf = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastUtf8Buffer");
        if (buf is not INamedTypeSymbol bufType) return false;
        var paramTypes = bufType.GetMembers("WriteFormat").OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1)
            .Select(m => m.Parameters[0].Type)
            .ToArray();
        return paramTypes.Any(t => t.SpecialType == SpecialType.System_Int64) &&
               paramTypes.Any(t => t.SpecialType == SpecialType.System_Single) &&
               paramTypes.Any(t => t.SpecialType == SpecialType.System_Decimal) &&
               paramTypes.Any(t => string.Equals(t.ToDisplayString(), "System.DateTime", StringComparison.Ordinal)) &&
               paramTypes.Any(t => string.Equals(t.ToDisplayString(), "System.DateTimeOffset", StringComparison.Ordinal)) &&
               paramTypes.Any(t => string.Equals(t.ToDisplayString(), "System.TimeSpan", StringComparison.Ordinal)) &&
               paramTypes.Any(t => string.Equals(t.ToDisplayString(), "System.Guid", StringComparison.Ordinal));
    }

    private static bool CanEmitTrySkipElement(IAssemblySymbol coreAssembly)
    {
        var reader = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastXmlReader");
        if (reader is not INamedTypeSymbol readerType) return false;
        return readerType.GetMembers("TrySkipElement").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length == 1 &&
            m.Parameters[0].Type is INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments.Length: 1 } span &&
string.Equals(span.ContainingNamespace.ToDisplayString(), "System", StringComparison.Ordinal) &&
            span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
    }

    private static bool CanEmitSupportsFastDeserialize(IAssemblySymbol coreAssembly)
    {
        var ctx = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
        if (ctx is not INamedTypeSymbol ctxType) return false;
        return ctxType.GetMembers("SupportsFastDeserialize").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Protected &&
            m.Parameters.Length == 0 && m.ReturnType.SpecialType == SpecialType.System_Boolean);
    }

    private static bool CanEmitFastScalarReads(IAssemblySymbol coreAssembly)
    {
        var reader = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastXmlReader");
        if (reader is not INamedTypeSymbol readerType) return false;
        return readerType.GetMembers("TryReadInt32").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out &&
            m.Parameters[0].Type.SpecialType == SpecialType.System_Int32);
    }

    private static string? TryGetFastScalarReaderMethod(IAssemblySymbol coreAssembly, ITypeSymbol type)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is not INamedTypeSymbol named) return null;
        return named.SpecialType switch
        {
            SpecialType.System_Int32 => "TryReadInt32",
            SpecialType.System_Int64 => "TryReadInt64",
            SpecialType.System_Boolean => "TryReadBoolean",
            SpecialType.System_Double => "TryReadDouble",
            SpecialType.System_Single => "TryReadFloat",
            SpecialType.System_Decimal => "TryReadDecimal",
            SpecialType.System_DateTime => "TryReadDateTime",
            _ => named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) switch
            {
                "global::System.Guid" => "TryReadGuid",
                "global::System.DateTimeOffset" => "TryReadDateTimeOffset",
                _ => null
            }
        };
    }

    private static bool CanEmitPendingBuffer(IAssemblySymbol coreAssembly) =>
        coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.PendingBuffer`1") is INamedTypeSymbol;

    private static HashSet<INamedTypeSymbol> ComputeStructPendingModels(
        IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> readModels, bool canPendingBuffer)
    {
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        var structModels = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in readModels)
        {
            if (GetTextMember(coreAssembly, m) is null)
            {
                int elemCount = Properties(m).Count(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal));
                if (elemCount > 16) continue;
            }
            if (!CanReachSelfInStructLayout(coreAssembly, module, m, readSet, canPendingBuffer))
                structModels.Add(m);
        }
        return structModels;
    }

    private static bool CanReachSelfInStructLayout(
        IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol start, HashSet<INamedTypeSymbol> readSet, bool canPendingBuffer)
    {
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var stack = new Stack<INamedTypeSymbol>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            foreach (var p in Properties(cur))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readSet.Contains(nested))
                {
                    if (SymbolEqualityComparer.Default.Equals(nested, start)) return true;
                    if (visited.Add(nested)) stack.Push(nested);
                }
                else if (canPendingBuffer && TryGetCollectionItemModel(coreAssembly, module, t, readSet) is { } itemModel)
                {
                    // CoreCLR / NativeAOT rejects generic value-type layout cycles S -> PendingBuffer<S>.
                    if (SymbolEqualityComparer.Default.Equals(itemModel, start)) return true;
                    if (visited.Add(itemModel)) stack.Push(itemModel);
                }
            }
        }
        return false;
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithBuffers(
        IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> readModels,
        HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer)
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
                if (hasBuffers.Contains(m) || GetTextMember(coreAssembly, m) is not null) continue;
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                    var t = UnwrapNullable(coreAssembly, p.Type);
                    if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readSet.Contains(nested) && hasBuffers.Contains(nested))
                    {
                        hasBuffers.Add(m);
                        changed = true;
                        break;
                    }
                    if (TryGetCollectionItemModel(coreAssembly, module, t, readSet) is { } itemModel &&
                        (structModels.Contains(itemModel) || hasBuffers.Contains(itemModel)))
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

    private static INamedTypeSymbol? TryGetCollectionItemModel(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol unwrappedType, HashSet<INamedTypeSymbol> readSet)
    {
        ITypeSymbol? itemType = unwrappedType switch
        {
            IArrayTypeSymbol arr => arr.ElementType,
            INamedTypeSymbol listed when IsSupportedCollectionType(module, listed) => listed.TypeArguments[0],
            _ => null
        };
        if (itemType is null) return null;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        return itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && readSet.Contains(nn) ? nn : null;
    }

    private static bool UsesPendingBuffer(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol propType, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer)
    {
        if (!canPendingBuffer) return false;
        var t = UnwrapNullable(coreAssembly, propType);
        ITypeSymbol? itemType = t switch
        {
            IArrayTypeSymbol arr => arr.ElementType,
            INamedTypeSymbol listed when IsSupportedCollectionType(module, listed) => listed.TypeArguments[0],
            _ => null
        };
        if (itemType is null) return false;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        return itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && structModels.Contains(nn);
    }

    private static bool CanEmitTryConsumeNilElementBody(IAssemblySymbol coreAssembly)
    {
        var reader = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastXmlReader");
        if (reader is not INamedTypeSymbol readerType) return false;
        return readerType.GetMembers("TryConsumeNilElementBody").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length == 0);
    }

    private static bool CanEmitTrySerializeBufferWriter(IAssemblySymbol coreAssembly)
    {
        var ctx = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
        var buf = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastUtf8Buffer");
        if (ctx is not INamedTypeSymbol ctxType || buf is not INamedTypeSymbol bufType) return false;
        bool hasCtxMethod = ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length == 3 &&
            m.Parameters[2].RefKind == RefKind.None &&
            m.Parameters[2].Type is INamedTypeSymbol { Name: "IBufferWriter", TypeArguments.Length: 1 } bw &&
string.Equals(bw.ContainingNamespace.ToDisplayString(), "System.Buffers", StringComparison.Ordinal) &&
            bw.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        bool hasBufCopyTo = bufType.GetMembers("CopyTo").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
            m.Parameters.Length == 1 &&
            m.Parameters[0].Type is INamedTypeSymbol { Name: "IBufferWriter", TypeArguments.Length: 1 } bw &&
string.Equals(bw.ContainingNamespace.ToDisplayString(), "System.Buffers", StringComparison.Ordinal) &&
            bw.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        return hasCtxMethod && hasBufCopyTo;
    }

    private static bool CanEmitTrySerializeStream(IAssemblySymbol coreAssembly)
    {
        var ctx = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
        var buf = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastUtf8Buffer");
        if (ctx is not INamedTypeSymbol ctxType || buf is not INamedTypeSymbol bufType) return false;
        bool hasCtxMethod = ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public &&
            m.ReturnType.SpecialType == SpecialType.System_Boolean &&
            m.Parameters.Length == 3 &&
            m.Parameters[2].RefKind == RefKind.None &&
string.Equals(m.Parameters[2].Type.ToDisplayString(), "System.IO.Stream", StringComparison.Ordinal));
        bool hasBufSpan = bufType.GetMembers("WrittenSpan").OfType<IPropertySymbol>().Any(p =>
            !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public && p.GetMethod is not null);
        return hasCtxMethod && hasBufSpan;
    }

    private static bool CanEmitTrySerializeToString(IAssemblySymbol coreAssembly)
    {
        var ctx = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
        var buf = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Internal.FastUtf8Buffer");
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
    }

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
        string name = named.ToDisplayString();
        return name is ("System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid") &&
            coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols).Any(a =>
                SymbolEqualityComparer.Default.Equals(named, a.GetTypeByMetadataName(name) ?? a.ResolveForwardedType(name)));
    }


    private static bool IsReadSupportedScalar(IAssemblySymbol coreAssembly, INamedTypeSymbol named)
    {
        if (named.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or
            SpecialType.System_Decimal)
            return true;
        string name = named.ToDisplayString();
        return name is ("System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid") &&
            coreAssembly.Modules.SelectMany(m => m.ReferencedAssemblySymbols).Any(a =>
                SymbolEqualityComparer.Default.Equals(named, a.GetTypeByMetadataName(name) ?? a.ResolveForwardedType(name)));
    }

    /// <summary>Models whose generated read/write methods must handle namespaces: those that declare a namespaced element member, or
    /// those referenced (as a nested model or collection item) by a namespaced element member and so serialized in a namespace context.
    /// Models outside this set keep their existing generated bytes (so golden-file expectations are unchanged).</summary>
    private static HashSet<INamedTypeSymbol> ComputeNamespaceModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
            if (GetRootNamespace(coreAssembly, m).Length != 0 ||
                Properties(m).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal) &&
                    (GetNamespace(coreAssembly, p).Length != 0 ||
                     (GetArrayItem(coreAssembly, p, out _, out var itemNs) && !string.IsNullOrEmpty(itemNs)))))
                set.Add(m);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in set.ToArray())
            {
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                    var t = UnwrapNullable(coreAssembly, p.Type);
                    if (t is IArrayTypeSymbol array) t = array.ElementType;
                    else if (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)) t = listed.TypeArguments[0];
                    if (t is INamedTypeSymbol named && models.Exists(x => SymbolEqualityComparer.Default.Equals(x, named)) && set.Add(named))
                        changed = true;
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

    /// <summary>Emits an opening element tag for a property with no attributes of its own: "&lt;name" then a conditional xmlns then "&gt;".</summary>
    private static void EmitOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportsUtf8Literals, string? emptyCloseVar = null)
    {
        var xmlName = GetMemberName(coreAssembly, p);
        if (nsModels.Contains(model))
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            var ns = PropertyNamespace(coreAssembly, p);
            b.Append("if (").Append(NamespaceCondition(ns)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (ns is null ? "" : EscapeXmlAttribute(ns)) + "\"", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (emptyCloseVar is not null)
            {
                b.Append("int ").Append(emptyCloseVar).Append(" = sb.Length;");
                b.AppendLine();
            }
            b.Append("sb.WriteByte((byte)'>');");
            b.AppendLine();
        }
        else if (emptyCloseVar is not null)
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("int ").Append(emptyCloseVar).Append(" = sb.Length;");
            b.AppendLine();
            b.Append("sb.WriteByte((byte)'>');");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitPendingClass(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> hasBuffers, bool canPendingBuffer)
    {
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        b.Append(isStruct ? "private struct " : "private sealed class ").Append(pending).Append(" {");
        b.AppendLine();
        var attrProps = Properties(model).Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)).ToArray();
        for (int i = 0; i < attrProps.Length; i++)
        {
            var attrType = attrProps[i].Type;
            b.Append("    public ").Append(attrType.ToDisplayString(NullableFullyQualifiedFormat)).Append(" A").Append(i);
            if (!isStruct) b.Append(" = ").Append(attrType.IsReferenceType ? "null!" : "default");
            b.Append(';');
            b.AppendLine();
            b.Append("    public bool A").Append(i).Append("Seen;");
            b.AppendLine();
        }
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            b.Append("    public ").Append(textMember.Type.ToDisplayString(NullableFullyQualifiedFormat)).Append(" B0");
            if (!isStruct) b.Append(" = ").Append(textMember.Type.IsReferenceType ? "null!" : "default");
            b.Append(';');
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            for (int i = 0; i < props.Length; i++)
            {
                var pType = props[i].Type;
                bool isBufField = UsesPendingBuffer(coreAssembly, module, pType, structModels, canPendingBuffer);
                var unwrapped = UnwrapNullable(coreAssembly, pType);
                bool isNestedStruct = unwrapped is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && structModels.Contains(nm);
                b.Append("    public ").Append(PendingType(coreAssembly, module, pType, readModels, structModels, canPendingBuffer)).Append(" B").Append(i);
                if (!isStruct && !isBufField && !isNestedStruct)
                    b.Append(" = ").Append(pType.IsReferenceType ? "null!" : "default");
                b.Append(';');
                b.AppendLine();
                b.Append("    public bool B").Append(i).Append("Seen;");
                b.AppendLine();
                if ((isBufField || isNestedStruct) && MemberNullable(props[i], pType, output: false))
                {
                    b.Append("    public bool B").Append(i).Append("Null;");
                    b.AppendLine();
                }
            }
            if (props.Length > 0)
            {
                if (props.Length <= 16)
                    b.Append("    public ulong Ord;");
                else
                    b.Append("    public readonly int[] Ord = new int[").Append(props.Length.ToString(CultureInfo.InvariantCulture)).Append("];");
                b.AppendLine();
                b.Append("    public int OrdN;");
                b.AppendLine();
            }
            if (hasBuffers.Contains(model))
            {
                b.Append("    public void Dispose() {");
                b.AppendLine();
                var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
                for (int i = 0; i < props.Length; i++)
                {
                    var unwrapped = UnwrapNullable(coreAssembly, props[i].Type);
                    if (unwrapped is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && hasBuffers.Contains(nested))
                    {
                        if (structModels.Contains(nested))
                            b.Append("        B").Append(i).Append(".Dispose();");
                        else
                            b.Append("        B").Append(i).Append("?.Dispose();");
                        b.AppendLine();
                    }
                    else if (UsesPendingBuffer(coreAssembly, module, props[i].Type, structModels, canPendingBuffer))
                    {
                        var itemModel = TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet);
                        if (itemModel is not null && hasBuffers.Contains(itemModel))
                        {
                            b.Append("        var __s").Append(i).Append(" = B").Append(i).Append(".MutableSpan;");
                            b.AppendLine();
                            b.Append("        for (int __i = 0; __i < __s").Append(i).Append(".Length; __i++) __s").Append(i).Append("[__i].Dispose();");
                            b.AppendLine();
                        }
                        b.Append("        B").Append(i).Append(".Dispose();");
                        b.AppendLine();
                    }
                    else if (TryGetCollectionItemModel(coreAssembly, module, unwrapped, readSet) is { } clsItem && hasBuffers.Contains(clsItem))
                    {
                        b.Append("        if (B").Append(i).Append(" is not null) foreach (var __x in B").Append(i).Append(") __x.Dispose();");
                        b.AppendLine();
                    }
                }
                b.Append("    }");
                b.AppendLine();
            }
        }
        b.Append('}');
        b.AppendLine();
    }

    private static string PendingType(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is INamedTypeSymbol named)
        {
            if (IsReadSupportedScalar(coreAssembly, named)) return type.ToDisplayString(NullableFullyQualifiedFormat);
            if (named.TypeKind == TypeKind.Class && readModels.Contains(named)) return "Pending" + FastMethodName(named);
        }
        if (t is IArrayTypeSymbol array)
        {
            var itemNamed = UnwrapNullable(coreAssembly, array.ElementType);
            if (canPendingBuffer && itemNamed is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && structModels.Contains(nm))
                return "global::System.Text.Xml.Internal.PendingBuffer<Pending" + FastMethodName(nm) + ">";
            return "System.Collections.Generic.List<" + PendingType(coreAssembly, module, array.ElementType, readModels, structModels, canPendingBuffer) + ">";
        }
        if (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed))
        {
            var itemNamed = UnwrapNullable(coreAssembly, listed.TypeArguments[0]);
            if (canPendingBuffer && itemNamed is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && structModels.Contains(nm))
                return "global::System.Text.Xml.Internal.PendingBuffer<Pending" + FastMethodName(nm) + ">";
            return "System.Collections.Generic.List<" + PendingType(coreAssembly, module, listed.TypeArguments[0], readModels, structModels, canPendingBuffer) + ">";
        }
        return type.ToDisplayString(NullableFullyQualifiedFormat);
    }

    private static void EmitReadMethod(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> hasBuffers,
        HashSet<INamedTypeSymbol> nsModels, bool supportsUtf8Literals, bool canSkipElement, bool canConsumeNilBody, bool canFastScalars, bool canPendingBuffer)
    {
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        bool needsDispose = hasBuffers.Contains(model);
        string failStmt = needsDispose ? "goto __fail;" : (isStruct ? "return false;" : "return null;");
        if (isStruct)
        {
            b.Append("private static bool Read").Append(simple).Append("(ref global::System.Text.Xml.Internal.FastXmlReader r, out ").Append(pending).Append(" p) {");
            b.AppendLine();
            b.Append("p = default;");
            b.AppendLine();
            b.Append("if (r.StructuralError) ").Append(failStmt);
            b.AppendLine();
        }
        else
        {
            b.Append("private static ").Append(pending).Append("? Read").Append(simple).Append("(ref global::System.Text.Xml.Internal.FastXmlReader r) {");
            b.AppendLine();
            if (!needsDispose)
            {
                b.Append("if (r.StructuralError) return null;");
                b.AppendLine();
            }
            b.Append("var p = new ").Append(pending).Append("();");
            b.AppendLine();
            if (needsDispose)
            {
                b.Append("try {");
                b.AppendLine();
                b.Append("if (r.StructuralError) goto __fail;");
                b.AppendLine();
            }
        }
        var attrProps = Properties(model).Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)).ToArray();
        var textMember = GetTextMember(coreAssembly, model);
        if (attrProps.Length > 0)
        {
            for (int i = 0; i < attrProps.Length; i++)
                b.Append("var __a").Append(i).Append(" = r.ReadAttribute(").Append(Literal(GetMemberName(coreAssembly, attrProps[i]))).Append(");").AppendLine();
            b.Append("if (r.StructuralError) ").Append(failStmt);
            b.AppendLine();
            for (int i = 0; i < attrProps.Length; i++)
                if (Find(coreAssembly, attrProps[i], Required) is not null)
                    b.Append("if (__a").Append(i).Append(" is null) ").Append(failStmt).AppendLine();
            for (int i = 0; i < attrProps.Length; i++)
                b.Append("if (__a").Append(i).Append(" is not null) { p.A").Append(i).Append(" = ").Append(EmitScalarParse(coreAssembly, attrProps[i].Type, string.Create(CultureInfo.InvariantCulture, $"__a{i}"))).Append("; p.A").Append(i).Append("Seen = true; }").AppendLine();
        }
        if (textMember is not null)
        {
            b.Append("var __t0 = r.ReadText();");
            b.AppendLine();
            b.Append("if (r.StructuralError) ").Append(failStmt);
            b.AppendLine();
            if (IsNullableValueType(textMember.Type))
                b.Append("p.B0 = __t0.Length == 0 ? null : ").Append(EmitScalarParse(coreAssembly, textMember.Type, "__t0")).Append(';');
            else
                b.Append("p.B0 = ").Append(EmitScalarParse(coreAssembly, textMember.Type, "__t0")).Append(';');
            b.AppendLine();
            b.Append(isStruct ? "return true;" : "return p;");
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            bool packedOrd = props.Length <= 16;
            if (attrProps.Length > 0)
            {
                bool hasRequiredElement = props.Any(pr => Find(coreAssembly, pr, Required) is not null);
                if (hasRequiredElement)
                    b.Append("if (r.IsSelfClosing) ").Append(failStmt);
                else
                    b.Append("if (r.IsSelfClosing) return ").Append(isStruct ? "true;" : "p;");
                b.AppendLine();
            }
            b.Append("while (true) {");
            b.AppendLine();
            b.Append("    if (!r.NextTag(out var __tag)) {");
            b.AppendLine();
            b.Append("        if (__tag.Length == 0 || r.StructuralError) ").Append(failStmt);
            b.AppendLine();
            for (int i = 0; i < props.Length; i++)
                if (Find(coreAssembly, props[i], Required) is not null)
                    b.Append("        if (!p.B").Append(i).Append("Seen) ").Append(failStmt).AppendLine();
            b.Append("        return ").Append(isStruct ? "true;" : "p;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
            b.Append("    if (r.HasNamespacePrefix) ").Append(failStmt);
            b.AppendLine();
            for (int i = 0; i < props.Length; i++)
                EmitReadProperty(b, coreAssembly, module, props[i], readModels, structModels, nsModels, model, string.Create(CultureInfo.InvariantCulture, $"p.B{i}"), i, supportsUtf8Literals, canConsumeNilBody, canFastScalars, packedOrd, canPendingBuffer, failStmt);
            if (canSkipElement)
            {
                b.Append("    if (!r.TrySkipElement(__tag)) ").Append(failStmt);
                b.AppendLine();
                b.Append("    continue;");
                b.AppendLine();
            }
            else
            {
                b.Append("    ").Append(failStmt);
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        if (needsDispose)
        {
            if (isStruct)
            {
                b.Append("__fail: p.Dispose(); return false;");
                b.AppendLine();
            }
            else
            {
                b.Append("__fail: p.Dispose(); return null;");
                b.AppendLine();
                b.Append("} catch { p.Dispose(); throw; }");
                b.AppendLine();
            }
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitMaterialize(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        bool isStruct = structModels.Contains(model);
        b.Append("private static ").Append(full).Append(" Materialize").Append(simple).Append('(').Append(isStruct ? "in " : "").Append(pending).Append(" p) {");
        b.AppendLine();
        b.Append("    var m = new ").Append(full).Append("();");
        b.AppendLine();
        var attrProps = Properties(model).Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)).ToArray();
        for (int i = 0; i < attrProps.Length; i++)
        {
            var p = attrProps[i];
            var force = IsNullableValueType(p.Type) || (p.Type.IsReferenceType && p.Type.NullableAnnotation == NullableAnnotation.Annotated && !MemberNullable(p, p.Type, output: false)) ? "!" : "";
            b.Append("    if (p.A").Append(i).Append("Seen) m.").Append(Escape(p.Name)).Append(" = p.A").Append(i).Append(force).Append(';');
            b.AppendLine();
        }
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            var prop = Escape(textMember.Name);
            var force = IsNullableValueType(textMember.Type) || (textMember.Type.IsReferenceType && textMember.Type.NullableAnnotation == NullableAnnotation.Annotated && !MemberNullable(textMember, textMember.Type, output: false)) ? "!" : "";
            b.Append("    m.").Append(prop).Append(" = p.B0").Append(force).Append(';');
            b.AppendLine();
            b.Append("    return m;");
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            if (props.Length > 0)
            {
                b.Append("    for (int __k = 0; __k < p.OrdN; __k++)");
                b.AppendLine();
                b.Append("    {");
                b.AppendLine();
                if (props.Length <= 16)
                    b.Append("        int __slot = (int)((p.Ord >> (__k * 4)) & 0xFUL);");
                else
                    b.Append("        int __slot = p.Ord[__k];");
                b.AppendLine();
                b.Append("        switch (__slot)");
                b.AppendLine();
                b.Append("        {");
                b.AppendLine();
                for (int i = 0; i < props.Length; i++)
                {
                    b.Append("            case ").Append(i).Append(": ");
                    EmitMaterializeProperty(b, coreAssembly, module, props[i], readModels, structModels, canPendingBuffer, i);
                    b.Append("                break;");
                    b.AppendLine();
                }
                b.Append("        }");
                b.AppendLine();
                b.Append("    }");
                b.AppendLine();
            }
            b.Append("    return m;");
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitMaterializeProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer, int i)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t is INamedTypeSymbol named && IsReadSupportedScalar(coreAssembly, named))
        {
            var force = IsNullableValueType(p.Type) || (p.Type.IsReferenceType && p.Type.NullableAnnotation == NullableAnnotation.Annotated && !MemberNullable(p, p.Type, output: false)) ? "!" : "";
            b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(force).Append(';');
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readModels.Contains(nested))
        {
            if (structModels.Contains(nested))
            {
                if (MemberNullable(p, p.Type, output: false))
                    b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append("Null ? null! : Materialize").Append(FastMethodName(nested)).Append("(in p.B").Append(i).Append(");");
                else
                    b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = Materialize").Append(FastMethodName(nested)).Append("(in p.B").Append(i).Append(");");
            }
            else
            {
                b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(" is null ? null! : Materialize").Append(FastMethodName(nested)).Append("(p.B").Append(i).Append(");");
            }
            b.AppendLine();
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            EmitMaterializeCollection(b, coreAssembly, module, p, readModels, structModels, canPendingBuffer, i);
        }
    }

    private static void EmitMaterializeCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, bool canPendingBuffer, int i)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var isList = t is INamedTypeSymbol listed && listed.IsGenericType;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var isNestedPending = itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && readModels.Contains(nn);
        if (isNestedPending)
        {
            bool isStructItem = structModels.Contains((INamedTypeSymbol)itemNamed);
            bool usesBuf = canPendingBuffer && isStructItem;
            b.Append("    if (p.B").Append(i).Append("Seen) {");
            b.AppendLine();
            if (usesBuf)
            {
                bool hasNullFlag = MemberNullable(p, p.Type, output: false);
                if (hasNullFlag)
                {
                    b.Append("        if (p.B").Append(i).Append("Null) m.").Append(prop).Append(" = null!;");
                    b.AppendLine();
                    b.Append("        else {");
                    b.AppendLine();
                }
                b.Append("            var __span = p.B").Append(i).Append(".Span;");
                b.AppendLine();
                if (isList)
                {
                    b.Append("            var __items = new System.Collections.Generic.List<").Append(itemType.ToDisplayString(NullableFullyQualifiedFormat)).Append(">(__span.Length);");
                    b.AppendLine();
                    b.Append("            for (int __j = 0; __j < __span.Length; __j++) __items.Add(Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(in __span[__j]));");
                    b.AppendLine();
                    b.Append("            m.").Append(prop).Append(" = __items;");
                    b.AppendLine();
                }
                else
                {
                    b.Append("            if (__span.Length == 0) m.").Append(prop).Append(" = global::System.Array.Empty<").Append(itemType.ToDisplayString(NullableFullyQualifiedFormat)).Append(">();");
                    b.AppendLine();
                    b.Append("            else {");
                    b.AppendLine();
                    b.Append("                var __arr = new ").Append(itemType.ToDisplayString(NullableFullyQualifiedFormat)).Append("[__span.Length];");
                    b.AppendLine();
                    b.Append("                for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(in __span[__j]);");
                    b.AppendLine();
                    b.Append("                m.").Append(prop).Append(" = __arr;");
                    b.AppendLine();
                    b.Append("            }");
                    b.AppendLine();
                }
                if (hasNullFlag)
                {
                    b.Append("        }");
                    b.AppendLine();
                }
            }
            else
            {
                b.Append("        if (p.B").Append(i).Append(" is not null) {");
                b.AppendLine();
                if (isList)
                {
                    b.Append("            var __items = new System.Collections.Generic.List<").Append(itemType.ToDisplayString(NullableFullyQualifiedFormat)).Append(">(p.B").Append(i).Append(".Count);");
                    b.AppendLine();
                    if (isStructItem)
                        b.Append("            for (int __j = 0; __j < p.B").Append(i).Append(".Count; __j++) { var __it = p.B").Append(i).Append("[__j]; __items.Add(Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(in __it)); }");
                    else
                        b.Append("            foreach (var __it in p.B").Append(i).Append(") __items.Add(Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(__it));");
                    b.AppendLine();
                    b.Append("            m.").Append(prop).Append(" = __items;");
                    b.AppendLine();
                }
                else
                {
                    b.Append("            var __arr = new ").Append(itemType.ToDisplayString(NullableFullyQualifiedFormat)).Append("[p.B").Append(i).Append(".Count];");
                    b.AppendLine();
                    if (isStructItem)
                        b.Append("            for (int __j = 0; __j < __arr.Length; __j++) { var __it = p.B").Append(i).Append("[__j]; __arr[__j] = Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(in __it); }");
                    else
                        b.Append("            for (int __j = 0; __j < __arr.Length; __j++) __arr[__j] = Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(p.B").Append(i).Append("[__j]);");
                    b.AppendLine();
                    b.Append("            m.").Append(prop).Append(" = __arr;");
                    b.AppendLine();
                }
                b.Append("        } else m.").Append(prop).Append(" = null!;");
                b.AppendLine();
            }
            b.Append("    }");
            b.AppendLine();
        }
        else
        {
            if (isList)
                b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(';');
            else
                b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(" is null ? null! : p.B").Append(i).Append(".ToArray();");
            b.AppendLine();
        }
    }

    private static void EmitReadProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model,
        string bufferVar, int slot, bool supportsUtf8Literals, bool canConsumeNilBody, bool canFastScalars, bool packedOrd, bool canPendingBuffer, string failStmt)
    {
        var xmlName = GetMemberName(coreAssembly, p);
        var ns = PropertyNamespace(coreAssembly, p);
        var nsCheck = " && r.NamespaceUri == " + (ns is null ? "null" : Literal(ns));
        string ordPush = packedOrd
            ? string.Create(CultureInfo.InvariantCulture, $"p.Ord |= ((ulong){slot} << (p.OrdN * 4)); p.OrdN++;")
            : string.Create(CultureInfo.InvariantCulture, $"p.Ord[p.OrdN] = {slot}; p.OrdN++;");
        var t = UnwrapNullable(coreAssembly, p.Type);
        var covObj = t as INamedTypeSymbol;
        bool isNestedStruct = covObj is not null && covObj.TypeKind == TypeKind.Class && structModels.Contains(covObj);
        bool isBufField = UsesPendingBuffer(coreAssembly, module, p.Type, structModels, canPendingBuffer);
        b.Append("    if (").Append(TagEqualsExpr("__tag", xmlName, supportsUtf8Literals)).Append(nsCheck).Append(") {");
        b.AppendLine();
        if (MemberNullable(p, p.Type, output: false))
        {
            b.Append("        if (r.IsNilElement()) {");
            b.AppendLine();
            if (canConsumeNilBody)
                b.Append("            if (!r.TryConsumeNilElementBody()) ").Append(failStmt);
            else
                b.Append("            if (!r.IsSelfClosing || r.StructuralError) ").Append(failStmt);
            b.AppendLine();
            b.Append("            if (").Append(bufferVar).Append("Seen) ").Append(failStmt);
            b.AppendLine();
            if (isNestedStruct || isBufField)
                b.Append("            ").Append(bufferVar).Append("Null = true;");
            else
                b.Append("            ").Append(bufferVar).Append(" = null!;");
            b.AppendLine();
            b.Append("            ").Append(ordPush);
            b.AppendLine();
            b.Append("            ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("            continue;");
            b.AppendLine();
            b.Append("        }");
            b.AppendLine();
        }
        bool branchModelAttrs = covObj is not null && covObj.TypeKind == TypeKind.Class
            && readModels.Contains(covObj) && HasAttributeProperties(coreAssembly, covObj);
        bool branchAttrSelfClosing = branchModelAttrs && GetTextMember(coreAssembly, covObj!) is null;
        if (covObj is not null && covObj.SpecialType == SpecialType.System_String)
        {
            b.Append("        if (!r.HasAttributes && r.IsSelfClosing) {");
            b.AppendLine();
            b.Append("            if (").Append(bufferVar).Append("Seen) ").Append(failStmt);
            b.AppendLine();
            b.Append("            ").Append(bufferVar).Append(" = string.Empty;");
            b.AppendLine();
            b.Append("            ").Append(ordPush);
            b.AppendLine();
            b.Append("            ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("            continue;");
            b.AppendLine();
            b.Append("        }");
            b.AppendLine();
        }
        bool covNested = !branchAttrSelfClosing && covObj is not null && covObj.TypeKind == TypeKind.Class && readModels.Contains(covObj)
            && GetTextMember(coreAssembly, covObj) is null && !HasRequiredMember(coreAssembly, covObj);
        bool covColl = !covNested && !branchAttrSelfClosing && (t is IArrayTypeSymbol || (t is INamedTypeSymbol covListed && IsSupportedCollectionType(module, covListed)));
        if (covNested || covColl)
        {
            b.Append("        if (!r.HasAttributes && r.IsSelfClosing) {");
            b.AppendLine();
            b.Append("            if (").Append(bufferVar).Append("Seen) ").Append(failStmt);
            b.AppendLine();
            if (covNested)
            {
                if (isNestedStruct)
                    b.Append("            ").Append(bufferVar).Append(" = default;");
                else
                    b.Append("            ").Append(bufferVar).Append(" = new Pending").Append(FastMethodName(covObj!)).Append("();");
                b.AppendLine();
            }
            else if (isBufField)
            {
                b.Append("            ").Append(bufferVar).Append(" = default;");
                b.AppendLine();
            }
            else
            {
                b.Append("            ").Append(bufferVar).Append(" = new System.Collections.Generic.List<").Append(CollectionItemDisplay(coreAssembly, module, t, readModels)).Append(">();");
                b.AppendLine();
            }
            b.Append("            ").Append(ordPush);
            b.AppendLine();
            b.Append("            ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("            continue;");
            b.AppendLine();
            b.Append("        }");
            b.AppendLine();
        }
        if (branchAttrSelfClosing)
        {
            b.Append("        if (r.IsNilElement() || r.StructuralError) ").Append(failStmt);
            b.AppendLine();
        }
        else if (branchModelAttrs)
        {
            b.Append("        if (r.IsSelfClosing || r.IsNilElement() || r.StructuralError) ").Append(failStmt);
            b.AppendLine();
        }
        else
        {
            b.Append("        if (r.HasAttributes || r.IsSelfClosing || r.StructuralError) ").Append(failStmt);
            b.AppendLine();
        }
        b.Append("        if (").Append(bufferVar).Append("Seen) ").Append(failStmt);
        b.AppendLine();
        if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, p.Type) : null;
            if (fastRead is not null)
            {
                b.Append("        if (!r.").Append(fastRead).Append("(out var __sv)) ").Append(failStmt);
                b.AppendLine();
                b.Append("        ").Append(bufferVar).Append(" = __sv;");
                b.AppendLine();
            }
            else
            {
                b.Append("        var __txt = r.ReadText();");
                b.AppendLine();
                b.Append("        if (r.StructuralError) ").Append(failStmt);
                b.AppendLine();
                b.Append("        ").Append(bufferVar).Append(" = ").Append(EmitScalarParse(coreAssembly, p.Type, "__txt")).Append(';');
                b.AppendLine();
            }
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readModels.Contains(nested))
        {
            if (isNestedStruct)
            {
                b.Append("        if (!Read").Append(FastMethodName(nested)).Append("(ref r, out ").Append(bufferVar).Append(")) ").Append(failStmt);
                b.AppendLine();
            }
            else
            {
                b.Append("        var __v = Read").Append(FastMethodName(nested)).Append("(ref r);");
                b.AppendLine();
                b.Append("        if (__v is null) ").Append(failStmt);
                b.AppendLine();
                b.Append("        ").Append(bufferVar).Append(" = __v;");
                b.AppendLine();
            }
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            EmitReadCollection(b, coreAssembly, module, p, readModels, structModels, nsModels, model, bufferVar, supportsUtf8Literals, canFastScalars, canPendingBuffer, failStmt);
        }
        b.Append("        ").Append(ordPush);
        b.AppendLine();
        b.Append("        ").Append(bufferVar).Append("Seen = true;");
        b.AppendLine();
        b.Append("        continue;");
        b.AppendLine();
        b.Append("    }");
        b.AppendLine();
    }

    private static bool HasRequiredMember(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).Any(pr => Find(coreAssembly, pr, Required) is not null);

    private static string CollectionItemDisplay(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol t, List<INamedTypeSymbol> readModels)
    {
        var itemType = t is IArrayTypeSymbol array ? (ITypeSymbol)array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        return itemNamed is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && readModels.Contains(nm)
            ? "Pending" + FastMethodName((INamedTypeSymbol)itemNamed)
            : itemType.ToDisplayString(NullableFullyQualifiedFormat);
    }

    private static void EmitReadCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> structModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model,
        string bufferVar, bool supportsUtf8Literals, bool canFastScalars, bool canPendingBuffer, string failStmt)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        bool isBuf = UsesPendingBuffer(coreAssembly, module, p.Type, structModels, canPendingBuffer);
        if (!isBuf)
        {
            var itemDisplay = CollectionItemDisplay(coreAssembly, module, t, readModels);
            b.Append("var __list = new System.Collections.Generic.List<").Append(itemDisplay).Append(">();");
            b.AppendLine();
            b.Append(bufferVar).Append(" = __list;");
            b.AppendLine();
        }
        b.Append("while (r.NextTag(out var __it)) {");
        b.AppendLine();
        GetArrayItem(coreAssembly, p, out var rawItemName, out var rawItemNs);
        var itemName = rawItemName ?? "Item";
        var itemNs = string.IsNullOrEmpty(rawItemNs) ? null : rawItemNs;
        var itemNsCheck = itemNs is null
            ? " || r.NamespaceUri != null"
            : " || !string.Equals(r.NamespaceUri, " + Literal(itemNs) + ", global::System.StringComparison.Ordinal)";
        if (itemNamed is INamedTypeSymbol si && si.SpecialType == SpecialType.System_String)
        {
            b.Append("    if (!").Append(TagEqualsExpr("__it", itemName, supportsUtf8Literals)).Append(" || r.HasAttributes || r.HasNamespacePrefix").Append(itemNsCheck).Append(") ").Append(failStmt);
            b.AppendLine();
            b.Append("    if (r.IsSelfClosing) { __list.Add(string.Empty); continue; }");
        }
        else if (itemNamed is INamedTypeSymbol attrItem && attrItem.TypeKind == TypeKind.Class && readModels.Contains(attrItem)
            && HasAttributeProperties(coreAssembly, attrItem) && GetTextMember(coreAssembly, attrItem) is null)
        {
            b.Append("    if (!").Append(TagEqualsExpr("__it", itemName, supportsUtf8Literals)).Append(" || r.HasNamespacePrefix").Append(itemNsCheck).Append(") ").Append(failStmt);
            b.AppendLine();
            b.Append("    if (r.IsNilElement() || r.StructuralError) ").Append(failStmt);
        }
        else if (itemNamed is INamedTypeSymbol nmItem && nmItem.TypeKind == TypeKind.Class && readModels.Contains(nmItem)
            && GetTextMember(coreAssembly, nmItem) is null && !HasRequiredMember(coreAssembly, nmItem))
        {
            b.Append("    if (!").Append(TagEqualsExpr("__it", itemName, supportsUtf8Literals)).Append(" || r.HasAttributes || r.HasNamespacePrefix").Append(itemNsCheck).Append(") ").Append(failStmt);
            b.AppendLine();
            if (isBuf)
                b.Append("    if (r.IsSelfClosing) { ").Append(bufferVar).Append(".AddSlot() = default; continue; }");
            else if (structModels.Contains(nmItem))
                b.Append("    if (r.IsSelfClosing) { __list.Add(default); continue; }");
            else
                b.Append("    if (r.IsSelfClosing) { __list.Add(new Pending").Append(FastMethodName(nmItem)).Append("()); continue; }");
        }
        else
        {
            bool elseModelAttrs = itemNamed is INamedTypeSymbol enAttr && enAttr.TypeKind == TypeKind.Class
                && readModels.Contains(enAttr) && HasAttributeProperties(coreAssembly, enAttr);
            b.Append("    if (!").Append(TagEqualsExpr("__it", itemName, supportsUtf8Literals)).Append(elseModelAttrs ? "" : " || r.HasAttributes").Append(" || r.HasNamespacePrefix || r.IsSelfClosing").Append(itemNsCheck).Append(") ").Append(failStmt);
            if (elseModelAttrs)
            {
                b.AppendLine();
                b.Append("    if (r.IsNilElement() || r.StructuralError) ").Append(failStmt);
            }
        }
        b.AppendLine();
        if (itemNamed is INamedTypeSymbol n && IsReadSupportedScalar(coreAssembly, n))
        {
            string? fastRead = canFastScalars ? TryGetFastScalarReaderMethod(coreAssembly, itemType) : null;
            if (fastRead is not null)
            {
                b.Append("    if (!r.").Append(fastRead).Append("(out var __isv)) ").Append(failStmt);
                b.AppendLine();
                b.Append("    __list.Add(__isv);");
                b.AppendLine();
            }
            else
            {
                b.Append("    var __itTxt = r.ReadText();");
                b.AppendLine();
                b.Append("    if (r.StructuralError) ").Append(failStmt);
                b.AppendLine();
                b.Append("    __list.Add(").Append(EmitScalarParse(coreAssembly, itemType, "__itTxt")).Append(");");
                b.AppendLine();
            }
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && readModels.Contains(nn))
        {
            if (isBuf)
            {
                b.Append("    if (!Read").Append(FastMethodName(nn)).Append("(ref r, out ").Append(bufferVar).Append(".AddSlot())) ").Append(failStmt);
                b.AppendLine();
            }
            else if (structModels.Contains(nn))
            {
                b.Append("    if (!Read").Append(FastMethodName(nn)).Append("(ref r, out var __iv)) ").Append(failStmt);
                b.AppendLine();
                b.Append("    __list.Add(__iv);");
                b.AppendLine();
            }
            else
            {
                b.Append("    var __iv = Read").Append(FastMethodName(nn)).Append("(ref r);");
                b.AppendLine();
                b.Append("    if (__iv is null) ").Append(failStmt);
                b.AppendLine();
                b.Append("    __list.Add(__iv);");
                b.AppendLine();
            }
        }
        b.Append('}');
        b.AppendLine();
        b.Append("if (r.StructuralError) ").Append(failStmt);
        b.AppendLine();
    }

    private static List<INamedTypeSymbol> ComputeWriteSupportedModels(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models)
    {
        bool extendedWriteScalars = CanEmitExtendedWriteScalars(coreAssembly);
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var inProgress = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            var reason = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, model, extendedWriteScalars);
            if (reason is null)
                supported.Add(model);
        }
        return models.Where(m => supported.Contains(m)).ToList();
    }

    private static string? IsWriteSupportedModel(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, INamedTypeSymbol model, bool extendedWriteScalars)
    {
        if (model.TypeKind != TypeKind.Class || model.IsAbstract || model.IsRecord ||
            model.ContainingType is not null || model.IsGenericType ||
            model.DeclaredAccessibility != Accessibility.Public ||
            model.BaseType?.SpecialType != SpecialType.System_Object ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return "model is not an ordinary public nonnested nongeneric class";
        if (MappedFields(coreAssembly, model).Any()) return "model has mapped fields";
        if (UnmappedAttribute(model, coreAssembly) is not null) return "model has XmlUnmappedMemberHandling";
        var rootNs = GetRootNamespace(coreAssembly, model);
        if (rootNs.Length != 0 && (string.Equals(rootNs, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            string.Equals(rootNs, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
            rootNs.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF')))
            return "model has an unsupported root namespace";
        if (ScalarConstructor(coreAssembly, module, model, out _) is not null) return "model has a scalar constructor";
        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null)) return "model has an XmlConstructor";
        if (model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c)) is null)
            return "no public parameterless constructor";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        if (Find(coreAssembly, model, Include) is not null) return "model has XmlInclude";
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.IsRequired) return $"property '{textMember.Name}' is required";
            if (textMember.GetMethod is null) return $"property '{textMember.Name}' has no getter";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (GetIgnoreCondition(coreAssembly, textMember) is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, textMember, "Text") is { } textArrayItemError) return textArrayItemError;
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            if (!(tt is INamedTypeSymbol namedScalar && IsWriteSupportedScalar(coreAssembly, namedScalar, extendedWriteScalars)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in Properties(model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue;
            if (string.Equals(kind, "Text", StringComparison.Ordinal)) continue;
            if (!string.Equals(kind, "Element", StringComparison.Ordinal) && !string.Equals(kind, "Attribute", StringComparison.Ordinal)) return $"property '{p.Name}' is not an element or attribute member";
            if (string.Equals(kind, "Attribute", StringComparison.Ordinal) && GetNamespace(coreAssembly, p).Length != 0) return $"property '{p.Name}' has a namespace";
            if (p.GetMethod is null) return $"property '{p.Name}' has no getter";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (GetIgnoreCondition(coreAssembly, p) is not (null or 0)) return $"property '{p.Name}' has an ignore condition";
            if (GetArrayItemError(coreAssembly, module, p, kind) is { } arrayItemError) return arrayItemError;
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsWriteSupportedScalar(coreAssembly, namedScalar, extendedWriteScalars)))
                    return $"property '{p.Name}' type is unsupported: attribute members must be scalars";
                continue;
            }
            if (IsWriteSupportedType(coreAssembly, module, models, supported, inProgress, p.Type, extendedWriteScalars) is not null) return $"property '{p.Name}' type is unsupported";
        }
        return null;
    }

    private static string? IsWriteSupportedType(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol type, bool extendedWriteScalars)
    {
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank == 1 && array.ElementType.SpecialType == SpecialType.System_Byte)
                return "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return IsWriteSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, array.ElementType, extendedWriteScalars);
        }
        if (type is INamedTypeSymbol named)
        {
            if (IsWriteSupportedScalar(coreAssembly, named, extendedWriteScalars)) return null;
            if (IsSupportedCollectionType(module, named))
                return IsWriteSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, named.TypeArguments[0], extendedWriteScalars);
            if (named.TypeKind == TypeKind.Class && models.Exists(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, named, extendedWriteScalars);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "type '" + type.ToDisplayString() + "' is not a supported scalar, collection, or registered model";
    }

    private static void EmitRootOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr)
    {
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + GetRoot(coreAssembly, m), supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, __v, ").Append(ignoreDefaultExpr).Append(");");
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
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + GetRoot(coreAssembly, m) + nsSuffix + ">", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitRootCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals)
    {
        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + GetRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
        b.AppendLine();
    }

    private static void EmitRootSelfCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m, bool supportsUtf8Literals, string ignoreDefaultExpr)
    {
        var rootNs = GetRootNamespace(coreAssembly, m);
        var nsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + GetRoot(coreAssembly, m), supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, __v, ").Append(ignoreDefaultExpr).Append(");");
            b.AppendLine();
            b.Append("sb.Write(").Append(Utf8BytesExpr(nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Write(").Append(Utf8BytesExpr("<" + GetRoot(coreAssembly, m) + nsSuffix + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitNestedElementOpen(StringBuilder b, string xmlName, IAssemblySymbol coreAssembly, INamedTypeSymbol nested, string sourceExpr, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string? childNs, string indent, bool supportsUtf8Literals)
    {
        b.Append(indent).Append("sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
        b.AppendLine();
        if (HasAttributeProperties(coreAssembly, nested))
        {
            b.Append(indent).Append("AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(sourceExpr).Append(", ignoreDefault);");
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
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append("global::System.Object? ").Append(localName).Append(" = ").Append(sourceExpr).Append(';');
        b.AppendLine();
        b.Append("if (").Append(localName).Append(" is not null && ").Append(localName).Append(".GetType() != typeof(").Append(full).Append(")) throw new global::System.NotSupportedException(\"Polymorphism requires an explicit converter (not implicit type truncation).\");");
        b.AppendLine();
    }

    private static void EmitWriteMethod(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, bool supportIndentation, bool supportsUtf8Literals)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        b.Append("private void Serialize").Append(simple).Append("(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, ").Append(full).Append(" o");
        if (supportIndentation) b.Append(", int depth");
        if (nsModels.Contains(model)) b.Append(", string? parentNs");
        b.Append(", bool ignoreNull, bool ignoreDefault) {");
        b.AppendLine();
        EmitIdentityGuard(b, "o", model);
        bool hasTextMember = GetTextMember(coreAssembly, model) is not null;
        if (!hasTextMember && supportIndentation)
        {
            b.Append("bool __wrote = false;");
            b.AppendLine();
        }
        var props = Properties(model)
            .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        for (int i = 0; i < props.Length; i++)
            EmitWriteProperty(b, coreAssembly, module, props[i], writeModels, nsModels, model, i, supportIndentation, supportsUtf8Literals);
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
            EmitWriteText(b, coreAssembly, textMember, supportsUtf8Literals);
        if (!hasTextMember && supportIndentation)
        {
            b.Append("if (Options.WriteIndented && __wrote) AppendLayout(ref sb, depth);");
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitWriteText(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, bool supportsUtf8Literals)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
        if (!isNullable)
        {
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, o.").Append(prop).Append(");");
            else
                EmitWriteScalarValue(b, coreAssembly, p.Type, "o." + prop, supportsUtf8Literals);
            b.AppendLine();
        }
        else if (IsNullableValueType(p.Type))
        {
            b.Append("var __tx = o.").Append(prop).Append("; if (__tx is not null) ");
            EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
            b.AppendLine();
        }
        else
        {
            b.Append("var __tx = o.").Append(prop).Append("; if (__tx is null) throw new global::System.Text.Xml.XmlProcessingException(").Append(Literal("Null text '" + p.Name + "' has no unambiguous XML representation; use an element member.")).Append(");");
            b.AppendLine();
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(ref sb, __tx);");
            else
                EmitWriteScalarValue(b, coreAssembly, p.Type, "__tx", supportsUtf8Literals);
            b.AppendLine();
        }
    }

    private static bool HasAttributeProperties(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal));

    private static bool HasReadableBoolOption(IAssemblySymbol coreAssembly, string propertyName)
    {
        var options = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions");
        if (options is not INamedTypeSymbol optionsType) return false;
        var property = optionsType.GetMembers(propertyName).OfType<IPropertySymbol>().FirstOrDefault();
        return property is not null && !property.IsStatic && !property.IsIndexer &&
            property.Type.SpecialType == SpecialType.System_Boolean &&
            property.DeclaredAccessibility == Accessibility.Public &&
            property.GetMethod is not null && !property.GetMethod.IsStatic &&
            property.GetMethod.DeclaredAccessibility == Accessibility.Public;
    }

    private static bool CanEmitCollectionItemOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseCollectionPropertyNameAsItemName");

    private static bool CanEmitXsiTypeDiscriminatorOptionGuard(IAssemblySymbol coreAssembly) =>
        HasReadableBoolOption(coreAssembly, "UseXsiTypeDiscriminator");

    private static bool HasFastCollectionProperty(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models)
    {
        foreach (var model in models)
        {
            foreach (var p in Properties(model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                var unwrapped = UnwrapNullable(coreAssembly, p.Type);
                if (unwrapped is IArrayTypeSymbol || (unwrapped is INamedTypeSymbol named && IsSupportedCollectionType(module, named)))
                    return true;
            }
        }
        return false;
    }

    private static bool HasFastXsiTypeSensitiveModel(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models)
    {
        foreach (var model in models)
        {
            if (HasAttributeProperties(coreAssembly, model))
                return true;
            foreach (var p in Properties(model))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) continue;
                var unwrapped = UnwrapNullable(coreAssembly, p.Type);
                if (unwrapped is IArrayTypeSymbol)
                    return true;
                if (unwrapped is INamedTypeSymbol named &&
                    (IsSupportedCollectionType(module, named) || (named.TypeKind == TypeKind.Class && named.SpecialType != SpecialType.System_String && !IsScalar(coreAssembly, named))))
                    return true;
            }
        }
        return false;
    }

    private static bool CanEmitCollectionItemMetadata(IAssemblySymbol coreAssembly)
    {
        var propInfo = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo");
        if (propInfo is not INamedTypeSymbol propInfoType) return false;
        return propInfoType.GetMembers("WithCollectionItem").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic &&
            m.DeclaredAccessibility == Accessibility.Public &&
            m.Parameters.Length == 2 &&
            m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
            m.Parameters[1].Type.SpecialType == SpecialType.System_String);
    }

    private static bool GetArrayItem(IAssemblySymbol coreAssembly, IPropertySymbol property, out string? elementName, out string? namespaceUri)
    {
        elementName = null;
        namespaceUri = null;
        var attr = Find(coreAssembly, property, ArrayItem);
        if (attr is null) return false;
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is string ctorName)
            elementName = ctorName;
        foreach (var arg in attr.NamedArguments)
        {
            if (string.Equals(arg.Key, "ElementName", StringComparison.Ordinal))
                elementName = arg.Value.Value as string;
            else if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal))
                namespaceUri = arg.Value.Value as string;
        }
        return true;
    }

    private static string? GetArrayItemError(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p, string kind)
    {
        if (!GetArrayItem(coreAssembly, p, out var itemName, out var itemNs))
            return null;
        if (!CanEmitCollectionItemMetadata(coreAssembly))
            return $"property '{p.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return $"property '{p.Name}' has XmlArrayItem on a non-element member";
        var unwrapped = UnwrapNullable(coreAssembly, p.Type);
        bool isSupportedCollection =
            (unwrapped is IArrayTypeSymbol arr && arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
            || (unwrapped is INamedTypeSymbol named && IsSupportedCollectionType(module, named));
        if (!isSupportedCollection)
            return $"property '{p.Name}' has XmlArrayItem on a non-collection property";
        if (itemName is not null && !XmlNameCharacters.IsNCName(itemName))
            return $"property '{p.Name}' has an invalid XmlArrayItem ElementName";
        if (itemNs is { Length: > 0 } && (
            string.Equals(itemNs, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
            string.Equals(itemNs, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
            itemNs.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF')))
            return $"property '{p.Name}' has an unsupported XmlArrayItem Namespace";
        return null;
    }

    private static bool CanEmitIndentation(IAssemblySymbol coreAssembly)
    {
        var options = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions");
        if (options is not INamedTypeSymbol optionsType) return false;
        var shapes = new (string Name, SpecialType Type)[]
        {
            ("IndentCharacter", SpecialType.System_Char),
            ("IndentSize", SpecialType.System_Int32),
            ("NewLine", SpecialType.System_String),
        };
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
    }

    private static bool HasStringAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) && UnwrapNullable(coreAssembly, p.Type) is INamedTypeSymbol s && s.SpecialType == SpecialType.System_String);

    private static string NonDefaultCondition(string expr, INamedTypeSymbol named) => named.SpecialType switch
    {
        SpecialType.System_Boolean => expr,
        SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
        SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 => expr + " != 0",
        SpecialType.System_Single => expr + " != 0f",
        SpecialType.System_Double => expr + " != 0d",
        SpecialType.System_Decimal => expr + " != 0m",
        _ => named.ToDisplayString() switch
        {
            "System.DateTime" => expr + " != default(global::System.DateTime)",
            "System.DateTimeOffset" => expr + " != default(global::System.DateTimeOffset)",
            "System.TimeSpan" => expr + " != default(global::System.TimeSpan)",
            "System.Guid" => expr + " != default(global::System.Guid)",
            _ => throw new InvalidOperationException($"Unsupported default check for '{named.ToDisplayString()}'.")
        }
    };

    private static void EmitWriteAttributes(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol model, bool supportsUtf8Literals)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        var attrs = Properties(model).Where(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        if (attrs.Length == 0) return;
        b.Append("private static void AppendAttributes").Append(simple).Append("(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, ").Append(full).Append(" o, bool ignoreDefault) {");
        b.AppendLine();
        for (int i = 0; i < attrs.Length; i++)
        {
            var p = attrs[i];
            var prop = Escape(p.Name);
            var xmlName = GetMemberName(coreAssembly, p);
            var t = UnwrapNullable(coreAssembly, p.Type);
            var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
            var isRequired = Find(coreAssembly, p, Required) is not null;
            var neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
            var local = "__a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body = new StringBuilder();
            body.Append("sb.Write(").Append(Utf8BytesExpr(" " + xmlName + "=\"", supportsUtf8Literals)).Append("); ");
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                body.Append("AppendEscapedAttr(ref sb, ").Append(local).Append(");");
            else
                EmitWriteScalarValue(body, coreAssembly, p.Type, local, supportsUtf8Literals);
            body.Append(" sb.WriteByte((byte)'\"');");
            if (isNullable)
            {
                if (isRequired)
                    b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is null) throw new global::System.Text.Xml.XmlProcessingException(").Append(Literal("Required attribute '" + xmlName + "' is null.")).Append("); { ").Append(body).Append(" }");
                else
                    b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is not null) { ").Append(body).Append(" }");
            }
            else if (neverIgnore)
            {
                b.Append("{ var ").Append(local).Append(" = o.").Append(prop).Append("; ").Append(body).Append(" }");
            }
            else
            {
                b.Append("{ var ").Append(local).Append(" = o.").Append(prop).Append("; if (!ignoreDefault || ").Append(NonDefaultCondition(local, (INamedTypeSymbol)t)).Append(") { ").Append(body).Append(" } }");
            }
            b.AppendLine();
        }
        b.Append('}');
        b.AppendLine();
    }

    private static void EmitWriteProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, int memberIndex, bool supportIndentation, bool supportsUtf8Literals)
    {
        var prop = Escape(p.Name);
        var xmlName = GetMemberName(coreAssembly, p);
        var t = UnwrapNullable(coreAssembly, p.Type);
        var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
        var neverIgnore = Find(coreAssembly, p, Required) is not null || GetIgnoreCondition(coreAssembly, p) == 0;
        var childNs = PropertyNamespace(coreAssembly, p);
        if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            if (isNullable)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                if (!neverIgnore)
                {
                    b.Append("    if (!ignoreNull) {");
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitNilElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals);
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                if (!neverIgnore)
                {
                    b.Append("    }");
                    b.AppendLine();
                }
                b.Append("} else {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    ");
                var teVar = "__te" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, namedScalar.SpecialType == SpecialType.System_String ? teVar : null);
                if (namedScalar.SpecialType == SpecialType.System_String)
                {
                    b.Append("    if (").Append(local).Append(".Length > 0) { AppendEscaped(ref sb, ").Append(local).Append("); sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append("); }");
                    b.AppendLine();
                    b.Append("    else { sb.Length = ").Append(teVar).Append("; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                }
                else
                {
                    b.Append("    ");
                    EmitWriteScalarValue(b, coreAssembly, p.Type, local, supportsUtf8Literals);
                    b.AppendLine();
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                }
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            else if (neverIgnore)
            {
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals);
                EmitWriteScalarValue(b, coreAssembly, p.Type, "o." + prop, supportsUtf8Literals);
                b.AppendLine();
                b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("__wrote = true;");
                    b.AppendLine();
                }
            }
            else
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (!ignoreDefault || ").Append(NonDefaultCondition(local, namedScalar)).Append(") {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals);
                EmitWriteScalarValue(b, coreAssembly, p.Type, local, supportsUtf8Literals);
                b.AppendLine();
                b.Append("sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && writeModels.Contains(nested))
        {
            var childTextMember = GetTextMember(coreAssembly, nested);
            var childHasText = childTextMember is not null;
            if (childTextMember is not null && IsNullableValueType(childTextMember.Type))
            {
                var childTextProp = Escape(childTextMember.Name);
                if (isNullable)
                {
                    var cnVar = "__cn" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    b.Append("var ").Append(cnVar).Append(" = o.").Append(prop).Append("; if (").Append(cnVar).Append(" is null) {");
                    b.AppendLine();
                    if (!neverIgnore)
                    {
                        b.Append("    if (!ignoreNull) {");
                        b.AppendLine();
                    }
                    if (supportIndentation)
                    {
                        b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        b.AppendLine();
                    }
                    EmitNilElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals);
                    b.AppendLine();
                    if (supportIndentation)
                    {
                        b.Append("    __wrote = true;");
                        b.AppendLine();
                    }
                    if (!neverIgnore)
                    {
                        b.Append("    }");
                        b.AppendLine();
                    }
                    b.Append("} else {");
                    b.AppendLine();
                    EmitIdentityGuard(b, cnVar, nested, "__idT");
                    if (supportIndentation)
                    {
                        b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                        b.AppendLine();
                    }
                    b.Append("    if (").Append(cnVar).Append('.').Append(childTextProp).Append(" is not null) {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, cnVar, nsModels, model, childNs, "    ", supportsUtf8Literals);
                    b.Append("    sb.WriteByte((byte)'>');");
                    b.AppendLine();
                    b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(cnVar).Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(", ignoreNull, ignoreDefault);");
                    b.AppendLine();
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    } else {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, cnVar, nsModels, model, childNs, "    ", supportsUtf8Literals);
                    b.Append("    sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    }");
                    b.AppendLine();
                    if (supportIndentation)
                    {
                        b.Append("    __wrote = true;");
                        b.AppendLine();
                    }
                    b.Append('}');
                    b.AppendLine();
                }
            }
            else if (isNullable)
            {
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                if (!neverIgnore)
                {
                    b.Append("    if (!ignoreNull) {");
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitNilElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals);
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                if (!neverIgnore)
                {
                    b.Append("    }");
                    b.AppendLine();
                }
                b.Append("} else {");
                b.AppendLine();
                EmitIdentityGuard(b, local, nested, "__idG");
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)).Append(");");
                b.AppendLine();
                if (HasAttributeProperties(coreAssembly, nested))
                {
                    b.Append("    AppendAttributes").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(", ignoreDefault);");
                    b.AppendLine();
                }
                if (nsModels.Contains(model))
                {
                    b.Append("    if (").Append(NamespaceCondition(childNs)).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                }
                if (!childHasText)
                {
                    b.Append("    int __te = sb.Length;");
                    b.AppendLine();
                }
                b.Append("    sb.WriteByte((byte)'>');");
                b.AppendLine();
                b.Append("    Serialize").Append(FastMethodName(nested)).Append("(ref sb, ").Append(local).Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(", ignoreNull, ignoreDefault);");
                b.AppendLine();
                if (childHasText)
                    b.Append("    sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                else
                {
                    b.Append("    if (sb.Length > __te + 1) sb.Write(").Append(Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("    else { sb.Length = __te; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                }
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            var teVar = "__teC" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var itemWroteVar = "__itemWrote" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (isNullable)
            {
                var cvVar = "__cv" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(cvVar).Append(" = o.").Append(prop).Append("; if (").Append(cvVar).Append(" is null) {");
                b.AppendLine();
                if (!neverIgnore)
                {
                    b.Append("    if (!ignoreNull) {");
                    b.AppendLine();
                }
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitNilElement(b, xmlName, childNs, model, nsModels, supportsUtf8Literals);
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    __wrote = true;");
                    b.AppendLine();
                }
                if (!neverIgnore)
                {
                    b.Append("    }");
                    b.AppendLine();
                }
                b.Append("} else {");
                b.AppendLine();
                if (supportIndentation)
                {
                    b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                b.Append("    ");
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, cvVar, itemWroteVar, supportsUtf8Literals);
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
                if (supportIndentation)
                {
                    b.Append("if (Options.WriteIndented) AppendLayout(ref sb, depth + 1);");
                    b.AppendLine();
                }
                EmitOpenTag(b, coreAssembly, p, nsModels, model, supportsUtf8Literals, teVar);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, "o." + prop, itemWroteVar, supportsUtf8Literals);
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
    }

    private static void EmitWriteCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr, string itemWroteVar, bool supportsUtf8Literals)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var propNs = GetNamespace(coreAssembly, p);
        GetArrayItem(coreAssembly, p, out var rawItemName, out var rawItemNs);
        var itemName = rawItemName ?? "Item";
        var itemNsValue = rawItemNs ?? "";
        var itemNsOrNull = itemNsValue.Length == 0 ? null : itemNsValue;
        var emitItemNsAttr = !string.Equals(itemNsValue, propNs, StringComparison.Ordinal);
        var itemNsAttr = emitItemNsAttr ? " xmlns=\"" + EscapeXmlAttribute(itemNsValue) + "\"" : "";
        if (supportIndentation)
        {
            b.Append("bool ").Append(itemWroteVar).Append(" = false;");
            b.AppendLine();
        }
        if (itemNamed is INamedTypeSymbol n && IsReadSupportedScalar(coreAssembly, n))
        {
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            if (n.SpecialType == SpecialType.System_String)
            {
                b.Append("    if (__it is { Length: > 0 }) { sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); AppendEscaped(ref sb, __it); sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append("); }");
                b.AppendLine();
                b.Append("    else if (__it is not null) sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + " />", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("    else sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).Append(");");
            }
            else
            {
                b.Append("    sb.Write(").Append(Utf8BytesExpr("<" + itemName + itemNsAttr + ">", supportsUtf8Literals)).Append("); ");
                EmitWriteScalarValue(b, coreAssembly, itemType, "__it", supportsUtf8Literals);
                b.Append(" sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            }
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    ").Append(itemWroteVar).Append(" = true;");
                b.AppendLine();
            }
            b.Append('}');
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && writeModels.Contains(nn))
        {
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(ref sb, depth + 2);");
                b.AppendLine();
            }
            b.Append("    if (__it is null) {");
            b.AppendLine();
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + itemNsAttr + " />", supportsUtf8Literals)).Append(");");
            b.AppendLine();
            b.Append("    } else {");
            b.AppendLine();
            EmitIdentityGuard(b, "__it", nn, "__idI");
            b.Append("        sb.Write(").Append(Utf8BytesExpr("<" + itemName, supportsUtf8Literals)).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                b.Append("        AppendAttributes").Append(FastMethodName(nn)).Append("(ref sb, __it, ignoreDefault);");
                b.AppendLine();
            }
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
            b.Append("        Serialize").Append(FastMethodName(nn)).Append("(ref sb, __it").Append(supportIndentation ? ", depth + 2" : "").Append(nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "").Append(", ignoreNull, ignoreDefault);");
            b.AppendLine();
            if (itemHasText)
                b.Append("        sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
            else
            {
                b.Append("        if (sb.Length > __tei + 1) sb.Write(").Append(Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)).Append(");");
                b.AppendLine();
                b.Append("        else { sb.Length = __tei; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
            }
            b.AppendLine();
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
        if (supportIndentation)
        {
            b.Append("if (Options.WriteIndented && ").Append(itemWroteVar).Append(") AppendLayout(ref sb, depth + 1);");
            b.AppendLine();
        }
    }

    private static void EmitWriteScalarValue(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol type, string valueExpr, bool supportsUtf8Literals)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast serializer.");
        var expr = (t != type && t.IsValueType) ? valueExpr + ".Value" : valueExpr;
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("sb.Write(").Append(expr).Append(" ? ").Append(Utf8BytesExpr("true", supportsUtf8Literals)).Append(" : ").Append(Utf8BytesExpr("false", supportsUtf8Literals)).Append(");");
                return;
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
                if (named.ToDisplayString() is "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid")
                {
                    b.Append("sb.WriteFormat(").Append(expr).Append(");");
                    return;
                }
                throw new InvalidOperationException($"'{named.ToDisplayString()}' is not a fast-write scalar; it falls back to the reflection writer.");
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
            case SpecialType.System_Boolean: return "global::System.Text.Xml.Internal.FastScalar.ParseBoolean(" + text + ")";
            case SpecialType.System_Byte: return "global::System.Text.Xml.Internal.FastScalar.ParseByte(" + text + ")";
            case SpecialType.System_SByte: return "global::System.Text.Xml.Internal.FastScalar.ParseSByte(" + text + ")";
            case SpecialType.System_Int16: return "global::System.Text.Xml.Internal.FastScalar.ParseInt16(" + text + ")";
            case SpecialType.System_UInt16: return "global::System.Text.Xml.Internal.FastScalar.ParseUInt16(" + text + ")";
            case SpecialType.System_Int32: return "global::System.Text.Xml.Internal.FastScalar.ParseInt32(" + text + ")";
            case SpecialType.System_UInt32: return "global::System.Text.Xml.Internal.FastScalar.ParseUInt32(" + text + ")";
            case SpecialType.System_Int64: return "global::System.Text.Xml.Internal.FastScalar.ParseInt64(" + text + ")";
            case SpecialType.System_UInt64: return "global::System.Text.Xml.Internal.FastScalar.ParseUInt64(" + text + ")";
            case SpecialType.System_Single: return "global::System.Text.Xml.Internal.FastScalar.ParseSingle(" + text + ")";
            case SpecialType.System_Double: return "global::System.Text.Xml.Internal.FastScalar.ParseDouble(" + text + ")";
            case SpecialType.System_Decimal: return "global::System.Text.Xml.Internal.FastScalar.ParseDecimal(" + text + ")";
            default: break;
        }
        var name = named.ToDisplayString();
        return name switch
        {
            "System.DateTime" => "global::System.Text.Xml.Internal.FastScalar.ParseDateTime(" + text + ")",
            "System.DateTimeOffset" => "global::System.Text.Xml.Internal.FastScalar.ParseDateTimeOffset(" + text + ")",
            "System.TimeSpan" => "global::System.Text.Xml.Internal.FastScalar.ParseTimeSpan(" + text + ")",
            "System.Guid" => "global::System.Text.Xml.Internal.FastScalar.ParseGuid(" + text + ")",
            _ => throw new InvalidOperationException("Unsupported scalar type in fast deserializer."),
        };
    }

    private static bool GeneratesOptionsConstructor(INamedTypeSymbol contextType)
    {
        var optionsType = contextType.BaseType!.GetMembers("Options").OfType<IPropertySymbol>().Single().Type;
        bool ownsOptionsConstructor = contextType.InstanceConstructors.Any(c => c.Parameters.Length == 1 &&
            c.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, optionsType));
        // A primary constructor requires this(...), which cannot forward different options to the base.
        return !ownsOptionsConstructor && !contextType.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null });
    }

    private static string Generate(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol contextType, List<INamedTypeSymbol> models, string[] names, string defaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, Dictionary<INamedTypeSymbol, bool> structuralRequests, Dictionary<INamedTypeSymbol, string> handlers, List<INamedTypeSymbol> readModels, List<INamedTypeSymbol> writeModels, bool supportsUtf8Literals, string? editionGuard)
    {
        var b = new StringBuilder("// <auto-generated/>\n#nullable enable\n");
        var ns = contextType.ContainingNamespace.IsGlobalNamespace ? null : contextType.ContainingNamespace.ToDisplayString();
        if (ns is not null) b.Append("namespace ").Append(ns).AppendLine(" {");
        b.Append("partial class ").Append(Escape(contextType.Name)).AppendLine(" {");
        if (GeneratesOptionsConstructor(contextType))
        {
            if (contextType.InstanceConstructors.Single(c => c.Parameters.Length == 0).IsImplicitlyDeclared)
                b.Append("public ").Append(Escape(contextType.Name)).AppendLine("() { }");
            b.AppendLine("/// <summary>Binds and freezes supplied options; null uses lazy defaults. Does not call a user zero-argument constructor.</summary>");
            b.Append("public ").Append(Escape(contextType.Name)).AppendLine("(global::System.Text.Xml.XmlSerializerOptions? options) : base(options) { }");
        }
        if (defaults.Length != 0)
            b.Append("protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { ").Append(defaults).AppendLine(" };");
        string fullContext = contextType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.AppendLine("// No initializer: a user partial static initializer may access Default first.");
        b.Append("private static global::System.Lazy<").Append(fullContext).AppendLine(">? __xmlInfoDefault;");
        b.Append("public static ").Append(fullContext).Append(" Default => global::System.Threading.LazyInitializer.EnsureInitialized(ref __xmlInfoDefault, static () => new global::System.Lazy<")
            .Append(fullContext).Append(">(static () => new ").Append(fullContext).AppendLine("())).Value;");
        for (var i = 0; i < models.Count; i++)
        {
            string infoType = "global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<" + models[i].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">";
            // The field is reached by both the typed metadata getter and GetTypeInfo.
            if (collections[models[i]].Count != 0)
                b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(").Append(Literal(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Collections"))).AppendLine(")]");
            foreach (var collection in collections[models[i]])
            {
                if (collection.StartsWith(ImmutableSortedSetPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableArrayPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableListPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableHashSetPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableQueuePrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableStackPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableDictionaryPrefix, StringComparison.Ordinal) ||
                    collection.StartsWith(ImmutableSortedDictionaryPrefix, StringComparison.Ordinal)) continue;
                b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"AddLast\", typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal) ||
                    collection.StartsWith("global::System.Collections.Generic.SortedSet<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Add\", typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Enqueue\", typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Push\", typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Enqueue\", typeof(").Append(collection).AppendLine("))]");
                if (collection.StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal))
                    b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Push\", typeof(").Append(collection).AppendLine("))]");
            }
            b.Append("private static readonly global::System.Lazy<").Append(infoType).Append("> __xmlInfo").Append(i).Append(" = new(() => ");
            AppendTypeInfo(b, models[i], coreAssembly, module, structuralRequests.TryGetValue(models[i], out bool structural) && structural,
                handlers.TryGetValue(models[i], out string? handler) ? handler : null);
            b.AppendLine(");");
            b.Append("public ").Append(infoType).Append(' ').Append(Escape(names[i])).Append(" => __xmlInfo").Append(i).AppendLine(".Value;");
            if (collections[models[i]].Count != 0)
            {
                // Root closed constructor/Add/factory code edges as well as metadata; this helper is never invoked.
                b.Append("private static void __xmlInfo").Append(i).AppendLine("Collections() {");
                foreach (var collection in collections[models[i]])
                {
                    var immutablePrefix = collection.StartsWith(ImmutableSortedSetPrefix, StringComparison.Ordinal) ? ImmutableSortedSetPrefix :
                        collection.StartsWith(ImmutableArrayPrefix, StringComparison.Ordinal) ? ImmutableArrayPrefix :
                        collection.StartsWith(ImmutableListPrefix, StringComparison.Ordinal) ? ImmutableListPrefix :
                        collection.StartsWith(ImmutableHashSetPrefix, StringComparison.Ordinal) ? ImmutableHashSetPrefix :
                        collection.StartsWith(ImmutableQueuePrefix, StringComparison.Ordinal) ? ImmutableQueuePrefix :
                        collection.StartsWith(ImmutableStackPrefix, StringComparison.Ordinal) ? ImmutableStackPrefix : null;
                    if (immutablePrefix is not null)
                    {
                        var arguments = collection.Substring(immutablePrefix.Length);
                        b.Append(immutablePrefix, 0, immutablePrefix.Length - 1).Append(".CreateRange<").Append(arguments)
                            .Append("(new global::System.Collections.Generic.List<").Append(arguments).AppendLine("());");
                        continue;
                    }
                    var dictionaryPrefix = collection.StartsWith(ImmutableSortedDictionaryPrefix, StringComparison.Ordinal) ? ImmutableSortedDictionaryPrefix :
                        collection.StartsWith(ImmutableDictionaryPrefix, StringComparison.Ordinal) ? ImmutableDictionaryPrefix : null;
                    if (dictionaryPrefix is not null)
                    {
                        var arguments = collection.Substring(dictionaryPrefix.Length);
                        b.Append(dictionaryPrefix, 0, dictionaryPrefix.Length - 1).Append(".CreateRange<").Append(arguments)
                            .Append(string.Equals(dictionaryPrefix, ImmutableSortedDictionaryPrefix, StringComparison.Ordinal) ? "(new global::System.Collections.Generic.SortedDictionary<" : "(new global::System.Collections.Generic.Dictionary<").Append(arguments).AppendLine("());");
                        continue;
                    }
                    b.Append("new ").Append(collection).AppendLine(collection.StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal) ? "().AddLast(value: default!);" : (collection.StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal) || collection.StartsWith("global::System.Collections.Generic.SortedSet<", StringComparison.Ordinal)) ? "().Add(default!);" : collection.StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal) ? "().Enqueue(default!);" : collection.StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal) ? "().Push(default!);" : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal) ? "().Enqueue(default!);" : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal) ? "().Push(default!);" : "();");
                }
                b.AppendLine("}");
            }
        }
        string editionCheck = editionGuard ?? "";
        bool canGuardCollectionItemName = CanEmitCollectionItemOptionGuard(coreAssembly);
        bool canGuardXsiType = CanEmitXsiTypeDiscriminatorOptionGuard(coreAssembly);
        string readInteropCheck =
            (canGuardCollectionItemName && HasFastCollectionProperty(coreAssembly, module, readModels) ? "Options.UseCollectionPropertyNameAsItemName || " : "") +
            (canGuardXsiType && HasFastXsiTypeSensitiveModel(coreAssembly, module, readModels) ? "Options.UseXsiTypeDiscriminator || " : "");
        string writeInteropCheck =
            (canGuardCollectionItemName && HasFastCollectionProperty(coreAssembly, module, writeModels) ? "Options.UseCollectionPropertyNameAsItemName || " : "") +
            (canGuardXsiType && HasFastXsiTypeSensitiveModel(coreAssembly, module, writeModels) ? "Options.UseXsiTypeDiscriminator || " : "");
        if (readModels.Count > 0)
        {
            var canSkipElement = CanEmitTrySkipElement(coreAssembly);
            var canConsumeNilBody = CanEmitTryConsumeNilElementBody(coreAssembly);
            var canFastScalars = CanEmitFastScalarReads(coreAssembly);
            var canPendingBuffer = CanEmitPendingBuffer(coreAssembly);
            var structModels = ComputeStructPendingModels(coreAssembly, module, readModels, canPendingBuffer);
            var hasBuffers = ComputeModelsWithBuffers(coreAssembly, module, readModels, structModels, canPendingBuffer);
            var nsModels = ComputeNamespaceModels(coreAssembly, module, readModels);
            foreach (var m in readModels)
            {
                EmitPendingClass(b, m, coreAssembly, module, readModels, structModels, hasBuffers, canPendingBuffer);
                EmitReadMethod(b, m, coreAssembly, module, readModels, structModels, hasBuffers, nsModels, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer);
                EmitMaterialize(b, m, coreAssembly, module, readModels, structModels, canPendingBuffer);
            }
            if (CanEmitSupportsFastDeserialize(coreAssembly))
                b.AppendLine("protected override bool SupportsFastDeserialize() => true;");
            b.AppendLine("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value) {");
            b.Append("if (").Append(editionCheck).Append(readInteropCheck).AppendLine("Options.Converters.Count != 0 || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.UnmappedMemberHandling != default || Options.MaxDepth != 64 || xml.Length > Options.MaxCharactersInDocument) { value = null; return false; }");
            foreach (var m in readModels)
            {
                bool rootAttrSelfClose = HasAttributeProperties(coreAssembly, m) && GetTextMember(coreAssembly, m) is null;
                bool isStruct = structModels.Contains(m);
                bool needsDispose = hasBuffers.Contains(m);
                var simple = FastMethodName(m);
                b.Append("if (type == typeof(").Append(m.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(")) {");
                b.AppendLine();
                b.Append("var r = new global::System.Text.Xml.Internal.FastXmlReader(xml);");
                b.AppendLine();
                b.Append("var __root = r.SkipRootOpenTag();");
                b.AppendLine();
                b.Append("if (!").Append(TagEqualsExpr("__root", GetRoot(coreAssembly, m), supportsUtf8Literals)).Append(" || r.IsNilElement() || r.StructuralError || ");
                if (!HasAttributeProperties(coreAssembly, m)) b.Append("r.HasAttributes || ");
                var rootNs = GetRootNamespace(coreAssembly, m);
                b.Append("r.HasNamespacePrefix || ");
                if (rootNs.Length == 0) b.Append("r.NamespaceUri != null");
                else b.Append("!string.Equals(r.NamespaceUri, ").Append(Literal(rootNs)).Append(", global::System.StringComparison.Ordinal)");
                b.Append(rootAttrSelfClose ? "" : " || r.IsSelfClosing").Append(") { value = null; return false; }");
                b.AppendLine();
                if (isStruct)
                {
                    if (needsDispose)
                    {
                        b.Append("Pending").Append(simple).Append(" __p = default;");
                        b.AppendLine();
                        b.Append("try {");
                        b.AppendLine();
                        b.Append("if (!Read").Append(simple).Append("(ref r, out __p)) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("if (!r.AtDocumentEnd()) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("value = Materialize").Append(simple).Append("(in __p);");
                        b.AppendLine();
                        b.Append("return true;");
                        b.AppendLine();
                        b.Append("} finally { __p.Dispose(); }");
                        b.AppendLine();
                    }
                    else
                    {
                        b.Append("if (!Read").Append(simple).Append("(ref r, out var __p)) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("if (!r.AtDocumentEnd()) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("value = Materialize").Append(simple).Append("(in __p);");
                        b.AppendLine();
                        b.Append("return true;");
                        b.AppendLine();
                    }
                }
                else
                {
                    b.Append("var __p = Read").Append(simple).Append("(ref r);");
                    b.AppendLine();
                    b.Append("if (__p is null) { value = null; return false; }");
                    b.AppendLine();
                    if (needsDispose)
                    {
                        b.Append("try {");
                        b.AppendLine();
                        b.Append("if (!r.AtDocumentEnd()) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("value = Materialize").Append(simple).Append("(__p);");
                        b.AppendLine();
                        b.Append("return true;");
                        b.AppendLine();
                        b.Append("} finally { __p.Dispose(); }");
                        b.AppendLine();
                    }
                    else
                    {
                        b.Append("if (!r.AtDocumentEnd()) { value = null; return false; }");
                        b.AppendLine();
                        b.Append("value = Materialize").Append(simple).Append("(__p);");
                        b.AppendLine();
                        b.Append("return true;");
                        b.AppendLine();
                    }
                }
                b.Append('}');
                b.AppendLine();
            }
            b.Append("value = null;");
            b.AppendLine();
            b.Append("return false; }");
            b.AppendLine();
        }
        if (writeModels.Count > 0)
        {
            var supportIndentation = CanEmitIndentation(coreAssembly);
            b.Append("private static void AppendEscaped(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, string? value) {");
            b.AppendLine();
            b.Append("if (value is null) return;");
            b.AppendLine();
            b.Append("global::System.Text.Xml.Internal.FastWriteValidation.Validate(value);");
            b.AppendLine();
            b.Append("global::System.Text.Xml.Internal.FastXmlEscape.WriteText(ref sb, value);");
            b.AppendLine();
            b.Append('}');
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("private void AppendLayout(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, int depth) {");
                b.AppendLine();
                b.Append("if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }");
                b.AppendLine();
                b.Append("sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);");
                b.AppendLine();
                b.Append('}');
                b.AppendLine();
            }
            if (writeModels.Exists(m => HasStringAttribute(coreAssembly, m)))
            {
                b.Append("private static void AppendEscapedAttr(ref global::System.Text.Xml.Internal.FastUtf8Buffer sb, string? value) {");
                b.AppendLine();
                b.Append("if (value is null) return;");
                b.AppendLine();
                b.Append("global::System.Text.Xml.Internal.FastWriteValidation.Validate(value);");
                b.AppendLine();
                b.Append("global::System.Text.Xml.Internal.FastXmlEscape.WriteAttribute(ref sb, value);");
                b.AppendLine();
                b.Append('}');
                b.AppendLine();
            }
            var nsModels = ComputeNamespaceModels(coreAssembly, module, writeModels);
            foreach (var m in writeModels)
            {
                EmitWriteAttributes(b, coreAssembly, m, supportsUtf8Literals);
                EmitWriteMethod(b, m, coreAssembly, module, writeModels, nsModels, supportIndentation, supportsUtf8Literals);
            }
            bool canBufferWriter = CanEmitTrySerializeBufferWriter(coreAssembly);
            bool canStream = CanEmitTrySerializeStream(coreAssembly);
            bool canString = CanEmitTrySerializeToString(coreAssembly);
            bool emitStreamingOverloads = canBufferWriter || canStream || canString;
            if (emitStreamingOverloads)
            {
                b.AppendLine("private bool __TrySerializeCore(global::System.Type type, global::System.Object? value, ref global::System.Text.Xml.Internal.FastUtf8Buffer sb) {");
                b.Append("if (").Append(editionCheck).Append(writeInteropCheck).Append(supportIndentation ? "" : "Options.WriteIndented || ").AppendLine("Options.Converters.Count != 0 || (Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.Never && Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.WhenWritingNull && Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.WhenWritingDefault) || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) return false;");
            }
            else
            {
                b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes) {");
                b.Append("if (").Append(editionCheck).Append(writeInteropCheck).Append(supportIndentation ? "" : "Options.WriteIndented || ").AppendLine("Options.Converters.Count != 0 || (Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.Never && Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.WhenWritingNull && Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.WhenWritingDefault) || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) { bytes = null; return false; }");
            }
            b.AppendLine("bool __ignoreNull = Options.IgnoreNullValues || Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.Never;");
            b.AppendLine("bool __ignoreDefault = Options.DefaultIgnoreCondition == global::System.Text.Xml.Serialization.XmlIgnoreCondition.WhenWritingDefault;");
            foreach (var m in writeModels)
            {
                var full = m.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append("if (type == typeof(").Append(full).Append(")) {");
                b.AppendLine();
                b.Append("var __v = value as ").Append(full).Append(';');
                b.AppendLine();
                if (emitStreamingOverloads)
                {
                    b.Append("if (__v is null || ((global::System.Object)__v).GetType() != typeof(").Append(full).Append(")) return false;");
                    b.AppendLine();
                }
                else
                {
                    b.Append("if (__v is null || ((global::System.Object)__v).GetType() != typeof(").Append(full).Append(")) { bytes = null; return false; }");
                    b.AppendLine();
                    b.Append("global::System.Span<byte> __init = stackalloc byte[512];");
                    b.AppendLine();
                    b.Append("var sb = new global::System.Text.Xml.Internal.FastUtf8Buffer(__init);");
                    b.AppendLine();
                    b.Append("try {");
                    b.AppendLine();
                }
                var rootNs = GetRootNamespace(coreAssembly, m);
                var rootNsArg = !nsModels.Contains(m) ? "" : (rootNs.Length == 0 ? ", null" : ", " + Literal(rootNs));
                var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                var rootTextMember = GetTextMember(coreAssembly, m);
                if (rootTextMember is not null && IsNullableValueType(rootTextMember.Type))
                {
                    var rootTextProp = Escape(rootTextMember.Name);
                    b.Append("if (__v.").Append(rootTextProp).Append(" is not null) {");
                    b.AppendLine();
                    EmitRootOpenTag(b, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault");
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "").Append(rootNsArg).Append(", __ignoreNull, __ignoreDefault);");
                    b.AppendLine();
                    EmitRootCloseTag(b, coreAssembly, m, supportsUtf8Literals);
                    b.Append("} else {");
                    b.AppendLine();
                    EmitRootSelfCloseTag(b, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault");
                    b.Append('}');
                    b.AppendLine();
                }
                else if (HasAttributeProperties(coreAssembly, m))
                {
                    b.Append("sb.Write(").Append(Utf8BytesExpr("<" + GetRoot(coreAssembly, m), supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(ref sb, __v, __ignoreDefault);");
                    b.AppendLine();
                    if (rootNsSuffix.Length != 0)
                    {
                        b.Append("sb.Write(").Append(Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)).Append(");");
                        b.AppendLine();
                    }
                    if (GetTextMember(coreAssembly, m) is not null)
                    {
                        b.Append("sb.WriteByte((byte)'>');");
                        b.AppendLine();
                        b.Append("Serialize").Append(FastMethodName(m)).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "").Append(rootNsArg).Append(", __ignoreNull, __ignoreDefault);");
                        b.AppendLine();
                        b.Append("sb.Write(").Append(Utf8BytesExpr("</" + GetRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
                        b.AppendLine();
                    }
                    else
                    {
                        b.Append("int __tagEnd = sb.Length;");
                        b.AppendLine();
                        b.Append("sb.WriteByte((byte)'>');");
                        b.AppendLine();
                        b.Append("Serialize").Append(FastMethodName(m)).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "").Append(rootNsArg).Append(", __ignoreNull, __ignoreDefault);");
                        b.AppendLine();
                        b.Append("if (sb.Length > __tagEnd + 1) sb.Write(").Append(Utf8BytesExpr("</" + GetRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
                        b.AppendLine();
                        b.Append("else { sb.Length = __tagEnd; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                        b.AppendLine();
                    }
                }
                else if (GetTextMember(coreAssembly, m) is not null)
                {
                    EmitRootOpenTag(b, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault");
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "").Append(rootNsArg).Append(", __ignoreNull, __ignoreDefault);");
                    b.AppendLine();
                    EmitRootCloseTag(b, coreAssembly, m, supportsUtf8Literals);
                }
                else
                {
                    EmitRootOpenTag(b, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault");
                    b.Append("int __bodyC = sb.Length;");
                    b.AppendLine();
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(ref sb, __v").Append(supportIndentation ? ", 0" : "").Append(rootNsArg).Append(", __ignoreNull, __ignoreDefault);");
                    b.AppendLine();
                    b.Append("if (sb.Length > __bodyC) sb.Write(").Append(Utf8BytesExpr("</" + GetRoot(coreAssembly, m) + ">", supportsUtf8Literals)).Append(");");
                    b.AppendLine();
                    b.Append("else { sb.Length = __bodyC - 1; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).Append("); }");
                    b.AppendLine();
                }
                if (emitStreamingOverloads)
                {
                    b.Append("return true;");
                    b.AppendLine();
                }
                else
                {
                    b.Append("bytes = sb.ToArray();");
                    b.AppendLine();
                    b.Append("return true;");
                    b.AppendLine();
                    b.Append("} finally { sb.Dispose(); }");
                    b.AppendLine();
                }
                b.Append('}');
                b.AppendLine();
            }
            if (emitStreamingOverloads)
            {
                b.Append("return false; }");
                b.AppendLine();
                b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes) {");
                b.AppendLine("global::System.Span<byte> __init = stackalloc byte[512];");
                b.AppendLine("var sb = new global::System.Text.Xml.Internal.FastUtf8Buffer(__init);");
                b.AppendLine("try {");
                b.AppendLine("if (!__TrySerializeCore(type, value, ref sb)) { bytes = null; return false; }");
                b.AppendLine("bytes = sb.ToArray();");
                b.AppendLine("return true;");
                b.AppendLine("} finally { sb.Dispose(); } }");
                if (canBufferWriter)
                {
                    b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.Buffers.IBufferWriter<byte> destination) {");
                    b.AppendLine("if (destination is null) throw new global::System.ArgumentNullException(nameof(destination));");
                    b.AppendLine("global::System.Span<byte> __init = stackalloc byte[512];");
                    b.AppendLine("var sb = new global::System.Text.Xml.Internal.FastUtf8Buffer(__init);");
                    b.AppendLine("try {");
                    b.AppendLine("if (!__TrySerializeCore(type, value, ref sb)) return false;");
                    b.AppendLine("sb.CopyTo(destination);");
                    b.AppendLine("return true;");
                    b.AppendLine("} finally { sb.Dispose(); } }");
                }
                if (canStream)
                {
                    b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.IO.Stream destination) {");
                    b.AppendLine("if (destination is null) throw new global::System.ArgumentNullException(nameof(destination));");
                    b.AppendLine("global::System.Span<byte> __init = stackalloc byte[512];");
                    b.AppendLine("var sb = new global::System.Text.Xml.Internal.FastUtf8Buffer(__init);");
                    b.AppendLine("try {");
                    b.AppendLine("if (!__TrySerializeCore(type, value, ref sb)) return false;");
                    b.AppendLine("destination.Write(sb.WrittenSpan);");
                    b.AppendLine("return true;");
                    b.AppendLine("} finally { sb.Dispose(); } }");
                }
                if (canString)
                {
                    b.AppendLine("public override bool TrySerializeToString(global::System.Type type, global::System.Object? value, out string? xml) {");
                    b.AppendLine("global::System.Span<byte> __init = stackalloc byte[512];");
                    b.AppendLine("var sb = new global::System.Text.Xml.Internal.FastUtf8Buffer(__init);");
                    b.AppendLine("try {");
                    b.AppendLine("if (!__TrySerializeCore(type, value, ref sb)) { xml = null; return false; }");
                    b.AppendLine("xml = sb.ToUtf16String();");
                    b.AppendLine("return true;");
                    b.AppendLine("} finally { sb.Dispose(); } }");
                }
            }
            else
            {
                b.Append("bytes = null;");
                b.AppendLine();
                b.Append("return false; }");
                b.AppendLine();
            }
        }
        b.AppendLine("public override global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type) {");
        for (var i = 0; i < models.Count; i++)
            b.Append("if (type == typeof(").Append(models[i].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(")) return __xmlInfo").Append(i).AppendLine(".Value;");
        b.AppendLine("return null; } }");
        if (ns is not null) b.AppendLine("}");
        return b.ToString();
    }

    private static void AppendTypeInfo(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module, bool structural, string? handler)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var constructor = structural ? null : ScalarConstructor(coreAssembly, module, model, out _);
        bool keywordRequired = constructor is not null && !constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal));
        var properties = Properties(model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        if (constructor is not null) b.Append("{ var __members = new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
        else b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<").Append(full).Append(">(").Append(Literal(GetRoot(coreAssembly, model))).Append(structural ? ", static () => default(" : ", static () => new ").Append(full).Append(structural ? "), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {" : "(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
        foreach (var p in properties)
        {
            var kind = GetKind(coreAssembly, p)!;
            var name = GetMemberName(coreAssembly, p); var nsValue = GetNamespace(coreAssembly, p);
            var pt = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var castType = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
            var prop = Escape(p.Name);
            var declaringType = p.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var parameter = constructor?.Parameters.FirstOrDefault(a => string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(a.Type, p.Type));
            bool inputNullable = parameter is null ? MemberNullable(p, p.Type, output: false) : MemberNullable(parameter, parameter.Type, output: false);
            string access = structural ? StructReceiver(model, "o") + "." + prop : "((" + declaringType + ")o)." + prop;
            b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(").Append(Literal(name)).Append(", typeof(").Append(pt).Append("), static o => ").Append(access).Append(", ");
            b.Append(GetCreationHandling(coreAssembly, p) != 1 && !ConstructorBound(constructor, p) && p.SetMethod?.DeclaredAccessibility == Accessibility.Public && !p.SetMethod.IsInitOnly ? "static (o,v) => " + access + " = (" + castType + ")v!" : "null");
            b.Append(", global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.").Append(kind).Append(", ").Append(Literal(nsValue)).Append(", ").Append(Find(coreAssembly, p, Required) is not null || keywordRequired && p.IsRequired ? "true" : "false").Append(", ")
                .Append((Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(", null, ").Append(MemberNullable(p, p.Type, output: true) ? "true" : "false").Append(", ").Append(inputNullable ? "true" : "false");
            if (GetIgnoreCondition(coreAssembly, p) is { } condition) b.Append(", ").Append(ConditionLiteral(condition));
            else if (GetCreationHandling(coreAssembly, p) is not null) b.Append(", null");
            if (GetCreationHandling(coreAssembly, p) is { } creation) b.Append(", ").Append(CreationLiteral(creation));
            b.Append(')');
            if (string.Equals(kind, "Element", StringComparison.Ordinal) && GetArrayItem(coreAssembly, p, out var arrayItemName, out var arrayItemNs) && CanEmitCollectionItemMetadata(coreAssembly))
                b.Append(".WithCollectionItem(").Append(arrayItemName is null ? "null" : Literal(arrayItemName)).Append(", ").Append(arrayItemNs is null ? "null" : Literal(arrayItemNs)).Append(')');
            b.AppendLine(",");
        }
        foreach (var field in MappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var format = SymbolDisplayFormat.FullyQualifiedFormat;
            var castFormat = format.WithMiscellaneousOptions(format.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
            var access = "((" + field.ContainingType.ToDisplayString(format) + ")o)." + Escape(field.Name);
            b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(").Append(Literal(FieldName(coreAssembly, field)))
                .Append(", typeof(").Append(field.Type.ToDisplayString(format)).Append("), static o => ").Append(access)
                .Append(", static (o,v) => ").Append(access).Append(" = (").Append(field.Type.ToDisplayString(castFormat)).Append(")v!")
                .Append(", global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.Element, ").Append(Literal(FieldNamespace(coreAssembly, field)))
                .Append(", false, 0, null, ").Append(MemberNullable(field, field.Type, output: true) ? "true" : "false")
                .Append(", ").Append(MemberNullable(field, field.Type, output: false) ? "true" : "false").AppendLine("),");
        }
        if (constructor is not null)
            b.Append("}; return new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<").Append(full).Append(">(").Append(Literal(GetRoot(coreAssembly, model))).Append(", null, __members, ");
        else b.Append("}, ");
        b.Append(Literal(GetRootNamespace(coreAssembly, model)));
        if (handler is not null) b.Append(", ").Append(handler);
        var unmapped = UnmappedAttribute(model, coreAssembly);
        if (!IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported)
        {
            var callbacks = s_xmlOnCallbackNames.Select(name =>
            {
                var contract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name);
                return (Name: name, Implemented: model.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, contract)));
            }).ToArray();
            if (constructor is not null || callbacks.Any(c => c.Implemented) || unmapped is not null)
                foreach (var callback in callbacks)
                    b.Append(", ").Append(callback.Implemented ? "static o => ((global::System.Text.Xml.Serialization.IXmlOn" + callback.Name + ")o).On" + callback.Name + "()" : "null");
        }
        if (unmapped is not null)
            b.Append(", global::System.Text.Xml.XmlUnmappedMemberHandling.").Append((int)unmapped.ConstructorArguments[0].Value! == 0 ? "Skip" : "Disallow");
        else if (constructor is not null) b.Append(", null");
        if (constructor is not null)
        {
            var format = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
            var initializers = Initializers(coreAssembly, model, constructor);
            b.Append(", static __args => new ").Append(full).Append('(').AppendJoin(", ", constructor.Parameters.Select((p, index) =>
                string.Create(CultureInfo.InvariantCulture, $"({p.Type.ToDisplayString(format)})__args[{index}]!"))).Append(')');
            if (initializers.Length != 0)
                b.Append(" { ").AppendJoin(", ", initializers.Select((p, index) => string.Create(CultureInfo.InvariantCulture, $"{Escape(p.Name)} = ({p.Type.ToDisplayString(format)})__args[{constructor.Parameters.Length + index}]!"))).Append(" }");
            b.Append(", new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in constructor.Parameters)
                b.Append("__members[").Append(Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))).Append("],");
            foreach (var initializer in initializers)
                b.Append("__members[").Append(Array.FindIndex(properties, p => SymbolEqualityComparer.Default.Equals(p, initializer))).Append("],");
            b.Append("}, new object?[] {").AppendJoin(", ", constructor.Parameters.Select(ConstructorDefault)
                .Concat(initializers.Select(p => "default(" + p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")"))).Append("}, new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in constructor.Parameters.Where(p => !p.HasExplicitDefaultValue))
                b.Append("__members[").Append(Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))).Append("],");
            b.Append('}');
        }
        b.Append(')');
        if (constructor is not null) b.Append("; }");
    }

    private static bool MemberNullable(ISymbol member, ITypeSymbol type, bool output)
    {
        if (!type.IsReferenceType && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) return false;
        // ponytail: generic declaring contracts keep type-only nullability until that annotation profile is admitted.
        if (member.ContainingType?.IsGenericType == true) return true;
        IEnumerable<AttributeData> attributes = member.GetAttributes();
        if (member is IPropertySymbol property)
        {
            if (output ? property.GetMethod is null : property.SetMethod is null) return true;
            attributes = attributes.Concat(output ? property.GetMethod!.GetReturnTypeAttributes() : property.SetMethod!.Parameters.Last().GetAttributes());
        }
        // C# moves property flow attributes onto accessor parameters when emitting PE metadata.
        if (attributes.Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis." + (output ? "NotNullAttribute" : "DisallowNullAttribute"), StringComparison.Ordinal))) return false;
        if (attributes.Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis." + (output ? "MaybeNullAttribute" : "AllowNullAttribute"), StringComparison.Ordinal))) return true;
        return type.NullableAnnotation != NullableAnnotation.NotAnnotated;
    }

    private static string? ConstructorDefault(IParameterSymbol parameter)
    {
        string type = parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is null) return "default(" + type + ")";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string? value = parameter.ExplicitDefaultValue switch
        {
            string text => Literal(text),
            char character => SymbolDisplay.FormatLiteral(character, true),
            bool flag => flag ? "true" : "false",
            float number => "global::System.BitConverter.Int32BitsToSingle(" + BitConverter.SingleToInt32Bits(number).ToString(culture) + ")",
            double number => "global::System.BitConverter.Int64BitsToDouble(" + BitConverter.DoubleToInt64Bits(number).ToString(culture) + "L)",
            decimal number => Decimal(number),
            DateTime date when date.Kind == DateTimeKind.Unspecified => "new global::System.DateTime(" + date.Ticks.ToString(culture) + "L)",
            sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(parameter.ExplicitDefaultValue, culture),
            _ => null
        };
        return value is null ? null : "(" + type + ")(" + value + ")";

        string Decimal(decimal number)
        {
            var bits = decimal.GetBits(number);
            return "new decimal(" + string.Join(", ", bits.Take(3).Select(n => n.ToString(culture))) + ", " +
                (bits[3] < 0 ? "true" : "false") + ", (byte)" + ((bits[3] >> 16) & 255).ToString(culture) + ")";
        }
    }

    private static AttributeData? UnmappedAttribute(INamedTypeSymbol model, IAssemblySymbol coreAssembly)
    {
        var contract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlUnmappedMemberHandlingAttribute");
        return contract is null ? null : model.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract));
    }

    private static int? GetCreationHandling(IAssemblySymbol coreAssembly, IPropertySymbol property)
    {
        var attribute = Find(coreAssembly, property, "System.Text.Xml.Serialization.XmlObjectCreationHandlingAttribute");
        if (attribute is null) return null;
        return attribute.ConstructorArguments.Length == 1 &&
            attribute.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int value } argument &&
            SymbolEqualityComparer.Default.Equals(argument.Type,
                coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlObjectCreationHandling")) ? value : -1;
    }

    private static string CreationLiteral(int value) =>
        "global::System.Text.Xml.Serialization.XmlObjectCreationHandling." + (value == 0 ? "Replace" : "Populate");

    private static int? GetIgnoreCondition(IAssemblySymbol coreAssembly, IPropertySymbol property)
    {
        var attribute = Find(coreAssembly, property, Ignore);
        if (attribute is null) return null;
        var argument = attribute.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Condition", StringComparison.Ordinal));
        if (argument.Key is null) return 1;
        return argument.Value.Kind == TypedConstantKind.Enum && argument.Value.Value is int value &&
            SymbolEqualityComparer.Default.Equals(argument.Value.Type,
                coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlIgnoreCondition")) ? value : -1;
    }

    private static string ConditionLiteral(int condition) => "global::System.Text.Xml.Serialization.XmlIgnoreCondition." + (condition switch
    {
        0 => "Never",
        1 => "Always",
        2 => "WhenWritingDefault",
        3 => "WhenWritingNull",
        4 => "WhenWriting",
        5 => "WhenReading",
        _ => throw new ArgumentOutOfRangeException(nameof(condition))
    });

    private static string? GetKind(IAssemblySymbol coreAssembly, IPropertySymbol p)
    {
        if (GetIgnoreCondition(coreAssembly, p) == 1) return null;
        if (Find(coreAssembly, p, Text) is not null) return "Text";
        if (Find(coreAssembly, p, Attribute) is not null) return "Attribute";
        return "Element";
    }
    private static AttributeData? Find(IAssemblySymbol coreAssembly, ISymbol symbol, string name)
    {
        var contract = coreAssembly.GetTypeByMetadataName(name);
        if (contract is null) return null;
        for (ISymbol? current = symbol; current is not null; current = current switch
        {
            IPropertySymbol { OverriddenProperty: not null } property => property.OverriddenProperty,
            INamedTypeSymbol { BaseType: not null } type => type.BaseType,
            _ => null
        })
            if (current.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract)) is { } attribute) return attribute;
        return null;
    }
    private static string GetRoot(IAssemblySymbol coreAssembly, INamedTypeSymbol t) => Find(coreAssembly, t, Root)?.ConstructorArguments.FirstOrDefault().Value as string ?? t.Name;
    private static string GetRootNamespace(IAssemblySymbol coreAssembly, INamedTypeSymbol t) => Find(coreAssembly, t, Root)?.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Namespace", StringComparison.Ordinal)).Value.Value as string ?? "";
    private static string GetMemberName(IAssemblySymbol coreAssembly, IPropertySymbol p) => Find(coreAssembly, p, string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) ? Attribute : Element)?.ConstructorArguments.FirstOrDefault().Value as string ?? p.Name;
    private static string GetNamespace(IAssemblySymbol coreAssembly, IPropertySymbol p) => Find(coreAssembly, p, string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) ? Attribute : Element)?.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Namespace", StringComparison.Ordinal)).Value.Value as string ?? "";
    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, true);
    // ponytail: four hex digits per UTF16 unit; compact encoding if long on-disk generated paths are required.
    private static string SafeHint(INamedTypeSymbol type) => string.Concat(type.ToDisplayString().Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
