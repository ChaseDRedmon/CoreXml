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
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public partial class GeneratorCollectionIdentityTests
{
    [Test]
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
            var expected = properties.Select(p => p.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!).ToArray();
            expected.Length.ShouldBe(5);
            expected.ShouldAllMatch(t => SymbolEqualityComparer.Default.Equals(definition, t.OriginalDefinition).ShouldBeTrue());
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ShouldBeEmpty();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(5);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                expected.Any(t => SymbolEqualityComparer.Default.Equals(t, ctor.ContainingType)).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(definition, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal)).ToArray();
            dependencies.Length.ShouldBe(6);
            dependencies.Where(a => a.ArgumentList!.Arguments.Count == 1 &&
                string.Equals(semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value as string, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            foreach (var attribute in dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2))
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                expected.Any(t => SymbolEqualityComparer.Default.Equals(t, semantic.GetTypeInfo(typeOf.Type).Type)).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(n => semantic.GetSymbolInfo(n).Symbol is IMethodSymbol m && string.Equals(m.Name, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            string source = tree.ToString();
            Preservation(source, expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray());
            source.ShouldNotContain("MethodInvoker",Shouldly.Case.Sensitive); source.Replace("SortedList<string,", "", StringComparison.Ordinal).ShouldNotContain("Dictionary<string,",Shouldly.Case.Sensitive);
            source.ShouldContain("typeof(global::Leaf)",Shouldly.Case.Sensitive);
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
                        var constructor = method.Module.ResolveMethod(BitConverter.ToInt32(il, i)).ShouldBeAssignableTo<ConstructorInfo>()!;
                        i += 4; constructor.GetParameters().ShouldBeEmpty();
                        constructor.DeclaringType!.GetGenericTypeDefinition().ShouldBe(typeof(SortedList<,>));
                        targets.Add(constructor.DeclaringType);
                    }
                    else (opcode is 0x00 or 0x26 or 0x2a).ShouldBeTrue("Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                targets.Count.ShouldBe(5);
                targets.OrderBy(t => t.ToString(), StringComparer.Ordinal).ShouldBe(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal));
            }
            finally { load.Unload(); }
        }
        generated[1].ShouldBe(generated[0]);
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
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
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

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedList<,>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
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
            var expected = properties.Select(p => p.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!).ToArray();
            expected.Length.ShouldBe(5);
            expected.ShouldAllMatch(t => SymbolEqualityComparer.Default.Equals(definition, t.OriginalDefinition).ShouldBeTrue());
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ShouldBeEmpty();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(5);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                expected.Any(t => SymbolEqualityComparer.Default.Equals(t, ctor.ContainingType)).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(definition, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.Name.ToString().EndsWith("DynamicDependency", StringComparison.Ordinal)).ToArray();
            dependencies.Length.ShouldBe(6);
            dependencies.Where(a => a.ArgumentList!.Arguments.Count == 1 &&
                string.Equals(semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value as string, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            foreach (var attribute in dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2))
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                expected.Any(t => SymbolEqualityComparer.Default.Equals(t, semantic.GetTypeInfo(typeOf.Type).Type)).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(n => semantic.GetSymbolInfo(n).Symbol is IMethodSymbol m && string.Equals(m.Name, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            string source = tree.ToString();
            Preservation(source, expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray());
            source.ShouldNotContain("MethodInvoker",Shouldly.Case.Sensitive); source.Replace("SortedDictionary<string,", "", StringComparison.Ordinal).ShouldNotContain("Dictionary<string,",Shouldly.Case.Sensitive);
            source.ShouldContain("typeof(global::Leaf)",Shouldly.Case.Sensitive);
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
                        var constructor = method.Module.ResolveMethod(BitConverter.ToInt32(il, i)).ShouldBeAssignableTo<ConstructorInfo>()!;
                        i += 4; constructor.GetParameters().ShouldBeEmpty();
                        constructor.DeclaringType!.GetGenericTypeDefinition().ShouldBe(typeof(SortedDictionary<,>));
                        targets.Add(constructor.DeclaringType);
                    }
                    else (opcode is 0x00 or 0x26 or 0x2a).ShouldBeTrue("Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                targets.Count.ShouldBe(5);
                targets.OrderBy(t => t.ToString(), StringComparer.Ordinal).ShouldBe(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal));
            }
            finally { load.Unload(); }
        }
        generated[1].ShouldBe(generated[0]);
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
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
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

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedDictionary<,>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
    public void Current_generator_preserves_only_genuine_read_only_dictionary_identity()
    {
        const string family = "System.Collections.Generic.IReadOnlyDictionary`2";
        const string model = "public class Model { public global::System.Collections.Generic.IReadOnlyDictionary<string,Payload> Value {get;set;} = null!; }";
        const string fake = "namespace System.Collections.Generic { public interface IReadOnlyDictionary<TKey,TValue> : framework::System.Collections.Generic.IEnumerable<TValue> {} }";
        var input = Input(Payload + "public class Model { public global::System.Collections.Generic.IReadOnlyDictionary<string,global::System.Collections.Generic.List<Payload>> Value {get;set;} = null!; }")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        SymbolEqualityComparer.Default.Equals(PropertyType(input).OriginalDefinition, Framework(input).GetTypeByMetadataName(family)).ShouldBeTrue();
        var (output, source) = Generate(input, []);
        Preservation(source, ["global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<global::Payload>>", "global::System.Collections.Generic.List<global::Payload>"]);
        var expected = Framework(output).GetTypeByMetadataName("System.Collections.Generic.Dictionary`2")!
            .Construct(output.GetSpecialType(SpecialType.System_String), PropertyType(output).TypeArguments[1]);
        var generatedTree = output.SyntaxTrees.Skip(input.SyntaxTrees.Length).ShouldHaveSingleItem();
        var semantic = output.GetSemanticModel(generatedTree);
        generatedTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any(n => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(n.Type).Type, expected)).ShouldBeTrue();
        generatedTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Any(n => SymbolEqualityComparer.Default.Equals((semantic.GetSymbolInfo(n).Symbol as IMethodSymbol)?.ContainingType, expected)).ShouldBeTrue();

        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake);
            var references = metadata ? References.Append(foreign.Reference) : References.AsEnumerable();
            string models = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var runtime = Input(models, references);
            var owner = metadata ? (IAssemblySymbol)runtime.GetAssemblyOrModuleSymbol(foreign.Reference)! : runtime.Assembly;
            SymbolEqualityComparer.Default.Equals(PropertyType(runtime).OriginalDefinition, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(PropertyType(runtime).OriginalDefinition, Framework(runtime).GetTypeByMetadataName(family)).ShouldBeFalse();
            Generate(runtime.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["CXMLG002"]);
            using var pe = new MemoryStream(); EmitClean(runtime, pe);
            var load = new AssemblyLoadContext("readonly-dictionary-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignCollections", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model")!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape")!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface IReadOnlyDictionary<TKey,TValue> {} }", "UnusedReadOnlyDictionary");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference)).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        SymbolEqualityComparer.Default.Equals(PropertyType(ambiguous).OriginalDefinition, Framework(ambiguous).GetTypeByMetadataName(family)).ShouldBeTrue();
        Generate(ambiguous, ["CXMLG002"]);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var mixed = Input("extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) +
                "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
            SymbolEqualityComparer.Default.Equals(PropertyType(mixed).OriginalDefinition, Framework(mixed).GetTypeByMetadataName(family)).ShouldBeTrue();
            Generate(mixed, ["CXMLG002"]);
        }
        var rebound = Input("extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration));
        SymbolEqualityComparer.Default.Equals(PropertyType(rebound).OriginalDefinition, Framework(rebound).GetTypeByMetadataName(family)).ShouldBeTrue();
        Generate(rebound, ["CXMLG002"]);
        foreach (var (type, count) in new[] { ("global::System.Collections.Generic.IReadOnlyDictionary<int,Payload>", 1), ("global::System.Collections.ObjectModel.ReadOnlyDictionary<string,Payload>", 2), ("Derived", 1) })
            Generate(Input(Payload + "public interface Derived : global::System.Collections.Generic.IReadOnlyDictionary<string,Payload> {} public class Model { public " + type + " Value {get;set;} = null!; }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), Enumerable.Repeat("CXMLG002", count).ToArray());
        // String-keyed root IReadOnlyDictionary<string, T> is supported (#1356); non-string key roots remain rejected.
        Generate(Input("extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.IReadOnlyDictionary<string,int>))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}"), []);
        Generate(Input("extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(global::System.Collections.Generic.IReadOnlyDictionary<int,int>))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}"), ["CXMLG002"]);

        static INamedTypeSymbol PropertyType(CSharpCompilation compilation) => compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)))!;
        static (CSharpCompilation Output, string Source) Generate(CSharpCompilation compilation, string[] expected)
        {
            NUnit.Framework.Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator().AsSourceGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem();
            result.Exception.ShouldBeNull(); run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal)); diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
            result.GeneratedSources.Length.ShouldBe(expected.Length == 0 ? 1 : 0);
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe((expected.Length == 0 ? Array.Empty<string>() : ["CS0534"]).Order(StringComparer.Ordinal));
            emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty(); emitted.Success.ShouldBe(expected.Length == 0);
            return ((CSharpCompilation)output, string.Join("\n", result.GeneratedSources.Select(s => s.SourceText.ToString())));
        }
    }

    [Test]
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
                creations.Length.ShouldBe(2);
                foreach (var creation in creations)
                {
                    var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                    SymbolEqualityComparer.Default.Equals(hashSet, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                    ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                    var invocation = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                    var add = semantic.GetSymbolInfo(invocation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                    add.Name.ShouldBe("Add"); add.ReturnType.SpecialType.ShouldBe(SpecialType.System_Boolean);
                    SymbolEqualityComparer.Default.Equals(ctor.ContainingType, add.ContainingType).ShouldBeTrue();
                    SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], add.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
                }
                var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                    .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Add", StringComparison.Ordinal)).ToArray();
                dependencies.Length.ShouldBe(2);
                foreach (var attribute in dependencies)
                {
                    var contract = semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                    contract.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                    var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                    var target = semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                    SymbolEqualityComparer.Default.Equals(hashSet, target.OriginalDefinition).ShouldBeTrue();
                }
                sources.Add(tree.ToString());
            }
            sources[1].ShouldBe(sources[0]);
            string definitions = "namespace System.Collections.Generic { public interface " + family + "<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
            foreach (bool metadata in new[] { false, true })
            {
                var foreign = Foreign("extern alias framework; " + definitions);
                string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                    "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + family + "<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definitions);
                var (output, _) = Generate(source, false, metadata ? References.Append(foreign.Reference) : References);
                var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
                var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
                SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + family + "`1")).ShouldBeTrue();
                var frameworkReference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(HashSet<>).Assembly.Location, StringComparison.Ordinal));
                var genuine = output.GetAssemblyOrModuleSymbol(frameworkReference).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(Namespace + family + "`1")!;
                bound.ToDisplayString().ShouldBe(genuine.ToDisplayString());
                SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
                bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted)
            {
                diagnostics.ShouldBeEmpty();
                using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe);
            }
            else
            {
                diagnostics.ShouldNotBeEmpty();
                diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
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
            creations.Length.ShouldBe(2);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                var call = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var enqueue = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                enqueue.Name.ShouldBe("Enqueue"); enqueue.ReturnsVoid.ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, enqueue.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], enqueue.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Enqueue", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(2);
            foreach (var attribute in attributes)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(queue, semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
            }
            generated.Add(tree.ToString());
        }
        generated[1].ShouldBe(generated[0]);
        const string definition = "namespace System.Collections.Generic { public interface Queue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignQueue");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "Queue<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "Queue`1")).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(Queue<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(Namespace + "Queue`1")!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignQueue", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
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
            creations.Length.ShouldBe(2);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                var call = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var push = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                push.Name.ShouldBe("Push"); push.ReturnsVoid.ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, push.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], push.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Push", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(2);
            foreach (var attribute in attributes)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(queue, semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
            }
            generated.Add(tree.ToString());
        }
        generated[1].ShouldBe(generated[0]);
        const string definition = "namespace System.Collections.Generic { public interface Stack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignStack");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "Stack<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "Stack`1")).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(Stack<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(Namespace + "Stack`1")!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignStack", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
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
            creations.Length.ShouldBe(2);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                var call = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var enqueue = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                enqueue.Name.ShouldBe("Enqueue"); enqueue.ReturnsVoid.ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, enqueue.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], enqueue.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Enqueue", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(2);
            foreach (var attribute in attributes)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(queue, semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
            }
            generated.Add(tree.ToString());
        }
        generated[1].ShouldBe(generated[0]);
        const string definition = "namespace System.Collections.Concurrent { public interface ConcurrentQueue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignConcurrentQueue");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + concurrentNamespace + "ConcurrentQueue<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(concurrentNamespace + "ConcurrentQueue`1")).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentQueue<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(concurrentNamespace + "ConcurrentQueue`1")!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignConcurrentQueue", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }

    [Test]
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
            creations.Length.ShouldBe(2);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(queue, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                var call = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var push = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                push.Name.ShouldBe("Push"); push.ReturnsVoid.ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, push.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], push.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
            }
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "Push", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(2);
            foreach (var attribute in attributes)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(queue, semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
            }
            generated.Add(tree.ToString());
        }
        generated[1].ShouldBe(generated[0]);
        const string definition = "namespace System.Collections.Concurrent { public interface ConcurrentStack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignConcurrentStack");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + concurrentNamespace + "ConcurrentStack<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(concurrentNamespace + "ConcurrentStack`1")).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentStack<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(concurrentNamespace + "ConcurrentStack`1")!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("queue-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignConcurrentStack", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.Single().SyntaxTree : null);
        }
    }
}
