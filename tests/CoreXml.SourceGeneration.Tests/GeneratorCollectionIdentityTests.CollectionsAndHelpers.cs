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
            dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2)
                    .Select(a => semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Order(StringComparer.Ordinal).ShouldBe(expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Order(StringComparer.Ordinal));
            foreach (var attribute in dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2))
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                expected.Any(t => SymbolEqualityComparer.Default.Equals(t, semantic.GetTypeInfo(typeOf.Type).Type)).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(n => semantic.GetSymbolInfo(n).Symbol is IMethodSymbol m && string.Equals(m.Name, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            string source = tree.ToString();
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Select(n => semantic.GetTypeInfo(n).Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Where(t => t is not null && t.StartsWith("global::System.Collections.Concurrent.ConcurrentDictionary<", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ShouldBe(expected.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Order(StringComparer.Ordinal));
            source.ShouldNotContain("MethodInvoker",Shouldly.Case.Sensitive); source.ShouldNotContain("global::System.Collections.Generic.Dictionary<",Shouldly.Case.Sensitive);
            source.ShouldContain("typeof(global::Leaf)",Shouldly.Case.Sensitive);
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
                        var constructor = method.Module.ResolveMethod(BitConverter.ToInt32(il, i)).ShouldBeAssignableTo<ConstructorInfo>()!;
                        i += 4; constructor.GetParameters().ShouldBeEmpty();
                        constructor.DeclaringType!.GetGenericTypeDefinition().ShouldBe(typeof(ConcurrentDictionary<,>));
                        targets.Add(constructor.DeclaringType);
                    }
                    else (opcode is 0x00 or 0x26 or 0x2a).ShouldBeTrue("Only nop/pop/ret may accompany the five newobj edges; no call/Add.");
                }
                targets.Count.ShouldBe(5);
                targets.OrderBy(t => t.ToString(), StringComparer.Ordinal).ShouldBe(assembly.GetType("Model")!.GetProperties().Select(p => p.PropertyType).OrderBy(t => t.ToString(), StringComparer.Ordinal));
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
                            getter.Module.ResolveMethod(BitConverter.ToInt32(body, i)).ShouldNotBe(method);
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
        generated[1].ShouldBe(generated[0]);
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
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(bound, Framework(output).GetTypeByMetadataName(family)).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
        }
        var duplicate = Foreign("namespace System.Collections.Concurrent { public interface ConcurrentDictionary<TKey,TValue> {} }", "UnusedConcurrentDictionary", probeReferences);
        Generate(model, false, probeReferences.Append(duplicate.Reference));
        Generate("extern alias framework; " + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        foreach (string constructor in new[] { "public Dictionary() {}", "private Dictionary() {}" })
        {
            var (_, tree) = Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> { " + constructor + " } }", true);
            tree!.ToString().ShouldContain("new " + dictionary + "<string, int>();",Shouldly.Case.Sensitive);
            tree.ToString().ShouldNotContain("new global::System.Collections.Generic.Dictionary<",Shouldly.Case.Sensitive);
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

        static INamedTypeSymbol Property(CSharpCompilation compilation) => (INamedTypeSymbol)compilation.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type;
        static IAssemblySymbol Framework(CSharpCompilation compilation) => (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(
            compilation.References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ConcurrentDictionary<,>).Assembly.Location, StringComparison.Ordinal)))!;
        (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references ?? probeReferences).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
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
            creations.Length.ShouldBe(3);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(linkedList, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                var call = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var addLast = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                addLast.Name.ShouldBe("AddLast"); addLast.ReturnsVoid.ShouldBeFalse();
                var returnType = addLast.ReturnType.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(node, returnType.OriginalDefinition).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], returnType.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
                addLast.Parameters.ShouldHaveSingleItem().Name.ShouldBe("value");
                call.ArgumentList.Arguments.ShouldHaveSingleItem().NameColon!.Name.Identifier.ValueText.ShouldBe("value");
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, addLast.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], addLast.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
            }
            var closedTargets = creations.Select(c => semantic.GetSymbolInfo(c).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType).ToArray();
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 && semantic.GetConstantValue(a.ArgumentList.Arguments[0].Expression).Value is string s && string.Equals(s, "AddLast", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(3);
            foreach (var attribute in attributes)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                var target = semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(linkedList, target.OriginalDefinition).ShouldBeTrue();
                closedTargets.Where(t => SymbolEqualityComparer.Default.Equals(t, target)).ShouldHaveSingleItem();
            }
            foreach (var target in closedTargets)
                attributes.Where(a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type)).ShouldHaveSingleItem();
            var constructors = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2 &&
                    string.Equals(semantic.GetSymbolInfo(a).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.Parameters[0].Type.ToDisplayString(),
                        "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", StringComparison.Ordinal)).ToArray();
            constructors.Length.ShouldBe(3);
            foreach (var attribute in constructors)
            {
                semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var typeOf = attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem();
                var target = semantic.GetTypeInfo(typeOf.Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(linkedList, target.OriginalDefinition).ShouldBeTrue();
                closedTargets.Where(t => SymbolEqualityComparer.Default.Equals(t, target)).ShouldHaveSingleItem();
            }
            foreach (var target in closedTargets)
                constructors.Where(a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type)).ShouldHaveSingleItem();
            generated.Add(tree.ToString());
        }
        generated[1].ShouldBe(generated[0]);
        const string definition = "namespace System.Collections.Generic { public interface LinkedList<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignLinkedList");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + Namespace + "LinkedList<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(Namespace + "LinkedList`1")).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(LinkedList<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(Namespace + "LinkedList`1")!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("linked-list-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignLinkedList", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            var targets = properties.Select(p => p.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!).ToArray();
            targets.Length.ShouldBe(4);
            targets.ShouldAllMatch(t => SymbolEqualityComparer.Default.Equals(genuine, t.OriginalDefinition).ShouldBeTrue());
            var nested = properties.Where(p => string.Equals(p.Name, "Nested", StringComparison.Ordinal)).ShouldHaveSingleItem().Type;
            SymbolEqualityComparer.Default.Equals(nested.ShouldBeAssignableTo<INamedTypeSymbol>()!.TypeArguments[0], properties.Where(p => string.Equals(p.Name, "Numbers", StringComparison.Ordinal)).ShouldHaveSingleItem().Type).ShouldBeTrue();
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var helperSymbol = semantic.GetDeclaredSymbol(helper).ShouldBeAssignableTo<IMethodSymbol>()!;
            helperSymbol.DeclaredAccessibility.ShouldBe(Accessibility.Private); helperSymbol.IsStatic.ShouldBeTrue();
            helperSymbol.ReturnsVoid.ShouldBeTrue(); helperSymbol.Parameters.ShouldBeEmpty();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(targets.Length);
            helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ShouldBeEmpty();
            foreach (var target in targets)
            {
                var creation = creations.Where(c => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(c).Type, target)).ShouldHaveSingleItem();
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                ctor.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                SymbolEqualityComparer.Default.Equals(target, ctor.ContainingType).ShouldBeTrue();
                creation.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>();
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2).ToArray();
            dependencies.Length.ShouldBe(targets.Length);
            foreach (var target in targets)
            {
                var attribute = dependencies.Where(a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type)).ShouldHaveSingleItem();
                var ctor = semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var flag = semantic.GetSymbolInfo(attribute.ArgumentList!.Arguments[0].Expression).Symbol.ShouldBeAssignableTo<IFieldSymbol>()!;
                flag.Name.ShouldBe("PublicParameterlessConstructor");
                flag.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes");
                semantic.GetConstantValue(attribute.ArgumentList.Arguments[0].Expression).Value.ShouldBeOfType<int>().ShouldBe((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
            }
            var field = output.GetTypeByMetadataName("Context")!.GetMembers("__xmlInfo0").ShouldHaveSingleItem().ShouldBeAssignableTo<IFieldSymbol>()!;
            field.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal) &&
                a.ConstructorArguments.Length == 1 && string.Equals((string?)a.ConstructorArguments[0].Value, helperSymbol.Name, StringComparison.Ordinal)).ShouldBeTrue();
            var payload = output.GetTypeByMetadataName("Payload")!;
            var payloadInfo = output.GetTypeByMetadataName("Context")!.GetMembers("Payload").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
            SymbolEqualityComparer.Default.Equals(payload, payloadInfo.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(call => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(call).Symbol, helperSymbol)).ShouldBeFalse();
            tree.ToString().ShouldNotContain("new global::System.Collections.Generic.List<",Shouldly.Case.Sensitive);
            tree.ToString().ShouldNotContain(".Add(",Shouldly.Case.Sensitive); tree.ToString().ShouldNotContain("MethodInvoker",Shouldly.Case.Sensitive);
            sources.Add(tree.ToString());
        }
        sources[1].ShouldBe(sources[0]);
        const string fake = "namespace System.Collections.ObjectModel { public interface Collection<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignObjectModelCollection");
            var references = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var input = Input(source, references);
            using var pe = new MemoryStream(); EmitClean(input, pe);
            var bound = input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? input.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : input.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            bound.ToDisplayString().ShouldBe(Framework(input).ToDisplayString());
            SymbolEqualityComparer.Default.Equals(Framework(input), bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            Generate(source, false, references);
        }
        var duplicate = Foreign("namespace System.Collections.ObjectModel { public interface Collection<T> {} }", "UnusedObjectModelCollection");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference));
        SymbolEqualityComparer.Default.Equals(Framework(ambiguous), ambiguous.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
        Generate(Payload + model, false, References.Append(duplicate.Reference));
        string shadow = "extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake;
        var shadowInput = Input(shadow);
        SymbolEqualityComparer.Default.Equals(Framework(shadowInput), shadowInput.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
        Generate(shadow, false);
        Generate("public class Derived : global::System.Collections.ObjectModel.Collection<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        // Observable members are supported by the integrated generator; readonly observables remain excluded.
        Generate("public class Model { public global::System.Collections.ObjectModel.ObservableCollection<int> Value {get;set;} = null!; }", true);
        Generate("public class Model { public global::System.Collections.ObjectModel.ReadOnlyObservableCollection<int> Value {get;set;} = null!; }", false);
        Generate("", true, root: "global::System.Collections.ObjectModel.Collection<int>");

        static INamedTypeSymbol Framework(CSharpCompilation compilation)
        {
            var reference = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(global::System.Collections.ObjectModel.Collection<>).Assembly.Location, StringComparison.Ordinal));
            return compilation.GetAssemblyOrModuleSymbol(reference).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)!;
        }
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            NUnit.Framework.Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(run.Diagnostics.Select(d => d.Id)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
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
            var nested = properties.Where(p => string.Equals(p.Name, "Nested", StringComparison.Ordinal)).ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
            var inner = nested.TypeArguments[0].ShouldBeAssignableTo<INamedTypeSymbol>()!;
            var targets = properties.Select(p => p.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!).Append(inner).ToArray();
            targets.Length.ShouldBe(5);
            targets.ShouldAllMatch(t => SymbolEqualityComparer.Default.Equals(genuine, t.OriginalDefinition).ShouldBeTrue());
            SymbolEqualityComparer.Default.Equals(output.GetTypeByMetadataName("Leaf"), inner.TypeArguments[0]).ShouldBeTrue();
            var semantic = output.GetSemanticModel(tree!); var syntax = tree!.GetRoot();
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var helperSymbol = semantic.GetDeclaredSymbol(helper).ShouldBeAssignableTo<IMethodSymbol>()!;
            helperSymbol.DeclaredAccessibility.ShouldBe(Accessibility.Private); helperSymbol.IsStatic.ShouldBeTrue();
            helperSymbol.ReturnsVoid.ShouldBeTrue(); helperSymbol.Parameters.ShouldBeEmpty();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(targets.Length);
            helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ShouldBeEmpty();
            foreach (var target in targets)
            {
                var creation = creations.Where(c => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(c).Type, target)).ShouldHaveSingleItem();
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                ctor.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                SymbolEqualityComparer.Default.Equals(target, ctor.ContainingType).ShouldBeTrue();
                creation.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>();
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => a.ArgumentList?.Arguments.Count == 2).ToArray();
            dependencies.Length.ShouldBe(targets.Length);
            foreach (var target in targets)
            {
                var attribute = dependencies.Where(a => SymbolEqualityComparer.Default.Equals(target,
                    semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type)).ShouldHaveSingleItem();
                var ctor = semantic.GetSymbolInfo(attribute).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute");
                var flag = semantic.GetSymbolInfo(attribute.ArgumentList!.Arguments[0].Expression).Symbol.ShouldBeAssignableTo<IFieldSymbol>()!;
                flag.Name.ShouldBe("PublicParameterlessConstructor");
                flag.ContainingType.ToDisplayString().ShouldBe("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes");
                semantic.GetConstantValue(attribute.ArgumentList.Arguments[0].Expression).Value.ShouldBeOfType<int>().ShouldBe((int)global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
            }
            var field = output.GetTypeByMetadataName("Context")!.GetMembers("__xmlInfo0").ShouldHaveSingleItem().ShouldBeAssignableTo<IFieldSymbol>()!;
            field.GetAttributes().Length.ShouldBe(6);
            field.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal) &&
                a.ConstructorArguments.Length == 1 && string.Equals((string?)a.ConstructorArguments[0].Value, helperSymbol.Name, StringComparison.Ordinal)).ShouldBeTrue();
            foreach (string name in new[] { "Payload", "Leaf" })
            {
                var type = output.GetTypeByMetadataName(name)!;
                var info = output.GetTypeByMetadataName("Context")!.GetMembers(name).OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(type, info.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(call => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(call).Symbol, helperSymbol)).ShouldBeFalse();
            tree.ToString().ShouldNotContain("new global::System.Collections.Generic.List<",Shouldly.Case.Sensitive);
            tree.ToString().ShouldNotContain("new global::System.Collections.ObjectModel.Collection<",Shouldly.Case.Sensitive);
            tree.ToString().ShouldNotContain(".Add(",Shouldly.Case.Sensitive); tree.ToString().ShouldNotContain("MethodInvoker",Shouldly.Case.Sensitive);
            sources.Add(tree.ToString());
        }
        sources[1].ShouldBe(sources[0]);
        const string fake = "namespace System.Collections.ObjectModel { public interface ObservableCollection<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + fake, "ForeignObservableCollection");
            var references = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var input = Input(source, references);
            using var pe = new MemoryStream(); EmitClean(input, pe);
            var bound = input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? input.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : input.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            bound.ToDisplayString().ShouldBe(Framework(input).ToDisplayString());
            SymbolEqualityComparer.Default.Equals(Framework(input), bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            Generate(source, false, references);
        }
        var duplicate = Foreign("namespace System.Collections.ObjectModel { public interface ObservableCollection<T> {} }", "UnusedObservableCollection");
        var ambiguous = Input(Payload + model, References.Append(duplicate.Reference));
        SymbolEqualityComparer.Default.Equals(Framework(ambiguous), ambiguous.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
        Generate(Payload + model, false, References.Append(duplicate.Reference));
        string shadow = "extern alias framework; " + Payload + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake;
        var shadowInput = Input(shadow);
        SymbolEqualityComparer.Default.Equals(Framework(shadowInput), shadowInput.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition).ShouldBeTrue();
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
            return compilation.GetAssemblyOrModuleSymbol(reference).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)!;
        }
        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, string root = "Model")
        {
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal)));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var run = driver.GetRunResult(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            NUnit.Framework.Assert.That(diagnostics.Select(d => d.Id), Is.EqualTo(run.Diagnostics.Select(d => d.Id)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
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
            expected.Length.ShouldBe(5);
            var creations = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
                .Where(c => c.Type.ToString().StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            creations.Length.ShouldBe(5);
            var helperSyntax = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var helper = semantic.GetDeclaredSymbol(helperSyntax).ShouldBeAssignableTo<IMethodSymbol>()!;
            helper.IsStatic.ShouldBeTrue(); helper.ReturnsVoid.ShouldBeTrue(); helper.Parameters.ShouldBeEmpty(); helper.DeclaredAccessibility.ShouldBe(Accessibility.Private);
            foreach (var target in expected)
                creations.Where(c => SymbolEqualityComparer.Default.Equals((semantic.GetSymbolInfo(c).Symbol as IMethodSymbol)?.ContainingType, target)).ShouldHaveSingleItem();
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                SymbolEqualityComparer.Default.Equals(genuine, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                ctor.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                var invocation = creation.Parent!.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>();
                var add = semantic.GetSymbolInfo(invocation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                add.Name.ShouldBe("Add"); add.ReturnType.SpecialType.ShouldBe(SpecialType.System_Boolean);
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType, add.ContainingType).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(ctor.ContainingType.TypeArguments[0], add.Parameters.ShouldHaveSingleItem().Type).ShouldBeTrue();
                SymbolEqualityComparer.Default.Equals(helper, semantic.GetEnclosingSymbol(creation.SpanStart)).ShouldBeTrue();
                invocation.Parent.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>();
            }
            var dependencies = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals((semantic.GetSymbolInfo(a).Symbol as IMethodSymbol)?.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            dependencies.Length.ShouldBe(11);
            var helperDependency = dependencies.Where(a => a.ArgumentList!.Arguments.Count == 1).ShouldHaveSingleItem();
            semantic.GetConstantValue(helperDependency.ArgumentList!.Arguments[0].Expression).Value.ShouldBe(helper.Name);
            var closed = dependencies.Where(a => a.ArgumentList!.Arguments.Count == 2).ToArray();
            closed.Length.ShouldBe(10);
            foreach (var target in expected)
            {
                var pair = closed.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type, target)).ToArray();
                pair.Length.ShouldBe(2);
                pair.Where(a => semantic.GetConstantValue(a.ArgumentList!.Arguments[0].Expression).Value is string s && string.Equals(s, "Add", StringComparison.Ordinal)).ShouldHaveSingleItem();
                pair.Where(a => semantic.GetSymbolInfo(a.ArgumentList!.Arguments[0].Expression).Symbol is IFieldSymbol f && string.Equals(f.Name, "PublicParameterlessConstructor", StringComparison.Ordinal) && string.Equals(f.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", StringComparison.Ordinal)).ShouldHaveSingleItem();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Count(i =>
                semantic.GetSymbolInfo(i).Symbol is IMethodSymbol m && string.Equals(m.Name, "Add", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(m.ContainingType.OriginalDefinition, genuine)).ShouldBe(5);
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(i => SymbolEqualityComparer.Default.Equals(semantic.GetSymbolInfo(i).Symbol, helper)).ShouldBeFalse();
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any(t => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(t.Type).Type, output.GetTypeByMetadataName("Payload"))).ShouldBeTrue();
            output.GetTypeByMetadataName("Context")!.GetMembers().OfType<IPropertySymbol>().Any(p => string.Equals(p.Name, "Payload", StringComparison.Ordinal)).ShouldBeTrue();
            sources.Add(tree.ToString());
        }
        sources[1].ShouldBe(sources[0]);
        const string definition = "namespace System.Collections.Generic { public interface SortedSet<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework; " + definition, "ForeignSortedSet");
            string source = "extern alias framework; " + (metadata ? "extern alias foreign; " : "") + Payload +
                "public class Model { public " + (metadata ? "foreign::" : "global::") + "System.Collections.Generic.SortedSet<Payload> Value {get;set;} = null!; }" + (metadata ? "" : definition);
            var refs = metadata ? References.Append(foreign.Reference) : References;
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(SortedSet<>).Assembly.Location, StringComparison.Ordinal));
            var genuine = output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)!;
            bound.ToDisplayString().ShouldBe(genuine.ToDisplayString()); SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("sortedset-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignSortedSet", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            tree!.ToString().ShouldBe(sources[0]);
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
            var property = input.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem();
            var bound = property.Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            string name = Namespace + family + (dictionary ? "`2" : "`1");
            var owner = metadata ? (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(foreign.Reference)! : input.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(name)).ShouldBeTrue();
            var framework = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(References.OfType<PortableExecutableReference>()
                .Single(r => string.Equals(r.FilePath, typeof(List<>).Assembly.Location, StringComparison.Ordinal)))!;
            var genuine = framework.GetTypeByMetadataName(name)!;
            genuine.ShouldNotBeNull(); bound.ToDisplayString().ShouldBe(genuine.ToDisplayString());
            SymbolEqualityComparer.Default.Equals(genuine, bound).ShouldBeFalse();
            bound.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            if (dictionary)
            {
                var contract = string.Equals(family, "IDictionary", StringComparison.Ordinal) ? bound : bound.AllInterfaces.Where(i => string.Equals(i.MetadataName, "IDictionary`2", StringComparison.Ordinal)).ShouldHaveSingleItem();
                contract.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ShouldBeTrue();
            }
            string source = Run((metadata ? "metadata-" : "source-") + family, input, legacy ? [] : ["CXMLG002"], legacy ? 1 : 0,
                legacy && !metadata && (family is "List" or "Dictionary" or "IDictionary") ? ["CS0144"] : null);
            if (legacy)
            {
                source.ShouldContain("typeof(global::Payload)",Shouldly.Case.Sensitive);
                source.ShouldContain(dictionary ? "Dictionary<string, global::Payload>" : "List<global::Payload>",Shouldly.Case.Sensitive);
                source.ShouldContain("__xmlInfo0Collections",Shouldly.Case.Sensitive);
            }
            else source.ShouldBe("");
            var runtime = Input(models, references); using var pe = new MemoryStream(); EmitClean(runtime, pe);
            var load = new AssemblyLoadContext("collection-shape-fixture", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignCollections", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var type = assembly.GetType("Model", throwOnError: true)!.GetProperty("Value")!.PropertyType;
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", throwOnError: true)!
                    .GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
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
            source.ShouldContain("typeof(global::Payload)",Shouldly.Case.Sensitive);
            Preservation(source, [dictionary ? "global::System.Collections.Generic.Dictionary<string, global::Payload>" : "global::System.Collections.Generic.List<global::Payload>"]);
            rows.Add("genuine-source-sha256 genuine-alias-" + family + "=" + Hash(source));
        }
        string nested = Run("genuine-nested-fqn", Input(Payload + "public class Model { public global::System.Collections.Generic.List<global::System.Collections.Generic.Dictionary<string,global::System.Collections.Generic.IReadOnlyList<Payload>>> Value {get;set;} = null!; }")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration)), [], 1);
        Preservation(nested, ["global::System.Collections.Generic.List<global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.IReadOnlyList<global::Payload>>>",
            "global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.IReadOnlyList<global::Payload>>", "global::System.Collections.Generic.List<global::Payload>"]);
        nested.ShouldContain("typeof(global::Payload)",Shouldly.Case.Sensitive);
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
            Matches(single, candidate).ShouldBeTrue(); Matches(Input("public class Anchor {}"), candidate).ShouldBeFalse();
            var ambiguous = Input("public class Anchor {}", References.Append(a.Reference).Append(b.Reference));
            Matches(ambiguous, ((IAssemblySymbol)ambiguous.GetAssemblyOrModuleSymbol(a.Reference)!).GetTypeByMetadataName("Proof.Definition")!).ShouldBeFalse();
            var forwarder = Foreign("extern alias foreign; [assembly:global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(foreign::Proof.Definition))]", "ProofFacade", References.Append(a.Reference));
            var forwarded = Input("public class Anchor {}", References.Append(a.Reference).Append(forwarder.Reference));
            var facade = (IAssemblySymbol)forwarded.GetAssemblyOrModuleSymbol(forwarder.Reference)!;
            facade.GetTypeByMetadataName("Proof.Definition").ShouldBeNull(); facade.ResolveForwardedType("Proof.Definition").ShouldNotBeNull();
            Matches(forwarded, ((IAssemblySymbol)forwarded.GetAssemblyOrModuleSymbol(a.Reference)!).GetTypeByMetadataName("Proof.Definition")!).ShouldBeTrue();
            var missingTarget = Input("public class Anchor {}", References.Append(forwarder.Reference));
            Matches(missingTarget, candidate).ShouldBeFalse();
            rows.Add("dependency-policy=unique/missing/ambiguous/duplicate-forwarder/missing-forward-target");
        }
        string result = string.Join("\n", rows); Console.WriteLine(result); return result;

        string Run(string label, CSharpCompilation input, string[] expected, int generated, string[]? expectedOutputErrors = null)
        {
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty();
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var item = run.Results.ShouldHaveSingleItem(); item.Exception.ShouldBeNull();
            run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal)); diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
            run.Diagnostics.ShouldAllMatch(d => d.Severity.ShouldBe(DiagnosticSeverity.Error)); item.GeneratedSources.Length.ShouldBe(generated);
            output.SyntaxTrees.Take(input.SyntaxTrees.Length).ShouldBe(input.SyntaxTrees);
            output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty();
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            expectedOutputErrors ??= generated == 0 ? ["CS0534"] : [];
            emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expectedOutputErrors.Order(StringComparer.Ordinal));
            emitted.Success.ShouldBe(expectedOutputErrors.Length == 0); (pe.Length != 0).ShouldBe(emitted.Success);
            rows.Add(label + " input-errors=[CS0534] generators=[" + string.Join(",", expected) + "] output=" + emitted.Success + " output-errors=[" + string.Join(",", expectedOutputErrors) + "]");
            return string.Join("\n", item.GeneratedSources.Select(s => s.SourceText.ToString()));
        }
    }

    private static void AssertGeneratedConsistentPerMode(List<string> generated)
    {
        generated.Count.ShouldBe(6);
        generated[1].ShouldBe(generated[0]);
        generated[2].ShouldBe(generated[0]);
        generated[4].ShouldBe(generated[3]);
        generated[5].ShouldBe(generated[3]);
        generated[3].ShouldNotContain("SupportsFastDeserialize",Shouldly.Case.Sensitive);
        generated[3].ShouldNotContain("TryDeserialize(",Shouldly.Case.Sensitive);
        generated[3].ShouldNotContain("TrySerialize(",Shouldly.Case.Sensitive);
        generated[3].ShouldNotContain("Pending",Shouldly.Case.Sensitive);
    }

    private static string Hash(string source) => Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(source)));
    private static void Preservation(string source, string[] concrete)
    {
        SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var helper = root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
            .Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
        helper.Modifiers.Any(m => m.IsKind(SyntaxKind.PrivateKeyword)).ShouldBeTrue();
        helper.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)).ShouldBeTrue();
        helper.ReturnType.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.PredefinedTypeSyntax>().Keyword.IsKind(SyntaxKind.VoidKeyword).ShouldBeTrue();
        helper.ParameterList.Parameters.ShouldBeEmpty();
        helper.Body.ShouldNotBeNull();

        helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()
            .Select(c => c.Type.ToString())
            .Where(t => t.StartsWith("global::System.Collections.Generic.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ShouldBe(concrete.Order(StringComparer.Ordinal));

        root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
            .Where(a => a.ArgumentList is { Arguments.Count: 2 } &&
                        a.ArgumentList.Arguments[0].Expression.ToString().Contains("DynamicallyAccessedMemberTypes.PublicParameterlessConstructor", StringComparison.Ordinal))
            .Select(a =>
            {
                a.Name.ToString().ShouldBe("global::System.Diagnostics.CodeAnalysis.DynamicDependency");
                a.ArgumentList!.Arguments[0].Expression.ToString().ShouldBe("global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor");
                return a.ArgumentList.Arguments[1].Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Type.ToString();
            })
            .Order(StringComparer.Ordinal)
            .ShouldBe(concrete.Order(StringComparer.Ordinal));
    }
    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null, string name = "CollectionProbe") =>
        CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // Source-owned framework-name fixtures intentionally shadow metadata, but must bind explicitly above.
                specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["CS0436"] = ReportDiagnostic.Suppress }));
    private static void EmitClean(CSharpCompilation input, Stream pe)
    {
        var result = input.Emit(pe); result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics)); pe.Length.ShouldNotBe(0);
        result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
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
