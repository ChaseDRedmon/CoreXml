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
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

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

    [Test]
    public void Source_and_flat_PE_zero_init_roots_execute_in_Default_and_Metadata_modes()
    {
        // The model and consumer images (including portable PDBs) are closed on disk before use.
        EmittedImage modelImage = Emit(Input([Model]));
        foreach (bool imported in new[] { false, true }) foreach (string mode in new[] { "Default", "Metadata" })
        {
            var refs = imported ? References.Append(modelImage.ToReference()) : References;
            var (output, run) = Generate(Input(imported ? [Registration(mode)] : [Model, Registration(mode)], refs));
            run.Diagnostics.ShouldBeEmpty(); Bindings(output, run); EmittedImage image = Emit(output);
            var load = new AssemblyLoadContext("zero-init-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, modelImage) : null; var assembly = Load(load, image); component ??= assembly;
                Type model = component.GetType("Model", true)!;
                var options = new XmlSerializerOptions { RespectRequiredConstructorParameters = true };
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!, [options])!;
                var info = context.GetTypeInfo(model)!; ZeroPrefixInitTests.Metadata(info);
                object read = S.Deserialize(ZeroPrefixInitTests.Wire, model, context)!; // read FIRST, not a roundtrip oracle
                model.GetProperty("Zeta")!.GetValue(read).ShouldBe(4); model.GetProperty("event")!.GetValue(read).ShouldBe("A&B");
                model.GetProperty("Ordinary")!.GetValue(read).ShouldBe(2); model.GetProperty("Tail")!.GetValue(read).ShouldBe(3);
                NUnit.Framework.Assert.That((IEnumerable<string>)model.GetProperty("Trace")!.GetValue(read)!, Is.EqualTo(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                object absent = S.Deserialize("<zero/>", model, context)!;
                model.GetProperty("Alpha")!.GetValue(absent).ShouldBe(false); model.GetProperty("Zeta")!.GetValue(absent).ShouldBe(0);
                model.GetProperty("event")!.GetValue(absent).ShouldBeNull(); model.GetProperty("Ordinary")!.GetValue(absent).ShouldBe(111);
                NUnit.Framework.Assert.That((IEnumerable<string>)model.GetProperty("Trace")!.GetValue(absent)!, Is.EqualTo(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                model.GetProperty("Zeta")!.GetValue(S.Deserialize(ZeroPrefixInitTests.Wire, options, info)).ShouldBe(4);
                var creators = assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    .Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model)).ToArray();
                var creator = creators.ShouldHaveSingleItem(); var edges = Edges(creator).ToArray();
                var ctor = edges.Where(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == model).ShouldHaveSingleItem();
                ctor.Target.ShouldBeAssignableTo<ConstructorInfo>()!.GetParameters().ShouldBeEmpty();
                foreach (string name in new[] { "Alpha", "Zeta", "event" }) edges.Where(e => e.Target == model.GetProperty(name)!.SetMethod).ShouldHaveSingleItem();
                edges.Any(e => e.Target == model.GetProperty("Ordinary")!.SetMethod || e.Target == model.GetProperty("Tail")!.SetMethod).ShouldBeFalse();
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
            result.Diagnostics.ShouldBeEmpty(); ExecuteScalar(simple, 1, "<Model><Value>6</Value></Model>", "Value", 6, imported ? implicitImage : null);
        }
    }

    [Test]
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
                r.Diagnostics.ShouldBeEmpty(); Emit(o);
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
                if (count == 33) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<Model/>", type));
                else type.GetProperty("P31")!.GetValue(S.Deserialize("<Model/>", type)).ShouldBe(0);
            }
            finally { runtime.Unload(); }
            foreach (string mode in new[] { "Default", "Metadata" })
            {
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
                ExecuteScalar(output, 32, "<Model><P31>6</P31></Model>", "P31", 6);
            }
        }
        var (legacy, legacyRun) = Generate(Input(["public class Model{public int Value{get;set;}=23;}", Registration("Default")]));
        legacyRun.Diagnostics.ShouldBeEmpty(); string text = legacyRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        text.ShouldContain("static () => new global::Model()",Shouldly.Case.Sensitive); text.ShouldNotContain("static __args",Shouldly.Case.Sensitive); Emit(legacy);
        var (marked, markedRun) = Generate(Input(["public class Model{public Model()=>throw new Exception();[XmlConstructor]public Model(int value=7){Value=value;}public int Value{get;init;}}", Registration("Metadata")]));
        markedRun.Diagnostics.ShouldBeEmpty(); ExecuteScalar(marked, 1, "<Model/>", "Value", 7);
    }

    [Test]
    public void Hierarchy_zero_init_original_oracle_and_base_only_root_only_plans_execute()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string body in new[] {
            "public class B{}public class Model:B{public int Value{get;init;}}",
            "public abstract class B{protected B(int unused){}public int Value{get;init;}=31;}public class Model:B{public Model():base(7){}}",
            "public abstract class B{protected B(int unused){}}public class Model:B{public Model():base(7){}public int Value{get;init;}=31;}"
        })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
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
                var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
                ExecuteScalar(output, 32, "<Model><P31>6</P31></Model>", "P31", 6);
                ExecuteScalar(output, 32, "<Model/>", "P31", 0);
            }
            // A genuine marked argument wins over public zero, including an inherited INIT binding.
            const string markedArgument = "public class B{public int Value{get;init;}}public class Model:B{public Model()=>throw new Exception(\"unselected\");[XmlConstructor]public Model(int value=7){Value=value;}}";
            var (marked, markedRun) = Generate(Input([markedArgument, Registration(mode)])); markedRun.Diagnostics.ShouldBeEmpty();
            ExecuteScalar(marked, 1, "<Model/>", "Value", 7);
            ExecuteScalar(marked, 1, "<Model><Value>8</Value></Model>", "Value", 8);
        }
    }

    [Test]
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
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            var root = output.GetTypeByMetadataName("Model")!;
            var owners = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal) { ["Alpha"] = root, ["Zeta"] = root.BaseType!.BaseType!, ["event"] = root.BaseType! };
            var generated = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            var semantic = output.GetSemanticModel(generated.SyntaxTree);
            var syntax = generated.SyntaxTree.GetRoot();
            var creation = syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n => string.Equals(n.Type.ToString(), "global::Model", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var selected = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            SymbolEqualityComparer.Default.Equals(root, selected.ContainingType).ShouldBeTrue(); selected.Parameters.ShouldBeEmpty();
            selected.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            var assignments = creation.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>().ToArray();
            NUnit.Framework.Assert.That(assignments.Select(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText), Is.EqualTo(new[] { "Alpha", "Zeta", "event" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            foreach (var assignment in assignments)
            {
                string name = ((IdentifierNameSyntax)assignment.Left).Identifier.ValueText;
                var actual = semantic.GetSymbolInfo(assignment.Left).Symbol.ShouldBeAssignableTo<IPropertySymbol>()!;
                var expected = owners[name].GetMembers(name).OfType<IPropertySymbol>().ShouldHaveSingleItem();
                SymbolEqualityComparer.Default.Equals(expected, actual).ShouldBeTrue();
                actual.SetMethod!.IsInitOnly.ShouldBeTrue(); actual.SetMethod.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                actual.GetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                var cast = assignment.Right.ShouldBeOfType<CastExpressionSyntax>();
                SymbolEqualityComparer.Default.Equals(actual.Type, semantic.GetTypeInfo(cast.Type).Type).ShouldBeTrue();
                if (string.Equals(name, "event", StringComparison.Ordinal))
                {
                    actual.Type.NullableAnnotation.ShouldBe(NullableAnnotation.Annotated);
                    cast.Type.ToString().ShouldBe("string?");
                }
            }
            var core = output.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlTypeInfo`1")!;
            var metadata = syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n => n.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var factory = semantic.GetSymbolInfo(metadata).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            SymbolEqualityComparer.Default.Equals(core, factory.ContainingType.OriginalDefinition).ShouldBeTrue();
            SymbolEqualityComparer.Default.Equals(root, factory.ContainingType.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            factory.Parameters[9].Name.ShouldBe("createObjectWithArgs");
            generated.SourceText.ToString().ShouldNotContain("ReflectionXmlTypeInfoResolver",Shouldly.Case.Sensitive);
            RequiredZero(output, (type, context, info) => {
                info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull();
                NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "Alpha", "z", "wire_event" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                info.ConstructorParameterDefaults.ShouldBe(new object?[] { false, 0, null });
                info.RequiredConstructorParameters.ShouldBeEmpty();
                foreach (var p in info.ConstructorParameters) { p.ShouldBeSameAs(info.Properties.Single(x => string.Equals(x.Name, p.Name, StringComparison.Ordinal))); p.Set.ShouldBeNull(); }
                object read = S.Deserialize(ZeroPrefixInitTests.Wire, type, context)!;
                type.GetProperty("Zeta")!.GetValue(read).ShouldBe(4); type.GetProperty("event")!.GetValue(read).ShouldBe("A&B");
                type.GetProperty("Ordinary")!.GetValue(read).ShouldBe(2); type.GetProperty("Tail")!.GetValue(read).ShouldBe(3);
                NUnit.Framework.Assert.That((IEnumerable<string>)type.GetProperty("Trace")!.GetValue(read)!, Is.EqualTo(new[] { "base", "root", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                object absent = S.Deserialize("<zero/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true }, info)!;
                type.GetProperty("Alpha")!.GetValue(absent).ShouldBe(false); type.GetProperty("Zeta")!.GetValue(absent).ShouldBe(0); type.GetProperty("event")!.GetValue(absent).ShouldBeNull();
                type.GetProperty("Ordinary")!.GetValue(absent).ShouldBe(111); type.GetProperty("Tail")!.GetValue(absent).ShouldBe(99);
                NUnit.Framework.Assert.That((IEnumerable<string>)type.GetProperty("Trace")!.GetValue(absent)!, Is.EqualTo(new[] { "base", "root", "Alpha", "Zeta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                var creator = type.Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type)).ShouldHaveSingleItem();
                var edges = Edges(creator).ToArray();
                edges.Where(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type).ShouldHaveSingleItem().Target.ShouldBeAssignableTo<ConstructorInfo>()!.GetParameters().ShouldBeEmpty();
                foreach (string name in owners.Keys)
                {
                    var owner = type.Assembly.GetType(owners[name].Name, true)!;
                    var setter = owner.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)!.SetMethod!;
                    edges.Where(e => e.Target == setter).ShouldHaveSingleItem();
                    setter.DeclaringType.ShouldBe(owner);
                    owner.IsInstanceOfType(read).ShouldBeTrue();
                }
                edges.Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType != type).ShouldBeFalse();
                edges.Any(e => e.Target == type.BaseType!.BaseType!.GetProperty("Ordinary")!.SetMethod || e.Target == type.GetProperty("Tail")!.SetMethod).ShouldBeFalse();
            });
        }
    }

    [Test]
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
            }) { var (o, r) = Generate(Input([body, Registration(mode)])); r.Diagnostics.ShouldBeEmpty(); Emit(o); }
            // Complete source must include every level, not just the root or its immediate base.
            foreach (bool deep in new[] { false, true })
            {
                EmittedImage image = Emit(Input(["public class Imported{public int Value{get;init;}}"]));
                string body = deep ? "public class Middle:Imported{}public class Model:Middle{}" : "public class Model:Imported{}";
                var (output, run) = Generate(Input([body, Registration(mode), Healthy], References.Append(image.ToReference())));
                run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
                string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                source.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); source.ShouldNotContain("partial class C :",Shouldly.Case.Sensitive);
                Emit(output, success: false);
                Emit(output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode), StringComparison.Ordinal))));
            }
            EmittedImage hierarchy = Emit(Input(["public class B{public int Value{get;init;}}public class Model:B{}"]));
            var (imported, result) = Generate(Input([Registration(mode), Healthy], References.Append(hierarchy.ToReference())));
            result.Diagnostics.ShouldNotBeEmpty(); result.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
            result.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
            Emit(imported, success: false);
            Emit(imported.RemoveSyntaxTrees(imported.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode), StringComparison.Ordinal))));
        }
    }

    [Test]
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
            hidden.Diagnostics.ShouldNotBeEmpty(); hidden.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
            // Genuine scalar via extern alias, but the globally spelled initializer cast would rebound.
            string bcl = typeof(Guid).Assembly.Location;
            var scalarRefs = References.Select(r => string.Equals(r.Display, bcl, StringComparison.Ordinal) ? r.WithProperties(r.Properties.WithAliases(["global", "bcl"])) : r);
            var (_, rebound) = Generate(Input(["extern alias bcl;namespace System{public sealed class Guid{}}public class Model{public bcl::System.Guid Value{get;init;}}", Registration(mode), Healthy], scalarRefs));
            rebound.Diagnostics.ShouldNotBeEmpty(); rebound.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); rebound.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Generated_required_nullable_directional_and_supplied_option_contracts_agree()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            using var scope = new ZeroInitObservation();
            var info = context.GetTypeInfo(typeof(ZeroInitPacket))!; ZeroPrefixInitTests.Metadata(info);
            var legacyInfo = context.GetTypeInfo(typeof(ZeroInitLegacy))!;
            legacyInfo.CreateObject.ShouldNotBeNull(); legacyInfo.CreateObjectWithArgs.ShouldBeNull();
            var legacy = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>", context)!;
            legacy.Value.ShouldBe(3); NUnit.Framework.Assert.That(legacy.Trace, Is.EqualTo(new[] { "ctor", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy/>", context)!.Value.ShouldBe(99);
            DirectionalIgnoreTests.AssertReadRoutes<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context.Options, info, context, ZeroPrefixInitTests.Packet);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>", context));
            scope.Constructors.ShouldBe(24); // only the 24 successful shared read routes activated Packet
            S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>", context)!.Value.ShouldBeNull();
            var actual = new XmlSerializerOptions { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
                WriteIndented = true, IndentCharacter = '\t', IndentSize = 2, NewLine = "\r\n" };
            var nn = context.GetTypeInfo(typeof(ZeroInitNonNullable))!;
            ((ZeroInitNonNullable)S.Deserialize("<ZeroInitNonNullable/>", actual, nn)!).Value.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", actual, nn));
            ((InitOnlyZero)S.Deserialize("<InitOnlyZero/>", actual, context.GetTypeInfo(typeof(InitOnlyZero))!)!).Value.ShouldBe(0);
            S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>", context)!.Value.ShouldBe(5);
            S.Serialize(new ZeroInitWriteIgnored { Value = 5 }, context).ShouldBe("<ZeroInitWriteIgnored />");
            string xml = S.Serialize(new ZeroInitPacket(), actual, info); xml.ShouldContain("\r\n\t\t",Shouldly.Case.Sensitive);
            S.Serialize(new ZeroInitPacket(), new XmlSerializerOptions(), info).ShouldNotContain("\r\n",Shouldly.Case.Sensitive);
            S.Deserialize<ZeroInitText>("<ZeroInitText/>", context)!.Value.ShouldBe("");
            S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>", context)!.Bytes.ShouldBeNull();
            var suppliedOptions = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
            suppliedOptions.Converters.Add(new Offset());
            XmlSerializerContext supplied = context is ZeroInitDefaultContext ? new ZeroInitDefaultContext(suppliedOptions) : new ZeroInitMetadataContext(suppliedOptions);
            supplied.Options.ShouldBeSameAs(suppliedOptions); supplied.Options.WriteIndented.ShouldBeFalse();
            supplied.GetTypeInfo(typeof(ZeroInitPacket)).ShouldBeSameAs(info);
            S.Deserialize<InitOnlyZero>("<InitOnlyZero><value>107</value></InitOnlyZero>", supplied)!.Value.ShouldBe(7);
            S.Serialize(new InitOnlyZero { Value = 7 }, supplied).ShouldBe("<InitOnlyZero><Value>107</Value></InitOnlyZero>");
        }
    }

    [Test]
    public void Generated_faults_authority_and_operation_ownership_remain_terminal()
    {
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new ZeroInitDefaultContext(), new ZeroInitMetadataContext() })
        {
            foreach (string phase in new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" })
            {
                using var scope = new ZeroInitObservation(phase);
                ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<ZeroInitPacket>(ZeroPrefixInitTests.Wire, context)).ShouldBeSameAs(scope.Failure);
                scope.Constructors.ShouldBe(1); var p = scope.Last.ShouldBeOfType<ZeroInitPacket>(); p.Disposed.ShouldBeFalse();
                string[] order = ["ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after"];
                NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(order.Take(Array.IndexOf(order, phase) + 1)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                if (string.Equals(phase, "Zeta", StringComparison.Ordinal)) { p.Alpha.ShouldBeFalse(); p.Zeta.ShouldBe(99); }
                if (string.Equals(phase, "after", StringComparison.Ordinal)) { p.Ordinary.ShouldBe(2); p.Tail.ShouldBe(3); }
            }
            var source = context.GetTypeInfo(typeof(ZeroInitPacket))!; var arrays = new ConcurrentBag<object?[]>();
            var replacement = ZeroPrefixInitTests.Typed(source, a => { arrays.Add(a); return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            var options = new XmlSerializerOptions(); options.MakeReadOnly();
            Parallel.For(0, 16, _ => ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, options, replacement)!));
            arrays.Count.ShouldBe(16); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
            arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { false, 4, "A&B" }));
            using var failure = new ZeroInitObservation("event"); object?[]? escaped = null;
            var failing = ZeroPrefixInitTests.Typed(source, a => { escaped = a; return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
            ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), failing)).ShouldBeSameAs(failure.Failure);
            escaped.ShouldBe(new object?[] { false, 4, "A&B" }); arrays.ShouldAllMatch(a => escaped.ShouldNotBeSameAs(a));
            failure.Phase = null; ZeroPrefixInitTests.Packet(S.Deserialize(ZeroPrefixInitTests.Wire, new XmlSerializerOptions(), replacement)!);
            escaped.ShouldBe(new object?[] { false, 4, "A&B" });
            int before = failure.Constructors;
            S.Deserialize<ZeroInitPacket>("<zero xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", context).ShouldBeNull(); failure.Constructors.ShouldBe(before);
            var manual = new XmlTypeInfo<ZeroInitPacket>("manual", () => new() { Zeta = 9 }, []);
            S.Deserialize("<manual/>", context.Options, manual)!.Zeta.ShouldBe(9);
            context.GetTypeInfo(typeof(ZeroInitPacket)).ShouldBeSameAs(source);
            var opaque = new RootConverter(); var opaqueOptions = new XmlSerializerOptions { TypeInfoResolver = context };
            opaqueOptions.Converters.Add(opaque);
            S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", opaqueOptions).ShouldBeSameAs(opaque.Value); opaque.Reads.ShouldBe(1);
        }
    }

    // #106 additive source checks; both retired Fact-array occurrences share this exact positive.
    [Test]
    public void Required_zero_A1_original_model_and_actual_zero_priority_execute_both_modes()
    {
        const string original = "public class Model{public required int Value{get;init;}}";
        foreach (string body in new[] { original, original.Replace("public required", "public Model(){}public Model(int unused)=>throw new Exception();public required", StringComparison.Ordinal) })
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            ExecuteScalar(output, 1, "<Model><Value>0</Value></Model>", "Value", 0);
            RequiredZero(output, (type, context, info) => {
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<Model/>", type));
                info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull(); info.RequiredConstructorParameters.ShouldBeEmpty();
                info.ConstructorParameters.ShouldHaveSingleItem().ShouldBeSameAs(info.Properties.ShouldHaveSingleItem()); info.Properties[0].IsRequired.ShouldBeTrue(); info.Properties[0].Set.ShouldBeNull();
            });
        }
    }

    [Test]
    public void Required_zero_A2_exact_owned_ordinal_slots_defaults_bindings_and_direct_IL()
    {
        string body = Model.Replace("public int Zeta", "public required int Zeta", StringComparison.Ordinal);
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty(); Bindings(output, run);
            RequiredZero(output, (type, context, info) => {
                NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "Alpha", "z", "wire_event" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                info.ConstructorParameterDefaults.ShouldBe(new object?[] { false, 0, null }); info.RequiredConstructorParameters.ShouldBeEmpty();
                info.ConstructorParameters.ShouldAllMatch(p => { info.Properties.Single(q => ReferenceEquals(p, q)).ShouldBeSameAs(p); p.Set.ShouldBeNull(); });
                NUnit.Framework.Assert.That(info.Properties.Where(p => p.IsRequired).Select(p => p.Name), Is.EqualTo(new[] { "z" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                foreach (var slot in info.ConstructorParameters)
                {
                    var ignored = new XmlPropertyInfo(slot.Name, slot.PropertyType, slot.Get, null, slot.Kind, slot.NamespaceUri, false, slot.Order, null, slot.IsGetNullable, slot.IsSetNullable, XmlIgnoreCondition.WhenReading);
                    var members = info.Properties.Select(p => ReferenceEquals(p, slot) ? ignored : p).ToArray();
                    var parameters = info.ConstructorParameters.Select(p => ReferenceEquals(p, slot) ? ignored : p).ToArray();
                    ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo(type, "zero", null, members, "", null, null, null, null, null, info.CreateObjectWithArgs!, parameters, info.ConstructorParameterDefaults));
                }
                var value = S.Deserialize("<zero><z xmlns='urn:z'>0</z></zero>", type, context)!;
                type.GetProperty("Ordinary")!.GetValue(value).ShouldBe(111); type.GetProperty("Alpha")!.GetValue(value).ShouldBe(false); type.GetProperty("event")!.GetValue(value).ShouldBeNull();
                NUnit.Framework.Assert.That((IEnumerable<string>)type.GetProperty("Trace")!.GetValue(value)!, Is.EqualTo(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                var creators = type.Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type));
                var edges = Edges(creators.ShouldHaveSingleItem()).ToArray(); ((ConstructorInfo)edges.Where(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == type).ShouldHaveSingleItem().Target).GetParameters().ShouldBeEmpty();
                foreach (string name in new[] { "Alpha", "Zeta", "event" }) edges.Where(e => e.Target == type.GetProperty(name)!.SetMethod).ShouldHaveSingleItem();
                edges.Any(e => e.Target == type.GetProperty("Ordinary")!.SetMethod || e.Target == type.GetProperty("Tail")!.SetMethod).ShouldBeFalse();
            });
        }
    }

    [Test]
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
                r.Diagnostics.ShouldBeEmpty(); Emit(o);
            }
            foreach (string name in new[] { "Alpha", "Zeta", "Optional" })
                Reject("public class Model{" + string.Concat(new[] { "Alpha", "Zeta", "Optional" }.Select(n => (string.Equals(n, name, StringComparison.Ordinal) ? "[XmlIgnore(Condition=XmlIgnoreCondition.WhenReading)]" : "") + "public " + (string.Equals(n, "Optional", StringComparison.Ordinal) ? "" : "required ") + "int " + n + "{get;init;}")) + "}", mode);
            foreach (int count in new[] { 32, 33 })
            {
                string body = "public class Model{" + string.Concat(Enumerable.Range(0, count).Select(i => "public " + (i == 0 ? "required " : "") + "int P" + i + "{get;init;}=99;")) + "}";
                if (count == 33) { Reject(body, mode); continue; }
                var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty(); ExecuteScalar(output, 32, "<Model><P0>0</P0><P31>6</P31></Model>", "P31", 6);
            }
            foreach (bool obsolete in new[] { false, true })
            {
                string body = "public class Model{" + (obsolete ? "[Obsolete(\"Constructors of types with required members are not supported in this version of your compiler.\",true)]public Model(){}" : "") + "public required int Value{get;init;}}";
                EmittedImage image = Emit(Input([body]));
                var (_, run) = Generate(Input([Registration(mode), Healthy], References.Append(image.ToReference())));
                run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
            }
        }
    }

    [Test]
    public void Required_zero_A3_actual_options_occurrence_nil_Text_NRT_and_whole_required_writes()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string mapping in new[] { "", "[XmlText]", "[XmlAttribute(\"Value\")]" })
        {
            string body = "public class Model{" + mapping + "public required string? Value{get;init;}=\"seed\";}";
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => {
                var actual = new XmlSerializerOptions { RespectRequiredConstructorParameters = true, IgnoreNullValues = true };
                var supplied = (XmlSerializerContext)Activator.CreateInstance(context.GetType(), [actual])!;
                if (!string.Equals(mapping, "[XmlText]", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Model/>", actual, info));
                else type.GetProperty("Value")!.GetValue(S.Deserialize("<Model/>", actual, info)).ShouldBe("");
                if (mapping.Length != 0)
                {
                    object nullValue = info.CreateObjectWithArgs!([null]);
                    ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(nullValue, actual, info));
                    string wire = string.Equals(mapping, "[XmlAttribute(\"Value\")]", StringComparison.Ordinal) ? "<Model Value=\"A&amp;B\" />" : "<Model>A&amp;B</Model>";
                    object present = S.Deserialize(wire, actual, info)!;
                    type.GetProperty("Value")!.GetValue(present).ShouldBe("A&B");
                    S.Serialize(present, actual, info).ShouldBe(wire);
                    if (string.Equals(mapping, "[XmlText]", StringComparison.Ordinal))
                    {
                        object empty = S.Deserialize("<Model/>", actual, info)!;
                        type.GetProperty("Value")!.GetValue(empty).ShouldBe("");
                        S.Serialize(empty, actual, info).ShouldBe("<Model></Model>");
                    }
                    return;
                }
                object value = S.Deserialize("<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", actual, info)!;
                type.GetProperty("Value")!.GetValue(value).ShouldBeNull(); S.Serialize(value, actual, info).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
                context.GetTypeInfo(type).ShouldBeSameAs(info);
                supplied.Options.ShouldBeSameAs(actual); supplied.GetTypeInfo(type).ShouldBeSameAs(info);
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string condition in new[] { "WhenWriting", "WhenWritingNull", "WhenWritingDefault" })
        {
            var (output, run) = Generate(Input(["public class Model{[XmlIgnore(Condition=XmlIgnoreCondition." + condition + ")]public required string? Value{get;init;}}", Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => {
                object value = S.Deserialize("<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>", type, context)!;
                S.Serialize(value, context.Options, info).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (nn, nnRun) = Generate(Input(["public class Model{public required string Value{get;init;}=\"seed\";}", Registration(mode)])); nnRun.Diagnostics.ShouldBeEmpty();
            RequiredZero(nn, (type, context, info) => {
                const string nil = "<Model><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";
                type.GetProperty("Value")!.GetValue(S.Deserialize(nil, new XmlSerializerOptions(), info)).ShouldBeNull();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(nil, new XmlSerializerOptions { RespectNullableAnnotations = true }, info));
            });
            var (scalar, scalarRun) = Generate(Input(["public class Model{public required int Value{get;init;}}", Registration(mode)])); scalarRun.Diagnostics.ShouldBeEmpty();
            RequiredZero(scalar, (type, context, info) => {
                var actual = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
                actual.Converters.Add(new Offset());
                var supplied = (XmlSerializerContext)Activator.CreateInstance(context.GetType(), [actual])!;
                supplied.Options.ShouldBeSameAs(actual); supplied.GetTypeInfo(type).ShouldBeSameAs(info);
                const string wire = "<Model><value>107</value></Model>";
                object value = S.Deserialize(wire, type, supplied)!;
                type.GetProperty("Value")!.GetValue(value).ShouldBe(7);
                S.Serialize(value, supplied.Options, info).ShouldBe("<Model><Value>107</Value></Model>");
                object explicitValue = S.Deserialize(wire, actual, info)!;
                type.GetProperty("Value")!.GetValue(explicitValue).ShouldBe(7);
                S.Serialize(explicitValue, actual, info).ShouldBe("<Model><Value>107</Value></Model>");
                type.GetProperty("Value")!.GetValue(S.Deserialize("<Model><Value>107</Value></Model>", context.Options, info)).ShouldBe(107);
                S.Serialize(value, context.Options, info).ShouldBe("<Model><Value>7</Value></Model>");
            });
        }
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (opaque, opaqueRun) = Generate(Input([
                "public class Model{public required string? Value{get;init;}}public class Opaque:XmlConverter<Model>{public static readonly Model Value=new(){Value=\"opaque\"};public override Model Read(CoreXmlReader r,XmlSerializerOptions o){r.Skip();return Value;}public override void Write(CoreXmlWriter w,Model v,XmlSerializerOptions o)=>throw new NotSupportedException();}public static class Consumer{public static bool Run(XmlSerializerContext c){var o=new XmlSerializerOptions{TypeInfoResolver=c};o.Converters.Add(new Opaque());return ReferenceEquals(Opaque.Value,XmlSerializer.Deserialize<Model>(\"<Model><opaque/></Model>\",o));}}", Registration(mode)]));
            opaqueRun.Diagnostics.ShouldBeEmpty(); RequiredZero(opaque, (type, context, info) => type.Assembly.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, [context]).ShouldBe(true));
        }
        var suppressed = new XmlPropertyInfo("Value", typeof(string), _ => "x", null, XmlMemberKind.Element, "", true, 0, (_, _) => false);
        var manual = new XmlTypeInfo<object>("manual", () => new(), [suppressed]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new object(), new XmlSerializerOptions(), manual));
    }

    [Test]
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
            var (output, run) = Generate(Input(["global using System.Threading.Tasks;", body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => type.Assembly.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, [context]).ShouldBe("ok"));
        }
    }

    [Test]
    public void Required_zero_SET_117_exact_published_migration_executes_both_modes()
    {
        const string body = "public class Model{public required int Value{get;set;}public int Extra{get;init;}}";
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => {
                info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull();
                info.RequiredConstructorParameters.ShouldBeEmpty();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                var value = S.Deserialize("<Model><Value>6</Value></Model>", type, context)!;
                type.GetProperty("Value")!.GetValue(value).ShouldBe(6);
                var required = info.Properties.Single(p => string.Equals(p.Name, "Value", StringComparison.Ordinal));
                var extra = info.Properties.Single(p => string.Equals(p.Name, "Extra", StringComparison.Ordinal));
                required.IsRequired.ShouldBeTrue(); required.Set.ShouldNotBeNull();
                required.Get(value).ShouldBe(6); extra.Get(value).ShouldBe(0);
                NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "Extra", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                info.ConstructorParameters[0].ShouldBeSameAs(extra); info.ConstructorParameters[1].ShouldBeSameAs(required);
                var zero = S.Deserialize("<Model><Value>0</Value><Extra>7</Extra></Model>", type, context)!;
                required.Get(zero).ShouldBe(0); extra.Get(zero).ShouldBe(7);
            });
        }
    }

    [Test]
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
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => {
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Model/>", type, context));
                type.GetField("Constructors")!.GetValue(null).ShouldBe(0);
                ((IEnumerable<string>)type.GetField("Trace")!.GetValue(null)!).ShouldBeEmpty();
                var value = S.Deserialize("<Model><Value>6</Value></Model>", type, context)!;
                type.GetProperty("Value")!.GetValue(value).ShouldBe(6);
                type.GetField("Constructors")!.GetValue(null).ShouldBe(1);
                NUnit.Framework.Assert.That((IEnumerable<string>)type.GetField("Trace")!.GetValue(null)!, Is.EqualTo(new[] { "ctor", "init", "set", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "Extra", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                info.ConstructorParameters[0].ShouldBeSameAs(info.Properties.Single(p => string.Equals(p.Name, "Extra", StringComparison.Ordinal)));
                info.ConstructorParameters[1].ShouldBeSameAs(info.Properties.Single(p => string.Equals(p.Name, "Value", StringComparison.Ordinal)));
            });
        }
    }

    [Test]
    public void Annotated_fields_122_aliases_nullable_identity_and_property_order_source_and_PE()
    {
        const string body = "public class Model{[XmlPropertyOrder(-1)][XmlElement(\"first\")]public int Property{get;set;}[XmlElement(\"wire\",Namespace=\"urn:f\")]public string? Field;public int Unannotated;}";
        EmittedImage image = Emit(Input([body]));
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (bool imported in new[] { false, true })
        {
            var (output, run) = Generate(imported ? Input([Registration(mode)], References.Append(image.ToReference())) : Input([body, Registration(mode)]));
            run.Diagnostics.ShouldBeEmpty();
            EmittedImage path = Emit(output); var load = new AssemblyLoadContext("fields-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, image) : null; var assembly = Load(load, path);
                var type = (component ?? assembly).GetType("Model", true)!;
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                var info = context.GetTypeInfo(type)!;
                NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "first", "wire" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                var field = info.Properties.Single(p => string.Equals(p.Name, "wire", StringComparison.Ordinal)); field.IsGetNullable.ShouldBeTrue(); field.IsSetNullable.ShouldBeTrue();
                object value = S.Deserialize("<Model><wire xmlns='urn:f'>A&amp;B</wire><first>4</first></Model>", type, context)!;
                type.GetField("Field")!.GetValue(value).ShouldBe("A&B"); type.GetProperty("Property")!.GetValue(value).ShouldBe(4);
                field.NamespaceUri.ShouldBe("urn:f"); field.Set!(value, null); field.Get(value).ShouldBeNull();
                field.Set(value, "A&B");
                S.Serialize(value, context.Options, info).ShouldBe("<Model><first>4</first><wire xmlns=\"urn:f\">A&amp;B</wire></Model>");
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Annotated_fields_122_invalid_source_and_PE_preserve_healthy_context()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (string member in new[] { "public readonly int Field;", "public static int Field;", "public volatile int Field;", "public List<int> Field=new();" })
        {
            string body = "public class Model{[XmlElement(\"wire\")]" + member + "}";
            Reject(body, mode);
            EmittedImage image = Emit(Input([body]));
            var (_, run) = Generate(Input([Registration(mode), Healthy], References.Append(image.ToReference())));
            run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void Structural_struct_123_retained_box_and_semantic_ref_receiver_both_modes()
    {
        const string body = "public struct Model{[XmlElement(\"wire\")]public int Value{get;set;}public string? Text{get;set;}}";
        EmittedImage modelImage = Emit(Input([body]));
        foreach (string mode in new[] { "Default", "Metadata" })
        foreach (bool imported in new[] { false, true })
        {
            string registration = Registration(mode).Replace("typeof(Model))", "typeof(Model),StructuralStruct=true)", StringComparison.Ordinal);
            var (output, run) = Generate(imported ? Input([registration], References.Append(modelImage.ToReference())) : Input([body, registration])); run.Diagnostics.ShouldBeEmpty();
            var model = output.GetTypeByMetadataName("Model")!;
            foreach (var source in run.Results.ShouldHaveSingleItem().GeneratedSources)
            {
                var semantic = output.GetSemanticModel(source.SyntaxTree);
                var calls = source.SyntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(n => n.Expression.ToString().Contains("Unsafe.Unbox", StringComparison.Ordinal)).ToArray();
                calls.ShouldNotBeEmpty();
                foreach (var call in calls)
                {
                    var symbol = semantic.GetSymbolInfo(call).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                    symbol.ContainingType.ToDisplayString().ShouldBe("System.Runtime.CompilerServices.Unsafe");
                    SymbolEqualityComparer.Default.Equals(output.Assembly, symbol.ContainingAssembly).ShouldBeFalse();
                    symbol.ReturnsByRef.ShouldBeTrue(); symbol.ReturnsByRefReadonly.ShouldBeFalse();
                    SymbolEqualityComparer.Default.Equals(model, symbol.ReturnType).ShouldBeTrue();
                    symbol.Parameters.ShouldHaveSingleItem().Type.SpecialType.ShouldBe(SpecialType.System_Object);
                }
                var core = output.GetAssemblyOrModuleSymbol(References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))).ShouldBeAssignableTo<IAssemblySymbol>()!;
                var metadataType = core.GetTypeByMetadataName("CoreXml.Serialization.Metadata.XmlPropertyInfo")!;
                var expected = metadataType.InstanceConstructors.Where(c => c.Parameters.Length == 11).ShouldHaveSingleItem();
                var creations = source.SyntaxTree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                    .Where(n => string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray();
                creations.Length.ShouldBe(2);
                foreach (var creation in creations)
                    SymbolEqualityComparer.Default.Equals(expected, semantic.GetSymbolInfo(creation).Symbol).ShouldBeTrue();
                var defaults = source.SyntaxTree.GetRoot().DescendantNodes().OfType<DefaultExpressionSyntax>();
                defaults.Any(n => SymbolEqualityComparer.Default.Equals(model, semantic.GetTypeInfo(n).Type)).ShouldBeTrue();
            }
            EmittedImage image = Emit(output); var load = new AssemblyLoadContext("struct-" + Guid.NewGuid(), true);
            try
            {
                var component = imported ? Load(load, modelImage) : null; var assembly = Load(load, image);
                var type = (component ?? assembly).GetType("Model", true)!;
                var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                var info = context.GetTypeInfo(type)!;
                info.CreateObject.ShouldNotBeNull(); object box = info.CreateObject!(); object retained = box;
                var property = info.Properties.Single(p => string.Equals(p.Name, "wire", StringComparison.Ordinal)); property.Set!(box, 42);
                box.ShouldBeSameAs(retained); property.Get(retained).ShouldBe(42); type.GetProperty("Value")!.GetValue(retained).ShouldBe(42);
                foreach (var (accessor, name) in new[] { (property.Get.Method, "get_Value"), (property.Set!.Method, "set_Value") })
                {
                    var edges = Edges(accessor).ToArray();
                    var unbox = edges.Where(e => string.Equals(e.Target.Name, "Unbox", StringComparison.Ordinal)).ShouldHaveSingleItem().Target.ShouldBeAssignableTo<MethodInfo>()!;
                    unbox.DeclaringType.ShouldBe(typeof(System.Runtime.CompilerServices.Unsafe));
                    unbox.GetGenericArguments().ShouldHaveSingleItem().ShouldBe(type); unbox.ReturnType.ShouldBe(type.MakeByRefType());
                    edges.Any(e => e.Target.Equals(type.GetMethod(name))).ShouldBeTrue();
                }
                var value = S.Deserialize("<Model><wire>6</wire><Text>A&amp;B</Text></Model>", type, context)!;
                property.Get(value).ShouldBe(6); type.GetProperty("Text")!.GetValue(value).ShouldBe("A&B");
                S.Serialize(value, context.Options, info).ShouldBe("<Model><wire>6</wire><Text>A&amp;B</Text></Model>");
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Structural_struct_123_unopted_invalid_nested_and_PE_negatives_keep_siblings()
    {
        foreach (string mode in new[] { "Default", "Metadata" })
        {
            // First-class property-bearing structs no longer require StructuralStruct=true.
            {
                var (structOut, structRun) = Generate(Input(["public struct Model{public int Value{get;set;}}", Registration(mode)]));
                structRun.Diagnostics.ShouldBeEmpty();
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
                    run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
                    string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                    source.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); source.ShouldNotContain("partial class C :",Shouldly.Case.Sensitive);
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
                run.Diagnostics.ShouldBeEmpty();
                string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                source.ShouldNotContain("XmlTypeInfo<global::OpaqueChild>",Shouldly.Case.Sensitive);
                source.ShouldNotContain("Unsafe.Unbox",Shouldly.Case.Sensitive);
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("opaque-child-" + Guid.NewGuid(), true);
                try
                {
                    var component = imported ? Load(load, opaqueImage) : null; var assembly = Load(load, image);
                    var model = (component ?? assembly).GetType("Model", true)!; var child = (component ?? assembly).GetType("OpaqueChild", true)!;
                    var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                    var property = context.GetTypeInfo(model)!.Properties.ShouldHaveSingleItem();
                    property.PropertyType.ShouldBe(child); context.GetTypeInfo(child).ShouldBeNull();
                }
                finally { load.Unload(); }
            }
            // Property-bearing nested structs now receive first-class XmlTypeInfo metadata and fast-path support.
            const string firstClassNested = "public struct Child{public int Value{get;set;}}public class Model{public Child Child{get;set;}}";
            EmittedImage firstClassImage = Emit(Input([firstClassNested]));
            foreach (bool imported in new[] { false, true })
            {
                var (output, run) = Generate(imported ? Input([Registration(mode)], References.Append(firstClassImage.ToReference())) : Input([firstClassNested, Registration(mode)]));
                run.Diagnostics.ShouldBeEmpty();
                string source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
                source.ShouldContain("XmlTypeInfo<global::Child>",Shouldly.Case.Sensitive);
                EmittedImage image = Emit(output); var load = new AssemblyLoadContext("struct-child-" + Guid.NewGuid(), true);
                try
                {
                    var component = imported ? Load(load, firstClassImage) : null; var assembly = Load(load, image);
                    var model = (component ?? assembly).GetType("Model", true)!; var child = (component ?? assembly).GetType("Child", true)!;
                    var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!;
                    var property = context.GetTypeInfo(model)!.Properties.ShouldHaveSingleItem();
                    property.PropertyType.ShouldBe(child); context.GetTypeInfo(child).ShouldNotBeNull();
                }
                finally { load.Unload(); }
            }
        }
    }

    [Test]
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
            var (output, run) = Generate(Input([body, Registration(mode)])); run.Diagnostics.ShouldBeEmpty();
            RequiredZero(output, (type, context, info) => {
                info.Properties.ShouldHaveSingleItem().ObjectCreationHandling.ShouldBe(XmlObjectCreationHandling.Populate);
                object value = S.Deserialize("<Model><Items><Item>1</Item><Item>2</Item></Items></Model>", type, context)!;
                object items = type.GetProperty("Items")!.GetValue(value)!;
                items.ShouldBeSameAs(type.GetField("Original")!.GetValue(null));
                ((IEnumerable<int>)items).ShouldBe(new[] { 9, 1, 2 });
                type.GetField("Sets")!.GetValue(null).ShouldBe(0);
                S.Serialize(value, context.Options, info).ShouldBe("<Model><Items><Item>9</Item><Item>1</Item><Item>2</Item></Items></Model>");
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
            context.GetTypeInfo(model)!.ConstructorParameters.Count.ShouldBe(slots);
            var value = S.Deserialize(xml, model, context)!;
            model.GetProperty(property)!.GetValue(value).ShouldBe(expected);
            if (slots == 32) model.GetProperty("P0")!.GetValue(value).ShouldBe(0);
        }
        finally { load.Unload(); }
    }

    private static void Reject(string body, string mode, string type = "Model")
    {
        var (output, run) = Generate(Input([body, Registration(mode, type), Healthy]));
        run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002"));
        var source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); source.ShouldNotContain("partial class C :",Shouldly.Case.Sensitive);
        // Retain the failed whole project and partial bytes, rather than claiming it emitted.
        Emit(output, success: false);
        var sibling = output.RemoveSyntaxTrees(output.SyntaxTrees.Single(t => string.Equals(t.ToString(), Registration(mode, type), StringComparison.Ordinal)));
        Emit(sibling, expectedWarning: "CS0436"); // genuine source-name shadow controls may warn
    }

    private static void Bindings(Compilation output, GeneratorDriverRunResult run)
    {
        var root = output.GetTypeByMetadataName("Model")!;
        var core = output.GetAssemblyOrModuleSymbol(References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))).ShouldBeAssignableTo<IAssemblySymbol>()!;
        foreach (var generated in run.Results.ShouldHaveSingleItem().GeneratedSources)
        {
            var semantic = output.GetSemanticModel(generated.SyntaxTree); var syntax = generated.SyntaxTree.GetRoot();
            var creation = syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n => string.Equals(n.Type.ToString(), "global::Model", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var ctor = semantic.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            SymbolEqualityComparer.Default.Equals(root, ctor.ContainingType).ShouldBeTrue(); ctor.Parameters.ShouldBeEmpty(); ctor.DeclaredAccessibility.ShouldBe(Accessibility.Public);
            NUnit.Framework.Assert.That(creation.Initializer!.Expressions.Cast<AssignmentExpressionSyntax>().Select(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText), Is.EqualTo(new[] { "Alpha", "Zeta", "event" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            foreach (var assignment in creation.Initializer.Expressions.Cast<AssignmentExpressionSyntax>())
            {
                var member = semantic.GetSymbolInfo(assignment.Left).Symbol.ShouldBeAssignableTo<IPropertySymbol>()!;
                SymbolEqualityComparer.Default.Equals(root, member.ContainingType).ShouldBeTrue(); member.SetMethod!.IsInitOnly.ShouldBeTrue();
                member.GetMethod!.DeclaredAccessibility.ShouldBe(Accessibility.Public); member.SetMethod.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                var cast = assignment.Right.ShouldBeOfType<CastExpressionSyntax>();
                SymbolEqualityComparer.Default.Equals(member.Type, semantic.GetTypeInfo(cast.Type).Type).ShouldBeTrue();
            }
            var metadata = syntax.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(n => n.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var factory = semantic.GetSymbolInfo(metadata).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
            SymbolEqualityComparer.Default.Equals(core, factory.ContainingAssembly).ShouldBeTrue(); SymbolEqualityComparer.Default.Equals(root, factory.ContainingType.TypeArguments.ShouldHaveSingleItem()).ShouldBeTrue();
            factory.Parameters[9].Name.ShouldBe("createObjectWithArgs");
            generated.SourceText.ToString().ShouldContain("@event = (string?)__args[2]!",Shouldly.Case.Sensitive);
            generated.SourceText.ToString().ShouldNotContain("ReflectionXmlTypeInfoResolver",Shouldly.Case.Sensitive);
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
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); return (output, run);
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
            memResult.Success.ShouldBe(success);
            if (success) memResult.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)).ShouldBeFalse();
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
            result.Success.ShouldBe(success);
            if (success) result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && !string.Equals(d.Id, expectedWarning, StringComparison.Ordinal)).ShouldBeFalse();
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
