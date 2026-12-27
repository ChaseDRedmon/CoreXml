using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class EntryConsumerFixtureBindingTests
{
    private static readonly string CorePath = typeof(XmlSerializerContext).Assembly.Location;
    private static readonly MetadataReference Core = ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(CorePath))
        .WithAliases(["global", "core"]);
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.WithCore(Core);

    [Test]
    public void Maintained_consumer_fixtures_bind_to_the_expected_owners()
    {
        using var manifest = JsonDocument.Parse(Resource("EntryIdentity.expected.json"));
        var cases = manifest.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        cases.Length.ShouldBe(21);
        cases.Select(item => item.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count().ShouldBe(cases.Length);

        var selected = cases.Where(item => new[] {
            "source-registration", "foreign-registration", "source-settings", "foreign-settings",
            "source-base", "foreign-base", "source-mixed-settings", "foreign-mixed-settings",
            "genuine-alias", "genuine-fqn"
        }.Contains(item.GetProperty("name").GetString(), StringComparer.Ordinal)).ToArray();
        selected.Length.ShouldBe(10);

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
                emitted.Success.ShouldBeTrue(string.Join(Environment.NewLine, emitted.Diagnostics));
                emitted.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
                foreignReference = MetadataReference.CreateFromImage(pe.ToArray(),
                    MetadataReferenceProperties.Assembly.WithAliases(["foreign"]));
                refs = refs.Append(foreignReference);
            }

            var compilation = CSharpCompilation.Create("Consumer", trees, refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray();
            errors.ShouldBe(name.Contains("mixed-settings", StringComparison.Ordinal) || name is "genuine-alias" or "genuine-fqn" ? new[] { "CS0534" } : []);
            int expectedWarnings = name.StartsWith("source-", StringComparison.Ordinal) ? 1 : 0;
            var warnings = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            warnings.Length.ShouldBe(expectedWarnings);
            warnings.ShouldAllMatch(diagnostic => diagnostic.Id.ShouldBe("CS0436"));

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
                    SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly).ShouldBeTrue();
                    SymbolEqualityComparer.Default.Equals(coreAssembly, context.BaseType!.ContainingAssembly).ShouldBeTrue();
                }
            }
            else
            {
                var context = compilation.GetTypeByMetadataName("Context")!;
                AssertContract(context.BaseType!, expectedOwner);
                SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly).ShouldBeTrue();
            }

            void AssertContract(INamedTypeSymbol actual, IAssemblySymbol owner)
            {
                var genuineContract = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization." + actual.Name)!;
                genuineContract.ShouldNotBeNull(); actual.ToDisplayString().ShouldBe(genuineContract.ToDisplayString());
                SymbolEqualityComparer.Default.Equals(owner, actual.ContainingAssembly).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(actual, genuineContract).ShouldBe(SymbolEqualityComparer.Default.Equals(owner, coreAssembly));
            }

            if (name is "genuine-alias" or "genuine-fqn")
            {
                var context = compilation.GetTypeByMetadataName("Context")!;
                SymbolEqualityComparer.Default.Equals(coreAssembly, context.BaseType!.ContainingAssembly).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSerializableAttribute").ContainingAssembly).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(coreAssembly, AttributeClass(context, "XmlSourceGenerationOptionsAttribute").ContainingAssembly).ShouldBeTrue();
            }
        }
    }

    private static INamedTypeSymbol AttributeClass(INamedTypeSymbol type, string name) =>
        type.GetAttributes().Where(attribute => string.Equals(attribute.AttributeClass?.Name, name, StringComparison.Ordinal)).ShouldHaveSingleItem().AttributeClass!;

    private static string Resource(string name)
    {
        using var stream = typeof(EntryConsumerFixtureBindingTests).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
