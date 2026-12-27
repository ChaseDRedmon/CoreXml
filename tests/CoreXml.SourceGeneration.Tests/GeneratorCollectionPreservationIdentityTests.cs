using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class GeneratorCollectionPreservationIdentityTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References =
        [.. CoreXml.TestSupport.RoslynTestReferences.WithoutCore.Select(r => ((PortableExecutableReference)r).WithAliases(["global", "framework"])),
         ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerContext).Assembly.Location)).WithAliases(["global", "core"])];
    private const string Namespace = "System.Collections.Generic.";

    [Test]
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
            var contextTree = CSharpSyntaxTree.ParseText("extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext " + (nested ? ";" : "{}"));
            var input = Input([modelTree, contextTree]);
            var declared = Property(input);
            var framework = Framework(input);
            SymbolEqualityComparer.Default.Equals(declared.OriginalDefinition,
                framework.GetTypeByMetadataName(Namespace + (dictionary ? "IDictionary`2" : "IList`1"))).ShouldBeTrue();
            Errors(input.GetDiagnostics()).ShouldBe(new[] { "CS0534" });
            input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty();
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var generated = run.Results.ShouldHaveSingleItem(); generated.Exception.ShouldBeNull();
            bool denied = shadow && !otherArity && !previous;
            string[] expected = denied ? ["CXMLG002"] : [];
            NUnit.Framework.Assert.That(run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            NUnit.Framework.Assert.That(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            run.Diagnostics.ShouldAllMatch(d => d.Severity.ShouldBe(DiagnosticSeverity.Error));
            generated.GeneratedSources.Length.ShouldBe(denied ? 0 : 1);
            output.SyntaxTrees.Take(input.SyntaxTrees.Length).ShouldBe(input.SyntaxTrees);
            var expectedTypes = Targets(output, Property(output)).ToArray();
            var fakeDefinition = shadow && !otherArity ? output.Assembly.GetTypeByMetadataName(Namespace + family + (dictionary ? "`2" : "`1")) : null;
            var emittedTypes = expectedTypes.Select(t => fakeDefinition is not null && string.Equals(t.Name, family, StringComparison.Ordinal) ? fakeDefinition.Construct(t.TypeArguments.ToArray()) : t).ToArray();
            if (!denied)
            {
                var tree = generated.GeneratedSources.ShouldHaveSingleItem().SyntaxTree;
                var semantic = output.GetSemanticModel(tree);
                var dependencies = tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>()
                    .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal))
                    .SelectMany(a => a.DescendantNodes().OfType<TypeOfExpressionSyntax>()).Select(t => t.Type).ToArray();
                var creations = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                    .Where(m => m.Identifier.ValueText.EndsWith("Collections", StringComparison.Ordinal))
                    .SelectMany(m => m.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()).ToArray();
                dependencies.Length.ShouldBe(emittedTypes.Length); creations.Length.ShouldBe(emittedTypes.Length);
                foreach (var type in dependencies.Concat(creations.Select(c => c.Type)))
                {
                    var target = semantic.GetTypeInfo(type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                    var wanted = emittedTypes.Where(t => string.Equals(t.ToDisplayString(), target.ToDisplayString(), StringComparison.Ordinal)).ShouldHaveSingleItem();
                    SymbolEqualityComparer.Default.Equals(wanted, target).ShouldBeTrue(label + ": generated target identity mismatch");
                }
                if (fakeDefinition is not null)
                {
                    emittedTypes.Any(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, fakeDefinition)).ShouldBeTrue();
                    emittedTypes.Where(t => string.Equals(t.Name, family, StringComparison.Ordinal)).ShouldAllMatch(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition,
                        Framework(output).GetTypeByMetadataName(Namespace + family + (dictionary ? "`2" : "`1"))).ShouldBeFalse());
                }
                string source = generated.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                if (!shadow || otherArity) rows.Add("genuine-source-sha256 " + label + "=" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))));
            }
            using var pe = new MemoryStream(); var emit = output.Emit(pe);
            int inaccessible = emittedTypes.Count(t => fakeDefinition is not null && SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, fakeDefinition));
            string[] expectedOutput = denied ? ["CS0534"] : shadow && !otherArity && !constructible ? Enumerable.Repeat("CS0122", inaccessible).ToArray() : [];
            Errors(emit.Diagnostics).ShouldBe(expectedOutput);
            emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty();
            emit.Success.ShouldBe(expectedOutput.Length == 0); (pe.Length != 0).ShouldBe(emit.Success);
            RuntimeShape(Input([modelTree]), dictionary);
            rows.Add(label + " input-errors=[CS0534] generator=[" + string.Join(",", expected) + "] output-errors=[" + string.Join(",", expectedOutput) + "] generated=" + generated.GeneratedSources.Length + " runtime=genuine");
        }
    }

    private static string[] Errors(IEnumerable<Diagnostic> diagnostics) => diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ToArray();
    private static INamedTypeSymbol Property(Compilation compilation) => (INamedTypeSymbol)compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;
    private static IAssemblySymbol Framework(Compilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(References.OfType<PortableExecutableReference>().Where(r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)).ShouldHaveSingleItem())!;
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
        emit.Success.ShouldBeTrue(string.Join("\n", emit.Diagnostics)); emit.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
        var load = new AssemblyLoadContext("preservation-shape", isCollectible: true);
        try
        {
            var property = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", throwOnError: true)!.GetProperty("Value")!.PropertyType;
            property.GetGenericTypeDefinition().ShouldBe(dictionary ? typeof(IDictionary<,>) : typeof(IList<>));
            var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", throwOnError: true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
            var shape = inspect.Invoke(null, [property])!;
            shape.GetType().GetProperty("ItemType", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape).ShouldBe(property.GetGenericArguments()[^1]);
            shape.GetType().GetProperty("IsDictionary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shape).ShouldBe(dictionary);
        }
        finally { load.Unload(); }
    }
}
