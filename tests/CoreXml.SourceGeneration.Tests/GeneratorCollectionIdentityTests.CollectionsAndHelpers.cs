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
    public void Current_ConcurrentDictionary_identity_preserves_five_exact_closed_constructors_without_mutator_edges()
    {
        const string family = "System.Collections.Concurrent.ConcurrentDictionary`2";
        const string dictionary = "global::System.Collections.Concurrent.ConcurrentDictionary";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        const string fake = "namespace System.Collections.Concurrent { public interface ConcurrentDictionary<TKey,TValue> : global::System.Collections.Generic.IDictionary<TKey,TValue> {} }";
        // Only the defining assembly needs an extern alias; leave all other CLR references global.
        var probeReferences = References.Select(r => r is PortableExecutableReference p && r != Core
            ? p.WithProperties(p.Properties.WithAliases(string.Equals(p.FilePath, typeof(ConcurrentDictionary<,>).Assembly.Location, StringComparison.Ordinal)
                ? new[] { "global", "framework" } : new[] { "global" })) : r).ToArray();
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = " + dictionary + "<string,int>;" : "") + leaf +
                "public class Model { public " + (alias ? "Values" : dictionary + "<string,int>") + " Value {get;set;} = null!;" +
                "public " + dictionary + "<string,string?> Text {get;set;} = null!;" +
                "public " + dictionary + "<string,int?> Nullable {get;set;} = null!;" +
                "public " + dictionary + "<string,Leaf> Leaves {get;set;} = null!;" +
                "public " + dictionary + "<string," + dictionary + "<string,int>> Nested {get;set;} = null!; }", true);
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
            Assert.Equal(expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Order(StringComparer.Ordinal),
                dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2)
                    .Select(a => semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Order(StringComparer.Ordinal));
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
            Assert.Equal(expected.Select(t => "new " + t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "();").Order(StringComparer.Ordinal),
                source.Split('\n').Select(l => l.TrimStart()).Where(l => l.StartsWith("new global::System.Collections.Concurrent.ConcurrentDictionary<", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.DoesNotContain("MethodInvoker", source); Assert.DoesNotContain("global::System.Collections.Generic.Dictionary<", source);
            Assert.Contains("typeof(global::Leaf)", source);
            generated.Add(source);
            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("concurrent-dictionary-constructor-edges", isCollectible: true);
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
                        Assert.Equal(typeof(ConcurrentDictionary<,>), constructor.DeclaringType!.GetGenericTypeDefinition());
                        targets.Add(constructor.DeclaringType);
                    }
                    else Assert.True(opcode is 0x00 or 0x26 or 0x2a, "Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                Assert.Equal(5, targets.Count);
                Assert.Equal(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal),
                    targets.OrderBy(t => t.ToString(), StringComparer.Ordinal));
                // Decode operand boundaries, rather than treating arbitrary token bytes as call opcodes.
                var opcodes = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode))
                    .Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!).ToDictionary(op => unchecked((ushort)op.Value));
                foreach (var getter in context.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    var body = getter.GetMethodBody()!.GetILAsByteArray()!;
                    for (int i = 0; i < body.Length;)
                    {
                        ushort code = body[i++];
                        if (code == 0xfe) code = (ushort)(0xfe00 | body[i++]);
                        var op = opcodes[code];
                        if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                            Assert.NotEqual(method, getter.Module.ResolveMethod(BitConverter.ToInt32(body, i)));
                        i += op.OperandType switch
                        {
                            System.Reflection.Emit.OperandType.InlineNone => 0,
                            System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                            System.Reflection.Emit.OperandType.InlineVar => 2,
                            System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                            System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(body, i),
                            _ => 4
                        };
                    }
                }
            }
            finally { load.Unload(); }
        }
        Assert.Equal(generated[0], generated[1]);
        const string model = "public class Model { public global::System.Collections.Concurrent.ConcurrentDictionary<string,int> Value {get;set;} = null!; }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign(fake, "ForeignConcurrentDictionary", probeReferences);
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var refs = metadata ? probeReferences.Append(foreign.Reference) : probeReferences;
            var (output, _) = Generate(source, false, refs);
            var bound = Property(output).OriginalDefinition;
            var owner = metadata ? (IAssemblySymbol)output.GetAssemblyOrModuleSymbol(foreign.Reference)! : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        }
        var duplicate = Foreign("namespace System.Collections.Concurrent { public interface ConcurrentDictionary<TKey,TValue> {} }", "UnusedConcurrentDictionary", probeReferences);
        Generate(model, false, probeReferences.Append(duplicate.Reference));
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var (_, tree) = Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }", true);
            Assert.Contains("new " + dictionary + "<string, int>();", tree!.ToString());
            Assert.DoesNotContain("new global::System.Collections.Generic.Dictionary<", tree.ToString());
        }
        // An alias-only genuine framework symbol cannot be emitted through global::.
        // On .NET 11, ConcurrentDictionary<,> moved into System.Private.CoreLib, which cannot be hidden from global::.
        if (typeof(ConcurrentDictionary<,>).Assembly != typeof(object).Assembly)
        {
            var aliasOnly = probeReferences.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ConcurrentDictionary<,>).Assembly.Location, StringComparison.Ordinal)
                ? p.WithProperties(p.Properties.WithAliases(["framework"])) : r).ToArray();
            Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);
        }
        Generate("public class Derived : " + dictionary + "<string,int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public " + dictionary + "<int,int> Value {get;set;} = null!; }", false);
        Generate("", false, root: dictionary + "<string,int>");

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)Assert.Single(compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            compilation.References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentDictionary<,>).Assembly.Location, StringComparison.Ordinal)))!;
        (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references ?? probeReferences).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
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
    public void Current_LinkedList_definitions_and_closed_AddLast_roots_bind_to_genuine_symbols()
    {
        var generated = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Generic.LinkedList<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : "global::System.Collections.Generic.LinkedList<Payload>") + " Value {get;set;} = null!; public global::System.Collections.Generic.LinkedList<int> Numbers {get;set;} = null!; public global::System.Collections.Generic.LinkedList<string?> Names {get;set;} = null!; }", true);
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var linkedList = output.GetTypeByMetadataName("System.Collections.Generic.LinkedList`1")!;
            var node = output.GetTypeByMetadataName("System.Collections.Generic.LinkedListNode`1")!;
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(linkedList, ctor.ContainingType.OriginalDefinition));
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                var call = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                var addLast = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("AddLast", addLast.Name); Assert.False(addLast.ReturnsVoid);
                var returnType = Assert.IsAssignableFrom<INamedTypeSymbol>(addLast.ReturnType);
                Assert.True(SymbolEqualityComparer.Default.Equals(node, returnType.OriginalDefinition));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(returnType.TypeArguments)));
                Assert.Equal("value", Assert.Single(addLast.Parameters).Name);
                Assert.Equal("value", Assert.Single(call.ArgumentList.Arguments).NameColon!.Name.Identifier.ValueText);
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, addLast.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(addLast.Parameters).Type));
            }
            var closedTargets = creations.Select(c => Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(c).Symbol).ContainingType).ToArray();
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "AddLast", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, attributes.Length);
            foreach (var attribute in attributes)
            {
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol).ContainingType.ToDisplayString());
                var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(typeOf.Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(linkedList, target.OriginalDefinition));
                Assert.Single(closedTargets, t => SymbolEqualityComparer.Default.Equals(t, target));
            }
            foreach (var target in closedTargets)
                Assert.Single(attributes, a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type));
            var constructors = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 &&
                    string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).Parameters[0].Type.ToDisplayString(),
                        "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, constructors.Length);
            foreach (var attribute in constructors)
            {
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol).ContainingType.ToDisplayString());
                Assert.Equal((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor,
                    semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var typeOf = Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>());
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(typeOf.Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(linkedList, target.OriginalDefinition));
                Assert.Single(closedTargets, t => SymbolEqualityComparer.Default.Equals(t, target));
            }
            foreach (var target in closedTargets)
                Assert.Single(constructors, a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type));
            generated.Add(tree.ToString());
        }
        Assert.Equal(generated[0], generated[1]);
        const string definition = "namespace System.Collections.Generic { public interface LinkedList<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignLinkedList");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "LinkedList<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "LinkedList`1")));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(LinkedList<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(Namespace + "LinkedList`1")!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("linked-list-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignLinkedList", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface LinkedList<T> {} }", "UnusedLinkedList");
        Generate(Payload + "public class Model { public global::System.Collections.Generic.LinkedList<Payload> Value {get;set;} = null!; }", false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Generic { public class LinkedList<T> {} } public class Model { public framework::System.Collections.Generic.LinkedList<int> Value {get;set;} = null!; }", false);
        Generate("public class Derived : global::System.Collections.Generic.LinkedList<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        Generate("public class Model { public global::System.Collections.Concurrent.ConcurrentBag<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Generic.LinkedList<int>");
        Generate("public class Model { public global::System.Collections.Generic.LinkedList<string?> Value {get;set;} = null!; }", true);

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
    public void Current_ObjectModel_Collection_identity_and_closed_constructor_roots_are_exact()
    {
        const string family = "System.Collections.ObjectModel.Collection`1";
        const string prefix = "global::System.Collections.ObjectModel.Collection<";
        const string model = "public class Model { public global::System.Collections.ObjectModel.Collection<Payload> Value {get;set;} = null!; }";
        var sources = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            string source = (alias ? "using Values = global::System.Collections.ObjectModel.Collection<Payload>;" : "") + Payload +
                "public class Model { public " + (alias ? "Values" : prefix + "Payload>") + " Value {get;set;} = null!; public " + prefix + "int> Numbers {get;set;} = null!; public " + prefix + "string?> Names {get;set;} = null!; public " + prefix + prefix + "int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true);
            var genuine = Framework(output);
            var properties = output.GetTypeByMetadataName("Model")!.GetMembers().OfType<IPropertySymbol>().ToArray();
            var targets = properties.Select(p => Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type)).ToArray();
            Assert.Equal(4, targets.Length);
            Assert.All(targets, t => Assert.True(SymbolEqualityComparer.Default.Equals(genuine, t.OriginalDefinition)));
            var nested = Assert.Single(properties, p => string.Equals(p.Name, "Nested", StringComparison.Ordinal)).Type;
            Assert.True(SymbolEqualityComparer.Default.Equals(Assert.IsAssignableFrom<INamedTypeSymbol>(nested).TypeArguments[0], Assert.Single(properties, p => string.Equals(p.Name, "Numbers", StringComparison.Ordinal)).Type));
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var helperSymbol = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetDeclaredSymbol(helper));
            Assert.Equal(Accessibility.Private, helperSymbol.DeclaredAccessibility); Assert.True(helperSymbol.IsStatic);
            Assert.True(helperSymbol.ReturnsVoid); Assert.Empty(helperSymbol.Parameters);
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(targets.Length, creations.Length);
            Assert.Empty(helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>());
            foreach (var target in targets)
            {
                var creation = Assert.Single(creations, c => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(c).Type, target));
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.Equal(Accessibility.Public, ctor.DeclaredAccessibility);
                Assert.True(SymbolEqualityComparer.Default.Equals(target, ctor.ContainingType));
                Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>(creation.Parent);
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2).ToArray();
            Assert.Equal(targets.Length, dependencies.Length);
            foreach (var target in targets)
            {
                var attribute = Assert.Single(dependencies, a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type));
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol);
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", ctor.ContainingType.ToDisplayString());
                var flag = Assert.IsAssignableFrom<IFieldSymbol>(semantic.GetSymbolInfo(attribute.ArgumentList!.Arguments[0].Expression).Symbol);
                Assert.Equal("PublicParameterlessConstructor", flag.Name);
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", flag.ContainingType.ToDisplayString());
                Assert.Equal((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor,
                    Assert.IsType<int>(semantic.GetConstantValue(attribute.ArgumentList.Arguments[0].Expression).Value));
            }
            var field = Assert.IsAssignableFrom<IFieldSymbol>(Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("__xmlInfo0")));
            Assert.Contains(field.GetAttributes(), a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal) &&
                a.ConstructorArguments.Length == 1 && string.Equals((string?)a.ConstructorArguments[0].Value, helperSymbol.Name, StringComparison.Ordinal));
            var payload = output.GetTypeByMetadataName("Payload")!;
            var payloadInfo = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("Payload").OfType<IPropertySymbol>()).Type);
            Assert.True(SymbolEqualityComparer.Default.Equals(payload, Assert.Single(payloadInfo.TypeArguments)));
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(),
                call => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(call).Symbol, helperSymbol));
            Assert.DoesNotContain("new global::System.Collections.Generic.List<", tree.ToString());
            Assert.DoesNotContain(".Add(", tree.ToString()); Assert.DoesNotContain("MethodInvoker", tree.ToString());
            sources.Add(tree.ToString());
        }
        Assert.Equal(sources[0], sources[1]);
        const string fake = "namespace System.Collections.ObjectModel { public interface Collection<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignObjectModelCollection");
            var references = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var input = Input(source, references);
            using var pe = new MemoryStream(); EmitClean(input, pe);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(input.GetAssemblyOrModuleSymbol(foreign.Reference)) : input.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            Assert.Equal(Framework(input).ToDisplayString(), bound.ToDisplayString());
            Assert.False(SymbolEqualityComparer.Default.Equals(Framework(input), bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            Generate(source, false, references);
        }
        var duplicate = Foreign("namespace System.Collections.ObjectModel { public interface Collection<T> {} }", "UnusedObjectModelCollection");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference));
        Assert.True(SymbolEqualityComparer.Default.Equals(Framework(ambiguous), Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(ambiguous.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition));
        Generate(Payload + model, false, References.Append(duplicate.Reference));
        string shadow = "extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake;
        var shadowInput = Input(shadow);
        Assert.True(SymbolEqualityComparer.Default.Equals(Framework(shadowInput), Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(shadowInput.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition));
        Generate(shadow, false);
        Generate("public class Derived : global::System.Collections.ObjectModel.Collection<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        // Observable members are supported by the integrated generator; readonly observables remain excluded.
        Generate("public class Model { public global::System.Collections.ObjectModel.ObservableCollection<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyObservableCollection<int> Value {get;set;} = null!; }", false);
        Generate("", true, root: "global::System.Collections.ObjectModel.Collection<int>");

        static INamedTypeSymbol Framework(CSharpCompilation compilation)
        {
            var reference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(global::System.Collections.ObjectModel.Collection<>).Assembly.Location, StringComparison.Ordinal));
            return Assert.IsAssignableFrom<IAssemblySymbol>(compilation.GetAssemblyOrModuleSymbol(reference)).GetTypeByMetadataName(family)!;
        }
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(run.Diagnostics.Select(d => d.Id), diagnostics.Select(d => d.Id), StringComparer.Ordinal);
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
    public void Current_ObservableCollection_identity_and_closed_constructor_roots_are_exact()
    {
        const string family = "System.Collections.ObjectModel.ObservableCollection`1";
        const string prefix = "global::System.Collections.ObjectModel.ObservableCollection<";
        const string model = "public class Model { public global::System.Collections.ObjectModel.ObservableCollection<Payload> Value {get;set;} = null!; }";
        var sources = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            string source = (alias ? "using Values = global::System.Collections.ObjectModel.ObservableCollection<Payload>;" : "") + Payload + "public class Leaf { public int Number {get;set;} }" +
                "public class Model { public " + (alias ? "Values" : prefix + "Payload>") + " Value {get;set;} = null!; public " + prefix + "int> Numbers {get;set;} = null!; public " + prefix + "string?> Names {get;set;} = null!; public " + prefix + prefix + "Leaf>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true);
            var genuine = Framework(output);
            var properties = output.GetTypeByMetadataName("Model")!.GetMembers().OfType<IPropertySymbol>().ToArray();
            var nested = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(properties, p => string.Equals(p.Name, "Nested", StringComparison.Ordinal)).Type);
            var inner = Assert.IsAssignableFrom<INamedTypeSymbol>(nested.TypeArguments[0]);
            var targets = properties.Select(p => Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type)).Append(inner).ToArray();
            Assert.Equal(5, targets.Length);
            Assert.All(targets, t => Assert.True(SymbolEqualityComparer.Default.Equals(genuine, t.OriginalDefinition)));
            Assert.True(SymbolEqualityComparer.Default.Equals(output.GetTypeByMetadataName("Leaf"), inner.TypeArguments[0]));
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var helperSymbol = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetDeclaredSymbol(helper));
            Assert.Equal(Accessibility.Private, helperSymbol.DeclaredAccessibility); Assert.True(helperSymbol.IsStatic);
            Assert.True(helperSymbol.ReturnsVoid); Assert.Empty(helperSymbol.Parameters);
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(targets.Length, creations.Length);
            Assert.Empty(helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>());
            foreach (var target in targets)
            {
                var creation = Assert.Single(creations, c => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(c).Type, target));
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.Equal(Accessibility.Public, ctor.DeclaredAccessibility);
                Assert.True(SymbolEqualityComparer.Default.Equals(target, ctor.ContainingType));
                Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>(creation.Parent);
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2).ToArray();
            Assert.Equal(targets.Length, dependencies.Length);
            foreach (var target in targets)
            {
                var attribute = Assert.Single(dependencies, a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type));
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(attribute).Symbol);
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", ctor.ContainingType.ToDisplayString());
                var flag = Assert.IsAssignableFrom<IFieldSymbol>(semantic.GetSymbolInfo(attribute.ArgumentList!.Arguments[0].Expression).Symbol);
                Assert.Equal("PublicParameterlessConstructor", flag.Name);
                Assert.Equal("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", flag.ContainingType.ToDisplayString());
                Assert.Equal((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor,
                    Assert.IsType<int>(semantic.GetConstantValue(attribute.ArgumentList.Arguments[0].Expression).Value));
            }
            var field = Assert.IsAssignableFrom<IFieldSymbol>(Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers("__xmlInfo0")));
            Assert.Equal(6, field.GetAttributes().Length);
            Assert.Contains(field.GetAttributes(), a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal) &&
                a.ConstructorArguments.Length == 1 && string.Equals((string?)a.ConstructorArguments[0].Value, helperSymbol.Name, StringComparison.Ordinal));
            foreach (string name in new[] { "Payload", "Leaf" })
            {
                var type = output.GetTypeByMetadataName(name)!;
                var info = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Context")!.GetMembers(name).OfType<IPropertySymbol>()).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(type, Assert.Single(info.TypeArguments)));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(),
                call => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(call).Symbol, helperSymbol));
            Assert.DoesNotContain("new global::System.Collections.Generic.List<", tree.ToString());
            Assert.DoesNotContain("new global::System.Collections.ObjectModel.Collection<", tree.ToString());
            Assert.DoesNotContain(".Add(", tree.ToString()); Assert.DoesNotContain("MethodInvoker", tree.ToString());
            sources.Add(tree.ToString());
        }
        Assert.Equal(sources[0], sources[1]);
        const string fake = "namespace System.Collections.ObjectModel { public interface ObservableCollection<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignObservableCollection");
            var references = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var input = Input(source, references);
            using var pe = new MemoryStream(); EmitClean(input, pe);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(input.GetAssemblyOrModuleSymbol(foreign.Reference)) : input.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            Assert.Equal(Framework(input).ToDisplayString(), bound.ToDisplayString());
            Assert.False(SymbolEqualityComparer.Default.Equals(Framework(input), bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            Generate(source, false, references);
        }
        var duplicate = Foreign("namespace System.Collections.ObjectModel { public interface ObservableCollection<T> {} }", "UnusedObservableCollection");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference));
        Assert.True(SymbolEqualityComparer.Default.Equals(Framework(ambiguous), Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(ambiguous.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition));
        Generate(Payload + model, false, References.Append(duplicate.Reference));
        string shadow = "extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake;
        var shadowInput = Input(shadow);
        Assert.True(SymbolEqualityComparer.Default.Equals(Framework(shadowInput), Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(shadowInput.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition));
        Generate(shadow, false);
        Generate("public class Derived : global::System.Collections.ObjectModel.ObservableCollection<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        // Collection<T> and ReadOnlyCollection<T> (#1356) are supported; ReadOnlyObservableCollection<T> remains excluded.
        Generate("public class Model { public global::System.Collections.ObjectModel.Collection<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyCollection<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyObservableCollection<int> Value {get;set;} = null!; }", false);
        var frameworkReference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(global::System.Collections.ObjectModel.ObservableCollection<>).Assembly.Location, StringComparison.Ordinal));
        var aliasOnly = References.Select(r => r == frameworkReference
            ? r.WithProperties(MetadataReferenceProperties.Assembly.WithAliases(["framework"])) : r);
        Generate("extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);
        Generate("extern alias framework; public class System {} " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal), false);
        // Observable constructors must not depend on resolving an unrelated List definition.
        Generate(Payload + model + "namespace System.Collections.Generic { public class List<T> {} }", true);
        var unusedList = Foreign("namespace System.Collections.Generic { public class List<T> {} }", "UnusedList");
        Generate(Payload + model, true, References.Append(unusedList.Reference));
        Generate("public class Generic<T> { public global::System.Collections.ObjectModel.ObservableCollection<T> Value {get;set;} = null!; }", true, root: "Generic<int>");
        Generate("public class CustomList : global::System.Collections.Generic.List<int> {} public class Model { public CustomList Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.ObjectModel.ObservableCollection<int>");

        static INamedTypeSymbol Framework(CSharpCompilation compilation)
        {
            var reference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(global::System.Collections.ObjectModel.ObservableCollection<>).Assembly.Location, StringComparison.Ordinal));
            return Assert.IsAssignableFrom<IAssemblySymbol>(compilation.GetAssemblyOrModuleSymbol(reference)).GetTypeByMetadataName(family)!;
        }
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = Assert.Single(run.Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(run.Diagnostics.Select(d => d.Id), diagnostics.Select(d => d.Id), StringComparer.Ordinal);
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
    public void Current_SortedSet_identity_closure_and_five_closed_constructor_Add_roots_are_semantic()
    {
        const string family = "System.Collections.Generic.SortedSet`1";
        const string prefix = "global::System.Collections.Generic.SortedSet<";
        const string leaf = "public class Payload : global::System.IComparable<Payload> { public int Number {get;set;} public int CompareTo(Payload? other) => other is null ? 1 : Number.CompareTo(other.Number); }";
        const string model = "public class Model { public global::System.Collections.Generic.SortedSet<Payload> Value {get;set;} = null!; public global::System.Collections.Generic.SortedSet<int> Numbers {get;set;} = null!; public global::System.Collections.Generic.SortedSet<global::System.Collections.Generic.SortedSet<int>> Nested {get;set;} = null!; public global::System.Collections.Generic.SortedSet<global::System.Collections.Generic.SortedSet<Payload>> Objects {get;set;} = null!; public global::System.Collections.Generic.SortedSet<long> Wide {get;set;} = null!; }";
        var sources = new List<string>();
        foreach (bool alias in new[] { false, true })
        {
            var (output, tree) = Generate((alias ? "using Values = global::System.Collections.Generic.SortedSet<Payload>;" : "") + leaf +
                (alias ? model.Replace("public global::System.Collections.Generic.SortedSet<Payload> Value", "public Values Value", StringComparison.Ordinal) : model), true);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var genuine = output.GetTypeByMetadataName(family)!;
            var expected = output.GetTypeByMetadataName("Model")!.GetMembers().OfType<IPropertySymbol>().Select(p => p.Type).ToArray();
            Assert.Equal(5, expected.Length);
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            Assert.Equal(5, creations.Length);
            var helperSyntax = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var helper = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetDeclaredSymbol(helperSyntax));
            Assert.True(helper.IsStatic); Assert.True(helper.ReturnsVoid); Assert.Empty(helper.Parameters); Assert.Equal(Accessibility.Private, helper.DeclaredAccessibility);
            foreach (var target in expected)
                Assert.Single(creations, c => SymbolEqualityComparer.Default.Equals((semantic.GetSymbolInfo(c).Symbol as IMethodSymbol)?.ContainingType, target));
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(genuine, ctor.ContainingType.OriginalDefinition));
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.Equal(Accessibility.Public, ctor.DeclaredAccessibility);
                var invocation = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(creation.Parent!.Parent);
                var add = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(invocation).Symbol);
                Assert.Equal("Add", add.Name); Assert.Equal(SpecialType.System_Boolean, add.ReturnType.SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType, add.ContainingType));
                Assert.True(SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], Assert.Single(add.Parameters).Type));
                Assert.True(SymbolEqualityComparer.Default.Equals(helper, semantic.GetEnclosingSymbol(creation.SpanStart)));
                Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>(invocation.Parent);
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals((semantic.GetSymbolInfo(a).Symbol as IMethodSymbol)?.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(11, dependencies.Length);
            var helperDependency = Assert.Single(dependencies, a => a.ArgumentList!.Arguments.Count == 1);
            Assert.Equal(helper.Name, semantic.GetConstantValue(helperDependency.ArgumentList!.Arguments[0].Expression).Value);
            var closed = dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2).ToArray();
            Assert.Equal(10, closed.Length);
            foreach (var target in expected)
            {
                var pair = closed.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, target)).ToArray();
                Assert.Equal(2, pair.Length);
                Assert.Single(pair, a => semantic.GetConstantValue(a.ArgumentList!.Arguments[0].Expression).Value is string s && string.Equals(s, "Add", StringComparison.Ordinal));
                Assert.Single(pair, a => semantic.GetSymbolInfo(a.ArgumentList!.Arguments[0].Expression).Symbol is IFieldSymbol f && string.Equals(f.Name, "PublicParameterlessConstructor", StringComparison.Ordinal) && string.Equals(f.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", StringComparison.Ordinal));
            }
            Assert.Equal(5, syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Count(i =>
                semantic.GetSymbolInfo(i).Symbol is IMethodSymbol m && string.Equals(m.Name, "Add", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(m.ContainingType.OriginalDefinition, genuine)));
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), i => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(i).Symbol, helper));
            Assert.Contains(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>(), t => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(t.Type).Type, output.GetTypeByMetadataName("Payload")));
            Assert.Contains(output.GetTypeByMetadataName("Context")!.GetMembers().OfType<IPropertySymbol>(), p => string.Equals(p.Name, "Payload", StringComparison.Ordinal));
            sources.Add(tree.ToString());
        }
        Assert.Equal(sources[0], sources[1]);
        const string definition = "namespace System.Collections.Generic { public interface SortedSet<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignSortedSet");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + "System.Collections.Generic.SortedSet<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedSet<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)!;
            Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString()); Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("sortedset-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignSortedSet", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Generic { public interface SortedSet<T> {} }", "UnusedSortedSet");
        Generate(leaf + model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework; namespace System.Collections.Generic { public class SortedSet<T> {} } public class Model { public framework::System.Collections.Generic.SortedSet<int> Value {get;set;} = null!; }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference pe && string.Equals(pe.FilePath, typeof(SortedSet<>).Assembly.Location, StringComparison.Ordinal) ? pe.WithProperties(pe.Properties.WithAliases(["framework"])) : r);
        Generate("extern alias framework; public class Model { public framework::System.Collections.Generic.SortedSet<int> Value {get;set;} = null!; }", false, aliasOnly);
        foreach (string shadow in new[] { "List", "HashSet" })
        {
            var (_, tree) = Generate(leaf + model + "namespace System.Collections.Generic { public class " + shadow + "<T> {} }", true);
            Assert.Equal(sources[0], tree!.ToString());
        }
        // Comparability is native Add's concern, not a generator type restriction.
        Generate(Payload + "public class Model { public global::System.Collections.Generic.SortedSet<Payload> Value {get;set;} = null!; }", true);
        Generate("public class Payload : global::System.IComparable { public int CompareTo(object? other) => 0; } public class Model { public global::System.Collections.Generic.SortedSet<Payload> Value {get;set;} = null!; }", true);
        Generate("public class Derived : global::System.Collections.Generic.SortedSet<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        foreach (string type in new[] { "global::System.Collections.ObjectModel.Collection<int>", "global::System.Collections.ObjectModel.ObservableCollection<int>", "global::System.Collections.Generic.LinkedList<int>" })
            Generate("public class Model { public " + type + " Value {get;set;} = null!; }", true);
        // Integrated peer families (including IReadOnlySet<T> and ReadOnlyCollection<T> per #1356) are supported; ReadOnlyObservableCollection<T> remains excluded.
        Generate("public class Model { public global::System.Collections.Generic.IReadOnlySet<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyCollection<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyObservableCollection<int> Value {get;set;} = null!; }", false);
        Generate("", false, root: "global::System.Collections.Generic.SortedSet<int>");
        Generate("public class Model<T> {}", true, root: "Model<int>");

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
                .Single(r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)))!;
            var genuine = framework.GetTypeByMetadataName(name)!;
            Assert.NotNull(genuine); Assert.Equal(genuine.ToDisplayString(), bound.ToDisplayString());
            Assert.False(SymbolEqualityComparer.Default.Equals(genuine, bound));
            Assert.Contains(bound.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            if (dictionary)
            {
                var contract = string.Equals(family, "IDictionary", StringComparison.Ordinal) ? bound : Assert.Single(bound.AllInterfaces, i => string.Equals(i.MetadataName, "IDictionary`2", StringComparison.Ordinal));
                Assert.Contains(contract.AllInterfaces, i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            }
            string source = Run((metadata ? "metadata-" : "source-") + family, input, legacy ? [] : ["CXMLG002"], legacy ? 1 : 0,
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
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignCollections", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var type = assembly.GetType("Model", throwOnError: true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", throwOnError: true)!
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
        // Keep historical negatives only in the restricted legacy branch; current shapes have their own Facts.
        foreach (string type in new[] { "HashSet<Payload>", "Queue<Payload>", "Dictionary<int,Payload>" }.Where(t => legacy || string.Equals(t, "Dictionary<int,Payload>", StringComparison.Ordinal)))
            Run("unsupported-" + type, Input("using System.Collections.Generic; " + Payload + "public class Model { public " + type + " Value {get;set;} = null!; }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["CXMLG002", "CXMLG002"], 0);
        if (legacy)
            Run("unsupported-IReadOnlyDictionary<string,Payload>", Input("using System.Collections.Generic; " + Payload + "public class Model { public IReadOnlyDictionary<string,Payload> Value {get;set;} = null!; }")
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["CXMLG002"], 0);
        var ordinary = Foreign("namespace System.Collections.Generic { public interface IDictionary<TKey,TValue> {} }");
        Run("misleading-ordinary-model", Input("extern alias foreign; public class Model : foreign::System.Collections.Generic.IDictionary<int,object> { public int Value {get;set;} }", References.Append(ordinary.Reference))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), [], 1);
        if (!legacy)
        {
            var duplicateList = Foreign("namespace System.Collections.Generic { public class List<T> {} }", "UnusedCollections");
            Run("unused-foreign-definition-denies-genuine", Input(Payload + "public class Model { public global::System.Collections.Generic.List<Payload> Value {get;set;} = null!; }", References.Append(duplicateList.Reference))
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), ["CXMLG002", "CXMLG002"], 0);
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
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);
            Assert.Empty(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var item = Assert.Single(run.Results); Assert.Null(item.Exception);
            Assert.Equal(expected.Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal)); Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.All(run.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity)); Assert.Equal(generated, item.GeneratedSources.Length);
            Assert.Equal(input.SyntaxTrees, output.SyntaxTrees.Take(input.SyntaxTrees.Length));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            expectedOutputErrors ??= generated == 0 ? ["CS0534"] : [];
            Assert.Equal(expectedOutputErrors.Order(StringComparer.Ordinal), emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expectedOutputErrors.Length == 0, emitted.Success); Assert.Equal(emitted.Success, pe.Length != 0);
            rows.Add(label + " input-errors=[CS0534] generators=[" + string.Join(",", expected) + "] output=" + emitted.Success + " output-errors=[" + string.Join(",", expectedOutputErrors) + "]");
            return string.Join("\n", item.GeneratedSources.Select(s => s.SourceText.ToString()));
        }
    }

    private static void AssertGeneratedConsistentPerMode(List<string> generated)
    {
        Assert.Equal(6, generated.Count);
        Assert.Equal(generated[0], generated[1]);
        Assert.Equal(generated[0], generated[2]);
        Assert.Equal(generated[3], generated[4]);
        Assert.Equal(generated[3], generated[5]);
        Assert.DoesNotContain("SupportsFastDeserialize", generated[3], StringComparison.Ordinal);
        Assert.DoesNotContain("TryDeserialize(", generated[3], StringComparison.Ordinal);
        Assert.DoesNotContain("TrySerialize(", generated[3], StringComparison.Ordinal);
        Assert.DoesNotContain("Pending", generated[3], StringComparison.Ordinal);
    }

    private static string Hash(string source) => Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(source)));
    private static void Preservation(string source, string[] concrete)
    {
        Assert.Equal(concrete.Select(t => "new " + t + "();").Order(StringComparer.Ordinal), source.Split('\n').Select(l => l.TrimStart()).Where(l => l.StartsWith("new global::System.Collections.Generic.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(concrete.Select(t => "[global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(" + t + "))]").Order(StringComparer.Ordinal),
            source.Split('\n').Select(l => l.TrimStart()).Where(l => l.Contains("DynamicallyAccessedMemberTypes.PublicParameterlessConstructor", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Matches(@"private static void __xmlInfo0Collections\(\)\s*\{", source);
    }
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null, string name = "CollectionProbe") =>
        CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // Source-owned framework-name fixtures intentionally shadow metadata, but must bind explicitly above.
                specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["CS0436"] = ReportDiagnostic.Suppress }));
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
    public Dictionary<string, List<CollectionIdentityPayload>> Map { get; set; } = new(StringComparer.Ordinal);
}
[XmlSerializable(typeof(CollectionIdentityModel))]
public partial class CollectionIdentityContext : XmlSerializerContext { }
