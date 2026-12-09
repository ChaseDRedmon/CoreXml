using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace SystemTextXml.Tests;

public class GeneratorCollectionPreservationIdentityTests
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)
        .Select(p => MetadataReference.CreateFromFile(p, MetadataReferenceProperties.Assembly.WithAliases(["global", "framework"])))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location,
            MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]))).ToArray();
    private const string Namespace = "System.Collections.Generic.";

    [Fact]
    public void Collection_preservation_targets_cannot_rebind_to_source_shadows() => Check(new XmlSerializerGenerator(), previous: false);

    // Shared with a finite incoming-generator comparison; fake constructors are never invoked.
    internal static string Check(IIncrementalGenerator generator, bool previous)
    {
        var rows = new List<string>();
        foreach (bool dictionary in new[] { false, true })
        foreach (bool nested in new[] { false, true })
        {
            Run(dictionary, nested, shadow: false, constructible: true, otherArity: false);
            foreach (bool constructible in new[] { true, false })
                Run(dictionary, nested, shadow: true, constructible, otherArity: false);
        }
        foreach (bool dictionary in new[] { false, true }) Run(dictionary, nested: false, shadow: true, constructible: true, otherArity: true);
        string result = string.Join("\n", rows); Console.WriteLine(result); return result;

        void Run(bool dictionary, bool nested, bool shadow, bool constructible, bool otherArity)
        {
            string family = dictionary ? "Dictionary" : "List";
            string label = family + (nested ? "-nested" : "-direct") + (!shadow ? "-genuine" : otherArity ? "-other-arity" : constructible ? "-constructible-shadow" : "-private-constructor-shadow");
            string valueType = dictionary
                ? "framework::System.Collections.Generic.IDictionary<string," + (nested ? "framework::System.Collections.Generic.IReadOnlyList<Payload>" : "Payload") + ">"
                : "framework::System.Collections.Generic.IList<" + (nested ? "framework::System.Collections.Generic.IDictionary<string,framework::System.Collections.Generic.IReadOnlyList<Payload>>" : "Payload") + ">";
            string arity = dictionary ? (otherArity ? "TKey,TValue,TExtra" : "TKey,TValue") : (otherArity ? "T,TExtra" : "T");
            string fake = !shadow ? "" : "namespace System.Collections.Generic { public class " + family + "<" + arity + "> { " +
                (constructible ? "public " : "private ") + family + "() { throw new global::System.InvalidOperationException(\"Must never execute a fixture constructor\"); } } }";
            string modelSource = "extern alias framework; using Values = " + valueType + "; public class Payload { public int Number {get;set;} } public class Model { public Values Value {get;} = null!; } " + fake;
            var modelTree = CSharpSyntaxTree.ParseText(modelSource);
            var contextTree = CSharpSyntaxTree.ParseText("extern alias core; [core::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::System.Text.Xml.Serialization.XmlSerializerContext " + (nested ? ";" : "{}"));
            var input = Input([modelTree, contextTree]);
            var declared = Property(input);
            var framework = Framework(input);
            Assert.True(SymbolEqualityComparer.Default.Equals(declared.OriginalDefinition,
                framework.GetTypeByMetadataName(Namespace + (dictionary ? "IDictionary`2" : "IList`1"))));
            Assert.Equal(new[] { "CS0534" }, Errors(input.GetDiagnostics()));
            Assert.Empty(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var generated = Assert.Single(run.Results); Assert.Null(generated.Exception);
            bool denied = shadow && !otherArity && !previous;
            string[] expected = denied ? ["STXG002"] : [];
            Assert.Equal(expected, run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            Assert.Equal(expected, diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            Assert.All(run.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
            Assert.Equal(denied ? 0 : 1, generated.GeneratedSources.Length);
            Assert.Equal(input.SyntaxTrees, output.SyntaxTrees.Take(input.SyntaxTrees.Length));
            var expectedTypes = Targets(output, Property(output)).ToArray();
            var fakeDefinition = shadow && !otherArity ? output.Assembly.GetTypeByMetadataName(Namespace + family + (dictionary ? "`2" : "`1")) : null;
            var emittedTypes = expectedTypes.Select(t => fakeDefinition is not null && string.Equals(t.Name, family, StringComparison.Ordinal) ? fakeDefinition.Construct(t.TypeArguments.ToArray()) : t).ToArray();
            if (!denied)
            {
                var tree = Assert.Single(generated.GeneratedSources).SyntaxTree;
                var semantic = output.GetSemanticModel(tree);
                var dependencies = tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>()
                    .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal))
                    .SelectMany(a => a.DescendantNodes().OfType<TypeOfExpressionSyntax>()).Select(t => t.Type).ToArray();
                var creations = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                    .Where(m => m.Identifier.ValueText.EndsWith("Collections", StringComparison.Ordinal))
                    .SelectMany(m => m.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()).ToArray();
                Assert.Equal(emittedTypes.Length, dependencies.Length); Assert.Equal(emittedTypes.Length, creations.Length);
                foreach (var type in dependencies.Concat(creations.Select(c => c.Type)))
                {
                    var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(type).Type);
                    var wanted = Assert.Single(emittedTypes, t => string.Equals(t.ToDisplayString(), target.ToDisplayString(), StringComparison.Ordinal));
                    Assert.True(SymbolEqualityComparer.Default.Equals(wanted, target), label + ": generated target identity mismatch");
                }
                if (fakeDefinition is not null)
                {
                    Assert.Contains(emittedTypes, t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, fakeDefinition));
                    Assert.All(emittedTypes.Where(t => string.Equals(t.Name, family, StringComparison.Ordinal)), t => Assert.False(SymbolEqualityComparer.Default.Equals(t.OriginalDefinition,
                        Framework(output).GetTypeByMetadataName(Namespace + family + (dictionary ? "`2" : "`1")))));
                }
                string source = Assert.Single(generated.GeneratedSources).SourceText.ToString();
                if (!shadow || otherArity) rows.Add("genuine-source-sha256 " + label + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))));
            }
            using var pe = new MemoryStream(); var emit = output.Emit(pe);
            int inaccessible = emittedTypes.Count(t => fakeDefinition is not null && SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, fakeDefinition));
            string[] expectedOutput = denied ? ["CS0534"] : shadow && !otherArity && !constructible ? Enumerable.Repeat("CS0122", inaccessible).ToArray() : [];
            Assert.Equal(expectedOutput, Errors(emit.Diagnostics));
            Assert.Empty(emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.Equal(expectedOutput.Length == 0, emit.Success); Assert.Equal(emit.Success, pe.Length != 0);
            RuntimeShape(Input([modelTree]), dictionary);
            rows.Add(label + " input-errors=[CS0534] generator=[" + string.Join(",", expected) + "] output-errors=[" + string.Join(",", expectedOutput) + "] generated=" + generated.GeneratedSources.Length + " runtime=genuine");
        }
    }

    private static string[] Errors(IEnumerable<Diagnostic> diagnostics) => diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ToArray();
    private static INamedTypeSymbol Property(Compilation compilation) => (INamedTypeSymbol)Assert.Single(compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
    private static IAssemblySymbol Framework(Compilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(Assert.Single(References.OfType<PortableExecutableReference>(), r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)))!;
    private static IEnumerable<INamedTypeSymbol> Targets(Compilation compilation, INamedTypeSymbol type)
    {
        bool dictionary = type.TypeArguments.Length == 2;
        var definition = Framework(compilation).GetTypeByMetadataName(Namespace + (dictionary ? "Dictionary`2" : "List`1"))!;
        var item = type.TypeArguments[^1];
        yield return dictionary ? definition.Construct(compilation.GetSpecialType(SpecialType.System_String), item) : definition.Construct(item);
        if (item is INamedTypeSymbol { IsGenericType: true } nested)
            foreach (var target in Targets(compilation, nested)) yield return target;
    }
    private static CSharpCompilation Input(SyntaxTree[] trees) => CSharpCompilation.Create("PreservationProbe", trees, References,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
            specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["CS0436"] = ReportDiagnostic.Suppress }));
    private static void RuntimeShape(CSharpCompilation input, bool dictionary)
    {
        using var pe = new MemoryStream(); var emit = input.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics)); Assert.Empty(emit.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        var load = new AssemblyLoadContext("preservation-shape", isCollectible: true);
        try
        {
            var property = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", throwOnError: true)!.GetProperty("Value")!.PropertyType;
            Assert.Equal(dictionary ? typeof(IDictionary<,>) : typeof(IList<>), property.GetGenericTypeDefinition());
            var inspect = typeof(XmlSerializer).Assembly.GetType("System.Text.Xml.CollectionShape", throwOnError: true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
            var shape = inspect.Invoke(null, [property])!;
            Assert.Equal(property.GetGenericArguments()[^1], shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape));
            Assert.Equal(dictionary, shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape));
        }
        finally { load.Unload(); }
    }
}
