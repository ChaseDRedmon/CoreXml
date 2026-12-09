using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XmlParserAudit;

/// <summary>Declared, externally visible Roslyn symbols; not an ABI contract or XML parity assessment.</summary>
public static class ApiInventory
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private static readonly SymbolDisplayFormat Format = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance | SymbolDisplayGenericsOptions.IncludeTypeConstraints)
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeAccessibility | SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeType |
            SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeConstantValue | SymbolDisplayMemberOptions.IncludeRef)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeExtensionThis)
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static ApiInventoryReport Run(string referenceDirectory)
    {
        var references = Auditor.LoadReferences(referenceDirectory);
        var compilation = CSharpCompilation.Create("ApiInventory", references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
        var assemblies = references.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
            .Where(a => string.Equals(a.Identity.Name, "System.Text.Json", StringComparison.Ordinal)).ToArray();
        if (assemblies.Length != 1) throw new InvalidDataException("Expected exactly one pinned System.Text.Json reference assembly.");
        var surface = Describe(assemblies[0]);
        return new(Auditor.ReferencePack, Auditor.ReferencePack.Files.Single(p => string.Equals(p.Path, "System.Text.Json.dll", StringComparison.Ordinal)),
            new[] { typeof(CSharpCompilation).Assembly.Location, typeof(Compilation).Assembly.Location }
                .Select(p => new SourcePin(Path.GetFileName(p), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))))).ToArray(),
            typeof(CSharpCompilation).Assembly.GetName().Version!.ToString(), surface,
            "Public/protected/protected-internal declarations with visible containing types; associated accessors on owner rows; no inherited duplicates. " +
            "Roslyn display signatures include nullable type annotations, ref forms and constraints; attributes/custom modifiers/ABI and explicit private interface implementations are not inventoried. " +
            "Reference metadata only; no source implementation audit or XML parity claim. Every row remains NotAssessed.");
    }

    public static ApiSurface Describe(IAssemblySymbol assembly)
    {
        var entries = new List<ApiEntry>();
        VisitNamespace(assembly.GlobalNamespace);
        var ordered = entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
        if (ordered.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count() != ordered.Length)
            throw new InvalidDataException("Duplicate API documentation IDs.");
        var forwarded = assembly.GetForwardedTypes().Select(type =>
        {
            if (type.TypeKind == TypeKind.Error || SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, assembly))
                throw new InvalidDataException("Unresolved or self-targeting type forwarder.");
            return new ApiForwarder(Id(type), type.ContainingAssembly.Identity.ToString());
        }).OrderBy(f => f.Id, StringComparer.Ordinal).ToArray();
        if (forwarded.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != forwarded.Length || forwarded.Any(f => ordered.Any(e => string.Equals(e.Id, f.Id, StringComparison.Ordinal))))
            throw new InvalidDataException("Duplicate or declared-and-forwarded type ID.");
        return new(assembly.Identity.ToString(), ordered, forwarded);

        void VisitNamespace(INamespaceSymbol space)
        {
            foreach (var child in space.GetNamespaceMembers()) VisitNamespace(child);
            foreach (var type in space.GetTypeMembers()) VisitType(type);
        }
        void VisitType(INamedTypeSymbol type)
        {
            if (!Visible(type) || !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, assembly)) return;
            Add(type);
            foreach (var member in type.GetMembers())
            {
                if (member is INamedTypeSymbol nested) VisitType(nested);
                else if (Visible(member) && member is not IMethodSymbol { AssociatedSymbol: not null }) Add(member);
            }
        }
        void Add(ISymbol symbol)
        {
            var type = symbol as INamedTypeSymbol;
            var accessors = symbol switch
            {
                IPropertySymbol p => new[] { p.GetMethod, p.SetMethod },
                IEventSymbol e => new[] { e.AddMethod, e.RemoveMethod, e.RaiseMethod },
                _ => Array.Empty<IMethodSymbol?>()
            };
            var field = symbol as IFieldSymbol;
            entries.Add(new(Id(symbol), symbol.Kind.ToString(), symbol.DeclaredAccessibility.ToString(), symbol.ToDisplayString(Format),
                type?.BaseType?.ToDisplayString(Format), type?.Interfaces.Select(i => i.ToDisplayString(Format)).Order(StringComparer.Ordinal).ToArray() ?? [],
                accessors.OfType<IMethodSymbol>().Select(a => a.MethodKind + ":" + a.DeclaredAccessibility).Order(StringComparer.Ordinal).ToArray(),
                field?.HasConstantValue == true, field?.HasConstantValue == true && field.ConstantValue is not null ? Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture) : null,
                "NotAssessed"));
        }
    }

    private static bool Visible(ISymbol symbol) => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
    private static string Id(ISymbol symbol) => symbol.GetDocumentationCommentId() is { Length: > 0 } id ? id
        : throw new InvalidDataException($"No documentation ID for API symbol '{symbol.Name}'.");

    public static string CheckOutputPath(string referenceDirectory, string reportPath)
    {
        string full = Path.GetFullPath(reportPath);
        string packRoot = Path.GetFullPath(Path.Combine(referenceDirectory, "..", ".."));
        if (Auditor.IsWithin(packRoot, full)) throw new ArgumentException("The inventory report must be outside the reference pack.");
        return full;
    }

    public static ApiInventoryReport Write(string referenceDirectory, string reportPath)
    {
        string full = CheckOutputPath(referenceDirectory, reportPath);
        var report = Run(referenceDirectory);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, s_indentedJson);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using (var output = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes);
        return report;
    }
}

public sealed record ApiEntry(string Id, string Kind, string Accessibility, string Signature, string? BaseType,
    string[] Interfaces, string[] Accessors, bool HasConstantValue, string? ConstantValue, string ParityAssessment);
public sealed record ApiForwarder(string Id, string DestinationAssembly);
public sealed record ApiSurface(string AssemblyIdentity, ApiEntry[] Entries, ApiForwarder[] ForwardedTypes);
public sealed record ApiInventoryReport(ReferencePackPins References, SourcePin TargetReference, SourcePin[] CompilerAssemblies,
    string CompilerVersion, ApiSurface Surface, string Profile);
