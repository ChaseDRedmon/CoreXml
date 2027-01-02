using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CoreXml.SourceGeneration;

[Generator]
public sealed partial class XmlSerializerGenerator : IIncrementalGenerator
{
    private const string Serializable = "CoreXml.Serialization.XmlSerializableAttribute";
    private const string GenerationOptions = "CoreXml.Serialization.XmlSourceGenerationOptionsAttribute";
    private const string Root = "CoreXml.Serialization.XmlRootAttribute";
    private const string Element = "CoreXml.Serialization.XmlElementAttribute";
    private const string Attribute = "CoreXml.Serialization.XmlAttributeAttribute";
    private const string Text = "CoreXml.Serialization.XmlTextAttribute";
    private const string Ignore = "CoreXml.Serialization.XmlIgnoreAttribute";
    private const string Required = "CoreXml.Serialization.XmlRequiredAttribute";
    private const string PropertyOrder = "CoreXml.Serialization.XmlPropertyOrderAttribute";
    private const string Constructor = "CoreXml.Serialization.XmlConstructorAttribute";
    private const string ArrayItem = "CoreXml.Serialization.XmlArrayItemAttribute";
    private const string Include = "CoreXml.Serialization.XmlIncludeAttribute";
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
    private const string FrozenSetPrefix = "global::System.Collections.Frozen.FrozenSet<";
    private const string FrozenDictionaryPrefix = "global::System.Collections.Frozen.FrozenDictionary<";
    private const string ReadOnlyCollectionPrefix = "global::System.Collections.ObjectModel.ReadOnlyCollection<";
    private static readonly DiagnosticDescriptor InvalidContext = new("CXMLG001", "Invalid XML serializer context", "{0}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor UnsupportedModel = new("CXMLG002", "Unsupported XML model", "Type '{0}' is unsupported: {1}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidPropertyName = new("CXMLG003", "Invalid generated XML metadata member", "{0}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidGenerationMode = new("CXMLG004", "Invalid XML generation mode", "{0}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly SymbolDisplayFormat NullableFullyQualifiedFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    private static readonly DiagnosticDescriptor InvalidRuntimeSetting = new("CXMLG005", "Invalid XML generated runtime setting", "{0}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor AmbiguousUnion = new("CXMLG006", "Ambiguous XML union contract", "Union '{0}' has an ambiguous XML contract: {1}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor InvalidClosedHierarchy = new("CXMLG007", "Invalid closed hierarchy polymorphism", "Type '{0}' has invalid closed hierarchy polymorphism: {1}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor RedundantClosedInference = new("CXMLG008", "Redundant closed hierarchy inference", "Type '{0}' enables InferClosedTypePolymorphism alongside explicit derived-type registrations; explicit registrations replace closed-hierarchy inference", "CoreXml", DiagnosticSeverity.Warning, true);
    private static readonly DiagnosticDescriptor InvalidOpenGenericDerived = new("CXMLG009", "Invalid open generic derived type", "Type '{0}' has an invalid open generic derived type registration: {1}", "CoreXml", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor Tier1FastPathBailout = new(
        "CXMLG012",
        "Tier-1 fast-path bailout",
        "Type '{0}' falls back from Tier-1 generated fast path ({1})",
        "CoreXml.Performance",
        DiagnosticSeverity.Info,
        isEnabledByDefault: false,
        description: "An [XmlSerializable] root type in Default generation mode is ineligible for one or both generated Tier-1 UTF-8 fast paths (TrySerialize / TryDeserialize) and falls back to the general metadata engine.",
        helpLinkUri: "https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/analyzers/CXMLG012.md");
    private readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, System.Collections.Generic.IEnumerable<T>
        where T : IEquatable<T>
    {
        public static readonly EquatableArray<T> Empty = new([]);
        private readonly T[]? _items;

        public EquatableArray(T[]? items) => _items = items;
        public T[] Items => _items ?? [];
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
        public readonly List<DiagnosticRecord> Items = [];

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
        context.RegisterSourceOutput(
            serializableDiagnostics.Combine(context.CompilationProvider).Combine(context.AnalyzerConfigOptionsProvider),
            static (spc, triple) => ReportDiagnostics(spc, triple.Left.Left, triple.Left.Right, triple.Right));

        var optionsDiagnostics = optionsOnlyResults
            .Where(static r => !r.Diagnostics.IsEmpty)
            .Select(static (r, _) => r.Diagnostics);
        context.RegisterSourceOutput(optionsDiagnostics.Combine(context.CompilationProvider),
            static (spc, pair) => ReportDiagnostics(spc, pair.Left, pair.Right));
    }

    private static bool IsOptInDiagnosticEnabledInCompilation(
        Compilation compilation,
        AttributeData[] registrations,
        SyntaxTree? fallbackTree,
        string diagnosticId,
        CancellationToken cancellationToken)
    {
        if (compilation.Options.SyntaxTreeOptionsProvider is { } treeOptionsProvider)
        {
            for (int i = 0; i < registrations.Length; i++)
            {
                SyntaxTree? regTree = registrations[i].ApplicationSyntaxReference?.SyntaxTree;
                if (regTree is not null &&
                    treeOptionsProvider.TryGetDiagnosticValue(regTree, diagnosticId, cancellationToken, out ReportDiagnostic regReport) &&
                    regReport != ReportDiagnostic.Default)
                {
                    if (regReport != ReportDiagnostic.Suppress)
                        return true;
                }
            }
            if (fallbackTree is not null &&
                treeOptionsProvider.TryGetDiagnosticValue(fallbackTree, diagnosticId, cancellationToken, out ReportDiagnostic fallbackReport) &&
                fallbackReport != ReportDiagnostic.Default)
            {
                if (fallbackReport != ReportDiagnostic.Suppress)
                    return true;
            }
            if (treeOptionsProvider.TryGetGlobalDiagnosticValue(diagnosticId, cancellationToken, out ReportDiagnostic globalReport) &&
                globalReport != ReportDiagnostic.Default)
            {
                return globalReport != ReportDiagnostic.Suppress;
            }
        }

        return compilation.Options.SpecificDiagnosticOptions.TryGetValue(diagnosticId, out ReportDiagnostic specific) &&
            specific is not (ReportDiagnostic.Default or ReportDiagnostic.Suppress);
    }

    private static bool IsOptInDiagnosticEnabled(
        Compilation compilation,
        AnalyzerConfigOptionsProvider? optionsProvider,
        SyntaxTree? syntaxTree,
        string diagnosticId,
        string category)
    {
        string idKey = "dotnet_diagnostic." + diagnosticId.ToLowerInvariant() + ".severity";
        AnalyzerConfigOptions? treeOpts = optionsProvider is not null && syntaxTree is not null
            ? optionsProvider.GetOptions(syntaxTree)
            : null;

        // 1. Per-rule explicit override in AnalyzerConfigOptionsProvider (.editorconfig / .globalconfig)
        if (optionsProvider is not null &&
            TryReadSeveritySetting(treeOpts, optionsProvider.GlobalOptions, idKey, out bool enabledById))
        {
            return enabledById;
        }

        // 2. Per-rule explicit override in CompilationOptions.SyntaxTreeOptionsProvider
        if (compilation.Options.SyntaxTreeOptionsProvider is { } treeOptionsProvider)
        {
            if (syntaxTree is not null &&
                treeOptionsProvider.TryGetDiagnosticValue(syntaxTree, diagnosticId, default, out ReportDiagnostic treeReport) &&
                treeReport != ReportDiagnostic.Default)
            {
                return treeReport != ReportDiagnostic.Suppress;
            }
            if (treeOptionsProvider.TryGetGlobalDiagnosticValue(diagnosticId, default, out ReportDiagnostic globalReport) &&
                globalReport != ReportDiagnostic.Default)
            {
                return globalReport != ReportDiagnostic.Suppress;
            }
        }

        // 3. Per-rule explicit override in CompilationOptions.SpecificDiagnosticOptions
        if (compilation.Options.SpecificDiagnosticOptions.TryGetValue(diagnosticId, out ReportDiagnostic specific) &&
            specific != ReportDiagnostic.Default)
        {
            return specific != ReportDiagnostic.Suppress;
        }

        // 4. Category and global analyzer severity fallbacks in AnalyzerConfigOptionsProvider
        if (optionsProvider is not null)
        {
            if (TryReadSeveritySetting(treeOpts, optionsProvider.GlobalOptions, "dotnet_analyzer_diagnostic.category-" + category.ToLowerInvariant() + ".severity", out bool enabledByCategory))
                return enabledByCategory;
            if (TryReadSeveritySetting(treeOpts, optionsProvider.GlobalOptions, "dotnet_analyzer_diagnostic.severity", out bool enabledGlobal))
                return enabledGlobal;
        }

        return false;

        static bool TryReadSeveritySetting(AnalyzerConfigOptions? primary, AnalyzerConfigOptions fallback, string key, out bool enabled)
        {
            if ((primary is not null && primary.TryGetValue(key, out string? raw)) ||
                fallback.TryGetValue(key, out raw))
            {
                string trimmed = raw.Trim();
                if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("suppress", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("default", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                    return true;
                }
                if (trimmed.Equals("silent", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("hidden", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("suggestion", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("info", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("warning", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("error", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                    return true;
                }
            }
            enabled = false;
            return false;
        }
    }

    private static void ReportDiagnostics(SourceProductionContext spc, EquatableArray<DiagnosticRecord> diagnostics, Compilation compilation, AnalyzerConfigOptionsProvider? optionsProvider = null)
    {
        IReadOnlyList<SyntaxTree>? trees = null;
        foreach (var d in diagnostics)
        {
            var descriptor = d.DescriptorId switch
            {
                "CXMLG001" => InvalidContext,
                "CXMLG002" => UnsupportedModel,
                "CXMLG003" => InvalidPropertyName,
                "CXMLG004" => InvalidGenerationMode,
                "CXMLG005" => InvalidRuntimeSetting,
                "CXMLG006" => AmbiguousUnion,
                "CXMLG007" => InvalidClosedHierarchy,
                "CXMLG008" => RedundantClosedInference,
                "CXMLG009" => InvalidOpenGenericDerived,
                "CXMLG010" => InvalidEnumWireName,
                "CXMLG011" => AmbiguousChoice,
                "CXMLG012" => Tier1FastPathBailout,
                _ => InvalidContext
            };
            Location loc;
            if (d.SyntaxTreeIndex >= 0)
            {
                trees ??= compilation.SyntaxTrees as IReadOnlyList<SyntaxTree> ?? [.. compilation.SyntaxTrees];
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
            if (!descriptor.IsEnabledByDefault &&
                !IsOptInDiagnosticEnabled(compilation, optionsProvider, loc.SourceTree, descriptor.Id, descriptor.Category))
            {
                continue;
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
        _ = GenerationModes(settings, [], diagnostics, cancellationToken);
        if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings, cancellationToken))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        _ = RuntimeSettings(settings, diagnostics, cancellationToken);
        return diagnostics.Items.Count == 0 ? null : new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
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
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        if (!CanEmitEditionSettings(coreAssembly, binding, settings, cancellationToken))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        var defaults = RuntimeSettings(settings, diagnostics, cancellationToken);
        if (modes is null || defaults is null)
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        if (type.ContainingType is not null || type.TypeParameters.Length != 0 ||
            type.IsFileLocal ||
            type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal) ||
            type.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is not ClassDeclarationSyntax { Modifiers: var mods } || !mods.Any(SyntaxKind.PartialKeyword)) ||
            !SymbolEqualityComparer.Default.Equals(type.BaseType, contextContract) || type.IsAbstract ||
            type.InstanceConstructors.Where(c => c.Parameters.Length == 0).Take(2).Count() != 1)
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(), $"'{type}' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        var constructor = type.InstanceConstructors.Single(c => c.Parameters.Length == 0);
        bool setsRequired = constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal));
        if ((!setsRequired && (AllProperties(type).Any(p => p.IsRequired) || AllFields(type).Any(f => f.IsRequired))) ||
            IsErrorObsolete(constructor))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"'{type}' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true).");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        bool usesDataContract = ContextUsesDataContractAttributes(settings);
        bool contextInferClosed = ContextInfersClosedPolymorphism(settings);
        var roots = new List<INamedTypeSymbol>();
        var rootEntries = new List<ITypeSymbol>();
        var rootEntrySet = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var requests = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var rootRequests = new Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default);
        var invalid = false;
        var structuralRequests = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
        for (int i = 0; i < registrations.Length; i++)
        {
            object? rawArg = registrations[i].ConstructorArguments.FirstOrDefault().Value;
            if (rawArg is ITypeSymbol rawRegType)
                rawArg = NormalizeTupleType(compilation, rawRegType);
            if (!usesDataContract && rawArg is ITypeSymbol regType &&
                (IsSupportedRootScalar(coreAssembly, regType, type) || IsSupportedRootCollection(coreAssembly, module, regType, type, out _, out _, contextInferClosed) || IsSupportedRootDictionary(coreAssembly, module, regType, type, out _, out _, contextInferClosed) || IsSupportedRootNullableStruct(coreAssembly, module, regType, type, out _)))
            {
                if (rootRequests.TryGetValue(regType, out int previousRootMode) && previousRootMode != modes[i])
                {
                    ReportModeError(registrations[i], diagnostics, $"Type '{regType}' has conflicting effective generation modes. Use the same mode for duplicate registrations.", cancellationToken);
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
                        regType.ToDisplayString(), "StructuralStruct requires exactly one Boolean constant when specified");
                    invalid = true;
                    continue;
                }
                if (structuralArguments.Length == 1 && (bool)structuralArguments[0].Value.Value!)
                {
                    diagnostics.Report(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation(),
                        regType.ToDisplayString(), "StructuralStruct is only supported on structural structs");
                    invalid = true;
                    continue;
                }
                rootRequests[regType] = modes[i];
                if (rootEntrySet.Add(regType))
                    rootEntries.Add(regType);
                continue;
            }
            if (rawArg is INamedTypeSymbol model)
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
        }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        if (usesDataContract)
        {
            bool dcSupportsUtf8Literals = ctx.SemanticModel.SyntaxTree.Options is CSharpParseOptions dcParseOptions &&
                dcParseOptions.LanguageVersion >= LanguageVersion.CSharp11;
            return TransformDataContractContext(compilation, coreAssembly, module, type, roots, registrations, requests, settings, defaults, dcSupportsUtf8Literals, diagnostics, cancellationToken);
        }
        bool contextPreserveInitOnly = ContextPreservesInitOnlyDefaults(settings);
        int contextPropertyNamingPolicy = settings.SelectMany(setting => setting.NamedArguments)
            .FirstOrDefault(argument => string.Equals(argument.Key, "PropertyNamingPolicy", StringComparison.Ordinal)).Value.Value is int selectedPropPolicy && selectedPropPolicy is >= 1 and <= 6
            ? selectedPropPolicy : 0;
        var closedGenericAllowed = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var models = new List<INamedTypeSymbol>();
        var collections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
        var rootCollections = new Dictionary<ITypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
        foreach (var model in roots) AddModel(coreAssembly, module, compilation, model, contextInferClosed, models, collections, closedGenericAllowed, contextType: type);
        foreach (var rootEntry in rootEntries)
        {
            var rCols = new SortedSet<string>(StringComparer.Ordinal);
            rootCollections[rootEntry] = rCols;
            ObjectTypes(coreAssembly, module, rootEntry, rCols);
            DiscoverRootEntryModels(coreAssembly, module, compilation, rootEntry, contextInferClosed, models, collections, closedGenericAllowed, type);
        }
        var validated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            if (!Validate(coreAssembly, module, binding, model, diagnostics, validated, structuralRequests.TryGetValue(model, out bool structural) && structural, contextInferClosed, closedGenericAllowed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType: type)) { invalid = true; continue; }
            if (UnmappedAttribute(model, coreAssembly) is not { } unmapped) continue;
            if (unmapped.ConstructorArguments.Length == 1 &&
                unmapped.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int policy } && policy is 0 or 1 &&
                model.TypeKind == TypeKind.Class && !IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported) continue;
            diagnostics.Report(UnsupportedModel,
                unmapped.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation() ?? model.Locations.FirstOrDefault(),
                model.ToDisplayString(), "XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class.", model);
            invalid = true;
        }
        foreach (var rootEntry in rootEntries)
        {
            if (!ValidateRootEntry(coreAssembly, module, binding, rootEntry, diagnostics, validated, contextInferClosed, closedGenericAllowed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType: type))
                invalid = true;
        }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        // Preserve admission diagnostics before checking emitted identities.
        foreach (var model in models)
            if (!CanEmitMetadata(coreAssembly, module, binding, model, contextInferClosed, structuralRequests.TryGetValue(model, out bool sMeta) && sMeta, contextPreserveInitOnly))
            {
                diagnostics.Report(UnsupportedModel, model.Locations.FirstOrDefault(),
                    model.ToDisplayString(), "model metadata cannot be emitted with the expected globally bound identities", model);
                invalid = true;
            }
        if (invalid) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        int dictionaryKeyPolicy = settings.SelectMany(setting => setting.NamedArguments)
            .FirstOrDefault(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal)).Value.Value is int selectedPolicy ? selectedPolicy : 0;
        if ((defaults.Length != 0 || GeneratesOptionsConstructor(type, cancellationToken)) &&
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.XmlSerializerOptions") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "UnmappedMemberHandling", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.XmlUnmappedMemberHandling") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DefaultIgnoreCondition", StringComparison.Ordinal))) &&
            !CanEmitCoreType(coreAssembly, binding, "CoreXml.Serialization.XmlIgnoreCondition") ||
            settings.Any(setting => setting.NamedArguments.Any(argument => string.Equals(argument.Key, "DictionaryKeyPolicy", StringComparison.Ordinal) && argument.Value.Value is int policy && policy != 0)) &&
            !CanEmitDictionaryKeyPolicy(coreAssembly, binding, dictionaryKeyPolicy) ||
            contextPropertyNamingPolicy != 0 && !CanEmitPropertyNamingPolicy(coreAssembly, binding, contextPropertyNamingPolicy))
        {
            diagnostics.Report(InvalidContext, type.Locations.FirstOrDefault(),
                $"Context '{type}' cannot emit generated options with the expected globally bound Core identities.");
            return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        }
        var names = PropertyNames(compilation, type, coreAssembly, module, contextInferClosed, contextPreserveInitOnly, structuralRequests, models, rootEntries, registrations, defaults.Length != 0, collections, rootCollections, diagnostics, cancellationToken);
        if (names is null) return new ContextResult(null, null, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
        var handlers = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        foreach (var model in models)
            if (requests.TryGetValue(model, out int mode) && mode == 0 &&
                !IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed) &&
                DirectHandler(coreAssembly, module, binding, model, contextPreserveInitOnly, contextPropertyNamingPolicy) is { } handler)
                handlers.Add(model, handler);
        bool hasMetadataModel = models.Exists(m => requests.TryGetValue(m, out int mode) && mode != 0);
        bool hasMetadataRoot = rootEntries.Exists(r => rootRequests.TryGetValue(r, out int mode) && mode != 0);
        List<INamedTypeSymbol> fastCandidateModels;
        if (!hasMetadataModel && !hasMetadataRoot)
        {
            fastCandidateModels = models;
        }
        else
        {
            var defaultQueue = new List<INamedTypeSymbol>();
            var dummyCollections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
            var dummyClosedGenericAllowed = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var model in roots)
            {
                if (requests.TryGetValue(model, out int mMode) && mMode == 0)
                    AddModel(coreAssembly, module, compilation, model, contextInferClosed, defaultQueue, dummyCollections, dummyClosedGenericAllowed, contextType: type);
            }
            foreach (var rootEntry in rootEntries)
            {
                if (rootRequests.TryGetValue(rootEntry, out int rMode) && rMode == 0)
                    DiscoverRootEntryModels(coreAssembly, module, compilation, rootEntry, contextInferClosed, defaultQueue, dummyCollections, dummyClosedGenericAllowed, type);
            }
            var defaultReachable = new HashSet<INamedTypeSymbol>(defaultQueue, SymbolEqualityComparer.Default);
            fastCandidateModels = [];
            foreach (var m in models)
            {
                if (defaultReachable.Contains(m) && !(requests.TryGetValue(m, out int mMode) && mMode != 0))
                    fastCandidateModels.Add(m);
            }
        }
        bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
        bool collectBailoutDiagnostics = IsOptInDiagnosticEnabledInCompilation(compilation, registrations, declaration.SyntaxTree, Tier1FastPathBailout.Id, cancellationToken);
        var polyPlans = BuildPolymorphicPlanMap(coreAssembly, module, compilation, fastCandidateModels, structuralRequests, contextInferClosed);
        var unionPlans = BuildUnionPlanMap(coreAssembly, module, fastCandidateModels, structuralRequests);
        Dictionary<INamedTypeSymbol, string>? readBailoutReasons = collectBailoutDiagnostics
            ? [with(SymbolEqualityComparer.Default)]
            : null;
        Dictionary<INamedTypeSymbol, string>? writeBailoutReasons = collectBailoutDiagnostics
            ? [with(SymbolEqualityComparer.Default)]
            : null;
        var readModels = ComputeReadSupportedModels(coreAssembly, module, fastCandidateModels, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType: type, polyPlans: polyPlans, unionPlans: unionPlans, bailoutReasons: readBailoutReasons);
        HashSet<INamedTypeSymbol> cyclicWriteModels;
        List<INamedTypeSymbol> writeModels;
        if (providerShadowed)
        {
            writeModels = [];
            cyclicWriteModels = [with(SymbolEqualityComparer.Default)];
            if (writeBailoutReasons is not null)
            {
                foreach (var m in fastCandidateModels)
                    writeBailoutReasons[m] = "assembly defines System.Globalization.CultureInfo, shadowing the culture provider required by fast writers";
            }
        }
        else
        {
            writeModels = ComputeWriteSupportedModels(coreAssembly, module, fastCandidateModels, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType: type, polyPlans: polyPlans, unionPlans: unionPlans, cyclicWriteModels: out cyclicWriteModels, bailoutReasons: writeBailoutReasons);
        }
        readModels = FilterAnnotatedGenericFastModels(coreAssembly, module, readModels, polyPlans, unionPlans, readBailoutReasons);
        writeModels = FilterAnnotatedGenericFastModels(coreAssembly, module, writeModels, polyPlans, unionPlans, writeBailoutReasons);
        readModels = FilterLeafConverterFastModels(coreAssembly, module, binding, readModels, isRead: true, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans, readBailoutReasons);
        writeModels = FilterLeafConverterFastModels(coreAssembly, module, binding, writeModels, isRead: false, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans, writeBailoutReasons);
        writeModels = FilterQNameCollisionWriteModels(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans, writeBailoutReasons);
        var activePolyWritePlansAfterFilter = FilterActivePolyPlans(polyPlans, writeModels);
        var activeUnionWritePlansAfterFilter = FilterActiveUnionPlans(coreAssembly, module, unionPlans, writeModels);
        cyclicWriteModels = FilterCyclesAndComputeCyclicWriteModels(
            coreAssembly, module, new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default),
            activePolyWritePlansAfterFilter, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionWritePlansAfterFilter);
        var readModelSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        var writeModelSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var fastReadRoots = ComputeFastReadRootEntries(coreAssembly, module, rootEntries, rootRequests, readModelSet, type);
        var fastWriteRoots = providerShadowed
            ? []
            : ComputeFastWriteRootEntries(coreAssembly, module, rootEntries, rootRequests, writeModelSet, contextPreserveInitOnly, contextPropertyNamingPolicy, type, polyPlans: activePolyWritePlansAfterFilter, cyclicWriteModels: cyclicWriteModels, unionPlans: activeUnionWritePlansAfterFilter);
        if (collectBailoutDiagnostics)
        {
            ReportTier1FastPathBailouts(
                compilation, coreAssembly, module, type, registrations, requests, rootRequests,
                readModelSet, writeModelSet, readBailoutReasons!, writeBailoutReasons!,
                fastReadRoots, fastWriteRoots, providerShadowed, diagnostics, cancellationToken);
        }
        bool supportsUtf8Literals = ctx.SemanticModel.SyntaxTree.Options is CSharpParseOptions parseOptions &&
            parseOptions.LanguageVersion >= LanguageVersion.CSharp11;
        string? editionGuard = null;
        if (CanBindEditionContract(coreAssembly, binding) &&
            HasFifthEditionOnlyNames(coreAssembly, module, readModels.Concat(writeModels).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default), contextPropertyNamingPolicy, fastReadRoots.Concat(fastWriteRoots).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default), polyPlans, unionPlans))
        {
            bool configuredFourth = settings.SelectMany(s => s.NamedArguments)
                .Any(a => string.Equals(a.Key, "XmlEdition", StringComparison.Ordinal) && a.Value.Value is int ed && ed == 4);
            editionGuard = configuredFourth
                ? "Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth || "
                : "Options.XmlEdition != global::CoreXml.Xml10Edition.Fifth || ";
        }
        var source = Generate(coreAssembly, module, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, type, models, rootEntries, names, defaults, collections, rootCollections, structuralRequests, handlers, readModels, writeModels, fastReadRoots, fastWriteRoots, rootRequests, supportsUtf8Literals, editionGuard, polyPlans, unionPlans, cancellationToken);
        return new ContextResult(SafeHint(type), source, new EquatableArray<DiagnosticRecord>([.. diagnostics.Items]));
    }

    private static string FormatCascadedBailoutReason(INamedTypeSymbol child, Dictionary<INamedTypeSymbol, string> bailoutReasons)
    {
        string childName = child.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return bailoutReasons.TryGetValue(child, out string? childReason)
            ? $"references ineligible type '{childName}' ({childReason})"
            : $"references ineligible type '{childName}'";
    }

    private static string FormatCombinedTier1Bailout(bool hasWrite, string? writeReason, bool hasRead, string? readReason)
    {
        const string fallbackReason = "model is ineligible for generated Tier-1 fast path";
        string w = writeReason ?? fallbackReason;
        string r = readReason ?? fallbackReason;
        if (!hasWrite && !hasRead)
        {
            return string.Equals(w, r, StringComparison.Ordinal)
                ? $"read & write: {w}"
                : $"write: {w}; read: {r}";
        }
        return !hasWrite ? $"write: {w}" : $"read: {r}";
    }

    private static void ReportTier1FastPathBailouts(
        Compilation compilation,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol contextType,
        AttributeData[] registrations,
        Dictionary<INamedTypeSymbol, int> requests,
        Dictionary<ITypeSymbol, int> rootRequests,
        HashSet<INamedTypeSymbol> readModelSet,
        HashSet<INamedTypeSymbol> writeModelSet,
        Dictionary<INamedTypeSymbol, string> readBailoutReasons,
        Dictionary<INamedTypeSymbol, string> writeBailoutReasons,
        List<ITypeSymbol> fastReadRoots,
        List<ITypeSymbol> fastWriteRoots,
        bool providerShadowed,
        DiagnosticBag diagnostics,
        CancellationToken cancellationToken)
    {
        var fastReadRootSet = new HashSet<ITypeSymbol>(fastReadRoots, SymbolEqualityComparer.Default);
        var fastWriteRootSet = new HashSet<ITypeSymbol>(fastWriteRoots, SymbolEqualityComparer.Default);
        var reported = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        for (int i = 0; i < registrations.Length; i++)
        {
            if (registrations[i].ConstructorArguments.FirstOrDefault().Value is not ITypeSymbol rawRegType)
                continue;
            ITypeSymbol regType = NormalizeTupleType(compilation, rawRegType);
            if (!reported.Add(regType))
                continue;

            Location? loc = registrations[i].ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation()
                ?? contextType.Locations.FirstOrDefault();

            if (regType is INamedTypeSymbol model && requests.TryGetValue(model, out int modelMode))
            {
                if (modelMode != 0)
                    continue;
                bool hasWrite = writeModelSet.Contains(model);
                bool hasRead = readModelSet.Contains(model);
                if (hasWrite && hasRead)
                    continue;
                writeBailoutReasons.TryGetValue(model, out string? writeReason);
                readBailoutReasons.TryGetValue(model, out string? readReason);
                diagnostics.Report(
                    Tier1FastPathBailout,
                    loc,
                    model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    FormatCombinedTier1Bailout(hasWrite, writeReason, hasRead, readReason));
            }
            else if (rootRequests.TryGetValue(regType, out int rootMode) && rootMode == 0)
            {
                if (IsSupportedRootNullableStruct(coreAssembly, module, regType, contextType, out INamedTypeSymbol? underlyingStruct) &&
                    underlyingStruct is not null)
                {
                    bool hasWrite = writeModelSet.Contains(underlyingStruct);
                    bool hasRead = readModelSet.Contains(underlyingStruct);
                    if (hasWrite && hasRead)
                        continue;
                    writeBailoutReasons.TryGetValue(underlyingStruct, out string? writeReason);
                    readBailoutReasons.TryGetValue(underlyingStruct, out string? readReason);
                    diagnostics.Report(
                        Tier1FastPathBailout,
                        loc,
                        regType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                        FormatCombinedTier1Bailout(hasWrite, writeReason, hasRead, readReason));
                    continue;
                }

                bool hasRootWrite = fastWriteRootSet.Contains(regType);
                bool hasRootRead = fastReadRootSet.Contains(regType);
                if (hasRootWrite && hasRootRead)
                    continue;
                string? rootWriteReason = hasRootWrite ? null : DescribeRootEntryBailout(coreAssembly, module, regType, isWrite: true, providerShadowed, writeModelSet, writeBailoutReasons);
                string? rootReadReason = hasRootRead ? null : DescribeRootEntryBailout(coreAssembly, module, regType, isWrite: false, providerShadowed: false, readModelSet, readBailoutReasons);
                diagnostics.Report(
                    Tier1FastPathBailout,
                    loc,
                    regType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    FormatCombinedTier1Bailout(hasRootWrite, rootWriteReason, hasRootRead, rootReadReason));
            }
        }
    }

    private static string DescribeRootEntryBailout(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        bool isWrite,
        bool providerShadowed,
        HashSet<INamedTypeSymbol> eligibleModels,
        Dictionary<INamedTypeSymbol, string> bailoutReasons)
    {
        if (isWrite && providerShadowed)
            return "assembly defines System.Globalization.CultureInfo, shadowing the culture provider required by fast writers";
        if (HasAnnotatedGenericModelType(module, rootType))
            return "uses an XML-annotated generic model type";
        var leaves = new List<ITypeSymbol>(2);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol rawLeaf)
            {
                INamedTypeSymbol leaf = NormalizeTupleNamedType(rawLeaf);
                if (IsFastEligibleModelKind(coreAssembly, module, leaf) && !eligibleModels.Contains(leaf))
                    return FormatCascadedBailoutReason(leaf, bailoutReasons);
            }
        }
        return isWrite
            ? "root type shape or static write depth is not eligible for Tier-1 fast write"
            : "root type shape is not eligible for Tier-1 fast read";
    }



    private static void DiscoverRootEntryModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        ITypeSymbol rootEntry,
        bool contextInferClosed,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        HashSet<INamedTypeSymbol> closedGenericAllowed,
        INamedTypeSymbol contextType)
    {
        if (IsSupportedRootNullableStruct(coreAssembly, module, rootEntry, contextType, out var underlyingStruct) && underlyingStruct is not null)
        {
            AddModel(coreAssembly, module, compilation, underlyingStruct, contextInferClosed, models, collections, closedGenericAllowed, contextType: contextType);
            return;
        }
        var leaves = new List<ITypeSymbol>();
        CollectNestedFastLeafTypes(coreAssembly, module, rootEntry, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            var leafUnwrapped = UnwrapNullable(coreAssembly, leaves[i]);
            if (leafUnwrapped is INamedTypeSymbol leafModel)
            {
                leafModel = NormalizeTupleNamedType(leafModel);
                if (FindDirectAttributeOrSubclass(coreAssembly, leafModel, ConverterAttr) is not null ||
                    IsCSharpUnion(module, leafModel) ||
                    IsSupportedStructModel(coreAssembly, module, leafModel) ||
                    (leafModel.TypeKind == TypeKind.Interface && IsPolymorphicCandidate(coreAssembly, module, leafModel, contextInferClosed)) ||
                    (leafModel.TypeKind == TypeKind.Class && !IsScalar(coreAssembly, leafModel) &&
                     !TryCollection(module, leafModel, out _, out _) && !TryAsyncEnumerable(module, leafModel, out _)))
                {
                    AddModel(coreAssembly, module, compilation, leafModel, contextInferClosed, models, collections, closedGenericAllowed, contextType: contextType);
                }
            }
        }
    }

    private static bool HasFifthEditionOnlyNames(IAssemblySymbol coreAssembly, IModuleSymbol module, IEnumerable<INamedTypeSymbol> models, int contextPropertyNamingPolicy = 0, IEnumerable<ITypeSymbol>? rootEntries = null, Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        foreach (var m in models)
        {
            if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
            {
                if (!XmlNameCharacters.IsFourthEditionNCName(up.RootName)) return true;
                if (up.DiscriminatorAttributeName is { } discName && !XmlNameCharacters.IsFourthEditionNCName(discName)) return true;
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    if (!XmlNameCharacters.IsFourthEditionNCName(up.Cases[ci].XmlName)) return true;
                }
                continue;
            }
            if (!XmlNameCharacters.IsFourthEditionNCName(GetFastRoot(coreAssembly, m))) return true;
            if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
            {
                for (int i = 0; i < pp.DerivedEntries.Length; i++)
                {
                    if (!XmlNameCharacters.IsFourthEditionNCName(pp.DerivedEntries[i].Token))
                        return true;
                }
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var p in ReadableProperties(coreAssembly, m))
            {
                var kind = GetKind(coreAssembly, p);
                if (kind is null or "Text") continue;
                if (string.Equals(kind, "Element", StringComparison.Ordinal) &&
                    TryAnalyzeChoice(coreAssembly, module, m, p, p.Type, out var cp, out _) && cp is not null)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                        if (!XmlNameCharacters.IsFourthEditionNCName(cp.Branches[bi].Name)) return true;
                    continue;
                }
                if (!XmlNameCharacters.IsFourthEditionNCName(ResolveGeneratedPropertyName(coreAssembly, m, p, contextPropertyNamingPolicy))) return true;
                if (GetArrayItem(coreAssembly, p, out var arrayItemName, out _) &&
                    arrayItemName is not null &&
                    !XmlNameCharacters.IsFourthEditionNCName(arrayItemName))
                    return true;
                if (string.Equals(kind, "Element", StringComparison.Ordinal))
                {
                    var rules = PropertyFactsCache.Get(p, coreAssembly).ArrayItemRules;
                    for (int ri = 0; ri < rules.Length; ri++)
                    {
                        var r = rules[ri];
                        string? rn = r.ElementName ?? (r.ItemType is not null ? ResolveSymbolArrayItemDefaultName(coreAssembly, module, r.ItemType) : null);
                        if (rn is not null && !XmlNameCharacters.IsFourthEditionNCName(rn)) return true;
                    }
                }
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, m, out _);
            foreach (var f in GetFastFieldsForModel(coreAssembly, m))
            {
                if (!IsGenericValueTupleMetadataName(m) && GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1) continue;
                if (!IsGenericValueTupleMetadataName(m) && IsExplicitlyIncludedField(coreAssembly, f) &&
                    TryAnalyzeChoice(coreAssembly, module, m, f, f.Type, out var fcp, out _) && fcp is not null)
                {
                    for (int bi = 0; bi < fcp.Branches.Length; bi++)
                        if (!XmlNameCharacters.IsFourthEditionNCName(fcp.Branches[bi].Name)) return true;
                    continue;
                }
                bool isInc = IsGenericValueTupleMetadataName(m) || IsExplicitlyIncludedField(coreAssembly, f);
                if (!XmlNameCharacters.IsFourthEditionNCName(ResolveGeneratedFieldName(coreAssembly, m, f, isIncluded: isInc, contextPropertyNamingPolicy))) return true;
                if (!IsGenericValueTupleMetadataName(m) && GetFieldArrayItem(coreAssembly, f, out var fItemName, out _) &&
                    fItemName is not null &&
                    !XmlNameCharacters.IsFourthEditionNCName(fItemName))
                    return true;
                if (!IsGenericValueTupleMetadataName(m))
                {
                    var rules = GetMemberArrayItemRules(coreAssembly, f);
                    for (int ri = 0; ri < rules.Length; ri++)
                    {
                        var r = rules[ri];
                        string? rn = r.ElementName ?? (r.ItemType is not null ? ResolveSymbolArrayItemDefaultName(coreAssembly, module, r.ItemType) : null);
                        if (rn is not null && !XmlNameCharacters.IsFourthEditionNCName(rn)) return true;
                    }
                }
            }
        }
        if (rootEntries is not null)
        {
            foreach (var root in rootEntries)
            {
                if (!XmlNameCharacters.IsFourthEditionNCName(GetRootScalarOrCollectionWireName(coreAssembly, root)))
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
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("CoreXml.Xml10Edition")) &&
                        value is int edition && edition is 4 or 5
                        ? "global::CoreXml.Xml10Edition." + (edition == 4 ? "Fourth" : "Fifth") : null,
                    "XmlVersion" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("CoreXml.XmlVersion")) &&
                        value is int version && version is 0 or 1
                        ? "global::CoreXml.XmlVersion." + (version == 0 ? "Xml10" : "Xml11") : null,
                    "UnmappedMemberHandling" => value is int mode && mode is 0 or 1 ? "global::CoreXml.XmlUnmappedMemberHandling." + (mode == 0 ? "Skip" : "Disallow") : null,
                    "DefaultIgnoreCondition" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("CoreXml.Serialization.XmlIgnoreCondition")) &&
                        value is int condition && condition is 0 or 2 or 3
                        ? "global::CoreXml.Serialization.XmlIgnoreCondition." + (condition == 0 ? "Never" : condition == 2 ? "WhenWritingDefault" : "WhenWritingNull") : null,
                    "DictionaryKeyPolicy" or "PropertyNamingPolicy" => argument.Value.Kind == TypedConstantKind.Enum &&
                        SymbolEqualityComparer.Default.Equals(argument.Value.Type, attrCore?.GetType("CoreXml.Serialization.XmlKnownNamingPolicy")) &&
                        value is int policy && policy is >= 0 and <= 6
                        ? policy == 0 ? "" : "global::CoreXml.XmlNamingPolicy." + s_knownNamingPolicyNames[policy]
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

    private static string[]? PropertyNames(Compilation compilation, INamedTypeSymbol type, IAssemblySymbol coreAssembly, IModuleSymbol module, bool contextInferClosed, bool contextPreserveInitOnly, Dictionary<INamedTypeSymbol, bool> structuralRequests, List<INamedTypeSymbol> models, List<ITypeSymbol> rootEntries, AttributeData[] registrations, bool emitsDefaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, Dictionary<ITypeSymbol, SortedSet<string>> rootCollections, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        var explicitNames = new Dictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
        var seenRegisteredNames = new Dictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);
        var rootEntrySet = new HashSet<ITypeSymbol>(rootEntries, SymbolEqualityComparer.Default);
        bool invalid = false;
        foreach (var registration in registrations)
        {
            var regType = NormalizeTupleType(compilation, (ITypeSymbol)registration.ConstructorArguments[0].Value!);
            string? explicitProp = registration.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "TypeInfoPropertyName", StringComparison.Ordinal)).Value.Value as string;
            string name;
            if (explicitProp is not null)
            {
                name = explicitProp;
            }
            else if (rootEntrySet.Contains(regType))
            {
                name = regType is INamedTypeSymbol rn && !rn.IsGenericType
                    ? rn.Name
                    : SynthesizeAutoRootPropertyName(regType, [with(StringComparer.Ordinal)]);
            }
            else
            {
                name = ((INamedTypeSymbol)regType).Name;
            }
            if (seenRegisteredNames.TryGetValue(regType, out string? previous))
            {
                if (!string.Equals(previous, name, StringComparison.Ordinal))
                    Error($"Type '{regType}' has conflicting generated property names '{previous}' and '{name}'.", registration);
                else if (explicitProp is not null)
                    explicitNames[regType] = name;
            }
            else
            {
                seenRegisteredNames[regType] = name;
                if (explicitProp is not null)
                    explicitNames[regType] = name;
            }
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
            .Concat(Enumerable.Range(0, rootEntries.Count).SelectMany(j =>
            {
                int entryIdx = models.Count + j;
                var reserved = new List<string>(2) { string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{entryIdx}") };
                if (rootCollections.TryGetValue(rootEntries[j], out var rCols) && rCols.Count != 0)
                    reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{entryIdx}Collections"));
                return reserved;
            }))
            .Concat(s_reservedContextMembers))
        {
            if (string.Equals(name, type.Name, StringComparison.Ordinal) || type.GetMembers(name).Length != 0)
                Error($"Context '{type}' already declares reserved generated member '{name}'.");
            occupied.Add(name);
        }
        int totalEntries = models.Count + rootEntries.Count;
        var names = new string[totalEntries];
        for (int i = 0; i < totalEntries; i++)
        {
            ITypeSymbol entry = i < models.Count ? models[i] : rootEntries[i - models.Count];
            string name = explicitNames.TryGetValue(entry, out string? custom)
                ? custom
                : (i < models.Count
                    ? (models[i].IsGenericType || IsZeroArityValueTupleType(module, models[i]) ? SynthesizeAutoPropertyName(models[i], occupied) : models[i].Name)
                    : SynthesizeAutoRootPropertyName(entry, occupied));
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
