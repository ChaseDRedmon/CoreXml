using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class ZeroPrefixInitGenerationTests
{
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = RoslynTestReferences.Full;
    private const string Globals = "global using System;global using System.Linq;global using System.Collections.Generic;global using CoreXml;global using CoreXml.Serialization;";
    private const string Healthy = "public class Good{public int Value{get;set;}}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}";
    private static string Registration(string mode, string type = "Model") => "[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode." + mode + ")][XmlSerializable(typeof(" + type + "))]public partial class C:XmlSerializerContext{}";
    private const string Model = """
        [XmlRoot("zero")]public sealed class Model:IXmlOnDeserializing,IXmlOnDeserialized{
            private bool alpha=true;private int zeta=99,ordinary=99,tail=99;private string? text="seed";
            public Model(){Trace.Add("ctor");}public Model(int unused)=>throw new Exception("unselected");
            [XmlIgnore]public List<string> Trace{get;}=new();
            [XmlElement("z",Namespace="urn:z"),XmlPropertyOrder(-20)]public int Zeta{get=>zeta;init{Trace.Add("Zeta");zeta=value;}}
            [XmlPropertyOrder(-10)]public bool Alpha{get=>alpha;init{Trace.Add("Alpha");alpha=value;}}
            [XmlElement("wire_event")]public string? @event{get=>text;init{Trace.Add("event");text=value;}}
            [XmlAttribute("ordinary")]public int Ordinary{get=>ordinary;set{Trace.Add("ordinary");ordinary=value;}}
            public int Tail{get=>tail;set{Trace.Add("tail");tail=value;}}
            public void OnDeserializing(){Trace.Add("before");ordinary=111;}public void OnDeserialized()=>Trace.Add("after");
        }
        """;

    [Fact]
    public void Source_and_flat_PE_zero_init_roots_execute_in_Default_and_Metadata_modes()
    {
        // The model and consumer images (including portable PDBs) are closed on disk before use.
        EmittedImage modelImage = Emit(Input([Model]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var refs = imported ? References.Append(modelImage.ToReference()) : References;
            var (output, run) = Generate(Input(imported ? [Registration(mode)] : [Model, Registration(mode)], refs));
            Assert.Empty(run.Diagnostics); Bindings(output, run); EmittedImage image = Emit(output);
            var load = new AssemblyLoadContext("zero-init-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, modelImage) : null; var assembly = Load(load, image); component ??= assembly;
                Type model = component.GetType("Model", true)!;
                var options = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!;
                var info = context.GetTypeInfo(model)!; ZeroPrefixInitTests.Metadata(info);
                object read = S.Deserialize(ZeroPrefixInitTests.Wire, model, context)!; // read FIRST, not a roundtrip oracle
                Assert.Equal(4, model.GetProperty("Zeta")!.GetValue(read)); Assert.Equal("A&B", model.GetProperty("event")!.GetValue(read));
                Assert.Equal(2, model.GetProperty("Ordinary")!.GetValue(read)); Assert.Equal(3, model.GetProperty("Tail")!.GetValue(read));
                Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }, (IEnumerable<string>)model.GetProperty("Trace")!.GetValue(read)!, StringComparer.Ordinal);
                object absent = S.Deserialize("<zero/>", model, context)!;
                Assert.Equal(false, model.GetProperty("Alpha")!.GetValue(absent)); Assert.Equal(0, model.GetProperty("Zeta")!.GetValue(absent));
                Assert.Null(model.GetProperty("event")!.GetValue(absent)); Assert.Equal(111, model.GetProperty("Ordinary")!.GetValue(absent));
                Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }, (IEnumerable<string>)model.GetProperty("Trace")!.GetValue(absent)!, StringComparer.Ordinal);
                Assert.Equal(4, model.GetProperty("Zeta")!.GetValue(S.Deserialize(ZeroPrefixInitTests.Wire, options, info)));
                var creators = assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    .Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model)).ToArray();
                var creator = Assert.Single(creators); var edges = Edges(creator).ToArray();
                var ctor = Assert.Single(edges, e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model);
                Assert.Empty(Assert.IsAssignableFrom<ConstructorInfo>(ctor.Target).GetParameters());
                foreach (string name in new[] { "Alpha", "Zeta", "event" }) Assert.Single(edges, e => e.Target == model.GetProperty(name)!.SetMethod);
                Assert.DoesNotContain(edges, e => e.Target == model.GetProperty("Ordinary")!.SetMethod || e.Target == model.GetProperty("Tail")!.SetMethod);
            }
            finally { load.Unload(); }
        }
        // The exact retired implicit-public-init input is still positively compiled, emitted and read.
        const string implicitModel = "public class Model{public int Value{get;init;}}";
        EmittedImage implicitImage = Emit(Input([implicitModel]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (simple, result) = Generate(Input(imported ? [Registration(mode)] : [implicitModel, Registration(mode)],
                imported ? References.Append(implicitImage.ToReference()) : References));
            Assert.Empty(result.Diagnostics); ExecuteScalar(simple, 1, "<Model><Value>6</Value></Model>", "Value", 6, imported ? implicitImage : null);
        }
    }

    [Fact]
    public void Unsupported_zero_init_shapes_keep_healthy_siblings_and_legacy_boundaries()
    {
        string[] bodies = [
            "public class Model{public int Value{get;private init;}}",
            "public class Model{public int Value{get;init;}public int Extra{get;}}",
            "public class Model{public int Value{get;init;}public int Extra{get;private set;}}",
            "internal class Model{public int Value{get;init;}}",
            "public abstract class Model{public int Value{get;init;}}",
            "public class Model{[XmlConstructor]public Model(){}public int Value{get;init;}}",
            "public class Model{public required int Value=23;public int Extra{get;init;}}",
            "public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Value{get;init;}}",
            "public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Field;public int Value{get;init;}}",
            "public class Model{private int field;public ref int Extra=>ref this.field;public int Value{get;init;}}",
            "public class Model{[XmlAttribute(\"xmlns\")]public int Value{get;init;}}",
            "public class Model{[XmlElement(\"a:b\")]public int Value{get;init;}}",
            "public class Model{[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Value{get;init;}}",
            "public class Model{public int Alpha{get;init;}[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Zeta{get;init;}}"
        ];
        foreach (string body in bodies)
        {
            foreach (string mode in new[] { "Default", "Metadata" }) Reject(body, mode, "Model");
        }
        string[] newlySupported = [
            "public class Model{public int Value{get;init;}public List<int> Extra{get;set;}=new();}",
            "public class B<T>{}public class Model:B<int>{public int Value{get;init;}}",
            "public class Model<T>{public int Value{get;init;}}",
            "public class Outer{public class Model{public int Value{get;init;}}}",
            "public class Child{public int Value{get;init;}}public class Model{public Child? Child{get;set;}}",
            "public struct Model{public int Value{get;init;}}"
        ];
        foreach (string body in newlySupported)
        {
            string root = body.Contains("Model<T>", StringComparison.Ordinal) ? "Model<int>" : body.Contains("class Outer", StringComparison.Ordinal) ? "Outer.Model" : "Model";
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                var (o, r) = Generate(Input([body, Registration(mode, root)]));
                Assert.Empty(r.Diagnostics); Emit(o);
            }
        }
        foreach (int count in new[] { 32, 33 })
        {
            string body = "public class Model{" + string.Concat(Enumerable.Range(0, count).Select(i => "public int P" + i + "{get;init;}=99;")) + "}";
            EmittedImage modelPath = Emit(Input([body]));
            var runtime = new AssemblyLoadContext("zero-bound-" + Guid.NewGuid(), true);
            try
            {
                var type = Load(runtime, modelPath).GetType("Model", true)!;
                if (count == 33) Assert.Throws<NotSupportedException>(() => S.Deserialize("<Model/>", type));
                else Assert.Equal(0, type.GetProperty("P31")!.GetValue(S.Deserialize("<Model/>", type)));
            }
            finally { runtime.Unload(); }
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
                ExecuteScalar(output, 32, "<Model><P31>6</P31></Model>", "P31", 6);
            }
        }
        var (legacy, legacyRun) = Generate(Input(["public class Model{public int Value{get;set;}=23;}", Registration("Default")]));
        Assert.Empty(legacyRun.Diagnostics); string text = Assert.Single(Assert.Single(legacyRun.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("static () => new global::Model()", text); Assert.DoesNotContain("static __args", text); Emit(legacy);
        var (marked, markedRun) = Generate(Input(["public class Model{public Model()=>throw new Exception();[XmlConstructor]public Model(int value=7){Value=value;}public int Value{get;init;}}", Registration("Metadata")]));
        Assert.Empty(markedRun.Diagnostics); ExecuteScalar(marked, 1, "<Model/>", "Value", 7);
    }

    [Fact]
    public void Hierarchy_zero_init_original_oracle_and_base_only_root_only_plans_execute()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string body in new[] {
            "public class B{}public class Model:B{public int Value{get;init;}}",
            "public abstract class B{protected B(int unused){}public int Value{get;init;}=31;}public class Model:B{public Model():base(7){}}",
            "public abstract class B{protected B(int unused){}}public class Model:B{public Model():base(7){}public int Value{get;init;}=31;}"
        })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            ExecuteScalar(output, 1, "<Model><Value>6</Value></Model>", "Value", 6);
            ExecuteScalar(output, 1, "<Model/>", "Value", 0);
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            // The bound counts mapped properties across declaring levels, not just the root.
            foreach (int count in new[] { 32, 33 })
            {
                string body = "public abstract class B{" + string.Concat(Enumerable.Range(0, count - 1).Select(i => "public int P" + i + "{get;init;}=99;")) +
                    "}public class Model:B{public int P" + (count - 1) + "{get;init;}=99;}";
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
                ExecuteScalar(output, 32, "<Model><P31>6</P31></Model>", "P31", 6);
                ExecuteScalar(output, 32, "<Model/>", "P31", 0);
            }
            // A genuine marked argument wins over public zero, including an inherited INIT binding.
            const string markedArgument = "public class B{public int Value{get;init;}}public class Model:B{public Model()=>throw new Exception(\"unselected\");[XmlConstructor]public Model(int value=7){Value=value;}}";
            var (marked, markedRun) = Generate(Input([markedArgument, Registration(mode)])); Assert.Empty(markedRun.Diagnostics);
            ExecuteScalar(marked, 1, "<Model/>", "Value", 7);
            ExecuteScalar(marked, 1, "<Model><Value>8</Value></Model>", "Value", 8);
        }
    }

    [Fact]
    public void Hierarchy_zero_init_symbols_compiled_receivers_defaults_and_XML_order_are_exact()
    {
        const string body = """
            public abstract class B:IXmlOnDeserializing,IXmlOnDeserialized{
                [XmlIgnore]public List<string> Trace{get;}=new();
                protected B(int unused){Trace.Add("base");}
                private int zeta=31,ordinary=99;
                [XmlElement("z",Namespace="urn:z"),XmlPropertyOrder(-20)]public int Zeta{get=>zeta;init{Trace.Add("Zeta");zeta=value;}}
                [XmlAttribute("ordinary")]public int Ordinary{get=>ordinary;set{Trace.Add("ordinary");ordinary=value;}}
                public void OnDeserializing(){Trace.Add("before");ordinary=111;}public void OnDeserialized()=>Trace.Add("after");
            }
            public abstract class Middle:B{
                protected Middle():base(7){}private string? text="seed";
                [XmlElement("wire_event")]public string? @event{get=>text;init{Trace.Add("event");text=value;}}
            }
            [XmlRoot("zero")]public sealed class Model:Middle{
                public Model(){Trace.Add("root");}public Model(int unused)=>throw new Exception("alternate");
                private bool alpha=true;private int tail=99;
                public bool Alpha{get=>alpha;init{Trace.Add("Alpha");alpha=value;}}
                public int Tail{get=>tail;set{Trace.Add("tail");tail=value;}}
            }
            """;
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            var root = output.GetTypeByMetadataName("Model")!;
            var owners = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal) { ["Alpha"] = root, ["Zeta"] = root.BaseType!.BaseType!, ["event"] = root.BaseType! };
            var generated = Assert.Single(Assert.Single(run.Results).GeneratedSources);
            var semantic = output.GetSemanticModel(generated.SyntaxTree);
            var syntax = generated.SyntaxTree.GetRoot();
            var creation = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => string.Equals(n.Type.ToString(), "global::Model", StringComparison.Ordinal));
            var selected = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(root, selected.ContainingType)); Assert.Empty(selected.Parameters);
            Assert.Equal(Accessibility.Public, selected.DeclaredAccessibility);
            var assignments = creation.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>().ToArray();
            Assert.Equal(new[] { "Alpha", "Zeta", "event" }, assignments.Select(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText), StringComparer.Ordinal);
            foreach (var assignment in assignments)
            {
                string name = ((IdentifierNameSyntax)assignment.Left).Identifier.ValueText;
                var actual = Assert.IsAssignableFrom<IPropertySymbol>(semantic.GetSymbolInfo(assignment.Left).Symbol);
                var expected = Assert.Single(owners[name].GetMembers(name).OfType<IPropertySymbol>());
                Assert.True(SymbolEqualityComparer.Default.Equals(expected, actual));
                Assert.True(actual.SetMethod!.IsInitOnly); Assert.Equal(Accessibility.Public, actual.SetMethod.DeclaredAccessibility);
                Assert.Equal(Accessibility.Public, actual.GetMethod!.DeclaredAccessibility);
                var cast = Assert.IsType<CastExpressionSyntax>(assignment.Right);
                Assert.True(SymbolEqualityComparer.Default.Equals(actual.Type, semantic.GetTypeInfo(cast.Type).Type));
                if (string.Equals(name, "event", StringComparison.Ordinal))
                {
                    Assert.Equal(NullableAnnotation.Annotated, actual.Type.NullableAnnotation);
                    Assert.Equal("string?", cast.Type.ToString());
                }
            }
            var core = output.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlTypeInfo`1")!;
            var metadata = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => n.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal));
            var factory = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(metadata).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(core, factory.ContainingType.OriginalDefinition));
            Assert.True(SymbolEqualityComparer.Default.Equals(root, Assert.Single(factory.ContainingType.TypeArguments)));
            Assert.Equal("createObjectWithArgs", factory.Parameters[9].Name);
            Assert.DoesNotContain("ReflectionXmlTypeInfoResolver", generated.SourceText.ToString());
            RequiredZero(output, (type, context, info) => {
                Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
                Assert.Equal(new[] { "Alpha", "z", "wire_event" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
                Assert.Equal(new object?[] { false, 0, null }, info.ConstructorParameterDefaults);
                Assert.Empty(info.RequiredConstructorParameters);
                foreach (var p in info.ConstructorParameters) { Assert.Same(info.Properties.Single(x => string.Equals(x.Name, p.Name, StringComparison.Ordinal)), p); Assert.Null(p.Set); }
                object read = S.Deserialize(ZeroPrefixInitTests.Wire, type, context)!;
                Assert.Equal(4, type.GetProperty("Zeta")!.GetValue(read)); Assert.Equal("A&B", type.GetProperty("event")!.GetValue(read));
                Assert.Equal(2, type.GetProperty("Ordinary")!.GetValue(read)); Assert.Equal(3, type.GetProperty("Tail")!.GetValue(read));
                Assert.Equal(new[] { "base", "root", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }, (IEnumerable<string>)type.GetProperty("Trace")!.GetValue(read)!, StringComparer.Ordinal);
                object absent = S.Deserialize("<zero/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true }, info)!;
                Assert.Equal(false, type.GetProperty("Alpha")!.GetValue(absent)); Assert.Equal(0, type.GetProperty("Zeta")!.GetValue(absent)); Assert.Null(type.GetProperty("event")!.GetValue(absent));
                Assert.Equal(111, type.GetProperty("Ordinary")!.GetValue(absent)); Assert.Equal(99, type.GetProperty("Tail")!.GetValue(absent));
                Assert.Equal(new[] { "base", "root", "Alpha", "Zeta", "event", "before", "after" }, (IEnumerable<string>)type.GetProperty("Trace")!.GetValue(absent)!, StringComparer.Ordinal);
                var creator = Assert.Single(type.Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)), m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type));
                var edges = Edges(creator).ToArray();
                Assert.Empty(Assert.IsAssignableFrom<ConstructorInfo>(Assert.Single(edges, e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type).Target).GetParameters());
                foreach (string name in owners.Keys)
                {
                    var owner = type.Assembly.GetType(owners[name].Name, true)!;
                    var setter = owner.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)!.SetMethod!;
                    Assert.Single(edges, e => e.Target == setter);
                    Assert.Equal(owner, setter.DeclaringType);
                    Assert.True(owner.IsInstanceOfType(read));
                }
                Assert.DoesNotContain(edges, e => e.Op == OpCodes.Newobj && e.Target.DeclaringType != type);
                Assert.DoesNotContain(edges, e => e.Target == type.BaseType!.BaseType!.GetProperty("Ordinary")!.SetMethod || e.Target == type.GetProperty("Tail")!.SetMethod);
            });
        }
    }

    [Fact]
    public void Hierarchy_zero_init_complete_source_and_nested_boundaries_keep_healthy_siblings()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string body in new[] {
                "public class B{[XmlIgnore]private int Value{get;set;}}public class Model:B{public int Value{get;init;}}",
                "public class B{public static int Value{get;set;}}public class Model:B{public new int Value{get;init;}}",
                "public class B{public virtual int Value{get;init;}}public class Model:B{public override int Value{get;init;}}",
                "public class B{public int Extra{get;}}public class Model:B{public int Value{get;init;}}",
                "public class B{public int Extra{get;private init;}}public class Model:B{public int Value{get;init;}}",
                "public class B{public int Value{get;init;}}public class Model:B{[XmlConstructor]public Model(){}}",
                "public class B{public int Value{get;init;}}public class Model:B{public new int Value;public int Extra{get;init;}}",
                "public class B{public required int Field;}public class Model:B{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public int Value{get;init;}}",
                "public class B{[XmlIgnore]public required int Required{get;init;}}public class Model:B{public int Value{get;init;}}",
                "public class B{[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]public int Zeta{get;init;}}public class Model:B{public int Alpha{get;init;}}"
            }) Reject(body, mode);
            foreach (string body in new[] {
                "public class B{public int Value{get;init;}}public class Child:B{}public class Model{public Child? Child{get;set;}}",
                "public class B{public int Value{get;init;}}public class Child:B{}public class Model{public List<Child> Children{get;set;}=new();}",
                "public class B{public List<int> Extra{get;set;}=new();}public class Model:B{public int Value{get;init;}}",
                "public class Payload{public int Item{get;set;}}public class B{public Payload? Extra{get;set;}}public class Model:B{public int Value{get;init;}}"
            }) { var (o, r) = Generate(Input([body, Registration(mode)])); Assert.Empty(r.Diagnostics); Emit(o); }
            // Complete source must include every level, not just the root or its immediate base.
            foreach (bool deep in new[] { false, true })
            {
                EmittedImage image = Emit(Input(["public class Imported{public int Value{get;init;}}"]));
                string body = deep ? "public class Middle:Imported{}public class Model:Middle{}" : "public class Model:Imported{}";
                var (output, run) = Generate(Input([body, Registration(mode), Healthy], References.Append(image.ToReference())));
                Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("CXMLG002", d.Id));
                string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                Assert.Contains("partial class Healthy", source); Assert.DoesNotContain("partial class C :", source);
                Emit(output, success: false);
                Emit(output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode), StringComparison.Ordinal))));
            }
            EmittedImage hierarchy = Emit(Input(["public class B{public int Value{get;init;}}public class Model:B{}"]));
            var (imported, result) = Generate(Input([Registration(mode), Healthy], References.Append(hierarchy.ToReference())));
            Assert.NotEmpty(result.Diagnostics); Assert.All(result.Diagnostics, d => Assert.Equal("CXMLG002", d.Id));
            Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(result.Results).GeneratedSources).SourceText.ToString());
            Emit(imported, success: false);
            Emit(imported.RemoveSyntaxTrees(imported.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode), StringComparison.Ordinal))));
        }
    }

    [Fact]
    public void Selected_zero_constructor_and_initializer_bindings_are_genuine()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string body in new[] {
                "public class Model{[Obsolete(\"bad\",true)]public int Value{get;init;}}",
                "public class Model{public int Value{[Obsolete(\"bad\",true)]get;init;}}",
                "public class Model{public int Value{get;[Obsolete(\"bad\",true)]init;}}",
                "public class Model{[Obsolete(\"bad\",true)]public Model(){}public int Value{get;init;}}",
                "namespace System{public struct Guid{}}public class Model{public Guid Value{get;init;}=new();}",
                "namespace System{public delegate R Func<T,R>(T input);}public class Model{public int Value{get;init;}}"
            }) Reject(body, mode);
            var core = References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));
            var alias = References.Where(r => r != core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));
            var (_, hidden) = Generate(Input(["extern alias xml;public class Model{public int Value{get;init;}}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}"], alias));
            Assert.NotEmpty(hidden.Diagnostics); Assert.All(hidden.Diagnostics, d => Assert.Equal("CXMLG002", d.Id)); Assert.Empty(Assert.Single(hidden.Results).GeneratedSources);
            // Genuine scalar via extern alias, but the globally spelled initializer cast would rebound.
            string bcl = typeof(Guid).Assembly.Location;
            var scalarRefs = References.Select(r => string.Equals(r.Display, bcl, StringComparison.Ordinal) ? r.WithProperties(r.Properties.WithAliases(["global", "bcl"])) : r);
            var (_, rebound) = Generate(Input(["extern alias bcl;namespace System{public sealed class Guid{}}public class Model{public bcl::System.Guid Value{get;init;}}", Registration(mode), Healthy], scalarRefs));
            Assert.NotEmpty(rebound.Diagnostics); Assert.All(rebound.Diagnostics, d => Assert.Equal("CXMLG002", d.Id)); Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(rebound.Results).GeneratedSources).SourceText.ToString());
        }
    }

    [Fact]
    public void Generated_required_nullable_directional_and_supplied_option_contracts_agree()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            using var scope = new ZeroInitObservation();
            var info = context.GetTypeInfo(typeof(ZeroInitPacket))!; ZeroPrefixInitTests.Metadata(info);
            var legacyInfo = context.GetTypeInfo(typeof(ZeroInitLegacy))!;
            Assert.NotNull(legacyInfo.CreateObject); Assert.Null(legacyInfo.CreateObjectWithArgs);
            var legacy = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>", context)!;
            Assert.Equal(3, legacy.Value); Assert.Equal(new[] { "ctor", "before", "set", "after" }, legacy.Trace, StringComparer.Ordinal);
            Assert.Equal(99, S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy/>", context)!.Value);
            DirectionalIgnoreTests.AssertReadRoutes<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context.Options, info, context, ZeroPrefixInitTests.Packet);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>", context));
            Assert.Equal(24, scope.Constructors); // only the 24 successful shared read routes activated Packet
            Assert.Null(S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>", context)!.Value);
            var actual = new XmlSerializerOptions { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
                WriteIndented = true, IndentCharacter = '\t', IndentSize = 2, NewLine = "\r\n" };
            var nn = context.GetTypeInfo(typeof(ZeroInitNonNullable))!;
            Assert.Null(((ZeroInitNonNullable)S.Deserialize("<ZeroInitNonNullable/>", actual, nn)!).Value);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", actual, nn));
            Assert.Equal(0, ((InitOnlyZero)S.Deserialize("<InitOnlyZero/>", actual, context.GetTypeInfo(typeof(InitOnlyZero))!)!).Value);
            Assert.Equal(5, S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>", context)!.Value);
            Assert.Equal("<ZeroInitWriteIgnored />", S.Serialize(new ZeroInitWriteIgnored { Value = 5 }, context));
            string xml = S.Serialize(new ZeroInitPacket(), actual, info); Assert.Contains("\r\n\t\t", xml);
            Assert.DoesNotContain("\r\n", S.Serialize(new ZeroInitPacket(), new XmlSerializerOptions(), info));
            Assert.Equal("", S.Deserialize<ZeroInitText>("<ZeroInitText/>", context)!.Value);
            Assert.Null(S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>", context)!.Bytes);
            var suppliedOptions = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
            suppliedOptions.Converters.Add(new Offset());
            XmlSerializerContext supplied = context is ZeroInitDefaultContext ? new ZeroInitDefaultContext(suppliedOptions) : new ZeroInitMetadataContext(suppliedOptions);
            Assert.Same(suppliedOptions, supplied.Options); Assert.False(supplied.Options.WriteIndented);
            Assert.Same(info, supplied.GetTypeInfo(typeof(ZeroInitPacket)));
            Assert.Equal(7, S.Deserialize<InitOnlyZero>("<InitOnlyZero><value>107</value></InitOnlyZero>", supplied)!.Value);
            Assert.Equal("<InitOnlyZero><Value>107</Value></InitOnlyZero>", S.Serialize(new InitOnlyZero { Value = 7 }, supplied));
        }
    }

    [Fact]
    public void Generated_faults_authority_and_operation_ownership_remain_terminal()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            foreach (string phase in new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" })
            {
                using var scope = new ZeroInitObservation(phase);
                Assert.Same(scope.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context)));
                Assert.Equal(1, scope.Constructors); var p = Assert.IsType<ZeroInitPacket>(scope.Last); Assert.False(p.Disposed);
                string[] order = ["ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after"];
                Assert.Equal(order.Take(Array.IndexOf(order, phase) + 1), p.Trace, StringComparer.Ordinal);
                if (string.Equals(phase, "Zeta", StringComparison.Ordinal)) { Assert.False(p.Alpha); Assert.Equal(99, p.Zeta); }
                if (string.Equals(phase, "after", StringComparison.Ordinal)) { Assert.Equal(2, p.Ordinary); Assert.Equal(3, p.Tail); }
            }
            var source = context.GetTypeInfo(typeof(ZeroInitPacket))!; var arrays = new ConcurrentBag<object?[]>();
            var replacement = ZeroPrefixInitTests.Typed(source, a => { arrays.Add(a); return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            Parallel.For(0, 16, _ => ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, options, replacement)!));
            Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count());
            Assert.All(arrays, a => Assert.Equal(new object?[] { false, 4, "A&B" }, a));
            using var failure = new ZeroInitObservation("event"); object?[]? escaped = null;
            var failing = ZeroPrefixInitTests.Typed(source, a => { escaped = a; return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            Assert.Same(failure.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), failing)));
            Assert.Equal(new object?[] { false, 4, "A&B" }, escaped); Assert.All(arrays, a => Assert.NotSame(a, escaped));
            failure.Phase = null; ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), replacement)!);
            Assert.Equal(new object?[] { false, 4, "A&B" }, escaped);
            int before = failure.Constructors;
            Assert.Null(S.Deserialize<ZeroInitPacket>("<zero xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context)); Assert.Equal(before, failure.Constructors);
            var manual = new XmlTypeInfo<ZeroInitPacket>("manual", () => new() { Zeta = 9 }, []);
            Assert.Equal(9, S.Deserialize("<manual/>", context.Options, manual)!.Zeta);
            Assert.Same(source, context.GetTypeInfo(typeof(ZeroInitPacket)));
            var opaque = new RootConverter(); var opaqueOptions = new XmlSerializerOptions { TypeInfoResolver = context };
            opaqueOptions.Converters.Add(opaque);
            Assert.Same(opaque.Value, S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", opaqueOptions)); Assert.Equal(1, opaque.Reads);
        }
    }

    // #106 additive source checks; both retired Fact-array occurrences share this exact positive.
    [Fact]
    public void Required_zero_A1_original_model_and_actual_zero_priority_execute_both_modes()
    {
        const string original = "public class Model{public required int Value{get;init;}}";
        foreach (string body in new[] { original, original.Replace("public required", "public Model(){}public Model(int unused)=>throw new Exception();public required", StringComparison.Ordinal) })
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            ExecuteScalar(output, 1, "<Model><Value>0</Value></Model>", "Value", 0);
            RequiredZero(output, (type, context, info) => {
                Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                Assert.Throws<NotSupportedException>(() => S.Deserialize("<Model/>", type));
                Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs); Assert.Empty(info.RequiredConstructorParameters);
                Assert.Same(Assert.Single(info.Properties), Assert.Single(info.ConstructorParameters)); Assert.True(info.Properties[0].IsRequired); Assert.Null(info.Properties[0].Set);
            });
        }
    }

    [Fact]
    public void Required_zero_A2_exact_owned_ordinal_slots_defaults_bindings_and_direct_IL()
    {
        string body = Model.Replace("public int Zeta", "public required int Zeta", StringComparison.Ordinal);
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics); Bindings(output, run);
            RequiredZero(output, (type, context, info) => {
                Assert.Equal(new[] { "Alpha", "z", "wire_event" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
                Assert.Equal(new object?[] { false, 0, null }, info.ConstructorParameterDefaults); Assert.Empty(info.RequiredConstructorParameters);
                Assert.All(info.ConstructorParameters, p => { Assert.Same(p, info.Properties.Single(q => ReferenceEquals(p, q))); Assert.Null(p.Set); });
                Assert.Equal(new[] { "z" }, info.Properties.Where(p => p.IsRequired).Select(p => p.Name), StringComparer.Ordinal);
                foreach (var slot in info.ConstructorParameters)
                {
                    var ignored = new XmlPropertyInfo(slot.Name, slot.PropertyType, slot.Get, null, slot.Kind, slot.NamespaceUri, false, slot.Order, null, slot.IsGetNullable, slot.IsSetNullable, XmlIgnoreCondition.WhenReading);
                    var members = info.Properties.Select(p => ReferenceEquals(p, slot) ? ignored : p).ToArray();
                    var parameters = info.ConstructorParameters.Select(p => ReferenceEquals(p, slot) ? ignored : p).ToArray();
                    Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(type, "zero", null, members, "", null, null, null, null, null, info.CreateObjectWithArgs!, parameters, info.ConstructorParameterDefaults));
                }
                var value = S.Deserialize("<zero><z xmlns='urn:z'>0</z></zero>", type, context)!;
                Assert.Equal(111, type.GetProperty("Ordinary")!.GetValue(value)); Assert.Equal(false, type.GetProperty("Alpha")!.GetValue(value)); Assert.Null(type.GetProperty("event")!.GetValue(value));
                Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }, (IEnumerable<string>)type.GetProperty("Trace")!.GetValue(value)!, StringComparer.Ordinal);
                var creators = type.Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type));
                var edges = Edges(Assert.Single(creators)).ToArray(); Assert.Empty(((ConstructorInfo)Assert.Single(edges, e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type).Target).GetParameters());
                foreach (string name in new[] { "Alpha", "Zeta", "event" }) Assert.Single(edges, e => e.Target == type.GetProperty(name)!.SetMethod);
                Assert.DoesNotContain(edges, e => e.Target == type.GetProperty("Ordinary")!.SetMethod || e.Target == type.GetProperty("Tail")!.SetMethod);
            });
        }
    }

    [Fact]
    public void Required_zero_A1_A5_exclusions_PE_reflection_and_slot_limits_keep_healthy_siblings()
    {
        string[] excluded = [
            "public class Model{public required int Value{get;set;}}",
            "public class Model{public required int Value=23;public int Extra{get;init;}}",
            "public class Model{public required int Value{get;init;}public required int Field;}",
            "public class Model{[XmlIgnore]public required int Value{get;init;}public int Extra{get;init;}}",
            "public class Model{public required int Value{private get;init;}}",
            "public class B{}public class Model:B{public required int Value{get;init;}}",
            "public class Model{[XmlConstructor]public Model(){}public required int Value{get;init;}}",
            "public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Value{get;init;}}",
            "namespace System.Diagnostics.CodeAnalysis{public sealed class SetsRequiredMembersAttribute:Attribute{}}public class Model{[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public Model(){}public required int Value{get;init;}}",
            "namespace System.Runtime.CompilerServices{[AttributeUsage(AttributeTargets.All)]public sealed class RequiredMemberAttribute:Attribute{}}public class Model{public required int Value{get;init;}}",
            "public class Model{[Obsolete(\"user\",true)]public Model(){}public required int Value{get;init;}}",
            "public class Model{[Obsolete(\"Constructors of types with required members are not supported in this version of your compiler.\",true)]public Model(){}public required int Value{get;init;}}",
            "namespace System{public struct Guid{}}public class Model{public required Guid Value{get;init;}}"
        ];
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            foreach (string body in excluded) Reject(body, mode, "Model");
            foreach (string body in new[] {
                "public class Outer{public class Model{public required int Value{get;init;}}}",
                "public class Child{public required int Value{get;init;}}public class Model{public Child? Child{get;set;}}"
            })
            {
                string root = body.Contains("class Outer", StringComparison.Ordinal) ? "Outer.Model" : "Model";
                var (o, r) = Generate(Input([body, Registration(mode, root)]));
                Assert.Empty(r.Diagnostics); Emit(o);
            }
            foreach (string name in new[] { "Alpha", "Zeta", "Optional" })
                Reject("public class Model{" + string.Concat(new[] { "Alpha", "Zeta", "Optional" }.Select(n => (string.Equals(n, name, StringComparison.Ordinal) ? "[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]" : "") + "public " + (string.Equals(n, "Optional", StringComparison.Ordinal) ? "" : "required ") + "int " + n + "{get;init;}")) + "}", mode);
            foreach (int count in new[] { 32, 33 })
            {
                string body = "public class Model{" + string.Concat(Enumerable.Range(0, count).Select(i => "public " + (i == 0 ? "required " : "") + "int P" + i + "{get;init;}=99;")) + "}";
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics); ExecuteScalar(output, 32, "<Model><P0>0</P0><P31>6</P31></Model>", "P31", 6);
            }
            foreach (bool obsolete in new[] { false, true })
            {
                string body = "public class Model{" + (obsolete ? "[Obsolete(\"Constructors of types with required members are not supported in this version of your compiler.\",true)]public Model(){}" : "") + "public required int Value{get;init;}}";
                EmittedImage image = Emit(Input([body]));
                var (_, run) = Generate(Input([Registration(mode), Healthy], References.Append(image.ToReference())));
                Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("CXMLG002", d.Id)); Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
            }
        }
    }

    [Fact]
    public void Required_zero_A3_actual_options_occurrence_nil_Text_NRT_and_whole_required_writes()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string mapping in new[] { "", "[XmlText]", "[XmlAttribute(\"Value\")]" })
        {
            string body = "public class Model{" + mapping + "public required string? Value{get;init;}=\"seed\";}";
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => {
                var actual = new XmlSerializerOptions { RespectRequiredConstructorParameters = true, IgnoreNullValues = true };
                var supplied = (XmlSerializerContext)Activator.CreateInstance(context.GetType(), [actual])!;
                if (!string.Equals(mapping, "[XmlText]", StringComparison.Ordinal)) Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Model/>", actual, info));
                else Assert.Equal("", type.GetProperty("Value")!.GetValue(S.Deserialize("<Model/>", actual, info)));
                if (mapping.Length != 0)
                {
                    object nullValue = info.CreateObjectWithArgs!([null]);
                    Assert.Throws<XmlProcessingException>(() => S.Serialize(nullValue, actual, info));
                    string wire = string.Equals(mapping, "[XmlAttribute(\"Value\")]", StringComparison.Ordinal) ? "<Model Value=\"A&amp;B\" />" : "<Model>A&amp;B</Model>";
                    object present = S.Deserialize(wire, actual, info)!;
                    Assert.Equal("A&B", type.GetProperty("Value")!.GetValue(present));
                    Assert.Equal(wire, S.Serialize(present, actual, info));
                    if (string.Equals(mapping, "[XmlText]", StringComparison.Ordinal))
                    {
                        object empty = S.Deserialize("<Model/>", actual, info)!;
                        Assert.Equal("", type.GetProperty("Value")!.GetValue(empty));
                        Assert.Equal("<Model></Model>", S.Serialize(empty, actual, info));
                    }
                    return;
                }
                object value = S.Deserialize("<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", actual, info)!;
                Assert.Null(type.GetProperty("Value")!.GetValue(value)); Assert.Contains("nil=\"true\"", S.Serialize(value, actual, info));
                Assert.Same(info, context.GetTypeInfo(type));
                Assert.Same(actual, supplied.Options); Assert.Same(info, supplied.GetTypeInfo(type));
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string condition in new[] { "WhenWriting", "WhenWritingNull", "WhenWritingDefault" })
        {
            var (output, run) = Generate(Input(["public class Model{[XmlIgnore(Condition=XmlIgnoreCondition." + condition + ")]public required string? Value{get;init;}}", Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => {
                object value = S.Deserialize("<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", type, context)!;
                Assert.Contains("nil=\"true\"", S.Serialize(value, context.Options, info));
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (nn, nnRun) = Generate(Input(["public class Model{public required string Value{get;init;}=\"seed\";}", Registration(mode)])); Assert.Empty(nnRun.Diagnostics);
            RequiredZero(nn, (type, context, info) => {
                const string nil = "<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";
                Assert.Null(type.GetProperty("Value")!.GetValue(S.Deserialize(nil, new XmlSerializerOptions(), info)));
                Assert.Throws<XmlProcessingException>(() => S.Deserialize(nil, new XmlSerializerOptions { RespectNullableAnnotations = true }, info));
            });
            var (scalar, scalarRun) = Generate(Input(["public class Model{public required int Value{get;init;}}", Registration(mode)])); Assert.Empty(scalarRun.Diagnostics);
            RequiredZero(scalar, (type, context, info) => {
                var actual = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
                actual.Converters.Add(new Offset());
                var supplied = (XmlSerializerContext)Activator.CreateInstance(context.GetType(), [actual])!;
                Assert.Same(actual, supplied.Options); Assert.Same(info, supplied.GetTypeInfo(type));
                const string wire = "<Model><value>107</value></Model>";
                object value = S.Deserialize(wire, type, supplied)!;
                Assert.Equal(7, type.GetProperty("Value")!.GetValue(value));
                Assert.Equal("<Model><Value>107</Value></Model>", S.Serialize(value, supplied.Options, info));
                object explicitValue = S.Deserialize(wire, actual, info)!;
                Assert.Equal(7, type.GetProperty("Value")!.GetValue(explicitValue));
                Assert.Equal("<Model><Value>107</Value></Model>", S.Serialize(explicitValue, actual, info));
                Assert.Equal(107, type.GetProperty("Value")!.GetValue(S.Deserialize("<Model><Value>107</Value></Model>", context.Options, info)));
                Assert.Equal("<Model><Value>7</Value></Model>", S.Serialize(value, context.Options, info));
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (opaque, opaqueRun) = Generate(Input([
                "public class Model{public required string? Value{get;init;}}public class Opaque:XmlConverter<Model>{public static readonly Model Value=new(){Value=\"opaque\"};public override Model Read(CoreXmlReader r,XmlSerializerOptions o){r.Skip();return Value;}public override void Write(CoreXmlWriter w,Model v,XmlSerializerOptions o)=>throw new NotSupportedException();}public static class Consumer{public static bool Run(XmlSerializerContext c){var o=new XmlSerializerOptions{TypeInfoResolver=c};o.Converters.Add(new Opaque());return ReferenceEquals(Opaque.Value,XmlSerializer.Deserialize<Model>(\"<Model><opaque/></Model>\",o));}}", Registration(mode)]));
            Assert.Empty(opaqueRun.Diagnostics); RequiredZero(opaque, (type, context, info) => Assert.Equal(true, type.Assembly.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, [context])));
        }
        var suppressed = new XmlPropertyInfo("Value", typeof(string), _ => "x", null, XmlMemberKind.Element, "", true, 0, (_, _) => false);
        var manual = new XmlTypeInfo<object>("manual", () => new(), [suppressed]);
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new object(), new XmlSerializerOptions(), manual));
    }

    [Fact]
    public void Required_zero_A4_A5_terminal_phases_prior_effects_no_disposal_replay_and_operation_authority()
    {
        const string body = """
            public static class Probe{public static string? Phase;public static Model? Last;public static readonly ApplicationException Failure=new("owned");public static void Step(Model m,string phase){m.Trace.Add(phase);if(phase==Phase)throw Failure;}}
            public class Model:IXmlOnDeserializing,IXmlOnDeserialized,IDisposable{
                private int alpha=99,zeta=99,ordinary=99,tail=99;public Model(){Probe.Last=this;Probe.Step(this,"ctor");}
                public Model(int unused)=>throw new Exception("alternate");
                [XmlIgnore]public List<string> Trace{get;}=new();[XmlIgnore]public bool Disposed{get;private set;}
                public int Alpha{get=>alpha;init{Probe.Step(this,"Alpha");alpha=value;}}
                public required int Zeta{get=>zeta;init{Probe.Step(this,"Zeta");zeta=value;}}
                public int Ordinary{get=>ordinary;set{Probe.Step(this,"ordinary");ordinary=value;}}
                public int Tail{get=>tail;set{Probe.Step(this,"tail");tail=value;}}
                public void OnDeserializing()=>Probe.Step(this,"before");public void OnDeserialized()=>Probe.Step(this,"after");public void Dispose()=>Disposed=true;
            }
            public static class Consumer{public static string Run(XmlSerializerContext c){
                var info=c.GetTypeInfo(typeof(Model))!;const string wire="<Model><Tail>3</Tail><Zeta>4</Zeta><Ordinary>2</Ordinary><Alpha>1</Alpha></Model>";
                string[] order={"ctor","Alpha","Zeta","before","tail","ordinary","after"};
                foreach(string phase in order){Probe.Phase=phase;try{XmlSerializer.Deserialize<Model>(wire,c);throw new Exception("missing failure");}catch(ApplicationException e){if(!ReferenceEquals(e,Probe.Failure)||Probe.Last!.Disposed||!Probe.Last.Trace.SequenceEqual(order.Take(Array.IndexOf(order,phase)+1)))throw new Exception("terminal");if(phase=="Zeta"&&(Probe.Last.Alpha!=1||Probe.Last.Zeta!=99))throw new Exception("prior init");if(phase=="ordinary"&&Probe.Last.Tail!=3)throw new Exception("prior ordinary");}}
                Probe.Phase=null;var p=XmlSerializer.Deserialize<Model>(wire,c)!;if(!p.Trace.SequenceEqual(order)||p.Ordinary!=2)throw new Exception("replay/order");
                var last=Probe.Last;foreach(var (bad,expected) in new[]{("<Model/>",typeof(CoreXml.XmlProcessingException)),("<Model><Zeta>bad</Zeta></Model>",typeof(FormatException)),("<Model><Zeta>1</Zeta><Zeta>2</Zeta></Model>",typeof(CoreXml.XmlProcessingException))}){try{XmlSerializer.Deserialize<Model>(bad,c);throw new Exception("gather accepted");}catch(CoreXml.XmlProcessingException e)when(e.GetType()==expected){}catch(FormatException e)when(e.GetType()==expected){}if(!ReferenceEquals(last,Probe.Last))throw new Exception("early creator");}
                if(XmlSerializer.Deserialize<Model>("<Model xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>",c)!=null||!ReferenceEquals(last,Probe.Last))throw new Exception("nil authority");
                var arrays=new System.Collections.Concurrent.ConcurrentBag<object?[]>();var replacement=new CoreXml.Serialization.Metadata.XmlTypeInfo<Model>(info.RootName.Name,null,info.Properties,info.RootName.Namespace,info.OnSerializing,info.OnSerialized,info.OnDeserializing,info.OnDeserialized,info.UnmappedMemberHandling,a=>{arrays.Add(a);return (Model)info.CreateObjectWithArgs!(a);},info.ConstructorParameters,info.ConstructorParameterDefaults,info.RequiredConstructorParameters);
                var options=new XmlSerializerOptions();options.MakeReadOnly();System.Threading.Tasks.Parallel.For(0,16,_=>{var m=XmlSerializer.Deserialize(wire,options,replacement)!;if(m.Alpha!=1||m.Zeta!=4)throw new Exception("concurrent values");});if(arrays.Count!=16||arrays.Distinct(ReferenceEqualityComparer.Instance).Count()!=16||arrays.Any(a=>!a.SequenceEqual(new object?[]{1,4})))throw new Exception("ownership");
                object?[]? escaped=null;var failing=new CoreXml.Serialization.Metadata.XmlTypeInfo<Model>("Model",null,info.Properties,"",null,null,null,null,null,a=>{escaped=a;throw Probe.Failure;},info.ConstructorParameters,info.ConstructorParameterDefaults,info.RequiredConstructorParameters);
                try{XmlSerializer.Deserialize(wire,options,failing);throw new Exception("missing failure");}catch(ApplicationException e){if(!ReferenceEquals(e,Probe.Failure))throw;}XmlSerializer.Deserialize(wire,options,replacement);if(escaped==null||!escaped.SequenceEqual(new object?[]{1,4})||arrays.Any(a=>ReferenceEquals(a,escaped)))throw new Exception("escaped ownership");
                var manual=new CoreXml.Serialization.Metadata.XmlTypeInfo<Model>("manual",()=>new Model{Zeta=9},Array.Empty<CoreXml.Serialization.Metadata.XmlPropertyInfo>());if(XmlSerializer.Deserialize("<manual/>",options,manual)!.Zeta!=9||!ReferenceEquals(info,c.GetTypeInfo(typeof(Model))))throw new Exception("manual authority");return "ok";
            }}
            """;
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input(["global using System.Threading.Tasks;", body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => Assert.Equal("ok", type.Assembly.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, [context])));
        }
    }

    [Fact]
    public void Required_zero_SET_117_exact_published_migration_executes_both_modes()
    {
        const string body = "public class Model{public required int Value{get;set;}public int Extra{get;init;}}";
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => {
                Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
                Assert.Empty(info.RequiredConstructorParameters);
                Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                var value = S.Deserialize("<Model><Value>6</Value></Model>", type, context)!;
                Assert.Equal(6, type.GetProperty("Value")!.GetValue(value));
                var required = info.Properties.Single(p => string.Equals(p.Name, "Value", StringComparison.Ordinal));
                var extra = info.Properties.Single(p => string.Equals(p.Name, "Extra", StringComparison.Ordinal));
                Assert.True(required.IsRequired); Assert.NotNull(required.Set);
                Assert.Equal(6, required.Get(value)); Assert.Equal(0, extra.Get(value));
                Assert.Equal(new[] { "Extra", "Value" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
                Assert.Same(extra, info.ConstructorParameters[0]); Assert.Same(required, info.ConstructorParameters[1]);
                var zero = S.Deserialize("<Model><Value>0</Value><Extra>7</Extra></Model>", type, context)!;
                Assert.Equal(0, required.Get(zero)); Assert.Equal(7, extra.Get(zero));
            });
        }
    }

    [Fact]
    public void Required_zero_SET_117_missing_precedes_activation_and_creator_slots_never_replay()
    {
        const string body = """
            public class Model:IXmlOnDeserializing,IXmlOnDeserialized{
                public static int Constructors;public static readonly List<string> Trace=new();
                private int value;public Model(){Constructors++;Trace.Add("ctor");}
                public required int Value{get=>value;set{this.value=value;Trace.Add("set");}}
                public int Extra{get=>extra;init{extra=value;Trace.Add("init");}}private int extra;
                public void OnDeserializing()=>Trace.Add("before");public void OnDeserialized()=>Trace.Add("after");}
            """;
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => {
                Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                Assert.Equal(0, type.GetField("Constructors")!.GetValue(null));
                Assert.Empty((IEnumerable<string>)type.GetField("Trace")!.GetValue(null)!);
                var value = S.Deserialize("<Model><Value>6</Value></Model>", type, context)!;
                Assert.Equal(6, type.GetProperty("Value")!.GetValue(value));
                Assert.Equal(1, type.GetField("Constructors")!.GetValue(null));
                Assert.Equal(new[] { "ctor", "init", "set", "before", "after" }, (IEnumerable<string>)type.GetField("Trace")!.GetValue(null)!, StringComparer.Ordinal);
                Assert.Equal(new[] { "Extra", "Value" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
                Assert.Same(info.Properties.Single(p => string.Equals(p.Name, "Extra", StringComparison.Ordinal)), info.ConstructorParameters[0]);
                Assert.Same(info.Properties.Single(p => string.Equals(p.Name, "Value", StringComparison.Ordinal)), info.ConstructorParameters[1]);
            });
        }
    }

    [Fact]
    public void Annotated_fields_122_aliases_nullable_identity_and_property_order_source_and_PE()
    {
        const string body = "public class Model{[XmlPropertyOrder(-1)][XmlElement(\"first\")]public int Property{get;set;}[XmlElement(\"wire\",Namespace=\"urn:f\")]public string? Field;public int Unannotated;}";
        EmittedImage image = Emit(Input([body]));
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (bool imported in new[] { false, true })
        {
            var (output, run) = Generate(imported ? Input([Registration(mode)], References.Append(image.ToReference())) : Input([body, Registration(mode)]));
            Assert.Empty(run.Diagnostics);
            EmittedImage path = Emit(output); var load = new AssemblyLoadContext("fields-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, image) : null; var assembly = Load(load, path);
                var type = (component ?? assembly).GetType("Model", true)!;
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                var info = context.GetTypeInfo(type)!;
                Assert.Equal(new[] { "first", "wire" }, info.Properties.Select(p => p.Name), StringComparer.Ordinal);
                var field = info.Properties.Single(p => string.Equals(p.Name, "wire", StringComparison.Ordinal)); Assert.True(field.IsGetNullable); Assert.True(field.IsSetNullable);
                object value = S.Deserialize("<Model><wire xmlns='urn:f'>A&amp;B</wire><first>4</first></Model>", type, context)!;
                Assert.Equal("A&B", type.GetField("Field")!.GetValue(value)); Assert.Equal(4, type.GetProperty("Property")!.GetValue(value));
                Assert.Equal("urn:f", field.NamespaceUri); field.Set!(value, null); Assert.Null(field.Get(value));
                field.Set(value, "A&B");
                Assert.Equal("<Model><first>4</first><wire xmlns=\"urn:f\">A&amp;B</wire></Model>", S.Serialize(value, context.Options, info));
            }
            finally { load.Unload(); }
        }
    }

    [Fact]
    public void Annotated_fields_122_invalid_source_and_PE_preserve_healthy_context()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string member in new[] { "public readonly int Field;", "public static int Field;", "public volatile int Field;", "public List<int> Field=new();" })
        {
            string body = "public class Model{[XmlElement(\"wire\")]" + member + "}";
            Reject(body, mode);
            EmittedImage image = Emit(Input([body]));
            var (_, run) = Generate(Input([Registration(mode), Healthy], References.Append(image.ToReference())));
            Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("CXMLG002", d.Id));
            Assert.Contains("partial class Healthy", Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString());
        }
    }

    [Fact]
    public void Structural_struct_123_retained_box_and_semantic_ref_receiver_both_modes()
    {
        const string body = "public struct Model{[XmlElement(\"wire\")]public int Value{get;set;}public string? Text{get;set;}}";
        EmittedImage modelImage = Emit(Input([body]));
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (bool imported in new[] { false, true })
        {
            string registration = Registration(mode).Replace("typeof(Model))", "typeof(Model),StructuralStruct=true)", StringComparison.Ordinal);
            var (output, run) = Generate(imported ? Input([registration], References.Append(modelImage.ToReference())) : Input([body, registration])); Assert.Empty(run.Diagnostics);
            var model = output.GetTypeByMetadataName("Model")!;
            foreach (var source in Assert.Single(run.Results).GeneratedSources)
            {
                var semantic = output.GetSemanticModel(source.SyntaxTree);
                var calls = source.SyntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(n => n.Expression.ToString().Contains("Unsafe.Unbox", StringComparison.Ordinal)).ToArray();
                Assert.NotEmpty(calls);
                foreach (var call in calls)
                {
                    var symbol = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(call).Symbol);
                    Assert.Equal("System.Runtime.CompilerServices.Unsafe", symbol.ContainingType.ToDisplayString());
                    Assert.False(SymbolEqualityComparer.Default.Equals(output.Assembly, symbol.ContainingAssembly));
                    Assert.True(symbol.ReturnsByRef); Assert.False(symbol.ReturnsByRefReadonly);
                    Assert.True(SymbolEqualityComparer.Default.Equals(model, symbol.ReturnType));
                    Assert.Equal(SpecialType.System_Object, Assert.Single(symbol.Parameters).Type.SpecialType);
                }
                var core = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))));
                var metadataType = core.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlPropertyInfo")!;
                var expected = Assert.Single(metadataType.InstanceConstructors, c => c.Parameters.Length == 11);
                var creations = source.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                    .Where(n => string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, creations.Length);
                foreach (var creation in creations)
                    Assert.True(SymbolEqualityComparer.Default.Equals(expected, semantic.GetSymbolInfo(creation).Symbol));
                var defaults = source.SyntaxTree.GetRoot().DescendantNodes().OfType<DefaultExpressionSyntax>();
                Assert.Contains(defaults, n => SymbolEqualityComparer.Default.Equals(model, semantic.GetTypeInfo(n).Type));
            }
            EmittedImage image = Emit(output); var load = new AssemblyLoadContext("struct-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, modelImage) : null; var assembly = Load(load, image);
                var type = (component ?? assembly).GetType("Model", true)!;
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                var info = context.GetTypeInfo(type)!;
                Assert.NotNull(info.CreateObject); object box = info.CreateObject!(); object retained = box;
                var property = info.Properties.Single(p => string.Equals(p.Name, "wire", StringComparison.Ordinal)); property.Set!(box, 42);
                Assert.Same(retained, box); Assert.Equal(42, property.Get(retained)); Assert.Equal(42, type.GetProperty("Value")!.GetValue(retained));
                foreach (var (accessor, name) in new[] { (property.Get.Method, "get_Value"), (property.Set!.Method, "set_Value") })
                {
                    var edges = Edges(accessor).ToArray();
                    var unbox = Assert.IsAssignableFrom<MethodInfo>(Assert.Single(edges, e => string.Equals(e.Target.Name, "Unbox", StringComparison.Ordinal)).Target);
                    Assert.Equal(typeof(System.Runtime.CompilerServices.Unsafe), unbox.DeclaringType);
                    Assert.Equal(type, Assert.Single(unbox.GetGenericArguments())); Assert.Equal(type.MakeByRefType(), unbox.ReturnType);
                    Assert.Contains(edges, e => e.Target.Equals(type.GetMethod(name)));
                }
                var value = S.Deserialize("<Model><wire>6</wire><Text>A&amp;B</Text></Model>", type, context)!;
                Assert.Equal(6, property.Get(value)); Assert.Equal("A&B", type.GetProperty("Text")!.GetValue(value));
                Assert.Equal("<Model><wire>6</wire><Text>A&amp;B</Text></Model>", S.Serialize(value, context.Options, info));
            }
            finally { load.Unload(); }
        }
    }

    [Fact]
    public void Structural_struct_123_unopted_invalid_nested_and_PE_negatives_keep_siblings()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            // First-class property-bearing structs no longer require StructuralStruct=true.
            {
                var (structOut, structRun) = Generate(Input(["public struct Model{public int Value{get;set;}}", Registration(mode)]));
                Assert.Empty(structRun.Diagnostics);
                Emit(structOut);
            }
            foreach (string body in new[] {
                "public readonly struct Model{public int Value{get;}}",
                "public struct Model{public Model(){}public int Value{get;set;}}",
                "public struct Model{public int Value{get;init;}}",
                "public struct Model{[XmlElement(\"wire\")]public int Value;}",
                "public struct Model{public List<int> Value{get;set;}}",
                "public class Outer{public struct Model{public int Value{get;set;}}}" })
            {
                string type = body.Contains("class Outer", StringComparison.Ordinal) ? "Outer.Model" : "Model";
                string registration = Registration(mode, type).Replace("typeof(" + type + "))", "typeof(" + type + "),StructuralStruct=true)", StringComparison.Ordinal);
                EmittedImage image = Emit(Input([body]));
                foreach (bool imported in new[] { false, true })
                {
                    var (output, run) = Generate(imported ? Input([registration, Healthy], References.Append(image.ToReference())) : Input([body, registration, Healthy]));
                    Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("CXMLG002", d.Id));
                    string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                    Assert.Contains("partial class Healthy", source); Assert.DoesNotContain("partial class C :", source);
                    Emit(output, success: false);
                    Emit(output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), registration, StringComparison.Ordinal))));
                }
            }
            // A parent-only context preserves the legacy opaque leaf for field-only structs, without creating Child metadata.
            const string opaqueNested = "public struct OpaqueChild{public int Value;}public class Model{public OpaqueChild Child{get;set;}}";
            EmittedImage opaqueImage = Emit(Input([opaqueNested]));
            foreach (bool imported in new[] { false, true })
            {
                var (output, run) = Generate(imported ? Input([Registration(mode)], References.Append(opaqueImage.ToReference())) : Input([opaqueNested, Registration(mode)]));
                Assert.Empty(run.Diagnostics);
                string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                Assert.DoesNotContain("XmlTypeInfo<global::OpaqueChild>", source);
                Assert.DoesNotContain("Unsafe.Unbox", source);
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("opaque-child-" + Guid.NewGuid(), true);
                try
                {
                    var component = imported ? Load(load, opaqueImage) : null; var assembly = Load(load, image);
                    var model = (component ?? assembly).GetType("Model", true)!; var child = (component ?? assembly).GetType("OpaqueChild", true)!;
                    var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                    var property = Assert.Single(context.GetTypeInfo(model)!.Properties);
                    Assert.Equal(child, property.PropertyType); Assert.Null(context.GetTypeInfo(child));
                }
                finally { load.Unload(); }
            }
            // Property-bearing nested structs now receive first-class XmlTypeInfo metadata and fast-path support.
            const string firstClassNested = "public struct Child{public int Value{get;set;}}public class Model{public Child Child{get;set;}}";
            EmittedImage firstClassImage = Emit(Input([firstClassNested]));
            foreach (bool imported in new[] { false, true })
            {
                var (output, run) = Generate(imported ? Input([Registration(mode)], References.Append(firstClassImage.ToReference())) : Input([firstClassNested, Registration(mode)]));
                Assert.Empty(run.Diagnostics);
                string source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
                Assert.Contains("XmlTypeInfo<global::Child>", source);
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("struct-child-" + Guid.NewGuid(), true);
                try
                {
                    var component = imported ? Load(load, firstClassImage) : null; var assembly = Load(load, image);
                    var model = (component ?? assembly).GetType("Model", true)!; var child = (component ?? assembly).GetType("Child", true)!;
                    var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                    var property = Assert.Single(context.GetTypeInfo(model)!.Properties);
                    Assert.Equal(child, property.PropertyType); Assert.NotNull(context.GetTypeInfo(child));
                }
                finally { load.Unload(); }
            }
        }
    }

    [Fact]
    public void Generated_list_119_populates_existing_instance_without_setter_both_modes()
    {
        const string body = """
            public class Model{
                private List<int> items=new(){9};public static List<int>? Original;public static int Sets;
                public Model(){Original=items;}
                [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
                public List<int> Items{get=>items;set{Sets++;items=value;}}}
            """;
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); Assert.Empty(run.Diagnostics);
            RequiredZero(output, (type, context, info) => {
                Assert.Equal(XmlObjectCreationHandling.Populate, Assert.Single(info.Properties).ObjectCreationHandling);
                object value = S.Deserialize("<Model><Items><Item>1</Item><Item>2</Item></Items></Model>", type, context)!;
                object items = type.GetProperty("Items")!.GetValue(value)!;
                Assert.Same(type.GetField("Original")!.GetValue(null), items);
                Assert.Equal(new[] { 9, 1, 2 }, (IEnumerable<int>)items);
                Assert.Equal(0, type.GetField("Sets")!.GetValue(null));
                Assert.Equal("<Model><Items><Item>9</Item><Item>1</Item><Item>2</Item></Items></Model>", S.Serialize(value, context.Options, info));
            });
        }
    }

    private static void RequiredZero(Compilation output, Action<Type, XmlSerializerContext, XmlTypeInfo> check)
    {
        EmittedImage image = Emit(output); var load = new AssemblyLoadContext("required-zero-" + Guid.NewGuid(), true);
        try { var assembly = Load(load, image); var type = assembly.GetType("Model", true)!; var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!; check(type, context, context.GetTypeInfo(type)!); }
        finally { load.Unload(); }
    }

    private sealed class Offset : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value + 100);
    }
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Test converter deliberately exposes ZeroInitPacket to assert disposal behavior.")]
    private sealed class RootConverter : XmlConverter<ZeroInitPacket>
    {
        internal readonly ZeroInitPacket Value = new(); internal int Reads;
        public override ZeroInitPacket Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.Skip(); return Value; }
        public override void Write(CoreXmlWriter writer, ZeroInitPacket value, XmlSerializerOptions options) => throw new NotSupportedException();
    }

    private static void ExecuteScalar(Compilation output, int slots, string xml, string property, int expected, EmittedImage? modelPath = null)
    {
        EmittedImage path = Emit(output); var load = new AssemblyLoadContext("zero-scalar-" + Guid.NewGuid(), true);
        try
        {
            var component = modelPath is null ? null : Load(load, modelPath.Value);
            var a = Load(load, path); var model = (component ?? a).GetType("Model", true)!;
            var context = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!;
            Assert.Equal(slots, context.GetTypeInfo(model)!.ConstructorParameters.Count);
            var value = S.Deserialize(xml, model, context)!;
            Assert.Equal(expected, model.GetProperty(property)!.GetValue(value));
            if (slots == 32) Assert.Equal(0, model.GetProperty("P0")!.GetValue(value));
        }
        finally { load.Unload(); }
    }

    private static void Reject(string body, string mode, string type = "Model")
    {
        var (output, run) = Generate(Input([body, Registration(mode, type), Healthy]));
        Assert.NotEmpty(run.Diagnostics); Assert.All(run.Diagnostics, d => Assert.Equal("CXMLG002", d.Id));
        var source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        Assert.Contains("partial class Healthy", source); Assert.DoesNotContain("partial class C :", source);
        // Retain the failed whole project and partial bytes, rather than claiming it emitted.
        Emit(output, success: false);
        var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode, type), StringComparison.Ordinal)));
        Emit(sibling, expectedWarning: "CS0436"); // genuine source-name shadow controls may warn
    }

    private static void Bindings(Compilation output, GeneratorDriverRunResult run)
    {
        var root = output.GetTypeByMetadataName("Model")!;
        var core = Assert.IsAssignableFrom<IAssemblySymbol>(output.GetAssemblyOrModuleSymbol(References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))));
        foreach (var generated in Assert.Single(run.Results).GeneratedSources)
        {
            var semantic = output.GetSemanticModel(generated.SyntaxTree); var syntax = generated.SyntaxTree.GetRoot();
            var creation = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => string.Equals(n.Type.ToString(), "global::Model", StringComparison.Ordinal));
            var ctor = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(creation).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(root, ctor.ContainingType)); Assert.Empty(ctor.Parameters); Assert.Equal(Accessibility.Public, ctor.DeclaredAccessibility);
            Assert.Equal(new[] { "Alpha", "Zeta", "event" }, creation.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>().Select(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText), StringComparer.Ordinal);
            foreach (var assignment in creation.Initializer.Expressions.Cast<AssignmentExpressionSyntax>())
            {
                var member = Assert.IsAssignableFrom<IPropertySymbol>(semantic.GetSymbolInfo(assignment.Left).Symbol);
                Assert.True(SymbolEqualityComparer.Default.Equals(root, member.ContainingType)); Assert.True(member.SetMethod!.IsInitOnly);
                Assert.Equal(Accessibility.Public, member.GetMethod!.DeclaredAccessibility); Assert.Equal(Accessibility.Public, member.SetMethod.DeclaredAccessibility);
                var cast = Assert.IsType<CastExpressionSyntax>(assignment.Right);
                Assert.True(SymbolEqualityComparer.Default.Equals(member.Type, semantic.GetTypeInfo(cast.Type).Type));
            }
            var metadata = Assert.Single(syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>(), n => n.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal));
            var factory = Assert.IsAssignableFrom<IMethodSymbol>(semantic.GetSymbolInfo(metadata).Symbol);
            Assert.True(SymbolEqualityComparer.Default.Equals(core, factory.ContainingAssembly)); Assert.True(SymbolEqualityComparer.Default.Equals(root, Assert.Single(factory.ContainingType.TypeArguments)));
            Assert.Equal("createObjectWithArgs", factory.Parameters[9].Name);
            Assert.Contains("@event = (string?)__args[2]!", generated.SourceText.ToString());
            Assert.DoesNotContain("ReflectionXmlTypeInfoResolver", generated.SourceText.ToString());
        }
    }

    private static CSharpCompilation Input(IEnumerable<string> sources, IEnumerable<MetadataReference>? references = null) => CSharpCompilation.Create(
        "ZeroInit_" + Guid.NewGuid().ToString("N"), sources.Prepend(Globals).Select((s, i) => CSharpSyntaxTree.ParseText(SourceText.From(s, Encoding.UTF8), path: "input-" + i + ".cs")),
        references ?? References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

    private static string DirectoryFor(string name)
    {
        string root = Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT") ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root.");
        string path = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path;
    }
    private readonly record struct EmittedImage(byte[] PeBytes, byte[] PdbBytes, string? Path)
    {
        public MetadataReference ToReference() =>
            Path is not null ? MetadataReference.CreateFromFile(Path) : MetadataReference.CreateFromImage(PeBytes);
    }
    private static string Hash(string path) => RoslynTestReferences.GetCachedSha256(path);
    private static void Sources(Compilation input, string dir)
    {
        foreach (var (tree, index) in input.SyntaxTrees.Select((tree, index) => (tree, index))) File.WriteAllText(Path.Combine(dir, "source-" + index + ".cs"), tree.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "inputs.json"), JsonSerializer.Serialize(new {
            input.AssemblyName, Language = "CSharp", Pdb = "PortablePdb",
            Options = new { input.Options.OutputKind, input.Options.ModuleName, input.Options.MainTypeName,
                input.Options.OptimizationLevel, input.Options.CheckOverflow, input.Options.Platform, input.Options.GeneralDiagnosticOption,
                input.Options.WarningLevel, input.Options.ConcurrentBuild, input.Options.Deterministic, input.Options.ReportSuppressedDiagnostics,
                input.Options.MetadataImportOptions, SpecificDiagnosticOptions = input.Options.SpecificDiagnosticOptions.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                ((CSharpCompilationOptions)input.Options).AllowUnsafe, ((CSharpCompilationOptions)input.Options).NullableContextOptions,
                Usings = ((CSharpCompilationOptions)input.Options).Usings.ToArray(),
                input.Options.CryptoKeyContainer, input.Options.CryptoKeyFile, input.Options.DelaySign, input.Options.PublicSign,
                AssemblyIdentityComparer = input.Options.AssemblyIdentityComparer.GetType().AssemblyQualifiedName,
                MetadataReferenceResolver = input.Options.MetadataReferenceResolver?.GetType().AssemblyQualifiedName,
                SourceReferenceResolver = input.Options.SourceReferenceResolver?.GetType().AssemblyQualifiedName,
                XmlReferenceResolver = input.Options.XmlReferenceResolver?.GetType().AssemblyQualifiedName,
                StrongNameProvider = input.Options.StrongNameProvider?.GetType().AssemblyQualifiedName },
            XmlInputs = new[] { ZeroPrefixInitTests.Wire, "<zero/>", "<Model/>", "<Model><Value>6</Value></Model>", "<Model><P31>6</P31></Model>" },
            References = input.References.Select(r => new { r.Display, Aliases = r.Properties.Aliases.ToArray(), r.Properties.EmbedInteropTypes,
                Sha256 = r.Display is { } p && File.Exists(p) ? Hash(p) : throw new InvalidOperationException("References must have retained whole file inputs.") }),
            Trees = input.SyntaxTrees.Select(t => new { t.FilePath, Encoding = t.Encoding?.WebName, Language = ((CSharpParseOptions)t.Options).LanguageVersion.ToString() }),
            Producers = new[] { typeof(XmlSerializerGenerator).Assembly.Location, typeof(XmlSerializerContext).Assembly.Location, typeof(CSharpCompilation).Assembly.Location, typeof(Compilation).Assembly.Location, typeof(ZeroPrefixInitGenerationTests).Assembly.Location, typeof(object).Assembly.Location }.Select(p => new { Path = p, Sha256 = Hash(p) })
        }, s_indentedJson));
        File.WriteAllText(Path.Combine(dir, "input-diagnostics.txt"), string.Join("\n", input.GetDiagnostics()));
    }
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(Compilation input)
    {
        string? dir = RoslynTestHarness.ArchiveImagesEnabled ? DirectoryFor(input.AssemblyName! + "-generator") : null;
        if (dir is not null)
        {
            Sources(input, dir);
            File.WriteAllText(Path.Combine(dir, "emit-state.txt"), "Emit not reached by this generator attempt.");
        }
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        try
        {
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics); var run = driver.GetRunResult();
            if (dir is not null)
            {
                foreach (var source in run.Results.SelectMany(r => r.GeneratedSources)) File.WriteAllText(Path.Combine(dir, source.HintName), source.SourceText.ToString(), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(dir, "generator-diagnostics.txt"), string.Join("\n", run.Diagnostics.Concat(diagnostics)));
                File.WriteAllText(Path.Combine(dir, "compiler-diagnostics.txt"), string.Join("\n", output.GetDiagnostics()));
                File.WriteAllText(Path.Combine(dir, "generator-exceptions.txt"), string.Join("\n", run.Results.Select(r => r.Exception?.ToString())));
            }
            Assert.Null(Assert.Single(run.Results).Exception); return (output, run);
        }
        catch (Exception error) { if (dir is not null) File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static EmittedImage Emit(Compilation input, bool success = true, string? expectedWarning = null)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var pe = new MemoryStream();
            using var pdb = new MemoryStream();
            EmitResult memResult = input.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            Assert.Equal(success, memResult.Success);
            if (success) Assert.DoesNotContain(memResult.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal));
            return new EmittedImage(pe.ToArray(), pdb.ToArray(), Path: null);
        }
        string dir = DirectoryFor(input.AssemblyName! + "-emit"); Sources(input, dir);
        string path = Path.Combine(dir, input.AssemblyName + ".dll");
        File.WriteAllText(Path.Combine(dir, "emit-started.txt"), "Emit about to be called; result not yet known.");
        try
        {
            EmitResult result;
            using (var pe = new FileStream(path, FileMode.CreateNew))
            using (var pdb = new FileStream(Path.ChangeExtension(path, ".pdb"), FileMode.CreateNew))
                result = input.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            File.WriteAllText(Path.Combine(dir, "diagnostics.txt"), string.Join("\n", result.Diagnostics));
            File.WriteAllText(Path.Combine(dir, "emit-result.txt"), "Success=" + result.Success);
            Assert.Equal(success, result.Success);
            if (success) Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal));
            return new EmittedImage([], [], path);
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(dir, "failure.txt"), error.ToString()); throw; }
    }
    private static Assembly Load(AssemblyLoadContext load, EmittedImage image)
    {
        if (image.Path is not null)
        {
            using var pe = File.OpenRead(image.Path); using var pdb = File.OpenRead(Path.ChangeExtension(image.Path, ".pdb")); return load.LoadFromStream(pe, pdb);
        }
        using var peMem = new MemoryStream(image.PeBytes, writable: false);
        using var pdbMem = new MemoryStream(image.PdbBytes, writable: false);
        return load.LoadFromStream(peMem, pdbMem);
    }
    private static IEnumerable<(OpCode Op, MethodBase Target)> Edges(MethodInfo method)
    {
        var bytes = method.GetMethodBody()?.GetILAsByteArray(); if (bytes is null) yield break;
        var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);
        for (int i = 0; i < bytes.Length;)
        {
            short value = bytes[i++] == 0xfe ? unchecked((short)(0xfe00 | bytes[i++])) : bytes[i - 1]; var op = codes[value];
            if (op.OperandType == OperandType.InlineMethod) yield return (op, method.Module.ResolveMethod(BitConverter.ToInt32(bytes, i), method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments())!);
            i += op.OperandType switch { OperandType.InlineNone => 0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1, OperandType.InlineVar => 2, OperandType.InlineI8 or OperandType.InlineR => 8, OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, i), _ => 4 };
        }
    }
}

[XmlSourceGenerationOptions(WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n", RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[XmlSerializable(typeof(ZeroInitPacket)), XmlSerializable(typeof(InitOnlyZero)), XmlSerializable(typeof(ZeroInitRequiredXml)), XmlSerializable(typeof(ZeroInitNonNullable)), XmlSerializable(typeof(ZeroInitWriteIgnored)), XmlSerializable(typeof(ZeroInitText)), XmlSerializable(typeof(ZeroInitDefaults)), XmlSerializable(typeof(ZeroInitLegacy))]
public partial class ZeroInitDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ZeroInitPacket)), XmlSerializable(typeof(InitOnlyZero)), XmlSerializable(typeof(ZeroInitRequiredXml)), XmlSerializable(typeof(ZeroInitNonNullable)), XmlSerializable(typeof(ZeroInitWriteIgnored)), XmlSerializable(typeof(ZeroInitText)), XmlSerializable(typeof(ZeroInitDefaults)), XmlSerializable(typeof(ZeroInitLegacy))]
public partial class ZeroInitMetadataContext : XmlSerializerContext;
