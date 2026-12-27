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
    public void Current_IImmutableList_declared_interface_and_concrete_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "IImmutableList`1";
        const string model = "public class Model { public global::System.Collections.Immutable.IImmutableList<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.IImmutableList<int>;" : "";
            string valueType = spelling == 0 ? "IImmutableList<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.IImmutableList<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.IImmutableList<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.IImmutableList<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.IImmutableList<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.IImmutableList<global::System.Collections.Immutable.IImmutableList<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var declared = output.GetTypeByMetadataName(family)!; declared.TypeKind.ShouldBe(TypeKind.Interface);
            var native = output.GetTypeByMetadataName(immutable + "ImmutableList`1")!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableList")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(semantic.GetSymbolInfo(a).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(6);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            ctorTargets.Length.ShouldBe(5);
            foreach (var attribute in ctorTargets)
            {
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var target = semantic.GetTypeInfo(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition).ShouldBeTrue();
            }
            foreach (var item in expectedItems)
                ctorTargets.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type, builder.Construct(item))).ShouldHaveSingleItem();
            semantic.GetConstantValue(attributes.Except(ctorTargets).ShouldHaveSingleItem().ArgumentList!.Arguments[0].Expression).Value.ShouldBe("__xmlInfo0Collections");
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(10);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); calls.Length.ShouldBe(5);
            foreach (var call in calls)
            {
                var method = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                method.Name.ShouldBe("CreateRange"); method.IsStatic.ShouldBeTrue(); method.DeclaredAccessibility.ShouldBe(Accessibility.Public); method.Arity.ShouldBe(1);
                SymbolEqualityComparer.Default.Equals(factory, method.ContainingType).ShouldBeTrue();
                var item = method.TypeArguments.ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType).ShouldBeTrue();
                var parameter = method.Parameters.ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                parameter.OriginalDefinition.SpecialType.ShouldBe(SpecialType.System_Collections_Generic_IEnumerable_T);
                SymbolEqualityComparer.Default.Equals(item, parameter.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-interface-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Activator.CreateInstance(contextType).ShouldBeAssignableTo<XmlSerializerContext>()!;
                context.GetTypeInfo(leafType).ShouldNotBeNull();
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableList<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); dependencies.Length.ShouldBe(6);
                foreach (var item in items) dependencies.Where(d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor).ShouldHaveSingleItem();
                dependencies.Where(d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null).ShouldHaveSingleItem();
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); constructors.Length.ShouldBe(10);
                foreach (var item in items) constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0).ShouldBe(2);
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); factories.Length.ShouldBe(5);
                foreach (var edge in factories)
                {
                    (edge.Token & unchecked((int)0xff000000)).ShouldBe(0x2b000000); // closed generic MethodSpec, not a name-only edge
                    var method = edge.Target.ShouldBeAssignableTo<MethodInfo>()!;
                    method.DeclaringType.ShouldBe(typeof(ImmutableList)); method.Name.ShouldBe("CreateRange"); method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeTrue();
                    method.IsGenericMethod.ShouldBeTrue(); method.IsGenericMethodDefinition.ShouldBeFalse();
                    var item = method.GetGenericArguments().ShouldHaveSingleItem(); items.ShouldContain(item);
                    method.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(item));
                    method.ReturnType.ShouldBe(typeof(ImmutableList<>).MakeGenericType(item));
                    var definition = method.GetGenericMethodDefinition(); var parameter = definition.GetGenericArguments().ShouldHaveSingleItem();
                    definition.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(parameter));
                    definition.ReturnType.ShouldBe(typeof(ImmutableList<>).MakeGenericType(parameter));
                }
                foreach (var item in items) factories.Where(e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item })).ShouldHaveSingleItem();
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Edges(method).Any(e => e.Target.Equals(compiledHelper)).ShouldBeFalse();
                const string xml = "<Model><Value><Item>3</Item><Item>4</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = modelType.GetProperty("Value")!.GetValue(copy).ShouldBeOfType<ImmutableList<int>>(); values.ToArray().ShouldBe(new[] { 3, 4, 3 });
                modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType().ShouldBe(typeof(ImmutableList<>).MakeGenericType(leafType));
                leafType.GetProperty("N")!.GetValue(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>().ShouldHaveSingleItem()).ShouldBe(7);
                modelType.GetProperty("Nested")!.GetValue(copy).ShouldBeOfType<ImmutableList<IImmutableList<int>>>().ShouldHaveSingleItem().ToArray().ShouldBe(new[] { 8 });
                XmlSerializer.Serialize(copy, modelType, context).ShouldContain("<Item>3</Item><Item>4</Item><Item>3</Item>",Shouldly.Case.Sensitive);
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface IImmutableList<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableListInterface");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableList<>).Assembly.Location, StringComparison.Ordinal));
            SymbolEqualityComparer.Default.Equals(bound, output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)).ShouldBeFalse();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-interface-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableListInterface", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                type.GetGenericTypeDefinition().ShouldNotBe(typeof(IImmutableList<>));
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface IImmutableList<T> {} }", "UnusedImmutableList");
        Generate(model, false, References.Append(duplicate.Reference));
        // The declared interface is genuine, but its concrete return/preservation target must ALSO be unique and globally bound.
        var duplicateConcrete = Foreign("namespace System.Collections.Immutable { public class ImmutableList<T> {} }", "UnusedConcreteImmutableList");
        Generate(model, false, References.Append(duplicateConcrete.Reference));
        Generate(model + "namespace System.Collections.Immutable { public class ImmutableList<T> {} }", false);
        Generate("public interface Derived : global::System.Collections.Immutable.IImmutableList<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        var withoutImmutable = References.Where(r => r is not PortableExecutableReference p || !string.Equals(p.FilePath, typeof(IImmutableList<>).Assembly.Location, StringComparison.Ordinal)).ToArray();
        const string interfaceDefinition = "namespace System.Collections.Immutable { public interface IImmutableList<T> : global::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (string definition in new[] { interfaceDefinition, interfaceDefinition + "namespace System.Collections.Immutable { public class ImmutableList<T> {} public static class ImmutableList { public static ImmutableList<T> CreateRange<T>(global::System.Collections.Generic.IEnumerable<T> items) => throw new global::System.NotSupportedException(); } }" })
        {
            var incomplete = Foreign(definition, "IncompleteImmutableInterfacePair", withoutImmutable);
            Generate(model, false, withoutImmutable.Append(incomplete.Reference.WithAliases(["global", "framework"])));
        }
        var genericRoot = Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(global::System.Collections.Immutable.IImmutableList<int>)", StringComparison.Ordinal)));
        GeneratorDriver rootDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        rootDriver = rootDriver.RunGeneratorsAndUpdateCompilation(genericRoot, out _, out var rootDiagnostics);
        rootDriver.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        rootDiagnostics.ShouldNotBeEmpty(); rootDiagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableList<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableList { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableList<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree : null);
        }
        // Decode operands, resolving generic context explicitly. Constructors are MethodBase, not void-return MethodInfo.
        static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token, MethodBase Target)> Edges(MethodBase method)
        {
            var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
            var codes = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
                .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode)).Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
            for (int i = 0; i < bytes.Length;)
            {
                ushort code = bytes[i++]; if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
                var op = codes[code]; int start = i;
                int size = op.OperandType switch
                {
                    System.Reflection.Emit.OperandType.InlineNone => 0,
                    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                    System.Reflection.Emit.OperandType.InlineVar => 2,
                    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                    System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, start),
                    _ => 4
                };
                i += size; i.ShouldBeInRange(0,bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }


    [Test]
    public void Current_ImmutableSortedDictionary_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableSortedDictionary`2";
        var nativeReferences = NativeReferences();
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableSortedDictionary<string,int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableSortedDictionary<string,int>;" : "";
            string valueType = spelling == 0 ? "ImmutableSortedDictionary<string,int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableSortedDictionary<string,int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedDictionary<string,string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedDictionary<string,int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedDictionary<string,Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedDictionary<string,global::System.Collections.Immutable.ImmutableSortedDictionary<string,int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableSortedDictionary")!;
            factory.IsStatic.ShouldBeTrue(); factory.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            SymbolEqualityComparer.Default.Equals(native.ContainingAssembly, factory.ContainingAssembly).ShouldBeTrue();
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.SortedDictionary`2")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(semantic.GetSymbolInfo(a).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(6);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            ctorTargets.Length.ShouldBe(5);
            foreach (var attribute in ctorTargets)
            {
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var target = semantic.GetTypeInfo(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition).ShouldBeTrue();
            }
            foreach (var item in expectedItems)
                ctorTargets.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type, builder.Construct(output.GetSpecialType(SpecialType.System_String), item))).ShouldHaveSingleItem();
            semantic.GetConstantValue(attributes.Except(ctorTargets).ShouldHaveSingleItem().ArgumentList!.Arguments[0].Expression).Value.ShouldBe("__xmlInfo0Collections");
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(10); helper.Body!.Statements.Count.ShouldBe(10);
            creations.Count(c => c.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax).ShouldBe(5);
            creations.Count(c => c.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.ArgumentSyntax).ShouldBe(5);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); calls.Length.ShouldBe(5);
            foreach (var call in calls)
            {
                var method = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                method.Name.ShouldBe("CreateRange"); method.IsStatic.ShouldBeTrue(); method.DeclaredAccessibility.ShouldBe(Accessibility.Public); method.Arity.ShouldBe(2);
                method.MethodKind.ShouldBe(MethodKind.Ordinary); method.ReturnsByRef.ShouldBeFalse(); method.ReturnsByRefReadonly.ShouldBeFalse();
                method.Parameters.ShouldHaveSingleItem().RefKind.ShouldBe(RefKind.None);
                SymbolEqualityComparer.Default.Equals(factory, method.ContainingType).ShouldBeTrue();
                method.TypeArguments[0].SpecialType.ShouldBe(SpecialType.System_String); var item = method.TypeArguments[1];
                SymbolEqualityComparer.Default.Equals(native.Construct(output.GetSpecialType(SpecialType.System_String), item), method.ReturnType).ShouldBeTrue();
                var parameter = method.Parameters.ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                parameter.OriginalDefinition.SpecialType.ShouldBe(SpecialType.System_Collections_Generic_IEnumerable_T);
                var pair = parameter.TypeArguments.ShouldHaveSingleItem().ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(output.GetTypeByMetadataName("System.Collections.Generic.KeyValuePair`2"), pair.OriginalDefinition).ShouldBeTrue();
                pair.TypeArguments[0].SpecialType.ShouldBe(SpecialType.System_String);
                SymbolEqualityComparer.Default.Equals(item, pair.TypeArguments[1]).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Activator.CreateInstance(contextType).ShouldBeAssignableTo<XmlSerializerContext>()!;
                context.GetTypeInfo(leafType).ShouldNotBeNull();
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableSortedDictionary<string,int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); dependencies.Length.ShouldBe(6);
                foreach (var item in items) dependencies.Where(d => d.Type == typeof(SortedDictionary<,>).MakeGenericType(typeof(string), item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor).ShouldHaveSingleItem();
                dependencies.Where(d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null).ShouldHaveSingleItem();
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray(); edges.Length.ShouldBe(15);
                edges.Any(e => e.Target.DeclaringType is { IsGenericType: true } declaring && declaring.GetGenericTypeDefinition() == typeof(ImmutableSortedDictionary<,>)).ShouldBeFalse();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); constructors.Length.ShouldBe(10);
                foreach (var item in items) constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(SortedDictionary<,>).MakeGenericType(typeof(string), item) && c.GetParameters().Length == 0).ShouldBe(2);
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); factories.Length.ShouldBe(5);
                foreach (var edge in factories)
                {
                    (edge.Token & unchecked((int)0xff000000)).ShouldBe(0x2b000000); // closed generic MethodSpec, not a name-only edge
                    var method = edge.Target.ShouldBeAssignableTo<MethodInfo>()!;
                    method.DeclaringType.ShouldBe(typeof(ImmutableSortedDictionary)); method.Name.ShouldBe("CreateRange"); method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeTrue();
                    method.IsGenericMethod.ShouldBeTrue(); method.IsGenericMethodDefinition.ShouldBeFalse();
                    method.GetGenericArguments().Length.ShouldBe(2); method.GetGenericArguments()[0].ShouldBe(typeof(string)); var item = method.GetGenericArguments()[1]; items.ShouldContain(item);
                    method.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(typeof(string), item)));
                    method.ReturnType.ShouldBe(typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), item));
                    var definition = method.GetGenericMethodDefinition(); var parameters = definition.GetGenericArguments(); parameters.Length.ShouldBe(2);
                    definition.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(parameters)));
                    definition.ReturnType.ShouldBe(typeof(ImmutableSortedDictionary<,>).MakeGenericType(parameters));
                }
                foreach (var item in items) factories.Where(e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { typeof(string), item })).ShouldHaveSingleItem();
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Edges(method).Any(e => e.Target.Equals(compiledHelper)).ShouldBeFalse();
                const string xml = "<Model><Value><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Value><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='outer'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = modelType.GetProperty("Value")!.GetValue(copy).ShouldBeOfType<ImmutableSortedDictionary<string,int>>(); NUnit.Framework.Assert.That(values.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); values["a"].ShouldBe(1); values["b"].ShouldBe(2);
                modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType().ShouldBe(typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), leafType));
                leafType.GetProperty("N")!.GetValue(((System.Collections.IDictionary)modelType.GetProperty("Leaves")!.GetValue(copy)!)["leaf"]).ShouldBe(7);
                modelType.GetProperty("Nested")!.GetValue(copy).ShouldBeOfType<ImmutableSortedDictionary<string,ImmutableSortedDictionary<string,int>>>()["outer"]["inner"].ShouldBe(8);
                XmlSerializer.Serialize(copy, modelType, context).ShouldContain("<Value>1</Value>",Shouldly.Case.Sensitive);
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableSortedDictionary<TKey,TValue> : global::System.Collections.Generic.IEnumerable<TValue> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign(fake, "ForeignImmutableSortedDictionary", nativeReferences);
            var refs = metadata ? nativeReferences.Append(foreign.Reference) : nativeReferences;
            string source = (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            var frameworkRef = nativeReferences.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableSortedDictionary<,>).Assembly.Location, StringComparison.Ordinal));
            SymbolEqualityComparer.Default.Equals(bound, output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)).ShouldBeFalse();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableSortedDictionary", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                type.GetGenericTypeDefinition().ShouldNotBe(typeof(ImmutableSortedDictionary<,>));
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableSortedDictionary<TKey,TValue> {} }", "UnusedImmutableSortedDictionary", nativeReferences);
        Generate(model, false, nativeReferences.Append(duplicate.Reference));
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static immutable::System.Collections.Immutable.ImmutableSortedDictionary<TKey,TValue> CreateRange<TKey,TValue>(global::System.Collections.Generic.SortedDictionary<TKey,TValue> items) where TKey : notnull => throw new global::System.NotSupportedException();" })
            Generate("extern alias immutable;" + model + "namespace System.Collections.Immutable { public static class ImmutableSortedDictionary { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> {} }", true);
        Generate(model + "namespace System.Collections.Generic { public class SortedDictionary<TKey,TValue> {} }", false);
        var aliasOnly = nativeReferences.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableSortedDictionary<,>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["immutable"]) : r).ToArray();
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal), false, aliasOnly);
        Generate(model.Replace("ImmutableSortedDictionary<string,int>", "ImmutableSortedDictionary<int,int>", StringComparison.Ordinal), false);

        // Alias only the defining immutable assembly; do not hide ambiguity behind aliases on every CLR reference.
        // These are trusted symbol references, not publisher authentication.
        static MetadataReference[] NativeReferences() => References.Select(r => r is PortableExecutableReference p && !p.Properties.Aliases.Contains("core", StringComparer.Ordinal)
            ? p.WithAliases(string.Equals(p.FilePath, typeof(ImmutableSortedDictionary<,>).Assembly.Location, StringComparison.Ordinal) ? ["global", "immutable"] : ["global"]) : r).ToArray();

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references ?? NativeReferences()).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree : null);
        }
        // Decode operands, resolving generic context explicitly. Constructors are MethodBase, not void-return MethodInfo.
        static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token, MethodBase Target)> Edges(MethodBase method)
        {
            var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
            var codes = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
                .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode)).Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
            for (int i = 0; i < bytes.Length;)
            {
                ushort code = bytes[i++]; if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
                var op = codes[code]; int start = i;
                int size = op.OperandType switch
                {
                    System.Reflection.Emit.OperandType.InlineNone => 0,
                    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                    System.Reflection.Emit.OperandType.InlineVar => 2,
                    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                    System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, start),
                    _ => 4
                };
                i += size; i.ShouldBeInRange(0,bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }


    [Test]
    public void Current_ImmutableSortedSet_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableSortedSet`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableSortedSet<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableSortedSet<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableSortedSet<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableSortedSet<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedSet<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedSet<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedSet<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableSortedSet<global::System.Collections.Immutable.ImmutableSortedSet<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableSortedSet")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(semantic.GetSymbolInfo(a).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(6);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            ctorTargets.Length.ShouldBe(5);
            foreach (var attribute in ctorTargets)
            {
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var target = semantic.GetTypeInfo(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition).ShouldBeTrue();
            }
            foreach (var item in expectedItems)
                ctorTargets.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type, builder.Construct(item))).ShouldHaveSingleItem();
            semantic.GetConstantValue(attributes.Except(ctorTargets).ShouldHaveSingleItem().ArgumentList!.Arguments[0].Expression).Value.ShouldBe("__xmlInfo0Collections");
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(10);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); calls.Length.ShouldBe(5);
            foreach (var call in calls)
            {
                var method = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                method.Name.ShouldBe("CreateRange"); method.IsStatic.ShouldBeTrue(); method.DeclaredAccessibility.ShouldBe(Accessibility.Public); method.Arity.ShouldBe(1);
                SymbolEqualityComparer.Default.Equals(factory, method.ContainingType).ShouldBeTrue();
                var item = method.TypeArguments.ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType).ShouldBeTrue();
                var parameter = method.Parameters.ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                parameter.OriginalDefinition.SpecialType.ShouldBe(SpecialType.System_Collections_Generic_IEnumerable_T);
                SymbolEqualityComparer.Default.Equals(item, parameter.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("ImmutableSortedSet-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Activator.CreateInstance(contextType).ShouldBeAssignableTo<XmlSerializerContext>()!;
                context.GetTypeInfo(leafType).ShouldNotBeNull();
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableSortedSet<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); dependencies.Length.ShouldBe(6);
                foreach (var item in items) dependencies.Where(d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor).ShouldHaveSingleItem();
                dependencies.Where(d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null).ShouldHaveSingleItem();
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); constructors.Length.ShouldBe(10);
                foreach (var item in items) constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0).ShouldBe(2);
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); factories.Length.ShouldBe(5);
                foreach (var edge in factories)
                {
                    (edge.Token & unchecked((int)0xff000000)).ShouldBe(0x2b000000); // closed generic MethodSpec, not a name-only edge
                    var method = edge.Target.ShouldBeAssignableTo<MethodInfo>()!;
                    method.DeclaringType.ShouldBe(typeof(ImmutableSortedSet)); method.Name.ShouldBe("CreateRange"); method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeTrue();
                    method.IsGenericMethod.ShouldBeTrue(); method.IsGenericMethodDefinition.ShouldBeFalse();
                    var item = method.GetGenericArguments().ShouldHaveSingleItem(); items.ShouldContain(item);
                    method.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(item));
                    method.ReturnType.ShouldBe(typeof(ImmutableSortedSet<>).MakeGenericType(item));
                    var definition = method.GetGenericMethodDefinition(); var parameter = definition.GetGenericArguments().ShouldHaveSingleItem();
                    definition.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(parameter));
                    definition.ReturnType.ShouldBe(typeof(ImmutableSortedSet<>).MakeGenericType(parameter));
                }
                foreach (var item in items) factories.Where(e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item })).ShouldHaveSingleItem();
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Edges(method).Any(e => e.Target.Equals(compiledHelper)).ShouldBeFalse();
                const string xml = "<Model><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = modelType.GetProperty("Value")!.GetValue(copy).ShouldBeOfType<ImmutableSortedSet<int>>(); values.ToArray().ShouldBe(new[] { 1, 2, 3 });
                modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType().ShouldBe(typeof(ImmutableSortedSet<>).MakeGenericType(leafType));
                leafType.GetProperty("N")!.GetValue(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>().ShouldHaveSingleItem()).ShouldBe(7);
                modelType.GetProperty("Nested")!.GetValue(copy).ShouldBeOfType<ImmutableSortedSet<ImmutableSortedSet<int>>>().ShouldHaveSingleItem().ToArray().ShouldBe(new[] { 8 });
                XmlSerializer.Serialize(copy, modelType, context).ShouldContain("<Item>1</Item><Item>2</Item><Item>3</Item>",Shouldly.Case.Sensitive);
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableSortedSet<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableSortedSet");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableSortedSet<>).Assembly.Location, StringComparison.Ordinal));
            SymbolEqualityComparer.Default.Equals(bound, output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)).ShouldBeFalse();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableSortedSet-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableSortedSet", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                type.GetGenericTypeDefinition().ShouldNotBe(typeof(ImmutableSortedSet<>));
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableSortedSet<T> {} }", "UnusedImmutableSortedSet");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableSortedSet<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableSortedSet { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableSortedSet<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree : null);
        }
        // Decode operands, resolving generic context explicitly. Constructors are MethodBase, not void-return MethodInfo.
        static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token, MethodBase Target)> Edges(MethodBase method)
        {
            var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
            var codes = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
                .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode)).Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
            for (int i = 0; i < bytes.Length;)
            {
                ushort code = bytes[i++]; if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
                var op = codes[code]; int start = i;
                int size = op.OperandType switch
                {
                    System.Reflection.Emit.OperandType.InlineNone => 0,
                    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                    System.Reflection.Emit.OperandType.InlineVar => 2,
                    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                    System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, start),
                    _ => 4
                };
                i += size; i.ShouldBeInRange(0,bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }



    [Test]
    public void Current_ImmutableArray_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableArray`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableArray<int> Value {get;set;} = default!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableArray<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableArray<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableArray<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = default!; public global::System.Collections.Immutable.ImmutableArray<int>? Maybe {get;set;} public global::System.Collections.Immutable.ImmutableArray<string?> Text {get;set;} = default!; public global::System.Collections.Immutable.ImmutableArray<int?> Nullable {get;set;} = default!; public global::System.Collections.Immutable.ImmutableArray<Leaf> Leaves {get;set;} = default!; public global::System.Collections.Immutable.ImmutableArray<global::System.Collections.Immutable.ImmutableArray<int>> Nested {get;set;} = default!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!; native.TypeKind.ShouldBe(TypeKind.Struct);
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableArray")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(semantic.GetSymbolInfo(a).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!.ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            attributes.Length.ShouldBe(6);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            ctorTargets.Length.ShouldBe(5);
            foreach (var attribute in ctorTargets)
            {
                semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value.ShouldBe((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                var target = semantic.GetTypeInfo(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition).ShouldBeTrue();
            }
            foreach (var item in expectedItems)
                ctorTargets.Where(a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().ShouldHaveSingleItem().Type).Type, builder.Construct(item))).ShouldHaveSingleItem();
            semantic.GetConstantValue(attributes.Except(ctorTargets).ShouldHaveSingleItem().ArgumentList!.Arguments[0].Expression).Value.ShouldBe("__xmlInfo0Collections");
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            creations.Length.ShouldBe(10);
            foreach (var creation in creations)
            {
                var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                ctor.MethodKind.ShouldBe(MethodKind.Constructor); ctor.Parameters.ShouldBeEmpty();
                SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition).ShouldBeTrue();
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); calls.Length.ShouldBe(5);
            foreach (var call in calls)
            {
                var method = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                method.Name.ShouldBe("CreateRange"); method.IsStatic.ShouldBeTrue(); method.DeclaredAccessibility.ShouldBe(Accessibility.Public); method.Arity.ShouldBe(1);
                SymbolEqualityComparer.Default.Equals(factory, method.ContainingType).ShouldBeTrue();
                var item = method.TypeArguments.ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType).ShouldBeTrue();
                var parameter = method.Parameters.ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!;
                parameter.OriginalDefinition.SpecialType.ShouldBe(SpecialType.System_Collections_Generic_IEnumerable_T);
                SymbolEqualityComparer.Default.Equals(item, parameter.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            }
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().Any(c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("ImmutableArray-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Activator.CreateInstance(contextType).ShouldBeAssignableTo<XmlSerializerContext>()!;
                context.GetTypeInfo(leafType).ShouldNotBeNull();
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableArray<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); dependencies.Length.ShouldBe(6);
                foreach (var item in items) dependencies.Where(d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor).ShouldHaveSingleItem();
                dependencies.Where(d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null).ShouldHaveSingleItem();
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); constructors.Length.ShouldBe(10);
                foreach (var item in items) constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0).ShouldBe(2);
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); factories.Length.ShouldBe(5);
                foreach (var edge in factories)
                {
                    (edge.Token & unchecked((int)0xff000000)).ShouldBe(0x2b000000); // closed generic MethodSpec, not a name-only edge
                    var method = edge.Target.ShouldBeAssignableTo<MethodInfo>()!;
                    method.DeclaringType.ShouldBe(typeof(ImmutableArray)); method.Name.ShouldBe("CreateRange"); method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeTrue();
                    method.IsGenericMethod.ShouldBeTrue(); method.IsGenericMethodDefinition.ShouldBeFalse();
                    var item = method.GetGenericArguments().ShouldHaveSingleItem(); items.ShouldContain(item);
                    method.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(item));
                    method.ReturnType.ShouldBe(typeof(ImmutableArray<>).MakeGenericType(item));
                    var definition = method.GetGenericMethodDefinition(); var parameter = definition.GetGenericArguments().ShouldHaveSingleItem();
                    definition.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(IEnumerable<>).MakeGenericType(parameter));
                    definition.ReturnType.ShouldBe(typeof(ImmutableArray<>).MakeGenericType(parameter));
                }
                foreach (var item in items) factories.Where(e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item })).ShouldHaveSingleItem();
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Edges(method).Any(e => e.Target.Equals(compiledHelper)).ShouldBeFalse();
                const string xml = "<Model><Maybe><Item>4</Item></Maybe><Text/><Nullable/><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = modelType.GetProperty("Value")!.GetValue(copy).ShouldBeOfType<ImmutableArray<int>>(); values.ToArray().ShouldBe(new[] { 1, 2, 3 });
                modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType().ShouldBe(typeof(ImmutableArray<>).MakeGenericType(leafType));
                leafType.GetProperty("N")!.GetValue(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>().ShouldHaveSingleItem()).ShouldBe(7);
                modelType.GetProperty("Nested")!.GetValue(copy).ShouldBeOfType<ImmutableArray<ImmutableArray<int>>>().ShouldHaveSingleItem().ToArray().ShouldBe(new[] { 8 });
                modelType.GetProperty("Maybe")!.GetValue(copy).ShouldBeOfType<ImmutableArray<int>>().ToArray().ShouldBe(new[] { 4 });
                XmlSerializer.Serialize(copy, modelType, context).ShouldContain("<Item>1</Item><Item>2</Item><Item>3</Item>",Shouldly.Case.Sensitive);
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableArray<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableArray");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().ShouldHaveSingleItem().Type.ShouldBeAssignableTo<INamedTypeSymbol>()!.OriginalDefinition;
            var owner = metadata ? output.GetAssemblyOrModuleSymbol(foreign.Reference).ShouldBeAssignableTo<IAssemblySymbol>()! : output.Assembly;
            SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)).ShouldBeTrue();
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableArray<>).Assembly.Location, StringComparison.Ordinal));
            SymbolEqualityComparer.Default.Equals(bound, output.GetAssemblyOrModuleSymbol(frameworkRef).ShouldBeAssignableTo<IAssemblySymbol>()!.GetTypeByMetadataName(family)).ShouldBeFalse();
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableArray-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableArray", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                type.GetGenericTypeDefinition().ShouldNotBe(typeof(ImmutableArray<>));
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException.ShouldBeOfType<NotSupportedException>();
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableArray<T> {} }", "UnusedImmutableArray");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableArray<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableArray { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        Generate("extern alias core; public class Model { [core::CoreXml.Serialization.XmlAttribute(\"value\")] public global::System.Collections.Immutable.ImmutableArray<int>? Value {get;set;} }", false);
        Generate("extern alias core; public class Model { [core::CoreXml.Serialization.XmlText] public global::System.Collections.Immutable.ImmutableArray<int> Value {get;set;} }", false);
        Generate("public class Model {}", true, root: "global::System.Collections.Immutable.ImmutableArray<int>");
        Generate("public class Model {}", true, root: "global::System.Collections.Immutable.ImmutableArray<int>?");
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableArray<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false, string? root = null)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            if (root is not null) registration = registration.Replace("typeof(Model)", "typeof(" + root + ")", StringComparison.Ordinal);
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            NUnit.Framework.Assert.That(input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = driver.GetRunResult().Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.GeneratedSources.Length.ShouldBe(accepted ? 1 : 0);
            driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { diagnostics.ShouldBeEmpty(); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                diagnostics.ShouldNotBeEmpty(); diagnostics.ShouldAllMatch(d => { d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error); });
                NUnit.Framework.Assert.That(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            }
            return ((CSharpCompilation)updated, accepted ? result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree : null);
        }
        // Decode operands, resolving generic context explicitly. Constructors are MethodBase, not void-return MethodInfo.
        static IEnumerable<(System.Reflection.Emit.OpCode Op, int Token, MethodBase Target)> Edges(MethodBase method)
        {
            var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
            var codes = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
                .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode)).Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
            for (int i = 0; i < bytes.Length;)
            {
                ushort code = bytes[i++]; if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
                var op = codes[code]; int start = i;
                int size = op.OperandType switch
                {
                    System.Reflection.Emit.OperandType.InlineNone => 0,
                    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar => 1,
                    System.Reflection.Emit.OperandType.InlineVar => 2,
                    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR => 8,
                    System.Reflection.Emit.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, start),
                    _ => 4
                };
                i += size; i.ShouldBeInRange(0,bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }



    private static readonly MetadataReference Core = ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerContext).Assembly.Location))
        .WithAliases(["global", "core"]);
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References =
        [.. CoreXml.TestSupport.RoslynTestReferences.WithoutCore.Select(r => ((PortableExecutableReference)r).WithAliases(["global", "framework"])), Core];
    private const string Registration = "extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}";
    private const string Payload = "public class Payload { public int Number {get;set;} }";
    private const string Namespace = "System.Collections.Generic.";

    [Test]
    public void Collection_definitions_match_Core_dependency_symbols_not_display_names()
    {
        Check(new XmlSerializerGenerator(), legacy: false);
        var value = new CollectionIdentityModel { Items = [new() { Number = 7 }], Map = new(StringComparer.Ordinal) { ["key"] = [new() { Number = 11 }] } };
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(CollectionIdentityModel))!;
        var manual = new XmlTypeInfo(typeof(CollectionIdentityModel), reflection.RootName.Name, static () => new CollectionIdentityModel(), reflection.Properties, reflection.RootName.Namespace);
        var generated = CollectionIdentityContext.Default.CollectionIdentityModel;
        var wires = new[] { reflection, manual, generated }.Select(info => XmlSerializer.Serialize(value, new XmlSerializerOptions(), info)).ToArray();
        wires[1].ShouldBe(wires[0]); wires[2].ShouldBe(wires[0]);
        foreach (var info in new[] { reflection, manual, generated })
        {
            var copy = XmlSerializer.Deserialize(wires[0], new XmlSerializerOptions(), info).ShouldBeOfType<CollectionIdentityModel>();
            copy.Items.ShouldHaveSingleItem().Number.ShouldBe(7); copy.Map["key"].ShouldHaveSingleItem().Number.ShouldBe(11);
        }
    }
}
