using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SystemTextXml.Tests;

public class GeneratorCollectionIdentityTests
{
    private static readonly MetadataReference Core = MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location,
        MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]));
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => p != typeof(XmlSerializerContext).Assembly.Location).Distinct(StringComparer.Ordinal)
        .Select(p => MetadataReference.CreateFromFile(p, MetadataReferenceProperties.Assembly.WithAliases(["global", "framework"])))
        .Append(Core).ToArray();
    private const string Registration = "extern alias core; [core::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::System.Text.Xml.Serialization.XmlSerializerContext {}";
    private const string Payload = "public class Payload { public int Number {get;set;} }";
    private const string Namespace = "System.Collections.Generic.";

    [Fact]
    public void Collection_definitions_match_Core_dependency_symbols_not_display_names()
    {
        Check(new XmlSerializerGenerator(), legacy: false);
        var value = new CollectionIdentityModel { Items = [new() { Number = 7 }], Map = new() { ["key"] = [new() { Number = 11 }] } };
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(CollectionIdentityModel))!;
        var manual = new XmlTypeInfo(typeof(CollectionIdentityModel), reflection.RootName.Name, static () => new CollectionIdentityModel(), reflection.Properties, reflection.RootName.Namespace);
        var generated = CollectionIdentityContext.Default.CollectionIdentityModel;
        var wires = new[] { reflection, manual, generated }.Select(info => XmlSerializer.Serialize(value, new XmlSerializerOptions(), info)).ToArray();
        Assert.Equal(wires[0], wires[1]); Assert.Equal(wires[0], wires[2]);
        foreach (var info in new[] { reflection, manual, generated })
        {
            var copy = Assert.IsType<CollectionIdentityModel>(XmlSerializer.Deserialize(wires[0], new XmlSerializerOptions(), info));
            Assert.Equal(7, Assert.Single(copy.Items).Number); Assert.Equal(11, Assert.Single(copy.Map["key"]).Number);
        }
    }

    [Fact]
    public void Current_ConcurrentQueue_definitions_and_closed_Enqueue_roots_bind_to_genuine_symbols()
    {
        const string concurrentNamespace = "System.Collections.Concurrent.";
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Concurrent.ConcurrentQueue<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : "global::System.Collections.Concurrent.ConcurrentQueue<Payload>") + " Value {get;set;} = null!; public global::System.Collections.Concurrent.ConcurrentQueue<int> Numbers {get;set;} = null!; }", true);
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var queue = output.GetTypeByMetadataName("System.Collections.Concurrent.ConcurrentQueue`1")!;
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition));
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                var call = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                var enqueue = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("Enqueue", enqueue.Name); Assert.True(enqueue.ReturnsVoid);
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, enqueue.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(enqueue.Parameters).Type));
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && s == "Enqueue").ToArray();
            Assert.Equal(2, attributes.Length);
            foreach (var attribute in attributes)
            {
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol).ContainingType.ToDisplayString());
                var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                Assert.True(SymbolEqualityComparer.Default.Equals(queue, Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(typeOf.Type).Type).OriginalDefinition));
            }
            generated.Add(tree.ToString());
        }
        Assert.Equal(generated[0], generated[1]);
        const string definition = "namespace System.Collections.Concurrent { public interface ConcurrentQueue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignConcurrentQueue");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + concurrentNamespace + "ConcurrentQueue<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(concurrentNamespace + "ConcurrentQueue`1")));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => r.FilePath == typeof(ConcurrentQueue<>).Assembly.Location);
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(concurrentNamespace + "ConcurrentQueue`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => requested.Name == "ForeignConcurrentQueue" ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Concurrent { public interface ConcurrentQueue<T> {} }", "UnusedConcurrentQueue");
        Generate(Payload + "public class Model { public global::System.Collections.Concurrent.ConcurrentQueue<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Concurrent { public class ConcurrentQueue<T> {} } public class Model { public framework::System.Collections.Concurrent.ConcurrentQueue<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Concurrent.ConcurrentQueue<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentStack<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Concurrent.ConcurrentQueue<int>");

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("STXG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    // Shared with the finite archived-generator probe. Only our compiler-emitted, interface-only fixture
    // models are loaded for runtime shape inspection; no foreign implementation methods are invoked.
    internal static string Check(IIncrementalGenerator generator, bool legacy)
    {
        var rows = new List<string>();
        string[] families = ["List", "IList", "ICollection", "IEnumerable", "IReadOnlyList", "IReadOnlyCollection", "Dictionary", "IDictionary"];
        foreach (string family in families)
        foreach (bool metadata in new[] { false, true })
        {
            bool dictionary = family.Contains("Dictionary", StringComparison.Ordinal);
            string definitions = dictionary
                ? "namespace System.Collections.Generic { public interface IDictionary<TKey,TValue> : framework::System.Collections.Generic.IEnumerable<TValue> {} public interface Dictionary<TKey,TValue> : IDictionary<TKey,TValue> {} }"
                : "namespace System.Collections.Generic { public interface " + family + "<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
            var foreign = Foreign("extern alias framework; " + definitions);
            var references = metadata ? References.Append(foreign.Reference) : References.AsEnumerable();
            string arguments = dictionary ? "string,Payload" : "Payload";
            string models = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + family + "<" + arguments + "> Value {get;} = null!; }" + (metadata ? "" : definitions);
            var input = Input(models, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
            var property = Assert.Single(input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>());
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(property.Type).OriginalDefinition;
            string name = Namespace + family + (dictionary ? "`2" : "`1");
            var owner = metadata ? (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(foreign.Reference)! : input.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(name)));
            var framework = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(References.OfType<PortableExecutableReference>()
                .Single(r => r.FilePath == typeof(List<>).Assembly.Location))!;
            var genuine = framework.GetTypeByMetadataName(name)!;
            Assert.NotNull(genuine); Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString());
            Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            if (dictionary)
            {
                var contract = family == "IDictionary" ? bound : Assert.Single(bound.AllInterfaces, i => i.MetadataName == "IDictionary`2");
                Assert.Contains(contract.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            }
            string source = Run((metadata ? "metadata-" : "source-") + family, input, legacy ? [] : ["STXG002"], legacy ? 1 : 0,
                legacy && !metadata && (family is "List" or "Dictionary" or "IDictionary") ? ["CS0144"] : null);
            if (legacy)
            {
                Assert.Contains("typeof(global::Payload)", source);
                Assert.Contains(dictionary ? "Dictionary<string, global::Payload>" : "List<global::Payload>", source);
                Assert.Contains("__xmlInfo0Collections", source);
            }
            else Assert.Equal("", source);
            var runtime = Input(models, references); using var pe = new MemoryStream(); EmitClean(runtime, pe);
            var load = new AssemblyLoadContext("collection-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => requested.Name == "ForeignCollections" ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var type = assembly.GetType("Model", throwOnError: true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("System.Text.Xml.CollectionShape", throwOnError: true)!
                    .GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
                rows.Add((metadata ? "metadata-" : "source-") + family + " runtime=unsupported");
            }
            finally { load.Unload(); }
        }
        foreach (string family in families)
        {
            bool dictionary = family.Contains("Dictionary", StringComparison.Ordinal);
            string model = "using Values = global::" + Namespace + family + (dictionary ? "<string,Payload>;" : "<Payload>;") + Payload +
                "public class Model { public Values Value {get;set;} = null!; }";
            string source = Run("genuine-alias-" + family, Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), [], 1);
            Assert.Contains("typeof(global::Payload)", source);
            Preservation(source, [dictionary ? "global::System.Collections.Generic.Dictionary<string, global::Payload>" : "global::System.Collections.Generic.List<global::Payload>"]);
            rows.Add("genuine-source-sha256 genuine-alias-" + family + "=" + Hash(source));
        }
        string nested = Run("genuine-nested-fqn", Input(Payload + "public class Model { public global::System.Collections.Generic.List<global::System.Collections.Generic.Dictionary<string,global::System.Collections.Generic.IReadOnlyList<Payload>>> Value {get;set;} = null!; }")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), [], 1);
        Preservation(nested, ["global::System.Collections.Generic.List<global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.IReadOnlyList<global::Payload>>>",
            "global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.IReadOnlyList<global::Payload>>", "global::System.Collections.Generic.List<global::Payload>"]);
        Assert.Contains("typeof(global::Payload)", nested);
        rows.Add("genuine-source-sha256 genuine-nested-fqn=" + Hash(nested));
        foreach (string type in new[] { "HashSet<Payload>", "Queue<Payload>", "Dictionary<int,Payload>", "IReadOnlyDictionary<string,Payload>" })
            Run("unsupported-" + type, Input("using System.Collections.Generic; " + Payload + "public class Model { public " + type + " Value {get;set;} = null!; }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), type == "IReadOnlyDictionary<string,Payload>" ? ["STXG002"] : ["STXG002", "STXG002"], 0);
        var ordinary = Foreign("namespace System.Collections.Generic { public interface IDictionary<TKey,TValue> {} }");
        Run("misleading-ordinary-model", Input("extern alias foreign; public class Model : foreign::System.Collections.Generic.IDictionary<int,object> { public int Value {get;set;} }", References.Append(ordinary.Reference))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), [], 1);
        if (!legacy)
        {
            var duplicateList = Foreign("namespace System.Collections.Generic { public class List<T> {} }", "UnusedCollections");
            Run("unused-foreign-definition-denies-genuine", Input(Payload + "public class Model { public global::System.Collections.Generic.List<Payload> Value {get;set;} = null!; }", References.Append(duplicateList.Reference))
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["STXG002", "STXG002"], 0);
            // Probe the private selection rule with small consumer-reference graphs, not a fake Core API.
            var method = typeof(XmlSerializerGenerator).GetMethod("IsFrameworkType", BindingFlags.NonPublic | BindingFlags.Static)!;
            var a = Foreign("namespace Proof { public class Definition {} }", "ProofA");
            var b = Foreign("namespace Proof { public class Definition {} }", "ProofB");
            var single = Input("public class Anchor {}", References.Append(a.Reference));
            var candidate = ((IAssemblySymbol)single.GetAssemblyOrModuleSymbol(a.Reference)!).GetTypeByMetadataName("Proof.Definition")!;
            bool Matches(CSharpCompilation anchor, INamedTypeSymbol target) => (bool)method.Invoke(null, [anchor.SourceModule, target, "Proof.Definition"])!;
            Assert.True(Matches(single, candidate)); Assert.False(Matches(Input("public class Anchor {}"), candidate));
            var ambiguous = Input("public class Anchor {}", References.Append(a.Reference).Append(b.Reference));
            Assert.False(Matches(ambiguous, ((IAssemblySymbol)ambiguous.GetAssemblyOrModuleSymbol(a.Reference)!).GetTypeByMetadataName("Proof.Definition")!));
            var forwarder = Foreign("extern alias foreign; [assembly:global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(foreign::Proof.Definition))]", "ProofFacade", References.Append(a.Reference));
            var forwarded = Input("public class Anchor {}", References.Append(a.Reference).Append(forwarder.Reference));
            var facade = (IAssemblySymbol)forwarded.GetAssemblyOrModuleSymbol(forwarder.Reference)!;
            Assert.Null(facade.GetTypeByMetadataName("Proof.Definition")); Assert.NotNull(facade.ResolveForwardedType("Proof.Definition"));
            Assert.True(Matches(forwarded, ((IAssemblySymbol)forwarded.GetAssemblyOrModuleSymbol(a.Reference)!).GetTypeByMetadataName("Proof.Definition")!));
            var missingTarget = Input("public class Anchor {}", References.Append(forwarder.Reference));
            Assert.False(Matches(missingTarget, candidate));
            rows.Add("dependency-policy=unique/missing/ambiguous/duplicate-forwarder/missing-forward-target");
        }
        string result = string.Join("\n", rows); Console.WriteLine(result); return result;

        string Run(string label, CSharpCompilation input, string[] expected, int generated, string[]? expectedOutputErrors = null)
        {
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order());
            Assert.Empty(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var item = Assert.Single(run.Results); Assert.Null(item.Exception);
            Assert.Equal(expected.Order(), run.Diagnostics.Select(d => d.Id).Order()); Assert.Equal(expected.Order(), diagnostics.Select(d => d.Id).Order());
            Assert.All(run.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity)); Assert.Equal(generated, item.GeneratedSources.Length);
            Assert.Equal(input.SyntaxTrees, output.SyntaxTrees.Take(input.SyntaxTrees.Count()));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            expectedOutputErrors ??= generated == 0 ? ["CS0534"] : [];
            Assert.Equal(expectedOutputErrors.Order(), emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order());
            Assert.Equal(expectedOutputErrors.Length == 0, emitted.Success); Assert.Equal(emitted.Success, pe.Length != 0);
            rows.Add(label + " input-errors=[CS0534] generators=[" + string.Join(",", expected) + "] output=" + emitted.Success + " output-errors=[" + string.Join(",", expectedOutputErrors) + "]");
            return string.Join("\n", item.GeneratedSources.Select(s => s.SourceText.ToString()));
        }
    }

    private static string Hash(string source) => Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(source)));
    private static void Preservation(string source, string[] concrete)
    {
        Assert.Equal(concrete.Select(t => "new " + t + "();").Order(), source.Split('\n').Where(l => l.StartsWith("new global::System.Collections.Generic.", StringComparison.Ordinal)).Order());
        Assert.Equal(concrete.Select(t => "[global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(" + t + "))]").Order(),
            source.Split('\n').Where(l => l.Contains("DynamicallyAccessedMemberTypes.PublicParameterlessConstructor", StringComparison.Ordinal)).Order());
        Assert.Contains("private static void __xmlInfo0Collections() {", source);
    }
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null, string name = "CollectionProbe") =>
        CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // Source-owned framework-name fixtures intentionally shadow metadata, but must bind explicitly above.
                specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic> { ["CS0436"] = ReportDiagnostic.Suppress }));
    private static void EmitClean(CSharpCompilation input, Stream pe)
    {
        var result = input.Emit(pe); Assert.True(result.Success, string.Join("\n", result.Diagnostics)); Assert.NotEqual(0, pe.Length);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
    private static (PortableExecutableReference Reference, byte[] Pe) Foreign(string source, string name = "ForeignCollections", IEnumerable<MetadataReference>? references = null)
    {
        using var pe = new MemoryStream(); EmitClean(Input(source, references, name), pe); byte[] bytes = pe.ToArray();
        return (MetadataReference.CreateFromImage(ImmutableArray.Create(bytes), MetadataReferenceProperties.Assembly.WithAliases(["foreign"])), bytes);
    }
}

public class CollectionIdentityPayload { public int Number { get; set; } }
public class CollectionIdentityModel
{
    public IList<CollectionIdentityPayload> Items { get; set; } = [];
    public Dictionary<string, List<CollectionIdentityPayload>> Map { get; set; } = [];
}
[XmlSerializable(typeof(CollectionIdentityModel))]
public partial class CollectionIdentityContext : XmlSerializerContext { }
