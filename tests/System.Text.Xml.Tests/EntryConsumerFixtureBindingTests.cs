using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public class EntryConsumerFixtureBindingTests
{
    private static readonly string CorePath = typeof(XmlSerializerContext).Assembly.Location;
    private static readonly MetadataReference Core = MetadataReference.CreateFromFile(CorePath,
        MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]));
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(path => !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path), Path.GetFullPath(CorePath)))
        .Distinct(StringComparer.Ordinal)
        .Select(path => MetadataReference.CreateFromFile(path)).Append(Core).ToArray();

    [Fact]
    public void Maintained_consumer_fixtures_bind_to_the_expected_owners()
    {
        using var manifest = JsonDocument.Parse(Resource("EntryIdentity.expected.json"));
        var cases = manifest.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(21, cases.Length);
        Assert.Equal(cases.Length, cases.Select(item => item.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count());

        var selected = cases.Where(item => new[] {
            "source-registration", "foreign-registration", "source-settings", "foreign-settings",
            "source-base", "foreign-base", "source-mixed-settings", "foreign-mixed-settings",
            "genuine-alias", "genuine-fqn"
        }.Contains(item.GetProperty("name").GetString(), StringComparer.Ordinal)).ToArray();
        Assert.Equal(10, selected.Length);

        var syntax = new[] { "EntryIdentity.Consumer.cs", "EntryIdentity.Lookalikes.cs" }
            .Select(name => (name, text: Resource(name))).ToArray();
        foreach (var item in selected)
        {
            string name = item.GetProperty("name").GetString()!;
            var defines = item.GetProperty("defines").EnumerateArray().Select(value => value.GetString()!).ToList();
            bool genuine = string.Equals(item.GetProperty("core").GetString(), "real", StringComparison.Ordinal);
            if (genuine) defines.Add("HAS_CORE");
            var trees = syntax.Select(source => CSharpSyntaxTree.ParseText(source.text,
                new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: defines), source.name)).ToArray();
            var refs = References.AsEnumerable();
            PortableExecutableReference? foreignReference = null;
            if (item.GetProperty("refs").EnumerateArray().Any(value => string.Equals(value.GetString(), "foreign", StringComparison.Ordinal)))
            {
                var foreignTree = CSharpSyntaxTree.ParseText(syntax[1].text,
                    new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: ["HAS_CORE", "FOREIGN_CONTRACTS"]), syntax[1].name);
                var foreignCompilation = CSharpCompilation.Create("ForeignContracts", [foreignTree], References,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
                using var pe = new MemoryStream();
                var emitted = foreignCompilation.Emit(pe);
                Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
                Assert.Empty(emitted.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                foreignReference = MetadataReference.CreateFromImage(pe.ToArray(),
                    MetadataReferenceProperties.Assembly.WithAliases(["foreign"]));
                refs = refs.Append(foreignReference);
            }

            var compilation = CSharpCompilation.Create("Consumer", trees, refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray();
            Assert.Equal(name.Contains("mixed-settings", StringComparison.Ordinal) || name is "genuine-alias" or "genuine-fqn" ? new[] { "CS0534" } : [], errors);
            int expectedWarnings = name.StartsWith("source-", StringComparison.Ordinal) ? 1 : 0;
            var warnings = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            Assert.Equal(expectedWarnings, warnings.Length);
            Assert.All(warnings, diagnostic => Assert.Equal("CS0436", diagnostic.Id));

            var coreAssembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(Core)!;
            bool sourceOwned = name.StartsWith("source-", StringComparison.Ordinal);
            IAssemblySymbol expectedOwner = sourceOwned ? compilation.Assembly : name.StartsWith("foreign-", StringComparison.Ordinal)
                ? (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(foreignReference!)! : coreAssembly;
            if (name.Contains("registration", StringComparison.Ordinal))
                AssertContract(AttributeClass(compilation.GetTypeByMetadataName("Marked")!, "XmlSerializableAttribute"), expectedOwner);
            else if (name.Contains("settings", StringComparison.Ordinal))
            {
                var context = compilation.GetTypeByMetadataName(name.Contains("mixed-settings", StringComparison.Ordinal) ? "Context" : "Marked")!;
                AssertContract(AttributeClass(context, "XmlSourceGenerationOptionsAttribute"), expectedOwner);
                if (name.Contains("mixed-settings", StringComparison.Ordinal))
                {
                    Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly));
                    Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, context.BaseType!.ContainingAssembly));
                }
            }
            else
            {
                var context = compilation.GetTypeByMetadataName("Context")!;
                AssertContract(context.BaseType!, expectedOwner);
                Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly));
            }

            void AssertContract(INamedTypeSymbol actual, IAssemblySymbol owner)
            {
                var genuineContract = coreAssembly.GetTypeByMetadataName("System.Text.Xml.Serialization." + actual.Name)!;
                Assert.NotNull(genuineContract); Assert.Equal(genuineContract.ToDisplayString(), actual.ToDisplayString());
                Assert.True(SymbolEqualityComparer.Default.Equals(owner, actual.ContainingAssembly));
                Assert.Equal(SymbolEqualityComparer.Default.Equals(owner, coreAssembly), SymbolEqualityComparer.Default.Equals(actual, genuineContract));
            }

            if (name is "genuine-alias" or "genuine-fqn")
            {
                var context = compilation.GetTypeByMetadataName("Context")!;
                Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, context.BaseType!.ContainingAssembly));
                Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly));
                Assert.True(SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSourceGenerationOptionsAttribute").ContainingAssembly));
            }
        }
    }

    private static INamedTypeSymbol AttributeClass(INamedTypeSymbol type, string name) =>
        Assert.Single(type.GetAttributes().Where(attribute => string.Equals(attribute.AttributeClass?.Name, name, StringComparison.Ordinal))).AttributeClass!;

    private static string Resource(string name)
    {
        using var stream = typeof(EntryConsumerFixtureBindingTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
