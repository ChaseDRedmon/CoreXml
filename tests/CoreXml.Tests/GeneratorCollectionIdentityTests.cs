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

public class GeneratorCollectionIdentityTests
{
    [Fact]
    public void Current_IImmutableDictionary_declared_interface_and_concrete_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "IImmutableDictionary`2";
        var nativeReferences = NativeReferences();
        const string model = "public class Model { public global::System.Collections.Immutable.IImmutableDictionary<string,int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.IImmutableDictionary<string,int>;" : "";
            string valueType = spelling == 0 ? "IImmutableDictionary<string,int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.IImmutableDictionary<string,int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.IImmutableDictionary<string,string?> Text {get;set;} = null!; public global::System.Collections.Immutable.IImmutableDictionary<string,int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.IImmutableDictionary<string,Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.IImmutableDictionary<string,global::System.Collections.Immutable.IImmutableDictionary<string,int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var declared = output.GetTypeByMetadataName(family)!;
            var native = output.GetTypeByMetadataName(immutable + "ImmutableDictionary`2")!;
            Assert.Equal(TypeKind.Interface, declared.TypeKind); Assert.Equal(TypeKind.Class, native.TypeKind);
            Assert.Equal(Accessibility.Public, native.DeclaredAccessibility);
            Assert.True(SymbolEqualityComparer.Default.Equals(declared.ContainingAssembly, native.ContainingAssembly));
            Assert.Contains(native.AllInterfaces, i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, declared));
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableDictionary")!;
            Assert.True(factory.IsStatic); Assert.Equal(Accessibility.Public, factory.DeclaredAccessibility);
            Assert.True(SymbolEqualityComparer.Default.Equals(native.ContainingAssembly, factory.ContainingAssembly));
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.Dictionary`2")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Int32)) };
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
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableDictionary<string,int>)];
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
                Assert.Equal(8, Assert.IsType<ImmutableDictionary<string,IImmutableDictionary<string,int>>>(modelType.GetProperty("Nested")!.GetValue(copy))["outer"]["inner"]);
                Assert.Contains("<Value>1</Value>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface IImmutableDictionary<TKey,TValue> : global::System.Collections.Generic.IEnumerable<TValue> {} }";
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
                Assert.NotEqual(typeof(IImmutableDictionary<,>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface IImmutableDictionary<TKey,TValue> {} }", "UnusedImmutableDictionary", nativeReferences);
        Generate(model, false, nativeReferences.Append(duplicate.Reference));
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal) + fake, false);
        // Source static-factory shadows, including an attractive overload, must not bypass classification/global binding.
        foreach (string overload in new[] { "", "public static immutable::System.Collections.Immutable.ImmutableDictionary<TKey,TValue> CreateRange<TKey,TValue>(global::System.Collections.Generic.Dictionary<TKey,TValue> items) where TKey : notnull => throw new global::System.NotSupportedException();" })
            Generate("extern alias immutable;" + model + "namespace System.Collections.Immutable { public static class ImmutableDictionary { " + overload + " } }", false);
        Generate(model + "namespace System.Collections.Generic { public class Dictionary<TKey,TValue> {} }", false);
        var aliasOnly = nativeReferences.Select(r => r is PortableExecutableReference p && string.Equals(p.FilePath, typeof(ImmutableDictionary<,>).Assembly.Location, StringComparison.Ordinal) ? p.WithAliases(["immutable"]) : r).ToArray();
        Generate("extern alias immutable;" + model.Replace("global::", "immutable::", StringComparison.Ordinal), false, aliasOnly);
        Generate(model.Replace("IImmutableDictionary<string,int>", "IImmutableDictionary<int,int>", StringComparison.Ordinal), false);


        var duplicateConcrete = Foreign("namespace System.Collections.Immutable { public class ImmutableDictionary<TKey,TValue> {} }", "UnusedConcreteMap", nativeReferences);
        Generate(model, false, nativeReferences.Append(duplicateConcrete.Reference));
        Generate(model + "namespace System.Collections.Immutable { public class ImmutableDictionary<TKey,TValue> {} }", false);
        Generate(model + "namespace System.Collections.Generic { public class List<T> {} }", true); // unused peer shadow, not our Dictionary builder
        Generate("public interface Derived : global::System.Collections.Immutable.IImmutableDictionary<string,int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        var genericRootInput = Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(global::System.Collections.Immutable.IImmutableDictionary<string,int>)", StringComparison.Ordinal)));
        GeneratorDriver rootDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        rootDriver = rootDriver.RunGeneratorsAndUpdateCompilation(genericRootInput, out _, out var rootDiagnostics);
        Assert.Empty(Assert.Single(rootDriver.GetRunResult().Results).GeneratedSources); Assert.Contains(rootDiagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal));
        var withoutImmutable = NativeReferences().Where(r => r is not PortableExecutableReference p || !string.Equals(p.FilePath, typeof(IImmutableDictionary<,>).Assembly.Location, StringComparison.Ordinal)).ToArray();
        const string interfaceDefinition = "namespace System.Collections.Immutable { public interface IImmutableDictionary<K,V> : global::System.Collections.Generic.IReadOnlyDictionary<K,V> {} }";
        foreach (string definition in new[] { interfaceDefinition, interfaceDefinition + "namespace System.Collections.Immutable { public class ImmutableDictionary<K,V> {} public static class ImmutableDictionary { public static ImmutableDictionary<K,V> CreateRange<K,V>(global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<K,V>> items) => throw new global::System.NotSupportedException(); } }" })
        {
            var incomplete = Foreign(definition, "IncompleteMapPair", withoutImmutable);
            Generate(model, false, withoutImmutable.Append(incomplete.Reference.WithAliases(["global", "immutable"])));
        }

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

    [Fact]
    public void Current_IImmutableSet_declared_interface_and_concrete_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "IImmutableSet`1";
        const string model = "public class Model { public global::System.Collections.Immutable.IImmutableSet<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.IImmutableSet<int>;" : "";
            string valueType = spelling == 0 ? "IImmutableSet<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.IImmutableSet<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.IImmutableSet<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.IImmutableSet<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.IImmutableSet<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.IImmutableSet<global::System.Collections.Immutable.IImmutableSet<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var declared = output.GetTypeByMetadataName(family)!; Assert.Equal(TypeKind.Interface, declared.TypeKind);
            var native = output.GetTypeByMetadataName(immutable + "ImmutableHashSet`1")!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableHashSet")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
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
            var load = new AssemblyLoadContext("immutable-interface-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableSet<int>)];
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
                const string xml = "<Model><Value><Item>3</Item><Item>1</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableHashSet<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(2, values.Count); Assert.True(values.SetEquals(new[] { 1, 3 }));
                Assert.Equal(typeof(ImmutableHashSet<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableHashSet<IImmutableSet<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Equal(new[] { 1, 3 }, System.Xml.Linq.XElement.Parse(XmlSerializer.Serialize(copy, modelType, context)).Element("Value")!.Elements("Item").Select(e => (int)e).Order());
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface IImmutableSet<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableHashSetInterface");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableHashSet<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-interface-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableHashSetInterface", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(IImmutableSet<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface IImmutableSet<T> {} }", "UnusedImmutableHashSet");
        Generate(model, false, References.Append(duplicate.Reference));
        // The declared interface is genuine, but its concrete return/preservation target must ALSO be unique and globally bound.
        var duplicateConcrete = Foreign("namespace System.Collections.Immutable { public class ImmutableHashSet<T> {} }", "UnusedConcreteImmutableHashSet");
        Generate(model, false, References.Append(duplicateConcrete.Reference));
        Generate(model + "namespace System.Collections.Immutable { public class ImmutableHashSet<T> {} }", false);
        Generate("public interface Derived : global::System.Collections.Immutable.IImmutableSet<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        var withoutImmutable = References.Where(r => r is not PortableExecutableReference p || !string.Equals(p.FilePath, typeof(IImmutableSet<>).Assembly.Location, StringComparison.Ordinal)).ToArray();
        const string interfaceDefinition = "namespace System.Collections.Immutable { public interface IImmutableSet<T> : global::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (string definition in new[] { interfaceDefinition, interfaceDefinition + "namespace System.Collections.Immutable { public class ImmutableHashSet<T> {} public static class ImmutableHashSet { public static ImmutableHashSet<T> CreateRange<T>(global::System.Collections.Generic.IEnumerable<T> items) => throw new global::System.NotSupportedException(); } }" })
        {
            var incomplete = Foreign(definition, "IncompleteImmutableInterfacePair", withoutImmutable);
            Generate(model, false, withoutImmutable.Append(incomplete.Reference.WithAliases(["global", "framework"])));
        }
        var genericRoot = Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(global::System.Collections.Immutable.IImmutableSet<int>)", StringComparison.Ordinal)));
        GeneratorDriver rootDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        rootDriver = rootDriver.RunGeneratorsAndUpdateCompilation(genericRoot, out _, out var rootDiagnostics);
        Assert.Empty(Assert.Single(rootDriver.GetRunResult().Results).GeneratedSources);
        Assert.NotEmpty(rootDiagnostics); Assert.All(rootDiagnostics, d => Assert.Equal("CXMLG002", d.Id));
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
    public void Current_IImmutableStack_declared_interface_and_concrete_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "IImmutableStack`1";
        const string model = "public class Model { public global::System.Collections.Immutable.IImmutableStack<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.IImmutableStack<int>;" : "";
            string valueType = spelling == 0 ? "IImmutableStack<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.IImmutableStack<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.IImmutableStack<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.IImmutableStack<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.IImmutableStack<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.IImmutableStack<global::System.Collections.Immutable.IImmutableStack<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var declared = output.GetTypeByMetadataName(family)!; Assert.Equal(TypeKind.Interface, declared.TypeKind);
            var native = output.GetTypeByMetadataName(immutable + "ImmutableStack`1")!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableStack")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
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
            var load = new AssemblyLoadContext("immutable-interface-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableStack<int>)];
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
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableStack<IImmutableStack<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>3</Item><Item>2</Item><Item>1</Item>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface IImmutableStack<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableStackInterface");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableStack<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-interface-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableStackInterface", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(IImmutableStack<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface IImmutableStack<T> {} }", "UnusedImmutableStack");
        Generate(model, false, References.Append(duplicate.Reference));
        // The declared interface is genuine, but its concrete return/preservation target must ALSO be unique and globally bound.
        var duplicateConcrete = Foreign("namespace System.Collections.Immutable { public class ImmutableStack<T> {} }", "UnusedConcreteImmutableStack");
        Generate(model, false, References.Append(duplicateConcrete.Reference));
        Generate(model + "namespace System.Collections.Immutable { public class ImmutableStack<T> {} }", false);
        Generate("public interface Derived : global::System.Collections.Immutable.IImmutableStack<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        var withoutImmutable = References.Where(r => r is not PortableExecutableReference p || !string.Equals(p.FilePath, typeof(IImmutableStack<>).Assembly.Location, StringComparison.Ordinal)).ToArray();
        const string interfaceDefinition = "namespace System.Collections.Immutable { public interface IImmutableStack<T> : global::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (string definition in new[] { interfaceDefinition, interfaceDefinition + "namespace System.Collections.Immutable { public class ImmutableStack<T> {} public static class ImmutableStack { public static ImmutableStack<T> CreateRange<T>(global::System.Collections.Generic.IEnumerable<T> items) => throw new global::System.NotSupportedException(); } }" })
        {
            var incomplete = Foreign(definition, "IncompleteImmutableInterfacePair", withoutImmutable);
            Generate(model, false, withoutImmutable.Append(incomplete.Reference.WithAliases(["global", "framework"])));
        }
        var genericRoot = Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(global::System.Collections.Immutable.IImmutableStack<int>)", StringComparison.Ordinal)));
        GeneratorDriver rootDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        rootDriver = rootDriver.RunGeneratorsAndUpdateCompilation(genericRoot, out _, out var rootDiagnostics);
        Assert.Empty(Assert.Single(rootDriver.GetRunResult().Results).GeneratedSources);
        Assert.NotEmpty(rootDiagnostics); Assert.All(rootDiagnostics, d => Assert.Equal("CXMLG002", d.Id));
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
    public void Current_IImmutableQueue_declared_interface_and_concrete_identity_builder_and_CreateRange_edges_bind_to_native_symbols()
    {
        const string immutable = "System.Collections.Immutable.";
        const string family = immutable + "IImmutableQueue`1";
        const string model = "public class Model { public global::System.Collections.Immutable.IImmutableQueue<int> Value {get;set;} = null!; }";
        const string leaf = "public class Leaf { public int N {get;set;} }";
        var generated = new List<string>();
        foreach (bool metadata in new[] { false, true })
        foreach (int spelling in new[] { 0, 1, 2 })
        {
            string prefix = spelling == 0 ? "using System.Collections.Immutable;" : spelling == 2 ? "using Values = global::System.Collections.Immutable.IImmutableQueue<int>;" : "";
            string valueType = spelling == 0 ? "IImmutableQueue<int>" : spelling == 2 ? "Values" : "global::System.Collections.Immutable.IImmutableQueue<int>";
            string source = prefix + leaf + "public class Model { public " + valueType + " Value {get;set;} = null!; public global::System.Collections.Immutable.IImmutableQueue<string?> Text {get;set;} = null!; public global::System.Collections.Immutable.IImmutableQueue<int?> Nullable {get;set;} = null!; public global::System.Collections.Immutable.IImmutableQueue<Leaf> Leaves {get;set;} = null!; public global::System.Collections.Immutable.IImmutableQueue<global::System.Collections.Immutable.IImmutableQueue<int>> Nested {get;set;} = null!; }";
            var (output, tree) = Generate(source, true, metadata: metadata);
            var syntax = tree!.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var declared = output.GetTypeByMetadataName(family)!; Assert.Equal(TypeKind.Interface, declared.TypeKind);
            var native = output.GetTypeByMetadataName(immutable + "ImmutableQueue`1")!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableQueue")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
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
            var load = new AssemblyLoadContext("immutable-interface-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableQueue<int>)];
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
                const string xml = "<Model><Value><Item>3</Item><Item>4</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableQueue<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 3, 4, 3 }, values.ToArray());
                Assert.Equal(typeof(ImmutableQueue<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableQueue<IImmutableQueue<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>3</Item><Item>4</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
            }
            finally { load.Unload(); }
        }
        AssertGeneratedConsistentPerMode(generated);
        const string fake = "namespace System.Collections.Immutable { public interface IImmutableQueue<T> : framework::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (bool metadata in new[] { false, true })
        {
            var foreign = Foreign("extern alias framework;" + fake, "ForeignImmutableQueueInterface");
            var refs = metadata ? References.Append(foreign.Reference) : References;
            string source = "extern alias framework;" + (metadata ? "extern alias foreign;" : "") + (metadata ? model.Replace("global::", "foreign::", StringComparison.Ordinal) : model + fake);
            var (output, _) = Generate(source, false, refs);
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableQueue<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-interface-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableQueueInterface", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(IImmutableQueue<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
            }
            finally { load.Unload(); }
        }
        var duplicate = Foreign("namespace System.Collections.Immutable { public interface IImmutableQueue<T> {} }", "UnusedImmutableQueue");
        Generate(model, false, References.Append(duplicate.Reference));
        // The declared interface is genuine, but its concrete return/preservation target must ALSO be unique and globally bound.
        var duplicateConcrete = Foreign("namespace System.Collections.Immutable { public class ImmutableQueue<T> {} }", "UnusedConcreteImmutableQueue");
        Generate(model, false, References.Append(duplicateConcrete.Reference));
        Generate(model + "namespace System.Collections.Immutable { public class ImmutableQueue<T> {} }", false);
        Generate("public interface Derived : global::System.Collections.Immutable.IImmutableQueue<int> {} public class Model { public Derived Value {get;set;} = null!; }", false);
        var withoutImmutable = References.Where(r => r is not PortableExecutableReference p || !string.Equals(p.FilePath, typeof(IImmutableQueue<>).Assembly.Location, StringComparison.Ordinal)).ToArray();
        const string interfaceDefinition = "namespace System.Collections.Immutable { public interface IImmutableQueue<T> : global::System.Collections.Generic.IEnumerable<T> {} }";
        foreach (string definition in new[] { interfaceDefinition, interfaceDefinition + "namespace System.Collections.Immutable { public class ImmutableQueue<T> {} public static class ImmutableQueue { public static ImmutableQueue<T> CreateRange<T>(global::System.Collections.Generic.IEnumerable<T> items) => throw new global::System.NotSupportedException(); } }" })
        {
            var incomplete = Foreign(definition, "IncompleteImmutableInterfacePair", withoutImmutable);
            Generate(model, false, withoutImmutable.Append(incomplete.Reference.WithAliases(["global", "framework"])));
        }
        var genericRoot = Input(model).AddSyntaxTrees(CSharpSyntaxTree.ParseText(Registration.Replace("typeof(Model)", "typeof(global::System.Collections.Immutable.IImmutableQueue<int>)", StringComparison.Ordinal)));
        GeneratorDriver rootDriver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        rootDriver = rootDriver.RunGeneratorsAndUpdateCompilation(genericRoot, out _, out var rootDiagnostics);
        Assert.Empty(Assert.Single(rootDriver.GetRunResult().Results).GeneratedSources);
        Assert.NotEmpty(rootDiagnostics); Assert.All(rootDiagnostics, d => Assert.Equal("CXMLG002", d.Id));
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
            var declared = output.GetTypeByMetadataName(family)!; Assert.Equal(TypeKind.Interface, declared.TypeKind);
            var native = output.GetTypeByMetadataName(immutable + "ImmutableList`1")!;
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableList")!;
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.List`1")!;
            var expectedItems = new ITypeSymbol[] { output.GetSpecialType(SpecialType.System_Int32), output.GetSpecialType(SpecialType.System_String), output.GetSpecialType(SpecialType.System_Nullable_T).Construct(output.GetSpecialType(SpecialType.System_Int32)), output.GetTypeByMetadataName("Leaf")!, declared.Construct(output.GetSpecialType(SpecialType.System_Int32)) };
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
            var load = new AssemblyLoadContext("immutable-interface-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(IImmutableList<int>)];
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
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableList<IImmutableList<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>3</Item><Item>4</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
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
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableList<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-interface-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableListInterface", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(IImmutableList<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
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
        Assert.Empty(Assert.Single(rootDriver.GetRunResult().Results).GeneratedSources);
        Assert.NotEmpty(rootDiagnostics); Assert.All(rootDiagnostics, d => Assert.Equal("CXMLG002", d.Id));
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
            Assert.True(factory.IsStatic); Assert.Equal(Accessibility.Public, factory.DeclaredAccessibility);
            Assert.True(SymbolEqualityComparer.Default.Equals(native.ContainingAssembly, factory.ContainingAssembly));
            var builder = output.GetTypeByMetadataName("System.Collections.Generic.SortedDictionary`2")!;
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
            generated.Add(tree.ToString());

            using var pe = new MemoryStream(); EmitClean(output, pe);
            var load = new AssemblyLoadContext("immutable-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableSortedDictionary<string,int>)];
                var field = contextType.GetField("__xmlInfo0", BindingFlags.Static | BindingFlags.NonPublic)!;
                var dependencies = field.GetCustomAttributes<System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute>().ToArray(); Assert.Equal(6, dependencies.Length);
                foreach (var item in items) Assert.Single(dependencies, d => d.Type == typeof(SortedDictionary<,>).MakeGenericType(typeof(string), item) && d.MemberTypes == System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor);
                Assert.Single(dependencies, d => string.Equals(d.MemberSignature, "__xmlInfo0Collections", StringComparison.Ordinal) && d.Type is null);
                var compiledHelper = contextType.GetMethod("__xmlInfo0Collections", BindingFlags.Static | BindingFlags.NonPublic)!;
                var edges = Edges(compiledHelper).ToArray(); Assert.Equal(15, edges.Length);
                Assert.DoesNotContain(edges, e => e.Target.DeclaringType is { IsGenericType: true } declaring && declaring.GetGenericTypeDefinition() == typeof(ImmutableSortedDictionary<,>));
                var constructors = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Newobj).ToArray(); Assert.Equal(10, constructors.Length);
                foreach (var item in items) Assert.Equal(2, constructors.Count(e => e.Target is ConstructorInfo c && c.IsPublic && c.DeclaringType == typeof(SortedDictionary<,>).MakeGenericType(typeof(string), item) && c.GetParameters().Length == 0));
                var factories = edges.Where(e => e.Op == System.Reflection.Emit.OpCodes.Call).ToArray(); Assert.Equal(5, factories.Length);
                foreach (var edge in factories)
                {
                    Assert.Equal(0x2b000000, edge.Token & unchecked((int)0xff000000)); // closed generic MethodSpec, not a name-only edge
                    var method = Assert.IsAssignableFrom<MethodInfo>(edge.Target);
                    Assert.Equal(typeof(ImmutableSortedDictionary), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    Assert.Equal(2, method.GetGenericArguments().Length); Assert.Equal(typeof(string), method.GetGenericArguments()[0]); var item = method.GetGenericArguments()[1]; Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(typeof(string), item)), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameters = definition.GetGenericArguments(); Assert.Equal(2, parameters.Length);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(parameters)), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableSortedDictionary<,>).MakeGenericType(parameters), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { typeof(string), item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></Value><Leaves><Entry key='leaf'><Value><N>7</N></Value></Entry></Leaves><Nested><Entry key='outer'><Value><Entry key='inner'><Value>8</Value></Entry></Value></Entry></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableSortedDictionary<string,int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { "a", "b" }, values.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal); Assert.Equal(1, values["a"]); Assert.Equal(2, values["b"]);
                Assert.Equal(typeof(ImmutableSortedDictionary<,>).MakeGenericType(typeof(string), leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(((System.Collections.IDictionary)modelType.GetProperty("Leaves")!.GetValue(copy)!)["leaf"]));
                Assert.Equal(8, Assert.IsType<ImmutableSortedDictionary<string,ImmutableSortedDictionary<string,int>>>(modelType.GetProperty("Nested")!.GetValue(copy))["outer"]["inner"]);
                Assert.Contains("<Value>1</Value>", XmlSerializer.Serialize(copy, modelType, context));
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
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = nativeReferences.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableSortedDictionary<,>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("immutable-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableSortedDictionary", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableSortedDictionary<,>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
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
            var load = new AssemblyLoadContext("ImmutableSortedSet-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableSortedSet<int>)];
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
                    Assert.Equal(typeof(ImmutableSortedSet), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableSortedSet<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableSortedSet<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableSortedSet<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 1, 2, 3 }, values.ToArray());
                Assert.Equal(typeof(ImmutableSortedSet<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableSortedSet<ImmutableSortedSet<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Contains("<Item>1</Item><Item>2</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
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
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableSortedSet<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableSortedSet-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableSortedSet", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableSortedSet<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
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
            var native = output.GetTypeByMetadataName(family)!; Assert.Equal(TypeKind.Struct, native.TypeKind);
            var factory = output.GetTypeByMetadataName(immutable + "ImmutableArray")!;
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
            var load = new AssemblyLoadContext("ImmutableArray-native-edges", isCollectible: true);
            try
            {
                var assembly = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false));
                var contextType = assembly.GetType("Context", true)!; var modelType = assembly.GetType("Model", true)!; var leafType = assembly.GetType("Leaf", true)!;
                var context = Assert.IsAssignableFrom<XmlSerializerContext>(Activator.CreateInstance(contextType));
                Assert.NotNull(context.GetTypeInfo(leafType));
                Type[] items = [typeof(int), typeof(string), typeof(int?), leafType, typeof(ImmutableArray<int>)];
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
                    Assert.Equal(typeof(ImmutableArray), method.DeclaringType); Assert.Equal("CreateRange", method.Name); Assert.True(method.IsPublic); Assert.True(method.IsStatic);
                    Assert.True(method.IsGenericMethod); Assert.False(method.IsGenericMethodDefinition);
                    var item = Assert.Single(method.GetGenericArguments()); Assert.Contains(item, items);
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(item), Assert.Single(method.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableArray<>).MakeGenericType(item), method.ReturnType);
                    var definition = method.GetGenericMethodDefinition(); var parameter = Assert.Single(definition.GetGenericArguments());
                    Assert.Equal(typeof(IEnumerable<>).MakeGenericType(parameter), Assert.Single(definition.GetParameters()).ParameterType);
                    Assert.Equal(typeof(ImmutableArray<>).MakeGenericType(parameter), definition.ReturnType);
                }
                foreach (var item in items) Assert.Single(factories, e => e.Target is MethodInfo m && m.GetGenericArguments().SequenceEqual(new[] { item }));
                foreach (var type in assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                    Assert.DoesNotContain(Edges(method), e => e.Target.Equals(compiledHelper));
                const string xml = "<Model><Maybe><Item>4</Item></Maybe><Text/><Nullable/><Value><Item>1</Item><Item>2</Item><Item>3</Item></Value><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item></Item></Nested></Model>";
                var copy = XmlSerializer.Deserialize(xml, modelType, context)!;
                var values = Assert.IsType<ImmutableArray<int>>(modelType.GetProperty("Value")!.GetValue(copy)); Assert.Equal(new[] { 1, 2, 3 }, values.ToArray());
                Assert.Equal(typeof(ImmutableArray<>).MakeGenericType(leafType), modelType.GetProperty("Leaves")!.GetValue(copy)!.GetType());
                Assert.Equal(7, leafType.GetProperty("N")!.GetValue(Assert.Single(((System.Collections.IEnumerable)modelType.GetProperty("Leaves")!.GetValue(copy)!).Cast<object>())));
                Assert.Equal(new[] { 8 }, Assert.Single(Assert.IsType<ImmutableArray<ImmutableArray<int>>>(modelType.GetProperty("Nested")!.GetValue(copy))).ToArray());
                Assert.Equal(new[] { 4 }, Assert.IsType<ImmutableArray<int>>(modelType.GetProperty("Maybe")!.GetValue(copy)).ToArray());
                Assert.Contains("<Item>1</Item><Item>2</Item><Item>3</Item>", XmlSerializer.Serialize(copy, modelType, context));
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
            var bound = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>()).Type).OriginalDefinition;
            var owner = metadata ? Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(foreign.Reference)) : output.Assembly;
            Assert.True(SymbolEqualityComparer.Default.Equals(bound, owner.GetTypeByMetadataName(family)));
            var frameworkRef = References.OfType<PortableExecutableReference>().Single(r => string.Equals(r.FilePath, typeof(ImmutableArray<>).Assembly.Location, StringComparison.Ordinal));
            Assert.False(SymbolEqualityComparer.Default.Equals(bound, Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(frameworkRef)).GetTypeByMetadataName(family)));
            using var pe = new MemoryStream(); EmitClean(Input(source, refs), pe);
            var load = new AssemblyLoadContext("ImmutableArray-lookalike", isCollectible: true);
            try
            {
                if (metadata) load.Resolving += (_, requested) => string.Equals(requested.Name, "ForeignImmutableArray", StringComparison.Ordinal) ? load.LoadFromStream(new MemoryStream(foreign.Pe, writable: false)) : null;
                var type = load.LoadFromStream(new MemoryStream(pe.ToArray(), writable: false)).GetType("Model", true)!.GetProperty("Value")!.PropertyType;
                Assert.NotEqual(typeof(ImmutableArray<>), type.GetGenericTypeDefinition());
                var inspect = typeof(XmlSerializer).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.Static | BindingFlags.NonPublic)!;
                Assert.IsType<NotSupportedException>(Assert.Throws<TargetInvocationException>(() => inspect.Invoke(null, [type])).InnerException);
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



    private static readonly MetadataReference Core = MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location,
        MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]));
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)
        .Select(p => MetadataReference.CreateFromFile(p, MetadataReferenceProperties.Assembly.WithAliases(["global", "framework"])))
        .Append(Core).ToArray();
    private const string Registration = "extern alias core; [core::CoreXml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}";
    private const string Payload = "public class Payload { public int Number {get;set;} }";
    private const string Namespace = "System.Collections.Generic.";

    [Fact]
    public void Collection_definitions_match_Core_dependency_symbols_not_display_names()
    {
        Check(new XmlSerializerGenerator(), legacy: false);
        var value = new CollectionIdentityModel { Items = [new() { Number = 7 }], Map = new(StringComparer.Ordinal) { ["key"] = [new() { Number = 11 }] } };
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
