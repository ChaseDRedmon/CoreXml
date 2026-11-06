using System.Text;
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
        context.RegisterSourceOutput(contexts, Emit);
    }

    private static void Emit(SourceProductionContext context, System.Collections.Immutable.ImmutableArray<INamedTypeSymbol?> candidates)
    {
        foreach (INamedTypeSymbol type in candidates.OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            var attributes = type.GetAttributes();
            var registrations = attributes.Where(a => a.AttributeClass?.ToDisplayString() == Serializable).ToArray();
            var settings = attributes.Where(a => a.AttributeClass?.ToDisplayString() == GenerationOptions).ToArray();
            var modes = GenerationModes(settings, registrations, context);
            var defaults = RuntimeSettings(settings, context);
            if (modes is null || defaults is null || registrations.Length == 0) continue;
            if (type.ContainingType is not null || type.TypeParameters.Length != 0 || type.DeclaredAccessibility != Accessibility.Public ||
                type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is not ClassDeclarationSyntax { Modifiers: var mods } || !mods.Any(SyntaxKind.PartialKeyword)) ||
                !HasBase(type, "System.Text.Xml.Serialization.XmlSerializerContext") || type.IsAbstract ||
                type.InstanceConstructors.Count(c => c.Parameters.Length == 0) != 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(), $"'{type}' must be a public, concrete, partial, nonnested, nongeneric class explicitly deriving from XmlSerializerContext with an actual zero-parameter instance constructor."));
                continue;
            }
            var constructor = type.InstanceConstructors.Single(c => c.Parameters.Length == 0);
            bool setsRequired = constructor.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
            if ((!setsRequired && (AllProperties(type).Any(p => p.IsRequired) || AllFields(type).Any(f => f.IsRequired))) ||
                constructor.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
                    a.ConstructorArguments.Length == 2 && a.ConstructorArguments[1].Value is true))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidContext, type.Locations.FirstOrDefault(),
                    $"'{type}' Default requires a zero-parameter constructor that satisfies required members and is not marked Obsolete(error: true)."));
                continue;
            }
            var coreAssembly = type.BaseType!.ContainingAssembly;
            var roots = new List<INamedTypeSymbol>();
            var requests = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
            var invalid = false;
            for (int i = 0; i < registrations.Length; i++)
                if (registrations[i].ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol model)
                {
                    if (requests.TryGetValue(model, out int previous) && previous != modes[i])
                    {
                        ReportModeError(registrations[i], context, $"Type '{model}' has conflicting effective generation modes. Use the same mode for duplicate registrations.");
                        invalid = true;
                    }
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
            foreach (var model in roots) AddModel(coreAssembly, model, models);
            var validated = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var model in models)
            {
                if (!Validate(coreAssembly, model, context, validated)) { invalid = true; continue; }
                if (UnmappedAttribute(model, type.BaseType!.ContainingAssembly) is not { } unmapped) continue;
                if (unmapped.ConstructorArguments.Length == 1 &&
                    unmapped.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int policy } && policy is 0 or 1 &&
                    !IsScalar(model) && !TryCollection(model, out _, out var unsupported) && !unsupported) continue;
                context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel,
                    unmapped.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? model.Locations.FirstOrDefault(),
                    model.ToDisplayString(), "XmlUnmappedMemberHandling requires Skip (0) or Disallow (1) on a supported non-enumerable ordinary class."));
                invalid = true;
            }
            if (invalid) continue;
            var names = PropertyNames(type, models, registrations, defaults.Length != 0, context);
            if (names is null) continue;
            var source = Generate(coreAssembly, type, models, names, defaults);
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
            foreach (string name in new[] { "WriteIndented", "IgnoreNullValues", "AllowDtd", "MaxDepth", "MaxCharactersInDocument", "MaxCharactersFromEntities", "UnmappedMemberHandling", "PropertyNameCaseInsensitive" })
            {
                var argument = attribute.NamedArguments.FirstOrDefault(a => a.Key == name);
                if (argument.Key is null) continue;
                object? value = argument.Value.Kind is TypedConstantKind.Primitive or TypedConstantKind.Enum ? argument.Value.Value : null;
                string? literal = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" => value is bool flag ? flag ? "true" : "false" : null,
                    "MaxDepth" => value is int depth && depth is >= 1 and <= 1024 ? depth.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                    "MaxCharactersInDocument" or "MaxCharactersFromEntities" => value is long limit && limit > 0 ? limit.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L" : null,
                    "UnmappedMemberHandling" => value is int mode && mode is 0 or 1 ? "global::System.Text.Xml.XmlUnmappedMemberHandling." + (mode == 0 ? "Skip" : "Disallow") : null,
                    _ => null
                };
                if (literal is not null) { assignments.Add(name + " = " + literal); continue; }
                string expected = name switch
                {
                    "WriteIndented" or "IgnoreNullValues" or "AllowDtd" or "PropertyNameCaseInsensitive" => "a Boolean constant",
                    "MaxDepth" => "an integer constant from 1 through 1024",
                    "UnmappedMemberHandling" => "Skip (0) or Disallow (1)",
                    _ => "an integer constant from 1 through 9223372036854775807"
                };
                var syntax = attribute.ApplicationSyntaxReference?.GetSyntax() as AttributeSyntax;
                var location = syntax?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name)?.GetLocation() ?? syntax?.GetLocation();
                context.ReportDiagnostic(Diagnostic.Create(InvalidRuntimeSetting, location, $"'{name}' must be {expected}."));
                invalid = true;
            }
        return invalid ? null : string.Join(", ", assignments);
    }

    private static string[]? PropertyNames(INamedTypeSymbol type, List<INamedTypeSymbol> models, AttributeData[] registrations, bool emitsDefaults, SourceProductionContext context)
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
        foreach (string name in Enumerable.Range(0, models.Count).Select(i => "__xmlInfo" + i).Concat(new[] { "GetTypeInfo", "Default", "get_Default", "__xmlInfoDefault" }))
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

    private static bool HasBase(INamedTypeSymbol type, string name) => type.BaseType?.ToDisplayString() == name;

    private static void AddModel(IAssemblySymbol coreAssembly, INamedTypeSymbol model, List<INamedTypeSymbol> models)
    {
        if (models.Any(t => SymbolEqualityComparer.Default.Equals(t, model))) return;
        models.Add(model);
        foreach (var property in Properties(model).Where(p => GetKind(coreAssembly, p) is not null))
            foreach (var nested in ObjectTypes(property.Type)) AddModel(coreAssembly, nested, models);
    }

    private static bool Validate(IAssemblySymbol coreAssembly, INamedTypeSymbol model, SourceProductionContext context, HashSet<INamedTypeSymbol> validated)
    {
        if (!validated.Add(model)) return true;
        string? reason = null;
        if (model.TypeKind != TypeKind.Class || model.IsAbstract || model.IsGenericType || model.ContainingType is not null || model.DeclaredAccessibility != Accessibility.Public)
            reason = "only public, nonnested, nongeneric concrete classes are supported";
        else if (model.InstanceConstructors.All(c => c.Parameters.Length != 0 || c.DeclaredAccessibility != Accessibility.Public))
            reason = "a public parameterless constructor is required";
        else
        {
            foreach (var member in AllProperties(model).Cast<ISymbol>().Concat(AllFields(model)))
                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                { reason = $"required member '{member.Name}' prevents generated construction"; break; }
            if (reason is null)
                foreach (var property in Properties(model))
                {
                    if (Find(coreAssembly, property, Ignore) is not null)
                    {
                        if (Find(coreAssembly, property, Required) is not null) { reason = $"property '{property.Name}' has conflicting XmlIgnore and XmlRequired attributes"; break; }
                        continue;
                    }
                    if (property.SetMethod?.IsInitOnly == true) { reason = $"property '{property.Name}' is init-only"; break; }
                    if (!ValidateType(coreAssembly, property.Type, context, validated, out reason)) { reason = $"property '{property.Name}': {reason}"; break; }
                }
            if (reason is null) reason = ValidateMappings(coreAssembly, model);
            if (reason is null && GetRootNamespace(coreAssembly, model) == "http://www.w3.org/2000/xmlns/") reason = "root uses a reserved xmlns name or namespace";
            if (reason is null)
            {
                var root = GetRoot(coreAssembly, model);
                try { System.Xml.XmlConvert.VerifyNCName(root); }
                catch (System.Xml.XmlException) { reason = $"root name '{root}' is not a valid XML name"; }
            }
        }
        if (reason is null) return true;
        context.ReportDiagnostic(Diagnostic.Create(UnsupportedModel, model.Locations.FirstOrDefault(), model.ToDisplayString(), reason));
        return false;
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

    private static IEnumerable<IFieldSymbol> AllFields(INamedTypeSymbol model)
    {
        for (var current = model; current is not null; current = current.BaseType)
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                if (!field.IsStatic) yield return field;
    }

    private static bool ValidateType(IAssemblySymbol coreAssembly, ITypeSymbol type, SourceProductionContext context, HashSet<INamedTypeSymbol> validated, out string? reason)
    {
        reason = null;
        if (IsScalar(type)) return true;
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1 || !array.IsSZArray) { reason = $"unsupported array type '{type}'"; return false; }
            return ValidateType(coreAssembly, array.ElementType, context, validated, out reason);
        }
        if (TryCollection(type, out var item, out var unsupported))
            return ValidateType(coreAssembly, item!, context, validated, out reason);
        if (unsupported) { reason = $"unsupported collection type '{type}'"; return false; }
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } named)
        { reason = $"unsupported type '{type}'"; return false; }
        return Validate(coreAssembly, named, context, validated);
    }

    private static bool TryCollection(ITypeSymbol type, out ITypeSymbol? item, out bool unsupported)
    {
        item = null; unsupported = false;
        if (type is not INamedTypeSymbol named) return false;
        var definitions = named.AllInterfaces.Append(named).Where(i => i.IsGenericType).ToArray();
        var dictionary = definitions.FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>");
        if (dictionary is not null)
        {
            if (dictionary.TypeArguments[0].SpecialType != SpecialType.System_String || named.OriginalDefinition.ToDisplayString() is not ("System.Collections.Generic.Dictionary<TKey, TValue>" or "System.Collections.Generic.IDictionary<TKey, TValue>")) { unsupported = true; return false; }
            item = dictionary.TypeArguments[1]; return true;
        }
        var allowed = new[] { "System.Collections.Generic.List<T>", "System.Collections.Generic.IList<T>", "System.Collections.Generic.ICollection<T>", "System.Collections.Generic.IEnumerable<T>", "System.Collections.Generic.IReadOnlyList<T>", "System.Collections.Generic.IReadOnlyCollection<T>" };
        var definition = named.OriginalDefinition.ToDisplayString();
        if (allowed.Contains(definition) && named.TypeArguments.Length == 1) { item = named.TypeArguments[0]; return true; }
        var any = definitions.Any(i => i.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.IEnumerable<T>" or "System.Collections.Generic.ICollection<T>" or "System.Collections.Generic.IList<T>" or "System.Collections.Generic.IReadOnlyList<T>" or "System.Collections.Generic.IReadOnlyCollection<T>" or "System.Collections.Generic.IDictionary<TKey, TValue>" or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");
        unsupported = any || named.AllInterfaces.Any(i => i.ToDisplayString() == "System.Collections.IEnumerable");
        return false;
    }

    private static IEnumerable<INamedTypeSymbol> ObjectTypes(ITypeSymbol type)
    {
        if (IsScalar(type)) yield break;
        if (type is IArrayTypeSymbol array) { foreach (var nested in ObjectTypes(array.ElementType)) yield return nested; yield break; }
        if (TryCollection(type, out var item, out _)) { foreach (var nested in ObjectTypes(item!)) yield return nested; yield break; }
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } named) yield return named;
    }

    private static string? ValidateMappings(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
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
                if (!IsScalar(p.Type)) return $"property '{p.Name}' maps a non-scalar type as Text";
                continue;
            }
            var name = GetMemberName(coreAssembly, p); var ns = GetNamespace(coreAssembly, p);
            try { if (kind != "Text") System.Xml.XmlConvert.VerifyNCName(name); }
            catch (System.Xml.XmlException) { return $"property '{p.Name}' has invalid XML name '{name}'"; }
            if ((kind == "Attribute" && name == "xmlns") || ns == "http://www.w3.org/2000/xmlns/" || (kind == "Attribute" && name == "nil" && ns == "http://www.w3.org/2001/XMLSchema-instance")) return $"property '{p.Name}' uses a reserved XML name or namespace";
            if (kind != "Element" && !IsScalar(p.Type)) return $"property '{p.Name}' maps a non-scalar type as {kind}";
            if (!expanded.Add((name, ns, kind))) return $"duplicate {kind} mapping '{{{ns}}}{name}'";
        }
        if (textCount > 1) return "only one text-mapped property is supported";
        if (textCount > 0 && Properties(model).Any(p => GetKind(coreAssembly, p) == "Element")) return "text and element mappings cannot be combined";
        return null;
    }

    private static bool IsScalar(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte, Rank: 1, IsSZArray: true }) return true;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable) type = nullable.TypeArguments[0];
        if (type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal) return true;
        return type.ToDisplayString() is "System.DateTime" or "System.DateTimeOffset" or "System.TimeSpan" or "System.Guid" or "System.Byte[]" or "System.Uri" or "System.DateOnly" or "System.TimeOnly";
    }

    private static string Generate(IAssemblySymbol coreAssembly, INamedTypeSymbol contextType, List<INamedTypeSymbol> models, string[] names, string defaults)
    {
        var b = new StringBuilder("// <auto-generated/>\n#nullable enable\n");
        var ns = contextType.ContainingNamespace.IsGlobalNamespace ? null : contextType.ContainingNamespace.ToDisplayString();
        if (ns is not null) b.Append("namespace ").Append(ns).AppendLine(";");
        b.Append("partial class ").Append(Escape(contextType.Name)).AppendLine(" {");
        var optionsType = contextType.BaseType!.GetMembers("Options").OfType<IPropertySymbol>().Single().Type;
        bool ownsOptionsConstructor = contextType.InstanceConstructors.Any(c => c.Parameters.Length == 1 &&
            c.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, optionsType));
        // A primary constructor requires this(...), which cannot forward different options to the base.
        bool primaryConstructor = contextType.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null });
        if (!ownsOptionsConstructor && !primaryConstructor)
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
            b.Append("private static readonly global::System.Lazy<").Append(infoType).Append("> __xmlInfo").Append(i).Append(" = new(() => ");
            AppendTypeInfo(b, models[i], coreAssembly);
            b.AppendLine(");");
            b.Append("public ").Append(infoType).Append(' ').Append(Escape(names[i])).Append(" => __xmlInfo").Append(i).AppendLine(".Value;");
        }
        b.AppendLine("public override global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type) {");
        for (var i = 0; i < models.Count; i++)
            b.Append("if (type == typeof(").Append(models[i].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(")) return __xmlInfo").Append(i).AppendLine(".Value;");
        return b.AppendLine("return null; } }").ToString();
    }

    private static void AppendTypeInfo(StringBuilder b, INamedTypeSymbol model, IAssemblySymbol coreAssembly)
    {
        var full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<").Append(full).Append(">(").Append(Literal(GetRoot(coreAssembly, model))).Append(", static () => new ").Append(full).Append("(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {");
        foreach (var p in Properties(model).Where(p => GetKind(coreAssembly, p) is not null))
        {
            var kind = GetKind(coreAssembly, p)!;
            var name = GetMemberName(coreAssembly, p); var nsValue = GetNamespace(coreAssembly, p);
            var pt = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var castType = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
            var prop = Escape(p.Name);
            b.Append("new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo(").Append(Literal(name)).Append(", typeof(").Append(pt).Append("), static o => ((").Append(full).Append(")o).").Append(prop).Append(", ");
            b.Append(p.SetMethod?.DeclaredAccessibility == Accessibility.Public && !p.SetMethod.IsInitOnly ? "static (o,v) => ((" + full + ")o)." + prop + " = (" + castType + ")v!" : "null");
            b.Append(", global::System.Text.Xml.Serialization.Metadata.XmlMemberKind.").Append(kind).Append(", ").Append(Literal(nsValue)).Append(", ").Append(Find(coreAssembly, p, Required) is not null ? "true" : "false").Append(", ")
                .Append((Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture)).AppendLine("),");
        }
        b.Append("}, ").Append(Literal(GetRootNamespace(coreAssembly, model)));
        var unmapped = UnmappedAttribute(model, coreAssembly);
        if (!IsScalar(model) && !TryCollection(model, out _, out var unsupported) && !unsupported)
        {
            var callbacks = new[] { "Serializing", "Serialized", "Deserializing", "Deserialized" }.Select(name =>
            {
                var contract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.IXmlOn" + name);
                return (Name: name, Implemented: model.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, contract)));
            }).ToArray();
            if (callbacks.Any(c => c.Implemented) || unmapped is not null)
                foreach (var callback in callbacks)
                    b.Append(", ").Append(callback.Implemented ? "static o => ((global::System.Text.Xml.Serialization.IXmlOn" + callback.Name + ")o).On" + callback.Name + "()" : "null");
        }
        if (unmapped is not null)
            b.Append(", global::System.Text.Xml.XmlUnmappedMemberHandling.").Append((int)unmapped.ConstructorArguments[0].Value! == 0 ? "Skip" : "Disallow");
        b.Append(")");
    }

    private static AttributeData? UnmappedAttribute(INamedTypeSymbol model, IAssemblySymbol coreAssembly)
    {
        var contract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlUnmappedMemberHandlingAttribute");
        return contract is null ? null : model.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract));
    }

    private static string? GetKind(IAssemblySymbol coreAssembly, IPropertySymbol p)
    {
        if (Find(coreAssembly, p, Ignore) is not null) return null;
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
