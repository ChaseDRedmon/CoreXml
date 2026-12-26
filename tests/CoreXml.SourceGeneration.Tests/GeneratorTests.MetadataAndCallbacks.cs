using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.SourceGeneration;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Tests;

public sealed partial class GeneratorTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_property_order_preserves_discovery_and_actual_owner_semantics(bool reverse)
    {
        const string models = """
            #nullable enable
            using System;using System.Collections.Generic;using CoreXml.Serialization;
            [XmlRoot("model")] public class Model {
                [XmlIgnore] public List<string> Trace {get;}=new();[XmlIgnore] public Dictionary<string,int> Seen {get;}=new();
                int G(string key,int value){Trace.Add(key);return value;}
                [XmlElement("last"),XmlPropertyOrder(int.MaxValue)] public int Last {get=>G("last",1);set=>Seen["last"]=value;}
                [XmlAttribute("a-first"),XmlPropertyOrder(int.MinValue)] public int AFirst {get=>G("a-first",2);set=>Seen["a-first"]=value;}
                [XmlElement("first"),XmlPropertyOrder(int.MinValue),XmlRequired] public int First {get=>G("first",3);set=>Seen["first"]=value;}
                [XmlAttribute("a-last"),XmlPropertyOrder(int.MaxValue)] public int ALast {get=>G("a-last",4);set=>Seen["a-last"]=value;}
                public int Zero1 {get=>G("zero1",5);set=>Seen["zero1"]=value;}
                [XmlPropertyOrder(0)] public int Zero2 {get=>G("zero2",6);set=>Seen["zero2"]=value;}
                [XmlIgnore,XmlPropertyOrder(int.MinValue)] public Dictionary<int,int> Ignored {get=>throw new Exception("ignored");set=>throw new Exception("ignored");}
                [XmlPropertyOrder(int.MinValue)] public int this[int i] {get=>throw new Exception("indexer");set=>throw new Exception("indexer");}
                [XmlPropertyOrder(int.MinValue)] public static int Static {get=>throw new Exception("static");set=>throw new Exception("static");}
                [XmlPropertyOrder(int.MinValue)] public int SetterOnly {set=>throw new Exception("setter");}
            }
            public class ZeroModel {public int C {get;set;}[XmlPropertyOrder(0)] public int B {get;set;}public int A {get;set;}}
            public class Base {[XmlPropertyOrder(-5)] public virtual int Late {get;set;}public int Middle {get;set;}}
            public class Inherited : Base {public override int Late {get;set;}[XmlPropertyOrder(-10)] public int Extra {get;set;}}
            public class OverrideZero : Base {[XmlPropertyOrder(0)] public override int Late {get;set;}[XmlPropertyOrder(-1)] public int Extra {get;set;}}
            public class Hidden : Base {public new int Late {get;set;}[XmlPropertyOrder(-1)] public int Extra {get;set;}}
            public interface IOrder {[XmlPropertyOrder(int.MinValue)] int Late {get;set;}}
            public class InterfaceModel : IOrder {public int Middle {get;set;}public int Late {get;set;}}
            [XmlRoot("text")] public class TextModel {[XmlText,XmlPropertyOrder(int.MinValue)] public string Text {get;set;}="body";[XmlAttribute("stamp"),XmlPropertyOrder(int.MaxValue)] public int Stamp {get;set;}=1;}
            public class Graph {[XmlPropertyOrder(100)] public ChildZ Z {get;set;}=new();[XmlPropertyOrder(-100)] public ChildA A {get;set;}=new();}
            public class ChildZ {public int Value {get;set;}}
            public class ChildA {public int Value {get;set;}}
            """;
        const string context = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(ZeroModel)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Hidden)),XmlSerializable(typeof(InterfaceModel)),XmlSerializable(typeof(TextModel)),XmlSerializable(typeof(Graph))]
            public partial class C : XmlSerializerContext {public int Factories;protected override XmlSerializerOptions? CreateGeneratedOptions(){Factories++;return new();}}
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(ZeroModel)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Hidden)),XmlSerializable(typeof(InterfaceModel)),XmlSerializable(typeof(TextModel)),XmlSerializable(typeof(Graph))]
            public partial class D : XmlSerializerContext {public int Factories;protected override XmlSerializerOptions? CreateGeneratedOptions(){Factories++;return new();}}
            public static class Consumer {
                static int Hooks(XmlSerializerContext c)=>c is C a?a.Factories:((D)c).Factories;
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> definition){
                    string? reference=null;
                    for(int route=0;route<3;route++){
                        var value=new Model();string xml=route==0?S.Serialize(value,options):route==1?S.Serialize(value,options,definition):S.Serialize((object)value,options,(XmlTypeInfo)definition);
                        if(reference!=null&&reference!=xml)throw new Exception("wire authority");reference=xml;
                        if(!value.Trace.SequenceEqual(new[]{"a-first","a-last","first","zero1","zero2","last"}))throw new Exception("getter phases");
                        var tree=XElement.Parse(xml);if(!tree.Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"first","Zero1","Zero2","last"})||!tree.Attributes().Select(a=>a.Name.LocalName).SequenceEqual(new[]{"a-first","a-last"}))throw new Exception("wire order");
                        string input=new XElement(tree.Name,tree.Attributes().Reverse(),tree.Elements().Reverse()).ToString(SaveOptions.DisableFormatting);
                        var copy=route==0?S.Deserialize<Model>(input,options):route==1?S.Deserialize(input,options,definition):(Model?)S.Deserialize(input,options,(XmlTypeInfo)definition);
                        if(copy?.Seen.Count!=6||copy.Seen["first"]!=3||copy.Trace.Count!=0)throw new Exception("arbitrary input order");
                    }
                    if(S.Serialize(new TextModel(),options)!="<text stamp=\"1\">body</text>")throw new Exception("text phase");
                    string graphXml=S.Serialize(new Graph{A=new ChildA{Value=1},Z=new ChildZ{Value=9}},options);
                    if(!XElement.Parse(graphXml).Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"A","Z"}))throw new Exception("graph wire order");
                    var graphCopy=S.Deserialize<Graph>(graphXml,options);if(graphCopy?.A.Value!=1||graphCopy.Z.Value!=9)throw new Exception("child contract closure");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var definition=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;
                        if(Hooks(origin)!=0||!definition.Properties.Select(p=>p.Name).SequenceEqual(new[]{"a-first","first","Zero1","Zero2","last","a-last"}))throw new Exception("definition");
                        foreach(Type type in new[]{typeof(ZeroModel),typeof(Inherited),typeof(OverrideZero),typeof(Hidden),typeof(InterfaceModel)}){
                            var generated=origin.GetTypeInfo(type)!;var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
                            if(!generated.Properties.Select(p=>p.Name).SequenceEqual(reflected.Properties.Select(p=>p.Name)))throw new Exception("inheritance/ties");
                        }
                        if(!origin.GetTypeInfo(typeof(Graph))!.Properties.Select(p=>p.Name).SequenceEqual(new[]{"A","Z"}))throw new Exception("graph sort");
                        var external=new XmlSerializerOptions{TypeInfoResolver=origin};Check(external,definition);if(Hooks(origin)!=0)throw new Exception("external adopted factory");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),definition)||Hooks(supplied)!=0)throw new Exception("supplied owner");Check(suppliedOptions,definition);
                        Check(origin.Options,definition);if(Hooks(origin)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [context, models] : [models, context]); Assert.Empty(run.Diagnostics);
        var generated = run.Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()).ToArray(); Assert.Equal(2, generated.Length);
        foreach (string text in generated)
        {
            int z = text.IndexOf(" ChildZ =>", StringComparison.Ordinal), a = text.IndexOf(" ChildA =>", StringComparison.Ordinal);
            Assert.True(z >= 0 && a > z); // property sorting must not reorder transitive discovery or metadata names
        }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("[XmlPropertyOrder(1)] public int Field;", "CS0592")]
    [InlineData("[XmlPropertyOrder(1),XmlPropertyOrder(2)] public int Value {get;set;}", "CS0579")]
    [InlineData("[XmlPropertyOrder(\"bad\")] public int Value {get;set;}", "CS1503")]
    [InlineData("[XmlPropertyOrder] public int Value {get;set;}", "CS7036")]
    [InlineData("public void M(){new XmlPropertyOrderAttribute(1).Order=2;}", "CS0200")]
    public void Property_order_API_rejects_unsupported_usage_without_suppressing_compiler_errors(string member, string diagnostic)
    {
        var (output, run) = GenerateSources("using CoreXml.Serialization;public class Model{" + member + "}"); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => string.Equals(d.Id, diagnostic, StringComparison.Ordinal));
        using var pe = new MemoryStream(); Assert.False(output.Emit(pe).Success);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void Generated_immutable_member_orders_use_required_constructor_and_invariant_literals(bool reverse, bool unusualCulture)
    {
        const string models = """
            #nullable enable
            using CoreXml.Serialization;
            [XmlRoot("wire")] public class Model {
                [XmlPropertyOrder(int.MaxValue)] public int C {get;set;}
                [XmlPropertyOrder(int.MaxValue),XmlAttribute("high")] public int Q {get;set;}
                [XmlPropertyOrder(int.MinValue)] public int A {get;set;}
                [XmlPropertyOrder(int.MinValue),XmlAttribute("low")] public int P {get;set;}
                [XmlPropertyOrder(-3)] public int N {get;set;}
                [XmlPropertyOrder(0)] public int Z {get;set;}
                public int I {get;set;}
            }
            public class Base {[XmlPropertyOrder(-7)] public virtual int Late {get;set;}}
            public class Inherited : Base {public override int Late {get;set;}}
            public class OverrideZero : Base {[XmlPropertyOrder(0)] public override int Late {get;set;}}
            public class Zero {public int C {get;set;}[XmlPropertyOrder(0)] public int B {get;set;}public int A {get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Zero))]
            public partial class C : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model)),XmlSerializable(typeof(Inherited)),XmlSerializable(typeof(OverrideZero)),XmlSerializable(typeof(Zero))]
            public partial class D : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer {
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> info){
                    var value=new Model{C=1,Q=2,A=3,P=4,N=5,Z=6,I=7};string xml=S.Serialize(value,options,info);
                    if(xml!="<wire low=\"4\" high=\"2\"><A>3</A><N>5</N><Z>6</Z><I>7</I><C>1</C></wire>"||S.Serialize(value,options)!=xml)throw new Exception("wire");
                    var copy=S.Deserialize(xml,options,info);if(copy?.C!=1||copy.Q!=2||copy.A!=3||copy.P!=4||copy.N!=5||copy.Z!=6||copy.I!=7)throw new Exception("payload");
                    if(S.Serialize(new Zero{C=1,B=2,A=3},options)!="<Zero><C>1</C><B>2</B><A>3</A></Zero>")throw new Exception("zero order");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var info=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;
                        if(!info.Properties.Select(p=>p.Order).SequenceEqual(new[]{int.MinValue,int.MinValue,-3,0,0,int.MaxValue,int.MaxValue})||!info.Properties.Select(p=>p.Name).SequenceEqual(new[]{"A","low","N","Z","I","C","high"}))throw new Exception("metadata order");
                        var reflection=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                        if(!reflection.Properties.Select(p=>(p.Name,p.Order)).SequenceEqual(info.Properties.Select(p=>(p.Name,p.Order))))throw new Exception("reflection values");
                        if(origin.GetTypeInfo(typeof(Inherited))!.Properties.Single().Order!=-7||origin.GetTypeInfo(typeof(OverrideZero))!.Properties.Single().Order!=0||origin.GetTypeInfo(typeof(Zero))!.Properties.Any(p=>p.Order!=0))throw new Exception("inheritance/zero");
                        Check(new XmlSerializerOptions{TypeInfoResolver=origin},info);if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),info)||!ReferenceEquals(supplied.Options,suppliedOptions))throw new Exception("supplied owner");Check(suppliedOptions,info);
                        Check(origin.Options,info);if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone(); if (unusualCulture) culture.NumberFormat.NegativeSign = "~";
            System.Globalization.CultureInfo.CurrentCulture = culture;
            var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
            var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
                .Where(p => string.Equals(p.Node.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray();
            Assert.Equal(24, constructions.Length);
            foreach (var (tree, node) in constructions) { var constructor = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(11, constructor.Parameters.Length); Assert.Equal(SpecialType.System_Int32, constructor.Parameters[7].Type.SpecialType); Assert.All(constructor.Parameters, p => Assert.False(p.IsOptional)); }
            foreach (var generated in run.Results.SelectMany(r => r.GeneratedSources)) { string text = generated.SourceText.ToString(); Assert.True(text.IndexOf(")o).C", StringComparison.Ordinal) < text.IndexOf(")o).A", StringComparison.Ordinal)); Assert.DoesNotContain("~3", text); }
            Assert.Equal("ok", EmitHintConsumer(output));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = originalCulture; }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_immutable_predicate_replacements_under_actual_owners(bool reverse)
    {
        const string models = """
            #nullable enable
            using CoreXml.Serialization;
            [XmlRoot("g")] public class Model {
                [XmlPropertyOrder(10)] public int Tail {get;set;}
                [XmlPropertyOrder(-10),XmlAttribute("stamp")] public int Stamp {get;set;}
                public string? Drop {get;set;}
                [XmlRequired] public string? Required {get;set;}
            }
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))] public partial class D : XmlSerializerContext {public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer {
                sealed class Counts {public int Predicates;}
                static XmlTypeInfo<Model> Replace(XmlTypeInfo<Model> source,Counts counts)=>new XmlTypeInfo<Model>(source.RootName.Name,()=> (Model)source.CreateObject!(),source.Properties.Select(p=>new XmlPropertyInfo(p.Name,p.PropertyType,p.Get,p.Set,p.Kind,p.NamespaceUri,p.IsRequired,p.Order,(o,v)=>{counts.Predicates++;return p.Name!="Drop";})),source.RootName.Namespace);
                static void Payload(Model? m){if(m?.Tail!=11||m.Stamp!=12||m.Drop!="read"||m.Required!="readkeep")throw new Exception("payload");}
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> source){
                    var counts=new Counts();var replacement=Replace(source,counts);var value=new Model{Tail=1,Stamp=2,Drop="omit",Required="keep"};string original=S.Serialize(value,options);
                    if(XElement.Parse(original).Element("Drop")?.Value!="omit"||source.Properties.Any(p=>p.ShouldSerialize!=null))throw new Exception("default predicate/cache");
                    string typed=S.Serialize(value,options,replacement),untyped=S.Serialize((object)value,options,(XmlTypeInfo)replacement);
                    if(typed!=untyped||XElement.Parse(typed).Element("Drop")!=null||XElement.Parse(typed).Element("Required")?.Value!="keep"||!XElement.Parse(typed).Elements().Select(e=>e.Name.LocalName).SequenceEqual(new[]{"Required","Tail"})||counts.Predicates!=8)throw new Exception("replacement phases");
                    const string input="<g stamp='12'><Required>readkeep</Required><Drop>read</Drop><Tail>11</Tail></g>";
                    Payload(S.Deserialize(input,options,replacement));Payload((Model?)S.Deserialize(input,options,(XmlTypeInfo)replacement));if(counts.Predicates!=8||S.Serialize(value,options)!=original)throw new Exception("read/operation-local isolation");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},source);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external adopted owner");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");Check(suppliedOptions,source);Check(origin.Options,source);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        var counts=new Counts();int modifiers=0;var replacement=Replace(source,counts);var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(_=>{modifiers++;return replacement;})};
                        var tree=XElement.Parse(S.Serialize(new Model{Tail=7,Stamp=8,Drop="omit",Required="keep"},modified));if(tree.Element("Drop")!=null||tree.Element("Tail")?.Value!="7"||modifiers!=1||counts.Predicates!=4)throw new Exception("modifier consumption");
                        if(S.Deserialize<Model>("<g stamp='12'><Drop>read</Drop><Tail>11</Tail><Required>readkeep</Required></g>",modified) is not Model copy)throw new Exception("modifier read");Payload(copy);if(modifiers!=1||counts.Predicates!=4||source.Properties.Any(p=>p.ShouldSerialize!=null))throw new Exception("modifier cache");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => string.Equals(p.Node.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlPropertyInfo", StringComparison.Ordinal)).ToArray(); Assert.Equal(8, constructions.Length);
        foreach (var (tree, node) in constructions) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(11, symbol.Parameters.Length); }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Declared_unmapped_attributes_bind_actual_owners_children_callbacks_and_replacements(bool reverse)
    {
        const string models = """
            #nullable enable
            using System.Collections.Generic;using CoreXml;using CoreXml.Serialization;
            [XmlRoot("m")]public class Plain{private int a,v;public Plain(){Trace.Add("factory");}[XmlIgnore]public List<string> Trace{get;}=new();[XmlAttribute("a"),XmlPropertyOrder(-3)]public int A{get{Trace.Add("get-a");return a;}set{Trace.Add("set-a");a=value;Assignments++;}}[XmlPropertyOrder(7)]public int V{get{Trace.Add("get-v");return v;}set{Trace.Add("set-v");v=value;Assignments++;}}[XmlIgnore]public int Assignments{get;private set;}}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Strict:Plain{}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Loose:Plain,IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized{public int BeforeWrite,AfterWrite,BeforeRead,AfterRead;public object? Receiver;public void OnSerializing(){Trace.Add("before-write");BeforeWrite++;Receiver=this;}public void OnSerialized(){Trace.Add("after-write");AfterWrite++;Receiver=this;}public void OnDeserializing(){if(Assignments!=0)throw new System.Exception("read hook must precede setters");Trace.Add("before-read");BeforeRead++;Receiver=this;}public void OnDeserialized(){if(Assignments!=2)throw new System.Exception("read hook must follow setters");Trace.Add("after-read");AfterRead++;Receiver=this;}}
            public class DerivedStrict:Strict{}public class DerivedLoose:Loose{}
            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Own:Strict{}
            [XmlRoot("g"),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Graph{public Strict? Strict{get;set;}public Loose? Loose{get;set;}public Plain? Plain{get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Graph))][XmlSerializable(typeof(DerivedStrict))][XmlSerializable(typeof(DerivedLoose))][XmlSerializable(typeof(Own))]public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Graph))][XmlSerializable(typeof(DerivedStrict))][XmlSerializable(typeof(DerivedLoose))][XmlSerializable(typeof(Own))]public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                const string Input="<m a='11' extra='x'><V>17</V><Noise/></m>";
                static void Bound(Plain p){if(!p.Trace.SequenceEqual(p is Loose?new[]{"factory","before-read","set-a","set-v","after-read"}:new[]{"factory","set-a","set-v"}))throw new Exception("read event order");if(p.A!=11||p.V!=17||p.Assignments!=2)throw new Exception("real setters");if(p is Loose l&&(l.BeforeRead!=1||l.AfterRead!=1||l.BeforeWrite!=0||l.AfterWrite!=0||!ReferenceEquals(l.Receiver,l)))throw new Exception("callback receiver/order");}
                static void Check(XmlSerializerOptions options,XmlSerializerContext source){
                    foreach(var type in new[]{typeof(Plain),typeof(Strict),typeof(Loose),typeof(DerivedStrict),typeof(DerivedLoose),typeof(Own)}){
                        var info=source.GetTypeInfo(type)!;XmlUnmappedMemberHandling? expected=type==typeof(Strict)?XmlUnmappedMemberHandling.Disallow:(type==typeof(Loose)||type==typeof(Own)?XmlUnmappedMemberHandling.Skip:null);
                        if(info.UnmappedMemberHandling!=expected||!info.Properties.Select(p=>p.Order).SequenceEqual(new[]{-3,7}))throw new Exception("declaration/order");
                        bool rejected=false;Plain? copy=null;try{copy=(Plain?)S.Deserialize(Input,type,options);}catch(XmlProcessingException){rejected=true;}
                        if(rejected!=((expected??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual options/declaration");if(!rejected)Bound(copy!);
                    }
                    var loose=(XmlTypeInfo<Loose>)source.GetTypeInfo(typeof(Loose))!;int factories=0;Loose? created=null;
                    foreach(var policy in new XmlUnmappedMemberHandling?[]{null,XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                        var replacement=new XmlTypeInfo<Loose>("m",()=>{factories++;return created=(Loose)loose.CreateObject!();},loose.Properties,"",loose.OnSerializing,loose.OnSerialized,loose.OnDeserializing,loose.OnDeserialized,policy);
                        if(!ReferenceEquals(replacement.OnDeserialized,loose.OnDeserialized))throw new Exception("action identity");
                        for(int form=0;form<2;form++){int before=factories;bool rejected=false;Loose? copy=null;try{copy=form==0?S.Deserialize(Input,options,replacement):(Loose?)S.Deserialize(Input,options,(XmlTypeInfo)replacement);}catch(XmlProcessingException){rejected=true;}
                            if(factories!=before+1||rejected!=((policy??options.UnmappedMemberHandling)==XmlUnmappedMemberHandling.Disallow))throw new Exception("replacement/factory");if(!rejected){if(!ReferenceEquals(copy,created))throw new Exception("factory receiver");Bound(copy!);}}
                    }
                    var value=new Loose{A=11,V=17};value.Trace.Clear();string wire=S.Serialize(value,options);if(!value.Trace.SequenceEqual(new[]{"before-write","get-a","get-v","after-write"}))throw new Exception("write event order");if(!wire.Contains("a=\"11\"")||!wire.Contains("<V>17</V>")||value.BeforeWrite!=1||value.AfterWrite!=1||value.BeforeRead!=0||value.AfterRead!=0||!ReferenceEquals(value.Receiver,value))throw new Exception("normal write callbacks");
                    var graph=S.Deserialize<Graph>("<g><Noise/><Loose a='11' extra='x'><V>17</V></Loose></g>",options)!;Bound(graph.Loose!);
                    bool strictRejected=false;try{S.Deserialize<Graph>("<g><Strict><Noise/></Strict></g>",options);}catch(XmlProcessingException){strictRejected=true;}if(!strictRejected)throw new Exception("child policy");
                    if(loose.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Skip)throw new Exception("source contamination");
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var definition=origin.GetTypeInfo(typeof(Loose))!;
                        foreach(var global in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow})Check(new XmlSerializerOptions{TypeInfoResolver=origin,UnmappedMemberHandling=global},origin);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner hook");
                        var suppliedOptions=new XmlSerializerOptions{UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow};XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Loose)),definition))throw new Exception("supplied identity");Check(suppliedOptions,supplied);Check(origin.Options,origin);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized,null);})};
                        for(int n=0;n<2;n++)Bound(S.Deserialize<Strict>("<m a='11'><V>17</V><Noise/></m>",modified)!);
                        if(modifiers!=1||definition.UnmappedMemberHandling!=XmlUnmappedMemberHandling.Skip)throw new Exception("cache isolation");
                    }return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, models] : [models, consumer]); Assert.Empty(run.Diagnostics);
        var created = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::", StringComparison.Ordinal)).ToArray();
        Assert.Equal(14, created.Length); int fours = 0, eights = 0, nines = 0;
        foreach (var (tree, node) in created) {
            var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol);
            var type = Assert.Single(symbol.ContainingType.TypeArguments).Name; int count = type is "Plain" or "DerivedStrict" ? 4 : string.Equals(type, "DerivedLoose", StringComparison.Ordinal) ? 8 : 9;
            Assert.Equal(count, symbol.Parameters.Length); if (count == 4) fours++; else if (count == 8) eights++; else nines++;
            if (count == 9) { Assert.Equal("unmappedMemberHandling", symbol.Parameters[^1].Name); var nullable = Assert.IsAssignableFrom<INamedTypeSymbol>(symbol.Parameters[^1].Type); Assert.Equal(SpecialType.System_Nullable_T, nullable.OriginalDefinition.SpecialType); Assert.Equal("XmlUnmappedMemberHandling", Assert.Single(nullable.TypeArguments).Name); }
        }
        Assert.Equal(4, fours); Assert.Equal(2, eights); Assert.Equal(8, nines); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(-1)] [InlineData(2)] [InlineData(int.MinValue)]
    public void Invalid_declared_unmapped_policy_diagnoses_reachable_model_without_poisoning_sibling(int value)
    {
        string bad = "using CoreXml;using CoreXml.Serialization;[XmlUnmappedMemberHandling((XmlUnmappedMemberHandling)" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")]public class Bad{public int V{get;set;}}public class Graph{public Bad Child{get;set;}=new();}[XmlSerializable(typeof(Graph))]public partial class Broken:XmlSerializerContext{}";
        const string good = "using CoreXml.Serialization;public class Good{public int V{get;set;}}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}public static class Consumer{public static string Run()=>Healthy.Default.Good.Type==typeof(Good)?\"ok\":\"bad\";}";
        foreach (bool reverse in new[] { false, true }) {
            var (output, run) = GenerateSources(reverse ? [good, bad] : [bad, good]); var diagnostic = Assert.Single(run.Diagnostics); Assert.Equal("CXMLG002", diagnostic.Id); Assert.Contains("XmlUnmappedMemberHandling requires Skip (0) or Disallow (1)", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Single(run.Results.SelectMany(r => r.GeneratedSources));
            Assert.Equal(value < 0 ? new[] { "CS0075", "CS0534" } : new[] { "CS0534" }, output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal), StringComparer.Ordinal);
            // Preserve the original erroneous spelling above; separately test a legal negative constant.
            string legal = bad.Replace("(XmlUnmappedMemberHandling)" + value.ToString(System.Globalization.CultureInfo.InvariantCulture), "(XmlUnmappedMemberHandling)(" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")", StringComparison.Ordinal);
            var (legalOutput, legalRun) = GenerateSources(reverse ? [good, legal] : [legal, good]);
            Assert.Equal("CXMLG002", Assert.Single(legalRun.Diagnostics).Id); Assert.Single(legalRun.Results.SelectMany(r => r.GeneratedSources));
            Assert.Equal("CS0534", Assert.Single(legalOutput.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error).Id);
        }
        var (alone, sibling) = GenerateSources(good); Assert.Empty(sibling.Diagnostics); Assert.Equal("ok", EmitHintConsumer(alone));
    }

    [Fact]
    public void Registered_annotated_collection_is_not_an_object_metadata_policy()
    {
        const string source = "using System.Collections.Generic;using CoreXml;using CoreXml.Serialization;[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public class Bag:List<int>{}[XmlSerializable(typeof(Bag))]public partial class Context:XmlSerializerContext{}";
        var (output, run) = GenerateSources(source); Assert.Equal("CXMLG002", Assert.Single(run.Diagnostics).Id); Assert.Empty(run.Results.SelectMany(r => r.GeneratedSources)); Assert.Equal("CS0534", Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).Id);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Source_owned_unmapped_attribute_lookalike_is_not_the_actual_core_contract(bool reverse)
    {
        const string fake = "using System;namespace CoreXml.Serialization{[AttributeUsage(AttributeTargets.Class)]public sealed class XmlUnmappedMemberHandlingAttribute:Attribute{public XmlUnmappedMemberHandlingAttribute(global::CoreXml.XmlUnmappedMemberHandling value){throw new Exception(\"must not construct fake metadata\");}}}";
        const string model = "using System;using CoreXml;using CoreXml.Serialization;[XmlRoot(\"m\"),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Model{public int V{get;set;}}[XmlSerializable(typeof(Model))]public partial class Context:XmlSerializerContext{}public static class Consumer{public static string Run(){var c=new Context();if(c.Model.UnmappedMemberHandling!=null)throw new Exception(\"fake mapped\");var copy=global::CoreXml.XmlSerializer.Deserialize<Model>(\"<m><V>17</V><Noise/></m>\",c.Options);if(copy?.V!=17)throw new Exception(\"read\");if(global::CoreXml.Serialization.Metadata.ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!.UnmappedMemberHandling!=null)throw new Exception(\"reflection fake\");return \"ok\";}}";
        var (output, run) = GenerateSources(reverse ? [model, fake] : [fake, model]); Assert.Empty(run.Diagnostics);
        var node = Assert.Single(output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>()), n => string.Equals(n.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::Model>", StringComparison.Ordinal));
        var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(node.SyntaxTree).GetSymbolInfo(node).Symbol); Assert.Equal(4, symbol.Parameters.Length);
        Assert.Equal("ok", EmitHintConsumer(output, expectedWarning: "CS0436"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Actual_core_root_and_ignore_still_apply_in_generated_and_reflected_metadata(bool inherited)
    {
        string carrier = inherited ? "Base" : "Model";
        string model = $$"""
            using CoreXml.Serialization;
            [XmlRoot("real",Namespace="urn:core")] public class {{carrier}}
            { [XmlIgnore] public object? Unsupported {get;set;}
              [XmlElement("value",Namespace="urn:core")] public int Value {get;set;} }
            {{(inherited ? "public class Model:Base{}" : "")}}
            [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext{}
            """;
        const string consumer = """
            using System;using CoreXml;using CoreXml.Serialization.Metadata;
            public static class Consumer { public static string Run() {
                var g=Context.Default.Model; var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(g.RootName.Name!="real"||g.RootName.Namespace!="urn:core"||!g.RootName.Equals(r.RootName)||
                   g.Properties.Count!=1||r.Properties.Count!=1||g.Properties[0].Name!="value"||r.Properties[0].Name!="value")
                    throw new Exception("real metadata");
                var v=new Model{Value=7}; string xml=XmlSerializer.Serialize(v,Context.Default);
                if(xml!="<real xmlns=\"urn:core\"><value>7</value></real>"||
                   xml!=XmlSerializer.Serialize(v,new XmlSerializerOptions(),r)||
                   XmlSerializer.Deserialize<Model>(xml,Context.Default)?.Value!=7||
                   ((Model)XmlSerializer.Deserialize(xml,new XmlSerializerOptions(),r)!).Value!=7)
                    throw new Exception("real wire/read");
                return "ok";
            }}
            """;
        var(output,run)=GenerateSources(model,consumer);
        Assert.Empty(run.Diagnostics); Assert.Null(Assert.Single(run.Results).Exception);
        Assert.Equal("ok",EmitHintConsumer(output));
    }

    [Theory]
    [InlineData("XmlRoot","string name")]
    [InlineData("XmlElement","string name")]
    [InlineData("XmlAttribute","string name")]
    [InlineData("XmlText","")]
    [InlineData("XmlIgnore","")]
    [InlineData("XmlRequired","")]
    [InlineData("XmlPropertyOrder","int order")]
    public void Source_owned_core_mapping_lookalikes_do_not_change_generated_identity(string name, string parameters)
    {
        string fake = "using System; namespace CoreXml.Serialization { [AttributeUsage(AttributeTargets."+
            (string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? "Class":"Property")+")] public sealed class "+name+"Attribute:Attribute { public "+name+
            "Attribute("+parameters+") {throw new Exception(\"fake constructed\");} public string Namespace {get;set;} = \"\"; } }";
        string applied = "["+name+(name switch {
            "XmlRoot" or "XmlElement" or "XmlAttribute" => "(\"changed\",Namespace=\"urn:fake\")",
            "XmlPropertyOrder" => "(2147483647)", _ => ""
        })+"]";
        const string context = "using CoreXml.Serialization; [XmlSerializable(typeof(Model))] public partial class Context:XmlSerializerContext {}";
        const string consumer = """
            using System;using System.Linq;using CoreXml;using CoreXml.Serialization.Metadata;
            public static class Consumer { public static string Run() {
                var c=Context.Default; var g=c.Model; var r=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Model))!;
                if(!g.RootName.Equals(r.RootName)||g.Properties.Count!=r.Properties.Count)throw new Exception("root/count");
                for(int i=0;i<g.Properties.Count;i++) {
                    var a=g.Properties[i];var b=r.Properties[i];
                    if(a.Name!=b.Name||a.NamespaceUri!=b.NamespaceUri||a.PropertyType!=b.PropertyType||
                       a.Kind!=b.Kind||a.IsRequired!=b.IsRequired||a.Order!=b.Order)throw new Exception("member metadata");
                }
                if(g.RootName.Name!="Model"||g.RootName.Namespace!=""||g.Properties.Count!=2||
                   g.Properties[0].Name!="V"||g.Properties[1].Name!="W"||
                   g.Properties.Any(p=>p.Kind!=XmlMemberKind.Element||p.IsRequired||p.Order!=0)||
                   c.GetTypeInfo(typeof(Child))==null)throw new Exception("fake applied/discovery");
                var value=new Model{V=new Child{Value=7},W=8};
                string wire=XmlSerializer.Serialize(value,c.Options,g);
                if(wire!="<Model><V><Value>7</Value></V><W>8</W></Model>"||
                   wire!=XmlSerializer.Serialize(value,new XmlSerializerOptions(),r))throw new Exception("wire");
                Check(XmlSerializer.Deserialize<Model>(wire,c),7);
                Check((Model?)XmlSerializer.Deserialize(wire,new XmlSerializerOptions(),r),7);
                Check(XmlSerializer.Deserialize<Model>("<Model><W>8</W></Model>",c),0);
                Check((Model?)XmlSerializer.Deserialize("<Model><W>8</W></Model>",new XmlSerializerOptions(),r),0);
                return "ok";
            }
            static void Check(Model? m,int expected) {if(m==null||m.V?.Value!=expected||m.W!=8)throw new Exception("read");}}
            """;
        foreach(bool inherited in new[]{false,true}) {
            string carrier=inherited?"Base":"Model";
            string model="using CoreXml.Serialization;public class Child{public int Value{get;set;}}"+
                (string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? applied:"")+"public class "+carrier+"{"+(string.Equals(name, "XmlRoot", StringComparison.Ordinal) ? "":applied)+
                "public Child V{get;set;}=new();public int W{get;set;}}"+(inherited?"public class Model:Base{}":"");
            string? prior=null;
            foreach(bool reverse in new[]{false,true}) {
                string[] sources=[fake,model,context,consumer];
                var(output,run)=GenerateSources(reverse?sources.Reverse().ToArray():sources);
                Assert.Empty(run.Diagnostics);var result=Assert.Single(run.Results);Assert.Null(result.Exception);
                var generated=Assert.Single(result.GeneratedSources).SourceText.ToString();
                if(prior is not null)Assert.Equal(prior,generated);prior=generated;
                Assert.Equal("ok",EmitHintConsumer(output,expectedWarning:"CS0436"));
            }
        }
    }

    [Theory]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public struct Model{}", "CS0592")]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public interface Model{}", "CS0592")]
    [InlineData("public class Model{[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip)]public int V{get;set;}}", "CS0592")]
    [InlineData("[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Skip),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]public class Model{}", "CS0579")]
    [InlineData("[XmlUnmappedMemberHandling(\"bad\")]public class Model{}", "CS1503")]
    [InlineData("[XmlUnmappedMemberHandling]public class Model{}", "CS7036")]
    [InlineData("public class Model{public void M(){new XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling.Skip).UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow;}}", "CS0200")]
    public void Unmapped_attribute_misuse_keeps_ordinary_compiler_errors(string declaration, string diagnostic)
    {
        var (output, run) = GenerateSources("using CoreXml;using CoreXml.Serialization;" + declaration); Assert.Empty(run.Diagnostics);
        Assert.Contains(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, diagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_unmapped_metadata_replacements_under_actual_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using CoreXml.Serialization;
            [XmlRoot("m")] public class Model {[XmlAttribute("a")]public int A{get;set;}public int V{get;set;}}
            [XmlRoot("h")] public sealed class Hooked:Model,IXmlOnDeserialized {public int Hooks;public void OnDeserialized(){Hooks++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Xml;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Hooked))]public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Hooked))]public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static XmlTypeInfo<T> Replace<T>(XmlTypeInfo<T> source,XmlUnmappedMemberHandling? policy)where T:Model =>
                    new(source.RootName.Name,()=>(T)source.CreateObject!(),source.Properties,source.RootName.Namespace,source.OnSerializing,source.OnSerialized,source.OnDeserializing,source.OnDeserialized,policy);
                static void Check<T>(XmlSerializerOptions options,XmlTypeInfo<T> source)where T:Model,new(){
                    if(source.UnmappedMemberHandling!=null)throw new Exception("generated default");
                    string name=source.RootName.Name;var plain=new T{A=1,V=2};string original=S.Serialize(plain,options);
                    if(!original.Contains("a=\"1\"")||!original.Contains("<V>2</V>"))throw new Exception("original");
                    foreach(string xml in new[]{"<"+name+" a='11' extra='x'><V>17</V></"+name+">","<"+name+" a='11'><V>17</V><Noise/></"+name+">"}){
                        bool rejected=false;T? global=null;try{global=S.Deserialize<T>(xml,options);}catch(XmlProcessingException){rejected=true;}
                        if(rejected!=(options.UnmappedMemberHandling==XmlUnmappedMemberHandling.Disallow))throw new Exception("actual owner fallback");
                        if(!rejected&&(global?.A!=11||global.V!=17))throw new Exception("global binding");
                        foreach(var policy in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow}){
                            var replacement=Replace(source,policy);
                            if(!ReferenceEquals(replacement.OnDeserialized,source.OnDeserialized))throw new Exception("callback identity");
                            for(int form=0;form<2;form++){
                                rejected=false;T? copy=null;try{copy=form==0?S.Deserialize(xml,options,replacement):(T?)S.Deserialize(xml,options,(XmlTypeInfo)replacement);}catch(XmlProcessingException){rejected=true;}
                                if(rejected!=(policy==XmlUnmappedMemberHandling.Disallow))throw new Exception("explicit override");
                                if(!rejected&&(copy?.A!=11||copy.V!=17||(copy is Hooked h&&h.Hooks!=1)))throw new Exception("replacement binding/callback");
                            }
                        }
                    }
                    if(S.Serialize(plain,options)!=original||source.UnmappedMemberHandling!=null)throw new Exception("owner contamination");
                }
                static void Both(XmlSerializerOptions options,XmlSerializerContext origin){Check(options,(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!);Check(options,(XmlTypeInfo<Hooked>)origin.GetTypeInfo(typeof(Hooked))!);}
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=origin.GetTypeInfo(typeof(Model))!;
                        foreach(var policy in new[]{XmlUnmappedMemberHandling.Skip,XmlUnmappedMemberHandling.Disallow})Both(new XmlSerializerOptions{TypeInfoResolver=origin,UnmappedMemberHandling=policy},origin);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external hook");
                        var suppliedOptions=new XmlSerializerOptions{UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow};XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");
                        Both(suppliedOptions,supplied);Both(origin.Options,origin);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{
                            if(i.Type!=typeof(Model))return i;modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized,XmlUnmappedMemberHandling.Disallow);})};
                        for(int n=0;n<2;n++){bool rejected=false;try{S.Deserialize<Model>("<m><Noise/><V>17</V></m>",modified);}catch(XmlProcessingException){rejected=true;}if(!rejected)throw new Exception("modifier policy");}
                        if(modifiers!=1||source.UnmappedMemberHandling!=null)throw new Exception("modifier cache/isolation");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, constructions.Length);
        foreach (var (tree, node) in constructions) {
            var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol);
            var hooked = node.Type.ToString().Contains("Hooked", StringComparison.Ordinal); Assert.Equal(hooked ? 8 : 4, symbol.Parameters.Length);
            Assert.Equal(SpecialType.System_String, symbol.Parameters[0].Type.SpecialType);
            var factory = Assert.IsAssignableFrom<INamedTypeSymbol>(symbol.Parameters[1].Type); Assert.Equal("Func", factory.Name);
            Assert.Equal(hooked ? "Hooked" : "Model", Assert.Single(factory.TypeArguments).Name);
            if (hooked) Assert.All(symbol.Parameters.Skip(4), p => {
                var action = Assert.IsAssignableFrom<INamedTypeSymbol>(p.Type); Assert.Equal("Action", action.Name);
                Assert.Equal(SpecialType.System_Object, Assert.Single(action.TypeArguments).SpecialType); Assert.Equal(NullableAnnotation.Annotated, p.NullableAnnotation);
            });
        }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Generated_definitions_accept_lifecycle_replacements_under_actual_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using CoreXml.Serialization;
            [XmlRoot("m")] public class Model {[XmlAttribute("a")]public int A{get;set;}[XmlRequired]public int V{get;set;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model))] public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))] public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static void NoCallbacks(XmlTypeInfo i){if(i.OnSerializing!=null||i.OnSerialized!=null||i.OnDeserializing!=null||i.OnDeserialized!=null)throw new Exception("producer default");}
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> source){
                    NoCallbacks(source);var plain=new Model{A=1,V=2};string original=S.Serialize(plain,options);if(original!="<m a=\"1\"><V>2</V></m>")throw new Exception("original");
                    int[] calls=new int[4];object? writing=null;object? reading=null;
                    var replacement=new XmlTypeInfo<Model>(source.RootName.Name,()=>{reading=source.CreateObject!();return (Model)reading;},source.Properties,source.RootName.Namespace,
                        o=>{calls[0]++;if(!ReferenceEquals(o,writing))throw new Exception("write receiver");((Model)o).A=7;((Model)o).V=9;},
                        o=>{calls[1]++;if(((Model)o).V!=9)throw new Exception("write sequence");((Model)o).V=99;},
                        o=>{calls[2]++;if(!ReferenceEquals(o,reading))throw new Exception("read receiver");((Model)o).V=100;},
                        o=>{calls[3]++;if(((Model)o).V!=11)throw new Exception("read sequence");((Model)o).V++;});
                    for(int form=0;form<2;form++){
                        var value=new Model();writing=value;string xml=form==0?S.Serialize(value,options,replacement):S.Serialize((object)value,options,(XmlTypeInfo)replacement);
                        if(xml!="<m a=\"7\"><V>9</V></m>"||value.V!=99)throw new Exception("callback wire");
                        const string input="<m a='12'><V>11</V></m>";var copy=form==0?S.Deserialize(input,options,replacement):(Model?)S.Deserialize(input,options,(XmlTypeInfo)replacement);
                        if(copy?.A!=12||copy.V!=12||!ReferenceEquals(copy,reading))throw new Exception("callback payload");
                    }
                    if(calls.Any(n=>n!=2)||S.Serialize(plain,options)!=original)throw new Exception("operation isolation");NoCallbacks(source);
                }
                public static string Run(){
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        var source=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},source);
                        if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external hook");
                        var suppliedOptions=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(suppliedOptions):new D(suppliedOptions);
                        if(!ReferenceEquals(supplied.Options,suppliedOptions)||!ReferenceEquals(supplied.GetTypeInfo(typeof(Model)),source))throw new Exception("owner identity");Check(suppliedOptions,source);Check(origin.Options,source);
                        if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                        int modifiers=0,callbacks=0;var modified=new XmlSerializerOptions{TypeInfoResolver=origin.WithAddedModifier(i=>{modifiers++;return new XmlTypeInfo(i.Type,i.RootName.Name,i.CreateObject,i.Properties,i.RootName.Namespace,_=>callbacks++,null,null,null);})};
                        if(S.Serialize(new Model{A=3,V=4},modified)!="<m a=\"3\"><V>4</V></m>"||S.Serialize(new Model{A=5,V=6},modified)!="<m a=\"5\"><V>6</V></m>"||modifiers!=1||callbacks!=2)throw new Exception("modifier cache");NoCallbacks(source);
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var created = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => string.Equals(p.Node.Type.ToString(), "global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::Model>", StringComparison.Ordinal)).ToArray(); Assert.Equal(2, created.Length);
        foreach (var (tree, node) in created) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Equal(4, symbol.Parameters.Length); }
        Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Interface_callbacks_use_real_core_symbols_and_shared_slots_under_generated_owners(bool reverse)
    {
        const string model = """
            #nullable enable
            using System;using System.Collections;using System.Collections.Generic;using CoreXml.Serialization;
            [XmlRoot("m",Namespace="urn:hooks")]public class Model:IXmlOnSerializing,IXmlOnSerialized,IXmlOnDeserializing,IXmlOnDeserialized{
                public Model(){Trace.Add("ctor");}[XmlAttribute("a")]public int A{get;set;}[XmlRequired]public int V{get;set;}[XmlIgnore]public List<string> Trace{get;}=new();[XmlIgnore]public object? Receiver{get;private set;}
                public void OnSerializing(){Receiver=this;Trace.Add("bw");A=7;V=9;}public void OnSerialized(){Receiver=this;Trace.Add("aw");V=99;}
                public void OnDeserializing(){Receiver=this;Trace.Add("br");V=100;}public void OnDeserialized(){Receiver=this;Trace.Add("ar");V++;}}
            public class Counter{[XmlIgnore]public int Calls{get;set;}}
            public class S0:Counter,IXmlOnSerializing{public void OnSerializing(){Calls++;}}
            public class S1:Counter,IXmlOnSerialized{public void OnSerialized(){Calls++;}}
            public class S2:Counter,IXmlOnDeserializing{public void OnDeserializing(){Calls++;}}
            public class S3:Counter,IXmlOnDeserialized{public void OnDeserialized(){Calls++;}}
            public class Base:Counter,IXmlOnSerializing{public virtual void OnSerializing(){Calls++;}}
            public class Inherited:Base{}public class Overridden:Base{public override void OnSerializing(){Calls+=10;}}
            public class Reimplemented:Base,IXmlOnSerializing{void IXmlOnSerializing.OnSerializing(){Calls+=20;}}
            public class Explicit:Counter,IXmlOnSerializing{void IXmlOnSerializing.OnSerializing(){Calls+=30;}public void OnSerializing(){Calls+=1000;}}
            public class Convention:Counter{public void OnSerializing(){Calls+=1000;}}
            public class Generic:Counter,IEnumerable<int>,IXmlOnSerializing{public IEnumerator<int> GetEnumerator(){yield break;}IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();public void OnSerializing(){Calls++;}}
            public class Nongeneric:Counter,IEnumerable,IXmlOnSerialized{public IEnumerator GetEnumerator(){yield break;}public void OnSerialized(){Calls++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using System.Linq;using System.Xml.Linq;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;using S=CoreXml.XmlSerializer;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(S0))][XmlSerializable(typeof(S1))][XmlSerializable(typeof(S2))][XmlSerializable(typeof(S3))][XmlSerializable(typeof(Inherited))][XmlSerializable(typeof(Overridden))][XmlSerializable(typeof(Reimplemented))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(Convention))][XmlSerializable(typeof(Generic))][XmlSerializable(typeof(Nongeneric))]
            public partial class C:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(S0))][XmlSerializable(typeof(S1))][XmlSerializable(typeof(S2))][XmlSerializable(typeof(S3))][XmlSerializable(typeof(Inherited))][XmlSerializable(typeof(Overridden))][XmlSerializable(typeof(Reimplemented))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(Convention))][XmlSerializable(typeof(Generic))][XmlSerializable(typeof(Nongeneric))]
            public partial class D:XmlSerializerContext{public int Hooks;protected override XmlSerializerOptions? CreateGeneratedOptions(){Hooks++;return new();}}
            public static class Consumer{
                static Action<object>?[] Slots(XmlTypeInfo i)=>new[]{i.OnSerializing,i.OnSerialized,i.OnDeserializing,i.OnDeserialized};
                static void Check(XmlSerializerOptions options,XmlTypeInfo<Model> info){
                    if(Slots(info).Any(a=>a==null)||info.RootName.Namespace!="urn:hooks")throw new Exception("source slots/ns");
                    for(int form=0;form<3;form++){
                        var value=new Model();string xml=form==0?S.Serialize(value,options):form==1?S.Serialize(value,options,info):S.Serialize((object)value,options,(XmlTypeInfo)info);var tree=XElement.Parse(xml);
                        if(tree.Name.NamespaceName!="urn:hooks"||tree.Attribute("a")?.Value!="7"||tree.Element(XName.Get("V",""))?.Value!="9"||value.V!=99||!ReferenceEquals(value,value.Receiver)||!value.Trace.SequenceEqual(new[]{"ctor","bw","aw"}))throw new Exception("write hooks");
                        const string input="<m xmlns='urn:hooks' a='12'><V xmlns=''>11</V></m>";var copy=form==0?S.Deserialize<Model>(input,options):form==1?S.Deserialize(input,options,info):(Model?)S.Deserialize(input,options,(XmlTypeInfo)info);
                        if(copy?.A!=12||copy.V!=12||!ReferenceEquals(copy,copy.Receiver)||!copy.Trace.SequenceEqual(new[]{"ctor","br","ar"}))throw new Exception("read hooks");
                    }
                    var legacy=new XmlTypeInfo<Model>("m",()=>new Model(),info.Properties,"urn:hooks");var nohooks=new Model{A=1,V=2};var plain=XElement.Parse(S.Serialize(nohooks,options,legacy));if(plain.Element("V")?.Value!="2"||nohooks.Trace.Count!=1)throw new Exception("legacy authority");
                }
                public static string Run(){
                    var cases=new[]{(typeof(S0),0,1),(typeof(S1),1,1),(typeof(S2),2,1),(typeof(S3),3,1),(typeof(Inherited),0,1),(typeof(Overridden),0,10),(typeof(Reimplemented),0,20),(typeof(Explicit),0,30),(typeof(Convention),-1,0),(typeof(Generic),-1,0),(typeof(Nongeneric),-1,0)};
                    foreach(XmlSerializerContext origin in new XmlSerializerContext[]{new C(),new D()}){
                        foreach(var (type,slot,count) in cases){var info=origin.GetTypeInfo(type)!;var reflected=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;var actions=Slots(info);var other=Slots(reflected);for(int i=0;i<4;i++)if((actions[i]!=null)!=(i==slot)||(actions[i]!=null)!=(other[i]!=null))throw new Exception("slot parity");var value=(Counter)info.CreateObject!();if(slot>=0)actions[slot]!(value);if(value.Calls!=count)throw new Exception("single CLR dispatch");}
                        var root=(XmlTypeInfo<Model>)origin.GetTypeInfo(typeof(Model))!;Check(new XmlSerializerOptions{TypeInfoResolver=origin},root);if((origin is C c?c.Hooks:((D)origin).Hooks)!=0)throw new Exception("external owner hook");
                        var options=new XmlSerializerOptions();XmlSerializerContext supplied=origin is C?new C(options):new D(options);if(!ReferenceEquals(supplied.Options,options)||!ReferenceEquals(root,supplied.GetTypeInfo(typeof(Model))))throw new Exception("owner identity");Check(options,root);Check(origin.Options,root);if((origin is C c2?c2.Hooks:((D)origin).Hooks)!=1)throw new Exception("lazy owner");
                    }
                    return "ok";
                }
            }
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var constructions = output.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ObjectCreationExpressionSyntax>().Select(n => (Tree: t, Node: n)))
            .Where(p => p.Node.Type.ToString().StartsWith("global::CoreXml.Serialization.Metadata.XmlTypeInfo<", StringComparison.Ordinal)).ToArray(); Assert.Equal(24, constructions.Length);
        int extended = 0;
        foreach (var (tree, node) in constructions) { var symbol = Assert.IsAssignableFrom<IMethodSymbol>(output.GetSemanticModel(tree).GetSymbolInfo(node).Symbol); Assert.Contains(symbol.Parameters.Length, new[] { 4, 8 }); if (symbol.Parameters.Length == 8) extended++; }
        Assert.Equal(18, extended); Assert.Equal("ok", EmitHintConsumer(output));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Source_defined_same_fullname_interface_is_not_the_core_callback_contract(bool reverse)
    {
        const string model = """
            #nullable enable
            namespace CoreXml.Serialization{public interface IXmlOnSerializing{void OnSerializing();}}
            public class Fake:CoreXml.Serialization.IXmlOnSerializing{[CoreXml.Serialization.XmlIgnore]public int Calls{get;set;}public void OnSerializing(){Calls++;}}
            public class Real:CoreXml.Serialization.IXmlOnSerialized{[CoreXml.Serialization.XmlIgnore]public int Calls{get;set;}public void OnSerialized(){Calls++;}}
            """;
        const string consumer = """
            #nullable enable
            using System;using CoreXml;using CoreXml.Serialization;using CoreXml.Serialization.Metadata;
            [XmlSerializable(typeof(Fake))][XmlSerializable(typeof(Real))]public partial class C:XmlSerializerContext{}
            public static class Consumer{public static string Run(){var c=new C();var f=c.Fake;var r=c.Real;if(f.OnSerializing!=null||ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Fake))!.OnSerializing!=null||r.OnSerializing!=null||r.OnSerialized==null)throw new Exception("identity");var fake=new Fake();var real=new Real();XmlSerializer.Serialize(fake,c);XmlSerializer.Serialize(real,c);if(fake.Calls!=0||real.Calls!=1)throw new Exception("dispatch");return "ok";}}
            """;
        var (output, run) = GenerateSources(reverse ? [consumer, model] : [model, consumer]); Assert.Empty(run.Diagnostics);
        var warning = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning)); Assert.Equal("CS0436", warning.Id);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error); Assert.Equal("ok", EmitHintConsumer(output, expectedWarning: "CS0436"));
    }

    [Fact]
    public void Callback_interfaces_do_not_admit_struct_models_to_generation()
    {
        var (output, run) = Generate("public struct Model:IXmlOnSerializing{public void OnSerializing(){throw new System.Exception(\"not called\");}}");
        Assert.Contains(run.Diagnostics, d => string.Equals(d.Id, "CXMLG002", StringComparison.Ordinal)); Assert.Empty(run.Results.SelectMany(r => r.GeneratedSources));
        var error = Assert.Single(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)); Assert.Equal("CS0534", error.Id);
    }

    [Fact]
    public void Inherited_ignore_and_mapping_are_preserved()
    {
        var (output, run) = Generate("""
            public class Base
            {
                [XmlIgnore] public virtual string Secret { get; set; } = "";
                [XmlElement("renamed", Namespace="urn:member"), XmlRequired] public virtual int Value { get; set; }
            }
            public class Model : Base
            {
                public override string Secret { get; set; } = "";
                public override int Value { get; set; }
            }
            """);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var source = Assert.Single(Assert.Single(run.Results).GeneratedSources).SourceText.ToString();
        Assert.DoesNotContain("Secret", source);
        Assert.Contains("\"renamed\"", source);
        Assert.Contains("\"urn:member\", true", source);
    }
}
