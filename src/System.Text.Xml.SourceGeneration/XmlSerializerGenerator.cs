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
    private const string ImmutableSortedSetPrefix = "global::System.Collections.Immutable.ImmutableSortedSet<";
    private const string ImmutableArrayPrefix = "global::System.Collections.Immutable.ImmutableArray<";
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
    private static readonly DiagnosticDescriptor InvalidRuntimeSetting = new("STXG005", "Invalid XML generated runtime setting", "{0}", "System.Text.Xml", DiagnosticSeverity.Error, true);
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contexts = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { AttributeLists.Count: > 0 },
            static (ctx, _) => ctx.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)ctx.Node) as INamedTypeSymbol)
            .Where(static symbol => symbol is not null)
            .Collect();
        context.RegisterSourceOutput(contexts.Combine(context.CompilationProvider),
            static (ctx, input) => Emit(ctx, input.Left, input.Right));
    }

    private static void Emit(SourceProductionContext context, System.Collections.Immutable.ImmutableArray<INamedTypeSymbol?> candidates, Compilation compilation)
    {
        // Referenced dependencies are trusted inputs, not authenticated publishers. Never choose an ambiguous anchor.
        var assemblies = compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => a.GetTypeByMetadataName("System.Text.Xml.XmlSerializer") is { DeclaredAccessibility: Accessibility.Public })
            .Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
        if (assemblies.Length != 1) return;
        var coreAssembly = assemblies[0];
        var module = compilation.SourceModule;
        var contextContract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializerContext");
        var registrationContract = coreAssembly.GetTypeByMetadataName(Serializable);
        var settingsContract = coreAssembly.GetTypeByMetadataName(GenerationOptions);
        if (contextContract is null || registrationContract is null || settingsContract is null) return;
        foreach (INamedTypeSymbol type in candidates.OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            var attributes = type.GetAttributes();
            var registrations = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, registrationContract)).ToArray();
            var settings = attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, settingsContract)).ToArray();
            var modes = GenerationModes(settings, registrations, context);
            var declaration = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).OfType<ClassDeclarationSyntax>().First();
            var binding = (Model: compilation.GetSemanticModel(declaration.SyntaxTree), Position: declaration.Identifier.SpanStart);
            if (!CanEmitFormattingSettings(coreAssembly, binding, settings))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(),
                    $"Context '{type}' cannot emit formatting settings with the expected globally bound Core properties."));
                continue;
            }
            if (!CanEmitEditionSettings(coreAssembly, binding, settings))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(),
                    $"Context '{type}' cannot emit XmlEdition with the expected globally bound Core enum and properties."));
                continue;
            }
            var defaults = RuntimeSettings(settings, context);
            if (modes is null || defaults is null || registrations.Length == 0) continue;
            if (type.ContainingType is not null || type.TypeParameters.Length != 0 || type.DeclaredAccessibility != Accessibility.Public ||
                type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not ClassDeclarationSyntax { Modifiers: var mods } || !mods.Any(SyntaxKind.PartialKeyword)) ||
                !SymbolEqualityComparer.Default.Equals(type.BaseType, contextContract) || type.IsAbstract ||
                type.InstanceConstructors.Count(c => c.Parameters.Length == 0) != 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(), $"'{type}' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor."));
                continue;
            }
            var constructor = type.InstanceConstructors.Single(c => c.Parameters.Length == 0);
            bool setsRequired = constructor.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
            if ((!setsRequired && (AllProperties(type).Any(p => p.IsRequired) || AllFields(type).Any(f => f.IsRequired))) ||
                IsErrorObsolete(constructor))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(),
                    $"'{type}' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true)."));
                continue;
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
                        ReportModeError(registrations[i], context, $"Type '{model}' has conflicting effective generation modes. Use the same mode for duplicate registrations.");
                        invalid = true;
                    }
                    var structuralArguments = registrations[i].NamedArguments.Where(a => a.Key == "StructuralStruct").ToArray();
                    var structuralSyntax = registrations[i].ApplicationSyntaxReference?.GetSyntax() as AttributeSyntax;
                    int structuralSyntaxCount = structuralSyntax?.ArgumentList?.Arguments.Count(a =>
                        a.NameEquals?.Name.Identifier.ValueText == "StructuralStruct") ?? 0;
                    if (structuralArguments.Length > 1 || structuralSyntaxCount > 1 ||
                        structuralSyntaxCount > structuralArguments.Length ||
                        structuralArguments.Any(a => a.Value.Kind != TypedConstantKind.Primitive ||
                            a.Value.Type?.SpecialType != SpecialType.System_Boolean || a.Value.Value is not bool))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                            model.ToDisplayString(), "StructuralStruct requires exactly one Boolean constant when specified"));
                        invalid = true;
                        continue;
                    }
                    bool structural = structuralArguments.Length == 1 && (bool)structuralArguments[0].Value.Value!;
                    if (structuralRequests.TryGetValue(model, out bool previousStructural) && previousStructural != structural)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, registrations[i].ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                            model.ToDisplayString(), "duplicate registrations must use the same StructuralStruct value"));
                        invalid = true;
                    }
                    structuralRequests[model] = structural;
                    requests[model] = modes[i];
                    roots.Add(model);
                }
                else
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(), "XmlSerializable requires a supported model type."));
                    invalid = true;
                }
            if (invalid) continue;
            var models = new List<INamedTypeSymbol>();
            var collections = new Dictionary<INamedTypeSymbol, SortedSet<string>>(SymbolEqualityComparer.Default);
            foreach (var model in roots) AddModel(coreAssembly, module, model, models, collections);
            var validated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var model in models)
            {
                if (!Validate(coreAssembly, module, binding, model, context, validated, structuralRequests.TryGetValue(model, out bool structural) && structural)) { invalid = true; continue; }
                if (UnmappedAttribute(model, coreAssembly) is not { } unmapped) continue;
                if (unmapped.ConstructorArguments.Length == 1 &&
                    unmapped.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int policy } && policy is 0 or 1 &&
                    model.TypeKind == TypeKind.Class && !IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported) continue;
                context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel,
                    unmapped.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? model.Locations.FirstOrDefault(),
                    model.ToDisplayString(), "XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class."));
                invalid = true;
            }
            if (invalid) continue;
            // Preserve admission diagnostics before checking emitted identities.
            foreach (var model in models)
                if (!CanEmitMetadata(coreAssembly, module, binding, model))
                {
                    context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, model.Locations.FirstOrDefault(),
                        model.ToDisplayString(), "model metadata cannot be emitted with the expected globally bound identities"));
                    invalid = true;
                }
            if (invalid) continue;
            int dictionaryKeyPolicy = settings.SelectMany(setting => setting.NamedArguments)
                .FirstOrDefault(argument => argument.Key == "DictionaryKeyPolicy").Value.Value is int selectedPolicy ? selectedPolicy : 0;
            if ((defaults.Length != 0 || GeneratesOptionsConstructor(type)) &&
                !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlSerializerOptions") ||
                settings.Any(setting => setting.NamedArguments.Any(argument => argument.Key == "UnmappedMemberHandling")) &&
                !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.XmlUnmappedMemberHandling") ||
                settings.Any(setting => setting.NamedArguments.Any(argument => argument.Key == "DefaultIgnoreCondition")) &&
                !CanEmitCoreType(coreAssembly, binding, "System.Text.Xml.Serialization.XmlIgnoreCondition") ||
                settings.Any(setting => setting.NamedArguments.Any(argument => argument.Key == "DictionaryKeyPolicy" && argument.Value.Value is int policy && policy != 0)) &&
                !CanEmitDictionaryKeyPolicy(coreAssembly, binding, dictionaryKeyPolicy))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(),
                    $"Context '{type}' cannot emit generated options with the expected globally bound Core identities."));
                continue;
            }
            var names = PropertyNames(type, models, registrations, defaults.Length != 0, collections, context);
            if (names is null) continue;
            var handlers = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
            foreach (var model in models)
                if (requests.TryGetValue(model, out int mode) && mode == 0 &&
                    DirectHandler(coreAssembly, module, binding, model) is { } handler)
                    handlers.Add(model, handler);
            // One-pass fast-path overrides pair with Default-mode generation. A registration asking for
            // GenerationMode.Metadata keeps the metadata-only contract (GeneratorTests pins forbid
            // writer/culture/formatting syntax in that output) by dropping its registered root from the fast
            // lists. Unregistered eligible types stay mode-blind, because GeneratorCollectionIdentityTests and
            // FormattingOptionsGenerationTests pin byte-identical generated sources across generation modes for
            // compilations whose own registered roots are ineligible. A source-declared
            // System.Globalization.CultureInfo would shadow the invariant provider generated integral
            // formatting binds to, so in that case the write lists stay empty and the runtime reflection path
            // is in charge.
            bool metadataOnly = models.Any(m => requests.TryGetValue(m, out int mode) && mode != 0);
            bool providerShadowed = module.ContainingAssembly.GetTypeByMetadataName("System.Globalization.CultureInfo") is not null;
            var readModels = ComputeReadSupportedModels(context, coreAssembly, module, models);
            var writeModels = providerShadowed ? new List<INamedTypeSymbol>() : ComputeWriteSupportedModels(context, coreAssembly, module, models);
            if (metadataOnly)
            {
                readModels.RemoveAll(m => requests.ContainsKey(m));
                writeModels.RemoveAll(m => requests.ContainsKey(m));
            }
            var source = Generate(coreAssembly, module, type, models, names, defaults, collections, structuralRequests, handlers, readModels, writeModels);
            context.AddSource(SafeHint(type) + ".XmlSerializer.g.cs", source);
        }
    }

    private static int[]? GenerationModes(AttributeData[] settings, AttributeData[] registrations, SourceProductionContext context)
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
            var argument = attribute.NamedArguments.FirstOrDefault(a => a.Key == "GenerationMode");
            if (argument.Key is null) return 0;
            if (argument.Value.Kind != TypedConstantKind.Error && argument.Value.Value is int mode && mode is 0 or 1) return mode;
            Error(attribute, "GenerationMode must be Default or Metadata. Optimized Serialization and unknown modes are not supported.");
            return 0;
        }
        void Error(AttributeData attribute, string message)
        {
            ReportModeError(attribute, context, message);
            invalid = true;
        }
    }

    private static void ReportModeError(AttributeData attribute, SourceProductionContext context, string message) =>
        context.ReportDiagnostic(Diagnostic.Create(InvalidGenerationMode, attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation(), message));

    private static string? RuntimeSettings(AttributeData[] settings, SourceProductionContext context)
    {
        var assignments = new List<string>();
        bool invalid = false;
        foreach (var attribute in settings)
            foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive", "RespectRequiredConstructorParameters", "RespectNullableAnnotations", "DefaultIgnoreCondition", "DictionaryKeyPolicy", "IndentCharacter", "IndentSize", "NewLine", "XmlEdition" })
            {
                var argument = attribute.NamedArguments.FirstOrDefault(a => a.Key == name);
                if (argument.Key is null && !(name == "XmlEdition" &&
                    attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax editionSyntax &&
                    editionSyntax.ArgumentList?.Arguments.Any(a => a.NameEquals?.Name.Identifier.ValueText == name) == true)) continue;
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
                var location = syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name)?.GetLocation() ?? syntax?.GetLocation();
                context.ReportDiagnostic(Diagnostic.Create(InvalidRuntimeSetting, location, $"'{name}' must be {expected}."));
                invalid = true;
            }
        foreach (var attribute in settings)
            if (attribute.NamedArguments.Any(a => a.Key == "IgnoreNullValues" && a.Value.Value is true) &&
                attribute.NamedArguments.Any(a => a.Key == "DefaultIgnoreCondition" && a.Value.Value is int condition && condition is 2 or 3))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidRuntimeSetting, attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation(),
                    "IgnoreNullValues=true cannot be combined with a non-Never DefaultIgnoreCondition."));
                invalid = true;
            }
        return invalid ? null : string.Join(", ", assignments);
    }

    private static string[]? PropertyNames(INamedTypeSymbol type, List<INamedTypeSymbol> models, AttributeData[] registrations, bool emitsDefaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, SourceProductionContext context)
    {
        var explicitNames = new Dictionary<INamedTypeSymbol, string>(SymbolEqualityComparer.Default);
        bool invalid = false;
        foreach (var registration in registrations)
        {
            var model = (INamedTypeSymbol)registration.ConstructorArguments[0].Value!;
            string name = registration.NamedArguments.FirstOrDefault(a => a.Key == "TypeInfoPropertyName").Value.Value as string ?? model.Name;
            if (explicitNames.TryGetValue(model, out string? previous) && previous != name)
                Error($"Type '{model}' has conflicting generated property names '{previous}' and '{name}'.", registration);
            else explicitNames[model] = name;
        }
        if (emitsDefaults && (type.Name == "CreateGeneratedOptions" || type.GetMembers("CreateGeneratedOptions").Length != 0))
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
            ? new[] { "__xmlInfo" + i } : new[] { "__xmlInfo" + i, "__xmlInfo" + i + "Collections" })
            .Concat(new[] { "GetTypeInfo", "Default", "get_Default", "__xmlInfoDefault" }))
        {
            if (name == type.Name || type.GetMembers(name).Length != 0)
                Error($"Context '{type}' already declares reserved generated member '{name}'.");
            occupied.Add(name);
        }
        var names = new string[models.Count];
        for (int i = 0; i < models.Count; i++)
        {
            string name = explicitNames.TryGetValue(models[i], out string? custom) ? custom : models[i].Name;
            names[i] = name;
            bool identifier = name.Length != 0 && !name.StartsWith("@", StringComparison.Ordinal) && !name.Contains('\\') &&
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
            context.ReportDiagnostic(Diagnostic.Create(InvalidPropertyName,
                registration?.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? type.Locations.FirstOrDefault(), message));
            invalid = true;
        }
    }

    private static void AddModel(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model, List<INamedTypeSymbol> models, Dictionary<INamedTypeSymbol, SortedSet<string>> collections)
    {
        if (models.Any(t => SymbolEqualityComparer.Default.Equals(t, model))) return;
        models.Add(model);
        collections[model] = new(StringComparer.Ordinal);
        if (model.IsGenericType) return;
        foreach (var property in Properties(model).Where(p => GetKind(coreAssembly, p) is not null))
            foreach (var nested in ObjectTypes(coreAssembly, module, property.Type, collections[model])) AddModel(coreAssembly, module, nested, models, collections);
    }

    private static bool Validate(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, INamedTypeSymbol model, SourceProductionContext context, HashSet<INamedTypeSymbol> validated, bool structural = false)
    {
        if (!validated.Add(model) && !structural) return true;
        string? reason = structural ? ValidateStructuralStruct(coreAssembly, module, binding, model) : null;
        var parameterized = structural ? null : ScalarConstructor(coreAssembly, module, model, out reason);
        if (reason is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason));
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
                        GetKind(coreAssembly, property) != "Element" ||
                        property.Type is not INamedTypeSymbol list || !IsFrameworkType(module, list.OriginalDefinition, "System.Collections.Generic.List`1") ||
                        list.TypeArguments.Length != 1 || list.TypeArguments[0].SpecialType != SpecialType.System_Int32))
                    { reason = $"property '{property.Name}' does not support Populate"; break; }
                    if (condition == 1)
                    {
                        if (Find(coreAssembly, property, Required) is not null) { reason = $"property '{property.Name}' has conflicting XmlIgnore and XmlRequired attributes"; break; }
                        continue;
                    }
                    if (GetKind(coreAssembly, property) == "Text" && condition is 2 or 3 or 4 or 5 ||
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
                    if (GetKind(coreAssembly, property) == "Element" && CanEmitOpaqueElement(coreAssembly, module, binding, property.Type)) continue;
                    if (!ValidateType(coreAssembly, module, binding, property.Type, context, validated, out reason)) { reason = $"property '{property.Name}': {reason}"; break; }
                }
            if (reason is null) reason = ValidateFields(coreAssembly, binding, model, parameterized);
            bool useFifthEditionNames = SupportsFifthEditionNames(coreAssembly, binding);
            if (reason is null) reason = ValidateMappings(coreAssembly, model, useFifthEditionNames);
            if (reason is null && GetRootNamespace(coreAssembly, model) == "http://www.w3.org/2000/xmlns/") reason = "root uses a reserved xmlns name or namespace";
            if (reason is null)
            {
                var root = GetRoot(coreAssembly, model);
                // Keep implicit CLR spelling and its old admission; reflection encodes Fifth-only CLR names.
                bool explicitRoot = Find(coreAssembly, model, Root)?.ConstructorArguments.FirstOrDefault().Value is string;
                reason = ValidateXmlName(root, "root", useFifthEditionNames: useFifthEditionNames && explicitRoot);
            }
        }
        if (reason is null) return true;
        context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason));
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
            model.AllInterfaces.Any(i => new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" }.Any(n =>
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
            var definitions = module.ReferencedAssemblySymbols.Where(a =>
                a.Identity.Name == "System.Runtime.CompilerServices.Unsafe" &&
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
                        !(opaque.ContainingType is null && opaque.MetadataName == "Nullable`1" && opaque.ContainingNamespace.ToDisplayString() == "System") &&
                        (!opaque.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
                         opaque.ContainingType is not null || opaque.MetadataName != "ImmutableArray`1" ||
                         opaque.ContainingNamespace.ToDisplayString() != "System.Collections.Immutable") &&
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
        Find(coreAssembly, field, Element)!.NamedArguments.FirstOrDefault(a => a.Key == "Namespace").Value.Value as string ?? "";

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
                attributes[0].NamedArguments.Any(a => a.Key != "Namespace" ||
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
        return symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
            a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value is string &&
            a.ConstructorArguments[1].Value is true);
    }

    private static bool IsObsolete(ISymbol symbol)
    {
        while (symbol is IPropertySymbol { OverriddenProperty: { } property }) symbol = property;
        while (symbol is IMethodSymbol { OverriddenMethod: { } method }) symbol = method;
        return symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
    }

    private static IEnumerable<IFieldSymbol> AllFields(INamedTypeSymbol model)
    {
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic) yield return field;
    }

    private static bool ValidateType(IAssemblySymbol coreAssembly, IModuleSymbol module, (SemanticModel Model, int Position) binding, ITypeSymbol type, SourceProductionContext context, HashSet<INamedTypeSymbol> validated, out string? reason)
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
            return ValidateType(coreAssembly, module, binding, array.ElementType, context, validated, out reason);
        }
        if (TryCollection(module, type, out var item, out var unsupported))
        {
            if (!CanEmitCollection(binding, (INamedTypeSymbol)type, item!))
            { reason = $"collection type '{type}' or its preservation target cannot be emitted with the expected globally bound identity"; return false; }
            if (CanEmitOpaqueElement(coreAssembly, module, binding, item!)) return true;
            return ValidateType(coreAssembly, module, binding, item!, context, validated, out reason);
        }
        if (unsupported) { reason = $"unsupported collection type '{type}'"; return false; }
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } named)
        { reason = $"unsupported type '{type}'"; return false; }
        var scalarConstructor = ScalarConstructor(coreAssembly, module, named, out reason);
        if (reason is not null) return false;
        if (scalarConstructor is not null)
        { reason = "constructor-bound scalar objects are supported only as document roots"; return false; }
        return Validate(coreAssembly, module, binding, named, context, validated);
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
            (setter.IsInitOnly || p.IsRequired && !constructor.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute")))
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
            !constructors[0].GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute") &&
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
        if (properties.Where(p => !seen.Contains(p)).Any(p => p.SetMethod?.DeclaredAccessibility != Accessibility.Public)) return null;
        reason = null;
        return constructors[0];
    }

    private static bool CanEmitConstructor(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, IMethodSymbol constructor)
    {
        var compilation = binding.Model.Compilation;
        if (!CanEmitType(binding, model) || Properties(model).Where(p => GetKind(coreAssembly, p) is not null)
            .Any(p => !CanEmitType(binding, p.ContainingType))) return false;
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
        return info.InstanceConstructors.Count(c => c.DeclaredAccessibility == Accessibility.Public &&
            c.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional) &&
            expected.SequenceEqual(c.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default)) == 1;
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
                string.Join(", ", type.TypeArguments.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))) + ">(" + builder + ")");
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
        if (!settings.Any(attribute => attribute.NamedArguments.Any(argument => argument.Key == "XmlEdition") ||
            attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax syntax &&
            syntax.ArgumentList?.Arguments.Any(argument => argument.NameEquals?.Name.Identifier.ValueText == "XmlEdition") == true))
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
                field.ConstantValue is not int value || value != (name == "Fourth" ? 4 : 5) ||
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
            if (kind == "Text")
            {
                textCount++;
                if (!IsScalar(coreAssembly, p.Type)) return $"property '{p.Name}' maps a non-scalar type as Text";
                continue;
            }
            var name = GetMemberName(coreAssembly, p); var ns = GetNamespace(coreAssembly, p);
            var nameReason = ValidateXmlName(name, "property", p.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if ((kind == "Attribute" && name == "xmlns") || ns == "http://www.w3.org/2000/xmlns/" || (kind == "Attribute" && name == "nil" && ns == "http://www.w3.org/2001/XMLSchema-instance")) return $"property '{p.Name}' uses a reserved XML name or namespace";
            if (kind != "Element" && !IsScalar(coreAssembly, p.Type)) return $"property '{p.Name}' maps a non-scalar type as {kind}";
            if (!expanded.Add((name, ns, kind))) return $"duplicate {kind} mapping '{{{ns}}}{name}'";
        }
        foreach (var field in MappedFields(coreAssembly, model))
        {
            var name = FieldName(coreAssembly, field); var ns = FieldNamespace(coreAssembly, field);
            var nameReason = ValidateXmlName(name, "field", field.Name, useFifthEditionNames);
            if (nameReason is not null) return nameReason;
            if (ns == "http://www.w3.org/2000/xmlns/") return $"field '{field.Name}' uses a reserved XML namespace";
            if (!expanded.Add((name, ns, "Element"))) return $"duplicate Element mapping '{{{ns}}}{name}'";
            if (textCount > 0) return "text and element mappings cannot be combined";
        }
        if (textCount > 1) return "only one text-mapped property is supported";
        if (textCount > 0 && Properties(model).Any(p => GetKind(coreAssembly, p) == "Element")) return "text and element mappings cannot be combined";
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
            AllProperties(model).Any(p => p.IsRequired || p.SetMethod?.IsInitOnly == true ||
                GetCreationHandling(coreAssembly, p) is not null || GetIgnoreCondition(coreAssembly, p) is not (null or 0 or 3)) ||
            AllFields(model).Any(f => f.IsRequired) ||
            new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" }.Any(name => model.AllInterfaces.Any(i =>
                SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name)))))
            return null;
        var zero = model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsErrorObsolete(c));
        if (zero is null || !CanEmitConstructor(coreAssembly, module, binding, model, zero)) return null;
        var properties = Properties(model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        string rootNamespace = GetRootNamespace(coreAssembly, model);
        bool defaultNamespace = rootNamespace.Length != 0;
        bool hasText = properties.Any(p => GetKind(coreAssembly, p) == "Text");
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
            nullOmitted.Any(p => !properties.Contains(p, SymbolEqualityComparer.Default) || GetKind(coreAssembly, p) != "Element" ||
                Find(coreAssembly, p, Required) is not null || (p.Type.SpecialType != SpecialType.System_String && !NullableScalar(p))) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectNullOmissionHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        if (defaultNamespace && (!DirectNamespace(rootNamespace) || hasText ||
            !properties.Any(p => GetKind(coreAssembly, p) == "Element") ||
            properties.Any(p => GetKind(coreAssembly, p) == "Attribute"
                ? GetNamespace(coreAssembly, p).Length != 0 || p.Type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Boolean)
                : !DirectNamespace(GetNamespace(coreAssembly, p)) || NullableScalar(p)) ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectDefaultNamespaceHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;
        var nullableAttributes = properties.Where(p => GetKind(coreAssembly, p) == "Attribute" && NullableScalar(p)).ToArray();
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
            (NullableScalar(p) && GetKind(coreAssembly, p) == "Text") ||
            (GetKind(coreAssembly, p) == "Text" && p.Type.SpecialType != SpecialType.System_String) ||
            (hasText && GetKind(coreAssembly, p) == "Attribute" && p.Type.SpecialType == SpecialType.System_String))) return null;
        if (hasText && (properties.Count(p => GetKind(coreAssembly, p) == "Text") != 1 ||
            properties.Any(p => GetKind(coreAssembly, p) == "Element") ||
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectTextHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true }))
            return null;

        // Nullable elements use the same constructor but need explicit admission by the actual Core.
        if (properties.Any(p => NullableScalar(p) && GetKind(coreAssembly, p) == "Element") &&
            coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers("SupportsDirectNullableElementHandlers").OfType<IFieldSymbol>().SingleOrDefault() is not
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true })
            return null;

        // The original handler constructor also exists on older Core binaries, but their
        // metadata guard allows elements only. Don't emit the widened contract against them.
        if (properties.Any(p => GetKind(coreAssembly, p) == "Attribute") &&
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
        bool needsAttribute = defaultNamespace || properties.Any(p => p.Type.SpecialType == SpecialType.System_String || NullableScalar(p) || GetKind(coreAssembly, p) == "Attribute");
        foreach (string name in needsAttribute ? new[] { "StartElement", "Text", "EndElement", "Attribute" } : new[] { "StartElement", "Text", "EndElement" })
        {
            var call = SyntaxFactory.ParseExpression("default(" + writerName + ")!." + name +
                (name == "EndElement" ? "()" : name == "Attribute" ? "(\"\", \"\")" : "(\"\")"));
            if (Bound(call) is not { } method || !Ordinary(method) || method.MethodKind != MethodKind.Ordinary || method.IsStatic || !method.ReturnsVoid ||
                !SymbolEqualityComparer.Default.Equals(method.ContainingType, writer) ||
                !method.Parameters.Select(p => p.Type).SequenceEqual(name == "EndElement" ? Array.Empty<ITypeSymbol>() :
                    name == "Attribute" ? new ITypeSymbol[] { text, text } : new ITypeSymbol[] { text }, SymbolEqualityComparer.Default))
                return null;
        }
        var b = new StringBuilder("static (" + writerName + " writer, " + full + " value) => { writer.StartElement(");
        b.Append(Literal(GetRoot(coreAssembly, model))).Append(");");
        bool rootNamespaceWritten = false;
        // Ordinary binding evaluates all attributes before content, preserving the metadata order within each group.
        foreach (var property in properties.OrderBy(p => GetKind(coreAssembly, p) != "Attribute")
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
            if (defaultNamespace && !rootNamespaceWritten && GetKind(coreAssembly, property) != "Attribute")
            {
                b.Append("writer.Attribute(\"xmlns\", ").Append(Literal(rootNamespace)).Append("); ");
                rootNamespaceWritten = true;
            }
            // Match ordinary serialization: evaluate the getter once, before emitting its member.
            b.Append("{ var member = value.").Append(Escape(property.Name)).Append("; ");
            string name = Literal(GetMemberName(coreAssembly, property));
            if (GetKind(coreAssembly, property) == "Attribute")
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
            if (GetKind(coreAssembly, property) == "Text")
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
            string declaration = defaultNamespace && memberNamespace != rootNamespace
                ? "writer.Attribute(\"xmlns\", " + Literal(memberNamespace) + "); " : "";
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
                    b.Append("if (member is not null) { ").Append(declaration).Append("if (member.Length > 0) writer.Text(member); } else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); ").Append(declaration).Append("}");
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
    private static List<INamedTypeSymbol> ComputeReadSupportedModels(SourceProductionContext context, IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models)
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
        new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" }.Any(name => model.AllInterfaces.Any(i =>
            SymbolEqualityComparer.Default.Equals(i, coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name))));

    private static IPropertySymbol? GetTextMember(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).FirstOrDefault(p => GetKind(coreAssembly, p) == "Text");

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
        if (GetRootNamespace(coreAssembly, model).Length != 0) return "model has a root namespace";
        if (ScalarConstructor(coreAssembly, module, model, out _) is not null) return "model has a scalar constructor";
        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null)) return "model has an XmlConstructor";
        if (model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c)) is null)
            return "no public parameterless constructor";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (Properties(model).Any(p => GetKind(coreAssembly, p) == "Element"))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.IsRequired) return $"property '{textMember.Name}' is required";
            if (textMember.SetMethod is null) return $"property '{textMember.Name}' has no setter";
            if (textMember.SetMethod!.DeclaredAccessibility != Accessibility.Public) return $"property '{textMember.Name}' has a non-public setter";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (textMember.SetMethod?.IsInitOnly == true) return $"property '{textMember.Name}' is init-only";
            if (GetCreationHandling(coreAssembly, textMember) is not null) return $"property '{textMember.Name}' has creation handling";
            if (GetIgnoreCondition(coreAssembly, textMember) is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            if (!(tt is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in Properties(model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue; // ignored member: not part of the serialized shape
            if (kind == "Text") continue; // text member validated above
            if (kind != "Element" && kind != "Attribute") return $"property '{p.Name}' is not an element or attribute member";
            if (kind == "Attribute" && GetNamespace(coreAssembly, p).Length != 0) return $"property '{p.Name}' has a namespace";
            if (p.IsRequired) return $"property '{p.Name}' is required";
            if (p.SetMethod is null) return $"property '{p.Name}' has no setter";
            if (p.SetMethod!.DeclaredAccessibility != Accessibility.Public) return $"property '{p.Name}' has a non-public setter";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (p.SetMethod?.IsInitOnly == true) return $"property '{p.Name}' is init-only";
            if (GetCreationHandling(coreAssembly, p) is not null) return $"property '{p.Name}' has creation handling";
            if (GetIgnoreCondition(coreAssembly, p) is not (null or 0)) return $"property '{p.Name}' has an ignore condition";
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
            if (named.TypeKind == TypeKind.Class && models.Any(m => SymbolEqualityComparer.Default.Equals(m, named)))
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
            if (named.TypeKind == TypeKind.Class && models.Any(m => SymbolEqualityComparer.Default.Equals(m, named)))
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
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol itemType)
    {
        if (UnwrapNullable(coreAssembly, itemType) != itemType) return "collection item type is nullable; use a non-nullable element type";
        if (itemType is INamedTypeSymbol named)
        {
            if (IsWriteSupportedScalar(named)) return null;
            if (named.TypeKind == TypeKind.Class && models.Any(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, named);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "collection item type '" + itemType.ToDisplayString() + "' is not a supported scalar or registered model";
    }

    /// <summary>XML-escape the characters that are significant inside an attribute value (a namespace URI).</summary>
    private static string EscapeXmlAttribute(string s) =>
        s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>C# string literal for a self-closing xsi:nil element, matching the reflection writer's byte-for-byte output.
    /// When the element belongs to a namespace the default-namespace declaration is appended after the xsi declaration,
    /// in the same order the reflection writer emits it.</summary>
    private static string NilElementLiteral(string name, string? ns = null) =>
        Literal("<" + name + " xsi:nil=" + (char)34 + "true" + (char)34 + " xmlns:xsi=" + (char)34 + "http://www.w3.org/2001/XMLSchema-instance" + (char)34 +
            (ns is null ? "" : " xmlns=\"" + EscapeXmlAttribute(ns) + "\"") + " />");

    /// <summary>Emit a self-closing xsi:nil element for a null member, declaring the element's namespace only when it
    /// differs from the parent's, matching the reflection writer.</summary>
    private static void EmitNilElement(StringBuilder b, string xmlName, string? childNs, INamedTypeSymbol model, HashSet<INamedTypeSymbol> nsModels)
    {
        if (nsModels.Contains(model) && childNs is not null)
        {
            b.Append("    if (").Append(NamespaceCondition(childNs)).Append(") sb.Append(").Append(NilElementLiteral(xmlName, childNs)).Append("); else sb.Append(").Append(NilElementLiteral(xmlName)).Append(");");
        }
        else
        {
            b.Append("    sb.Append(").Append(NilElementLiteral(xmlName)).Append(");");
        }
    }

    // The fast write path emits invariant literal expressions only: generated code must not reference
    // System.Xml.XmlConvert or the library's internal runtime scalars. DateTime/DateTimeOffset/TimeSpan/
    // Guid and float/double/Half fall back to the reflection writer, which routes them through Scalar.Format.
    // Int64/Decimal also stay on the validated handler/reflection path: their wide-format bindings are
    // source-shape-pinned (GeneratorTests) and the fast path must not add unvalidated formatting syntax.
    private static bool IsWriteSupportedScalar(INamedTypeSymbol named) =>
        named.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or
        SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or
        SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
        SpecialType.System_UInt64 or SpecialType.System_Double;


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
            if (Properties(m).Any(p => GetKind(coreAssembly, p) == "Element" && GetNamespace(coreAssembly, p).Length != 0))
                set.Add(m);
        foreach (var m in models)
        {
            foreach (var p in Properties(m))
            {
                if (GetKind(coreAssembly, p) != "Element" || GetNamespace(coreAssembly, p).Length == 0) continue;
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (t is IArrayTypeSymbol array) t = array.ElementType;
                else if (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)) t = listed.TypeArguments[0];
                if (t is INamedTypeSymbol named && models.Any(x => SymbolEqualityComparer.Default.Equals(x, named)))
                    set.Add(named);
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
    private static void EmitOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool recordEmptyClose = false)
    {
        var xmlName = GetMemberName(coreAssembly, p);
        if (nsModels.Contains(model))
        {
            b.Append("sb.Append(").Append(Literal("<" + xmlName)).Append(");");
            b.AppendLine();
            var ns = PropertyNamespace(coreAssembly, p);
            b.Append("if (").Append(NamespaceCondition(ns)).Append(") sb.Append(").Append(NamespaceDeclLiteral(ns)).Append(");");
            b.AppendLine();
            if (recordEmptyClose)
            {
                b.Append("int __teC = sb.Length;");
                b.AppendLine();
            }
            b.Append("sb.Append(").Append(Literal(">")).Append(");");
            b.AppendLine();
        }
        else if (recordEmptyClose)
        {
            b.Append("sb.Append(").Append(Literal("<" + xmlName)).Append(");");
            b.AppendLine();
            b.Append("int __teC = sb.Length;");
            b.AppendLine();
            b.Append("sb.Append(").Append(Literal(">")).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Append(").Append(Literal("<" + xmlName + ">")).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitPendingClass(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels)
    {
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        b.Append("private sealed class ").Append(pending).Append(" {");
        b.AppendLine();
        var attrProps = Properties(model).Where(p => GetKind(coreAssembly, p) == "Attribute").ToArray();
        for (int i = 0; i < attrProps.Length; i++)
        {
            b.Append("    public string? A").Append(i).Append(";");
            b.AppendLine();
        }
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            b.Append("    public string B0 = null!;");
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => GetKind(coreAssembly, p) == "Element")
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            for (int i = 0; i < props.Length; i++)
            {
                b.Append("    public ").Append(PendingType(coreAssembly, module, props[i].Type, readModels)).Append(" B").Append(i).Append(" = ").Append(props[i].Type.IsReferenceType ? "null!" : "default").Append(";");
                b.AppendLine();
                b.Append("    public bool B").Append(i).Append("Seen;");
                b.AppendLine();
            }
            if (props.Length > 0)
            {
                // Records wire encounter order so Materialize assigns members in streaming order,
                // matching the reflection contract pinned by P4GeneratedReadOrderingTests. Plain
                // array bookkeeping: no mutator edges and no BCL surface for trimmed reference sets.
                b.Append("    public readonly int[] Ord = new int[").Append(props.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("];");
                b.AppendLine();
                b.Append("    public int OrdN;");
                b.AppendLine();
            }
        }
        b.Append("}");
        b.AppendLine();
    }

    private static string PendingType(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type, List<INamedTypeSymbol> readModels)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t is INamedTypeSymbol named)
        {
            if (IsReadSupportedScalar(coreAssembly, named)) return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (named.TypeKind == TypeKind.Class && readModels.Contains(named)) return "Pending" + FastMethodName(named);
        }
        if (t is IArrayTypeSymbol array)
            return "System.Collections.Generic.List<" + PendingType(coreAssembly, module, array.ElementType, readModels) + ">";
        if (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed))
            return "System.Collections.Generic.List<" + PendingType(coreAssembly, module, listed.TypeArguments[0], readModels) + ">";
        return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static void EmitReadMethod(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> nsModels)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        b.Append("private static ").Append(pending).Append("? Read").Append(simple).Append("(System.Text.Xml.Internal.FastXmlReader r) {");
        b.AppendLine();
        // Staged values are held in a pending object; the model (and any nested objects or collection items) is
        // not constructed until the read is known to reach its closing tag, so nothing is materialized on fallback.
        var attrProps = Properties(model).Where(p => GetKind(coreAssembly, p) == "Attribute").ToArray();
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            // A text-only model has no element loop, so it cannot fall back; still stage into the pending object.
            b.Append("var p = new ").Append(pending).Append("();");
            b.AppendLine();
            for (int i = 0; i < attrProps.Length; i++)
                b.Append("p.A").Append(i).Append(" = r.ReadAttribute(").Append(Literal(GetMemberName(coreAssembly, attrProps[i]))).Append(");").AppendLine();
            b.Append("p.B0 = r.ReadText();");
            b.AppendLine();
            b.Append("if (r.StructuralError) return null;");
            b.AppendLine();
            // Required attributes must be declared (#360); the raw A fields are null only when absent.
            for (int j = 0; j < attrProps.Length; j++)
                if (Find(coreAssembly, attrProps[j], Required) is not null)
                    b.Append("if (p.A").Append(j).Append(" is null) return null;").AppendLine();
            b.Append("return p;");
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => GetKind(coreAssembly, p) == "Element")
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            b.Append("var p = new ").Append(pending).Append("();");
            b.AppendLine();
            for (int i = 0; i < attrProps.Length; i++)
                b.Append("p.A").Append(i).Append(" = r.ReadAttribute(").Append(Literal(GetMemberName(coreAssembly, attrProps[i]))).Append(");").AppendLine();
            b.Append("while (true) {");
            b.AppendLine();
            b.Append("    if (!r.NextTag(out var __tag)) {");
            b.AppendLine();
            b.Append("        if (__tag.Length == 0 || r.StructuralError) return null;");
            b.AppendLine();
            // Required presence at completion (#360): elements carry a seen flag, raw attribute fields are
            // null only when absent; a violation declines so reflection reports the missing member.
            for (int j = 0; j < attrProps.Length; j++)
                if (Find(coreAssembly, attrProps[j], Required) is not null)
                    b.Append("        if (p.A").Append(j).Append(" is null) return null;").AppendLine();
            for (int i = 0; i < props.Length; i++)
                if (Find(coreAssembly, props[i], Required) is not null)
                    b.Append("        if (!p.B").Append(i).Append("Seen) return null;").AppendLine();
            b.Append("        return p;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
            for (int i = 0; i < props.Length; i++)
                EmitReadProperty(b, coreAssembly, module, props[i], readModels, nsModels, model, "p.B" + i, i);
            b.Append("    return null;");
            b.AppendLine();
            b.Append("}");
            b.AppendLine();
        }
        b.Append("}");
        b.AppendLine();
    }

    private static void EmitMaterialize(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> readModels)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        var pending = "Pending" + simple;
        b.Append("private static ").Append(full).Append(" Materialize").Append(simple).Append("(").Append(pending).Append(" p) {");
        b.AppendLine();
        b.Append("    var m = new ").Append(full).Append("();");
        b.AppendLine();
        var attrProps = Properties(model).Where(p => GetKind(coreAssembly, p) == "Attribute").ToArray();
        for (int i = 0; i < attrProps.Length; i++)
        {
            var p = attrProps[i];
            b.Append("    if (p.A").Append(i).Append(" is not null) m.").Append(Escape(p.Name)).Append(" = ").Append(EmitScalarParse(coreAssembly, p.Type, "p.A" + i)).Append(";");
            b.AppendLine();
        }
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            var prop = Escape(textMember.Name);
            if (IsNullableValueType(textMember.Type))
            {
                b.Append("    m.").Append(prop).Append(" = p.B0.Length == 0 ? null : ").Append(EmitScalarParse(coreAssembly, textMember.Type, "p.B0")).Append(";");
                b.AppendLine();
            }
            else
            {
                b.Append("    m.").Append(prop).Append(" = ").Append(EmitScalarParse(coreAssembly, textMember.Type, "p.B0")).Append(";");
                b.AppendLine();
            }
            b.Append("    return m;");
            b.AppendLine();
        }
        else
        {
            var props = Properties(model)
                .Where(p => GetKind(coreAssembly, p) == "Element")
                .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
                .ToArray();
            if (props.Length > 0)
            {
                // Replay setters in wire encounter order recorded during the staged read.
                b.Append("    for (int __k = 0; __k < p.OrdN; __k++)");
                b.AppendLine();
                b.Append("    {");
                b.AppendLine();
                b.Append("        int __slot = p.Ord[__k];");
                b.AppendLine();
                b.Append("        switch (__slot)");
                b.AppendLine();
                b.Append("        {");
                b.AppendLine();
                for (int i = 0; i < props.Length; i++)
                {
                    b.Append("            case ").Append(i).Append(": ");
                    EmitMaterializeProperty(b, coreAssembly, module, props[i], readModels, i);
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
        b.Append("}");
        b.AppendLine();
    }

    private static void EmitMaterializeProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, int i)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t is INamedTypeSymbol named && IsReadSupportedScalar(coreAssembly, named))
        {
            // A nullable value type stages as T?; the model property may be marked non-nullable (e.g. [DisallowNull]),
            // so the assignment needs the null-forgiving operator to keep the generated code warning-free.
            var force = IsNullableValueType(p.Type) ? "!" : "";
            b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(force).Append(";");
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readModels.Contains(nested))
        {
            b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = p.B").Append(i).Append(" is null ? null! : Materialize").Append(FastMethodName(nested)).Append("(p.B").Append(i).Append(");");
            b.AppendLine();
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            EmitMaterializeCollection(b, coreAssembly, module, p, readModels, i);
        }
    }

    private static void EmitMaterializeCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, int i)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var isList = t is INamedTypeSymbol listed && listed.IsGenericType;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var isNested = itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && readModels.Contains(nn);
        if (isNested)
        {
            b.Append("    if (p.B").Append(i).Append("Seen) {");
            b.AppendLine();
            b.Append("        if (p.B").Append(i).Append(" is not null) {");
            b.AppendLine();
            b.Append("            var __items = new System.Collections.Generic.List<").Append(itemType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(">();");
            b.AppendLine();
            b.Append("            foreach (var __it in p.B").Append(i).Append(") __items.Add(Materialize").Append(FastMethodName((INamedTypeSymbol)itemNamed)).Append("(__it));");
            b.AppendLine();
            b.Append("            m.").Append(prop).Append(" = ").Append(isList ? "__items" : "__items.ToArray()").Append(";");
            b.AppendLine();
            b.Append("        } else m.").Append(prop).Append(" = null!;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
        }
        else
        {
            b.Append("    if (p.B").Append(i).Append("Seen) m.").Append(prop).Append(" = ").Append(isList ? "p.B" + i : "p.B" + i + " is null ? null! : p.B" + i + ".ToArray()").Append(";");
            b.AppendLine();
        }
    }

    private static void EmitReadProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string bufferVar, int slot)
    {
        var prop = Escape(p.Name);
        var xmlName = GetMemberName(coreAssembly, p);
        var ns = PropertyNamespace(coreAssembly, p);
        // Issue #357: every element branch matches on the expanded name, not just models already in nsModels.
        // Mapped members compare their namespace URI; unmapped ones require no namespace (the reader resolves
        // "no namespace" to null). Without this, a wrong default namespace on a nested element was accepted by
        // the fast path where reflection treats the element as unknown and skips it.
        var nsCheck = " && r.NamespaceUri == " + (ns is null ? "null" : Literal(ns));
        // A null member is written as a self-closing xsi:nil element; match it so the fast path reads null
        // scalars, nested objects, and collections at every depth (issue #294). The branch is emitted only for
        // members whose setter accepts null (matching the metadata's IsSetNullable); other members fall back to the
        // reflection reader, which decides whether a nil element is an error per the nullability annotations. The
        // null-forgiving assignment mirrors the generated setter and avoids a CS8625 warning. Non-self-closing nil
        // elements are also left to the reflection reader, which validates that their content is whitespace-only.
        if (MemberNullable(p, p.Type, output: false))
        {
            b.Append("    if (System.Text.Xml.Internal.FastXmlReader.IsName(__tag, ").Append(Literal(xmlName))
                .Append(")")
                .Append(nsCheck)
                .Append(" && r.IsNilElement() && r.IsSelfClosing) {");
            b.AppendLine();
            // A second occurrence of a single-assignment member is the duplicate reflection rejects (#360); decline.
            b.Append("        if (").Append(bufferVar).Append("Seen) return null;");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append(" = null!;");
            b.AppendLine();
            // Nil encounters stamp the pending order too, so Materialize replays the null assignment in wire
            // order and each setter runs exactly once (FastPathNilTests pins this contract).
            b.Append("        if (!").Append(bufferVar).Append("Seen) { p.Ord[p.OrdN] = ")
                .Append(slot.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("; p.OrdN++; }");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("        continue;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
        }
        // #392 (oracle runs 1-3): a self-closing string element reads as empty text, matching reflection's
        // <S/> -> "" rule; nil attributes still take the branch above and every other shape declines below to
        // the reflection reader.
        if (UnwrapNullable(coreAssembly, p.Type) is INamedTypeSymbol ms && ms.SpecialType == SpecialType.System_String)
        {
            b.Append("    if (System.Text.Xml.Internal.FastXmlReader.IsName(__tag, ").Append(Literal(xmlName))
                .Append(")")
                .Append(nsCheck)
                .Append(" && !r.HasAttributes && !r.HasNamespacePrefix && r.IsSelfClosing) {");
            b.AppendLine();
            // Duplicate detection mirrors the #360 seen-flag rule used by the value and nil branches.
            b.Append("        if (").Append(bufferVar).Append("Seen) return null;");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append(" = string.Empty;");
            b.AppendLine();
            // Stamp first-fill order so Materialize replays setters in wire encounter order.
            b.Append("        if (!").Append(bufferVar).Append("Seen) { p.Ord[p.OrdN] = ")
                .Append(slot.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("; p.OrdN++; }");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("        continue;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
        }
        // #279 coverage rank (oracle runs 4-6): a self-closing empty element reads like its paired-empty
        // counterpart — nested objects materialize default instances and collection wrappers yield empty
        // lists, exactly as reflection does. Attributed or prefixed shapes still decline to reflection,
        // nil sentinels keep their branch above, and duplicates decline through the seen flag, which is
        // strictly correct because reflection throws "Duplicate member" for both repeated spellings.
        var covT = UnwrapNullable(coreAssembly, p.Type);
        var covObj = covT as INamedTypeSymbol;
        // Text-member models are excluded on purpose: their paired-empty path captures empty text through the
        // reader loop, which an empty pending cannot reproduce (probe run-9 showed null vs ""), so self-closing
        // shapes of text-child members stay declined for reflection.
        bool covNested = covObj is not null && covObj.TypeKind == TypeKind.Class && readModels.Contains(covObj)
            && GetTextMember(coreAssembly, covObj) is null && !HasRequiredMember(coreAssembly, covObj);
        bool covColl = !covNested && (covT is IArrayTypeSymbol || (covT is INamedTypeSymbol covListed && IsSupportedCollectionType(module, covListed)));
        if (covNested || covColl)
        {
            b.Append("    if (System.Text.Xml.Internal.FastXmlReader.IsName(__tag, ").Append(Literal(xmlName))
                .Append(")")
                .Append(nsCheck)
                // Issue #402: this branch materializes an EMPTY pending - it never reads the tag's attributes - so
                // attributed self-closing shapes stay declined (the open-form branch below handles them via Read{M}).
                .Append(" && !r.HasAttributes && !r.HasNamespacePrefix && r.IsSelfClosing) {");
            b.AppendLine();
            b.Append("        if (").Append(bufferVar).Append("Seen) return null;");
            b.AppendLine();
            if (covNested)
            {
                b.Append("        ").Append(bufferVar).Append(" = new Pending").Append(FastMethodName(covObj!)).Append("();");
                b.AppendLine();
            }
            else
            {
                b.Append("        var __list = new System.Collections.Generic.List<").Append(CollectionItemDisplay(coreAssembly, module, covT, readModels)).Append(">();");
                b.AppendLine();
                b.Append("        ").Append(bufferVar).Append(" = __list;");
                b.AppendLine();
            }
            // Stamp first-fill order so Materialize replays setters in wire encounter order (main-branch rule).
            b.Append("        if (!").Append(bufferVar).Append("Seen) { p.Ord[p.OrdN] = ")
                .Append(slot.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("; p.OrdN++; }");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append("Seen = true;");
            b.AppendLine();
            b.Append("        continue;");
            b.AppendLine();
            b.Append("    }");
            b.AppendLine();
        }
        // Issue #402: attribute-carrying tags are accepted when the member's model declares attribute properties
        // (root-gate rule); duplicates still decline through ValidateAttributeRegion's StructuralError latch.
        var branchT = UnwrapNullable(coreAssembly, p.Type);
        bool branchModelAttrs = branchT is INamedTypeSymbol bnAttr && bnAttr.TypeKind == TypeKind.Class
            && readModels.Contains(bnAttr) && HasAttributeProperties(coreAssembly, bnAttr);
        b.Append("    if (System.Text.Xml.Internal.FastXmlReader.IsName(__tag, ").Append(Literal(xmlName))
            .Append(")")
            .Append(nsCheck)
            .Append(branchModelAttrs ? " && !r.HasNamespacePrefix && !r.IsSelfClosing) {" : " && !r.HasAttributes && !r.HasNamespacePrefix && !r.IsSelfClosing) {");
        b.AppendLine();        // Issue #294/#402: without the blanket attribute gate a full-form nil tag would reach this branch and
        // materialize a default instance; any nil element stays with reflection, which validates its content.
        if (branchModelAttrs)
        {
            b.Append("        if (r.IsNilElement()) return null;");
            b.AppendLine();
        }
        // Duplicate detection (#360): the seen flag also covers nil-branch occurrences, so a member reached
        // twice — value/value, value/nil or nil/value — declines here before any parse can throw.
        b.Append("        if (").Append(bufferVar).Append("Seen) return null;");
        b.AppendLine();
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            b.Append("        ").Append(bufferVar).Append(" = ").Append(EmitScalarParse(coreAssembly, p.Type)).Append(";");
            b.AppendLine();
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && readModels.Contains(nested))
        {
            b.Append("        var __v = Read").Append(FastMethodName(nested)).Append("(r);");
            b.AppendLine();
            b.Append("        if (__v is null) return null;");
            b.AppendLine();
            b.Append("        ").Append(bufferVar).Append(" = __v;");
            b.AppendLine();
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            EmitReadCollection(b, coreAssembly, module, p, readModels, nsModels, model, bufferVar);
        }
        // Stamp first-fill order so Materialize replays setters in wire encounter order.
        b.Append("        if (!").Append(bufferVar).Append("Seen) { p.Ord[p.OrdN] = ")
            .Append(slot.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("; p.OrdN++; }");
        b.AppendLine();
        b.Append("        ").Append(bufferVar).Append("Seen = true;");
        b.AppendLine();
        b.Append("        continue;");
        b.AppendLine();
        b.Append("    }");
        b.AppendLine();
    }

    // #360's required-presence rule lives at Read… completion, so an empty pending must not bypass it:
    // models with any [XmlRequired] member decline self-closing acceptance and let reflection report the
    // absence instead (probe run-11 caught FAST silently accepting <R /> / <Item /> where REF throws).
    private static bool HasRequiredMember(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).Any(pr => Find(coreAssembly, pr, Required) is not null);

    // The pending-or-scalar element type of a collection's backing list; shared by the item loop and the
    // self-closing wrapper acceptance so both spellings build the same List<T>.
    private static string CollectionItemDisplay(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol t, List<INamedTypeSymbol> readModels)
    {
        var itemType = t is IArrayTypeSymbol array ? (ITypeSymbol)array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        return itemNamed is INamedTypeSymbol nm && nm.TypeKind == TypeKind.Class && readModels.Contains(nm)
            ? "Pending" + FastMethodName((INamedTypeSymbol)itemNamed)
            : itemType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static void EmitReadCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> readModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string bufferVar)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var itemDisplay = CollectionItemDisplay(coreAssembly, module, t, readModels);
        b.Append("var __list = new System.Collections.Generic.List<").Append(itemDisplay).Append(">();");
        b.AppendLine();
        b.Append("while (r.NextTag(out var __it)) {");
        b.AppendLine();
        // Issue #357: collection items carry no namespace mapping of their own, so every fast-path model requires
        // them namespace-free (unconditional, matching the element-branch expanded-name rule).
        var itemNsCheck = " || r.NamespaceUri != null";
        if (itemNamed is INamedTypeSymbol si && si.SpecialType == SpecialType.System_String)
        {
            // #392: a self-closing string item reads as empty text, matching reflection; nil and prefixed shapes still decline.
            b.Append("    if (!System.Text.Xml.Internal.FastXmlReader.IsName(__it, \"Item\") || r.HasAttributes || r.HasNamespacePrefix" + itemNsCheck + ") return null;");
            b.AppendLine();
            b.Append("    if (r.IsSelfClosing) { __list.Add(string.Empty); continue; }");
        }
        else if (itemNamed is INamedTypeSymbol nmItem && nmItem.TypeKind == TypeKind.Class && readModels.Contains(nmItem)
            && GetTextMember(coreAssembly, nmItem) is null && !HasRequiredMember(coreAssembly, nmItem))
        {
            // #279 coverage rank (oracle runs 5-6): a self-closing model item materializes a default entry,
            // matching reflection's <Item /> -> defaults rule. Issue #402: an attributed item model accepts its
            // tag's attributes (root-gate rule); prefixed shapes and unattributed models still decline.
            b.Append("    if (!System.Text.Xml.Internal.FastXmlReader.IsName(__it, \"Item\")" + (HasAttributeProperties(coreAssembly, nmItem) ? "" : " || r.HasAttributes") + " || r.HasNamespacePrefix" + itemNsCheck + ") return null;");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nmItem))
            {
                // Issue #402/#294: nil items stay with reflection. An attributed SELF-CLOSING item also declines:
                // the default-entry add below would ignore its attributes (the open-form path reads them via Read{M}).
                b.Append("    if (r.IsNilElement() || (r.IsSelfClosing && r.HasAttributes)) return null;");
                b.AppendLine();
            }
            b.Append("    if (r.IsSelfClosing) { __list.Add(new Pending").Append(FastMethodName(nmItem)).Append("()); continue; }");
        }
        else
        {
            // Issue #402: attributed class items (e.g. required-attribute models) accept their tag's attributes;
            // scalars, strings and unattributed models keep declining. Self-closing stays declined here because
            // the empty pending would bypass this model family's completion checks (#398 deferral).
            bool elseModelAttrs = itemNamed is INamedTypeSymbol enAttr && enAttr.TypeKind == TypeKind.Class
                && readModels.Contains(enAttr) && HasAttributeProperties(coreAssembly, enAttr);
            b.Append("    if (!System.Text.Xml.Internal.FastXmlReader.IsName(__it, \"Item\")" + (elseModelAttrs ? "" : " || r.HasAttributes") + " || r.HasNamespacePrefix || r.IsSelfClosing" + itemNsCheck + ") return null;");
            if (elseModelAttrs)
            {
                // Issue #402/#294: same nil escape as the attributed model-item branch above.
                b.Append("    if (r.IsNilElement()) return null;");
                b.AppendLine();
            }
        }
        b.AppendLine();
        if (itemNamed is INamedTypeSymbol n && IsReadSupportedScalar(coreAssembly, n))
        {
            b.Append("    __list.Add(").Append(EmitScalarParse(coreAssembly, itemType)).Append(");");
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && readModels.Contains(nn))
        {
            b.Append("    var __iv = Read").Append(FastMethodName(nn)).Append("(r);");
            b.AppendLine();
            b.Append("    if (__iv is null) return null;");
            b.AppendLine();
            b.Append("    __list.Add(__iv);");
            b.AppendLine();
        }
        b.Append("}");
        b.AppendLine();
        b.Append("if (r.StructuralError) return null;");
        b.AppendLine();
        b.Append(bufferVar).Append(" = __list;");
        b.AppendLine();
    }

    // Generate can emit the TrySerialize override; reports a warning for each unsupported model.
    // See issue #279.
    private static List<INamedTypeSymbol> ComputeWriteSupportedModels(SourceProductionContext context, IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models)
    {
        var supported = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var inProgress = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var model in models)
        {
            var reason = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, model);
            if (reason is null)
                supported.Add(model);
        }
        return models.Where(m => supported.Contains(m)).ToList();
    }

    private static string? IsWriteSupportedModel(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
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
        if (GetRootNamespace(coreAssembly, model).Length != 0) return "model has a root namespace";
        if (ScalarConstructor(coreAssembly, module, model, out _) is not null) return "model has a scalar constructor";
        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null)) return "model has an XmlConstructor";
        if (model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c)) is null)
            return "no public parameterless constructor";
        if (HasXmlOnCallback(coreAssembly, model)) return "model implements an IXmlOn lifecycle callback";
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
        {
            if (Properties(model).Any(p => GetKind(coreAssembly, p) == "Element"))
                return "a model with a text member cannot also have element members";
            if (GetNamespace(coreAssembly, textMember).Length != 0) return $"property '{textMember.Name}' has a namespace";
            if (textMember.IsRequired) return $"property '{textMember.Name}' is required";
            if (textMember.GetMethod is null) return $"property '{textMember.Name}' has no getter";
            if (IsObsolete(textMember) || (textMember.GetMethod is not null && IsObsolete(textMember.GetMethod)) || (textMember.SetMethod is not null && IsObsolete(textMember.SetMethod))) return $"property '{textMember.Name}' has an obsolete member";
            if (GetIgnoreCondition(coreAssembly, textMember) is not (null or 0)) return $"property '{textMember.Name}' has an ignore condition";
            var tt = UnwrapNullable(coreAssembly, textMember.Type);
            if (!(tt is INamedTypeSymbol namedScalar && IsWriteSupportedScalar(namedScalar)))
                return $"property '{textMember.Name}' type is unsupported: text members must be scalars";
        }
        foreach (var p in Properties(model))
        {
            var kind = GetKind(coreAssembly, p);
            if (kind is null) continue; // ignored member: not part of the serialized shape
            if (kind == "Text") continue; // text member validated above
            if (kind != "Element" && kind != "Attribute") return $"property '{p.Name}' is not an element or attribute member";
            if (kind == "Attribute" && GetNamespace(coreAssembly, p).Length != 0) return $"property '{p.Name}' has a namespace";
            if (p.GetMethod is null) return $"property '{p.Name}' has no getter";
            if (IsObsolete(p) || (p.GetMethod is not null && IsObsolete(p.GetMethod)) || (p.SetMethod is not null && IsObsolete(p.SetMethod))) return $"property '{p.Name}' has an obsolete member";
            if (GetIgnoreCondition(coreAssembly, p) is not (null or 0)) return $"property '{p.Name}' has an ignore condition";
            if (kind is "Attribute")
            {
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (!(t is INamedTypeSymbol namedScalar && IsWriteSupportedScalar(namedScalar)))
                    return $"property '{p.Name}' type is unsupported: attribute members must be scalars";
                continue;
            }
            if (IsWriteSupportedType(coreAssembly, module, models, supported, inProgress, p.Type) is not null) return $"property '{p.Name}' type is unsupported";
        }
        return null;
    }

    private static string? IsWriteSupportedType(IAssemblySymbol coreAssembly, IModuleSymbol module, List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> supported, HashSet<INamedTypeSymbol> inProgress, ITypeSymbol type)
    {
        type = UnwrapNullable(coreAssembly, type);
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank == 1 && array.ElementType.SpecialType == SpecialType.System_Byte)
                return "byte[] is serialized as base64 by the reflection path; not supported by the fast path";
            return IsWriteSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, array.ElementType);
        }
        if (type is INamedTypeSymbol named)
        {
            if (IsWriteSupportedScalar(named)) return null;
            if (IsSupportedCollectionType(module, named))
                return IsWriteSupportedCollectionItem(coreAssembly, module, models, supported, inProgress, named.TypeArguments[0]);
            if (named.TypeKind == TypeKind.Class && models.Any(m => SymbolEqualityComparer.Default.Equals(m, named)))
            {
                if (inProgress.Contains(named)) return "reference cycle";
                if (supported.Contains(named)) return null;
                inProgress.Add(named);
                var r = IsWriteSupportedModel(coreAssembly, module, models, supported, inProgress, named);
                inProgress.Remove(named);
                if (r is null) supported.Add(named);
                return r;
            }
        }
        return "type '" + type.ToDisplayString() + "' is not a supported scalar, collection, or registered model";
    }

    private static void EmitRootOpenTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m)
    {
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Append(").Append(Literal("<" + GetRoot(coreAssembly, m))).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(sb, __v);");
            b.AppendLine();
            b.Append("sb.Append(").Append(Literal(">")).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Append(").Append(Literal("<" + GetRoot(coreAssembly, m) + ">")).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitRootCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m)
    {
        b.Append("sb.Append(").Append(Literal("</" + GetRoot(coreAssembly, m) + ">")).Append(");");
        b.AppendLine();
    }

    private static void EmitRootSelfCloseTag(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol m)
    {
        if (HasAttributeProperties(coreAssembly, m))
        {
            b.Append("sb.Append(").Append(Literal("<" + GetRoot(coreAssembly, m))).Append(");");
            b.AppendLine();
            b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(sb, __v);");
            b.AppendLine();
            b.Append("sb.Append(").Append(Literal(" />")).Append(");");
            b.AppendLine();
        }
        else
        {
            b.Append("sb.Append(").Append(Literal("<" + GetRoot(coreAssembly, m) + " />")).Append(");");
            b.AppendLine();
        }
    }

    private static void EmitNestedElementOpen(StringBuilder b, string xmlName, IAssemblySymbol coreAssembly, INamedTypeSymbol nested, string sourceExpr, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, string? childNs, string indent)
    {
        b.Append(indent).Append("sb.Append(").Append(Literal("<" + xmlName)).Append(");");
        b.AppendLine();
        if (HasAttributeProperties(coreAssembly, nested))
        {
            b.Append(indent).Append("AppendAttributes").Append(FastMethodName(nested)).Append("(sb, ").Append(sourceExpr).Append(");");
            b.AppendLine();
        }
        if (nsModels.Contains(model))
        {
            b.Append(indent).Append("if (").Append(NamespaceCondition(childNs)).Append(") sb.Append(").Append(NamespaceDeclLiteral(childNs)).Append(");");
            b.AppendLine();
        }
    }


    // Reflection rejects instances whose runtime type differs from the declared object-model contract
    // ("Polymorphism requires an explicit converter (not implicit type truncation).", XmlSerializer.cs:738)
    // before reading members or attributes, and skips null values. Every emitted fragment that writes an
    // instance calls this helper so the guard precedes attribute getters, member reads and empty-body
    // rewrites. Object.GetType is nonvirtual, so a model-hidden GetType cannot intercept it; the separate
    // object-typed local keeps the parameter trusted non-null downstream (testing o directly warns CS8602).
    private static void EmitIdentityGuard(StringBuilder b, string sourceExpr, INamedTypeSymbol model, string localName = "__ident")
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        // The entry guard declares __ident at method scope; guards inside nested blocks must use distinct names
        // (CS0136), while disjoint sibling blocks may share one.
        b.Append("global::System.Object? ").Append(localName).Append(" = ").Append(sourceExpr).Append(";");
        b.AppendLine();
        b.Append("if (").Append(localName).Append(" is not null && ").Append(localName).Append(".GetType() != typeof(").Append(full).Append(")) throw new global::System.NotSupportedException(\"Polymorphism requires an explicit converter (not implicit type truncation).\");");
        b.AppendLine();
    }

    private static void EmitWriteMethod(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, bool supportIndentation)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        b.Append("private void Serialize").Append(simple).Append("(System.Text.StringBuilder sb, ").Append(full).Append(" o");
        if (supportIndentation) b.Append(", int depth");
        if (nsModels.Contains(model)) b.Append(", string? parentNs");
        b.Append(") {");
        b.AppendLine();
        // Reflection requires exact runtime-type identity for object-model writes ("Polymorphism requires an
        // explicit converter (not implicit type truncation).", XmlSerializer.cs): a nested member or collection
        // item holding a subclass instance would otherwise serialize the base view and silently drop derived
        // data. Null keeps its existing behavior - reflection's identity check skips null too (:738) and this
        // method already handles null o the way it always has. The check tests a separate object-typed local so
        // o stays trusted non-null downstream (testing o directly would mark it maybe-null and warn on every
        // member read), and Object.GetType is nonvirtual, so a model-hidden GetType cannot intercept.
        EmitIdentityGuard(b, "o", model);
        bool hasTextMember = GetTextMember(coreAssembly, model) is not null;
        if (!hasTextMember && supportIndentation)
        {
            b.Append("bool __wrote = false;");
            b.AppendLine();
        }
        var props = Properties(model)
            .Where(p => GetKind(coreAssembly, p) == "Element")
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        for (int i = 0; i < props.Length; i++)
            EmitWriteProperty(b, coreAssembly, module, props[i], writeModels, nsModels, model, i, supportIndentation);
        var textMember = GetTextMember(coreAssembly, model);
        if (textMember is not null)
            EmitWriteText(b, coreAssembly, textMember);
        if (!hasTextMember && supportIndentation)
        {
            b.Append("if (Options.WriteIndented && __wrote) AppendLayout(sb, depth);");
            b.AppendLine();
        }
        b.Append("}");
        b.AppendLine();
    }

    private static void EmitWriteText(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p)
    {
        var prop = Escape(p.Name);
        var t = UnwrapNullable(coreAssembly, p.Type);
        // Issue #362: NRT annotations are not runtime truth; reference-typed members always take the
        // null-guarded shape so a runtime-null text rejects regardless of annotation.
        var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
        if (!isNullable)
        {
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(sb, o.").Append(prop).Append(");");
            else
                b.Append("sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, "o." + prop)).Append(");");
            b.AppendLine();
        }
        else if (IsNullableValueType(p.Type))
        {
            // Cache the member in a local so guard and formatting read the getter exactly once
            // (P3OwnedByteCarrierTests records getter calls; side-effecting getters stay faithful).
            b.Append("var __tx = o.").Append(prop).Append("; if (__tx is not null) sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, "__tx")).Append(");");
            b.AppendLine();
        }
        else
        {
            // Issue #382: the fast guard throws the library's processing-failure type with reflection's exact
            // message, so both writers publish one failure contract for a runtime-null [XmlText] member.
            b.Append("var __tx = o.").Append(prop).Append("; if (__tx is null) throw new global::System.Text.Xml.XmlProcessingException(").Append(Literal("Null text '" + p.Name + "' has no unambiguous XML representation; use an element member.")).Append(");");
            b.AppendLine();
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                b.Append("AppendEscaped(sb, __tx);");
            else
                b.Append("sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, "__tx")).Append(");");
            b.AppendLine();
        }
    }

    private static bool HasAttributeProperties(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        Properties(model).Any(p => GetKind(coreAssembly, p) == "Attribute");

    // The fast path can emit indented output only when the core exposes all three indentation
    // properties publicly; otherwise WriteIndented stays in the reflection fallback so generated
    // code never references an inaccessible member (mirrors the core-mutation contract tests).
    private static bool CanEmitIndentation(IAssemblySymbol coreAssembly)
    {
        var options = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializerOptions");
        if (options is not INamedTypeSymbol optionsType) return false;
        // The emitted AppendLayout references each member as an instance property of the expected
        // type, so a static, indexed, or differently typed surface must fall back to reflection.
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
        Properties(model).Any(p => GetKind(coreAssembly, p) == "Attribute" && UnwrapNullable(coreAssembly, p.Type) is INamedTypeSymbol s && s.SpecialType == SpecialType.System_String);

    private static void EmitWriteAttributes(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var simple = FastMethodName(model);
        // Same order as the generated direct-writer handler: explicit XmlPropertyOrder ascending, stable
        // within equal orders (pinned by P3OwnedByteCarrierTests wire and getter-call order).
        var attrs = Properties(model).Where(p => GetKind(coreAssembly, p) == "Attribute")
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();
        if (attrs.Length == 0) return;
        b.Append("private static void AppendAttributes").Append(simple).Append("(System.Text.StringBuilder sb, ").Append(full).Append(" o) {");
        b.AppendLine();
        for (int i = 0; i < attrs.Length; i++)
        {
            var p = attrs[i];
            var prop = Escape(p.Name);
            var xmlName = GetMemberName(coreAssembly, p);
            var t = UnwrapNullable(coreAssembly, p.Type);
            // Issue #362: reference-typed members always take the guarded shape; reflection omits a
            // runtime-null attribute rather than writing empty content.
            var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
            // Cache each attribute member in a local so the null guard and the value use read the
            // getter exactly once (P3OwnedByteCarrierTests records getter calls).
            var local = "__a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body = new StringBuilder();
            body.Append("sb.Append(").Append(Literal(" " + xmlName + "=")).Append(").Append(").Append("(char)34").Append("); ");
            if (t is INamedTypeSymbol namedScalar && namedScalar.SpecialType == SpecialType.System_String)
                body.Append("AppendEscapedAttr(sb, ").Append(local).Append(");");
            else
                body.Append("sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, local)).Append(");");
            body.Append(" sb.Append(").Append("(char)34").Append(");");
            if (isNullable)
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is not null) { ").Append(body).Append(" }");
            else
                b.Append("{ var ").Append(local).Append(" = o.").Append(prop).Append("; ").Append(body).Append(" }");
            b.AppendLine();
        }
        b.Append("}");
        b.AppendLine();
    }

    /// <summary>Emits the generated "should write" guard for a property, replicating the reflection path's
    /// IgnoreNullValues and DefaultIgnoreCondition handling. Required properties are always written (condition "true").</summary>
    private static string WriteCondition(IAssemblySymbol coreAssembly, IPropertySymbol p, string prop)
    {
        if (p.IsRequired) return "true";
        const string W = "global::System.Text.Xml.Serialization.XmlIgnoreCondition";
        bool canBeNull = !p.Type.IsValueType || UnwrapNullable(coreAssembly, p.Type) != p.Type;
        if (canBeNull)
            return "(Options.DefaultIgnoreCondition != " + W + ".WhenWriting && !((Options.DefaultIgnoreCondition == " + W + ".WhenWritingDefault || Options.DefaultIgnoreCondition == " + W + ".WhenWritingNull) && o." + prop + " is null) && !(Options.IgnoreNullValues && o." + prop + " is null))";
        return "(Options.DefaultIgnoreCondition != " + W + ".WhenWriting && !(Options.DefaultIgnoreCondition == " + W + ".WhenWritingDefault && o." + prop + " == default))";
    }

    private static void EmitWriteProperty(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, int memberIndex, bool supportIndentation)
    {
        var prop = Escape(p.Name);
        var xmlName = GetMemberName(coreAssembly, p);
        var t = UnwrapNullable(coreAssembly, p.Type);
        // Issue #362: NRT annotations are not runtime truth; reference-typed members always take the
        // null-guarded shape (nil element / guarded nested / guarded collection) so a runtime-null value
        // matches the reflection writer regardless of annotation. Value types can never be null.
        var isNullable = MemberNullable(p, p.Type, output: true) || t.IsReferenceType;
        var childNs = PropertyNamespace(coreAssembly, p);
        var condition = WriteCondition(coreAssembly, p, prop);
        b.Append("if (" + condition + ") {");
        b.AppendLine();
        if (supportIndentation)
        {
            b.Append("    if (Options.WriteIndented) AppendLayout(sb, depth + 1);");
            b.AppendLine();
        }
        if (t is INamedTypeSymbol namedScalar && IsReadSupportedScalar(coreAssembly, namedScalar))
        {
            if (isNullable)
            {
                // Cache the member in a local so the nil guard and value use read the getter once.
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                EmitNilElement(b, xmlName, childNs, model, nsModels);
                b.AppendLine();
                b.Append("} else {");
                b.AppendLine();
                b.Append("    ");
                // Stock-aligned empty-content spelling (#392, oracle runs 1-3): stock skips the text write
                // for a string member whose value is "", so the element self-closes. Record the tag end for
                // strings only - other scalar formats are never empty.
                EmitOpenTag(b, coreAssembly, p, nsModels, model, namedScalar.SpecialType == SpecialType.System_String);
                if (namedScalar.SpecialType == SpecialType.System_String)
                {
                    b.Append("    if (").Append(local).Append(".Length > 0) { AppendEscaped(sb, ").Append(local).Append("); sb.Append(").Append(Literal("</" + xmlName + ">")).Append("); }");
                    b.AppendLine();
                    b.Append("    else { sb.Length = __teC; sb.Append(").Append(Literal(" />")).Append("); }");
                }
                else
                {
                    b.Append("    sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, local)).Append(");");
                    b.AppendLine();
                    b.Append("    sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                }
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            else
            {
                EmitOpenTag(b, coreAssembly, p, nsModels, model);
                if (namedScalar.SpecialType == SpecialType.System_String)
                    b.Append("AppendEscaped(sb, o.").Append(prop).Append(");");
                else
                    b.Append("sb.Append(").Append(EmitScalarFormat(coreAssembly, p.Type, "o." + prop)).Append(");");
                b.AppendLine();
                b.Append("sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                b.AppendLine();
            }
        }
        else if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Class && writeModels.Contains(nested))
        {
            var childTextMember = GetTextMember(coreAssembly, nested);
            // Reflection commits to an explicit closing tag whenever a text member is written
            // (WriteString even for ""), and null string text throws instead of self-closing, so a
            // child with a writable text member must never use the empty-body rewrite.
            var childHasText = childTextMember is not null;
            if (childTextMember is not null && IsNullableValueType(childTextMember.Type))
            {
                // A text-only child with a nullable value-type text member: a null text writes no
                // content, so the element must be self-closing to match the reflection writer.
                var childTextProp = Escape(childTextMember.Name);
                if (isNullable)
                {
                    // Cache the member so the null guard, text check and nested serialization each
                    // read the getter exactly once (issue #362 review).
                    b.Append("var __cn = o.").Append(prop).Append("; if (__cn is null) {");
                    b.AppendLine();
                    EmitNilElement(b, xmlName, childNs, model, nsModels);
                    b.AppendLine();
                    b.Append("} else {");
                    b.AppendLine();
                    // Review round 2: reflection rejects a runtime-type mismatch before reading ANY child member
                    // (XmlSerializer.cs:738 precedes text checks and attribute enumeration), so one guard at the top
                    // of this block precedes every __cn read - including the nullable-text branch condition itself.
                    // The self-closing rewrite never invokes Serialize{M}, so the method-entry guard cannot cover it.
                    EmitIdentityGuard(b, "__cn", nested, "__idT");
                    b.Append("    if (__cn.").Append(childTextProp).Append(" is not null) {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, "__cn", nsModels, model, childNs, "    ");
                    b.Append("    sb.Append(").Append(Literal(">")).Append(");");
                    b.AppendLine();
                    b.Append("    Serialize").Append(FastMethodName(nested)).Append("(sb, __cn").Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(");");
                    b.AppendLine();
                    b.Append("    sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                    b.AppendLine();
                    b.Append("    } else {");
                    b.AppendLine();
                    EmitNestedElementOpen(b, xmlName, coreAssembly, nested, "__cn", nsModels, model, childNs, "    ");
                    b.Append("    sb.Append(").Append(Literal(" />")).Append(");");
                    b.AppendLine();
                    b.Append("    }");
                    b.AppendLine();
                    b.Append("}");
                    b.AppendLine();
                }
                // The non-nullable value-text-child variant is unreachable and was removed (issue #383):
                // nested.TypeKind == Class implies t.IsReferenceType, so isNullable always holds here.
            }
            else if (isNullable)
            {
                // Cache the member in a local so the nil guard and serialization read the getter once.
                var local = "__m" + memberIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                b.Append("var ").Append(local).Append(" = o.").Append(prop).Append("; if (").Append(local).Append(" is null) {");
                b.AppendLine();
                EmitNilElement(b, xmlName, childNs, model, nsModels);
                b.AppendLine();
                b.Append("} else {");
                b.AppendLine();
                // Review P2-2: reflection rejects a runtime-type mismatch before reading the child's attributes
                // (XmlSerializer.cs:738 precedes attribute enumeration), so the guard opens this block ahead of
                // AppendAttributes below; Serialize{M}'s own entry guard would fire too late.
                EmitIdentityGuard(b, local, nested, "__idG");
                b.Append("    sb.Append(").Append(Literal("<" + xmlName)).Append(");");
                b.AppendLine();
                if (HasAttributeProperties(coreAssembly, nested))
                {
                    b.Append("    AppendAttributes").Append(FastMethodName(nested)).Append("(sb, ").Append(local).Append(");");
                    b.AppendLine();
                }
                if (nsModels.Contains(model))
                {
                    b.Append("    if (").Append(NamespaceCondition(childNs)).Append(") sb.Append(").Append(NamespaceDeclLiteral(childNs)).Append(");");
                    b.AppendLine();
                }
                if (!childHasText)
                {
                    b.Append("    int __te = sb.Length;");
                    b.AppendLine();
                }
                b.Append("    sb.Append(").Append(Literal(">")).Append(");");
                b.AppendLine();
                b.Append("    Serialize").Append(FastMethodName(nested)).Append("(sb, ").Append(local).Append(supportIndentation ? ", depth + 1" : "").Append(nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "").Append(");");
                b.AppendLine();
                if (childHasText)
                    b.Append("    sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                else
                {
                    b.Append("    if (sb.Length > __te + 1) sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                    b.AppendLine();
                    b.Append("    else { sb.Length = __te; sb.Append(").Append(Literal(" />")).Append("); }");
                }
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            // The non-nullable nested variant is unreachable and was removed (issue #383): a class type is
            // always a reference type, so isNullable always holds in this branch.
        }
        else if (t is IArrayTypeSymbol || (t is INamedTypeSymbol listed && IsSupportedCollectionType(module, listed)))
        {
            if (isNullable)
            {
                // Cache the member in a local so the null guard and enumeration read the getter exactly
                // once (issue #362 review: a widened guard must not change getter discipline).
                b.Append("var __cv = o.").Append(prop).Append("; if (__cv is null) {");
                b.AppendLine();
                EmitNilElement(b, xmlName, childNs, model, nsModels);
                b.AppendLine();
                b.Append("} else {");
                b.AppendLine();
                b.Append("    ");
                EmitOpenTag(b, coreAssembly, p, nsModels, model, true);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, "__cv");
                b.Append("    if (sb.Length > __teC + 1) sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = __teC; sb.Append(").Append(Literal(" />")).Append("); }");
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            else
            {
                EmitOpenTag(b, coreAssembly, p, nsModels, model, true);
                EmitWriteCollection(b, coreAssembly, module, p, writeModels, nsModels, model, supportIndentation, "o." + prop);
                b.Append("if (sb.Length > __teC + 1) sb.Append(").Append(Literal("</" + xmlName + ">")).Append(");");
                b.AppendLine();
                b.Append("else { sb.Length = __teC; sb.Append(").Append(Literal(" />")).Append("); }");
                b.AppendLine();
            }
        }
        if (supportIndentation)
        {
            b.Append("    __wrote = true;");
            b.AppendLine();
        }
        b.Append("}");
        b.AppendLine();
    }

    private static void EmitWriteCollection(StringBuilder b, IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p,
        List<INamedTypeSymbol> writeModels, HashSet<INamedTypeSymbol> nsModels, INamedTypeSymbol model, bool supportIndentation, string sourceExpr)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        var itemType = t is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)t).TypeArguments[0];
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var itemNs = GetNamespace(coreAssembly, p).Length != 0;
        if (supportIndentation)
        {
            b.Append("bool __itemWrote = false;");
            b.AppendLine();
        }
        if (itemNamed is INamedTypeSymbol n && IsReadSupportedScalar(coreAssembly, n))
        {
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(sb, depth + 2);");
                b.AppendLine();
            }
            if (n.SpecialType == SpecialType.System_String)
            {
                // #392: an empty string item self-closes like stock's <string />; pick the open-tag spelling by
                // value. A runtime-null item keeps its historical empty-content spelling because AppendEscaped(null)
                // writes nothing today, and the pattern guard avoids CS8602 on null-forgiving item sources.
                b.Append("    if (__it is { Length: > 0 }) { sb.Append(").Append(Literal("<Item" + (itemNs ? " xmlns=\"\"" : "") + ">")).Append("); AppendEscaped(sb, __it); sb.Append(").Append(Literal("</Item>")).Append("); }");
                b.AppendLine();
                b.Append("    else if (__it is not null) sb.Append(").Append(Literal("<Item" + (itemNs ? " xmlns=\"\"" : "") + " />")).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Append(").Append(Literal("<Item" + (itemNs ? " xmlns=\"\"" : "") + ">")).Append("); AppendEscaped(sb, __it); sb.Append(").Append(Literal("</Item>")).Append("); }");
            }
            else
                b.Append("    sb.Append(").Append(Literal("<Item" + (itemNs ? " xmlns=\"\"" : "") + ">")).Append(").Append(").Append(EmitScalarFormat(coreAssembly, itemType, "__it")).Append(").Append(").Append(Literal("</Item>")).Append(");");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    __itemWrote = true;");
                b.AppendLine();
            }
            b.Append("}");
            b.AppendLine();
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && writeModels.Contains(nn))
        {
            // Same rule as nested models: a written text member commits reflection to an explicit close.
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            b.Append("foreach (var __it in ").Append(sourceExpr).Append(") {");
            b.AppendLine();            // Review P2-2: same ordering rule as nested members - the identity guard precedes AppendAttributes
            // and every member read for the item; null items keep their existing behavior (reflection skips them).
            EmitIdentityGuard(b, "__it", nn, "__idI");            if (supportIndentation)
            {
                b.Append("    if (Options.WriteIndented) AppendLayout(sb, depth + 2);");
                b.AppendLine();
            }
            b.Append("    sb.Append(").Append(Literal("<Item")).Append(");");
            b.AppendLine();
            if (HasAttributeProperties(coreAssembly, nn))
            {
                b.Append("    AppendAttributes").Append(FastMethodName(nn)).Append("(sb, __it);");
                b.AppendLine();
            }
            if (itemNs)
            {
                b.Append("    sb.Append(").Append(Literal(" xmlns=\"\"")).Append(");");
                b.AppendLine();
            }
            if (!itemHasText)
            {
                b.Append("    int __tei = sb.Length;");
                b.AppendLine();
            }
            b.Append("    sb.Append(").Append(Literal(">")).Append(");");
            b.AppendLine();
            b.Append("    Serialize").Append(FastMethodName(nn)).Append("(sb, __it").Append(supportIndentation ? ", depth + 2" : "").Append(nsModels.Contains(nn) ? ", null" : "").Append(");");
            b.AppendLine();
            if (itemHasText)
                b.Append("    sb.Append(").Append(Literal("</Item>")).Append(");");
            else
            {
                b.Append("    if (sb.Length > __tei + 1) sb.Append(").Append(Literal("</Item>")).Append(");");
                b.AppendLine();
                b.Append("    else { sb.Length = __tei; sb.Append(").Append(Literal(" />")).Append("); }");
            }
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("    __itemWrote = true;");
                b.AppendLine();
            }
            b.Append("}");
            b.AppendLine();
        }
        if (supportIndentation)
        {
            b.Append("if (Options.WriteIndented && __itemWrote) AppendLayout(sb, depth + 1);");
            b.AppendLine();
        }
    }

    private static string EmitScalarFormat(IAssemblySymbol coreAssembly, ITypeSymbol type, string valueExpr)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast serializer.");
        // Nullable value types are only formatted in the non-null branch; unbox with .Value.
        var expr = (t != type && t.IsValueType) ? valueExpr + ".Value" : valueExpr;
        // Generated code must not reference System.Xml.XmlConvert (pinned by GeneratorTests and the
        // byte-carrier wire pins); emit the same invariant literal expressions the runtime writer uses.
        switch (named.SpecialType)
        {
            case SpecialType.System_Boolean:
                return expr + " ? \"true\" : \"false\"";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_UInt64:
                return expr + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
            case SpecialType.System_Double:
                // Mirrors Scalar.FormatDouble byte-for-byte: -INF/INF/-0 specials, otherwise the "R"
                // round-trip format under InvariantCulture (default ToString equals "R" on modern .NET).
                return "(global::System.Double.IsNegativeInfinity(" + expr + ") ? \"-INF\" : global::System.Double.IsPositiveInfinity(" + expr + ") ? \"INF\" : " + expr + " == 0 && global::System.Double.IsNegative(" + expr + ") ? \"-0\" : " + expr + ".ToString(\"R\", global::System.Globalization.CultureInfo.InvariantCulture))";
            default: break;
        }
        // Unreachable for the write path: IsWriteSupportedScalar admits only the scalars above, and
        // DateTime/DateTimeOffset/TimeSpan/Guid fall back to the reflection writer. Kept as a guard so
        // any future widening fails loudly here instead of emitting XmlConvert into generated code.
        throw new InvalidOperationException($"'{named.ToDisplayString()}' is not a fast-write scalar; it falls back to the reflection writer.");
    }

    private static string EmitScalarParse(IAssemblySymbol coreAssembly, ITypeSymbol type, string textExpr = "r.ReadText()")
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (!(t is INamedTypeSymbol named)) throw new InvalidOperationException("Unsupported scalar type in fast deserializer.");
        var text = textExpr;
        switch (named.SpecialType)
        {
            case SpecialType.System_String: return text;
            case SpecialType.System_Boolean: return "global::System.Xml.XmlConvert.ToBoolean(" + text + ")";
            case SpecialType.System_Byte: return "global::System.Xml.XmlConvert.ToByte(" + text + ")";
            case SpecialType.System_SByte: return "global::System.Xml.XmlConvert.ToSByte(" + text + ")";
            case SpecialType.System_Int16: return "global::System.Xml.XmlConvert.ToInt16(" + text + ")";
            case SpecialType.System_UInt16: return "global::System.Xml.XmlConvert.ToUInt16(" + text + ")";
            case SpecialType.System_Int32: return "global::System.Xml.XmlConvert.ToInt32(" + text + ")";
            case SpecialType.System_UInt32: return "global::System.Xml.XmlConvert.ToUInt32(" + text + ")";
            case SpecialType.System_Int64: return "global::System.Xml.XmlConvert.ToInt64(" + text + ")";
            case SpecialType.System_UInt64: return "global::System.Xml.XmlConvert.ToUInt64(" + text + ")";
            case SpecialType.System_Single: return "global::System.Xml.XmlConvert.ToSingle(" + text + ")";
            case SpecialType.System_Double: return "global::System.Xml.XmlConvert.ToDouble(" + text + ")";
            case SpecialType.System_Decimal: return "global::System.Xml.XmlConvert.ToDecimal(" + text + ")";
            default: break;
        }
        var name = named.ToDisplayString();
        return name switch
        {
            "System.DateTime" => "global::System.Xml.XmlConvert.ToDateTime(" + text + ", global::System.Xml.XmlDateTimeSerializationMode.RoundtripKind)",
            "System.DateTimeOffset" => "global::System.Xml.XmlConvert.ToDateTimeOffset(" + text + ")",
            "System.TimeSpan" => "global::System.Xml.XmlConvert.ToTimeSpan(" + text + ")",
            "System.Guid" => "global::System.Xml.XmlConvert.ToGuid(" + text + ")",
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

    private static string Generate(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol contextType, List<INamedTypeSymbol> models, string[] names, string defaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, Dictionary<INamedTypeSymbol, bool> structuralRequests, Dictionary<INamedTypeSymbol, string> handlers, List<INamedTypeSymbol> readModels, List<INamedTypeSymbol> writeModels)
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
                b.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(").Append(Literal("__xmlInfo" + i + "Collections")).AppendLine(")]");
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
                        b.Append(immutablePrefix.Substring(0, immutablePrefix.Length - 1)).Append(".CreateRange<").Append(arguments)
                            .Append("(new global::System.Collections.Generic.List<").Append(arguments).AppendLine("());");
                        continue;
                    }
                    var dictionaryPrefix = collection.StartsWith(ImmutableSortedDictionaryPrefix, StringComparison.Ordinal) ? ImmutableSortedDictionaryPrefix :
                        collection.StartsWith(ImmutableDictionaryPrefix, StringComparison.Ordinal) ? ImmutableDictionaryPrefix : null;
                    if (dictionaryPrefix is not null)
                    {
                        var arguments = collection.Substring(dictionaryPrefix.Length);
                        b.Append(dictionaryPrefix.Substring(0, dictionaryPrefix.Length - 1)).Append(".CreateRange<").Append(arguments)
                            .Append(dictionaryPrefix == ImmutableSortedDictionaryPrefix ? "(new global::System.Collections.Generic.SortedDictionary<" : "(new global::System.Collections.Generic.Dictionary<").Append(arguments).AppendLine("());");
                        continue;
                    }
                    b.Append("new ").Append(collection).AppendLine(collection.StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal) ? "().AddLast(value: default!);" : (collection.StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal) || collection.StartsWith("global::System.Collections.Generic.SortedSet<", StringComparison.Ordinal)) ? "().Add(default!);" : collection.StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal) ? "().Enqueue(default!);" : collection.StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal) ? "().Push(default!);" : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal) ? "().Enqueue(default!);" : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal) ? "().Push(default!);" : "();");
                }
                b.AppendLine("}");
            }
        }
        if (readModels.Count > 0)
        {
            var nsModels = ComputeNamespaceModels(coreAssembly, module, readModels);
            foreach (var m in readModels)
            {
                EmitPendingClass(b, m, coreAssembly, module, readModels);
                EmitReadMethod(b, m, coreAssembly, module, readModels, nsModels);
                EmitMaterialize(b, m, coreAssembly, module, readModels);
            }
            b.AppendLine("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value) {");
            // The emitted routes carry no depth tracking, so any MaxDepth other than the library default
            // (XmlSerializerOptions._maxDepth = 64, validated 1..1024) declines to reflection, which
            // enforces its own limit on every element (probe: fast path wrote/read past MaxDepth=2).
            b.AppendLine("if (Options.IgnoreNullValues || Options.Converters.Count != 0 || Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.Never || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.UnmappedMemberHandling != default || Options.MaxDepth != 64 || xml.Length > Options.MaxCharactersInDocument) { value = null; return false; }");
            foreach (var m in readModels)
            {
                b.Append("if (type == typeof(").Append(m.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(")) {");
                b.AppendLine();
                b.Append("var r = new System.Text.Xml.Internal.FastXmlReader(xml);");
                b.AppendLine();
                b.Append("var __root = r.SkipRootOpenTag();");
                b.AppendLine();
                b.Append("if (!System.Text.Xml.Internal.FastXmlReader.IsName(__root, ").Append(Literal(GetRoot(coreAssembly, m))).Append(") || ");
                if (!HasAttributeProperties(coreAssembly, m)) b.Append("r.HasAttributes || ");
                b.Append("r.HasNamespacePrefix || ");
                // Issue #357: eligibility declines models with a root namespace, so every fast-path root must
                // resolve to no namespace; a mismatched default namespace declines to reflection (which throws
                // "Expected root"), keeping the one-pass path aligned with expanded-name matching.
                b.Append("r.NamespaceUri != null || r.IsSelfClosing) { value = null; return false; }");
                b.AppendLine();
                b.Append("var __p = Read").Append(FastMethodName(m)).Append("(r);");
                b.AppendLine();
                b.Append("if (__p is null) { value = null; return false; }");
                b.AppendLine();
                b.Append("if (!r.AtDocumentEnd()) { value = null; return false; }");
                b.AppendLine();
                b.Append("value = Materialize").Append(FastMethodName(m)).Append("(__p);");
                b.AppendLine();
                b.Append("return true;");
                b.AppendLine();
                b.Append("}");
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
            b.Append("private static void AppendEscaped(System.Text.StringBuilder sb, string? value) {");
            b.AppendLine();
            b.Append("if (value is null) return;");
            b.AppendLine();
            b.Append("System.Text.Xml.Internal.FastWriteValidation.Validate(value);");
            b.AppendLine();
            b.Append("System.Text.Xml.Internal.FastXmlEscape.AppendText(sb, value);");
            b.AppendLine();
            b.Append("}");
            b.AppendLine();
            if (supportIndentation)
            {
                b.Append("private void AppendLayout(System.Text.StringBuilder sb, int depth) {");
                b.AppendLine();
                b.Append("if (Options.IndentSize == 0 || depth == 0) { sb.Append(Options.NewLine); return; }");
                b.AppendLine();
                b.Append("sb.Append(Options.NewLine).Append(new string(Options.IndentCharacter, depth * Options.IndentSize));");
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            if (writeModels.Any(m => HasStringAttribute(coreAssembly, m)))
            {
                b.Append("private static void AppendEscapedAttr(System.Text.StringBuilder sb, string? value) {");
                b.AppendLine();
                b.Append("if (value is null) return;");
                b.AppendLine();
                b.Append("System.Text.Xml.Internal.FastWriteValidation.Validate(value);");
                b.AppendLine();
                b.Append("System.Text.Xml.Internal.FastXmlEscape.AppendAttribute(sb, value);");
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            var nsModels = ComputeNamespaceModels(coreAssembly, module, writeModels);
            foreach (var m in writeModels)
            {
                EmitWriteAttributes(b, coreAssembly, module, m);
                EmitWriteMethod(b, m, coreAssembly, module, writeModels, nsModels, supportIndentation);
            }
            b.AppendLine("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes) {");
            // Same posture as the read gate: no depth tracking on the emitted route, so a non-default
            // MaxDepth declines to reflection's WriteElement limit checks.
            b.AppendLine("if (" + (supportIndentation ? "" : "Options.WriteIndented || ") + "Options.IgnoreNullValues || Options.Converters.Count != 0 || Options.DefaultIgnoreCondition != global::System.Text.Xml.Serialization.XmlIgnoreCondition.Never || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) { bytes = null; return false; }");
            foreach (var m in writeModels)
            {
                var full = m.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                b.Append("if (type == typeof(").Append(full).Append(")) {");
                b.AppendLine();
                b.Append("var __v = value as ").Append(full).Append(";");
                b.AppendLine();
                // Reflection requires exact runtime-type identity for object models ("Polymorphism
                // requires an explicit converter (not implicit type truncation).", XmlSerializer.cs), so a
                // subclass instance declines here instead of the emitted route silently writing the base view.
                // The check binds through an explicit System.Object cast: a model may hide GetType(), and a
                // direct call on __v would statically bind to the hidden member. Object.GetType is nonvirtual,
                // so the cast always observes the runtime type; flow analysis keeps it non-null after __v is null.
                b.Append("if (__v is null || ((global::System.Object)__v).GetType() != typeof(").Append(full).Append(")) { bytes = null; return false; }");
                b.AppendLine();
                b.Append("var sb = new global::System.Text.StringBuilder(512);");
                b.AppendLine();
                var rootTextMember = GetTextMember(coreAssembly, m);
                if (rootTextMember is not null && IsNullableValueType(rootTextMember.Type))
                {
                    // Text-only model with a nullable value-type text member: a null value writes no
                    // content, so the root element must be self-closing to match the reflection writer.
                    var rootTextProp = Escape(rootTextMember.Name);
                    b.Append("if (__v.").Append(rootTextProp).Append(" is not null) {");
                    b.AppendLine();
                    EmitRootOpenTag(b, coreAssembly, m);
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(sb, __v").Append(supportIndentation ? ", 0" : "").Append(nsModels.Contains(m) ? ", null" : "").Append(");");
                    b.AppendLine();
                    EmitRootCloseTag(b, coreAssembly, m);
                    b.Append("} else {");
                    b.AppendLine();
                    EmitRootSelfCloseTag(b, coreAssembly, m);
                    b.Append("}");
                    b.AppendLine();
                }
                else if (HasAttributeProperties(coreAssembly, m))
                {
                    // Attribute models emit '<tag attrs>' then content; attribute-only models with no
                    // written content use the writer's empty-element spelling '<tag ... />' (pinned by
                    // P3OwnedByteCarrierTests), including the space. __tagEnd marks where attributes end
                    // so an empty body can rewrite the open tag as self-closing. A model with a [XmlText]
                    // member commits its close unconditionally (#372 case 2): stock and the reflection
                    // writer keep <R attrs></R> for written empty text, so the length check must not
                    // conflate an empty staged body with no text; a runtime-null string text throws in
                    // Serialize before the close decision (#382 contract), so reaching here means the
                    // text committed.
                    b.Append("sb.Append(").Append(Literal("<" + GetRoot(coreAssembly, m))).Append(");");
                    b.AppendLine();
                    b.Append("AppendAttributes").Append(FastMethodName(m)).Append("(sb, __v);");
                    b.AppendLine();
                    if (GetTextMember(coreAssembly, m) is not null)
                    {
                        b.Append("sb.Append(").Append(Literal(">")).Append(");");
                        b.AppendLine();
                        b.Append("Serialize").Append(FastMethodName(m)).Append("(sb, __v").Append(supportIndentation ? ", 0" : "").Append(nsModels.Contains(m) ? ", null" : "").Append(");");
                        b.AppendLine();
                        b.Append("sb.Append(").Append(Literal("</" + GetRoot(coreAssembly, m) + ">")).Append(");");
                        b.AppendLine();
                    }
                    else
                    {
                        b.Append("int __tagEnd = sb.Length;");
                        b.AppendLine();
                        b.Append("sb.Append(").Append(Literal(">")).Append(");");
                        b.AppendLine();
                        b.Append("Serialize").Append(FastMethodName(m)).Append("(sb, __v").Append(supportIndentation ? ", 0" : "").Append(nsModels.Contains(m) ? ", null" : "").Append(");");
                        b.AppendLine();
                        b.Append("if (sb.Length > __tagEnd + 1) sb.Append(").Append(Literal("</" + GetRoot(coreAssembly, m) + ">")).Append(");");
                        b.AppendLine();
                        b.Append("else { sb.Length = __tagEnd; sb.Append(").Append(Literal(" />")).Append("); }");
                        b.AppendLine();
                    }
                }
                else if (GetTextMember(coreAssembly, m) is not null)
                {
                    // Text-only element roots keep the unconditional close (#372): written empty text
                    // commits <R></R> like stock and reflection, so a length check must not rewrite it.
                    // A runtime-null string text throws in Serialize before this point (#382), and a
                    // nullable value-type text was already intercepted above.
                    EmitRootOpenTag(b, coreAssembly, m);
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(sb, __v").Append(supportIndentation ? ", 0" : "").Append(nsModels.Contains(m) ? ", null" : "").Append(");");
                    b.AppendLine();
                    EmitRootCloseTag(b, coreAssembly, m);
                }
                else
                {
                    // Content-free element roots (#372 case 1): a model that stages no body bytes uses the
                    // writer's self-closing spelling '<R />' like stock and reflection; otherwise keep the
                    // explicit close. The open tag always ends with '>', so truncating one byte rewrites it.
                    EmitRootOpenTag(b, coreAssembly, m);
                    b.Append("int __bodyC = sb.Length;");
                    b.AppendLine();
                    b.Append("Serialize").Append(FastMethodName(m)).Append("(sb, __v").Append(supportIndentation ? ", 0" : "").Append(nsModels.Contains(m) ? ", null" : "").Append(");");
                    b.AppendLine();
                    b.Append("if (sb.Length > __bodyC) sb.Append(").Append(Literal("</" + GetRoot(coreAssembly, m) + ">")).Append(");");
                    b.AppendLine();
                    b.Append("else { sb.Length = __bodyC - 1; sb.Append(").Append(Literal(" />")).Append("); }");
                    b.AppendLine();
                }
                b.Append("bytes = global::System.Text.Encoding.UTF8.GetBytes(sb.ToString());");
                b.AppendLine();
                b.Append("return true;");
                b.AppendLine();
                b.Append("}");
                b.AppendLine();
            }
            b.Append("bytes = null;");
            b.AppendLine();
            b.Append("return false; }");
            b.AppendLine();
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
        bool keywordRequired = constructor is not null && !constructor.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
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
            b.AppendLine("),");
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
            var callbacks = new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" }.Select(name =>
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
            b.Append(", static __args => new ").Append(full).Append("(").Append(string.Join(", ", constructor.Parameters.Select((p, index) =>
                "(" + p.Type.ToDisplayString(format) + ")__args[" + index + "]!"))).Append(")");
            if (initializers.Length != 0)
                b.Append(" { ").Append(string.Join(", ", initializers.Select((p, index) => Escape(p.Name) + " = (" +
                    p.Type.ToDisplayString(format) + ")__args[" + (constructor.Parameters.Length + index) + "]!"))).Append(" }");
            b.Append(", new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in constructor.Parameters)
                b.Append("__members[").Append(Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))).Append("],");
            foreach (var initializer in initializers)
                b.Append("__members[").Append(Array.FindIndex(properties, p => SymbolEqualityComparer.Default.Equals(p, initializer))).Append("],");
            b.Append("}, new object?[] {").Append(string.Join(", ", constructor.Parameters.Select(ConstructorDefault)
                .Concat(initializers.Select(p => "default(" + p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")")))).Append("}, new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in constructor.Parameters.Where(p => !p.HasExplicitDefaultValue))
                b.Append("__members[").Append(Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))).Append("],");
            b.Append("}");
        }
        b.Append(")");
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
        if (attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis." + (output ? "NotNullAttribute" : "DisallowNullAttribute"))) return false;
        if (attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis." + (output ? "MaybeNullAttribute" : "AllowNullAttribute"))) return true;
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
        var argument = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Condition");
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
    private static string GetRootNamespace(IAssemblySymbol coreAssembly, INamedTypeSymbol t) => Find(coreAssembly, t, Root)?.NamedArguments.FirstOrDefault(a => a.Key == "Namespace").Value.Value as string ?? "";
    private static string GetMemberName(IAssemblySymbol coreAssembly, IPropertySymbol p) => Find(coreAssembly, p, GetKind(coreAssembly, p) == "Attribute" ? Attribute : Element)?.ConstructorArguments.FirstOrDefault().Value as string ?? p.Name;
    private static string GetNamespace(IAssemblySymbol coreAssembly, IPropertySymbol p) => Find(coreAssembly, p, GetKind(coreAssembly, p) == "Attribute" ? Attribute : Element)?.NamedArguments.FirstOrDefault(a => a.Key == "Namespace").Value.Value as string ?? "";
    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, true);
    // ponytail: four hex digits per UTF16 unit; compact encoding if long on-disk generated paths are required.
    private static string SafeHint(INamedTypeSymbol type) => string.Concat(type.ToDisplayString().Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
