using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class GeneratorTests
{
    [Test]
    public void Inherited_property_access_uses_selected_declaring_type()
    {
        const string source = """
            #nullable enable
            using System;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            using S = CoreXml.XmlSerializer;
            [XmlRoot("wire")]
            public class Base { [XmlElement("value"), XmlPropertyOrder(-2)] public int Value {get;set;} = 11; }
            public class Same : Base { public new int Value = 901; }
            public class Different : Base { public new string Value = "shadow"; }
            public class StaticHide : Base { public new static int Value = 903; }
            public class MethodHide : Base { public int Calls; public new int Value(){Calls++;return 904;} }
            public class EventHide : Base {
                public int Adds, Removes;
                public new event Action? Value { add {Adds++;} remove {Removes++;} }
            }
            public class NestedHide : Base { public new class Value {} }
            public class Plain : Base {}
            [XmlRoot("wire")]
            public class GenericBase<T> { [XmlElement("value"), XmlPropertyOrder(-2)] public T Value {get;set;} = default!; }
            public class GenericDerived : GenericBase<int> { public new int Value = 905; }
            public class RealProperty : Base {
                [XmlElement("value"), XmlPropertyOrder(-2)] public new int Value {get;set;} = 906;
            }
            public class IgnoredProperty : Base {
                [XmlIgnore] public new int Value {get=>throw new Exception("ignored getter");set=>throw new Exception("ignored setter");}
            }
            [XmlRoot("wire")]
            public class GetterBase { [XmlElement("value"), XmlPropertyOrder(-2)] public int Value => 51; }
            public class GetterOnly : GetterBase { public new int Value = 907; }
            [XmlRoot("wire")]
            public class VirtualBase { [XmlElement("value"), XmlPropertyOrder(-2)] public virtual int Value {get;set;} }
            public class VirtualCarrier : VirtualBase {}
            public class RuntimeOverride : VirtualCarrier {
                public int Gets, Sets;
                public override int Value {get{Gets++;return base.Value;}set{Sets++;base.Value=value;}}
            }
            [XmlSerializable(typeof(Same)), XmlSerializable(typeof(Different)), XmlSerializable(typeof(StaticHide))]
            [XmlSerializable(typeof(MethodHide)), XmlSerializable(typeof(EventHide)), XmlSerializable(typeof(NestedHide))]
            [XmlSerializable(typeof(Plain)), XmlSerializable(typeof(GenericDerived)), XmlSerializable(typeof(RealProperty))]
            [XmlSerializable(typeof(IgnoredProperty)), XmlSerializable(typeof(GetterOnly)), XmlSerializable(typeof(VirtualCarrier))]
            public partial class Context : XmlSerializerContext {}
            public static class Consumer {
                static string Wire(int n)=>"<wire><value>"+n+"</value></wire>";
                static void Check<T>(XmlTypeInfo<T> g, Action<T,int> set, Func<T,int> get, Func<T,string> shadow) where T:class {
                    var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(T))!;
                    if(g.Type!=typeof(T)||g.CreateObject!().GetType()!=typeof(T)||g.Properties.Count!=1||r.Properties.Count!=1||
                       g.RootName.Name!="wire"||!g.RootName.Equals(r.RootName))throw new Exception("model/factory/property count");
                    var p=g.Properties[0];var q=r.Properties[0];
                    if(p.Name!="value"||p.PropertyType!=typeof(int)||p.Order!=-2||p.Kind!=XmlMemberKind.Element||p.NamespaceUri!=""||
                       p.IsRequired||p.Set==null||q.Name!=p.Name||q.PropertyType!=p.PropertyType||q.Order!=p.Order||
                       q.Kind!=p.Kind||q.NamespaceUri!=p.NamespaceUri||q.IsRequired!=p.IsRequired||q.Set==null)throw new Exception("metadata");
                    var v=(T)g.CreateObject!();string originalShadow=shadow(v);set(v,17);
                    if((int)p.Get(v)! !=17||(int)q.Get(v)! !=17)throw new Exception("selected getter");
                    p.Set!(v,23);if(get(v)!=23||shadow(v)!=originalShadow)throw new Exception("selected setter/shadow");
                    q.Set!(v,29);if(get(v)!=29||(int)p.Get(v)! !=29||shadow(v)!=originalShadow)throw new Exception("reflected setter/shadow");
                    var options=new XmlSerializerOptions{TypeInfoResolver=Context.Default,WriteIndented=false};
                    if(S.Serialize(v,options,g)!=Wire(29)||S.Serialize(v,options,r)!=Wire(29))throw new Exception("wire equivalence");
                    var a=S.Deserialize<T>(Wire(31),options,g)!;var b=(T)S.Deserialize(Wire(31),options,r)!;
                    if(a.GetType()!=typeof(T)||b.GetType()!=typeof(T)||get(a)!=31||get(b)!=31||
                       shadow(a)!=originalShadow||shadow(b)!=originalShadow||S.Serialize(a,options,g)!=Wire(31))throw new Exception("read/rewrite/storage");
                }
                public static string Run(){
                    var c=Context.Default;
                    Check(c.Same,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Value.ToString());
                    Check(c.Different,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Value);
                    Check(c.StaticHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>StaticHide.Value.ToString());
                    Check(c.MethodHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Calls.ToString());
                    Check(c.EventHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>v.Adds+":"+v.Removes);
                    Check(c.NestedHide,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>typeof(NestedHide.Value).Name);
                    Check(c.Plain,(v,n)=>((Base)v).Value=n,v=>((Base)v).Value,v=>"plain");
                    Check(c.GenericDerived,(v,n)=>((GenericBase<int>)v).Value=n,v=>((GenericBase<int>)v).Value,v=>v.Value.ToString());
                    Check(c.RealProperty,(v,n)=>v.Value=n,v=>v.Value,v=>((Base)v).Value.ToString());
                    var ignored=c.IgnoredProperty;var reflectedIgnore=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(IgnoredProperty))!;
                    if(ignored.Properties.Count!=0||reflectedIgnore.Properties.Count!=0)throw new Exception("ignored hiding selection");
                    var options=new XmlSerializerOptions{TypeInfoResolver=c};
                    if(System.Xml.Linq.XElement.Parse(S.Serialize(new IgnoredProperty(),options,ignored)).HasElements||
                       ((Base)S.Deserialize<IgnoredProperty>("<wire/>",options,ignored)!).Value!=11)throw new Exception("ignored delegates reached");
                    var getter=c.GetterOnly.Properties[0];var reflectedGetter=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(GetterOnly))!.Properties[0];
                    var readOnly=new GetterOnly();
                    if(getter.Set!=null||reflectedGetter.Set!=null||(int)getter.Get(readOnly)! !=51||(int)reflectedGetter.Get(readOnly)! !=51||
                       readOnly.Value!=907||S.Serialize(readOnly,options,c.GetterOnly)!=Wire(51))throw new Exception("getter-only hiding");
                    var instance=new RuntimeOverride();var virtualProperty=c.VirtualCarrier.Properties[0];
                    virtualProperty.Set!(instance,41);
                    if((int)virtualProperty.Get(instance)! !=41||instance.Gets!=1||instance.Sets!=1)throw new Exception("ordinary virtual dispatch");
                    var reflectedVirtual=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(VirtualCarrier))!.Properties[0];
                    reflectedVirtual.Set!(instance,43);
                    if((int)reflectedVirtual.Get(instance)! !=43||instance.Gets!=2||instance.Sets!=2)throw new Exception("reflected virtual dispatch");
                    bool rejected=false;
                    try{S.Serialize<VirtualCarrier>(instance,options,c.VirtualCarrier);}
                    catch(NotSupportedException ex){rejected=ex.Message=="Polymorphism requires an explicit converter (not implicit type truncation).";}
                    if(!rejected||S.Serialize(new VirtualCarrier{Value=43},options,c.VirtualCarrier)!=Wire(43))throw new Exception("polymorphism boundary");
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(source);
        run.Diagnostics.ShouldBeEmpty();
        var result = run.Results.ShouldHaveSingleItem();
        result.Exception.ShouldBeNull();
        result.Diagnostics.ShouldBeEmpty();
        var generated = result.GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
        generated.ShouldContain("((global::Base)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldContain("((global::GenericBase<int>)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldContain("((global::RealProperty)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldContain("((global::GetterBase)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldContain("((global::VirtualBase)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldContain("XmlTypeInfo<global::Different>",Shouldly.Case.Sensitive);
        generated.ShouldContain("new global::Different()",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("((global::Different)o).Value",Shouldly.Case.Sensitive);
        generated.ShouldNotContain("((global::IgnoredProperty)o).Value",Shouldly.Case.Sensitive);
        EmitHintConsumer(output).ShouldBe("ok");
    }

    [Test]
    public void Generated_contract_compiles_and_uses_direct_access()
    {
        var (output, run) = Generate("""
            [XmlRoot("model", Namespace = "urn:model")]
            public class Model
            {
                [XmlAttribute("id")] public int Id { get; set; }
                public string? @event { get; set; }
                public int? Optional { get; set; }
                public byte[] Bytes { get; set; } = [];
                public List<Child> Children { get; set; } = [];
                public Dictionary<string, Child> Map { get; set; } = [];
                public IDictionary<string, string?> NullableValues { get; set; } = new Dictionary<string,string?>();
                public List<List<int>> Matrix { get; set; } = [];
                [XmlIgnore] public object Secret { get; set; } = new();
            }
            public class Child { public string Name { get; set; } = ""; public Child? Next { get; set; } }
            """);
        run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
        var source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.ShouldContain("global::Model)o).@event",Shouldly.Case.Sensitive);
        source.ShouldContain("new global::Child()",Shouldly.Case.Sensitive);
        source.ShouldContain("global::System.Lazy",Shouldly.Case.Sensitive);
        source.ShouldNotContain("ReflectionXmlTypeInfoResolver",Shouldly.Case.Sensitive);
        source.ShouldNotContain("Secret",Shouldly.Case.Sensitive);
    }
    [TestCase(LanguageVersion.CSharp9,"global")]
    [TestCase(LanguageVersion.CSharp9,"block")]
    [TestCase(LanguageVersion.CSharp10,"global")]
    [TestCase(LanguageVersion.CSharp10,"block")]
    [TestCase(LanguageVersion.CSharp10,"file")]
    [TestCase(LanguageVersion.CSharp14,"global")]
    [TestCase(LanguageVersion.CSharp14,"block")]
    [TestCase(LanguageVersion.CSharp14,"file")]
    public void Generated_namespaces_compile_for_explicit_consumer_language(LanguageVersion language, string scope)
    {
        const string code = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.Linq;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using CoreXml;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;
            __OPEN__
            [XmlRoot("wire")]
            public class Model
            {
                public int Value { get; set; }
                public IList<Leaf> Items { get; set; } = new List<Leaf>();
                public IDictionary<string, Leaf> Map { get; set; } = new Dictionary<string, Leaf>();
                public Leaf[] Array { get; set; } = System.Array.Empty<Leaf>();
            }
            public class Leaf { public int Value { get; set; } }
            [XmlSourceGenerationOptions(WriteIndented = true)]
            [XmlSerializable(typeof(Model), TypeInfoPropertyName = "Entry")]
            public partial class Context : XmlSerializerContext { }
            __CLOSE__
            public static class Consumer
            {
                public static string Run()
                {
                    var context = new __PREFIX__Context();
                    var info = context.Entry;
                    if (info.Type != typeof(__PREFIX__Model) || !ReferenceEquals(info, context.GetTypeInfo(typeof(__PREFIX__Model))) ||
                        context.Leaf.Type != typeof(__PREFIX__Leaf) || !context.Options.WriteIndented ||
                        !__PREFIX__Context.Default.Options.WriteIndented)
                        throw new Exception("metadata/defaults");
                    var model = new __PREFIX__Model { Value = 7,
                        Items = new List<__PREFIX__Leaf> { new __PREFIX__Leaf { Value = 8 } },
                        Map = new Dictionary<string, __PREFIX__Leaf> { ["key"] = new __PREFIX__Leaf { Value = 9 } },
                        Array = new __PREFIX__Leaf[] { new __PREFIX__Leaf { Value = 10 } } };
                    const string expected = "<wire><Value>7</Value><Items><Item><Value>8</Value></Item></Items><Map><Entry key=\"key\"><Value><Value>9</Value></Value></Entry></Map><Array><Item><Value>10</Value></Item></Array></wire>";
                    var options = new XmlSerializerOptions { TypeInfoResolver = context, WriteIndented = false };
                    var wire = XmlSerializer.Serialize(model, options, info);
                    var read = XmlSerializer.Deserialize(wire, options, info)!;
                    if (wire != expected || read.Value != 7 || read.Items.Single().Value != 8 || read.Map["key"].Value != 9 ||
                        read.Array.Single().Value != 10 || !options.IsReadOnly || !context.Options.WriteIndented ||
                        XmlSerializer.Serialize(read, options, info) != expected || !XmlSerializer.Serialize(model, context).Contains("\n"))
                        throw new Exception("wire/read/options");
                    var field = typeof(__PREFIX__Context).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                        .Single(f => f.FieldType == typeof(Lazy<XmlTypeInfo<__PREFIX__Model>>));
                    var dependencies = field.GetCustomAttributesData().Where(a => a.AttributeType == typeof(DynamicDependencyAttribute)).ToArray();
                    var constructors = dependencies.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                    var roots = dependencies.Where(a => a.ConstructorArguments.Count == 1).ToArray();
                    if (dependencies.Length != 3 || constructors.Length != 2 || roots.Length != 1 ||
                        constructors.Any(a => (int)a.ConstructorArguments[0].Value! != (int)DynamicallyAccessedMemberTypes.PublicParameterlessConstructor) ||
                        !constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToHashSet().SetEquals(
                            new[] { typeof(List<__PREFIX__Leaf>), typeof(Dictionary<string, __PREFIX__Leaf>) }) ||
                        (string?)roots[0].ConstructorArguments[0].Value != field.Name + "Collections")
                        throw new Exception("exact constructor roots");
                    return wire;
                }
            }
            public static class Program
            {
                public static void Main()
                {
                    if (Environment.Version != new Version(10, 0, 16) || !RuntimeFeature.IsDynamicCodeSupported) throw new Exception("runtime");
                    Console.WriteLine(Consumer.Run());
                    Console.WriteLine("PASS namespace");
                }
            }
            """;
        bool global = string.Equals(scope, "global", StringComparison.Ordinal);
        string source = code.Replace("__OPEN__", global ? "" : string.Equals(scope, "file", StringComparison.Ordinal) ? "namespace Compatibility.@event;" : "namespace Compatibility.@event {")
            .Replace("__CLOSE__", string.Equals(scope, "block", StringComparison.Ordinal) ? "}" : "")
            .Replace("__PREFIX__", global ? "global::" : "global::Compatibility.@event.");
        var (output, run) = GenerateSources(language, source);
        run.Diagnostics.ShouldBeEmpty(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
        var generated = result.GeneratedSources.ShouldHaveSingleItem();
        var syntax = generated.SyntaxTree.GetRoot();
        syntax.DescendantNodes().Any(n => n is Microsoft.CodeAnalysis.CSharp.Syntax.FileScopedNamespaceDeclarationSyntax).ShouldBeFalse();
        var namespaces = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.NamespaceDeclarationSyntax>().ToArray();
        namespaces.Length.ShouldBe(global ? 0 : 1);
        if (!global) namespaces.ShouldHaveSingleItem().Name.ToString().ShouldBe("Compatibility.@event");
        var symbol = output.GetTypeByMetadataName(global ? "Context" : "Compatibility.event.Context")!;
        symbol.ContainingNamespace.IsGlobalNamespace.ShouldBe(global);
        string hint = string.Concat(symbol.ToDisplayString().Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture))) + ".XmlSerializer.g.cs";
        generated.HintName.ShouldBe(hint);
        ((CSharpParseOptions)generated.SyntaxTree.Options).LanguageVersion.ShouldBe(language);
        const string wire = "<wire><Value>7</Value><Items><Item><Value>8</Value></Item></Items><Map><Entry key=\"key\"><Value><Value>9</Value></Value></Entry></Map><Array><Item><Value>10</Value></Item></Array></wire>";
        EmitHintConsumer(output, consumerType: string.Equals(scope, "file", StringComparison.Ordinal) ? "Compatibility.event.Consumer" : "Consumer").ShouldBe(wire);
    }

    [Test]
    public void Unsupported_generic_model_discovery_does_not_expand_type_arguments()
    {
        const string growing = """
            public class Growing<T> {
                public Growing<List<T>> Next { get; set; } = null!;
                public Unreachable Hidden { get; set; } = null!;
            }
            public class Unreachable { private Unreachable() {} }
            """;
        const string reason = "only public, nonnested, nongeneric concrete classes are supported";
        static void Reject(string model, string registration, string? shape = null, string identifier = "Growing")
        {
            var (output, run) = Generate(model, registration);
            var result = run.Results.ShouldHaveSingleItem();
            result.Exception.ShouldBeNull(); result.GeneratedSources.ShouldBeEmpty();
            ITypeSymbol rejected = shape is null
                ? (INamedTypeSymbol)output.GetTypeByMetadataName("Context")!.GetAttributes().Single().ConstructorArguments[0].Value!
                : output.GetTypeByMetadataName("Model")!.GetMembers("Value").OfType<IPropertySymbol>().Single().Type;
            while (true)
            {
                if (rejected is IArrayTypeSymbol array) { rejected = array.ElementType; continue; }
                if (rejected is INamedTypeSymbol named && !string.Equals(named.Name, "Growing", StringComparison.Ordinal) && !string.Equals(named.Name, "Nested", StringComparison.Ordinal))
                { rejected = named.TypeArguments.Last(); continue; }
                break;
            }
            ((INamedTypeSymbol)rejected).IsGenericType.ShouldBeTrue();
            string message = "Type '" + rejected.ToDisplayString() + "' is unsupported: " + reason;
            string[] expected = shape is null ? [message] : [message, "Type 'Model' is unsupported: property 'Value': "];
            run.Diagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).OrderBy(m => m, StringComparer.Ordinal).ShouldBe(expected.OrderBy(m => m, StringComparer.Ordinal));
            run.Diagnostics.ShouldAllMatch(d =>
            {
                d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error);
                d.Descriptor.Category.ShouldBe("CoreXml"); d.Location.IsInSource.ShouldBeTrue();
                string text = d.Location.SourceTree!.GetText().ToString();
                string name = shape is not null && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Type 'Model'", StringComparison.Ordinal) ? "Model" : identifier;
                text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length).ShouldBe(name);
                d.Location.SourceSpan.Start.ShouldBe(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length);
            });
            output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeFalse();
            NUnit.Framework.Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
            NUnit.Framework.Assert.That(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        Reject(growing, "Growing<int>");
        Reject(growing, "Growing<>");
        foreach (string shape in new[] { "Growing<int>", "Growing<int>?", "Growing<int>[]", "List<Growing<int>>",
            "IDictionary<string, Growing<int>>", "IEnumerable<Growing<int>>", "List<Growing<int>[]>" })
            Reject(growing + "public class Model { public " + shape + " Value { get; set; } = null!; }", "Model", shape);
        Reject("public class Outer<T> { public class Nested { public Outer<List<T>>.Nested Next { get; set; } = null!; } }", "Outer<int>.Nested", identifier: "Nested");
        // Regular (non-growing) closed generic types are admitted and terminate cleanly during discovery.
        const string finite = "public class FiniteGeneric<T> { public T Value { get; set; } = default!; public FiniteGeneric<T>? Next { get; set; } }";
        var (finiteOut, finiteRun) = Generate(finite, "FiniteGeneric<int>");
        finiteRun.Diagnostics.ShouldBeEmpty();
        finiteRun.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        finiteRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldNotBeEmpty();
        using (var finitePe = new MemoryStream()) finiteOut.Emit(finitePe).Success.ShouldBeTrue();
        var (finitePropOut, finitePropRun) = Generate(finite + "public class Model { public FiniteGeneric<int> Value { get; set; } = null!; }", "Model");
        finitePropRun.Diagnostics.ShouldBeEmpty();
        finitePropRun.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        using (var finitePropPe = new MemoryStream()) finitePropOut.Emit(finitePropPe).Success.ShouldBeTrue();

        const string positive = """
            public class GenericBase<T> { public T Value { get; set; } = default!; }
            public class Derived : GenericBase<int> {}
            public class Node { public int Value { get; set; } public Node? Next { get; set; } }
            [XmlRoot("wire")]
            public class Model {
                public Derived First { get; set; } = new();
                public Derived Second { get; set; } = new();
                public List<Derived> Items { get; set; } = new();
                public Node? Head { get; set; }
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = Context.Default; var info = c.Model;
                    if(c.Derived.Type != typeof(Derived) || c.Node.Type != typeof(Node) ||
                       c.GetTypeInfo(typeof(GenericBase<int>)) != null || c.GetTypeInfo(typeof(List<Derived>)) != null ||
                       info.Properties.Count != 4 || c.Node.Properties.Count != 2 || c.Derived.Properties.Count != 1)
                        throw new Exception("ordinary graph discovery");
                    var node = new Node { Value = 5 }; node.Next = node;
                    var next = global::System.Linq.Enumerable.Single(c.Node.Properties, p => p.Name == "Next");
                    if(!ReferenceEquals(next.Get(node), node)) throw new Exception("recursive metadata");
                    next.Set!(node, null);
                    var model = new Model { First = new Derived { Value = 1 }, Second = new Derived { Value = 2 },
                        Items = new List<Derived> { new() { Value = 3 } }, Head = node };
                    var options = new global::CoreXml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><First><Value>1</Value></First><Second><Value>2</Value></Second><Items><Item><Value>3</Value></Item></Items><Head><Value>5</Value><Next xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Head></wire>";
                    var reflected = global::CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                    if(global::CoreXml.XmlSerializer.Serialize(model, options, info) != wire ||
                       global::CoreXml.XmlSerializer.Serialize(model, options, reflected) != wire)
                        throw new Exception("ordinary graph wire");
                    var copy = global::CoreXml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(copy.First.Value != 1 || copy.Second.Value != 2 || copy.Items.Count != 1 || copy.Items[0].Value != 3 ||
                       copy.Head!.Value != 5 || copy.Head.Next != null || global::CoreXml.XmlSerializer.Serialize(copy, options, info) != wire)
                        throw new Exception("ordinary graph read/rewrite");
                    return "ok";
                }
            }
            """;
        var (accepted, generated) = Generate(positive);
        generated.Diagnostics.ShouldBeEmpty(); generated.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        var source = generated.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();
        source.ShouldContain("new global::System.Collections.Generic.List<global::Derived>();",Shouldly.Case.Sensitive);
        source.ShouldNotContain("new global::System.Collections.Generic.List<global::Node>();",Shouldly.Case.Sensitive);
        var (output, run) = GenerateSources(accepted.SyntaxTrees.First().GetText().ToString() + consumer);
        run.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(output).ShouldBe("ok");
    }

    [Test]
    public void Collection_dependencies_do_not_bind_context_nameof_members()
    {
        const string models = """
            public enum Number { Seven = 7, Eight = 8, Nine = 9 }
            [XmlRoot("wire")] public class Model {
                public IList<Number> Items { get; set; } = null!;
                public IDictionary<string, Number> Map { get; set; } = null!;
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = __CONTEXT__.Default; var info = c.__INFO__;
                    __CHECK__
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 2 ||
                        !ReferenceEquals(info, c.GetTypeInfo(typeof(Model)))) throw new Exception("metadata/factory");
                    var field = typeof(__CONTEXT__).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                        .Single(f => f.FieldType == typeof(Lazy<global::CoreXml.Serialization.Metadata.XmlTypeInfo<Model>>));
                    var dependencies = field.GetCustomAttributesData().Where(a => a.AttributeType == typeof(System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute)).ToArray();
                    var helper = dependencies.Single(a => a.ConstructorArguments.Count == 1);
                    var constructors = dependencies.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                    if(dependencies.Length != 3 || (string?)helper.ConstructorArguments[0].Value != field.Name + "Collections" ||
                        constructors.Length != 2 || constructors.Any(a => (int)a.ConstructorArguments[0].Value! !=
                            (int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor) ||
                        !constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToHashSet().SetEquals(
                            new[] { typeof(List<Number>), typeof(Dictionary<string, Number>) })) throw new Exception("dependency identity");
                    var options = new global::CoreXml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><Items><Item>Seven</Item><Item>Eight</Item></Items><Map><Entry key=\"key\"><Value>Nine</Value></Entry></Map></wire>";
                    const string empty = "<wire><Items /><Map /></wire>";
                    var model = global::CoreXml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(model.Items.GetType() != typeof(List<Number>) || model.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        !model.Items.SequenceEqual(new[] { Number.Seven, Number.Eight }) || model.Map.Count != 1 || model.Map["key"] != Number.Nine ||
                        global::CoreXml.XmlSerializer.Serialize(model, options, info) != wire) throw new Exception("populated graph");
                    var cleared = global::CoreXml.XmlSerializer.Deserialize<Model>(empty, options, info)!;
                    if(cleared.Items.Count != 0 || cleared.Map.Count != 0 ||
                        global::CoreXml.XmlSerializer.Serialize(cleared, options, info) != empty) throw new Exception("empty graph");
                    __CHECK__
                    return "ok";
                }
            }
            """;
        var cases = new[] {
            (Context: "Context", Info: "Model", Members: "", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static string nameof(Action value) => throw new Exception(\"unexpected method\");", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static int nameof = 901;", Check: "if(Context.nameof != 901) throw new Exception(\"static field\");"),
            (Context: "Context", Info: "Model", Members: "public int nameof = 901;", Check: "if(c.nameof != 901) throw new Exception(\"instance field\");"),
            (Context: "Context", Info: "Model", Members: "public static int nameof { get => throw new Exception(\"unexpected getter\"); }", Check: ""),
            (Context: "Context", Info: "Model", Members: "public class nameof {}", Check: "if(typeof(Context.nameof).DeclaringType != typeof(Context)) throw new Exception(\"nested type\");"),
            (Context: "Context", Info: "nameof", Members: "", Check: ""),
            (Context: "nameof", Info: "Model", Members: "", Check: "")
        };
        foreach (var item in cases)
        {
            // CS8981 only concerns lowercase user type names, not generated dependency binding.
            string source = "#nullable enable\n#pragma warning disable CS8981\nusing System; using System.Linq; using System.Collections.Generic; using CoreXml.Serialization; " + models +
                "[XmlSerializable(typeof(Model), TypeInfoPropertyName=\"" + item.Info + "\")] public partial class " + item.Context + " : XmlSerializerContext { " + item.Members + " }" +
                consumer.Replace("__CONTEXT__", item.Context).Replace("__INFO__", item.Info).Replace("__CHECK__", item.Check);
            var (output, run) = GenerateSources(source);
            run.Diagnostics.ShouldBeEmpty(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            result.Diagnostics.ShouldBeEmpty();
            var tree = result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree;
            var syntax = tree.GetRoot(); var semantic = output.GetSemanticModel(tree);
            var field = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax>().Where(f => string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfo0", StringComparison.Ordinal)).ShouldHaveSingleItem();
            var root = field.AttributeLists.SelectMany(a => a.Attributes).Where(a => a.ArgumentList!.Arguments.Count == 1).ShouldHaveSingleItem();
            var literal = root.ArgumentList!.Arguments.Single().Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>();
            literal.IsKind(SyntaxKind.StringLiteralExpression).ShouldBeTrue();
            literal.Token.ValueText.ShouldBe("__xmlInfo0Collections");
            semantic.GetConstantValue(literal).Value.ShouldBe("__xmlInfo0Collections");
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Any(n => string.Equals(n.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            EmitHintConsumer(output).ShouldBe("ok");
        }
    }

    [Test]
    public void Collection_constructor_helpers_do_not_bind_context_underscore_members()
    {
        const string models = """
            public enum Number { Seven = 7, Eight = 8, Nine = 9 }
            [XmlRoot("wire")] public class Model {
                public IList<Number> Items { get; set; } = null!;
                public IDictionary<string, Number> Map { get; set; } = null!;
            }
            """;
        const string consumer = """
            public static class Consumer {
                public static string Run() {
                    var c = __CONTEXT__.Default; var info = c.__INFO__;
                    __CHECK__
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 2) throw new Exception("model/factory");
                    var options = new global::CoreXml.XmlSerializerOptions { TypeInfoResolver = c };
                    const string wire = "<wire><Items><Item>Seven</Item><Item>Eight</Item></Items><Map><Entry key=\"key\"><Value>Nine</Value></Entry></Map></wire>";
                    const string empty = "<wire><Items /><Map /></wire>";
                    var model = global::CoreXml.XmlSerializer.Deserialize<Model>(wire, options, info)!;
                    if(model.Items.GetType() != typeof(List<Number>) || model.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        !model.Items.SequenceEqual(new[] { Number.Seven, Number.Eight }) || model.Map.Count != 1 || model.Map["key"] != Number.Nine ||
                        global::CoreXml.XmlSerializer.Serialize(model, options, info) != wire) throw new Exception("populated graph");
                    var cleared = global::CoreXml.XmlSerializer.Deserialize<Model>(empty, options, info)!;
                    if(cleared.Items.GetType() != typeof(List<Number>) || cleared.Map.GetType() != typeof(Dictionary<string, Number>) ||
                        cleared.Items.Count != 0 || cleared.Map.Count != 0 || global::CoreXml.XmlSerializer.Serialize(cleared, options, info) != empty) throw new Exception("empty graph");
                    if(!ReferenceEquals(info, c.GetTypeInfo(typeof(Model)))) throw new Exception("metadata identity");
                    __CHECK__
                    return "ok";
                }
            }
            """;
        var cases = new[] {
            (Context: "Context", Info: "Model", Members: "public static int _ = 901;", Check: "if(Context._ != 901) throw new Exception(\"static field\");"),
            (Context: "Context", Info: "Model", Members: "public int _ = 901;", Check: "if(c._ != 901) throw new Exception(\"instance field\");"),
            (Context: "Context", Info: "Model", Members: "public static int _ { get => throw new Exception(\"unexpected getter\"); set => throw new Exception(\"unexpected setter\"); }", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static int _(int value) => value;", Check: "if(Context._(901) != 901) throw new Exception(\"method\");"),
            (Context: "Context", Info: "Model", Members: "public const int _ = 901;", Check: "if(Context._.ToString(global::System.Globalization.CultureInfo.InvariantCulture) != \"901\") throw new Exception(\"constant\");"),
            (Context: "Context", Info: "Model", Members: "public class _ {}", Check: "if(typeof(Context._).DeclaringType != typeof(Context)) throw new Exception(\"nested type\");"),
            (Context: "Context", Info: "_", Members: "", Check: ""),
            (Context: "_", Info: "Model", Members: "", Check: ""),
            (Context: "Context", Info: "Model", Members: "public static readonly object Token = new(); public static object _ = Token;", Check: "if(!ReferenceEquals(Context._, Context.Token)) throw new Exception(\"object sentinel\");")
        };
        foreach (var item in cases)
        {
            string source = "using System; using System.Linq; using System.Collections.Generic; using CoreXml.Serialization; " + models +
                "[XmlSerializable(typeof(Model), TypeInfoPropertyName=\"" + item.Info + "\")] public partial class " + item.Context + " : XmlSerializerContext { " + item.Members + " }" +
                consumer.Replace("__CONTEXT__", item.Context).Replace("__INFO__", item.Info).Replace("__CHECK__", item.Check);
            var (output, run) = GenerateSources(source);
            run.Diagnostics.ShouldBeEmpty(); var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
            var tree = result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree;
            var syntax = tree.GetRoot(); var model = output.GetSemanticModel(tree);
            var helper = syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Where(m => string.Equals(m.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldHaveSingleItem();
            helper.Modifiers.Select(m => m.Kind()).ShouldBe(new[] { SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword });
            helper.ReturnType.ToString().ShouldBe("void"); helper.ParameterList.Parameters.ShouldBeEmpty(); helper.ExpressionBody.ShouldBeNull();
            var types = helper.Body!.Statements.Select(s =>
            {
                var creation = s.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>().Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>();
                creation.ArgumentList!.Arguments.ShouldBeEmpty(); creation.Initializer.ShouldBeNull();
                var constructor = model.GetSymbolInfo(creation).Symbol.ShouldBeAssignableTo<IMethodSymbol>()!;
                constructor.MethodKind.ShouldBe(MethodKind.Constructor); constructor.DeclaredAccessibility.ShouldBe(Accessibility.Public);
                return creation.Type.ToString();
            });
            NUnit.Framework.Assert.That(types, Is.EqualTo(new[] { "global::System.Collections.Generic.Dictionary<string, global::Number>", "global::System.Collections.Generic.List<global::Number>" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            syntax.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Any(n => string.Equals(n.Identifier.ValueText, "__xmlInfo0Collections", StringComparison.Ordinal)).ShouldBeFalse();
            EmitHintConsumer(output).ShouldBe("ok");
        }
    }

    [Test]
    public void Collection_constructor_dependencies_are_exact_per_model()
    {
        var (output, run) = Generate("""
            using System.Linq;
            public class @event
            {
                public IList<Leaf> Interfaces { get; set; } = null!;
                public ICollection<Leaf> Collection { get; set; } = null!;
                public IEnumerable<Leaf> Enumerable { get; set; } = null!;
                public IReadOnlyList<Leaf> ReadOnlyList { get; set; } = null!;
                public IReadOnlyCollection<Leaf> ReadOnlyCollection { get; set; } = null!;
                public List<Leaf> Items { get; set; } = null!;
                public List<Leaf?> NullableItems { get; set; } = null!;
                public Dictionary<string, Leaf> Map { get; set; } = null!;
                public IDictionary<string, Leaf> MapInterface { get; set; } = null!;
                public IDictionary<string, string?> TextMap { get; set; } = null!;
                public List<List<Leaf>> Nested { get; set; } = null!;
                public List<IDictionary<string, Leaf>> NestedInterface { get; set; } = null!;
                public List<Leaf[]> Arrays { get; set; } = null!;
                public List<Leaf>[] ArrayOfLists { get; set; } = null!;
                public Leaf[] Objects { get; set; } = null!;
                public List<int?> NullableValues { get; set; } = null!;
                public List<string?> NullableText { get; set; } = null!;
                public Other? Child { get; set; }
                [XmlIgnore] public HashSet<decimal> Ignored { get; set; } = null!;
                public static List<double> Static { get; set; } = null!;
                public List<double> this[int i] { get => null!; set { } }
                public List<double> HiddenGetter { private get; set; } = null!;
            }
            public class Other
            {
                public Dictionary<string, int> Values { get; set; } = null!;
                public Other? Next { get; set; }
                public @event? Parent { get; set; }
            }
            public class Leaf { public byte[] Bytes { get; set; } = []; }
            public static class Consumer
            {
                public static string Run()
                {
                    var expected = new Dictionary<Type, Type[]>
                    {
                        [typeof(@event)] = [typeof(Dictionary<string, Leaf>), typeof(Dictionary<string, string>),
                            typeof(List<Leaf>), typeof(List<Leaf[]>), typeof(List<List<Leaf>>),
                            typeof(List<IDictionary<string, Leaf>>), typeof(List<int?>), typeof(List<string>)],
                        [typeof(Leaf)] = [],
                        [typeof(Other)] = [typeof(Dictionary<string, int>)]
                    };
                    var fields = typeof(Context).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                        .Where(f => f.Name != "__xmlInfoDefault").ToArray();
                    if (fields.Length != expected.Count) throw new Exception("metadata field count");
                    foreach (var field in fields)
                    {
                        var model = field.FieldType.GetGenericArguments()[0].GetGenericArguments()[0];
                        var attrs = field.GetCustomAttributesData()
                            .Where(a => a.AttributeType == typeof(System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute)).ToArray();
                        var constructors = attrs.Where(a => a.ConstructorArguments.Count == 2).ToArray();
                        var roots = attrs.Where(a => a.ConstructorArguments.Count == 1).ToArray();
                        if (attrs.Length != constructors.Length + roots.Length || constructors.Any(a =>
                            (int)a.ConstructorArguments[0].Value! != (int)System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor))
                            throw new Exception("broad dependency");
                        var types = constructors.Select(a => (Type)a.ConstructorArguments[1].Value!).ToArray();
                        if (types.Length != expected[model].Length || !types.ToHashSet().SetEquals(expected[model]))
                            throw new Exception("wrong dependencies: " + model);
                        string helperName = field.Name + "Collections";
                        var helper = typeof(Context).GetMethod(helperName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                        if (roots.Length != (types.Length == 0 ? 0 : 1) || (types.Length == 0 ? helper != null :
                            (string?)roots[0].ConstructorArguments[0].Value != helperName || helper == null ||
                            !helper.IsPrivate || !helper.IsStatic || helper.ReturnType != typeof(void) || helper.GetParameters().Length != 0))
                            throw new Exception("native constructor reference root");
                    }
                    return "ok";
                }
            }
            """, "@event");
        run.Diagnostics.ShouldBeEmpty();
        var result = run.Results.ShouldHaveSingleItem(); result.Exception.ShouldBeNull();
        result.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
        var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["event"] = ["global::System.Collections.Generic.Dictionary<string, global::Leaf>",
                "global::System.Collections.Generic.Dictionary<string, string>",
                "global::System.Collections.Generic.List<global::Leaf>",
                "global::System.Collections.Generic.List<global::Leaf[]>",
                "global::System.Collections.Generic.List<global::System.Collections.Generic.IDictionary<string, global::Leaf>>",
                "global::System.Collections.Generic.List<global::System.Collections.Generic.List<global::Leaf>>",
                "global::System.Collections.Generic.List<int?>", "global::System.Collections.Generic.List<string>"],
            ["Leaf"] = [],
            ["Other"] = ["global::System.Collections.Generic.Dictionary<string, int>"]
        };
        var tree = result.GeneratedSources.ShouldHaveSingleItem().SyntaxTree;
        var methods = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
            .Where(m => m.Identifier.ValueText.StartsWith("__xmlInfo", StringComparison.Ordinal) && m.Identifier.ValueText.EndsWith("Collections", StringComparison.Ordinal)).ToArray();
        methods.Length.ShouldBe(2);
        var fields = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax>()
            .Where(f => f.Declaration.Variables.Single().Identifier.ValueText.StartsWith("__xmlInfo", StringComparison.Ordinal) &&
                !string.Equals(f.Declaration.Variables.Single().Identifier.ValueText, "__xmlInfoDefault", StringComparison.Ordinal)).ToArray();
        fields.Length.ShouldBe(expected.Count);
        foreach (var field in fields)
        {
            var symbol = (IFieldSymbol)output.GetSemanticModel(tree).GetDeclaredSymbol(field.Declaration.Variables.Single())!;
            var model = ((INamedTypeSymbol)((INamedTypeSymbol)symbol.Type).TypeArguments[0]).TypeArguments[0].Name;
            var attributes = field.AttributeLists.SelectMany(a => a.Attributes).ToArray();
            attributes.ShouldAllMatch(a => a.Name.ToString().ShouldBe("global::System.Diagnostics.CodeAnalysis.DynamicDependency"));
            var constructors = attributes.Where(a => a.ArgumentList!.Arguments.Count == 2).ToArray();
            var roots = attributes.Where(a => a.ArgumentList!.Arguments.Count == 1).ToArray();
            (constructors.Length + roots.Length).ShouldBe(attributes.Length);
            var actual = constructors.Select(a => a.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeOfExpressionSyntax>().Single().Type.ToString()).ToArray();
            NUnit.Framework.Assert.That(actual, Is.EqualTo(expected[model].OrderBy(t => t, StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            string helperName = symbol.Name + "Collections";
            if (expected[model].Length == 0)
            {
                roots.ShouldBeEmpty(); methods.Any(m => string.Equals(m.Identifier.ValueText, helperName, StringComparison.Ordinal)).ShouldBeFalse(); continue;
            }
            var root = roots.ShouldHaveSingleItem().ArgumentList!.Arguments.Single().Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax>();
            root.IsKind(SyntaxKind.StringLiteralExpression).ShouldBeTrue(); root.Token.ValueText.ShouldBe(helperName);
            output.GetSemanticModel(tree).GetConstantValue(root).Value.ShouldBe(helperName);
            var method = methods.Where(m => string.Equals(m.Identifier.ValueText, helperName, StringComparison.Ordinal)).ShouldHaveSingleItem();
            method.Modifiers.Select(m => m.Kind()).ShouldBe(new[] { SyntaxKind.PrivateKeyword, SyntaxKind.StaticKeyword });
            method.ReturnType.ToString().ShouldBe("void"); method.ParameterList.Parameters.ShouldBeEmpty();
            method.ExpressionBody.ShouldBeNull();
            var creations = method.Body!.Statements.Select(s =>
            {
                var creation = s.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>().Expression.ShouldBeOfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>();
                creation.ArgumentList!.Arguments.ShouldBeEmpty(); creation.Initializer.ShouldBeNull(); return creation.Type.ToString();
            });
            NUnit.Framework.Assert.That(creations, Is.EqualTo(expected[model].OrderBy(t => t, StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            // A literal dependency name leaves no invocation, delegate or initializer reference.
            tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax>().Any(n => string.Equals(n.Identifier.ValueText, helperName, StringComparison.Ordinal)).ShouldBeFalse();
        }
        EmitHintConsumer(output).ShouldBe("ok");
        foreach (string unsupported in new[] { "Bag<int>", "Dictionary<int, string>" })
        {
            var (_, rejected) = Generate("public class Bag<T> : List<T> {} public class Model { public " + unsupported + " Values { get; set; } = null!; }");
            rejected.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
            rejected.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
            rejected.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        }
        foreach (string member in new[] { "private static void __xmlInfo0Collections() {}", "public int __xmlInfo0Collections;", "public class __xmlInfo0Collections {}" })
        {
            var (_, rejected) = GenerateSources("using System.Collections.Generic; using CoreXml.Serialization; public class Model { public List<int> Values { get; set; } = null!; } [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { " + member + " }");
            var error = rejected.Diagnostics.ShouldHaveSingleItem(); error.Id.ShouldBe("CXMLG003");
            error.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("Context 'Context' already declares reserved generated member '__xmlInfo0Collections'.");
            rejected.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); rejected.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        }
        var (_, nameCollision) = Generate("public class Model { public List<int> Values { get; set; } = null!; }", "Model", "public partial class __xmlInfo0Collections : XmlSerializerContext");
        nameCollision.Diagnostics.ShouldHaveSingleItem().Id.ShouldBe("CXMLG003"); nameCollision.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        var (empty, allowed) = GenerateSources("using CoreXml.Serialization; public class Model {} [XmlSerializable(typeof(Model))] public partial class Context : XmlSerializerContext { private static void __xmlInfo0Collections() {} } public static class Consumer { public static string Run() => new Context().Model.RootName.Name; }");
        allowed.Diagnostics.ShouldBeEmpty(); EmitHintConsumer(empty).ShouldBe("Model");
    }

    [Test]
    public void Xmlns_local_name_is_legal_for_elements_but_not_declaration_attributes()
    {
        var (output, run) = Generate("""
            [XmlRoot("xmlns")]
            public class Model { [XmlElement("xmlns")] public string Value { get; set; } = ""; }
            """);
        run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }
    [TestCase("public class Model { [XmlAttribute(\"xmlns\")] public string Value { get; set; } = \"\"; }")]
    [TestCase("public class Model { public int Value { get; private init; } }")]
    [TestCase("public class Model { public required string Value { get; set; } }")]
    [TestCase("public class Model { public required string Value; }")]
    [TestCase("public class Model { [XmlText] public List<int> Value { get; set; } = new(); }")]
    [TestCase("public class Model { [XmlAttribute(\"nil\", Namespace=\"http://www.w3.org/2001/XMLSchema-instance\")] public bool Nil { get; set; } }")]
    [TestCase("public class Model { [XmlElement(\"a:b\")] public string Name { get; set; } = \"\"; }")]
    [TestCase("public class Model { public byte[,] Value { get; set; } = new byte[1,1]; }")]
    [TestCase("public class Model { public Dictionary<int,string> Value { get; set; } = new(); }")]
    [TestCase("public class Model { [XmlElement(\"a\")] public int A { get; set; } [XmlElement(\"a\")] public int B { get; set; } }")]
    [TestCase("public class Model { [XmlElement(\"a\"),XmlAttribute(\"b\")] public int A { get; set; } }")]
    [TestCase("[XmlRoot(\"root\", Namespace=\"http://www.w3.org/2000/xmlns/\")] public class Model { }")]
    public void Unsupported_models_report_actionable_diagnostic(string model)
    {
        var (_, run) = Generate(model);
        run.Diagnostics.Any(d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ShouldBeTrue();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Error_obsolete_generated_property_access_is_rejected()
    {
        const string hard = "[Obsolete(\"hard\", true)]";
        const string reason = "property 'Value' requires generated access not marked Obsolete(error: true)";
        static string Property(string property = "", string getter = "", string setter = "", string setterAccess = "") =>
            property + " public int Value { " + getter + " get => storage; " + setter + " " + setterAccess + " set => storage = value; }";
        static string Model(string members) => "[XmlRoot(\"wire\")] public class Model { protected int storage = 7; public int Stored() => storage; " + members + " }";
        static string Derived(string members, string baseMembers) =>
            "public class Base { protected int storage = 7; public int Stored() => storage; " + baseMembers + " } [XmlRoot(\"wire\")] public class Model : Base { " + members + " }";
        static void Reject(string source, params string[] messages)
        {
            var (output, run) = Generate(source);
            run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
            run.Diagnostics.ShouldAllMatch(d =>
            {
                d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error);
                d.Descriptor.Category.ShouldBe("CoreXml"); d.Location.IsInSource.ShouldBeTrue();
                string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
                d.Location.SourceSpan.Start.ShouldBe(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length);
            });
            run.Diagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).OrderBy(m => m, StringComparer.Ordinal).ShouldBe(messages.OrderBy(m => m, StringComparer.Ordinal));
            NUnit.Framework.Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldAllMatch(d =>
            { d.Id.ShouldBe("CS0672"); d.Location.SourceTree.ShouldBe(output.SyntaxTrees.First()); });
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
            NUnit.Framework.Assert.That(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id), Is.EqualTo(new[] { "CS0534" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        string message = "Type 'Model' is unsupported: " + reason;
        foreach (string member in new[] { Property(hard), Property(getter: hard), Property(setter: hard),
            Property("[Obsolete(\"soft\", false)]", hard), Property("[Obsolete(\"soft\", false)]", setter: hard),
            Property("[Obsolete(\"\", true)]") }) Reject(Model(member), message);
        Reject(Derived("", Property(hard)), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", hard + " public virtual int Value { get => storage; set => storage = value; }"), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", "public virtual int Value { " + hard + " get => storage; set => storage = value; }"), message);
        Reject(Derived("public override int Value { get => storage; set => storage = value; }", "public virtual int Value { get => storage; " + hard + " set => storage = value; }"), message);
        Reject("public class GenericBase<T> { " + hard + " public T Value { get; set; } = default!; } public class Model : GenericBase<int> { }", message);
        Reject("public class Base { " + hard + " public virtual int Value { get; set; } } public class Middle : Base { public override int Value { get; set; } } public class Model : Middle { public override int Value { get; set; } }", message);
        foreach (string shape in new[] { "Bad?", "List<Bad>", "Dictionary<string, Bad>", "Bad[]" })
        {
            string bad = "public class Bad { " + hard + " public int Value { get; set; } }";
            Reject(bad + "public class Model { public " + shape + " Child { get; set; } = default!; }",
                "Type '" + (string.Equals(shape, "Bad?", StringComparison.Ordinal) ? "Bad?" : "Bad") + "' is unsupported: " + reason,
                "Type 'Model' is unsupported: property 'Child': ");
        }
        Reject("public class Model { public Model(int unused) {} " + hard + " public int Value { get; set; } }", "Type 'Model' is unsupported: a public parameterless constructor is required");
        Reject("public class Model { public required int Needed { get; set; } " + hard + " public int Value { get; set; } }", "Type 'Model' is unsupported: required member 'Needed' prevents generated construction");
        Reject(Model("[XmlIgnore, XmlRequired] " + Property(hard)), "Type 'Model' is unsupported: property 'Value' has conflicting XmlIgnore and XmlRequired attributes");
        Reject("public class Model { [XmlConstructor] public Model() {} " + hard + " public int Value { get; init; } }", "Type 'Model' is unsupported: property 'Value' is init-only");

        const string consumer = """
            public static class Consumer {
                static string Wire(int n) => "<wire><Value>" + n + "</Value></wire>";
                public static string Run() {
                    var c = Context.Default; var info = c.Model;
                    if(info.Type != typeof(Model) || info.CreateObject!().GetType() != typeof(Model) || info.Properties.Count != 1) throw new Exception("model/factory/selection");
                    var p = info.Properties[0]; var model = new Model();
                    if(p.PropertyType != typeof(int) || p.Name != "Value" || (int)p.Get(model)! != 7 || model.Stored() != 7) throw new Exception("getter");
                    if(p.Set is not null) { p.Set(model, 23); if(model.Stored() != 23) throw new Exception("setter"); }
                    var options = new global::CoreXml.XmlSerializerOptions { TypeInfoResolver = c };
                    string xml = global::CoreXml.XmlSerializer.Serialize(model, options, info);
                    if(xml != Wire(model.Stored())) throw new Exception("wire");
                    if(p.Set is not null) {
                        var copy = global::CoreXml.XmlSerializer.Deserialize<Model>(Wire(31), options, info)!;
                        if(copy.Stored() != 31 || global::CoreXml.XmlSerializer.Serialize(copy, options, info) != Wire(31)) throw new Exception("read/rewrite");
                    }
                    return "ok";
                }
            }
            """;
        var positives = new[] {
            (Source: Model(Property("[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 2),
            (Source: Model(Property("[Obsolete]")), Warning: "CS0612", Count: 2),
            (Source: Model(Property("[Obsolete(null, true)]")), Warning: "CS0612", Count: 2),
            (Source: Model(Property(getter: "[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 1),
            (Source: Model(Property(setter: "[Obsolete(\"soft\", false)]")), Warning: "CS0618", Count: 1),
            (Source: Model(Property(getter: "[Obsolete(null, true)]")), Warning: "CS0612", Count: 1),
            (Source: Model(Property(setter: "[Obsolete(null, true)]")), Warning: "CS0612", Count: 1),
            (Source: Derived(hard + " public override int Value { get => storage; set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public override int Value { " + hard + " get => storage; set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public override int Value { get => storage; " + hard + " set => storage = value; }", "public virtual int Value { get => storage; set => storage = value; }"), Warning: "CS0809", Count: 1),
            (Source: Derived("public new int Value { get => storage; set => storage = value; }", Property(hard)), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "private")), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "protected")), Warning: (string?)null, Count: 0),
            (Source: Model(Property(setter: hard, setterAccess: "internal")), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } [XmlIgnore] " + hard + " public int Value { get; init; }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public static int Value { get; set; }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public int this[int index] { get => 0; set {} }"), Warning: (string?)null, Count: 0),
            (Source: Model("[XmlElement(\"Value\")] public int Kept { get => storage; set => storage = value; } " + hard + " public int Value { private get; set; }"), Warning: (string?)null, Count: 0)
        };
        foreach (var item in positives)
        {
            var (output, run) = Generate(item.Source + consumer);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            output.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
            warnings.ShouldAllMatch(d => d.Id.ShouldBe(item.Warning));
            warnings.Length.ShouldBe(item.Count);
            EmitHintConsumer(output, item.Warning, expectedWarningCount: warnings.Length).ShouldBe("ok");
            if (item.Warning is not null)
            {
                var strict = output.WithOptions(((CSharpCompilationOptions)output.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
                using var pe = new MemoryStream(); var emitted = strict.Emit(pe);
                emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
                emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldAllMatch(d => d.Id.ShouldBe(item.Warning));
            }
        }
    }
    [TestCase("direct")]
    [TestCase("property")]
    [TestCase("list")]
    [TestCase("dictionary")]
    public void Error_obsolete_model_constructor_is_rejected_before_generation(string shape)
    {
        string root = shape switch
        {
            "direct" => "",
            "property" => "public class Model { public Bad? Value { get; set; } }",
            "list" => "public class Model { public List<Bad> Value { get; set; } = []; }",
            "dictionary" => "public class Model { public Dictionary<string, Bad> Value { get; set; } = []; }",
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        var (output, run) = Generate("public class Bad { [Obsolete(\"not callable\", true)] public Bad() {} }\n" + root, root.Length == 0 ? "Bad" : "Model");
        const string bad = "Type 'Bad' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required";
        const string badNullable = "Type 'Bad?' is unsupported: a public parameterless constructor not marked Obsolete(error: true) is required";
        var expected = root.Length == 0 ? new[] { ("Bad", bad) } : new[] { ("Bad", string.Equals(shape, "property", StringComparison.Ordinal) ? badNullable : bad), ("Model", "Type 'Model' is unsupported: property 'Value': ") };
        run.Diagnostics.ShouldAllMatch(d =>
        {
            d.Id.ShouldBe("CXMLG002"); d.Severity.ShouldBe(DiagnosticSeverity.Error);
            d.Descriptor.Category.ShouldBe("CoreXml"); d.Location.IsInSource.ShouldBeTrue();
            string text = d.Location.SourceTree!.GetText().ToString(), name = text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
            d.Location.SourceSpan.Start.ShouldBe(text.IndexOf("public class " + name, StringComparison.Ordinal) + "public class ".Length);
        });
        run.Diagnostics.Select(d => (Name: d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan), Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))).OrderBy(v => v.Name, StringComparer.Ordinal).ToArray().ShouldBe(expected);
        run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray().ShouldBe(new[] { "CS0534" });
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldBeEmpty();
        using var pe = new MemoryStream(); var emitted = output.Emit(pe);
        emitted.Success.ShouldBeFalse(); pe.Length.ShouldBe(0);
        emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray().ShouldBe(new[] { "CS0534" });
    }
    [TestCase(true)]
    [TestCase(false)]
    public void Warning_only_or_unrelated_obsolete_constructors_remain_callable(bool warningOnly)
    {
        string constructor = warningOnly ? "[Obsolete(\"soft\", false)] public Model() { Calls++; }" :
            "public Model() { Calls++; } [Obsolete(\"not callable\", true)] public Model(int unused) { Other++; }";
        var (output, run) = Generate($$"""
            [XmlRoot("wire")] public class Model {
                public static int Calls, Other;
                {{constructor}}
                public int Value { get; set; }
            }
            public static class Consumer {
                public static string Run() {
                    var context = Context.Default;
                    var model = (Model)context.Model.CreateObject!(); model.Value = 7;
                    string xml = global::CoreXml.XmlSerializer.Serialize(model, context);
                    var read = global::CoreXml.XmlSerializer.Deserialize<Model>(xml, context)!;
                    if(read.Value != 7 || Model.Calls != 2 || Model.Other != 0) throw new Exception("constructor route");
                    return xml;
                }
            }
            """);
        run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
        EmitHintConsumer(output, warningOnly ? "CS0618" : null).ShouldBe("<wire><Value>7</Value></wire>");
    }
}
