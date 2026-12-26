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
    public void Current_ImmutableList_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableList`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableList<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableList<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableList<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableList<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableList<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableList<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableList<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableList<global::System.Collections.Immutable.ImmutableList<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableList")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, attributes.Length);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            Assert.Equal(5, ctorTargets.Length);
            foreach (var attribute in ctorTargets)
            {
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition));
            }
            foreach (var item in expectedItems)
                Assert.Single(ctorTargets, a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, builder.Construct(item)));
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(Assert.Single(attributes.Except(ctorTargets)).ArgumentList!.Arguments[0].Expression).Value);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(10, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition));
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); Assert.Equal(5, calls.Length);
            foreach (var call in calls)
            {
                var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("CreateRange", method.Name); Assert.True(method.IsStatic); Assert.Equal(Accessibility.Public, method.DeclaredAccessibility); Assert.Equal(1, method.Arity);
                Assert.True(SymbolEqualityComparer.Default.Equals(factory, method.ContainingType));
                var item = Assert.Single(method.TypeArguments);
                Assert.True(SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType));
                var parameter = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(method.Parameters).Type);
                Assert.Equal(SpecialType.System_Collections_Generic_IEnumerable_T, parameter.OriginalDefinition.SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(item, Assert.Single(parameter.TypeArguments)));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal));
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableList<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableList), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableList<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableList<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Item>3</Item><Item>4</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableList<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 3, 4, 3 }, values.ToArray());
                Assert.Equal(typeof(ImmutableList<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableList<ImmutableList<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>3</Item><Item>4</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableList<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableList");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableList<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableList", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableList<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableList<T> {} }", "UnusedImmutableList");
        Generate(model, false, References.Append(duplicate.Reference));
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
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? Assert.Single(result.GeneratedSources).SyntaxTree : null);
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
                i += size; Assert.InRange(i, 0, bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }

    [Fact]
    public void Current_ImmutableQueue_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableQueue`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableQueue<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableQueue<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableQueue<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableQueue<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableQueue<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableQueue<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableQueue<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableQueue<global::System.Collections.Immutable.ImmutableQueue<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableQueue")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, attributes.Length);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            Assert.Equal(5, ctorTargets.Length);
            foreach (var attribute in ctorTargets)
            {
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition));
            }
            foreach (var item in expectedItems)
                Assert.Single(ctorTargets, a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, builder.Construct(item)));
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(Assert.Single(attributes.Except(ctorTargets)).ArgumentList!.Arguments[0].Expression).Value);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(10, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition));
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); Assert.Equal(5, calls.Length);
            foreach (var call in calls)
            {
                var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("CreateRange", method.Name); Assert.True(method.IsStatic); Assert.Equal(Accessibility.Public, method.DeclaredAccessibility); Assert.Equal(1, method.Arity);
                Assert.True(SymbolEqualityComparer.Default.Equals(factory, method.ContainingType));
                var item = Assert.Single(method.TypeArguments);
                Assert.True(SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType));
                var parameter = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(method.Parameters).Type);
                Assert.Equal(SpecialType.System_Collections_Generic_IEnumerable_T, parameter.OriginalDefinition.SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(item, Assert.Single(parameter.TypeArguments)));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal));
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("ImmutableQueue-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableQueue<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableQueue), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableQueue<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableQueue<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableQueue<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 1, 2, 3 }, values.ToArray());
                Assert.Equal(typeof(ImmutableQueue<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableQueue<ImmutableQueue<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>1</Item><Item>2</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableQueue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableQueue");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableQueue<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableQueue-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableQueue", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableQueue<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableQueue<T> {} }", "UnusedImmutableQueue");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableQueue<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableQueue { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableQueue<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? Assert.Single(result.GeneratedSources).SyntaxTree : null);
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
                i += size; Assert.InRange(i, 0, bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }


    [Fact]
    public void Current_ImmutableStack_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableStack`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableStack<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableStack<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableStack<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableStack<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableStack<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableStack<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableStack<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableStack<global::System.Collections.Immutable.ImmutableStack<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableStack")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, attributes.Length);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            Assert.Equal(5, ctorTargets.Length);
            foreach (var attribute in ctorTargets)
            {
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition));
            }
            foreach (var item in expectedItems)
                Assert.Single(ctorTargets, a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, builder.Construct(item)));
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(Assert.Single(attributes.Except(ctorTargets)).ArgumentList!.Arguments[0].Expression).Value);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(10, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition));
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); Assert.Equal(5, calls.Length);
            foreach (var call in calls)
            {
                var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("CreateRange", method.Name); Assert.True(method.IsStatic); Assert.Equal(Accessibility.Public, method.DeclaredAccessibility); Assert.Equal(1, method.Arity);
                Assert.True(SymbolEqualityComparer.Default.Equals(factory, method.ContainingType));
                var item = Assert.Single(method.TypeArguments);
                Assert.True(SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType));
                var parameter = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(method.Parameters).Type);
                Assert.Equal(SpecialType.System_Collections_Generic_IEnumerable_T, parameter.OriginalDefinition.SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(item, Assert.Single(parameter.TypeArguments)));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal));
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("ImmutableStack-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableStack<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableStack), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableStack<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableStack<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableStack<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 3, 2, 1 }, values.ToArray());
                Assert.Equal(typeof(ImmutableStack<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableStack<ImmutableStack<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>3</Item><Item>2</Item><Item>1</Item>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableStack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableStack");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableStack<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableStack-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableStack", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableStack<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableStack<T> {} }", "UnusedImmutableStack");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableStack<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableStack { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableStack<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? Assert.Single(result.GeneratedSources).SyntaxTree : null);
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
                i += size; Assert.InRange(i, 0, bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }


    [Fact]
    public void Current_ImmutableHashSet_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableHashSet`1";
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableHashSet<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableHashSet<int>;" : "";
            string valueType = spelling == 0 ? "ImmutableHashSet<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableHashSet<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableHashSet<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableHashSet<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableHashSet<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableHashSet<global::System.Collections.Immutable.ImmutableHashSet<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableHashSet")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, attributes.Length);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            Assert.Equal(5, ctorTargets.Length);
            foreach (var attribute in ctorTargets)
            {
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition));
            }
            foreach (var item in expectedItems)
                Assert.Single(ctorTargets, a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, builder.Construct(item)));
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(Assert.Single(attributes.Except(ctorTargets)).ArgumentList!.Arguments[0].Expression).Value);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(10, creations.Length);
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition));
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); Assert.Equal(5, calls.Length);
            foreach (var call in calls)
            {
                var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("CreateRange", method.Name); Assert.True(method.IsStatic); Assert.Equal(Accessibility.Public, method.DeclaredAccessibility); Assert.Equal(1, method.Arity);
                Assert.True(SymbolEqualityComparer.Default.Equals(factory, method.ContainingType));
                var item = Assert.Single(method.TypeArguments);
                Assert.True(SymbolEqualityComparer.Default.Equals(native.Construct(item), method.ReturnType));
                var parameter = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(method.Parameters).Type);
                Assert.Equal(SpecialType.System_Collections_Generic_IEnumerable_T, parameter.OriginalDefinition.SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(item, Assert.Single(parameter.TypeArguments)));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal));
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-hashset-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableHashSet<int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(List<>).MakeGenericType(item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray();
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(List<>).MakeGenericType(item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableHashSet), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableHashSet<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableHashSet<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Item>3</Item><Item>4</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableHashSet<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.True(values.SetEquals(new[] { 3, 4 })); Assert.Equal(2, values.Count);
                Assert.Equal(typeof(ImmutableHashSet<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableHashSet<ImmutableHashSet<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Equal(new[] { "3", "4" }, global::System.Xml.Linq.XElement.Parse(XmlSerializer.Serialize(copy, modelType, context)).Element("Value")!.Elements("Item").Select(e => e.Value).OrderBy(v => v, StringComparer.Ordinal), StringComparer.Ordinal);
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableHashSet<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableHashSet");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableHashSet<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-hashset-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableHashSet", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableHashSet<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableHashSet<T> {} }", "UnusedImmutableHashSet");
        Generate(model, false, References.Append(duplicate.Reference));
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static framework::System.Collections.Immutable.ImmutableHashSet<T> CreateRange<T>(framework::System.Collections.Generic.List<T> items) => throw new global::System.NotSupportedException();" })
            Generate("extern alias framework;" + model + "namespace System.Collections.Immutable { public static class ImmutableHashSet { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", false);
        var aliasOnly = References.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableHashSet<>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["framework"]) : r).ToArray();
        Generate("extern alias framework;" + model.Replace("global::", "framework::", StringComparison.Ordinal), false, aliasOnly);

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? Assert.Single(result.GeneratedSources).SyntaxTree : null);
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
                i += size; Assert.InRange(i, 0, bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }


    [Fact]
    public void Current_ImmutableDictionary_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "ImmutableDictionary`2";
        var nativeReferences = NativeReferences();
        const string model = "public class Model { public global::System.Collections.Immutable.ImmutableDictionary<string,int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var defaultGenerated = new List<string>();
        var metadataGenerated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.ImmutableDictionary<string,int>;" : "";
            string valueType = spelling == 0 ? "ImmutableDictionary<string,int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.ImmutableDictionary<string,int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.ImmutableDictionary<string,string?> Text {get;set;} = null!; public global::System.Collections.Immutable.ImmutableDictionary<string,int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.ImmutableDictionary<string,Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.ImmutableDictionary<string,global::System.Collections.Immutable.ImmutableDictionary<string,int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var native = output.GetTypeByMetadataName(family)!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableDictionary")!;
            Assert.True(factory.IsStatic); Assert.Equal(Accessibility.Public, factory.DeclaredAccessibility);
            Assert.True(SymbolEqualityComparer.Default.Equals(native.ContainingAssembly, factory.ContainingAssembly));
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, native.Construct(output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Int32)) };
            var attributes = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
                .Where(a => string.Equals(Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(a).Symbol).ContainingType.ToDisplayString(), "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute", StringComparison.Ordinal)).ToArray();
            Assert.Equal(6, attributes.Length);
            var ctorTargets = attributes.Where(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Any()).ToArray();
            Assert.Equal(5, ctorTargets.Length);
            foreach (var attribute in ctorTargets)
            {
                Assert.Equal((int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, semantic.GetConstantValue(attribute.ArgumentList!.Arguments[0].Expression).Value);
                var target = Assert.IsAssignableFrom<INamedTypeSymbol>(semantic.GetTypeInfo(Assert.Single(attribute.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, target.OriginalDefinition));
            }
            foreach (var item in expectedItems)
                Assert.Single(ctorTargets, a => SymbolEqualityComparer.Default.Equals(semantic.GetTypeInfo(Assert.Single(a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>()).Type).Type, builder.Construct(output.GetSpecialType(SpecialType.System_String), item)));
            Assert.Equal("__xmlInfo0Collections", semantic.GetConstantValue(Assert.Single(attributes.Except(ctorTargets)).ArgumentList!.Arguments[0].Expression).Value);
            var helper = Assert.Single(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>(), m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal));
            var creations = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().ToArray();
            Assert.Equal(10, creations.Length); Assert.Equal(10, helper.Body!.Statements.Count);
            Assert.Equal(5, creations.Count(c => c.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax));
            Assert.Equal(5, creations.Count(c => c.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.ArgumentSyntax));
            foreach (var creation in creations)
            {
                var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
                Assert.Equal(MethodKind.Constructor, ctor.MethodKind); Assert.Empty(ctor.Parameters);
                Assert.True(SymbolEqualityComparer.Default.Equals(builder, ctor.ContainingType.OriginalDefinition));
            }
            var calls = helper.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>().ToArray(); Assert.Equal(5, calls.Length);
            foreach (var call in calls)
            {
                var method = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                Assert.Equal("CreateRange", method.Name); Assert.True(method.IsStatic); Assert.Equal(Accessibility.Public, method.DeclaredAccessibility); Assert.Equal(2, method.Arity);
                Assert.Equal(MethodKind.Ordinary, method.MethodKind); Assert.False(method.ReturnsByRef); Assert.False(method.ReturnsByRefReadonly);
                Assert.Equal(RefKind.None, Assert.Single(method.Parameters).RefKind);
                Assert.True(SymbolEqualityComparer.Default.Equals(factory, method.ContainingType));
                Assert.Equal(SpecialType.System_String, method.TypeArguments[0].SpecialType); var item = method.TypeArguments[1];
                Assert.True(SymbolEqualityComparer.Default.Equals(native.Construct(output.GetSpecialType(SpecialType.System_String), item), method.ReturnType));
                var parameter = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(method.Parameters).Type);
                Assert.Equal(SpecialType.System_Collections_Generic_IEnumerable_T, parameter.OriginalDefinition.SpecialType);
                var pair = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(parameter.TypeArguments));
                Assert.True(SymbolEqualityComparer.Default.Equals(output.GetTypeByMetadataName("System.Collections.Generic.KeyValuePair`2"), pair.OriginalDefinition));
                Assert.Equal(SpecialType.System_String, pair.TypeArguments[0].SpecialType);
                Assert.True(SymbolEqualityComparer.Default.Equals(item, pair.TypeArguments[1]));
            }
            Assert.DoesNotContain(syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>(), c => c.Expression.ToString().Contains("__xmlInfo0Collections", StringComparison.Ordinal));
            (metadata ? metadataGenerated : defaultGenerated).Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableDictionary<string,int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(Dictionary<,>).MakeGenericType(typeof(string), item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray(); Assert.Equal(15, edges.Length);
                Assert.DoesNotContain(edges, e => e.Target.DeclaringType is { IsGenericType: true } declaring && declaring.GetGenericTypeDefinition() == typeof(ImmutableDictionary<,>));
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(Dictionary<,>).MakeGenericType(typeof(string), item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableDictionary), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    Assert.Equal(2, method.GetGenericArguments().Length); Assert.Equal(typeof(string), method.GetGenericArguments()[0]); var item = method.GetGenericArguments()[1]; Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(typeof(string), item)), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameters = definition.GetGenericArguments(); Assert.Equal(2, parameters.Length);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(parameters)), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableDictionary<,>).MakeGenericType(parameters), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { typeof(string), item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Value><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='outer'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableDictionary<string,int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { "a", "b" }, values.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal); Assert.Equal(1, values["a"]); Assert.Equal(2, values["b"]);
                Assert.Equal(typeof(ImmutableDictionary<,>).MakeGenericType(typeof(string), leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(((System.Collections.IDictionary)modelType.GetProperty("Leaves")!.GetValue(copy)!)["leaf"]));
                Assert.Equal(8, Assert.IsType<ImmutableDictionary<string,ImmutableDictionary<string,int>>>(modelType.GetProperty("Nested")!.GetValue(copy))["outer"]["inner"]);
                Assert.Contains("<Value>1</Value>", XmlSerializer.Serialize(copy, modelType, context));
                Assert.Equal(!metadata, context.TrySerialize(modelType, copy, out byte[]? fastBytes));
                if (!metadata)
                {
                    Assert.NotNull(fastBytes);
                    Assert.True(context.TryDeserialize(modelType, fastBytes!, out object? fastRoundTrip));
                    Assert.NotNull(fastRoundTrip);
                }
            }
            finally { load.Unload(); }
        }
        Assert.Equal(3, defaultGenerated.Count);
        Assert.Equal(3, metadataGenerated.Count);
        Assert.All(defaultGenerated, s => Assert.Equal(defaultGenerated[0], s));
        Assert.All(metadataGenerated, s => Assert.Equal(metadataGenerated[0], s));
        Assert.Contains("__WriteDict_0(", defaultGenerated[0], StringComparison.Ordinal);
        Assert.Contains("__ReadDict_0(", defaultGenerated[0], StringComparison.Ordinal);
        Assert.DoesNotContain("__WriteDict_0(", metadataGenerated[0], StringComparison.Ordinal);
        Assert.DoesNotContain("__ReadDict_0(", metadataGenerated[0], StringComparison.Ordinal);
        const string fake = "namespace System.Collections.Immutable { public interface ImmutableDictionary<TKey,TValue> : global::System.Collections.Generic.IEnumerable<TValue> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign(fake, "ForeignImmutableDictionary", nativeReferences);
            var refs = metadata ? nativeReferences.Append(foreign.Reference) : nativeReferences;
            string source = (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = nativeReferences.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableDictionary<,>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableDictionary", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableDictionary<,>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface ImmutableDictionary<TKey,TValue> {} }", "UnusedImmutableDictionary", nativeReferences);
        Generate(model, false, nativeReferences.Append(duplicate.Reference));
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static immutable::System.Collections.Immutable.ImmutableDictionary<TKey,TValue> CreateRange<TKey,TValue>(global::System.Collections.Generic.Dictionary<TKey,TValue> items) where TKey : notnull => throw new global::System.NotSupportedException();" })
            Generate("extern alias immutable;" + model + "namespace System.Collections.Immutable { public static class ImmutableDictionary { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> {} }", false);
        var aliasOnly = nativeReferences.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableDictionary<,>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["immutable"]) : r).ToArray();
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal), false, aliasOnly);
        Generate(model.Replace("ImmutableDictionary<string,int>", "ImmutableDictionary<int,int>", StringComparison.Ordinal), false);

        // Alias only the defining immutable assembly; do not hide ambiguity behind aliases on every CLR reference.
        // These are trusted symbol references, not publisher authentication.
        static MetadataReference[] NativeReferences() => References.Select(r => r is PortableExecutableReference p && !p.Properties.Aliases.Contains("core", StringComparer.Ordinal)
            ? p.WithAliases(string.Equals(p.FilePath, typeof(ImmutableDictionary<,>).Assembly.Location, StringComparison.Ordinal) ? ["global", "immutable"] : ["global"]) : r).ToArray();

        static (CSharpCompilation Output, SyntaxTree? Tree) Generate(string source, bool accepted, IEnumerable<MetadataReference>? references = null, bool metadata = false)
        {
            string registration = metadata ? Registration.Replace("public partial class", "[core::CoreXml.Serialization.XmlSourceGenerationOptions(GenerationMode = core::CoreXml.Serialization.XmlSourceGenerationMode.Metadata)] public partial class", StringComparison.Ordinal) : Registration;
            var input = Input(source, references ?? NativeReferences()).AddSyntaxTrees(CSharpSyntaxTree.ParseText(registration));
            Assert.Equal(new[] { "CS0534" }, input.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var updated, out var diagnostics);
            var result = Assert.Single(driver.GetRunResult().Results); Assert.Null(result.Exception);
            Assert.Equal(accepted ? 1 : 0, result.GeneratedSources.Length);
            Assert.Equal(diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal), driver.GetRunResult().Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            if (accepted) { Assert.Empty(diagnostics); using var pe = new MemoryStream(); EmitClean((CSharpCompilation)updated, pe); }
            else
            {
                Assert.NotEmpty(diagnostics); Assert.All(diagnostics, d => { Assert.Equal("CXMLG002", d.Id); Assert.Equal(DiagnosticSeverity.Error, d.Severity); });
                Assert.Equal(new[] { "CS0534" }, updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), StringComparer.Ordinal);
            }
            return ((CSharpCompilation)updated, accepted ? Assert.Single(result.GeneratedSources).SyntaxTree : null);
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
                i += size; Assert.InRange(i, 0, bytes.Length);
                if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
                {
                    int token = BitConverter.ToInt32(bytes, start);
                    yield return (op, token, method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!);
                }
            }
        }
    }
}
