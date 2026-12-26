using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CoreXml.Tests;

public partial class GeneratorCollectionIdentityTests
{
    [Fact]
    public void Current_SortedList_identity_preserves_five_exact_closed_constructors_without_mutator_edges()
    {
        const string family = "System.Collections.Generic.SortedList`2";
        const string sorted = "global::System.Collections.Generic.SortedList";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        const string fake = "namespace System.Collections.Generic { public interface SortedList<TKey,TValue> : framework::System.Collections.Generic.IEnumerable<TValue> {} }";
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = " + sorted + "<string,int>;" : "") + leaf +
                "public class Model { public " + (alias ? "Values" : sorted + "<string,int>") + " Value {get;set;} = null!;" +
                "public " + sorted + "<string,string?> Text {get;set;} = null!;" +
                "public " + sorted + "<string,int?> Nullable {get;set;} = null!;" +
                "public " + sorted + "<string,Leaf> Leaves {get;set;} = null!;" +
                "public " + sorted + "<string," + sorted + "<string,int>> Nested {get;set;} = null!; }", true);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var definition = Framework(output).GetTypeByMetadataName(family)!;
            var properties = output.GetTypeByMetadataName("Model")!.GetMembers().OfType<IPropertySymbol>().ToArray();
            var expected = properties.Select(p => Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type)).ToArray();
            Assert.Equal(5, expected.Length);
            Assert.All(expected, t => Assert.True(SymbolEqualityComparer.Default.Equals(definition, t.OriginalDefinition)));
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(),
                m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.Empty(helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>());
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(5, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.Contains(expected, t => SymbolEqualityComparer.Default.Equals(t, ctor.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(definition, ctor.ContainingType.OriginalDefinition));
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, dependencies.Length);
            Assert.Single(dependencies, a => a.ArgumentList!.Arguments.Count == 1 &&
                string.Equals(semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value as string, "__xmlInfo0Collections", StringComparison.Ordinal));
            foreach (var attribute in dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2))
            {
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute",
                    Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol).ContainingType.ToDisplayString());
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor,
                    semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                Assert.Contains(expected, t => SymbolEqualityComparer.Default.Equals(t, semantic.GetTypeInfo(typeOf.Type).Type));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(),
                n => semantic.GetSymbolInfo(n).Symbol is IMethodSymbol m && string.Equals(m.Name, "__xmlInfo0Collections", StringComparison.Ordinal));
            string source = tree.ToString();
            Preservation(source, expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray());
            Assert.DoesNotContain("MethodInvoker", source); Assert.DoesNotContain("Dictionary<string,", source.Replace("SortedList<string,", "", StringComparison.Ordinal));
            Assert.Contains("typeof(global::Leaf)", source);
            generated.Add(source);
            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("sorted-list-constructor-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var context = assembly.GetType("Context")!;
                var method = context.GetMethod("__xmlInfo0Collections", BindingFlags.NonPublic | BindingFlags.Static)!;
                // Inspect the dead helper; never invoke it or construct fixture models.
                byte[] il = method.GetMethodBody()!.GetILAsByteArray()!;
                var targets = new List<Type>();
                for (int i = 0; i < il.Length;)
                {
                    byte opcode = il[i++];
                    if (opcode == 0x73) // newobj + metadata token
                    {
                        var constructor = Assert.IsAssignableFrom<ConstructorInfo>(method.Module.ResolveMethod(BitConverter.ToInt32(il, i)));
                        i += 4; Assert.Empty(constructor.GetParameters());
                        Assert.Equal(typeof(SortedList<,>), constructor.DeclaringType!.GetGenericTypeDefinition());
                        targets.Add(constructor.DeclaringType);
                    }
                    else Assert.True(opcode is 0x00 or 0x26 or 0x2a, "Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                Assert.Equal(5, targets.Count);
                Assert.Equal(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal),
                    targets.OrderBy(t => t.ToString(), StringComparer.Ordinal));
            }
            finally { load.Unload(); }
        }
        Assert.Equal(generated[0], generated[1]);
        const string model = "public class Model { public global::System.Collections.Generic.SortedList<string,int> Value {get;set;} = null!; }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignSortedList");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Property(output).OriginalDefinition;
            var owner = metadata ? (IAssemblySymbol)output.GetAssemblyOrModuleSymbol(foreign.Reference)! : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface SortedList<TKey,TValue> {} }", "UnusedSortedList");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var (_, tree) = Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }", true);
            Preservation(tree!.ToString(), [sorted + "<string, int>"]);
        }
        // An alias-only genuine framework symbol cannot be emitted through global::.
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(SortedList<,>).Assembly.Location, StringComparison.Ordinal)
            ? p.WithProperties(p.Properties.WithAliases(["framework"])) : r).ToArray();
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);
        Generate("public class Derived : " + sorted + "<string,int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public " + sorted + "<int,int> Value {get;set;} = null!; }", false);
        Generate("", false, root: sorted + "<string,int>");
        foreach (string type in new[] { "SortedDictionary<string,int>", "SortedSet<int>", "LinkedList<int>" })
            Generate("public class Model { public global::System.Collections.Generic." + type + " Value {get;set;} = null!; }", true);
        foreach (string type in new[] { "Collection<int>", "ObservableCollection<int>" })
            Generate("public class Model { public global::System.Collections.ObjectModel." + type + " Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.Generic.IReadOnlySet<int> Value {get;set;} = null!; }", true);

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)Assert.Single(compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedList<,>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Fact]
    public void Current_SortedDictionary_identity_preserves_five_exact_closed_constructors_without_mutator_edges()
    {
        const string family = "System.Collections.Generic.SortedDictionary`2";
        const string sorted = "global::System.Collections.Generic.SortedDictionary";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        const string fake = "namespace System.Collections.Generic { public interface SortedDictionary<TKey,TValue> : framework::System.Collections.Generic.IEnumerable<TValue> {} }";
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = " + sorted + "<string,int>;" : "") + leaf +
                "public class Model { public " + (alias ? "Values" : sorted + "<string,int>") + " Value {get;set;} = null!;" +
                "public " + sorted + "<string,string?> Text {get;set;} = null!;" +
                "public " + sorted + "<string,int?> Nullable {get;set;} = null!;" +
                "public " + sorted + "<string,Leaf> Leaves {get;set;} = null!;" +
                "public " + sorted + "<string," + sorted + "<string,int>> Nested {get;set;} = null!; }", true);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var definition = Framework(output).GetTypeByMetadataName(family)!;
            var properties = output.GetTypeByMetadataName("Model")!.GetMembers().OfType<IPropertySymbol>().ToArray();
            var expected = properties.Select(p => Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type)).ToArray();
            Assert.Equal(5, expected.Length);
            Assert.All(expected, t => Assert.True(SymbolEqualityComparer.Default.Equals(definition, t.OriginalDefinition)));
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(),
                m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            Assert.Empty(helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>());
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(5, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.Contains(expected, t => SymbolEqualityComparer.Default.Equals(t, ctor.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(definition, ctor.ContainingType.OriginalDefinition));
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, dependencies.Length);
            Assert.Single(dependencies, a => a.ArgumentList!.Arguments.Count == 1 &&
                string.Equals(semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value as string, "__xmlInfo0Collections", StringComparison.Ordinal));
            foreach (var attribute in dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2))
            {
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute",
                    Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol).ContainingType.ToDisplayString());
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor,
                    semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                Assert.Contains(expected, t => SymbolEqualityComparer.Default.Equals(t, semantic.GetTypeInfo(typeOf.Type).Type));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(),
                n => semantic.GetSymbolInfo(n).Symbol is IMethodSymbol m && string.Equals(m.Name, "__xmlInfo0Collections", StringComparison.Ordinal));
            string source = tree.ToString();
            Preservation(source, expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray());
            Assert.DoesNotContain("MethodInvoker", source); Assert.DoesNotContain("Dictionary<string,", source.Replace("SortedDictionary<string,", "", StringComparison.Ordinal));
            Assert.Contains("typeof(global::Leaf)", source);
            generated.Add(source);
            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("sorted-dictionary-constructor-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var context = assembly.GetType("Context")!;
                var method = context.GetMethod("__xmlInfo0Collections", BindingFlags.NonPublic | BindingFlags.Static)!;
                // Inspect the dead helper; never invoke it or construct fixture models.
                byte[] il = method.GetMethodBody()!.GetILAsByteArray()!;
                var targets = new List<Type>();
                for (int i = 0; i < il.Length;)
                {
                    byte opcode = il[i++];
                    if (opcode == 0x73) // newobj + metadata token
                    {
                        var constructor = Assert.IsAssignableFrom<ConstructorInfo>(method.Module.ResolveMethod(BitConverter.ToInt32(il, i)));
                        i += 4; Assert.Empty(constructor.GetParameters());
                        Assert.Equal(typeof(SortedDictionary<,>), constructor.DeclaringType!.GetGenericTypeDefinition());
                        targets.Add(constructor.DeclaringType);
                    }
                    else Assert.True(opcode is 0x00 or 0x26 or 0x2a, "Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                Assert.Equal(5, targets.Count);
                Assert.Equal(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal),
                    targets.OrderBy(t => t.ToString(), StringComparer.Ordinal));
            }
            finally { load.Unload(); }
        }
        Assert.Equal(generated[0], generated[1]);
        const string model = "public class Model { public global::System.Collections.Generic.SortedDictionary<string,int> Value {get;set;} = null!; }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignSortedDictionary");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Property(output).OriginalDefinition;
            var owner = metadata ? (IAssemblySymbol)output.GetAssemblyOrModuleSymbol(foreign.Reference)! : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface SortedDictionary<TKey,TValue> {} }", "UnusedSortedDictionary");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var (_, tree) = Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }", true);
            Preservation(tree!.ToString(), [sorted + "<string, int>"]);
        }
        // An alias-only genuine framework symbol cannot be emitted through global::.
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(SortedDictionary<,>).Assembly.Location, StringComparison.Ordinal)
            ? p.WithProperties(p.Properties.WithAliases(["framework"])) : r).ToArray();
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);
        Generate("public class Derived : " + sorted + "<string,int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public " + sorted + "<int,int> Value {get;set;} = null!; }", false);
        Generate("", false, root: sorted + "<string,int>");
        // All integrated peer families (including IReadOnlySet<T> in P7F) are admitted.
        foreach (string type in new[] { "IReadOnlySet<int>", "SortedList<string,int>", "SortedSet<int>", "LinkedList<int>" })
            Generate("public class Model { public global::System.Collections.Generic." + type + " Value {get;set;} = null!; }", true);
        foreach (string type in new[] { "Collection<int>", "ObservableCollection<int>" })
            Generate("public class Model { public global::System.Collections.ObjectModel." + type + " Value {get;set;} = null!; }", true);

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)Assert.Single(compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedDictionary<,>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Fact]
    public void Current_generator_preserves_only_genuine_read_only_dictionary_identity()
    {
        const string family = "System.Collections.Generic.IReadOnlyDictionary`2";
        const string model = "public class Model { public global::System.Collections.Generic.IReadOnlyDictionary<string,Payload> Value {get;set;} = null!; }";
        const string fake = "namespace System.Collections.Generic { public interface IReadOnlyDictionary<TKey,TValue> : framework::System.Collections.Generic.IEnumerable<TValue> {} }";
        var input = Input(Payload + "public class Model { public global::System.Collections.Generic.IReadOnlyDictionary<string,global::System.Collections.Generic.List<Payload>> Value {get;set;} = null!; }")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        Assert.True(SymbolEqualityComparer.Default.Equals(PropertyType(input).OriginalDefinition, Framework(input).GetTypeByMetadataName(family)));
        var (output, source) = Generate(input, []);
        Preservation(source, ["global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::Payload>>", "global::System.Collections.Generic.List<global::Payload>"]);
        var expected = Framework(output).GetTypeByMetadataName("System.Collections.Generic.Dictionary`2")!
            .Construct(output.GetSpecialType(SpecialType.System_String), PropertyType(output).TypeArguments[1]);
        var generatedTree = Assert.Single(output.SyntaxTrees.Skip(input.SyntaxTrees.Length));
        var semantic = output.GetSemanticModel(generatedTree);
        Assert.Contains(generatedTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>(),
            n => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(n.Type).Type, expected));
        Assert.Contains(generatedTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>(),
            n => SymbolEqualityComparer.Default.Equals((semantic.GetSymbolInfo(n).Symbol as IMethodSymbol)?.ContainingType, expected));

        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake);
            var references = metadata ? References.Append(foreign.Reference) : References.AsEnumerable();
            string models = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var runtime = Input(models, references);
            var owner = metadata ? (IAssemblySymbol)runtime.GetAssemblyOrModuleSymbol(foreign.Reference)! : runtime.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(PropertyType(runtime).OriginalDefinition, owner.GetTypeByMetadataName(family)));
            Assert.False(SymbolEqualityComparer.Default.Equals(PropertyType(runtime).OriginalDefinition, Framework(runtime).GetTypeByMetadataName(family)));
            Generate(runtime.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["CXMLG002"]);
            using var pe = new MemoryStream(); EmitClean(runtime, pe);
            var load = new AssemblyLoadContext("readonly-dictionary-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignCollections", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model")!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape")!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface IReadOnlyDictionary<TKey,TValue> {} }", "UnusedReadOnlyDictionary");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference)).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        Assert.True(SymbolEqualityComparer.Default.Equals(PropertyType(ambiguous).OriginalDefinition, Framework(ambiguous).GetTypeByMetadataName(family)));
        Generate(ambiguous, ["CXMLG002"]);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var mixed = Input("extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) +
                "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
            Assert.True(SymbolEqualityComparer.Default.Equals(PropertyType(mixed).OriginalDefinition, Framework(mixed).GetTypeByMetadataName(family)));
            Generate(mixed, ["CXMLG002"]);
        }
        var rebound = Input("extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        Assert.True(SymbolEqualityComparer.Default.Equals(PropertyType(rebound).OriginalDefinition, Framework(rebound).GetTypeByMetadataName(family)));
        Generate(rebound, ["CXMLG002"]);
        foreach (var (type, count) in new[] { ("global::System.Collections.Generic.IReadOnlyDictionary<int,Payload>", 1), ("global::System.Collections.ObjectModel.ReadOnlyDictionary<string,Payload>", 2), ("Derived", 1) })
            Generate(Input(Payload + "public interface Derived : global::System.Collections.Generic.IReadOnlyDictionary<string,Payload> {} public class Model { public " + type + " Value {get;set;} = null!; }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), Enumerable.Repeat("CXMLG002", count).ToArray());
        // String-keyed root IReadOnlyDictionary<string, T> is supported (#1356); non-string key roots remain rejected.
        Generate(Input("extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.IReadOnlyDictionary<string,int>))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}"), []);
        Generate(Input("extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.IReadOnlyDictionary<int,int>))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}"), ["CXMLG002"]);

        static INamedTypeSymbol PropertyType(CSharpCompilation compilation) => Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type);
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, string Source) Generate(CSharpCompilation compilation, string[] expected)
        {
            Assert.Equal(new[] { "CS0534" }, compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            var driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator().AsSourceGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results);
            Assert.Null(result.Exception); Assert.Equal(expected.Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal)); Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expected.Length == 0 ? 1 : 0, result.GeneratedSources.Length);
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            Assert.Equal((expected.Length == 0 ? Array.Empty<string>() : ["CS0534"]).Order(StringComparer.Ordinal), emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Empty(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning)); Assert.Equal(expected.Length == 0, emitted.Success);
            return ((CSharpCompilation)output, string.Join("\n", result.GeneratedSources.Select(s => s.SourceText.ToString())));
        }
    }

    [Fact]
    public void Current_set_definitions_and_closed_constructor_Add_roots_bind_to_genuine_symbols()
    {
        foreach (string family in new[] { "HashSet", "ISet" })
        {
            var sources = new List<string>();
            foreach (bool alias in new[] { false, true })
            {
                string declared = "global::System.Collections.Generic." + family + "<Payload>";
                var (output, tree) = Generate((alias ? "using Values = " + declared + ";" : "") + Payload +
                    "public class Model { public " + (alias ? "Values" : declared) + " Value {get;set;} = null!; public global::System.Collections.Generic.HashSet<int> Numbers {get;set;} = null!; }", true);
                var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
                var hashSet = output.GetTypeByMetadataName("System.Collections.Generic.HashSet`1")!;
                var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                    .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, creations.Length);
                foreach (var creation in creations)
                {
                    var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                    Assert.True(SymbolEqualityComparer.Default.Equals(hashSet, ctor.ContainingType.OriginalDefinition));
                    Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                    var invocation = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                    var add = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(invocation).Symbol);
                    Assert.Equal("Add", add.Name); Assert.Equal(SpecialType.System_Boolean, add.ReturnType.SpecialType);
                    Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, add.ContainingType));
                    Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(add.Parameters).Type));
                }
                var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                    .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Add", StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, dependencies.Length);
                foreach (var attribute in dependencies)
                {
                    var contract = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol);
                    Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", contract.ContainingType.ToDisplayString());
                    var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                    var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(typeOf.Type).Type);
                    Assert.True(SymbolEqualityComparer.Default.Equals(hashSet, target.OriginalDefinition));
                }
                sources.Add(tree.ToString());
            }
            Assert.Equal(sources[0], sources[1]);
            string definitions = "namespace System.Collections.Generic { public interface " + family + "<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
            foreach (bool metadata in new[] { false, true })
            {
                var foreign = Foreign("extern alias framework; " + definitions);
                string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                    "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + family + "<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definitions);
                var (output, _) = Generate(source, false, metadata ? References.Append(foreign.Reference) : References);
                var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
                var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
                Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + family + "`1")));
                var frameworkReference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(HashSet<>).Assembly.Location, StringComparison.Ordinal));
                var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkReference)).GetTypeByMetadataName(Namespace + family + "`1")!;
                Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString());
                Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
                Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            }
            var duplicate = Foreign("namespace System.Collections.Generic { public interface " + family + "<T> {} }", "UnusedSet");
            Generate(Payload + "public class Model { public global::System.Collections.Generic." + family + "<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
            Generate("", true, root: "global::System.Collections.Generic." + family + "<int>");
        }
        Generate("extern alias framework; namespace System.Collections.Generic { public class HashSet<T> {} } public class Model { public framework::System.Collections.Generic.ISet<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Generic.HashSet<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Generic.IReadOnlySet<int> Value {get;set;} = null!; }", true);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted)
            {
                Assert.Empty(diagnostics);
                using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe);
            }
            else
            {
                Assert.NotEmpty(diagnostics);
                Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Fact]
    public void Current_Queue_definitions_and_closed_Enqueue_roots_bind_to_genuine_symbols()
    {
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Generic.Queue<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : "global::System.Collections.Generic.Queue<Payload>") + " Value {get;set;} = null!; public global::System.Collections.Generic.Queue<int> Numbers {get;set;} = null!; }", true);
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var queue = output.GetTypeByMetadataName("System.Collections.Generic.Queue`1")!;
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal)).ToArray();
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
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Enqueue", StringComparison.Ordinal)).ToArray();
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
        const string definition = "namespace System.Collections.Generic { public interface Queue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignQueue");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "Queue<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "Queue`1")));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(Queue<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(Namespace + "Queue`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignQueue", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface Queue<T> {} }", "UnusedQueue");
        Generate(Payload + "public class Model { public global::System.Collections.Generic.Queue<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Generic { public class Queue<T> {} } public class Model { public framework::System.Collections.Generic.Queue<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Generic.Queue<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentBag<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Generic.Queue<int>");

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Fact]
    public void Current_Stack_definitions_and_closed_Push_roots_bind_to_genuine_symbols()
    {
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Generic.Stack<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : "global::System.Collections.Generic.Stack<Payload>") + " Value {get;set;} = null!; public global::System.Collections.Generic.Stack<int> Numbers {get;set;} = null!; }", true);
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var queue = output.GetTypeByMetadataName("System.Collections.Generic.Stack`1")!;
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition));
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                var call = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                var push = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("Push", push.Name); Assert.True(push.ReturnsVoid);
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, push.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(push.Parameters).Type));
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Push", StringComparison.Ordinal)).ToArray();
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
        const string definition = "namespace System.Collections.Generic { public interface Stack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignStack");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "Stack<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "Stack`1")));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(Stack<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(Namespace + "Stack`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignStack", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface Stack<T> {} }", "UnusedStack");
        Generate(Payload + "public class Model { public global::System.Collections.Generic.Stack<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Generic { public class Stack<T> {} } public class Model { public framework::System.Collections.Generic.Stack<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Generic.Stack<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentBag<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Generic.Stack<int>");

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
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
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Enqueue", StringComparison.Ordinal)).ToArray();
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
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentQueue<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(concurrentNamespace + "ConcurrentQueue`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignConcurrentQueue", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Concurrent { public interface ConcurrentQueue<T> {} }", "UnusedConcurrentQueue");
        Generate(Payload + "public class Model { public global::System.Collections.Concurrent.ConcurrentQueue<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Concurrent { public class ConcurrentQueue<T> {} } public class Model { public framework::System.Collections.Concurrent.ConcurrentQueue<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Concurrent.ConcurrentQueue<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentBag<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Concurrent.ConcurrentQueue<int>");

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Fact]
    public void Current_ConcurrentStack_definitions_and_closed_Push_roots_bind_to_genuine_symbols()
    {
        const string concurrentNamespace = "System.Collections.Concurrent.";
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Concurrent.ConcurrentStack<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : "global::System.Collections.Concurrent.ConcurrentStack<Payload>") + " Value {get;set;} = null!; public global::System.Collections.Concurrent.ConcurrentStack<int> Numbers {get;set;} = null!; }", true);
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var queue = output.GetTypeByMetadataName("System.Collections.Concurrent.ConcurrentStack`1")!;
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition));
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                var call = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                var push = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("Push", push.Name); Assert.True(push.ReturnsVoid);
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, push.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(push.Parameters).Type));
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Push", StringComparison.Ordinal)).ToArray();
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
        const string definition = "namespace System.Collections.Concurrent { public interface ConcurrentStack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignConcurrentStack");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + concurrentNamespace + "ConcurrentStack<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(concurrentNamespace + "ConcurrentStack`1")));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentStack<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(concurrentNamespace + "ConcurrentStack`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignConcurrentStack", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Concurrent { public interface ConcurrentStack<T> {} }", "UnusedConcurrentStack");
        Generate(Payload + "public class Model { public global::System.Collections.Concurrent.ConcurrentStack<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Concurrent { public class ConcurrentStack<T> {} } public class Model { public framework::System.Collections.Concurrent.ConcurrentStack<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Concurrent.ConcurrentStack<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentBag<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Concurrent.ConcurrentStack<int>");

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }
}
